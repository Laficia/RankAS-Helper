using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Managers;

// Nest reports map coordinates and the last observation, not world coordinates or first discovery.
internal readonly record struct NestLiveEntry(uint MobId, uint WorldId, string WorldName, uint TerritoryId,
    uint Instance, Vector2 Position, DateTime SeenUtc, string Rank = "S", DateTime? KilledUtc = null);

/// <summary>Shared live snapshot and a separate, bounded A-rank kill history request.</summary>
internal sealed class NestLiveReader : IDisposable
{
    private const string Endpoint = "https://nest.garlandtools.cn/api/hunts/snapshot?all_worlds=1&type=hunt";
    private const string History = "https://nest.garlandtools.cn/api/hunts/history?rank=A&outcome=killed&all_worlds=1&type=hunt&offset=0&limit=200";
    private const string HistoryBase = "https://nest.garlandtools.cn/api/hunts/history?outcome=killed&all_worlds=1&type=hunt&offset=0&limit=200";
    private const string ATimersBase = "https://nest.garlandtools.cn/api/hunts/timers?tracker=1&rank=A";
    private const string ALiveHistoryBase = "https://nest.garlandtools.cn/api/hunts/history?rank=A&type=hunt";
    private const long KillAgeMs = 6 * 60 * 60 * 1000;
    private const long ALiveHistoryLookbackMs = (long)(24.5 * 60 * 60 * 1000);
    private const long ALiveKillGraceMs = 30_000;
    private const int ALiveHistoryPageLimit = 200;
    private const int ALiveHistoryMaxPages = 1;
    internal const int MaxALiveHistoryWorldsPerRequest = 5;
    private const long KillClockSkewMs = 15_000;
    private const long MaxAgeMs = 120_000;
    private const long ClockSkewMs = 10_000;
    private static readonly TimeSpan SnapshotShareTtl = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan SKillCacheTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ATimersCacheTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan AWorldHistoryCacheTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan NetworkFailureBackoff = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan DefaultALivePacingDelay = TimeSpan.FromMilliseconds(800);
    private readonly BucketFeedCache? _sharedCache;
    private readonly HttpClient? client;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _aLivePacingDelay;
    private readonly object _sKillCacheLock = new();
    private readonly Dictionary<(uint WorldId, string Rank), (DateTimeOffset CheckedAt, IReadOnlyList<NestLiveEntry> Records)> _sKillCache = new();
    private DateTimeOffset _sKillBackoffUntil;
    private readonly object _aLiveCacheLock = new();
    private readonly Dictionary<string, (DateTimeOffset CheckedAt, Dictionary<(uint WorldId, uint MobId, uint Instance), long> KillsMs)> _aTimersCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTimeOffset CheckedAt, AWorldHistoryCache Entry)> _aWorldHistoryCache = new(StringComparer.Ordinal);
    private DateTimeOffset _aLiveBackoffUntil;
    private int pending, pendingKills, pendingSKills, pendingALive;

    internal sealed record AHistoryCandidate(
        uint MobId, uint WorldId, string WorldName, uint TerritoryId, uint Instance,
        Vector2 Position, long SeenMs, bool IsLive);

    internal sealed record AWorldKillRecord(
        uint WorldId, string WorldName, uint MobId, uint TerritoryId, uint Instance, long KilledMs);

    internal sealed record AWorldHistoryCache(
        Dictionary<(uint WorldId, uint MobId, uint TerritoryId, uint Instance), AHistoryCandidate> Missing,
        Dictionary<(uint WorldId, uint MobId, uint TerritoryId, uint Instance), AHistoryCandidate> Live,
        Dictionary<(uint WorldId, uint MobId, uint Instance), long> KillMs,
        Dictionary<(uint WorldId, uint MobId, uint TerritoryId, uint Instance), AWorldKillRecord> KillDetails);

    internal NestLiveReader(BucketFeedCache? sharedCache = null)
    {
        _utcNow = () => DateTimeOffset.UtcNow;
        if (sharedCache != null)
        {
            _sharedCache = sharedCache;
            _aLivePacingDelay = TimeSpan.Zero; // Shared BucketFeedCache enforces 800ms pacing + concurrency gate + 429 breaker.
        }
        else
        {
            _aLivePacingDelay = DefaultALivePacingDelay;
            client = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All
            })
            {
                Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 2 * 1024 * 1024
            };
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            client.DefaultRequestHeaders.UserAgent.ParseAdd(BucketFeedCache.DefaultUserAgent);
        }
    }

    internal NestLiveReader(HttpMessageHandler handler, Func<DateTimeOffset>? utcNow = null, TimeSpan? aLivePacingDelay = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _aLivePacingDelay = aLivePacingDelay ?? TimeSpan.Zero;
        client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 2 * 1024 * 1024
        };
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.UserAgent.ParseAdd(BucketFeedCache.DefaultUserAgent);
    }

    private async Task<byte[]> GetBytesSharedOrDirectAsync(string uri, TimeSpan? cacheTtl, CancellationToken token)
    {
        if (_sharedCache != null)
        {
            var (bytes, _) = await _sharedCache.GetNestBytesAsync(uri, cacheTtl, token).ConfigureAwait(false);
            return bytes;
        }
        return await client!.GetByteArrayAsync(uri, token).ConfigureAwait(false);
    }

    internal async Task<IReadOnlyList<NestLiveEntry>> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref pending, 1) != 0) throw new InvalidOperationException("雀巢正在读取。");
        try
        {
            var bytes = await GetBytesSharedOrDirectAsync(Endpoint, SnapshotShareTtl, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var entries = Parse(bytes, DateTimeOffset.UtcNow);
            token.ThrowIfCancellationRequested();
            return entries;
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("读取雀巢超时。", ex);
        }
        catch (JsonException ex) { throw new InvalidDataException("无法识别雀巢实时数据。", ex); }
        finally { Volatile.Write(ref pending, 0); }
    }

    internal static IReadOnlyList<NestLiveEntry> Parse(ReadOnlyMemory<byte> bytes, DateTimeOffset utcNow)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "snapshot" || Text(root, "region") != "cn" ||
            (root.TryGetProperty("world", out var world) && world.ValueKind != JsonValueKind.Null) ||
            !root.TryGetProperty("results", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("雀巢未返回国服实时列表。");

        long local = utcNow.ToUnixTimeMilliseconds();
        if (!Timestamp(root, "now", out long now) || now < local - MaxAgeMs || now > local + ClockSkewMs)
            throw new InvalidDataException("雀巢实时数据已过期或系统时间不准确。");

        // A death report may have no coordinates. Compare identity and time before validating the live payload.
        var newest = new Dictionary<(string Rank, uint Mob, uint World, uint Zone, uint Instance), (long Seen, NestLiveEntry? Entry)>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || Text(row, "type") != "hunt") continue;
            var rank = Text(row, "rank");
            if (rank is not ("A" or "S" or "SS") ||
                !Id(row, "rawId", out uint mob) || mob == 0 ||
                (rank == "SS" && !HuntMobMarkerPalette.IsSSMain(mob)) ||
                !Id(row, "worldId", out uint server) || server is 0 or > ushort.MaxValue ||
                !Id(row, "territoryId", out uint zone) || zone is 0 or > ushort.MaxValue ||
                !Timestamp(row, "lastUpdated", out long seen) || seen < now - MaxAgeMs || seen > now + 5000 ||
                seen < local - MaxAgeMs || seen > local + ClockSkewMs) continue;
            uint instance = 0;
            if (Text(row, "instance") != "" && (!Id(row, "instance", out instance) || instance > 9)) continue;
            var key = (rank, mob, server, zone, instance);
            if (newest.TryGetValue(key, out var old) &&
                (old.Seen > seen || old.Seen == seen && old.Entry == null)) continue;

            NestLiveEntry? entry = null;
            if (row.TryGetProperty("isFinished", out var finished) && finished.ValueKind == JsonValueKind.False &&
                (!row.TryGetProperty("endedReason", out var reason) || reason.ValueKind == JsonValueKind.Null ||
                    reason.ValueKind == JsonValueKind.String && reason.GetString() == "") &&
                (!row.TryGetProperty("endedAt", out var ended) || ended.ValueKind == JsonValueKind.Null ||
                    ended.ValueKind == JsonValueKind.Number && ended.TryGetInt64(out var end) && end == 0) &&
                Number(row, "progress", out float hp) && hp is > 0 and <= 100 &&
                Text(row, "worldName") is { Length: > 0 and <= 32 } name && !string.IsNullOrWhiteSpace(name) &&
                Number(row, "x", out float x) && x is >= 1 and <= 100 &&
                Number(row, "y", out float y) && y is >= 1 and <= 100)
                entry = new(mob, server, name, zone, instance, new(x, y),
                    DateTimeOffset.FromUnixTimeMilliseconds(seen).UtcDateTime, rank);
            // Equally recent contradictory reports have no safe winner.
            if (old.Seen == seen && old.Entry != entry) entry = null;
            newest[key] = (seen, entry);
        }

        var results = new List<NestLiveEntry>(newest.Count);
        foreach (var row in newest.Values)
            if (row.Entry is { } live) results.Add(live);
        return results;
    }

    // The history filter uses the public /api/hunts/worlds label (including the trailing 2),
    // while each returned observation identifies its server by the numeric world ID.
    private static string? HistoryLabel(uint world) => CnWorldCatalog.ResolveNestLabel(world);

    internal async Task<IReadOnlyList<NestLiveEntry>> ReadAKillsAsync(IReadOnlyList<uint> worlds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var selected = worlds.Where(id => HistoryLabel(id) != null).Distinct().ToArray();
        if (selected.Length == 0) return [];
        if (Interlocked.Exchange(ref pendingKills, 1) != 0) throw new InvalidOperationException("雀巢击杀记录正在读取。");
        try
        {
            // One page for the whole selection. A partial history is never evidence of a death.
            var from = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - KillAgeMs;
            var labels = string.Join(",", selected.Select(HistoryLabel));
            var uri = FormattableString.Invariant($"{History}&from={from}&worlds={labels}");
            // Pass cacheTtl: null because TickNestAKills already enforces a 5-min cooldown and `from=` varies per millisecond.
            var bytes = await GetBytesSharedOrDirectAsync(uri, cacheTtl: null, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var entries = ParseAKills(bytes, DateTimeOffset.UtcNow);
            token.ThrowIfCancellationRequested();
            return entries.Where(e => selected.Contains(e.WorldId)).ToArray();
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("读取雀巢击杀记录超时。", ex);
        }
        catch (JsonException ex) { throw new InvalidDataException("无法识别雀巢击杀记录。", ex); }
        finally { Volatile.Write(ref pendingKills, 0); }
    }

    internal async Task<IReadOnlyList<NestLiveEntry>> ReadSKillsAsync(
        IReadOnlyList<uint> sWorlds, IReadOnlyList<uint> ssWorlds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var selectedS = sWorlds.Where(id => HistoryLabel(id) != null).Distinct().ToArray();
        var selectedSS = ssWorlds.Where(id => HistoryLabel(id) != null).Distinct().ToArray();
        if (selectedS.Length == 0 && selectedSS.Length == 0) return [];

        uint[] expiredS;
        uint[] expiredSS;
        DateTimeOffset now;
        lock (_sKillCacheLock)
        {
            now = _utcNow();
            expiredS = selectedS.Where(id => !_sKillCache.TryGetValue((id, "S"), out var prior) ||
                now < prior.CheckedAt || now - prior.CheckedAt >= SKillCacheTtl).ToArray();
            expiredSS = selectedSS.Where(id => !_sKillCache.TryGetValue((id, "SS"), out var prior) ||
                now < prior.CheckedAt || now - prior.CheckedAt >= SKillCacheTtl).ToArray();
            if (expiredS.Length == 0 && expiredSS.Length == 0)
                return CollectCachedSKillsLocked(selectedS, selectedSS);
            if (now < _sKillBackoffUntil || (_sharedCache?.IsNestPaused ?? false))
                throw new InvalidOperationException("雀巢限流，已跳过雀巢");
        }

        if (Interlocked.Exchange(ref pendingSKills, 1) != 0) throw new InvalidOperationException("雀巢 S 怪击杀记录正在读取。");
        try
        {
            var from = now.ToUnixTimeMilliseconds() - KillAgeMs;
            if (expiredS.Length > 0)
            {
                var parsed = await FetchSKillRankAsync(expiredS, "S", from, token).ConfigureAwait(false);
                var checkedAt = _utcNow();
                lock (_sKillCacheLock)
                {
                    foreach (var id in expiredS)
                        _sKillCache[(id, "S")] = (checkedAt, parsed.Where(e => e.WorldId == id).ToArray());
                }
            }
            if (expiredSS.Length > 0)
            {
                var parsed = await FetchSKillRankAsync(expiredSS, "SS", from, token).ConfigureAwait(false);
                var checkedAt = _utcNow();
                lock (_sKillCacheLock)
                {
                    foreach (var id in expiredSS)
                        _sKillCache[(id, "SS")] = (checkedAt, parsed.Where(e => e.WorldId == id).ToArray());
                }
            }
            lock (_sKillCacheLock)
                return CollectCachedSKillsLocked(selectedS, selectedSS);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("读取雀巢 S 怪击杀记录超时。", ex);
        }
        catch (JsonException ex) { throw new InvalidDataException("无法识别雀巢 S 怪击杀记录。", ex); }
        finally { Volatile.Write(ref pendingSKills, 0); }
    }

    private async Task<IReadOnlyList<NestLiveEntry>> FetchSKillRankAsync(
        uint[] worlds, string rank, long fromMs, CancellationToken token)
    {
        var labels = string.Join(",", worlds.Select(HistoryLabel));
        var uri = FormattableString.Invariant($"{HistoryBase}&rank={rank}&from={fromMs}&worlds={labels}");
        byte[] bytes;
        if (_sharedCache != null)
        {
            try
            {
                (bytes, _) = await _sharedCache.GetNestBytesAsync(uri, cacheTtl: null, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch
            {
                var until = _sharedCache.IsNestPaused ? _sharedCache.NestPausedUntil : _utcNow() + NetworkFailureBackoff;
                lock (_sKillCacheLock)
                {
                    if (_sKillBackoffUntil < until) _sKillBackoffUntil = until;
                }
                throw;
            }
        }
        else
        {
            try
            {
                using var response = await client!.GetAsync(uri, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                {
                    var now = _utcNow();
                    var fallback = response.StatusCode == HttpStatusCode.TooManyRequests ? 60 : 30;
                    var header = response.Headers.RetryAfter;
                    var delay = header?.Delta ?? TimeSpan.FromSeconds(fallback);
                    var until = header?.Date ?? (delay < TimeSpan.FromMinutes(10) ? now + delay : now + TimeSpan.FromSeconds(fallback));
                    lock (_sKillCacheLock)
                    {
                        if (_sKillBackoffUntil < until) _sKillBackoffUntil = until;
                    }
                    throw new InvalidOperationException("雀巢限流或维护中，已跳过雀巢");
                }
                response.EnsureSuccessStatusCode();
                bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch
            {
                var until = _utcNow() + NetworkFailureBackoff;
                lock (_sKillCacheLock)
                {
                    if (_sKillBackoffUntil < until) _sKillBackoffUntil = until;
                }
                throw;
            }
        }
        token.ThrowIfCancellationRequested();
        return ParseKills(bytes, _utcNow(), rank).Where(e => worlds.Contains(e.WorldId)).ToArray();
    }

    private List<NestLiveEntry> CollectCachedSKillsLocked(uint[] selectedS, uint[] selectedSS)
    {
        var list = new List<NestLiveEntry>();
        foreach (var id in selectedS)
            if (_sKillCache.TryGetValue((id, "S"), out var entry))
                list.AddRange(entry.Records);
        foreach (var id in selectedSS)
            if (_sKillCache.TryGetValue((id, "SS"), out var entry))
                list.AddRange(entry.Records);
        return list;
    }

    internal static IReadOnlyList<NestLiveEntry> ParseAKills(ReadOnlyMemory<byte> bytes, DateTimeOffset utcNow) =>
        ParseKills(bytes, utcNow, "A");

    internal static IReadOnlyList<NestLiveEntry> ParseKills(ReadOnlyMemory<byte> bytes, DateTimeOffset utcNow, string expectedRank)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        var local = utcNow.ToUnixTimeMilliseconds();
        if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "history" || Text(root, "region") != "cn" ||
            (root.TryGetProperty("world", out var world) && world.ValueKind != JsonValueKind.Null) ||
            !root.TryGetProperty("results", out var rows) || rows.ValueKind != JsonValueKind.Array ||
            !Timestamp(root, "now", out var now) || now < local - MaxAgeMs || now > local + KillClockSkewMs)
            throw new InvalidDataException("雀巢未返回有效的国服击杀记录。");

        var latest = new Dictionary<(uint Mob, uint World, uint Zone, uint Instance), NestLiveEntry>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || Text(row, "type") != "hunt" || Text(row, "rank") != expectedRank ||
                !row.TryGetProperty("isFinished", out var finished) || finished.ValueKind != JsonValueKind.True ||
                Text(row, "endedReason") != "killed" ||
                (row.TryGetProperty("progress", out _) && (!Number(row, "progress", out var hp) || hp != 0)) ||
                !Timestamp(row, "endedAt", out var ended) ||
                ended < now - KillAgeMs || ended > now + KillClockSkewMs ||
                ended < local - KillAgeMs || ended > local + KillClockSkewMs ||
                !Id(row, "rawId", out var mob) || mob == 0 ||
                (expectedRank == "SS" && !HuntMobMarkerPalette.IsSSMain(mob)) ||
                !Id(row, "worldId", out var server) || server is 0 or > ushort.MaxValue ||
                !Id(row, "territoryId", out var zone) || zone is 0 or > ushort.MaxValue ||
                Text(row, "worldName") is not { Length: > 0 and <= 32 } name || string.IsNullOrWhiteSpace(name)) continue;
            uint instance = 0;
            if (Text(row, "instance") != "" && (!Id(row, "instance", out instance) || instance > 9)) continue;
            var key = (mob, server, zone, instance);
            var killed = DateTimeOffset.FromUnixTimeMilliseconds(ended).UtcDateTime;
            if (latest.TryGetValue(key, out var previous) && previous.SeenUtc >= killed) continue;
            var position = Number(row, "x", out var x) && x is >= 1 and <= 100 &&
                Number(row, "y", out var y) && y is >= 1 and <= 100 ? new Vector2(x, y) : default;
            latest[key] = new(mob, server, name, zone, instance, position, killed, expectedRank, killed);
        }
        return latest.Values.ToArray();
    }

    /// <summary>
    /// Fetches living A-rank sightings (including history rows archived as "missing" whose last report
    /// is newer than the latest kill time + 30s) aligned with Magic Bucket's rules. Killed rows are never returned.
    /// </summary>
    /// <summary>
    /// Returns true when every requested world already has a fresh (5-min) A-rank history cache entry
    /// fetched by ReadALiveHistoryAsync, so TickNestAKills can skip a redundant outcome=killed request.
    /// </summary>
    internal bool HasFreshAKillsFromLiveHistory(IReadOnlyList<uint> worlds)
    {
        var selected = worlds.Where(id => HistoryLabel(id) != null).Distinct().ToArray();
        if (selected.Length == 0) return false;
        var now = _utcNow();
        lock (_aLiveCacheLock)
        {
            foreach (var id in selected)
            {
                var label = HistoryLabel(id)!;
                if (!_aWorldHistoryCache.TryGetValue(label, out var hit) ||
                    now < hit.CheckedAt || now - hit.CheckedAt >= AWorldHistoryCacheTtl)
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Returns recent (<= 6h) confirmed A-rank kills already captured inside the 15-min A-world history cache
    /// so TickNestAKills can mark existing stops dead with 0 additional HTTP requests.
    /// </summary>
    internal IReadOnlyList<NestLiveEntry> GetCachedAKillsFromLiveHistory(IReadOnlyList<uint> worlds)
    {
        var selected = worlds.Where(id => HistoryLabel(id) != null).Distinct().ToArray();
        if (selected.Length == 0) return [];
        var now = _utcNow();
        var minMs = now.ToUnixTimeMilliseconds() - KillAgeMs;
        var maxMs = now.ToUnixTimeMilliseconds() + KillClockSkewMs;
        var results = new List<NestLiveEntry>();
        lock (_aLiveCacheLock)
        {
            foreach (var id in selected)
            {
                var label = HistoryLabel(id)!;
                if (!_aWorldHistoryCache.TryGetValue(label, out var hit) ||
                    now < hit.CheckedAt || now - hit.CheckedAt >= AWorldHistoryCacheTtl)
                    continue;
                foreach (var k in hit.Entry.KillDetails.Values)
                {
                    if (k.WorldId != id || k.KilledMs < minMs || k.KilledMs > maxMs) continue;
                    var killedUtc = DateTimeOffset.FromUnixTimeMilliseconds(k.KilledMs).UtcDateTime;
                    results.Add(new(k.MobId, k.WorldId, k.WorldName, k.TerritoryId, k.Instance, default, killedUtc, "A", killedUtc));
                }
            }
        }
        return results;
    }

    internal async Task<IReadOnlyList<NestLiveEntry>> ReadALiveHistoryAsync(
        IReadOnlyList<uint> worlds, double maxAgeHours, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var selected = worlds.Where(id => HistoryLabel(id) != null).Distinct().Take(MaxALiveHistoryWorldsPerRequest).ToArray();
        if (selected.Length == 0 || !double.IsFinite(maxAgeHours) || maxAgeHours <= 0) return [];
        var now = _utcNow();
        lock (_aLiveCacheLock)
        {
            if (now < _aLiveBackoffUntil || (_sharedCache?.IsNestPaused ?? false))
                throw new InvalidOperationException("雀巢限流，已跳过历史补全");
        }
        if (Interlocked.Exchange(ref pendingALive, 1) != 0)
            throw new InvalidOperationException("雀巢 A 怪历史正在读取。");
        try
        {
            var clampedHours = Math.Clamp(maxAgeHours, 0.5, 24.0);
            var nowMs = now.ToUnixTimeMilliseconds();
            var cutoffMs = nowMs - (long)(clampedHours * 3600_000d);
            var fromMs = nowMs - ALiveHistoryLookbackMs;

            // Require a valid timer kill baseline before trusting any "missing" history sighting.
            var timerKills = await FetchATimerKillsAsync(selected, now, token).ConfigureAwait(false);
            var worldHistories = new Dictionary<uint, AWorldHistoryCache>(selected.Length);
            using var gate = new SemaphoreSlim(1, 1);
            var fetchedAny = false;
            for (var i = 0; i < selected.Length; i++)
            {
                var worldId = selected[i];
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (fetchedAny && _aLivePacingDelay > TimeSpan.Zero)
                        await Task.Delay(_aLivePacingDelay, token).ConfigureAwait(false);
                    var label = HistoryLabel(worldId)!;
                    var hist = await FetchAWorldHistoryAsync(worldId, label, fromMs, token).ConfigureAwait(false);
                    worldHistories[worldId] = hist;
                    fetchedAny = true;
                }
                finally
                {
                    gate.Release();
                }
            }

            var results = new List<NestLiveEntry>();
            foreach (var worldId in selected)
            {
                if (!worldHistories.TryGetValue(worldId, out var hist)) continue;
                var picked = new HashSet<(uint MobId, uint TerritoryId, uint Instance)>();

                foreach (var kv in hist.Live)
                {
                    var c = kv.Value;
                    var latestKill = Math.Max(
                        hist.KillMs.GetValueOrDefault((c.WorldId, c.MobId, c.Instance)),
                        timerKills.GetValueOrDefault((c.WorldId, c.MobId, c.Instance)));
                    if (c.SeenMs > latestKill - ALiveKillGraceMs &&
                        c.SeenMs >= cutoffMs && c.SeenMs <= nowMs + KillClockSkewMs)
                    {
                        picked.Add((c.MobId, c.TerritoryId, c.Instance));
                        results.Add(new(c.MobId, c.WorldId, c.WorldName, c.TerritoryId, c.Instance, c.Position,
                            DateTimeOffset.FromUnixTimeMilliseconds(c.SeenMs).UtcDateTime, "A", null));
                    }
                }

                foreach (var kv in hist.Missing)
                {
                    var c = kv.Value;
                    if (picked.Contains((c.MobId, c.TerritoryId, c.Instance))) continue;
                    var latestKill = Math.Max(
                        hist.KillMs.GetValueOrDefault((c.WorldId, c.MobId, c.Instance)),
                        timerKills.GetValueOrDefault((c.WorldId, c.MobId, c.Instance)));
                    if (c.SeenMs > latestKill + ALiveKillGraceMs &&
                        c.SeenMs >= cutoffMs && c.SeenMs <= nowMs + KillClockSkewMs)
                    {
                        results.Add(new(c.MobId, c.WorldId, c.WorldName, c.TerritoryId, c.Instance, c.Position,
                            DateTimeOffset.FromUnixTimeMilliseconds(c.SeenMs).UtcDateTime, "A", null));
                    }
                }
            }
            return results;
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("读取雀巢 A 怪历史超时。", ex);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("无法识别雀巢 A 怪历史数据。", ex);
        }
        finally
        {
            Volatile.Write(ref pendingALive, 0);
        }
    }

    private async Task<Dictionary<(uint WorldId, uint MobId, uint Instance), long>> FetchATimerKillsAsync(
        uint[] selectedWorlds, DateTimeOffset now, CancellationToken token)
    {
        var dcs = selectedWorlds.Select(CnWorldCatalog.ResolveDataCenter).Where(s => s.Length > 0).Distinct().ToArray();
        var dcSlug = dcs.Length == 1 ? CnWorldCatalog.ResolveNestDcSlug(dcs[0]) : null;
        var cacheKey = dcSlug ?? "all";

        lock (_aLiveCacheLock)
        {
            if (_aTimersCache.TryGetValue("all", out var allHit) &&
                now >= allHit.CheckedAt && now - allHit.CheckedAt < ATimersCacheTtl)
                return allHit.KillsMs;
            if (_aTimersCache.TryGetValue(cacheKey, out var hit) &&
                now >= hit.CheckedAt && now - hit.CheckedAt < ATimersCacheTtl)
                return hit.KillsMs;
            if (now < _aLiveBackoffUntil)
                throw new InvalidOperationException("雀巢限流，已跳过历史补全");
        }

        var uri = dcSlug != null ? $"{ATimersBase}&dc={dcSlug}" : $"{ATimersBase}&all_worlds=1";
        var bytes = await GetALiveBytesAsync(uri, token).ConfigureAwait(false);
        var parsed = ParseATimerKills(bytes, _utcNow());
        var checkedAt = _utcNow();
        lock (_aLiveCacheLock)
        {
            _aTimersCache[cacheKey] = (checkedAt, parsed);
        }
        return parsed;
    }

    private async Task<AWorldHistoryCache> FetchAWorldHistoryAsync(
        uint worldId, string worldLabel, long fromMs, CancellationToken token)
    {
        var now = _utcNow();
        lock (_aLiveCacheLock)
        {
            if (_aWorldHistoryCache.TryGetValue(worldLabel, out var hit) &&
                now >= hit.CheckedAt && now - hit.CheckedAt < AWorldHistoryCacheTtl)
                return hit.Entry;
            if (now < _aLiveBackoffUntil)
                throw new InvalidOperationException("雀巢限流，已跳过历史补全");
        }

        var merged = new AWorldHistoryCache(new(), new(), new(), new());
        var offset = 0;
        for (var page = 0; page < ALiveHistoryMaxPages; page++)
        {
            var uri = FormattableString.Invariant(
                $"{ALiveHistoryBase}&world={Uri.EscapeDataString(worldLabel)}&from={fromMs}&offset={offset}&limit={ALiveHistoryPageLimit}");
            var bytes = await GetALiveBytesAsync(uri, token).ConfigureAwait(false);
            var (pageCount, hasMore, lastAtMs) = ParseALiveHistoryPage(bytes, worldLabel, worldId, merged);
            if (pageCount == 0) break;
            offset += pageCount;
            if (lastAtMs > 0 && lastAtMs < fromMs) break;
            if (!hasMore || pageCount < ALiveHistoryPageLimit) break;
        }

        var checkedAt = _utcNow();
        lock (_aLiveCacheLock)
        {
            _aWorldHistoryCache[worldLabel] = (checkedAt, merged);
            if (_aWorldHistoryCache.Count > 32)
            {
                var expired = _aWorldHistoryCache.Where(kv => checkedAt - kv.Value.CheckedAt >= AWorldHistoryCacheTtl * 2)
                    .Select(kv => kv.Key).ToArray();
                foreach (var k in expired) _aWorldHistoryCache.Remove(k);
            }
        }
        return merged;
    }

    private async Task<byte[]> GetALiveBytesAsync(string uri, CancellationToken token)
    {
        if (_sharedCache != null)
        {
            try
            {
                var (bytes, _) = await _sharedCache.GetNestBytesAsync(uri, cacheTtl: null, token).ConfigureAwait(false);
                return bytes;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch
            {
                var until = _sharedCache.IsNestPaused ? _sharedCache.NestPausedUntil : _utcNow() + NetworkFailureBackoff;
                lock (_aLiveCacheLock)
                {
                    if (_aLiveBackoffUntil < until) _aLiveBackoffUntil = until;
                }
                throw;
            }
        }
        try
        {
            using var response = await client!.GetAsync(uri, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                var now = _utcNow();
                var fallback = response.StatusCode == HttpStatusCode.TooManyRequests ? 60 : 30;
                var header = response.Headers.RetryAfter;
                var delay = header?.Delta ?? TimeSpan.FromSeconds(fallback);
                var until = header?.Date ?? (delay < TimeSpan.FromMinutes(10) ? now + delay : now + TimeSpan.FromSeconds(fallback));
                lock (_aLiveCacheLock)
                {
                    if (_aLiveBackoffUntil < until) _aLiveBackoffUntil = until;
                }
                throw new InvalidOperationException("雀巢限流或维护中，已跳过历史补全");
            }
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return bytes;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch
        {
            var until = _utcNow() + NetworkFailureBackoff;
            lock (_aLiveCacheLock)
            {
                if (_aLiveBackoffUntil < until) _aLiveBackoffUntil = until;
            }
            throw;
        }
    }

    internal static Dictionary<(uint WorldId, uint MobId, uint Instance), long> ParseATimerKills(
        ReadOnlyMemory<byte> bytes, DateTimeOffset utcNow)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Text(root, "region") != "cn" ||
            Text(root, "rank") != "A" ||
            !root.TryGetProperty("results", out var mobs) || mobs.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("雀巢未返回有效的 A 怪计时数据。");

        var maxAllowedMs = utcNow.ToUnixTimeMilliseconds() + 60_000;
        var kills = new Dictionary<(uint WorldId, uint MobId, uint Instance), long>();
        foreach (var mob in mobs.EnumerateArray())
        {
            if (mob.ValueKind != JsonValueKind.Object || Text(mob, "type") != "hunt" || Text(mob, "rank") != "A")
                continue;
            if ((!Id(mob, "id", out var mobId) && !Id(mob, "rawId", out mobId)) || mobId == 0)
                continue;
            if (!mob.TryGetProperty("worlds", out var worlds) || worlds.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var entry in worlds.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object ||
                    !entry.TryGetProperty("world", out var wObj) || wObj.ValueKind != JsonValueKind.Object)
                    continue;
                if (!Id(wObj, "id", out var worldId) || worldId == 0) continue;
                if (!entry.TryGetProperty("timers", out var timers) || timers.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var tm in timers.EnumerateArray())
                {
                    if (tm.ValueKind != JsonValueKind.Object) continue;
                    var rawInst = Text(tm, "instance");
                    uint inst = 0;
                    if (rawInst != "")
                    {
                        if (!Id(tm, "instance", out inst) || inst > 9) continue;
                    }
                    else if (tm.TryGetProperty("instance", out var instEl) && instEl.ValueKind == JsonValueKind.Number)
                    {
                        if (!instEl.TryGetUInt32(out inst) || inst > 9) continue;
                    }
                    var killIso = Text(tm, "last_killed_at");
                    if (string.IsNullOrWhiteSpace(killIso) ||
                        !DateTimeOffset.TryParse(killIso, CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
                        continue;
                    var killMs = dto.ToUnixTimeMilliseconds();
                    if (killMs <= 0 || killMs > maxAllowedMs) continue;
                    var key = (worldId, mobId, inst);
                    if (!kills.TryGetValue(key, out var prev) || killMs > prev)
                        kills[key] = killMs;
                }
            }
        }
        return kills;
    }

    internal static (int RowCount, bool HasMore, long LastAtMs) ParseALiveHistoryPage(
        ReadOnlyMemory<byte> bytes, string expectedLabel, uint expectedWorldId, AWorldHistoryCache target)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "history" || Text(root, "region") != "cn" ||
            !root.TryGetProperty("results", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("雀巢未返回有效的 A 怪历史记录。");
        if (root.TryGetProperty("world", out var wProp) && wProp.ValueKind == JsonValueKind.String &&
            !string.Equals(wProp.GetString(), expectedLabel, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("雀巢返回的服务器与请求不匹配。");

        var hasMore = root.TryGetProperty("hasMore", out var hm) && hm.ValueKind == JsonValueKind.True;
        var count = 0;
        long lastAtMs = 0;
        foreach (var row in rows.EnumerateArray())
        {
            count++;
            if (row.ValueKind != JsonValueKind.Object) continue;
            Timestamp(row, "endedAt", out var endedAt);
            Timestamp(row, "lastUpdated", out var updatedAt);
            var rowStamp = endedAt > 0 ? endedAt : updatedAt;
            if (rowStamp > 0) lastAtMs = rowStamp;

            if (Text(row, "type") != "hunt" || Text(row, "rank") != "A" ||
                !Id(row, "rawId", out var mobId) || mobId == 0 ||
                !Id(row, "worldId", out var worldId) || worldId != expectedWorldId ||
                !Id(row, "territoryId", out var territoryId) || territoryId == 0 ||
                Text(row, "worldName") is not { Length: > 0 and <= 32 } worldName || string.IsNullOrWhiteSpace(worldName))
                continue;

            uint inst = 0;
            if (Text(row, "instance") != "" && (!Id(row, "instance", out inst) || inst > 9)) continue;
            float x = 0, y = 0;
            var hasCoord = Number(row, "x", out x) && x is >= 1 and <= 100 &&
                           Number(row, "y", out y) && y is >= 1 and <= 100;
            var reason = Text(row, "endedReason")?.Trim().ToLowerInvariant() ?? "";
            var finished = row.TryGetProperty("isFinished", out var finProp) && finProp.ValueKind == JsonValueKind.True;

            if (reason == "killed")
            {
                if (rowStamp > 0)
                {
                    var kKey = (worldId, mobId, inst);
                    if (!target.KillMs.TryGetValue(kKey, out var prevK) || rowStamp > prevK)
                        target.KillMs[kKey] = rowStamp;
                    var dKey = (worldId, mobId, territoryId, inst);
                    if (!target.KillDetails.TryGetValue(dKey, out var prevD) || rowStamp > prevD.KilledMs)
                        target.KillDetails[dKey] = new(worldId, worldName, mobId, territoryId, inst, rowStamp);
                }
                continue;
            }

            if (reason == "missing")
            {
                var ts = updatedAt > 0 ? updatedAt : endedAt;
                if (ts > 0 && hasCoord)
                {
                    var key = (worldId, mobId, territoryId, inst);
                    if (!target.Missing.TryGetValue(key, out var prevM) || ts > prevM.SeenMs)
                        target.Missing[key] = new(mobId, worldId, worldName, territoryId, inst, new(x, y), ts, false);
                }
                continue;
            }

            if (!finished && reason == "" && updatedAt > 0 && hasCoord)
            {
                var key = (worldId, mobId, territoryId, inst);
                if (!target.Live.TryGetValue(key, out var prevL) || updatedAt > prevL.SeenMs)
                    target.Live[key] = new(mobId, worldId, worldName, territoryId, inst, new(x, y), updatedAt, true);
            }
        }
        return (count, hasMore, lastAtMs);
    }

    private static string? Text(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Timestamp(JsonElement row, string key, out long value)
    {
        value = 0;
        return row.TryGetProperty(key, out var number) && number.ValueKind == JsonValueKind.Number &&
               number.TryGetInt64(out value) && value > 0;
    }

    // The board's IDs and coordinates are normally strings, but HP is numeric.
    private static bool Id(JsonElement row, string key, out uint value)
    {
        value = 0;
        if (!row.TryGetProperty(key, out var number)) return false;
        return number.ValueKind == JsonValueKind.Number ? number.TryGetUInt32(out value) :
            number.ValueKind == JsonValueKind.String && uint.TryParse(number.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool Number(JsonElement row, string key, out float value)
    {
        value = 0;
        if (!row.TryGetProperty(key, out var number)) return false;
        return number.ValueKind == JsonValueKind.Number ? number.TryGetSingle(out value) :
            number.ValueKind == JsonValueKind.String && float.TryParse(number.GetString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    public void Dispose() => client?.Dispose();
}
