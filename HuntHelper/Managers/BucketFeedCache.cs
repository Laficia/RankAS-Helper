using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Managers;

public readonly record struct BearHuntMapFetchResult(
    JsonDocument? Doc,
    bool FromCache,
    bool RateLimited);

public readonly record struct PointCenterCacheSummary(
    bool HasTimers,
    int TimerWorldCount,
    int BearPointCount,
    int SingleLockedCount,
    int NestObsGroupCount,
    int CooldownSeconds,
    bool BearPaused,
    bool NestPaused);

/// <summary>
/// Shared in-memory (with optional disk persistence for shared timers) HTTP JSON cache used by Point Center
/// and NestLiveReader. Enforces polite low-load access to both Bear Tracker (1 concurrent max, 1s paced delay,
/// RateLimit-Remaining reserve &gt;= 6, 429/503/network circuit-breaker, 25-minute TTL) and Nest
/// (2 concurrent max, 800ms paced delay, 429/5xx/network circuit-breaker, 25-minute dynamic TTL,
/// 5-minute manual-refresh cooldown).
/// </summary>
public sealed partial class BucketFeedCache : IDisposable
{
    public static readonly string DefaultUserAgent = BuildUserAgent();
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(25);
    public static readonly TimeSpan SinglePointBearTtl = TimeSpan.FromHours(2);
    public static readonly TimeSpan ManualRefreshMinInterval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DefaultBearPacingDelay = TimeSpan.FromMilliseconds(1500);
    public static readonly TimeSpan DefaultNestPacingDelay = TimeSpan.FromMilliseconds(1500);
    public const string DefaultBearTrackerRoot = "https://tracker.beartoolkit.com/";
    private const int MaxConcurrentNestRequests = 1;
    private const int MaxConcurrentBearRequests = 1;
    private const int BearPoliteReserveRemaining = 8; // Keep >=40% of Bear's 20/min budget untouched
    private static readonly TimeSpan NestRequestTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan BearRequestTimeout = TimeSpan.FromSeconds(8);
    private const int BearNetworkFailurePauseSeconds = 30;
    private const int NestNetworkFailurePauseSeconds = 30;
    private const int SharedBearColdMaxTokens = 6;
    private static readonly TimeSpan SharedBearColdRefillInterval = TimeSpan.FromSeconds(15);
    private const string SharedTimersDiskNeedle = "/api/hunts/timers?tracker=1&all_worlds=1&rank=S";
    private const string BearTimersDiskPrefix = "bear-timers|";
    private const string BearHuntMapDiskPrefix = "bear|";
    private const string NestObsDiskPrefix = "nest-obs|";

    private static string BuildUserAgent()
    {
        var ver = typeof(BucketFeedCache).Assembly.GetName().Version;
        var verText = ver != null ? ver.ToString(ver.Build >= 0 ? (ver.Revision >= 0 ? 4 : 3) : 2) : "1.0";
        return $"RankA-helper/{verText} (+https://github.com/Laficia/RankAS-Helper)";
    }

    private static readonly JsonSerializerOptions BearJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed record Entry(byte[] Bytes, DateTimeOffset FetchedAt, bool IsSinglePoint = false, IReadOnlySet<string>? CoveredWorlds = null);
    private sealed record BearFetchOutcome(byte[]? Bytes, bool RateLimited, bool IsSinglePoint = false, IReadOnlySet<string>? CoveredWorlds = null);
    private sealed record PersistedCache(Dictionary<string, PersistedEntry> Entries);
    private sealed record PersistedEntry(string Base64Bytes, long FetchedAtUnixMs, string[]? CoveredWorlds = null);

    [GeneratedRegex("""<input\b(?=[^>]*\bname\s*=\s*["']csrfmiddlewaretoken["'])(?=[^>]*\bvalue\s*=\s*["']([^"']+)["'])[^>]*>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearCsrfRegex();

    private readonly HttpClient _http;
    private readonly CookieContainer _bearCookies = new();
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _ttl;
    private readonly TimeSpan _minManualInterval;
    private readonly TimeSpan _bearPacingDelay;
    private readonly TimeSpan _nestPacingDelay;
    private readonly string? _diskCachePath;
    private readonly SemaphoreSlim _nestGate = new(MaxConcurrentNestRequests, MaxConcurrentNestRequests);
    private readonly SemaphoreSlim _bearGate = new(MaxConcurrentBearRequests, MaxConcurrentBearRequests);
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _keyEpochs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(uint MobId, string WorldName, uint DisplayInst), long> _lastAnchors = new();
    private readonly ConcurrentDictionary<(uint MobId, string WorldName, uint DisplayInst), long> _localSKills = new();
    private readonly ConcurrentDictionary<uint, System.Collections.Generic.IReadOnlyList<NestDirectSpotService.ParsedObservation>> _localObsSnapshot = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<byte[]?>>> _inflightGet = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<BearFetchOutcome>>> _inflightBear = new(StringComparer.Ordinal);
    private readonly object _bearRateLock = new();
    private readonly object _nestRateLock = new();
    private readonly object _diskLock = new();
    private string? _bearCsrfToken;
    private DateTimeOffset _bearPausedUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _nextBearSlotUtc = DateTimeOffset.MinValue;
    private double _bearColdTokens = SharedBearColdMaxTokens;
    private DateTimeOffset _bearColdLastRefillUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _nestPausedUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _nextNestSlotUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    /// <summary>Optional zero-traffic provider returning local Sonar S/SS kill timestamps (mobId, worldName, instance, killedMs).</summary>
    public Func<System.Collections.Generic.IReadOnlyList<(uint MobId, string WorldName, uint Instance, long KilledMs)>>? LocalSKillsProvider { get; set; }

    /// <summary>Optional zero-traffic provider returning local Sonar A/B observations for a territory.</summary>
    public Func<uint, System.Collections.Generic.IReadOnlyList<NestDirectSpotService.ParsedObservation>>? LocalObservationsProvider { get; set; }

    /// <summary>Records a locally observed S-rank kill (e.g. from Sonar chat/tracker) and returns its timestamp for Point Center overrides.</summary>
    public void RecordLocalSKill(uint mobId, string worldName, uint displayInst, long killedMs)
    {
        if (mobId == 0 || string.IsNullOrEmpty(worldName) || killedMs <= 0) return;
        var key = (mobId, worldName, displayInst);
        while (true)
        {
            if (!_localSKills.TryGetValue(key, out var prev))
            {
                if (_localSKills.TryAdd(key, killedMs)) return;
                continue;
            }
            if (killedMs <= prev) return;
            if (_localSKills.TryUpdate(key, killedMs, prev)) return;
        }
    }

    public long GetLatestLocalSKillMs(uint mobId, string worldName, uint displayInst)
    {
        // Match exact instance so a kill on line 1 never falsely marks line 2 Cooling on multi-instance maps.
        return _localSKills.TryGetValue((mobId, worldName, displayInst), out var exact) ? exact : 0;
    }

    public System.Collections.Generic.IReadOnlyList<NestDirectSpotService.ParsedObservation> ReadLocalObservations(uint territoryId) =>
        _localObsSnapshot.TryGetValue(territoryId, out var cached) ? cached : [];

    /// <summary>Captures local Sonar A/B observations into a thread-safe snapshot. Must be called on the game thread.</summary>
    public void RefreshLocalObservationsOnGameThread(System.Collections.Generic.IReadOnlyCollection<uint> territoryIds)
    {
        var provider = LocalObservationsProvider;
        if (provider == null) return;
        try
        {
            foreach (var tid in territoryIds)
            {
                var rows = provider(tid);
                _localObsSnapshot[tid] = rows ?? [];
            }
        }
        catch
        {
            // Local Sonar read is strictly best-effort and must never break Point Center.
        }
    }

    /// <summary>Captures local Sonar S/SS kills into the thread-safe kill table. Must be called on the game thread.</summary>
    public void RefreshLocalSKillsFromProvider()
    {
        try
        {
            var rows = LocalSKillsProvider?.Invoke();
            if (rows == null) return;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                RecordLocalSKill(r.MobId, r.WorldName, r.Instance, r.KilledMs);
            }
        }
        catch
        {
            // Local Sonar read is strictly best-effort and must never break Point Center.
        }
    }

    public BucketFeedCache(
        HttpMessageHandler? handler = null,
        Func<DateTimeOffset>? utcNow = null,
        TimeSpan? ttl = null,
        TimeSpan? minManualInterval = null,
        TimeSpan? bearPacingDelay = null,
        TimeSpan? nestPacingDelay = null,
        string? diskCachePath = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _ttl = ttl ?? DefaultTtl;
        _minManualInterval = minManualInterval ?? ManualRefreshMinInterval;
        _bearPacingDelay = bearPacingDelay ?? (handler != null ? TimeSpan.Zero : DefaultBearPacingDelay);
        _nestPacingDelay = nestPacingDelay ?? (handler != null ? TimeSpan.Zero : DefaultNestPacingDelay);
        _diskCachePath = string.IsNullOrWhiteSpace(diskCachePath) ? null : diskCachePath;
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = true,
            CookieContainer = _bearCookies,
            AllowAutoRedirect = false,
        })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 8 * 1024 * 1024,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(DefaultUserAgent);
        if (_diskCachePath != null)
            LoadDiskCache();
    }

    public bool IsBearPaused
    {
        get
        {
            lock (_bearRateLock)
                return _utcNow() < _bearPausedUntil;
        }
    }

    /// <summary>
    /// Shared cross-tab Bear Tracker cold-query token bucket (6 burst max, +1 token every 15s)
    /// so switching DCs, toggling "include 3h", or clicking all 4 AFK zone cards never multiplies the budget.
    /// </summary>
    public bool TryConsumeColdBearToken()
    {
        lock (_bearRateLock)
        {
            var now = _utcNow();
            if (now < _bearPausedUntil) return false;
            if (_bearColdLastRefillUtc == DateTimeOffset.MinValue)
            {
                _bearColdLastRefillUtc = now;
            }
            else if (now > _bearColdLastRefillUtc)
            {
                var elapsed = now - _bearColdLastRefillUtc;
                var refill = elapsed.TotalSeconds / SharedBearColdRefillInterval.TotalSeconds;
                if (refill > 0)
                {
                    _bearColdTokens = Math.Min(SharedBearColdMaxTokens, _bearColdTokens + refill);
                    _bearColdLastRefillUtc = now;
                }
            }
            if (_bearColdTokens < 1.0) return false;
            _bearColdTokens -= 1.0;
            return true;
        }
    }

    public bool IsNestPaused
    {
        get
        {
            lock (_nestRateLock)
                return _utcNow() < _nestPausedUntil;
        }
    }

    public DateTimeOffset NestPausedUntil
    {
        get
        {
            lock (_nestRateLock)
                return _nestPausedUntil;
        }
    }

    public void PauseNestFor(int seconds)
    {
        var clamped = Math.Clamp(seconds, 5, 600);
        var until = _utcNow().AddSeconds(clamped);
        lock (_nestRateLock)
        {
            if (until > _nestPausedUntil)
                _nestPausedUntil = until;
        }
    }

    public void PauseNestUntil(DateTimeOffset until)
    {
        var now = _utcNow();
        var maxUntil = now.AddSeconds(600);
        var clamped = until > maxUntil ? maxUntil : until;
        if (clamped <= now) return;
        lock (_nestRateLock)
        {
            if (clamped > _nestPausedUntil)
                _nestPausedUntil = clamped;
        }
    }

    /// <summary>
    /// Shared paced Nest GET returning raw bytes (used by NestLiveReader so snapshot/history/kill
    /// endpoints share one concurrency gate, pacing interval, and 429/5xx circuit breaker with Point Center).
    /// When cacheTtl is specified, fresh entries are reused without hitting the network.
    /// </summary>
    public async Task<(byte[] Bytes, bool FromCache)> GetNestBytesAsync(
        string url, TimeSpan? cacheTtl, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (cacheTtl is { } ttl && ttl > TimeSpan.Zero && _entries.TryGetValue(url, out var cached))
        {
            var age = _utcNow() - cached.FetchedAt;
            if (age >= TimeSpan.Zero && age < ttl)
                return (cached.Bytes, true);
        }

        if (IsNestPaused)
            throw new InvalidOperationException("雀巢限流或维护中，已跳过雀巢");

        await _nestGate.WaitAsync(token).ConfigureAwait(false);
        var startEpoch = ReadKeyEpoch(url);
        try
        {
            await WaitNestPacingSlotAsync(token).ConfigureAwait(false);
            if (IsNestPaused)
                throw new InvalidOperationException("雀巢限流或维护中，已跳过雀巢");

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Accept.ParseAdd("application/json");
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(NestRequestTimeout);
            using var resp = await _http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            if (resp.StatusCode == HttpStatusCode.TooManyRequests || (int)resp.StatusCode >= 500)
            {
                PauseNestFor(ReadRetrySeconds(resp, resp.StatusCode == HttpStatusCode.TooManyRequests ? 60 : 30));
                throw new InvalidOperationException("雀巢限流或维护中，已跳过雀巢");
            }

            resp.EnsureSuccessStatusCode();
            var bytes = await resp.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (bytes.Length == 0)
                throw new InvalidDataException("雀巢返回空内容。");
            if (cacheTtl is { } storeTtl && storeTtl > TimeSpan.Zero && ReadKeyEpoch(url) == startEpoch)
            {
                _entries[url] = new Entry(bytes, _utcNow());
                PersistIfEligible(url);
            }
            return (bytes, false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            PauseNestFor(NestNetworkFailurePauseSeconds);
            throw new TimeoutException("读取雀巢超时。");
        }
        catch (HttpRequestException)
        {
            PauseNestFor(NestNetworkFailurePauseSeconds);
            throw;
        }
        finally
        {
            try { _nestGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task WaitNestPacingSlotAsync(CancellationToken token = default)
    {
        if (_nestPacingDelay <= TimeSpan.Zero) return;
        TimeSpan wait = TimeSpan.Zero;
        lock (_nestRateLock)
        {
            var now = _utcNow();
            if (_nextNestSlotUtc > now)
            {
                wait = _nextNestSlotUtc - now;
                _nextNestSlotUtc = _nextNestSlotUtc + _nestPacingDelay;
            }
            else
            {
                _nextNestSlotUtc = now + _nestPacingDelay;
            }
        }
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, token).ConfigureAwait(false);
    }

    /// <summary>Returns remaining seconds before a manual force-refresh is allowed for this cache key (0 if ready).</summary>
    public int GetManualRefreshCooldownSeconds(string key)
    {
        if (!_entries.TryGetValue(key, out var cached)) return 0;
        var age = _utcNow() - cached.FetchedAt;
        if (age < TimeSpan.Zero || age >= _minManualInterval) return 0;
        return Math.Max(1, (int)Math.Ceiling((_minManualInterval - age).TotalSeconds));
    }

    public bool TryGetCachedJson(string key, bool forceRefresh, out JsonDocument? doc, TimeSpan? ttlOverride = null)
    {
        doc = null;
        if (!_entries.TryGetValue(key, out var cached)) return false;
        var age = _utcNow() - cached.FetchedAt;
        var effectiveTtl = cached.IsSinglePoint ? SinglePointBearTtl : (ttlOverride ?? _ttl);
        if (age >= TimeSpan.Zero && (age < effectiveTtl && !forceRefresh || forceRefresh && age < _minManualInterval))
        {
            doc = TryParse(cached.Bytes);
            return doc != null;
        }
        return false;
    }

    /// <summary>Reads any cached JSON (even older than TTL) without making any HTTP request.</summary>
    public bool TryGetCachedJsonAnyAge(string key, out JsonDocument? doc, out DateTimeOffset fetchedAt)
    {
        doc = null;
        fetchedAt = DateTimeOffset.MinValue;
        if (!_entries.TryGetValue(key, out var cached)) return false;
        doc = TryParse(cached.Bytes);
        if (doc == null) return false;
        fetchedAt = cached.FetchedAt;
        return true;
    }

    public async Task<(JsonDocument? Doc, bool FromCache)> GetJsonOptionalAsync(
        string url, bool forceRefresh, CancellationToken token, TimeSpan? ttlOverride = null)
    {
        if (TryGetCachedJson(url, forceRefresh, out var hit, ttlOverride))
            return (hit, true);

        if (IsNestPaused)
        {
            if (_entries.TryGetValue(url, out var pausedStale))
                return (TryParse(pausedStale.Bytes), true);
            return (null, false);
        }

        // Allocate the dictionary slot before invoking the async factory so synchronous completions always remove their own entry.
        var entry = _inflightGet.GetOrAdd(url, u =>
        {
            Lazy<Task<byte[]?>>? created = null;
            created = new Lazy<Task<byte[]?>>(() => FetchBytesCoreAsync(u, created!), LazyThreadSafetyMode.ExecutionAndPublication);
            return created;
        });
        var task = entry.Value;
        byte[]? bytes;
        try
        {
            bytes = await task.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            bytes = null;
        }

        if (bytes != null)
            return (TryParse(bytes), false);

        // Graceful degradation: reuse stale cache on transient network error rather than blanking the UI.
        if (_entries.TryGetValue(url, out var stale))
            return (TryParse(stale.Bytes), true);

        return (null, false);
    }

    public async Task<(JsonDocument Doc, bool FromCache)> GetJsonRequiredAsync(
        string url, bool forceRefresh, CancellationToken token, TimeSpan? ttlOverride = null)
    {
        var (doc, fromCache) = await GetJsonOptionalAsync(url, forceRefresh, token, ttlOverride).ConfigureAwait(false);
        if (doc == null)
            throw new InvalidOperationException("无法连接到上游点位接口，请稍后重试");
        return (doc, fromCache);
    }

    /// <summary>
    /// Tracks the latest known kill anchor timestamp for a mob/world/instance.
    /// When a newer anchor_at arrives from upstream timers (indicating a new kill),
    /// only that world's Bear and matching Nest history/snapshot entries are evicted.
    /// </summary>
    public bool RecordAnchorAndDetectNewKill(
        uint mobId, uint territoryId, string huntKey, string worldName, string worldLabel, uint displayInst, long anchorMs, bool bearOnly = false)
    {
        if (mobId == 0 || string.IsNullOrEmpty(worldName) || anchorMs <= 0) return false;
        var key = (mobId, worldName, displayInst);
        while (true)
        {
            if (!_lastAnchors.TryGetValue(key, out var prev))
            {
                if (_lastAnchors.TryAdd(key, anchorMs)) return false;
                continue;
            }
            if (anchorMs <= prev + 60_000L) return false;
            if (_lastAnchors.TryUpdate(key, anchorMs, prev))
            {
                InvalidateWorldPointCache(territoryId, huntKey, worldName, worldLabel, bearOnly: bearOnly, displayInst: displayInst);
                return true;
            }
        }
    }

    /// <summary>
    /// Evicts cached Bear point data for a single S-rank kill observed locally (in-game death / Sonar / S-train).
    /// Never evicts shared Nest /timers or /snapshot caches so kills cannot trigger a client-wide Nest refetch storm.
    /// Returns true if any cached entry was removed.
    /// </summary>
    public bool InvalidateMobDeath(
        uint mobId, uint territoryId, string huntKey, string worldName, string worldLabel = "", bool invalidateTimers = false, uint? displayInst = null)
    {
        var removed = false;
        if (invalidateTimers && mobId != 0)
        {
            var timerNeedle = $"/api/hunts/mobs/{mobId}/timers";
            foreach (var k in _entries.Keys)
            {
                if (k.Contains(timerNeedle, StringComparison.OrdinalIgnoreCase))
                    removed |= EvictKey(k);
            }
        }
        if (InvalidateWorldPointCache(territoryId, huntKey, worldName, worldLabel, bearOnly: !invalidateTimers, displayInst: displayInst))
            removed = true;
        return removed;
    }

    private bool InvalidateWorldPointCache(uint territoryId, string huntKey, string worldName, string worldLabel, bool bearOnly = false, uint? displayInst = null)
    {
        var removed = false;
        var bearPrefix = string.IsNullOrEmpty(huntKey) ? null : $"|{huntKey}";
        var worldSuffix = string.IsNullOrEmpty(worldName) ? null : $"|{worldName}";
        var terrNeedle = territoryId != 0 ? $"territory={territoryId}&" : null;

        foreach (var k in _entries.Keys)
        {
            if (k.StartsWith("bear|", StringComparison.Ordinal))
            {
                if (bearPrefix != null && worldSuffix != null &&
                    k.EndsWith(worldSuffix, StringComparison.Ordinal) &&
                    MatchesBearHuntKey(k, huntKey, worldName, displayInst))
                {
                    removed |= EvictKey(k);
                }
                continue;
            }

            if (bearOnly) continue;

            if (k.Contains("/api/hunts/snapshot?", StringComparison.OrdinalIgnoreCase))
            {
                removed |= EvictKey(k);
                continue;
            }

            if (terrNeedle != null &&
                k.Contains("/api/hunts/history?", StringComparison.OrdinalIgnoreCase) &&
                k.Contains(terrNeedle, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrEmpty(worldLabel) || UrlContainsWorldLabel(k, worldLabel)))
            {
                removed |= EvictKey(k);
            }
        }
        return removed;
    }

    private static bool MatchesBearHuntKey(string cacheKey, string huntKey, string worldName, uint? displayInst = null)
    {
        // Format: bear|{endpointUrl}|{huntName}|{worldName}
        // huntName is either "{huntKey}" or "{huntKey} {instance}"
        var needle = $"|{huntKey}";
        var idx = cacheKey.IndexOf(needle, StringComparison.Ordinal);
        if (idx < 0) return false;
        var tail = cacheKey.AsSpan(idx + needle.Length);
        var expectedSuffix = $"|{worldName}";
        if (!tail.EndsWith(expectedSuffix, StringComparison.Ordinal)) return false;
        var between = tail[..^expectedSuffix.Length];
        if (displayInst is > 0)
            return between.Length == 2 && between[0] == ' ' && between[1] == (char)('0' + displayInst.Value);
        if (displayInst is 0)
            return between.Length == 0;
        if (between.Length == 0) return true;
        return between.Length >= 2 && between[0] == ' ' && char.IsAsciiDigit(between[1]);
    }

    private static bool UrlContainsWorldLabel(string url, string worldLabel)
    {
        var idx = url.IndexOf("worlds=", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return true;
        var start = idx + 7;
        var end = url.IndexOf('&', start);
        var value = end >= 0 ? url.AsSpan(start, end - start) : url.AsSpan(start);
        foreach (var part in value.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(part, worldLabel, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private bool EvictKey(string key)
    {
        _keyEpochs.AddOrUpdate(key, 1, (_, v) => v + 1);
        return _entries.TryRemove(key, out _);
    }

    private long ReadKeyEpoch(string key) => _keyEpochs.TryGetValue(key, out var e) ? e : 0L;

    /// <summary>
    /// Polite read-only POST to Bear Tracker /public/huntmap. Honors RateLimit-Remaining reserve,
    /// pauses immediately on 429/503 or low remaining budget, coalesces concurrent callers, and caches for 15 minutes.
    /// </summary>
    public async Task<BearHuntMapFetchResult> PostBearHuntMapAsync(
        string endpointUrl, string huntName, string worldName, bool forceRefresh, CancellationToken token)
    {
        var cacheKey = BuildBearCacheKey(endpointUrl, huntName, worldName);
        if (TryGetCachedJson(cacheKey, forceRefresh, out var hit))
            return new(hit, FromCache: true, RateLimited: false);

        if (IsBearPaused)
        {
            if (_entries.TryGetValue(cacheKey, out var stalePaused))
                return new(TryParse(stalePaused.Bytes), FromCache: true, RateLimited: true);
            return new(null, FromCache: false, RateLimited: true);
        }

        var entry = _inflightBear.GetOrAdd(cacheKey, k =>
        {
            Lazy<Task<BearFetchOutcome>>? created = null;
            created = new Lazy<Task<BearFetchOutcome>>(() => FetchBearCoreAsync(endpointUrl, k, huntName, worldName, created!), LazyThreadSafetyMode.ExecutionAndPublication);
            return created;
        });
        var task = entry.Value;
        BearFetchOutcome outcome;
        try
        {
            outcome = await task.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            outcome = new(null, false);
        }

        if (outcome.Bytes != null)
            return new(TryParse(outcome.Bytes), FromCache: false, RateLimited: outcome.RateLimited);

        if (_entries.TryGetValue(cacheKey, out var stale))
            return new(TryParse(stale.Bytes), FromCache: true, RateLimited: outcome.RateLimited);

        return new(null, FromCache: false, RateLimited: outcome.RateLimited);
    }

    public bool HasFreshBearCache(string endpointUrl, string huntName, string worldName, bool forceRefresh)
    {
        var cacheKey = BuildBearCacheKey(endpointUrl, huntName, worldName);
        if (!_entries.TryGetValue(cacheKey, out var cached)) return false;
        var age = _utcNow() - cached.FetchedAt;
        var effectiveTtl = cached.IsSinglePoint ? SinglePointBearTtl : _ttl;
        return age >= TimeSpan.Zero && (age < effectiveTtl && !forceRefresh || forceRefresh && age < _minManualInterval);
    }

    public static string BuildBearCacheKey(string endpointUrl, string huntName, string worldName) =>
        $"bear|{endpointUrl}|{huntName}|{worldName}";

    public static string BuildBearTimersCacheKey(string trackerRootUrl) =>
        $"{BearTimersDiskPrefix}{trackerRootUrl.TrimEnd('/')}";

    private static bool IsPersistableKey(string key) =>
        key.Contains(SharedTimersDiskNeedle, StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith(BearTimersDiskPrefix, StringComparison.Ordinal) ||
        key.StartsWith(BearHuntMapDiskPrefix, StringComparison.Ordinal) ||
        key.StartsWith(NestObsDiskPrefix, StringComparison.Ordinal);

    public bool TryGetPersistedBytes(string key, out byte[] bytes, out DateTimeOffset fetchedAt)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            bytes = entry.Bytes;
            fetchedAt = entry.FetchedAt;
            return true;
        }
        bytes = [];
        fetchedAt = DateTimeOffset.MinValue;
        return false;
    }

    public void SavePersistedBytes(string key, byte[] bytes, DateTimeOffset fetchedAt)
    {
        if (string.IsNullOrEmpty(key) || bytes.Length == 0) return;
        _entries[key] = new Entry(bytes, fetchedAt);
        PersistIfEligible(key);
    }

    public PointCenterCacheSummary GetPointCenterCacheSummary(string trackerRootUrl)
    {
        var now = _utcNow();
        var bearKey = !string.IsNullOrEmpty(trackerRootUrl) ? BuildBearTimersCacheKey(trackerRootUrl) : "";
        var hasTimers = false;
        var timerWorlds = 0;
        var cooldown = 0;
        if (bearKey.Length > 0 && _entries.TryGetValue(bearKey, out var tEntry))
        {
            hasTimers = true;
            timerWorlds = tEntry.CoveredWorlds?.Count ?? 0;
            cooldown = GetManualRefreshCooldownSeconds(bearKey);
        }
        var bearPts = 0;
        var singleLocked = 0;
        var nestGroups = 0;
        foreach (var kv in _entries)
        {
            var age = now - kv.Value.FetchedAt;
            if (age < TimeSpan.Zero || age >= SinglePointBearTtl) continue;
            if (kv.Key.StartsWith(BearHuntMapDiskPrefix, StringComparison.Ordinal))
            {
                bearPts++;
                if (kv.Value.IsSinglePoint) singleLocked++;
            }
            else if (kv.Key.StartsWith(NestObsDiskPrefix, StringComparison.Ordinal) && age < _ttl)
            {
                nestGroups++;
            }
            else if (!hasTimers && kv.Key.Contains(SharedTimersDiskNeedle, StringComparison.OrdinalIgnoreCase))
            {
                hasTimers = true;
                cooldown = Math.Max(cooldown, GetManualRefreshCooldownSeconds(kv.Key));
            }
        }
        return new PointCenterCacheSummary(hasTimers, timerWorlds, bearPts, singleLocked, nestGroups, cooldown, IsBearPaused, IsNestPaused);
    }

    private static bool DetectSingleBearPoint(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("spawnPoints", out var arr) ||
                arr.ValueKind != JsonValueKind.Array)
                return false;
            var openCount = 0;
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (item.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.True) continue;
                openCount++;
                if (openCount > 1) return false;
            }
            return openCount == 1;
        }
        catch { return false; }
    }

    /// <summary>
    /// Batch-fetches Bear Tracker /api/lastDeathTimers for all requested worlds in ONE POST.
    /// Shares the 1-concurrent gate, 1.5s pacing delay, CSRF session, circuit-breaker, covered-world merge,
    /// and 25-min disk cache across Point Center and S-train kill verification.
    /// </summary>
    public async Task<BearHuntMapFetchResult> PostBearLastDeathTimersAsync(
        string trackerRootUrl, IReadOnlyCollection<string> worldNames, bool forceRefresh, CancellationToken token, TimeSpan? maxAgeOverride = null)
    {
        var worlds = worldNames.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct(StringComparer.Ordinal).Take(40).ToArray();
        if (worlds.Length == 0) return new(null, FromCache: false, RateLimited: false);

        var cacheKey = BuildBearTimersCacheKey(trackerRootUrl);
        var effectiveTtl = maxAgeOverride ?? _ttl;
        var missingWorlds = worlds;

        if (_entries.TryGetValue(cacheKey, out var cached))
        {
            var age = _utcNow() - cached.FetchedAt;
            var covered = cached.CoveredWorlds;
            var coversAll = covered != null && worlds.All(covered.Contains);
            var isFresh = age >= TimeSpan.Zero && (age < effectiveTtl && !forceRefresh || forceRefresh && age < _minManualInterval);
            if (isFresh && coversAll)
                return new(TryParse(cached.Bytes), FromCache: true, RateLimited: false);
            // Global manual-refresh cooldown prevents rapid back-to-back calls across Point Center & S-train verify.
            if (age >= TimeSpan.Zero && age < _minManualInterval && coversAll)
                return new(TryParse(cached.Bytes), FromCache: true, RateLimited: false);
            if (isFresh && covered != null && covered.Count > 0)
            {
                var diff = worlds.Where(w => !covered.Contains(w)).ToArray();
                if (diff.Length > 0) missingWorlds = diff;
            }
        }

        if (IsBearPaused)
        {
            if (_entries.TryGetValue(cacheKey, out var stalePaused))
                return new(TryParse(stalePaused.Bytes), FromCache: true, RateLimited: true);
            return new(null, FromCache: false, RateLimited: true);
        }

        var fetchWorlds = missingWorlds;
        var inflightKey = fetchWorlds.Length == worlds.Length
            ? cacheKey
            : $"{cacheKey}|{string.Join(",", fetchWorlds.OrderBy(w => w, StringComparer.Ordinal))}";

        var entry = _inflightBear.GetOrAdd(inflightKey, _ =>
        {
            Lazy<Task<BearFetchOutcome>>? created = null;
            created = new Lazy<Task<BearFetchOutcome>>(() => FetchBearTimersCoreAsync(trackerRootUrl, cacheKey, inflightKey, fetchWorlds, created!), LazyThreadSafetyMode.ExecutionAndPublication);
            return created;
        });
        BearFetchOutcome outcome;
        try
        {
            outcome = await entry.Value.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { outcome = new(null, false); }

        if (outcome.Bytes != null)
            return new(TryParse(outcome.Bytes), FromCache: false, RateLimited: outcome.RateLimited);
        if (_entries.TryGetValue(cacheKey, out var stale))
            return new(TryParse(stale.Bytes), FromCache: true, RateLimited: outcome.RateLimited);
        return new(null, FromCache: false, RateLimited: outcome.RateLimited);
    }

    private static HashSet<string> ExtractBearTimerWorlds(byte[] bytes)
    {
        var worlds = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("timers", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return worlds;
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("worldName", out var w) && w.ValueKind == JsonValueKind.String)
                {
                    var name = w.GetString();
                    if (!string.IsNullOrWhiteSpace(name)) worlds.Add(name);
                }
            }
        }
        catch { }
        return worlds;
    }

    private static byte[] MergeBearTimersBytes(byte[] existingBytes, IReadOnlySet<string> fetchedWorlds, byte[] newBytes)
    {
        try
        {
            using var oldDoc = JsonDocument.Parse(existingBytes);
            using var newDoc = JsonDocument.Parse(newBytes);
            if (oldDoc.RootElement.ValueKind != JsonValueKind.Object || newDoc.RootElement.ValueKind != JsonValueKind.Object ||
                !oldDoc.RootElement.TryGetProperty("timers", out var oldArr) || oldArr.ValueKind != JsonValueKind.Array ||
                !newDoc.RootElement.TryGetProperty("timers", out var newArr) || newArr.ValueKind != JsonValueKind.Array)
                return newBytes;

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                writer.WriteStartObject();
                writer.WritePropertyName("timers");
                writer.WriteStartArray();
                foreach (var item in oldArr.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object &&
                        item.TryGetProperty("worldName", out var w) && w.ValueKind == JsonValueKind.String &&
                        w.GetString() is { } wn && fetchedWorlds.Contains(wn))
                        continue;
                    item.WriteTo(writer);
                }
                foreach (var item in newArr.EnumerateArray())
                    item.WriteTo(writer);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            return ms.ToArray();
        }
        catch
        {
            return newBytes;
        }
    }

    private async Task<BearFetchOutcome> FetchBearTimersCoreAsync(
        string trackerRootUrl, string cacheKey, string inflightKey, string[] worlds, Lazy<Task<BearFetchOutcome>> owner)
    {
        var acquired = false;
        var startEpoch = ReadKeyEpoch(cacheKey);
        var rootUri = new Uri(trackerRootUrl.TrimEnd('/') + "/");
        try
        {
            if (_disposed) return new(null, RateLimited: false);
            await _bearGate.WaitAsync().ConfigureAwait(false);
            acquired = true;
            if (_disposed) return new(null, RateLimited: false);
            if (IsBearPaused) return new(null, RateLimited: true);
            await WaitBearPacingSlotAsync().ConfigureAwait(false);
            if (_disposed) return new(null, RateLimited: false);
            if (IsBearPaused) return new(null, RateLimited: true);

            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (_bearCsrfToken == null)
                {
                    using var pageCts = new CancellationTokenSource(BearRequestTimeout);
                    using var page = await _http.GetAsync(rootUri, pageCts.Token).ConfigureAwait(false);
                    UpdateBearRateLimitBudget(page);
                    if (page.StatusCode == HttpStatusCode.TooManyRequests || (int)page.StatusCode >= 500)
                    {
                        PauseBearFor(ReadRetrySeconds(page, page.StatusCode == HttpStatusCode.TooManyRequests ? 60 : 30));
                        return new(null, RateLimited: true);
                    }
                    if (!page.IsSuccessStatusCode) return new(null, RateLimited: false);
                    var html = await page.Content.ReadAsStringAsync(pageCts.Token).ConfigureAwait(false);
                    var m = BearCsrfRegex().Match(html);
                    if (!m.Success) return new(null, RateLimited: false);
                    _bearCsrfToken = WebUtility.HtmlDecode(m.Groups[1].Value);
                    if (IsBearPaused) return new(null, RateLimited: true);
                    await WaitBearPacingSlotAsync().ConfigureAwait(false);
                    if (_disposed) return new(null, RateLimited: false);
                    if (IsBearPaused) return new(null, RateLimited: true);
                }

                using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(rootUri, "api/lastDeathTimers"));
                req.Headers.Referrer = new Uri(rootUri, "srank");
                req.Headers.Add("X-CSRFToken", _bearCsrfToken);
                req.Content = new StringContent(
                    JsonSerializer.Serialize(new { QueryDeathTimers = worlds, RankType = "sRank" }, BearJsonOptions),
                    Encoding.UTF8, "application/json");
                using var timeoutCts = new CancellationTokenSource(BearRequestTimeout);
                using var resp = await _http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
                UpdateBearRateLimitBudget(resp);

                if (resp.StatusCode == HttpStatusCode.Forbidden && attempt == 0)
                {
                    _bearCsrfToken = null;
                    if (IsBearPaused) return new(null, RateLimited: true);
                    await WaitBearPacingSlotAsync().ConfigureAwait(false);
                    if (_disposed || IsBearPaused) return new(null, RateLimited: IsBearPaused);
                    continue;
                }
                if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    PauseBearFor(ReadRetrySeconds(resp, 60));
                    return new(null, RateLimited: true);
                }
                if ((int)resp.StatusCode >= 500)
                {
                    PauseBearFor(ReadRetrySeconds(resp, 30));
                    return new(null, RateLimited: true);
                }
                if (!resp.IsSuccessStatusCode) return new(null, RateLimited: false);

                var bytes = await resp.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
                if (bytes.Length == 0) return new(null, RateLimited: false);
                using (JsonDocument.Parse(bytes)) { }

                var fetchedSet = new HashSet<string>(worlds, StringComparer.Ordinal);
                var mergedBytes = bytes;
                var mergedCovered = fetchedSet;
                var now = _utcNow();
                if (ReadKeyEpoch(cacheKey) == startEpoch)
                {
                    if (_entries.TryGetValue(cacheKey, out var prior) && prior.CoveredWorlds != null &&
                        now >= prior.FetchedAt && now - prior.FetchedAt < _ttl &&
                        prior.CoveredWorlds.Any(w => !fetchedSet.Contains(w)))
                    {
                        mergedBytes = MergeBearTimersBytes(prior.Bytes, fetchedSet, bytes);
                        mergedCovered = new HashSet<string>(prior.CoveredWorlds, StringComparer.Ordinal);
                        mergedCovered.UnionWith(fetchedSet);
                    }
                    _entries[cacheKey] = new Entry(mergedBytes, now, IsSinglePoint: false, CoveredWorlds: mergedCovered);
                    PersistIfEligible(cacheKey);
                }
                return new(mergedBytes, RateLimited: false, CoveredWorlds: mergedCovered);
            }
            return new(null, RateLimited: false);
        }
        catch (OperationCanceledException) when (!_disposed)
        {
            PauseBearFor(BearNetworkFailurePauseSeconds);
            return new(null, RateLimited: false);
        }
        catch (HttpRequestException) when (!_disposed)
        {
            PauseBearFor(BearNetworkFailurePauseSeconds);
            return new(null, RateLimited: false);
        }
        catch { return new(null, RateLimited: false); }
        finally
        {
            if (acquired) { try { _bearGate.Release(); } catch (ObjectDisposedException) { } }
            _inflightBear.TryRemove(new System.Collections.Generic.KeyValuePair<string, Lazy<Task<BearFetchOutcome>>>(inflightKey, owner));
        }
    }

    private async Task WaitBearPacingSlotAsync(CancellationToken token = default)
    {
        if (_bearPacingDelay <= TimeSpan.Zero) return;
        TimeSpan wait = TimeSpan.Zero;
        lock (_bearRateLock)
        {
            var now = _utcNow();
            if (_nextBearSlotUtc > now)
            {
                wait = _nextBearSlotUtc - now;
                _nextBearSlotUtc = _nextBearSlotUtc + _bearPacingDelay;
            }
            else
            {
                _nextBearSlotUtc = now + _bearPacingDelay;
            }
        }
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, token).ConfigureAwait(false);
    }

    private async Task<byte[]?> FetchBytesCoreAsync(string url, Lazy<Task<byte[]?>> owner)
    {
        var acquired = false;
        var startEpoch = ReadKeyEpoch(url);
        try
        {
            await _nestGate.WaitAsync().ConfigureAwait(false);
            acquired = true;
            if (IsNestPaused) return null;
            await WaitNestPacingSlotAsync().ConfigureAwait(false);
            if (IsNestPaused) return null;

            using var timeoutCts = new CancellationTokenSource(NestRequestTimeout);
            using var resp = await _http.GetAsync(url, timeoutCts.Token).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                PauseNestFor(ReadRetrySeconds(resp, fallbackSeconds: 60));
                return null;
            }
            if ((int)resp.StatusCode >= 500)
            {
                PauseNestFor(ReadRetrySeconds(resp, fallbackSeconds: 30));
                return null;
            }
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
            if (bytes.Length == 0) return null;
            using (JsonDocument.Parse(bytes)) { }
            if (ReadKeyEpoch(url) == startEpoch)
            {
                _entries[url] = new Entry(bytes, _utcNow());
                PersistIfEligible(url);
            }
            return bytes;
        }
        catch (OperationCanceledException) when (!_disposed)
        {
            PauseNestFor(NestNetworkFailurePauseSeconds);
            return null;
        }
        catch (HttpRequestException) when (!_disposed)
        {
            PauseNestFor(NestNetworkFailurePauseSeconds);
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (acquired)
            {
                try { _nestGate.Release(); } catch (ObjectDisposedException) { }
            }
            _inflightGet.TryRemove(new System.Collections.Generic.KeyValuePair<string, Lazy<Task<byte[]?>>>(url, owner));
        }
    }

    private void LoadDiskCache()
    {
        if (_diskCachePath == null || !File.Exists(_diskCachePath)) return;
        try
        {
            var json = File.ReadAllText(_diskCachePath, Encoding.UTF8);
            var data = JsonSerializer.Deserialize<PersistedCache>(json);
            if (data?.Entries == null) return;
            var now = _utcNow();
            foreach (var (url, item) in data.Entries)
            {
                if (!IsPersistableKey(url)) continue;
                var fetchedAt = DateTimeOffset.FromUnixTimeMilliseconds(item.FetchedAtUnixMs);
                var age = now - fetchedAt;
                if (age < TimeSpan.Zero || age >= SinglePointBearTtl || string.IsNullOrEmpty(item.Base64Bytes)) continue;
                var bytes = Convert.FromBase64String(item.Base64Bytes);
                if (bytes.Length == 0) continue;
                using (JsonDocument.Parse(bytes)) { }
                var isSingle = url.StartsWith(BearHuntMapDiskPrefix, StringComparison.Ordinal) && DetectSingleBearPoint(bytes);
                IReadOnlySet<string>? coveredWorlds = null;
                if (url.StartsWith(BearTimersDiskPrefix, StringComparison.Ordinal))
                {
                    coveredWorlds = item.CoveredWorlds is { Length: > 0 } cw
                        ? new HashSet<string>(cw, StringComparer.Ordinal)
                        : ExtractBearTimerWorlds(bytes);
                }
                _entries[url] = new Entry(bytes, fetchedAt, isSingle, coveredWorlds);
            }
        }
        catch
        {
            // Ignore unreadable disk cache; normal network fetch will populate it.
        }
    }

    private void PersistIfEligible(string url)
    {
        if (_diskCachePath == null || !IsPersistableKey(url)) return;
        lock (_diskLock)
        {
            try
            {
                var dir = Path.GetDirectoryName(_diskCachePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var now = _utcNow();
                var map = new Dictionary<string, PersistedEntry>(StringComparer.Ordinal);
                foreach (var kv in _entries)
                {
                    if (!IsPersistableKey(kv.Key)) continue;
                    var age = now - kv.Value.FetchedAt;
                    if (age < TimeSpan.Zero || age >= SinglePointBearTtl) continue;
                    map[kv.Key] = new PersistedEntry(
                        Convert.ToBase64String(kv.Value.Bytes),
                        kv.Value.FetchedAt.ToUnixTimeMilliseconds(),
                        kv.Value.CoveredWorlds is { Count: > 0 } cw ? cw.ToArray() : null);
                }
                if (map.Count == 0)
                {
                    if (File.Exists(_diskCachePath)) File.Delete(_diskCachePath);
                    return;
                }
                var payload = new PersistedCache(map);
                var tmp = _diskCachePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(payload), Encoding.UTF8);
                File.Move(tmp, _diskCachePath, overwrite: true);
            }
            catch
            {
                // Disk persistence is best-effort only.
            }
        }
    }

    private async Task<BearFetchOutcome> FetchBearCoreAsync(string endpointUrl, string cacheKey, string huntName, string worldName, Lazy<Task<BearFetchOutcome>> owner)
    {
        var acquired = false;
        var startEpoch = ReadKeyEpoch(cacheKey);
        try
        {
            await _bearGate.WaitAsync().ConfigureAwait(false);
            acquired = true;

            if (IsBearPaused)
                return new(null, RateLimited: true);

            if (_bearPacingDelay > TimeSpan.Zero)
            {
                TimeSpan wait = TimeSpan.Zero;
                lock (_bearRateLock)
                {
                    var now = _utcNow();
                    if (_nextBearSlotUtc > now)
                    {
                        wait = _nextBearSlotUtc - now;
                        _nextBearSlotUtc = _nextBearSlotUtc + _bearPacingDelay;
                    }
                    else
                    {
                        _nextBearSlotUtc = now + _bearPacingDelay;
                    }
                }
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait).ConfigureAwait(false);
                if (IsBearPaused)
                    return new(null, RateLimited: true);
            }

            using var content = new StringContent(
                JsonSerializer.Serialize(new { HuntName = huntName, WorldName = worldName }, BearJsonOptions),
                Encoding.UTF8, "application/json");
            using var timeoutCts = new CancellationTokenSource(BearRequestTimeout);
            using var resp = await _http.PostAsync(endpointUrl, content, timeoutCts.Token).ConfigureAwait(false);

            UpdateBearRateLimitBudget(resp);

            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                PauseBearFor(ReadRetrySeconds(resp, fallbackSeconds: 60));
                return new(null, RateLimited: true);
            }

            if ((int)resp.StatusCode >= 500)
            {
                PauseBearFor(ReadRetrySeconds(resp, fallbackSeconds: 30));
                return new(null, RateLimited: true);
            }

            if (!resp.IsSuccessStatusCode)
                return new(null, RateLimited: false);

            var bytes = await resp.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
            if (bytes.Length == 0)
                return new(null, RateLimited: false);

            using (JsonDocument.Parse(bytes)) { }
            var isSingle = DetectSingleBearPoint(bytes);
            if (ReadKeyEpoch(cacheKey) == startEpoch)
            {
                _entries[cacheKey] = new Entry(bytes, _utcNow(), isSingle);
                PersistIfEligible(cacheKey);
            }
            return new(bytes, RateLimited: false, IsSinglePoint: isSingle);
        }
        catch (OperationCanceledException) when (!_disposed)
        {
            PauseBearFor(BearNetworkFailurePauseSeconds);
            return new(null, RateLimited: false);
        }
        catch (HttpRequestException) when (!_disposed)
        {
            PauseBearFor(BearNetworkFailurePauseSeconds);
            return new(null, RateLimited: false);
        }
        catch
        {
            return new(null, RateLimited: false);
        }
        finally
        {
            if (acquired)
            {
                try { _bearGate.Release(); } catch (ObjectDisposedException) { }
            }
            _inflightBear.TryRemove(new System.Collections.Generic.KeyValuePair<string, Lazy<Task<BearFetchOutcome>>>(cacheKey, owner));
        }
    }

    private void UpdateBearRateLimitBudget(HttpResponseMessage resp)
    {
        var rem = TryReadIntHeader(resp, "RateLimit-Remaining") ?? TryReadIntHeader(resp, "X-RateLimit-Remaining");
        if (rem is { } remaining && remaining <= BearPoliteReserveRemaining)
        {
            var resetSec = ReadRetrySeconds(resp, fallbackSeconds: 45);
            PauseBearFor(resetSec);
        }
    }

    private void PauseBearFor(int seconds)
    {
        var clamped = Math.Clamp(seconds, 5, 180);
        var until = _utcNow().AddSeconds(clamped);
        lock (_bearRateLock)
        {
            if (until > _bearPausedUntil)
                _bearPausedUntil = until;
        }
    }

    private int ReadRetrySeconds(HttpResponseMessage resp, int fallbackSeconds)
    {
        var reset = TryReadIntHeader(resp, "RateLimit-Reset") ?? TryReadIntHeader(resp, "X-RateLimit-Reset");
        if (reset is > 0 and <= 300) return reset.Value + 1;
        if (resp.Headers.RetryAfter?.Delta is { } delta)
            return Math.Max(5, (int)Math.Ceiling(delta.TotalSeconds));
        if (resp.Headers.RetryAfter?.Date is { } date)
            return Math.Max(5, (int)Math.Ceiling((date - _utcNow()).TotalSeconds));
        return fallbackSeconds;
    }

    private static int? TryReadIntHeader(HttpResponseMessage resp, string name)
    {
        if (!resp.Headers.TryGetValues(name, out var values)) return null;
        var first = values.FirstOrDefault();
        return int.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    private static JsonDocument? TryParse(byte[] bytes)
    {
        try { return JsonDocument.Parse(bytes); }
        catch { return null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
        _nestGate.Dispose();
        _bearGate.Dispose();
    }
}
