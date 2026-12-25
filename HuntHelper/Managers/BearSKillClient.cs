using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Managers;

internal readonly record struct BearSKillRecord(
    string WorldName,
    uint MobId,
    uint TerritoryId,
    uint Instance,
    DateTime KilledUtc);

/// <summary>
/// Polite read-only batch client for Bear Tracker's /api/lastDeathTimers endpoint.
/// Queries all S-rank and spawned SS-rank last death times for the requested worlds in a single POST,
/// with anonymous CSRF session reuse, 2-minute per-world cache, 45-second global throttle, and 429/503 backoff.
/// </summary>
internal sealed partial class BearSKillClient : IDisposable
{
    private static readonly Uri Tracker = new("https://tracker.beartoolkit.com/");
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(300);
    private static readonly TimeSpan GlobalCooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(30);

    private static readonly Dictionary<string, (uint MobId, uint TerritoryId)> BearSSMapLookup =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // 7.0 Dawntrail — Arch Aethereater (13406)
            ["Arch Aethereater Urqopacha"] = (HuntMobMarkerPalette.SSArchAethereaterId, 1187),
            ["Arch Aethereater Kozama'uka"] = (HuntMobMarkerPalette.SSArchAethereaterId, 1188),
            ["Arch Aethereater Yak T'el"] = (HuntMobMarkerPalette.SSArchAethereaterId, 1189),
            ["Arch Aethereater Shaaloani"] = (HuntMobMarkerPalette.SSArchAethereaterId, 1190),
            ["Arch Aethereater Heritage Found"] = (HuntMobMarkerPalette.SSArchAethereaterId, 1191),
            ["Arch Aethereater Living Memory"] = (HuntMobMarkerPalette.SSArchAethereaterId, 1192),

            // 6.0 Endwalker — Ker (10615)
            ["Ker Labyrinthos"] = (HuntMobMarkerPalette.SSKerId, 956),
            ["Ker Thavnair"] = (HuntMobMarkerPalette.SSKerId, 957),
            ["Ker Garlemald"] = (HuntMobMarkerPalette.SSKerId, 958),
            ["Ker Mare Lamentorum"] = (HuntMobMarkerPalette.SSKerId, 959),
            ["Ker Ultima Thule"] = (HuntMobMarkerPalette.SSKerId, 960),
            ["Ker Elpis"] = (HuntMobMarkerPalette.SSKerId, 961),

            // 5.0 Shadowbringers — Forgiven Rebellion (8915)
            ["Forgiven Rebellion Lakeland"] = (HuntMobMarkerPalette.SSForgivenRebellionId, 813),
            ["Forgiven Rebellion Kholusia"] = (HuntMobMarkerPalette.SSForgivenRebellionId, 814),
            ["Forgiven Rebellion Amh Araeng"] = (HuntMobMarkerPalette.SSForgivenRebellionId, 815),
            ["Forgiven Rebellion Il Mheg"] = (HuntMobMarkerPalette.SSForgivenRebellionId, 816),
            ["Forgiven Rebellion The Rak'tika Greatwood"] = (HuntMobMarkerPalette.SSForgivenRebellionId, 817),
            ["Forgiven Rebellion The Tempest"] = (HuntMobMarkerPalette.SSForgivenRebellionId, 818),
        };

    private readonly HttpClient _client;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, (DateTimeOffset CheckedAt, IReadOnlyList<BearSKillRecord> Records)> _cache =
        new(StringComparer.Ordinal);
    private DateTimeOffset _nextRequest;
    private string? _csrfToken;
    private bool _disposed;

    internal BearSKillClient() : this(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = true,
        CookieContainer = new CookieContainer(),
        AutomaticDecompression = DecompressionMethods.All
    }) { }

    internal BearSKillClient(HttpMessageHandler handler, Func<DateTimeOffset>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(BucketFeedCache.DefaultUserAgent);
    }

    internal async Task<IReadOnlyList<BearSKillRecord>> QueryKillsAsync(
        IReadOnlyCollection<string> worldNames,
        IReadOnlyDictionary<string, uint> mobIdByEnglishName,
        CancellationToken token)
    {
        var wanted = worldNames.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct(StringComparer.Ordinal).Take(40).ToHashSet(StringComparer.Ordinal);
        if (wanted.Count == 0) return [];

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var now = _utcNow();
            var expired = wanted.Where(w => !_cache.TryGetValue(w, out var prior) ||
                now < prior.CheckedAt || now - prior.CheckedAt >= CacheTtl).ToHashSet(StringComparer.Ordinal);

            if (expired.Count > 0 && now >= _nextRequest)
            {
                _nextRequest = now.Add(GlobalCooldown);
                try
                {
                    var fetched = await FetchBatchAsync(expired, mobIdByEnglishName, token).ConfigureAwait(false);
                    var checkedAt = _utcNow();
                    foreach (var world in expired)
                        _cache[world] = (checkedAt, fetched.Where(r => r.WorldName == world).ToArray());
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    var until = _utcNow().Add(FailureBackoff);
                    if (_nextRequest < until) _nextRequest = until;
                    throw;
                }
            }

            var combined = new List<BearSKillRecord>();
            foreach (var world in wanted)
                if (_cache.TryGetValue(world, out var entry))
                    combined.AddRange(entry.Records);
            return combined;
        }
        finally
        {
            if (!_disposed) _gate.Release();
        }
    }

    private async Task<List<BearSKillRecord>> FetchBatchAsync(
        HashSet<string> worlds,
        IReadOnlyDictionary<string, uint> mobIdByEnglishName,
        CancellationToken token)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await EnsureSessionAsync(token).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Tracker, "api/lastDeathTimers"));
            request.Headers.Referrer = new Uri(Tracker, "srank");
            request.Headers.Add("X-CSRFToken", _csrfToken);
            request.Content = new StringContent(
                JsonSerializer.Serialize(new { QueryDeathTimers = worlds, RankType = "sRank" }),
                Encoding.UTF8, "application/json");
            using var response = await _client.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Forbidden && attempt == 0)
            {
                _csrfToken = null;
                continue;
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                var until = ReadRetryAt(response, response.StatusCode == HttpStatusCode.TooManyRequests ? 60 : 30);
                if (_nextRequest < until) _nextRequest = until;
                throw new InvalidOperationException("熊站限流或维护中，已跳过熊站");
            }
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"熊站查询失败（HTTP {(int)response.StatusCode}）");

            var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(bytes);
            return ParseDeathTimers(doc.RootElement, worlds, mobIdByEnglishName, _utcNow());
        }
        throw new InvalidOperationException("熊站会话验证失败");
    }

    [GeneratedRegex("""<input\b(?=[^>]*\bname\s*=\s*["']csrfmiddlewaretoken["'])(?=[^>]*\bvalue\s*=\s*["']([^"']+)["'])[^>]*>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CsrfField();

    private async Task EnsureSessionAsync(CancellationToken token)
    {
        if (_csrfToken != null) return;
        using var page = await _client.GetAsync(Tracker, token).ConfigureAwait(false);
        if (page.StatusCode == HttpStatusCode.TooManyRequests || (int)page.StatusCode >= 500)
        {
            var until = ReadRetryAt(page, page.StatusCode == HttpStatusCode.TooManyRequests ? 60 : 30);
            if (_nextRequest < until) _nextRequest = until;
            throw new InvalidOperationException("熊站限流或维护中");
        }
        if (!page.IsSuccessStatusCode)
            throw new InvalidOperationException($"无法连接熊站（HTTP {(int)page.StatusCode}）");
        var html = await page.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        var match = CsrfField().Match(html);
        if (!match.Success) throw new InvalidOperationException("熊站未返回会话令牌");
        _csrfToken = WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private DateTimeOffset ReadRetryAt(HttpResponseMessage response, int fallbackSeconds = 60)
    {
        var now = _utcNow();
        var header = response.Headers.RetryAfter;
        var delay = header?.Delta ?? TimeSpan.FromSeconds(fallbackSeconds);
        return header?.Date ?? (delay < TimeSpan.FromMinutes(10) ? now + delay : now + TimeSpan.FromSeconds(fallbackSeconds));
    }

    internal static List<BearSKillRecord> ParseDeathTimers(
        JsonElement root,
        IReadOnlySet<string> worlds,
        IReadOnlyDictionary<string, uint> mobIdByEnglishName,
        DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("timers", out var timers) ||
            timers.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("熊站未返回计时列表。");

        var latest = new Dictionary<(string World, uint MobId, uint TerritoryId, uint Instance), DateTime>();
        var maxSeconds = (decimal)(now.ToUnixTimeMilliseconds() / 1000.0 + 30.0);

        foreach (var timer in timers.EnumerateArray())
        {
            if (timer.ValueKind != JsonValueKind.Object ||
                !ReadString(timer, "worldName", out var world) ||
                !worlds.Contains(world) ||
                !ReadString(timer, "huntName", out var huntName))
                continue;

            // Only trust genuine kill reports, never maintenance resets or missing/unconfirmed timers.
            if (!timer.TryGetProperty("isMaint", out var maint) || maint.ValueKind != JsonValueKind.False)
                continue;
            if (!timer.TryGetProperty("missingCounter", out var missing) ||
                missing.ValueKind != JsonValueKind.Number ||
                !missing.TryGetDecimal(out var missingCount) ||
                missingCount != 0)
                continue;
            if (!timer.TryGetProperty("lastDeathTime", out var death) ||
                death.ValueKind != JsonValueKind.Number ||
                !death.TryGetDecimal(out var seconds) ||
                seconds <= 0 || seconds > maxSeconds)
                continue;

            if (!TryResolveHunt(huntName, mobIdByEnglishName, out var mobId, out var territoryId, out var instance))
                continue;

            if (ReadString(timer, "huntKey", out var huntKey) && !string.IsNullOrWhiteSpace(huntKey))
            {
                if (TryResolveHunt(huntKey, mobIdByEnglishName, out var keyMobId, out var keyTerritory, out var keyInstance))
                {
                    if (keyMobId != mobId || (territoryId != 0 && keyTerritory != 0 && keyTerritory != territoryId))
                        continue;
                    if (instance != 0 && keyInstance != 0 && keyInstance != instance)
                        continue;
                    instance = Math.Max(instance, keyInstance);
                    if (territoryId == 0) territoryId = keyTerritory;
                }
            }

            var killedUtc = DateTimeOffset.FromUnixTimeMilliseconds((long)decimal.Truncate(seconds * 1000m)).UtcDateTime;
            var key = (world, mobId, territoryId, instance);
            if (!latest.TryGetValue(key, out var prev) || killedUtc > prev)
                latest[key] = killedUtc;
        }

        return latest.Select(kv => new BearSKillRecord(kv.Key.World, kv.Key.MobId, kv.Key.TerritoryId, kv.Key.Instance, kv.Value)).ToList();
    }

    internal static bool TryResolveHunt(
        string rawName,
        IReadOnlyDictionary<string, uint> mobIdByEnglishName,
        out uint mobId,
        out uint territoryId,
        out uint instance)
    {
        mobId = 0;
        territoryId = 0;
        instance = 0;
        var trimmed = rawName.Trim();
        if (trimmed.Length == 0) return false;

        var baseName = trimmed;
        if (trimmed.Length >= 3 && trimmed[^2] == ' ' && trimmed[^1] is >= '1' and <= '9')
        {
            var candidateBase = trimmed[..^2].TrimEnd();
            if (BearSSMapLookup.ContainsKey(candidateBase) || mobIdByEnglishName.ContainsKey(candidateBase))
            {
                baseName = candidateBase;
                instance = (uint)(trimmed[^1] - '0');
            }
        }

        if (BearSSMapLookup.TryGetValue(baseName, out var ss))
        {
            mobId = ss.MobId;
            territoryId = ss.TerritoryId;
            return true;
        }

        if (mobIdByEnglishName.TryGetValue(baseName, out var id) && id != 0 && !HuntMobMarkerPalette.IsSSMinion(id))
        {
            mobId = id;
            territoryId = 0;
            return true;
        }

        return false;
    }

    private static bool ReadString(JsonElement row, string name, out string text)
    {
        text = string.Empty;
        if (!row.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.String) return false;
        text = field.GetString() ?? string.Empty;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _client.Dispose();
        _gate.Dispose();
    }
}
