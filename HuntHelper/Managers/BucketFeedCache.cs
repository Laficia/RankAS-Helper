using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Managers;

public readonly record struct BearHuntMapFetchResult(
    JsonDocument? Doc,
    bool FromCache,
    bool RateLimited);

/// <summary>
/// Shared in-memory HTTP JSON cache used by Narrow-rift, AFK S-rank and Kirlirger tabs.
/// Enforces polite low-load access to both Bear Tracker (2 concurrent max, paced delay,
/// RateLimit-Remaining reserve &gt;= 6, 429/503/network circuit-breaker, 15-minute TTL) and Nest
/// (3 concurrent max, 15-minute dynamic TTL, 6-hour static zone TTL, 30s manual-refresh cooldown).
/// Cache entries are evicted early only when a kill is observed locally or via a newer upstream anchor_at.
/// </summary>
public sealed class BucketFeedCache : IDisposable
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan ManualRefreshMinInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultBearPacingDelay = TimeSpan.FromMilliseconds(400);
    private const int MaxConcurrentNestRequests = 3;
    private const int MaxConcurrentBearRequests = 2;
    private const int BearPoliteReserveRemaining = 6; // Keep >=30% of Bear's 20/min budget untouched
    private static readonly TimeSpan NestRequestTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan BearRequestTimeout = TimeSpan.FromSeconds(5);
    private const int BearNetworkFailurePauseSeconds = 15;

    private static readonly JsonSerializerOptions BearJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed record Entry(byte[] Bytes, DateTimeOffset FetchedAt);
    private sealed record BearFetchOutcome(byte[]? Bytes, bool RateLimited);

    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _ttl;
    private readonly TimeSpan _minManualInterval;
    private readonly TimeSpan _bearPacingDelay;
    private readonly SemaphoreSlim _nestGate = new(MaxConcurrentNestRequests, MaxConcurrentNestRequests);
    private readonly SemaphoreSlim _bearGate = new(MaxConcurrentBearRequests, MaxConcurrentBearRequests);
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _keyEpochs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(uint MobId, string WorldName, uint DisplayInst), long> _lastAnchors = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<byte[]?>>> _inflightGet = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<BearFetchOutcome>>> _inflightBear = new(StringComparer.Ordinal);
    private readonly object _bearRateLock = new();
    private DateTimeOffset _bearPausedUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _nextBearSlotUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    public BucketFeedCache(
        HttpMessageHandler? handler = null,
        Func<DateTimeOffset>? utcNow = null,
        TimeSpan? ttl = null,
        TimeSpan? minManualInterval = null,
        TimeSpan? bearPacingDelay = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _ttl = ttl ?? DefaultTtl;
        _minManualInterval = minManualInterval ?? ManualRefreshMinInterval;
        _bearPacingDelay = bearPacingDelay ?? (handler != null ? TimeSpan.Zero : DefaultBearPacingDelay);
        _http = new HttpClient(handler ?? new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 8 * 1024 * 1024,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("RankA-helper/1.0");
    }

    public bool IsBearPaused
    {
        get
        {
            lock (_bearRateLock)
                return _utcNow() < _bearPausedUntil;
        }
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
        var effectiveTtl = ttlOverride ?? _ttl;
        if (age >= TimeSpan.Zero && (age < effectiveTtl && !forceRefresh || forceRefresh && age < _minManualInterval))
        {
            doc = TryParse(cached.Bytes);
            return doc != null;
        }
        return false;
    }

    public async Task<(JsonDocument? Doc, bool FromCache)> GetJsonOptionalAsync(
        string url, bool forceRefresh, CancellationToken token, TimeSpan? ttlOverride = null)
    {
        if (TryGetCachedJson(url, forceRefresh, out var hit, ttlOverride))
            return (hit, true);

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
        uint mobId, uint territoryId, string huntKey, string worldName, string worldLabel, uint displayInst, long anchorMs)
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
                InvalidateWorldPointCache(territoryId, huntKey, worldName, worldLabel);
                return true;
            }
        }
    }

    /// <summary>
    /// Evicts cached data for a single S-rank kill observed locally (in-game death / Sonar / S-train).
    /// Returns true if any cached entry was removed.
    /// </summary>
    public bool InvalidateMobDeath(
        uint mobId, uint territoryId, string huntKey, string worldName, string worldLabel = "", bool invalidateTimers = true)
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
        if (InvalidateWorldPointCache(territoryId, huntKey, worldName, worldLabel))
            removed = true;
        return removed;
    }

    private bool InvalidateWorldPointCache(uint territoryId, string huntKey, string worldName, string worldLabel)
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
                    MatchesBearHuntKey(k, huntKey, worldName))
                {
                    removed |= EvictKey(k);
                }
                continue;
            }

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

    private static bool MatchesBearHuntKey(string cacheKey, string huntKey, string worldName)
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
        return age >= TimeSpan.Zero && (age < _ttl && !forceRefresh || forceRefresh && age < _minManualInterval);
    }

    public static string BuildBearCacheKey(string endpointUrl, string huntName, string worldName) =>
        $"bear|{endpointUrl}|{huntName}|{worldName}";

    private async Task<byte[]?> FetchBytesCoreAsync(string url, Lazy<Task<byte[]?>> owner)
    {
        var acquired = false;
        var startEpoch = ReadKeyEpoch(url);
        try
        {
            await _nestGate.WaitAsync().ConfigureAwait(false);
            acquired = true;
            using var timeoutCts = new CancellationTokenSource(NestRequestTimeout);
            using var resp = await _http.GetAsync(url, timeoutCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
            if (bytes.Length == 0) return null;
            using (JsonDocument.Parse(bytes)) { }
            if (ReadKeyEpoch(url) == startEpoch)
                _entries[url] = new Entry(bytes, _utcNow());
            return bytes;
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
            if (ReadKeyEpoch(cacheKey) == startEpoch)
                _entries[cacheKey] = new Entry(bytes, _utcNow());
            return new(bytes, RateLimited: false);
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
