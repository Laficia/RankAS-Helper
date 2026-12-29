using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HuntHelper.Utilities;

namespace HuntHelper.Managers;

/// <summary>
/// Bear-first, Nest-fallback S-rank timer and spawn-point engine.
/// - Timers: 1 shared GET (/api/hunts/timers?tracker=1&amp;all_worlds=1&amp;rank=S) covers ALL 5 Point Center
///   mobs across all 28 CN worlds (25-min shared memory+disk cache, 5-min manual-refresh cooldown).
/// - Static spawn coordinates: built-in for all 5 Point Center zones (0 HTTP requests).
/// - Spawn point exclusions:
///     1. Bear Tracker (/public/huntmap) first, with strict polite limits: 25-min cache, max 1 concurrent,
///        paced 1s gap, shared cross-tab cold token bucket (6 burst, +1/15s), and automatic circuit-breaker.
///     2. Nest local exclusion (at most 1 rank=B page + 1 rank=A page per DC, subset-reused across DC/Soon switches)
///        is queried ONLY for worlds not covered by Bear.
/// </summary>
public sealed class NestDirectSpotService : IDisposable
{
    public const string DefaultNestBaseUrl = "https://nest.garlandtools.cn";
    public const string DefaultBearHuntMapUrl = "https://tracker-api.beartoolkit.com/public/huntmap";

    private const double MatchRadius = 0.55;
    private const int HistoryPageLimit = 200;
    private const int MaxRankAPagesPerDc = 1;
    private const int MaxExtraRankBPagesPerDc = 0;
    private const long HistoryFromBucketSeconds = 21_600; // Align fromCycleMs to 6-hour buckets for stable cache keys

    private static readonly TimeSpan ZoneStaticTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan NestObsCacheTtl = BucketFeedCache.DefaultTtl;

    // Built-in canonical S-rank spawn points from Nest /api/hunts/zones/{id} so Point Center makes 0 static zone requests.
    private static readonly Dictionary<uint, IReadOnlyList<AfkSpotPointCoord>> BuiltInZoneSPoints = new()
    {
        // 天外天垓 (Ultima Thule) — Narrow-rift
        [960] =
        [
            new(1, 8.23f, 20.42f), new(2, 11.93f, 22.02f), new(3, 13.28f, 10.44f),
            new(4, 14.92f, 36.14f), new(5, 16.29f, 26.09f), new(6, 17.61f, 30.31f),
            new(7, 19.31f, 9.82f), new(8, 21.19f, 34.15f), new(9, 27.97f, 12.43f),
        ],
        // 克扎玛乌卡湿地 (Kozama'uka) — Ihnuxokiy
        [1188] =
        [
            new(1, 5.32f, 28.86f), new(2, 6.44f, 12.05f), new(3, 9.5f, 7.87f),
            new(4, 15.83f, 23.67f), new(5, 16.3f, 17.27f), new(6, 20.21f, 28.37f),
            new(7, 23.97f, 36.71f), new(8, 37f, 20.01f),
        ],
        // 奥阔帕恰山 (Urqopacha) — Kirlirger
        [1187] =
        [
            new(1, 7.51f, 25.61f), new(2, 11.5f, 9.12f), new(3, 15.73f, 24.29f),
            new(4, 19.04f, 14.3f), new(5, 21.93f, 20.75f), new(6, 28.14f, 22.88f),
            new(7, 28.82f, 9.46f),
        ],
        // 迷津 (Labyrinthos) — Burfurlur the Canny
        [956] =
        [
            new(1, 5.96f, 33.62f), new(2, 10.62f, 19.37f), new(3, 12.16f, 35.38f),
            new(4, 16.54f, 16.79f), new(5, 16.94f, 9.65f), new(6, 19.58f, 38.47f),
            new(7, 25.47f, 25.12f), new(8, 30.04f, 8.42f), new(9, 32.27f, 25.96f),
            new(10, 34.16f, 13.57f),
        ],
        // 伊尔美格 (Il Mheg) — Aglaope
        [816] =
        [
            new(1, 7.53f, 22.91f), new(2, 8.09f, 27.1f), new(3, 9.75f, 30.75f),
            new(4, 10.56f, 20.28f), new(5, 11.16f, 15.91f), new(6, 13.74f, 34.11f),
            new(7, 19.31f, 27.32f), new(8, 19.72f, 34.94f), new(9, 20.09f, 8.62f),
            new(10, 22.93f, 28.69f), new(11, 24.54f, 32.94f), new(12, 24.91f, 37.23f),
            new(13, 25.59f, 7.06f), new(14, 27.15f, 18.97f), new(15, 31.52f, 13.71f),
            new(16, 34.1f, 7.28f),
        ],
    };

    private sealed class NestObsCacheEntry
    {
        public DateTimeOffset FetchedAt { get; set; }
        public long FromCycleMs { get; set; }
        public HashSet<string> CoveredLabels { get; } = new(StringComparer.Ordinal);
        public List<ParsedObservation> Observations { get; } = new();
    }

    private sealed record PersistedNestObsPayload(long FetchedAtUnixMs, long FromCycleMs, string[] CoveredLabels, ParsedObservation[] Observations);

    private static string BuildNestObsDiskKey(uint territoryId, string dataCenter) => $"nest-obs|{territoryId}|{dataCenter}";

    private NestObsCacheEntry? LoadNestObsFromDisk(uint territoryId, string dataCenter)
    {
        if (!_cache.TryGetPersistedBytes(BuildNestObsDiskKey(territoryId, dataCenter), out var bytes, out _))
            return null;
        try
        {
            var payload = JsonSerializer.Deserialize<PersistedNestObsPayload>(bytes);
            if (payload == null) return null;
            var entry = new NestObsCacheEntry
            {
                FetchedAt = DateTimeOffset.FromUnixTimeMilliseconds(payload.FetchedAtUnixMs),
                FromCycleMs = payload.FromCycleMs,
            };
            if (payload.CoveredLabels != null)
                foreach (var l in payload.CoveredLabels)
                    if (!string.IsNullOrEmpty(l)) entry.CoveredLabels.Add(l);
            if (payload.Observations != null)
                entry.Observations.AddRange(payload.Observations);
            return entry;
        }
        catch { return null; }
    }

    private void SaveNestObsToDisk(uint territoryId, string dataCenter, NestObsCacheEntry entry)
    {
        try
        {
            var payload = new PersistedNestObsPayload(
                entry.FetchedAt.ToUnixTimeMilliseconds(),
                entry.FromCycleMs,
                entry.CoveredLabels.ToArray(),
                entry.Observations.ToArray());
            _cache.SavePersistedBytes(BuildNestObsDiskKey(territoryId, dataCenter), JsonSerializer.SerializeToUtf8Bytes(payload), entry.FetchedAt);
        }
        catch { }
    }

    public PointCenterCacheSummary GetCacheSummary() => _cache.GetPointCenterCacheSummary(_bearTrackerRootUrl);

    private readonly object _nestObsLock = new();
    private readonly Dictionary<(uint TerritoryId, string DataCenter), NestObsCacheEntry> _nestObsCache = new();

    public static readonly IReadOnlyDictionary<string, string> WorldToNestLabel = CnWorldCatalog.WorldToNestLabel;

    public sealed record ParsedTimerRow(
        string DataCenter,
        string WorldName,
        string WorldLabel,
        uint DisplayInstance,
        uint RawInstance,
        DateTimeOffset? AnchorAt,
        DateTimeOffset? WindowStart,
        DateTimeOffset? WindowEnd,
        bool MaintenanceCycle,
        string State,
        double? ApiPercent);

    public sealed record ParsedObservation(
        string WorldName,
        uint TerritoryId,
        uint Instance,
        float X,
        float Y,
        long TimestampMs,
        string Rank);

    private sealed class ColdBearBudget(BucketFeedCache cache)
    {
        public bool TryConsume() => cache.TryConsumeColdBearToken();
    }

    private static readonly Dictionary<uint, string> MobIdToBearName = new()
    {
        [NarrowRiftBucketClient.MobId] = NarrowRiftBucketClient.HuntKey,
        [13444] = "Ihnuxokiy",
        [KirlirgerClient.MobId] = KirlirgerClient.HuntKey,
        [10617] = "Burfurlur the Canny",
        [8653] = "Aglaope",
    };

    private readonly BucketFeedCache _cache;
    private readonly bool _ownsCache;
    private readonly string _baseUrl;
    private readonly string _bearHuntMapUrl;
    private readonly string _bearTrackerRootUrl;
    private readonly Func<DateTimeOffset> _utcNow;

    private readonly bool _useBuiltInZonePoints;

    public NestDirectSpotService(
        BucketFeedCache? sharedCache = null,
        string baseUrl = DefaultNestBaseUrl,
        Func<DateTimeOffset>? utcNow = null,
        string bearHuntMapUrl = DefaultBearHuntMapUrl,
        bool useBuiltInZonePoints = true,
        string bearTrackerRootUrl = "")
    {
        _ownsCache = sharedCache == null;
        _cache = sharedCache ?? new BucketFeedCache(utcNow: utcNow);
        _baseUrl = baseUrl.TrimEnd('/');
        _bearHuntMapUrl = bearHuntMapUrl.Trim();
        _bearTrackerRootUrl = bearTrackerRootUrl.Trim();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _useBuiltInZonePoints = useBuiltInZonePoints;
    }

    public string AllSRankTimersUrl => $"{_baseUrl}/api/hunts/timers?tracker=1&all_worlds=1&rank=S";

    private int GetTimersRefreshCooldownSeconds()
    {
        var nestCd = _cache.GetManualRefreshCooldownSeconds(AllSRankTimersUrl);
        if (string.IsNullOrEmpty(_bearTrackerRootUrl)) return nestCd;
        var bearCd = _cache.GetManualRefreshCooldownSeconds(BucketFeedCache.BuildBearTimersCacheKey(_bearTrackerRootUrl));
        return Math.Max(bearCd, nestCd);
    }

    public int GetRiftRefreshCooldownSeconds() => GetTimersRefreshCooldownSeconds();

    public int GetAfkRefreshCooldownSeconds() => GetTimersRefreshCooldownSeconds();

    public int GetKirlirgerRefreshCooldownSeconds() => GetTimersRefreshCooldownSeconds();

    private async Task<(JsonDocument? Doc, bool IsBear, bool FromCache, bool RateLimited, DateTimeOffset FetchedAt)>
        FetchTimersBearFirstAsync(bool forceRefresh, bool cacheOnly, CancellationToken token)
    {
        var bearKey = !string.IsNullOrEmpty(_bearTrackerRootUrl)
            ? BucketFeedCache.BuildBearTimersCacheKey(_bearTrackerRootUrl)
            : "";

        if (cacheOnly)
        {
            if (bearKey.Length > 0 && _cache.TryGetCachedJsonAnyAge(bearKey, out var bearCached, out var bearAt))
                return (bearCached, IsBear: true, FromCache: true, RateLimited: false, FetchedAt: bearAt);
            if (_cache.TryGetCachedJsonAnyAge(AllSRankTimersUrl, out var nestCached, out var nestAt))
                return (nestCached, IsBear: false, FromCache: true, RateLimited: false, FetchedAt: nestAt);
            return (null, IsBear: false, FromCache: true, RateLimited: false, FetchedAt: _utcNow());
        }

        if (bearKey.Length > 0)
        {
            var allWorlds = AfkSpotClient.DcWorlds.Values.SelectMany(w => w).Distinct(StringComparer.Ordinal).ToArray();
            var bearRes = await _cache.PostBearLastDeathTimersAsync(_bearTrackerRootUrl, allWorlds, forceRefresh, token).ConfigureAwait(false);
            if (bearRes.Doc != null)
            {
                var at = _cache.TryGetCachedJsonAnyAge(bearKey, out var tmp, out var ts) ? ts : _utcNow();
                tmp?.Dispose();
                return (bearRes.Doc, IsBear: true, FromCache: bearRes.FromCache, RateLimited: bearRes.RateLimited, FetchedAt: at);
            }
        }

        var (nestDoc, nestCachedNow) = await _cache.GetJsonOptionalAsync(AllSRankTimersUrl, forceRefresh, token).ConfigureAwait(false);
        var nestTs = _cache.TryGetCachedJsonAnyAge(AllSRankTimersUrl, out var ntmp, out var nts) ? nts : _utcNow();
        ntmp?.Dispose();
        return (nestDoc, IsBear: false, FromCache: nestCachedNow, RateLimited: false, FetchedAt: nestTs);
    }

    private List<ParsedTimerRow> ParseTimersDocument(JsonDocument doc, bool isBear, uint mobId, IReadOnlyList<string> dcs) =>
        isBear ? ParseBearAllTimers(doc.RootElement, mobId, dcs, _utcNow()) : ParseAllSRankTimers(doc.RootElement, mobId, dcs);

    public async Task<NarrowRiftBucketSnapshot> FetchNarrowRiftAsync(
        string dcFilter, bool forceRefresh, CancellationToken token, Action<NarrowRiftBucketSnapshot>? onProgress = null, bool cacheOnly = false)
    {
        var now = _utcNow();
        var dcs = ResolveDcs(dcFilter);

        var zoneTask = GetZoneSPointsAsync(NarrowRiftBucketClient.TerritoryId, token);
        var timersTask = FetchTimersBearFirstAsync(forceRefresh, cacheOnly, token);
        await Task.WhenAll(zoneTask, timersTask).ConfigureAwait(false);

        var sPts = await zoneTask.ConfigureAwait(false);
        var (timersDoc, isBearTimers, timersCached, _, fetchedAt) = await timersTask.ConfigureAwait(false);
        using (timersDoc)
        {
            if (timersDoc == null)
            {
                var msg = cacheOnly
                    ? "尚未获取数据，请点击右上角「刷新」手动拉取（默认不自动抓取）"
                    : "无法连接到熊站与雀巢计时接口，请检查网络后重试";
                return new NarrowRiftBucketSnapshot(now, FormatScope(dcs), cacheOnly, 41f, sPts,
                    [], [], [], [], [], [], 0, 0, CountWorlds(dcs), msg,
                    SourceSummary: cacheOnly ? "未获取 · 点「刷新」" : "上游不可用");
            }

            var rows = ParseTimersDocument(timersDoc, isBearTimers, NarrowRiftBucketClient.MobId, dcs);
            var localOverridden = ApplyLocalSKillsToRows(NarrowRiftBucketClient.MobId, rows);
            DetectNewKillsAndInvalidate(NarrowRiftBucketClient.MobId, NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.HuntKey, rows, localOverridden);

            var targets = new List<ParsedTimerRow>();
            foreach (var r in rows)
            {
                if (r.WindowStart is { } ws && now >= ws && r.AnchorAt.HasValue)
                    targets.Add(r);
            }

            if (cacheOnly)
            {
                var cachedGreens = ReadCachedGreensAnyAge(NarrowRiftBucketClient.HuntKey, NarrowRiftBucketClient.TerritoryId, sPts, targets);
                return BuildNarrowRiftSnapshot(fetchedAt, dcs, sPts, rows, targets.Count, cachedGreens.Greens,
                    true, cachedGreens.BearHits, cachedGreens.NestHits, 0, pendingKeys: null, pointsLoading: false, nestPaused: false, cacheOnly: true);
            }

            var budget = new ColdBearBudget(_cache);
            Action<Dictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>>, HashSet<(string WorldName, uint DisplayInstance)>, int, int, int>? progressCb = null;
            if (onProgress != null)
            {
                progressCb = (partialGreens, pendingKeys, bHits, nHits, ccHits) =>
                    onProgress(BuildNarrowRiftSnapshot(fetchedAt, dcs, sPts, rows, targets.Count, partialGreens, false, bHits, nHits, ccHits, pendingKeys, pointsLoading: pendingKeys.Count > 0, nestPaused: _cache.IsNestPaused));
            }

            // Always reuse fresh 25-min Bear/Nest point caches even on manual timer refresh;
            // DetectNewKillsAndInvalidate already evicted any world whose upstream anchor_at advanced.
            var (greensByScope, ptsFromCache, bearHits, nestHits, crossCheckHits) = await ComputeGreenPointsDualSourceAsync(
                NarrowRiftBucketClient.HuntKey, NarrowRiftBucketClient.TerritoryId, sPts, targets, now, forceRefresh: false, budget, token, progressCb).ConfigureAwait(false);

            return BuildNarrowRiftSnapshot(fetchedAt, dcs, sPts, rows, targets.Count, greensByScope,
                timersCached && ptsFromCache, bearHits, nestHits, crossCheckHits, pendingKeys: null, pointsLoading: false, nestPaused: _cache.IsNestPaused);
        }
    }

    private static NarrowRiftBucketSnapshot BuildNarrowRiftSnapshot(
        DateTimeOffset now,
        IReadOnlyList<string> dcs,
        IReadOnlyList<AfkSpotPointCoord> sPts,
        IReadOnlyList<ParsedTimerRow> rows,
        int targetCount,
        IReadOnlyDictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>> greensByScope,
        bool fromCache,
        int bearHits,
        int nestHits,
        int crossCheckHits,
        IReadOnlySet<(string WorldName, uint DisplayInstance)>? pendingKeys,
        bool pointsLoading,
        bool nestPaused = false,
        bool cacheOnly = false)
    {
        var openStops = new List<RiftBucketStopRow>();
        var multiPt = new List<RiftBucketWorldStatus>();
        var pendingOpen = new List<RiftBucketWorldStatus>();
        var unmappedOpen = new List<RiftBucketWorldStatus>();
        var cooling = new List<RiftBucketWorldStatus>();
        var unknown = new List<RiftBucketWorldStatus>();
        int totalForced = 0, totalOpen = 0;

        foreach (var r in rows)
        {
            if (r.WindowStart is not { } openAt || r.WindowEnd is not { } forceAt)
            {
                unknown.Add(new(r.DataCenter, r.WorldName, r.DisplayInstance, RiftBucketStage.Unknown,
                    0, -2.0, "无记录", "暂无击杀计时记录", null, null, false, 0, []));
                continue;
            }

            var maintSuffix = r.MaintenanceCycle ? " · 维护周期" : "";
            RiftBucketStage stage;
            int pct;
            double score;
            string tag, detail;
            if (now >= forceAt)
            {
                stage = RiftBucketStage.Forced;
                pct = 100;
                score = 1000.0 + (now - forceAt).TotalHours;
                tag = "强制 100%";
                detail = $"已超强制 {BearRiftWindow.FormatDuration(now - forceAt)}{maintSuffix}";
                totalForced++;
            }
            else if (now >= openAt)
            {
                stage = RiftBucketStage.Open;
                var span = Math.Max(1.0, (forceAt - openAt).TotalSeconds);
                var rawPct = (now - openAt).TotalSeconds / span * 100.0;
                pct = Math.Clamp((int)Math.Round(rawPct), 1, 99);
                score = rawPct;
                tag = $"进闸 {pct}%";
                detail = $"距强制 {BearRiftWindow.FormatDuration(forceAt - now)}{maintSuffix}";
                totalOpen++;
            }
            else
            {
                stage = RiftBucketStage.Cooling;
                pct = 0;
                score = -1.0;
                tag = "未进闸";
                detail = $"距开闸 {BearRiftWindow.FormatDuration(openAt - now)}{maintSuffix}";
            }

            greensByScope.TryGetValue((r.WorldName, r.DisplayInstance), out var greens);
            greens ??= [];

            var killUnix = r.AnchorAt?.ToUnixTimeSeconds() ?? 0;
            var wsStatus = new RiftBucketWorldStatus(r.DataCenter, r.WorldName, r.DisplayInstance, stage,
                pct, score, tag, detail, openAt, forceAt, r.MaintenanceCycle, killUnix, greens);

            if (stage == RiftBucketStage.Cooling)
            {
                cooling.Add(wsStatus);
                continue;
            }

            if (greens.Count == 0)
            {
                if (pendingKeys != null && pendingKeys.Contains((r.WorldName, r.DisplayInstance)))
                    pendingOpen.Add(wsStatus);
                else
                    unmappedOpen.Add(wsStatus);
                continue;
            }

            if (greens.Count >= 2)
                multiPt.Add(wsStatus);

            var gpIds = greens.Select(g => g.Id).ToArray();
            foreach (var gp in greens)
            {
                openStops.Add(new RiftBucketStopRow(
                    r.DataCenter, r.WorldName, r.DisplayInstance, stage, pct, score, tag, detail,
                    openAt, forceAt, r.MaintenanceCycle, gp.Id, gp.X, gp.Y, greens.Count, gpIds));
            }
        }

        openStops.Sort((a, b) =>
        {
            var c = b.ProgressScore.CompareTo(a.ProgressScore);
            if (c != 0) return c;
            c = CnWorldCatalog.CompareBearWorldOrder(a.WorldName, b.WorldName);
            if (c != 0) return c;
            c = a.Instance.CompareTo(b.Instance);
            return c != 0 ? c : a.PointId.CompareTo(b.PointId);
        });

        var byPid = new Dictionary<int, (AfkSpotPointCoord Coord, List<RiftBucketStopRow> Stops, double MaxScore)>();
        foreach (var stop in openStops)
        {
            if (!byPid.TryGetValue(stop.PointId, out var agg))
                byPid[stop.PointId] = agg = (new(stop.PointId, stop.X, stop.Y), new List<RiftBucketStopRow>(), double.MinValue);
            agg.Stops.Add(stop);
            if (stop.ProgressScore > agg.MaxScore)
                byPid[stop.PointId] = (agg.Coord, agg.Stops, stop.ProgressScore);
        }
        var activePts = byPid.Values
            .OrderByDescending(v => v.Stops.Count)
            .ThenByDescending(v => v.MaxScore)
            .ThenBy(v => v.Coord.Id)
            .Select(v => new RiftBucketActivePoint(v.Coord.Id, v.Coord.X, v.Coord.Y, v.Stops))
            .ToList();

        pendingOpen.Sort((a, b) => b.ProgressScore.CompareTo(a.ProgressScore) is var c && c != 0 ? c : CnWorldCatalog.CompareBearWorldOrder(a.WorldName, b.WorldName));
        cooling.Sort((a, b) => Nullable.Compare(a.OpensAt, b.OpensAt) is var c && c != 0 ? c : CnWorldCatalog.CompareBearWorldOrder(a.WorldName, b.WorldName));
        unmappedOpen.Sort((a, b) => b.ProgressScore.CompareTo(a.ProgressScore) is var c && c != 0 ? c : CnWorldCatalog.CompareBearWorldOrder(a.WorldName, b.WorldName));

        var resolvedCount = bearHits + nestHits;
        return new NarrowRiftBucketSnapshot(
            now, FormatScope(dcs), fromCache, 41f, sPts,
            openStops, activePts, multiPt, unmappedOpen, cooling, unknown,
            totalForced, totalOpen, rows.Count,
            WarningNote: null,
            SourceSummary: FormatSourceSummary(bearHits, nestHits, targetCount, crossCheckHits, pointsLoading, resolvedCount, nestPaused, cacheOnly),
            PendingPointWorlds: pendingOpen,
            PointsLoading: pointsLoading);
    }

    public async Task<AfkSpotSnapshot> FetchAfkAsync(
        string dcFilter, bool includeSoon, bool forceRefresh, CancellationToken token,
        string? activeHuntKey = null, Action<AfkSpotSnapshot>? onProgress = null, bool cacheOnly = false)
    {
        var now = _utcNow();
        var dcs = ResolveDcs(dcFilter);
        var soonSpan = includeSoon ? TimeSpan.FromSeconds(AfkSpotClient.SoonWindowSeconds) : TimeSpan.Zero;

        var zoneTasks = AfkSpotClient.AfkHunts.ToDictionary(h => h.HuntKey, h => GetZoneSPointsAsync(h.TerritoryId, token));
        var allTimersTask = FetchTimersBearFirstAsync(forceRefresh, cacheOnly, token);

        await Task.WhenAll(zoneTasks.Values.Cast<Task>().Append(allTimersTask)).ConfigureAwait(false);

        var (allTimersDoc, isBearTimers, _, _, fetchedAt) = await allTimersTask.ConfigureAwait(false);
        using (allTimersDoc)
        {
            if (allTimersDoc == null)
            {
                if (cacheOnly)
                {
                    var emptyBlocks = new List<AfkSpotZoneBlock>(AfkSpotClient.AfkHunts.Count);
                    foreach (var hunt in AfkSpotClient.AfkHunts)
                    {
                        var pts = await zoneTasks[hunt.HuntKey].ConfigureAwait(false);
                        emptyBlocks.Add(new AfkSpotZoneBlock(hunt, 41f, pts, [], [], 0, 0, 0, [], [], [], false));
                    }
                    return new AfkSpotSnapshot(now, FormatScope(dcs), includeSoon, emptyBlocks, [],
                        "尚未获取数据，请点击右上角「刷新」手动拉取（默认不自动抓取）", "未获取 · 点「刷新」");
                }
                throw new InvalidOperationException("无法连接到熊站与雀巢计时接口，请检查网络后重试");
            }

            var parsedByHunt = new Dictionary<string, (AfkHuntDefinition Hunt, IReadOnlyList<AfkSpotPointCoord> SPts, List<ParsedTimerRow> Rows, List<ParsedTimerRow> ActiveRows, List<AfkSpotNearestPreview> Cooling, int ForcedCount, int OpenCount, int SoonCount)>(StringComparer.Ordinal);
            foreach (var hunt in AfkSpotClient.AfkHunts)
            {
                var sPts = await zoneTasks[hunt.HuntKey].ConfigureAwait(false);
                var rows = ParseTimersDocument(allTimersDoc, isBearTimers, hunt.MobId, dcs);
                var localOverridden = ApplyLocalSKillsToRows(hunt.MobId, rows);
                DetectNewKillsAndInvalidate(hunt.MobId, hunt.TerritoryId, hunt.HuntKey, rows, localOverridden);

                var activeRows = new List<ParsedTimerRow>();
                var zoneCooling = new List<AfkSpotNearestPreview>();
                int forcedCount = 0, openCount = 0, soonCount = 0;

                foreach (var r in rows)
                {
                    if (r.WindowStart is not { } openAt || r.WindowEnd is not { } forceAt) continue;
                    var remToOpen = openAt - now;
                    if (now >= forceAt) { forcedCount++; activeRows.Add(r); }
                    else if (now >= openAt) { openCount++; activeRows.Add(r); }
                    else if (includeSoon && remToOpen <= soonSpan) { soonCount++; activeRows.Add(r); }
                    else zoneCooling.Add(new(r.DataCenter, r.WorldName, hunt.ZoneCn, hunt.NameCn, openAt, Math.Max(0L, (long)remToOpen.TotalSeconds)));
                }
                parsedByHunt[hunt.HuntKey] = (hunt, sPts, rows, activeRows, zoneCooling, forcedCount, openCount, soonCount);
            }

            // Auto-pick the highest-priority AFK zone up front before fetching any green points (prevents double-fetch).
            if (string.Equals(activeHuntKey, AutoBestHuntKey, StringComparison.Ordinal))
            {
                var bestScore = -1;
                foreach (var hunt in AfkSpotClient.AfkHunts)
                {
                    var d = parsedByHunt[hunt.HuntKey];
                    var score = d.ForcedCount * 100 + d.OpenCount * 10 + d.SoonCount;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        activeHuntKey = hunt.HuntKey;
                    }
                }
            }

            if (cacheOnly)
            {
                var blockMap = new Dictionary<string, AfkSpotZoneBlock>(StringComparer.Ordinal);
                var targetKey = !string.IsNullOrEmpty(activeHuntKey) && parsedByHunt.ContainsKey(activeHuntKey)
                    ? activeHuntKey
                    : AfkSpotClient.AfkHunts[0].HuntKey;
                int bHits = 0, nHits = 0, totalTarget = 0;
                foreach (var hunt in AfkSpotClient.AfkHunts)
                {
                    var d = parsedByHunt[hunt.HuntKey];
                    var cachedGreens = ReadCachedGreensAnyAge(hunt.HuntKey, hunt.TerritoryId, d.SPts, d.ActiveRows);
                    if (hunt.HuntKey == targetKey)
                    {
                        bHits = cachedGreens.BearHits;
                        nHits = cachedGreens.NestHits;
                        totalTarget = d.ActiveRows.Count;
                    }
                    var (blk, _) = BuildAfkZoneBlock(d.Hunt, d.SPts, d.ActiveRows, d.Cooling, d.ForcedCount, d.OpenCount, d.SoonCount, now,
                        cachedGreens.Greens, pendingKeys: null, pointsLoading: false);
                    blockMap[hunt.HuntKey] = blk;
                }
                var orderedBlocks = AfkSpotClient.AfkHunts.Select(h => blockMap[h.HuntKey]).ToList();
                var cool = orderedBlocks.SelectMany(b => b.CoolingList).OrderBy(x => x.RemainingSec).Take(6).ToList();
                return new AfkSpotSnapshot(fetchedAt, FormatScope(dcs), includeSoon, orderedBlocks, cool, null,
                    FormatSourceSummary(bHits, nHits, totalTarget, cacheOnly: true));
            }

            const string? warning = null;

            // Progressive active-zone mode: immediately publish timers for all 3 AFK cards,
            // and fetch green points ONLY for the currently selected hunt (zero traffic for unselected zones).
            if (onProgress != null && !string.IsNullOrEmpty(activeHuntKey) && parsedByHunt.TryGetValue(activeHuntKey, out var activeData))
            {
                var blockMap = new Dictionary<string, AfkSpotZoneBlock>(StringComparer.Ordinal);
                var nearestList = new List<AfkSpotNearestPreview>();
                foreach (var hunt in AfkSpotClient.AfkHunts)
                {
                    var d = parsedByHunt[hunt.HuntKey];
                    var cachedOnly = ReadCachedGreensAnyAge(hunt.HuntKey, hunt.TerritoryId, d.SPts, d.ActiveRows).Greens;
                    var isActive = hunt.HuntKey == activeHuntKey;
                    var pendingSet = isActive
                        ? d.ActiveRows.Select(r => (r.WorldName, r.DisplayInstance)).Where(k => !cachedOnly.ContainsKey(k)).ToHashSet()
                        : null;
                    var (blk, blkCool) = BuildAfkZoneBlock(d.Hunt, d.SPts, d.ActiveRows, d.Cooling, d.ForcedCount, d.OpenCount, d.SoonCount, now,
                        cachedOnly, pendingSet, pointsLoading: isActive && pendingSet is { Count: > 0 });
                    blockMap[hunt.HuntKey] = blk;
                    nearestList.AddRange(blkCool);
                }

                AfkSpotSnapshot AssembleSnapshot(int bearHits, int nestHits, int ccHits, bool loading)
                {
                    var orderedBlocks = AfkSpotClient.AfkHunts.Select(h => blockMap[h.HuntKey]).ToList();
                    var cool = orderedBlocks.SelectMany(b => b.CoolingList).OrderBy(x => x.RemainingSec).Take(6).ToList();
                    return new AfkSpotSnapshot(fetchedAt, FormatScope(dcs), includeSoon, orderedBlocks, cool, warning,
                        FormatSourceSummary(bearHits, nestHits, activeData.ActiveRows.Count, ccHits, loading, bearHits + nestHits, _cache.IsNestPaused));
                }

                var budget = new ColdBearBudget(_cache);
                var (greensByScope, _, bHits, nHits, ccHits) = await ComputeGreenPointsDualSourceAsync(
                    activeData.Hunt.HuntKey, activeData.Hunt.TerritoryId, activeData.SPts, activeData.ActiveRows, now, forceRefresh: false, budget, token,
                    (partialGreens, pendingKeys, curBear, curNest, curCc) =>
                    {
                        var (blk, _) = BuildAfkZoneBlock(activeData.Hunt, activeData.SPts, activeData.ActiveRows, activeData.Cooling,
                            activeData.ForcedCount, activeData.OpenCount, activeData.SoonCount, now, partialGreens, pendingKeys, pendingKeys.Count > 0);
                        blockMap[activeHuntKey] = blk;
                        onProgress(AssembleSnapshot(curBear, curNest, curCc, loading: pendingKeys.Count > 0));
                    }).ConfigureAwait(false);

                var (finalActiveBlk, _) = BuildAfkZoneBlock(activeData.Hunt, activeData.SPts, activeData.ActiveRows, activeData.Cooling,
                    activeData.ForcedCount, activeData.OpenCount, activeData.SoonCount, now, greensByScope, pendingKeys: null, pointsLoading: false);
                blockMap[activeHuntKey] = finalActiveBlk;
                return AssembleSnapshot(bHits, nHits, ccHits, loading: false);
            }

            // Share ONE polite cold-query token bucket across all Point Center modules!
            var sharedBearBudget = new ColdBearBudget(_cache);
            var blocks = new List<AfkSpotZoneBlock>(AfkSpotClient.AfkHunts.Count);
            var nearest = new List<AfkSpotNearestPreview>();
            int totalBear = 0, totalNest = 0, totalCrossCheck = 0, totalTargets = 0;

            var blockTasks = AfkSpotClient.AfkHunts.Select(async hunt =>
            {
                var d = parsedByHunt[hunt.HuntKey];
                var (greensByScope, _, bearHits, nestHits, crossCheckHits) = await ComputeGreenPointsDualSourceAsync(
                    hunt.HuntKey, hunt.TerritoryId, d.SPts, d.ActiveRows, now, forceRefresh: false, sharedBearBudget, token).ConfigureAwait(false);

                var (block, zoneCooling) = BuildAfkZoneBlock(d.Hunt, d.SPts, d.ActiveRows, d.Cooling, d.ForcedCount, d.OpenCount, d.SoonCount, now,
                    greensByScope, pendingKeys: null, pointsLoading: false);
                return (Block: block, Cooling: zoneCooling, Bear: bearHits, Nest: nestHits, CrossCheck: crossCheckHits, Targets: d.ActiveRows.Count);
            }).ToArray();

            var built = await Task.WhenAll(blockTasks).ConfigureAwait(false);
            foreach (var item in built)
            {
                blocks.Add(item.Block);
                nearest.AddRange(item.Cooling);
                totalBear += item.Bear;
                totalNest += item.Nest;
                totalCrossCheck += item.CrossCheck;
                totalTargets += item.Targets;
            }

            nearest.Sort((a, b) => a.RemainingSec.CompareTo(b.RemainingSec));
            return new AfkSpotSnapshot(fetchedAt, FormatScope(dcs), includeSoon, blocks, nearest.Take(6).ToList(),
                warning, FormatSourceSummary(totalBear, totalNest, totalTargets, totalCrossCheck, nestPaused: _cache.IsNestPaused));
        }
    }

    public const string AutoBestHuntKey = "__AUTO__";

    private static (AfkSpotZoneBlock Block, List<AfkSpotNearestPreview> Cooling) BuildAfkZoneBlock(
        AfkHuntDefinition hunt,
        IReadOnlyList<AfkSpotPointCoord> sPts,
        IReadOnlyList<ParsedTimerRow> activeRows,
        IReadOnlyList<AfkSpotNearestPreview> baseCooling,
        int forcedCount,
        int openCount,
        int soonCount,
        DateTimeOffset now,
        IReadOnlyDictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>> greensByScope,
        IReadOnlySet<(string WorldName, uint DisplayInstance)>? pendingKeys,
        bool pointsLoading,
        bool nestPaused = false)
    {
        var zoneCooling = new List<AfkSpotNearestPreview>(baseCooling);
        var worldItems = new List<(AfkSpotWorldEntry Entry, IReadOnlyList<AfkSpotPointCoord> Greens, bool Pending)>();
        foreach (var r in activeRows)
        {
            var openAt = r.WindowStart!.Value;
            var forceAt = r.WindowEnd!.Value;
            var remSec = Math.Max(0L, (long)(openAt - now).TotalSeconds);

            AfkSpotStage stage;
            int pct;
            string tag, shortTag, sub;
            if (now >= forceAt)
            {
                stage = AfkSpotStage.Forced; pct = 100;
                tag = "强制 100%"; shortTag = "强制";
                sub = $"已超强制 {AfkSpotClient.FormatDur((long)(now - forceAt).TotalSeconds)}";
            }
            else if (now >= openAt)
            {
                var span = Math.Max(1.0, (forceAt - openAt).TotalSeconds);
                pct = Math.Clamp((int)Math.Round((now - openAt).TotalSeconds / span * 100.0), 1, 99);
                stage = AfkSpotStage.Open;
                tag = $"进闸 {pct}%"; shortTag = $"{pct}%";
                sub = $"距强制 {AfkSpotClient.FormatDur((long)(forceAt - now).TotalSeconds)}";
            }
            else
            {
                stage = AfkSpotStage.Soon; pct = 0;
                var dur = AfkSpotClient.FormatDur(remSec);
                tag = $"{dur}后进闸"; shortTag = dur;
                sub = $"{KirlirgerClient.FormatDayTag(openAt, now)} {openAt.ToLocalTime():HH:mm} 进闸";
            }

            greensByScope.TryGetValue((r.WorldName, r.DisplayInstance), out var greens);
            greens ??= [];
            var isPending = greens.Count == 0 && pendingKeys != null && pendingKeys.Contains((r.WorldName, r.DisplayInstance));
            var entry = new AfkSpotWorldEntry(r.DataCenter, r.WorldName, stage, pct, tag, shortTag, sub,
                remSec, greens.Count, greens.Select(g => g.Id).ToArray());
            worldItems.Add((entry, greens, isPending));
        }

        worldItems.Sort((a, b) =>
        {
            var c = a.Entry.Stage.CompareTo(b.Entry.Stage);
            if (c != 0) return c;
            if (a.Entry.Stage == AfkSpotStage.Soon)
            {
                c = a.Entry.RemainingToOpenSec.CompareTo(b.Entry.RemainingToOpenSec);
                if (c != 0) return c;
            }
            else
            {
                c = b.Entry.Percent.CompareTo(a.Entry.Percent);
                if (c != 0) return c;
            }
            c = a.Entry.GreenCount.CompareTo(b.Entry.GreenCount);
            return c != 0 ? c : CnWorldCatalog.CompareBearWorldOrder(a.Entry.WorldName, b.Entry.WorldName);
        });

        var byPid = new Dictionary<int, (AfkSpotPointCoord Coord, List<AfkSpotWorldEntry> Worlds, int MaxPct)>();
        var multiPt = new List<AfkSpotMultiPointWorld>();
        var pendingOpen = new List<AfkSpotWorldEntry>();
        var unmappedOpen = new List<AfkSpotWorldEntry>();
        foreach (var (entry, greens, isPending) in worldItems)
        {
            if (greens.Count == 0)
            {
                if (isPending)
                    pendingOpen.Add(entry);
                else if (entry.Stage == AfkSpotStage.Soon)
                    zoneCooling.Add(new(entry.DataCenter, entry.WorldName, hunt.ZoneCn, hunt.NameCn,
                        now.AddSeconds(entry.RemainingToOpenSec), entry.RemainingToOpenSec));
                else
                    unmappedOpen.Add(entry);
                continue;
            }
            if (greens.Count >= 2)
                multiPt.Add(new(entry.DataCenter, entry.WorldName, entry.Stage, entry.ShortTag, entry.GreenCount, entry.GreenPointIds));
            foreach (var gp in greens)
            {
                if (!byPid.TryGetValue(gp.Id, out var agg))
                    byPid[gp.Id] = agg = (gp, new List<AfkSpotWorldEntry>(), -1);
                agg.Worlds.Add(entry);
                if (entry.Percent > agg.MaxPct)
                    byPid[gp.Id] = (agg.Coord, agg.Worlds, entry.Percent);
            }
        }

        var activePoints = byPid.Values
            .OrderByDescending(v => v.Worlds.Count)
            .ThenByDescending(v => v.MaxPct)
            .ThenBy(v => v.Coord.Id)
            .Select(v => new AfkSpotActivePoint(v.Coord.Id, v.Coord.X, v.Coord.Y, v.Worlds))
            .ToList();

        zoneCooling.Sort((a, b) => a.RemainingSec.CompareTo(b.RemainingSec) is var c && c != 0 ? c : CnWorldCatalog.CompareBearWorldOrder(a.WorldName, b.WorldName));

        return (new AfkSpotZoneBlock(hunt, 41f, sPts, activePoints, multiPt,
            openCount, forcedCount, soonCount, zoneCooling, unmappedOpen, pendingOpen, pointsLoading), zoneCooling);
    }

    public async Task<KirlirgerSnapshot> FetchKirlirgerAsync(
        string dcFilter, bool forceRefresh, CancellationToken token, Action<KirlirgerSnapshot>? onProgress = null, bool cacheOnly = false)
    {
        var now = _utcNow();
        var dcs = ResolveDcs(dcFilter);
        var nextWindows = KirlirgerClient.ScanFogWindows(now, count: 5);

        var zoneTask = GetZoneSPointsAsync(KirlirgerClient.TerritoryId, token);
        var timersTask = FetchTimersBearFirstAsync(forceRefresh, cacheOnly, token);
        await Task.WhenAll(zoneTask, timersTask).ConfigureAwait(false);

        var sPts = await zoneTask.ConfigureAwait(false);
        var (timersDoc, isBearTimers, _, _, fetchedAt) = await timersTask.ConfigureAwait(false);
        using (timersDoc)
        {
            if (timersDoc == null)
            {
                var msg = cacheOnly
                    ? "尚未获取数据，请点击右上角「刷新」手动拉取（默认不自动抓取）"
                    : "无法连接到熊站与雀巢计时接口，请检查网络后重试";
                return new KirlirgerSnapshot(now, FormatScope(dcs), 0, nextWindows, [], 0, 0, CountWorlds(dcs),
                    41f, sPts, [], [], msg, [], [], [], SourceSummary: cacheOnly ? "未获取 · 点「刷新」" : "上游不可用");
            }

            var rows = ParseTimersDocument(timersDoc, isBearTimers, KirlirgerClient.MobId, dcs);
            var localOverridden = ApplyLocalSKillsToRows(KirlirgerClient.MobId, rows);
            DetectNewKillsAndInvalidate(KirlirgerClient.MobId, KirlirgerClient.TerritoryId, KirlirgerClient.HuntKey, rows, localOverridden);

            var targets = rows.Where(r => r.WindowStart is { } ws && now >= ws && r.AnchorAt.HasValue).ToList();
            if (cacheOnly)
            {
                var cachedGreens = ReadCachedGreensAnyAge(KirlirgerClient.HuntKey, KirlirgerClient.TerritoryId, sPts, targets);
                return BuildKirlirgerSnapshot(fetchedAt, dcs, nextWindows, sPts, rows, targets.Count, cachedGreens.Greens,
                    cachedGreens.BearHits, cachedGreens.NestHits, 0, pendingKeys: null, pointsLoading: false, nestPaused: false, cacheOnly: true);
            }

            var budget = new ColdBearBudget(_cache);
            Action<Dictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>>, HashSet<(string WorldName, uint DisplayInstance)>, int, int, int>? progressCb = null;
            if (onProgress != null)
            {
                progressCb = (partialGreens, pendingKeys, bHits, nHits, ccHits) =>
                    onProgress(BuildKirlirgerSnapshot(fetchedAt, dcs, nextWindows, sPts, rows, targets.Count, partialGreens, bHits, nHits, ccHits, pendingKeys, pendingKeys.Count > 0, _cache.IsNestPaused));
            }

            var (greensByScope, _, bearHits, nestHits, crossCheckHits) = await ComputeGreenPointsDualSourceAsync(
                KirlirgerClient.HuntKey, KirlirgerClient.TerritoryId, sPts, targets, now, forceRefresh: false, budget, token, progressCb).ConfigureAwait(false);

            return BuildKirlirgerSnapshot(fetchedAt, dcs, nextWindows, sPts, rows, targets.Count, greensByScope,
                bearHits, nestHits, crossCheckHits, pendingKeys: null, pointsLoading: false, _cache.IsNestPaused);
        }
    }

    private static KirlirgerSnapshot BuildKirlirgerSnapshot(
        DateTimeOffset now,
        IReadOnlyList<string> dcs,
        IReadOnlyList<KirlirgerWeatherWindow> nextWindows,
        IReadOnlyList<AfkSpotPointCoord> sPts,
        IReadOnlyList<ParsedTimerRow> rows,
        int targetCount,
        IReadOnlyDictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>> greensByScope,
        int bearHits,
        int nestHits,
        int crossCheckHits,
        IReadOnlySet<(string WorldName, uint DisplayInstance)>? pendingKeys,
        bool pointsLoading,
        bool nestPaused = false,
        bool cacheOnly = false)
    {
        var evalAt = nextWindows.Count > 0 && nextWindows[0].Begin > now ? nextWindows[0].Begin : now;

        static int CalcPct(DateTimeOffset t, DateTimeOffset oa, DateTimeOffset fa)
        {
            if (fa <= oa || t <= oa) return 0;
            if (t >= fa) return 100;
            return Math.Clamp((int)Math.Round((t - oa).TotalSeconds / (fa - oa).TotalSeconds * 100.0), 0, 100);
        }

        var dcBlocks = new List<KirlirgerDcBlock>(dcs.Count);
        var allStatuses = new List<KirlirgerWorldStatus>(rows.Count);
        int totalForced = 0, totalOpenOrForced = 0;

        foreach (var dc in dcs)
        {
            var dcRows = rows.Where(r => r.DataCenter == dc).ToList();
            var statuses = new List<KirlirgerWorldStatus>(dcRows.Count);
            int dcForced = 0, dcOpenOrForced = 0;

            foreach (var r in dcRows)
            {
                greensByScope.TryGetValue((r.WorldName, r.DisplayInstance), out var greens);
                greens ??= [];

                if (r.WindowStart is not { } openAt || r.WindowEnd is not { } forceAt)
                {
                    statuses.Add(new(r.DataCenter, r.WorldName, KirlirgerWorldStage.Unknown, 0, 0, "无记录",
                        null, null, false, 0, greens));
                    continue;
                }

                var curPct = CalcPct(now, openAt, forceAt);
                var winPct = CalcPct(evalAt, openAt, forceAt);
                KirlirgerWorldStage stage;
                string tag;
                if (now >= forceAt)
                {
                    stage = KirlirgerWorldStage.Forced;
                    curPct = 100;
                    winPct = 100;
                    tag = "已强制";
                    dcForced++;
                    dcOpenOrForced++;
                }
                else if (now >= openAt)
                {
                    stage = KirlirgerWorldStage.Open;
                    tag = winPct >= 100 ? "窗前满" : winPct >= 70 ? "高概率" : "已进闸";
                    dcOpenOrForced++;
                }
                else
                {
                    stage = KirlirgerWorldStage.Cooling;
                    tag = "未进闸";
                }

                statuses.Add(new(r.DataCenter, r.WorldName, stage, winPct, curPct, tag,
                    openAt, forceAt, r.MaintenanceCycle, r.AnchorAt?.ToUnixTimeSeconds() ?? 0, greens));
            }

            totalForced += dcForced;
            totalOpenOrForced += dcOpenOrForced;
            dcBlocks.Add(new(dc, statuses, dcForced, dcOpenOrForced));
            allStatuses.AddRange(statuses);
        }

        var byPid = new Dictionary<int, (AfkSpotPointCoord Coord, List<KirlirgerWorldStatus> Worlds, int MaxPct)>();
        var multiPt = new List<KirlirgerWorldStatus>();
        foreach (var s in allStatuses.OrderBy(r => r.Stage).ThenByDescending(r => r.WindowPercent).ThenBy(r => r.ForceAt))
        {
            if (s.GreenPoints.Count == 0) continue;
            if (s.GreenPoints.Count >= 2) multiPt.Add(s);
            foreach (var gp in s.GreenPoints)
            {
                if (!byPid.TryGetValue(gp.Id, out var agg))
                    byPid[gp.Id] = agg = (gp, new List<KirlirgerWorldStatus>(), -1);
                agg.Worlds.Add(s);
                if (s.WindowPercent > agg.MaxPct)
                    byPid[gp.Id] = (agg.Coord, agg.Worlds, s.WindowPercent);
            }
        }

        var activePts = byPid.Values
            .OrderByDescending(v => v.Worlds.Count)
            .ThenByDescending(v => v.MaxPct)
            .ThenBy(v => v.Coord.Id)
            .Select(v => new KirlirgerActivePoint(v.Coord.Id, v.Coord.X, v.Coord.Y, v.Worlds))
            .ToList();

        var cooling = allStatuses
            .Where(r => r.Stage == KirlirgerWorldStage.Cooling)
            .OrderBy(r => r.OpenAt ?? DateTimeOffset.MaxValue)
            .ThenBy(r => CnWorldCatalog.GetBearWorldRank(r.WorldName))
            .ThenBy(r => r.WorldName, StringComparer.Ordinal)
            .ToList();
        var pendingOpen = new List<KirlirgerWorldStatus>();
        var unmappedOpen = new List<KirlirgerWorldStatus>();
        foreach (var r in allStatuses
            .Where(r => r.Stage is KirlirgerWorldStage.Forced or KirlirgerWorldStage.Open && r.GreenPoints.Count == 0)
            .OrderBy(r => r.Stage).ThenByDescending(r => r.WindowPercent)
            .ThenBy(r => CnWorldCatalog.GetBearWorldRank(r.WorldName)))
        {
            if (pendingKeys != null && pendingKeys.Contains((r.WorldName, 0u)))
                pendingOpen.Add(r);
            else
                unmappedOpen.Add(r);
        }
        var unknown = allStatuses
            .Where(r => r.Stage == KirlirgerWorldStage.Unknown)
            .OrderBy(r => CnWorldCatalog.GetBearWorldRank(r.WorldName))
            .ThenBy(r => r.DataCenter, StringComparer.Ordinal).ThenBy(r => r.WorldName, StringComparer.Ordinal)
            .ToList();

        return new KirlirgerSnapshot(now, FormatScope(dcs), 0, nextWindows, dcBlocks,
            totalForced, totalOpenOrForced, allStatuses.Count,
            41f, sPts, activePts, multiPt, null, cooling, unmappedOpen, unknown,
            SourceSummary: FormatSourceSummary(bearHits, nestHits, targetCount, crossCheckHits, pointsLoading, bearHits + nestHits, nestPaused, cacheOnly),
            PendingPointWorlds: pendingOpen,
            PointsLoading: pointsLoading);
    }

    private HashSet<(string WorldName, uint DisplayInstance)>? ApplyLocalSKillsToRows(uint mobId, List<ParsedTimerRow> rows)
    {
        HashSet<(string WorldName, uint DisplayInstance)>? overridden = null;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var localKillMs = _cache.GetLatestLocalSKillMs(mobId, r.WorldName, r.DisplayInstance);
            if (localKillMs <= 0) continue;
            var upstreamMs = r.AnchorAt?.ToUnixTimeMilliseconds() ?? 0;
            if (localKillMs <= upstreamMs + 60_000L) continue;
            var killedAt = DateTimeOffset.FromUnixTimeMilliseconds(localKillMs);
            rows[i] = r with
            {
                AnchorAt = killedAt,
                WindowStart = killedAt.AddHours(84),
                WindowEnd = killedAt.AddHours(132),
                MaintenanceCycle = false,
                State = "cooldown",
                ApiPercent = 0,
            };
            (overridden ??= new()).Add((r.WorldName, r.DisplayInstance));
        }
        return overridden;
    }

    private void DetectNewKillsAndInvalidate(
        uint mobId, uint territoryId, string huntKey, IReadOnlyList<ParsedTimerRow> rows,
        HashSet<(string WorldName, uint DisplayInstance)>? localOverridden = null)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var isLocal = localOverridden != null && localOverridden.Contains((r.WorldName, r.DisplayInstance));
            if (r.AnchorAt is { } anchor &&
                _cache.RecordAnchorAndDetectNewKill(mobId, territoryId, huntKey, r.WorldName, r.WorldLabel, r.DisplayInstance, anchor.ToUnixTimeMilliseconds(), bearOnly: isLocal))
            {
                lock (_nestObsLock)
                {
                    if (_nestObsCache.TryGetValue((territoryId, r.DataCenter), out var entry) && !string.IsNullOrEmpty(r.WorldLabel))
                    {
                        entry.CoveredLabels.Remove(r.WorldLabel);
                        entry.Observations.RemoveAll(o => o.WorldName == r.WorldName && (r.DisplayInstance == 0 || o.Instance == r.DisplayInstance));
                    }
                }
            }
        }
    }

    private Dictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>> ReadFreshBearCacheGreens(
        string huntKey, IReadOnlyList<AfkSpotPointCoord> sPts, IReadOnlyList<ParsedTimerRow> targets, bool forceRefresh)
    {
        var greens = new Dictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>>();
        if (string.IsNullOrEmpty(_bearHuntMapUrl) || sPts.Count == 0 || targets.Count == 0)
            return greens;
        foreach (var t in targets)
        {
            var bearHunt = t.DisplayInstance > 0
                ? $"{huntKey} {t.DisplayInstance.ToString(CultureInfo.InvariantCulture)}"
                : huntKey;
            var cacheKey = BucketFeedCache.BuildBearCacheKey(_bearHuntMapUrl, bearHunt, t.WorldName);
            if (_cache.TryGetCachedJson(cacheKey, forceRefresh, out var doc))
            {
                using (doc)
                {
                    var aligned = doc != null ? ParseAndAlignBearSpawnPoints(doc.RootElement, sPts) : null;
                    if (aligned is { Count: > 0 })
                        greens[(t.WorldName, t.DisplayInstance)] = aligned;
                }
            }
        }
        return greens;
    }

    private async Task<IReadOnlyList<AfkSpotPointCoord>> GetZoneSPointsAsync(uint territoryId, CancellationToken token)
    {
        if (_useBuiltInZonePoints && BuiltInZoneSPoints.TryGetValue(territoryId, out var builtIn))
            return builtIn;
        var (doc, _) = await _cache.GetJsonOptionalAsync($"{_baseUrl}/api/hunts/zones/{territoryId}", forceRefresh: false, token, ZoneStaticTtl).ConfigureAwait(false);
        using (doc)
        {
            return doc != null ? ParseZoneSPoints(doc.RootElement) : Array.Empty<AfkSpotPointCoord>();
        }
    }

    /// <summary>
    /// Bear-first + planned Nest complement resolver:
    /// 1) Queries Bear Tracker first (prioritizing highest-progress worlds; cached hits are free;
    ///    cold queries strictly capped by ColdBearBudget + RateLimit-Remaining reserve).
    /// 2) When a world has no Bear result (gap fill) OR Bear still leaves &gt;= 2 candidate points (multi-point cross-check),
    ///    reuses ONE shared (territory, DC) Nest observation cache (at most 1 rank=B + 1 rank=A page per DC, disk-persisted).
    ///    Single-point locked Bear worlds NEVER trigger Nest requests!
    /// 3) Finally applies local on-machine A/B observations (Sonar + TrainManager, 0 HTTP) to narrow candidates safely.
    /// </summary>
    private async Task<(Dictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>> Greens, bool AllCached, int BearHits, int NestHits, int CrossCheckHits)>
        ComputeGreenPointsDualSourceAsync(
            string huntKey,
            uint territoryId,
            IReadOnlyList<AfkSpotPointCoord> sPts,
            IReadOnlyList<ParsedTimerRow> targets,
            DateTimeOffset now,
            bool forceRefresh,
            ColdBearBudget bearBudget,
            CancellationToken token,
            Action<Dictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>>, HashSet<(string WorldName, uint DisplayInstance)>, int, int, int>? onProgress = null)
    {
        var result = new Dictionary<(string, uint), IReadOnlyList<AfkSpotPointCoord>>();
        if (sPts.Count == 0 || targets.Count == 0)
            return (result, true, 0, 0, 0);

        // Prioritize Forced > highest progress Open > Soon so polite Bear cold quota serves the hottest worlds first
        var prioritized = targets
            .OrderByDescending(t => PriorityScore(t, now))
            .ThenBy(t => CnWorldCatalog.GetBearWorldRank(t.WorldName))
            .ThenBy(t => t.WorldName, StringComparer.Ordinal)
            .ToList();

        var allFromCache = true;
        var bearHits = 0;
        var nestHits = 0;
        var crossCheckHits = 0;
        var nestTargets = new List<ParsedTimerRow>();
        var bearMultiKeys = new HashSet<(string, uint)>();
        var pendingKeys = onProgress != null
            ? prioritized.Select(t => (t.WorldName, t.DisplayInstance)).ToHashSet()
            : null;

        void EmitProgress()
        {
            if (onProgress == null || pendingKeys == null) return;
            onProgress(
                new Dictionary<(string, uint), IReadOnlyList<AfkSpotPointCoord>>(result),
                new HashSet<(string, uint)>(pendingKeys),
                bearHits, nestHits, crossCheckHits);
        }

        void HandleBearResult(ParsedTimerRow t, BearHuntMapFetchResult res)
        {
            allFromCache &= res.FromCache;
            using (res.Doc)
            {
                var aligned = res.Doc != null ? ParseAndAlignBearSpawnPoints(res.Doc.RootElement, sPts) : null;
                var key = (t.WorldName, t.DisplayInstance);
                if (aligned is { Count: > 0 })
                {
                    var localObsForMob = _cache.ReadLocalObservations(territoryId);
                    if (localObsForMob.Count > 0 && t.AnchorAt is { } anc)
                        aligned = ApplyLocalObservationsToBearPoints(aligned, localObsForMob, t.WorldName, t.DisplayInstance, anc.ToUnixTimeMilliseconds());
                    result[key] = aligned;
                    bearHits++;
                    pendingKeys?.Remove(key);
                    if (aligned.Count >= 2)
                    {
                        bearMultiKeys.Add(key);
                        nestTargets.Add(t);
                    }
                }
                else
                {
                    nestTargets.Add(t);
                }
            }
        }

        if (!string.IsNullOrEmpty(_bearHuntMapUrl))
        {
            if (onProgress != null)
            {
                // Progressive mode: resolve all fresh Bear cache hits first (0 network I/O),
                // immediately emit the timer snapshot + cached green points, then gently fetch cold worlds one by one.
                var coldBearQueue = new List<(ParsedTimerRow Target, string BearHunt)>();
                foreach (var t in prioritized)
                {
                    var bearHunt = t.DisplayInstance > 0
                        ? $"{huntKey} {t.DisplayInstance.ToString(CultureInfo.InvariantCulture)}"
                        : huntKey;
                    if (_cache.HasFreshBearCache(_bearHuntMapUrl, bearHunt, t.WorldName, forceRefresh))
                    {
                        var cachedRes = await _cache.PostBearHuntMapAsync(_bearHuntMapUrl, bearHunt, t.WorldName, forceRefresh, token).ConfigureAwait(false);
                        HandleBearResult(t, cachedRes);
                    }
                    else
                    {
                        coldBearQueue.Add((t, bearHunt));
                    }
                }

                // Only emit early stage-1 snapshot when there is actually cold network work left to do.
                var hasColdWork = coldBearQueue.Count > 0 || nestTargets.Count > 0;
                if (hasColdWork)
                    EmitProgress();

                foreach (var (t, bearHunt) in coldBearQueue)
                {
                    token.ThrowIfCancellationRequested();
                    if (!_cache.IsBearPaused && bearBudget.TryConsume())
                    {
                        var res = await _cache.PostBearHuntMapAsync(_bearHuntMapUrl, bearHunt, t.WorldName, forceRefresh, token).ConfigureAwait(false);
                        HandleBearResult(t, res);
                        EmitProgress();
                    }
                    else
                    {
                        nestTargets.Add(t);
                    }
                }
            }
            else
            {
                var bearTasks = new List<(ParsedTimerRow Target, Task<BearHuntMapFetchResult> Task)>();
                Task<(JsonDocument? Doc, bool FromCache)>? liveSnapTask = null;
                foreach (var t in prioritized)
                {
                    var bearHunt = t.DisplayInstance > 0
                        ? $"{huntKey} {t.DisplayInstance.ToString(CultureInfo.InvariantCulture)}"
                        : huntKey;

                    var hasCached = _cache.HasFreshBearCache(_bearHuntMapUrl, bearHunt, t.WorldName, forceRefresh);
                    if (hasCached || (!_cache.IsBearPaused && bearBudget.TryConsume()))
                    {
                        bearTasks.Add((t, _cache.PostBearHuntMapAsync(_bearHuntMapUrl, bearHunt, t.WorldName, forceRefresh, token)));
                    }
                    else
                    {
                        nestTargets.Add(t);
                    }
                }

                // Only prefetch lightweight Nest snapshot (~0.5 KB) in parallel with Bear calls when we already know Nest fallback is needed.
                if (nestTargets.Count > 0)
                    liveSnapTask = _cache.GetJsonOptionalAsync($"{_baseUrl}/api/hunts/snapshot?all_worlds=1&type=hunt", forceRefresh, token);

                if (bearTasks.Count > 0)
                {
                    await Task.WhenAll(bearTasks.Select(x => x.Task)).ConfigureAwait(false);
                    foreach (var (t, task) in bearTasks)
                        HandleBearResult(t, await task.ConfigureAwait(false));
                }

                if (nestTargets.Count > 0)
                {
                    var (liveSnapDoc, liveCached) = liveSnapTask != null
                        ? await liveSnapTask.ConfigureAwait(false)
                        : await _cache.GetJsonOptionalAsync($"{_baseUrl}/api/hunts/snapshot?all_worlds=1&type=hunt", forceRefresh, token).ConfigureAwait(false);
                    allFromCache &= liveCached;
                    IReadOnlyList<ParsedObservation> liveObs;
                    using (liveSnapDoc)
                    {
                        liveObs = liveSnapDoc != null ? ParseObservations(liveSnapDoc.RootElement, territoryId) : [];
                    }
                    var localObs = _cache.ReadLocalObservations(territoryId);
                    if (localObs.Count > 0)
                        liveObs = liveObs.Concat(localObs).ToList();

                    var (nestGreens, histCached) = await ComputeGreenPointsFromNestAsync(
                        territoryId, sPts, nestTargets, liveObs, forceRefresh, token).ConfigureAwait(false);
                    allFromCache &= histCached;
                    ApplyNestGreens(nestGreens);
                }

                return (result, allFromCache, bearHits, nestHits, crossCheckHits);
            }
        }
        else
        {
            nestTargets.AddRange(prioritized);
            if (onProgress != null && nestTargets.Count > 0)
                EmitProgress();
        }

        if (nestTargets.Count > 0)
        {
            // Skip Nest cross-check gracefully when Nest is paused and EVERY target already has a Bear result.
            var hasGap = nestTargets.Any(t => !bearMultiKeys.Contains((t.WorldName, t.DisplayInstance)));
            if (!hasGap && _cache.IsNestPaused)
            {
                return (result, allFromCache, bearHits, nestHits, crossCheckHits);
            }
            token.ThrowIfCancellationRequested();
            var (liveSnapDoc, liveCached) = await _cache.GetJsonOptionalAsync($"{_baseUrl}/api/hunts/snapshot?all_worlds=1&type=hunt", forceRefresh, token).ConfigureAwait(false);
            allFromCache &= liveCached;
            IReadOnlyList<ParsedObservation> liveObs;
            using (liveSnapDoc)
            {
                liveObs = liveSnapDoc != null ? ParseObservations(liveSnapDoc.RootElement, territoryId) : [];
            }
            var localObs = _cache.ReadLocalObservations(territoryId);
            if (localObs.Count > 0)
                liveObs = liveObs.Concat(localObs).ToList();

            if (onProgress != null)
            {
                foreach (var dcGroup in nestTargets.GroupBy(t => t.DataCenter))
                {
                    token.ThrowIfCancellationRequested();
                    var dcList = dcGroup.ToList();
                    var (nestGreens, histCached) = await ComputeGreenPointsFromNestAsync(
                        territoryId, sPts, dcList, liveObs, forceRefresh, token).ConfigureAwait(false);
                    allFromCache &= histCached;
                    ApplyNestGreens(nestGreens);
                    foreach (var t in dcList)
                        pendingKeys?.Remove((t.WorldName, t.DisplayInstance));
                    EmitProgress();
                }
            }
            else
            {
                var (nestGreens, histCached) = await ComputeGreenPointsFromNestAsync(
                    territoryId, sPts, nestTargets, liveObs, forceRefresh, token).ConfigureAwait(false);
                allFromCache &= histCached;
                ApplyNestGreens(nestGreens);
            }
        }

        return (result, allFromCache, bearHits, nestHits, crossCheckHits);

        void ApplyNestGreens(Dictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>> nestGreens)
        {
            foreach (var kv in nestGreens)
            {
                if (kv.Value.Count == 0) continue;
                if (bearMultiKeys.Contains(kv.Key) && result.TryGetValue(kv.Key, out var bearPts))
                {
                    var combined = CombineDualSourcePoints(bearPts, kv.Value);
                    result[kv.Key] = combined;
                    if (combined.Count < bearPts.Count)
                        crossCheckHits++;
                }
                else
                {
                    result[kv.Key] = kv.Value;
                    nestHits++;
                }
            }
        }
    }

    private static IReadOnlyList<AfkSpotPointCoord> ApplyLocalObservationsToBearPoints(
        IReadOnlyList<AfkSpotPointCoord> bearPoints,
        IReadOnlyList<ParsedObservation> localObs,
        string worldName,
        uint displayInstance,
        long anchorMs)
    {
        if (bearPoints.Count <= 1 || localObs.Count == 0) return bearPoints;
        var excluded = new HashSet<int>();
        for (int i = 0; i < localObs.Count; i++)
        {
            var o = localObs[i];
            if (o.TimestampMs < anchorMs || !string.Equals(o.WorldName, worldName, StringComparison.Ordinal)) continue;
            if (displayInstance > 0 && o.Instance != 0 && o.Instance != displayInstance) continue;
            var matched = MatchCanonicalPoint(o.X, o.Y, bearPoints);
            if (matched != null) excluded.Add(matched.Id);
        }
        if (excluded.Count == 0 || excluded.Count >= bearPoints.Count) return bearPoints;
        return bearPoints.Where(p => !excluded.Contains(p.Id)).ToList();
    }

    /// <summary>
    /// Fetches green spawn points for ONE specific world/instance (1 Bear POST, falling back to Nest only if needed).
    /// </summary>
    public async Task<bool> FetchSingleWorldPointAsync(
        uint mobId, string huntKey, uint territoryId, string dataCenter, string worldName, uint displayInstance, CancellationToken token)
    {
        if (string.IsNullOrEmpty(huntKey) || string.IsNullOrEmpty(worldName)) return false;
        var sPts = await GetZoneSPointsAsync(territoryId, token).ConfigureAwait(false);
        if (sPts.Count == 0) return false;
        if (!string.IsNullOrEmpty(_bearHuntMapUrl) && !_cache.IsBearPaused)
        {
            var bearHunt = displayInstance > 0
                ? $"{huntKey} {displayInstance.ToString(CultureInfo.InvariantCulture)}"
                : huntKey;
            var res = await _cache.PostBearHuntMapAsync(_bearHuntMapUrl, bearHunt, worldName, forceRefresh: false, token).ConfigureAwait(false);
            using (res.Doc)
            {
                var aligned = res.Doc != null ? ParseAndAlignBearSpawnPoints(res.Doc.RootElement, sPts) : null;
                if (aligned is { Count: > 0 }) return true;
            }
        }
        // Fallback: check Nest for this single world using the shared timers cache anchor if available
        var timersRes = await FetchTimersBearFirstAsync(forceRefresh: false, cacheOnly: true, token).ConfigureAwait(false);
        using (timersRes.Doc)
        {
            if (timersRes.Doc == null) return false;
            var rows = ParseTimersDocument(timersRes.Doc, timersRes.IsBear, mobId, [dataCenter]);
            var target = rows.FirstOrDefault(r => r.WorldName == worldName && r.DisplayInstance == displayInstance && r.AnchorAt.HasValue);
            if (target == null) return false;
            var (liveSnapDoc, _) = await _cache.GetJsonOptionalAsync($"{_baseUrl}/api/hunts/snapshot?all_worlds=1&type=hunt", false, token).ConfigureAwait(false);
            IReadOnlyList<ParsedObservation> liveObs;
            using (liveSnapDoc)
            {
                liveObs = liveSnapDoc != null ? ParseObservations(liveSnapDoc.RootElement, territoryId) : [];
            }
            var localObs = _cache.ReadLocalObservations(territoryId);
            if (localObs.Count > 0) liveObs = liveObs.Concat(localObs).ToList();
            var (nestGreens, _) = await ComputeGreenPointsFromNestAsync(territoryId, sPts, [target], liveObs, false, token).ConfigureAwait(false);
            return nestGreens.Count > 0;
        }
    }

    /// <summary>
    /// Combines canonical S-rank candidate point sets from Bear Tracker and Nest.
    /// Intersects both sets when both are non-empty so a missed A/B kill on either side is eliminated;
    /// if they are completely disjoint (conflicting stale/bad data), falls back to Bear-first.
    /// </summary>
    public static IReadOnlyList<AfkSpotPointCoord> CombineDualSourcePoints(
        IReadOnlyList<AfkSpotPointCoord>? bearPoints,
        IReadOnlyList<AfkSpotPointCoord>? nestPoints)
    {
        var hasBear = bearPoints is { Count: > 0 };
        var hasNest = nestPoints is { Count: > 0 };
        if (!hasBear) return hasNest ? nestPoints! : Array.Empty<AfkSpotPointCoord>();
        if (!hasNest) return bearPoints!;

        var nestIds = new HashSet<int>(nestPoints!.Count);
        for (int i = 0; i < nestPoints.Count; i++)
            nestIds.Add(nestPoints[i].Id);

        var intersection = new List<AfkSpotPointCoord>(Math.Min(bearPoints!.Count, nestPoints.Count));
        for (int i = 0; i < bearPoints.Count; i++)
        {
            if (nestIds.Contains(bearPoints[i].Id))
                intersection.Add(bearPoints[i]);
        }

        return intersection.Count > 0 ? intersection : bearPoints;
    }

    private static double PriorityScore(ParsedTimerRow row, DateTimeOffset now)
    {
        if (row.WindowStart is not { } oa || row.WindowEnd is not { } fa) return -1000.0;
        if (now >= fa) return 1000.0 + (now - fa).TotalHours;
        if (now >= oa) return (now - oa).TotalSeconds / Math.Max(1.0, (fa - oa).TotalSeconds) * 100.0;
        return -Math.Max(1.0, (oa - now).TotalMinutes);
    }

    /// <summary>
    /// Parses Bear Tracker /public/huntmap spawnPoints and snaps each point onto the canonical
    /// Nest S-rank zone point IDs (#1..#N) within MatchRadius so map labels stay 100% consistent
    /// and non-S points (such as B-rank-only spawns like Il Mheg 29.35, 5.39) are strictly excluded.
    /// </summary>
    public static IReadOnlyList<AfkSpotPointCoord> ParseAndAlignBearSpawnPoints(
        JsonElement root, IReadOnlyList<AfkSpotPointCoord> canonicalPoints)
    {
        var list = new List<AfkSpotPointCoord>();
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("spawnPoints", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;

        var usedIds = new HashSet<int>();
        var nextFallbackId = 1;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            // Bear returns remaining open points (state=false); ignore any point marked state=true just in case
            if (item.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.True) continue;
            if (!TryReadFloat(item, "x", out var x) || !TryReadFloat(item, "y", out var y)) continue;
            if (x is < 1f or > 45f || y is < 1f or > 45f) continue;

            if (canonicalPoints.Count > 0)
            {
                var matched = MatchCanonicalPoint(x, y, canonicalPoints);
                if (matched != null && usedIds.Add(matched.Id))
                    list.Add(matched);
            }
            else
            {
                var id = nextFallbackId++;
                if (usedIds.Add(id))
                    list.Add(new AfkSpotPointCoord(id, MathF.Round(x, 2), MathF.Round(y, 2)));
            }
        }
        list.Sort((a, b) => a.Id.CompareTo(b.Id));
        return list;
    }

    private static AfkSpotPointCoord? MatchCanonicalPoint(float x, float y, IReadOnlyList<AfkSpotPointCoord> canonical)
    {
        AfkSpotPointCoord? best = null;
        double bestDist = MatchRadius;
        for (int i = 0; i < canonical.Count; i++)
        {
            var dx = x - canonical[i].X;
            var dy = y - canonical[i].Y;
            var d = Math.Sqrt(dx * dx + dy * dy);
            if (d <= bestDist)
            {
                bestDist = d;
                best = canonical[i];
            }
        }
        return best;
    }

    private static string FormatSourceSummary(int bearHits, int nestHits, int totalTargets, int crossCheckHits = 0, bool pointsLoading = false, int resolvedCount = 0, bool nestPaused = false, bool cacheOnly = false)
    {
        if (pointsLoading && totalTargets > 0)
            return $"后台排点中 {Math.Min(resolvedCount, totalTargets)}/{totalTargets}";
        if (cacheOnly)
        {
            if (totalTargets <= 0) return "本地缓存 · 点「刷新」更新";
            if (bearHits + nestHits > 0) return $"本地缓存 {bearHits + nestHits}/{totalTargets} · 点「刷新」补齐";
            return "未拉取排点 · 点「刷新」获取";
        }
        if (totalTargets <= 0) return "熊站优先 · 25分钟缓存";
        if (nestPaused && bearHits + nestHits < totalTargets)
            return bearHits > 0
                ? $"熊站 {bearHits}/{totalTargets}（雀巢限流退避中）"
                : "雀巢限流退避中（稍后重试）";
        if (bearHits > 0 && nestHits == 0)
            return crossCheckHits > 0
                ? $"熊站直连 {bearHits}/{totalTargets}（雀巢合验 {crossCheckHits}）"
                : $"熊站直连 {bearHits}/{totalTargets}";
        if (bearHits > 0 && nestHits > 0)
            return crossCheckHits > 0
                ? $"熊站 {bearHits}（合验 {crossCheckHits}）+ 雀巢 {nestHits}"
                : $"熊站 {bearHits} + 雀巢 {nestHits}";
        if (nestHits > 0) return $"雀巢补全 {nestHits}/{totalTargets}";
        return "熊站优先 · 25分钟缓存";
    }

    private async Task<(Dictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>> Greens, bool AllCached)>
        ComputeGreenPointsFromNestAsync(
            uint territoryId,
            IReadOnlyList<AfkSpotPointCoord> sPts,
            IReadOnlyList<ParsedTimerRow> targets,
            IReadOnlyList<ParsedObservation> liveObs,
            bool forceRefresh,
            CancellationToken token)
    {
        var result = new Dictionary<(string, uint), IReadOnlyList<AfkSpotPointCoord>>();
        if (sPts.Count == 0 || targets.Count == 0) return (result, true);

        var byDc = targets.GroupBy(t => t.DataCenter).ToList();
        var allObs = new List<ParsedObservation>(liveObs);
        var resolvedTargets = new List<ParsedTimerRow>();
        var liveWorldSet = new HashSet<string>(liveObs.Select(o => o.WorldName), StringComparer.Ordinal);
        var allFromCache = true;

        // Fetch DCs strictly sequentially so Nest fallback never bursts multiple /history requests into a 429.
        foreach (var grp in byDc)
        {
            token.ThrowIfCancellationRequested();
            var dcTargets = grp.Where(t => t.AnchorAt.HasValue).ToList();
            if (dcTargets.Count == 0) continue;

            var allLabels = dcTargets.Select(t => t.WorldLabel).Where(l => l.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(l => l, StringComparer.Ordinal).ToArray();
            if (allLabels.Length == 0) continue;

            var minAnchorSec = dcTargets.Min(t => t.AnchorAt!.Value.ToUnixTimeSeconds());
            var fromCycleMs = (minAnchorSec / HistoryFromBucketSeconds * HistoryFromBucketSeconds) * 1000L;
            var cacheKey = (territoryId, grp.Key);
            var now = _utcNow();

            // Reuse fresh DC-level observations so switching DCs or toggling "include 3h" only fetches missing worlds.
            string[] labelsToFetch;
            List<ParsedObservation> seedObs;
            var cacheHitAll = false;
            if (!forceRefresh)
            {
                lock (_nestObsLock)
                {
                    if (!_nestObsCache.TryGetValue(cacheKey, out var cached))
                    {
                        var disk = LoadNestObsFromDisk(territoryId, grp.Key);
                        if (disk != null) _nestObsCache[cacheKey] = cached = disk;
                    }
                    if (cached != null &&
                        now >= cached.FetchedAt && now - cached.FetchedAt < NestObsCacheTtl &&
                        fromCycleMs >= cached.FromCycleMs)
                    {
                        var missing = allLabels.Where(l => !cached.CoveredLabels.Contains(l)).ToArray();
                        if (missing.Length == 0)
                        {
                            allObs.AddRange(cached.Observations);
                            resolvedTargets.AddRange(dcTargets);
                            cacheHitAll = true;
                            labelsToFetch = [];
                            seedObs = [];
                        }
                        else
                        {
                            labelsToFetch = missing;
                            seedObs = new List<ParsedObservation>(cached.Observations);
                        }
                    }
                    else
                    {
                        labelsToFetch = allLabels;
                        seedObs = [];
                    }
                }
            }
            else
            {
                labelsToFetch = allLabels;
                seedObs = [];
            }

            if (cacheHitAll) continue;

            var collected = new List<ParsedObservation>(seedObs);
            var allCached = true;
            var b0Ok = false;
            var aOk = true;
            var aAnyOk = false;
            var fetchedObs = new List<ParsedObservation>();
            var lblStr = string.Join(",", labelsToFetch);

            // Step 1: First page of full-cycle Rank-B observations (delta worlds only when partially cached)
            var urlB0 = $"{_baseUrl}/api/hunts/history?all_worlds=1&worlds={lblStr}&type=hunt&territory={territoryId}&rank=B&from={fromCycleMs}&limit={HistoryPageLimit}";
            var (docB0, cachedB0) = await _cache.GetJsonOptionalAsync(urlB0, forceRefresh, token).ConfigureAwait(false);
            allCached &= cachedB0;
            bool rankBHasMore = false;
            int rankBPage0Count = 0;
            var rankBObs = new List<ParsedObservation>();
            using (docB0)
            {
                if (docB0 != null)
                {
                    b0Ok = true;
                    var b0Obs = ParseObservations(docB0.RootElement, territoryId);
                    rankBPage0Count = b0Obs.Count;
                    rankBObs.AddRange(b0Obs);
                    fetchedObs.AddRange(b0Obs);
                    collected.AddRange(b0Obs);
                    rankBHasMore = docB0.RootElement.TryGetProperty("hasMore", out var hmB) && hmB.ValueKind == JsonValueKind.True;
                }
            }

            // Step 2: At most 1 Rank-A history page per DC (no offset-reset refetch when labels narrow).
            var workingA = new Dictionary<(string World, uint Inst), (long AnchorMs, HashSet<int> Excluded)>();
            foreach (var t in dcTargets)
                workingA[(t.WorldName, t.DisplayInstance)] = (t.AnchorAt!.Value.ToUnixTimeMilliseconds(), new HashSet<int>());
            ApplyObservationsGoldenRule(sPts, liveObs, workingA);
            ApplyObservationsGoldenRule(sPts, rankBObs, workingA);

            if (!b0Ok && _cache.IsNestPaused)
            {
                aOk = false;
            }
            else
            {
                for (int page = 0; page < MaxRankAPagesPerDc; page++)
                {
                    var unresolved = dcTargets
                        .Where(t => workingA[(t.WorldName, t.DisplayInstance)].Excluded.Count < sPts.Count - 1)
                        .ToList();
                    if (unresolved.Count == 0)
                        break;

                    var offset = page * HistoryPageLimit;
                    var urlA = $"{_baseUrl}/api/hunts/history?all_worlds=1&worlds={lblStr}&type=hunt&territory={territoryId}&rank=A&from={fromCycleMs}&limit={HistoryPageLimit}&offset={offset}";
                    var (docA, cachedA) = await _cache.GetJsonOptionalAsync(urlA, forceRefresh, token).ConfigureAwait(false);
                    allCached &= cachedA;
                    if (docA == null) { aOk = false; break; }

                    bool hasMore;
                    int count;
                    using (docA)
                    {
                        aAnyOk = true;
                        var pageObs = ParseObservations(docA.RootElement, territoryId);
                        count = pageObs.Count;
                        fetchedObs.AddRange(pageObs);
                        collected.AddRange(pageObs);
                        ApplyObservationsGoldenRule(sPts, pageObs, workingA);
                        hasMore = docA.RootElement.TryGetProperty("hasMore", out var hm) && hm.ValueKind == JsonValueKind.True;
                    }
                    if (!hasMore || count < HistoryPageLimit) break;
                }
            }

            // Combine all fetched Rank-A + Rank-B observations (extra Rank-B pages disabled by MaxExtraRankBPagesPerDc = 0).
            var working = new Dictionary<(string World, uint Inst), (long AnchorMs, HashSet<int> Excluded)>();
            foreach (var t in dcTargets)
                working[(t.WorldName, t.DisplayInstance)] = (t.AnchorAt!.Value.ToUnixTimeMilliseconds(), new HashSet<int>());
            ApplyObservationsGoldenRule(sPts, liveObs, working);
            ApplyObservationsGoldenRule(sPts, collected.OrderByDescending(o => o.TimestampMs).ToList(), working);

            if (MaxExtraRankBPagesPerDc > 0 && rankBHasMore && rankBPage0Count >= HistoryPageLimit && !_cache.IsNestPaused)
            {
                var bOffset = HistoryPageLimit;
                for (int extra = 0; extra < MaxExtraRankBPagesPerDc; extra++)
                {
                    var unresolved = dcTargets
                        .Where(t => working[(t.WorldName, t.DisplayInstance)].Excluded.Count < sPts.Count - 1)
                        .ToList();
                    if (unresolved.Count == 0) break;

                    var urlB = $"{_baseUrl}/api/hunts/history?all_worlds=1&worlds={lblStr}&type=hunt&territory={territoryId}&rank=B&from={fromCycleMs}&limit={HistoryPageLimit}&offset={bOffset}";
                    var (docB, cachedB) = await _cache.GetJsonOptionalAsync(urlB, forceRefresh, token).ConfigureAwait(false);
                    allCached &= cachedB;
                    if (docB == null) break;

                    bool hasMore;
                    int count;
                    using (docB)
                    {
                        var pageObs = ParseObservations(docB.RootElement, territoryId);
                        count = pageObs.Count;
                        fetchedObs.AddRange(pageObs);
                        collected.AddRange(pageObs);
                        ApplyObservationsGoldenRule(sPts, pageObs, working);
                        hasMore = docB.RootElement.TryGetProperty("hasMore", out var hm) && hm.ValueKind == JsonValueKind.True;
                    }
                    if (!hasMore || count < HistoryPageLimit) break;
                    bOffset += HistoryPageLimit;
                }
            }

            // Only mark labels as covered when EVERY requested page succeeded.
            // A failed 429/timeout/5xx response must NEVER poison the 25-min cache with empty results.
            if (b0Ok && aOk)
            {
                lock (_nestObsLock)
                {
                    if (!_nestObsCache.TryGetValue(cacheKey, out var entry) ||
                        forceRefresh || now < entry.FetchedAt || now - entry.FetchedAt >= NestObsCacheTtl || fromCycleMs < entry.FromCycleMs)
                    {
                        entry = new NestObsCacheEntry { FetchedAt = now, FromCycleMs = fromCycleMs };
                        _nestObsCache[cacheKey] = entry;
                    }
                    foreach (var l in labelsToFetch) entry.CoveredLabels.Add(l);
                    AppendUniqueObservations(entry.Observations, fetchedObs);
                    SaveNestObsToDisk(territoryId, grp.Key, entry);
                }
            }
            else if (fetchedObs.Count > 0)
            {
                lock (_nestObsLock)
                {
                    if (!_nestObsCache.TryGetValue(cacheKey, out var entry) ||
                        now < entry.FetchedAt || now - entry.FetchedAt >= NestObsCacheTtl || fromCycleMs < entry.FromCycleMs)
                    {
                        entry = new NestObsCacheEntry { FetchedAt = now, FromCycleMs = fromCycleMs };
                        _nestObsCache[cacheKey] = entry;
                    }
                    AppendUniqueObservations(entry.Observations, fetchedObs);
                    SaveNestObsToDisk(territoryId, grp.Key, entry);
                }
            }

            allObs.AddRange(collected);
            allFromCache &= allCached;

            if (b0Ok || aAnyOk || seedObs.Count > 0)
            {
                resolvedTargets.AddRange(dcTargets);
            }
            else
            {
                foreach (var t in dcTargets)
                    if (liveWorldSet.Contains(t.WorldName))
                        resolvedTargets.Add(t);
            }
        }

        if (resolvedTargets.Count > 0)
        {
            var computed = ResolveGreensLocally(sPts, resolvedTargets, allObs);
            foreach (var kv in computed)
                result[kv.Key] = kv.Value;
        }

        return (result, allFromCache);
    }

    public static Dictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>> ResolveGreensLocally(
        IReadOnlyList<AfkSpotPointCoord> sPts,
        IReadOnlyList<ParsedTimerRow> targets,
        IReadOnlyList<ParsedObservation> observations)
    {
        var state = new Dictionary<(string World, uint Inst), (long AnchorMs, HashSet<int> Excluded)>();
        foreach (var t in targets)
        {
            if (t.AnchorAt is { } anchor)
                state[(t.WorldName, t.DisplayInstance)] = (anchor.ToUnixTimeMilliseconds(), new HashSet<int>());
        }

        var ordered = observations.OrderByDescending(o => o.TimestampMs).ToList();
        ApplyObservationsGoldenRule(sPts, ordered, state);

        var greens = new Dictionary<(string, uint), IReadOnlyList<AfkSpotPointCoord>>();
        foreach (var kv in state)
        {
            var list = new List<AfkSpotPointCoord>();
            for (int i = 0; i < sPts.Count; i++)
                if (!kv.Value.Excluded.Contains(i))
                    list.Add(sPts[i]);
            greens[kv.Key] = list;
        }
        return greens;
    }

    private static void ApplyObservationsGoldenRule(
        IReadOnlyList<AfkSpotPointCoord> sPts,
        IReadOnlyList<ParsedObservation> observations,
        Dictionary<(string World, uint Inst), (long AnchorMs, HashSet<int> Excluded)> state)
    {
        if (sPts.Count == 0 || observations.Count == 0) return;
        foreach (var obs in observations)
        {
            (string World, uint Inst) key = (obs.WorldName, obs.Instance);
            if (!state.TryGetValue(key, out var entry))
            {
                key = (obs.WorldName, 0u);
                if (!state.TryGetValue(key, out entry)) continue;
            }
            if (obs.TimestampMs < entry.AnchorMs) continue;
            if (entry.Excluded.Count >= sPts.Count - 1) continue;

            int bestIdx = -1;
            double bestDist = MatchRadius;
            for (int i = 0; i < sPts.Count; i++)
            {
                var dx = obs.X - sPts[i].X;
                var dy = obs.Y - sPts[i].Y;
                var d = Math.Sqrt(dx * dx + dy * dy);
                if (d <= bestDist)
                {
                    bestDist = d;
                    bestIdx = i;
                }
            }
            if (bestIdx >= 0 && !entry.Excluded.Contains(bestIdx))
            {
                if (entry.Excluded.Count + 1 < sPts.Count)
                    entry.Excluded.Add(bestIdx);
            }
        }
    }

    public static IReadOnlyList<AfkSpotPointCoord> ParseZoneSPoints(JsonElement root)
    {
        var list = new List<AfkSpotPointCoord>();
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("spawn_points", out var pts) || pts.ValueKind != JsonValueKind.Array)
            return list;

        int id = 1;
        foreach (var pt in pts.EnumerateArray())
        {
            if (pt.ValueKind != JsonValueKind.Object) continue;
            if (!pt.TryGetProperty("eligible_ranks", out var ranks) || ranks.ValueKind != JsonValueKind.Array) continue;
            var isS = false;
            foreach (var r in ranks.EnumerateArray())
                if (r.ValueKind == JsonValueKind.String && string.Equals(r.GetString(), "S", StringComparison.OrdinalIgnoreCase))
                { isS = true; break; }
            if (!isS) continue;
            if (TryReadFloat(pt, "x", out var x) && TryReadFloat(pt, "y", out var y))
                list.Add(new AfkSpotPointCoord(id++, MathF.Round(x, 2), MathF.Round(y, 2)));
        }
        return list;
    }

    private (Dictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>> Greens, int BearHits, int NestHits)
        ReadCachedGreensAnyAge(string huntKey, uint territoryId, IReadOnlyList<AfkSpotPointCoord> sPts, IReadOnlyList<ParsedTimerRow> targets)
    {
        var greens = new Dictionary<(string WorldName, uint DisplayInstance), IReadOnlyList<AfkSpotPointCoord>>();
        var bearHits = 0;
        var nestHits = 0;
        if (sPts.Count == 0 || targets.Count == 0) return (greens, 0, 0);

        var remaining = new List<ParsedTimerRow>();
        foreach (var t in targets)
        {
            var foundBear = false;
            if (!string.IsNullOrEmpty(_bearHuntMapUrl))
            {
                var bearHunt = t.DisplayInstance > 0
                    ? $"{huntKey} {t.DisplayInstance.ToString(CultureInfo.InvariantCulture)}"
                    : huntKey;
                var cacheKey = BucketFeedCache.BuildBearCacheKey(_bearHuntMapUrl, bearHunt, t.WorldName);
                if (_cache.TryGetCachedJsonAnyAge(cacheKey, out var doc, out _))
                {
                    using (doc)
                    {
                        var aligned = doc != null ? ParseAndAlignBearSpawnPoints(doc.RootElement, sPts) : null;
                        if (aligned is { Count: > 0 })
                        {
                            greens[(t.WorldName, t.DisplayInstance)] = aligned;
                            bearHits++;
                            foundBear = true;
                        }
                    }
                }
            }
            if (!foundBear) remaining.Add(t);
        }

        if (remaining.Count > 0)
        {
            var obs = new List<ParsedObservation>(_cache.ReadLocalObservations(territoryId));
            var coveredTargets = new List<ParsedTimerRow>();
            lock (_nestObsLock)
            {
                foreach (var t in remaining)
                {
                    if (!_nestObsCache.TryGetValue((territoryId, t.DataCenter), out var entry))
                    {
                        var disk = LoadNestObsFromDisk(territoryId, t.DataCenter);
                        if (disk != null) _nestObsCache[(territoryId, t.DataCenter)] = entry = disk;
                    }
                    if (entry != null &&
                        (entry.CoveredLabels.Contains(t.WorldLabel) || obs.Any(o => o.WorldName == t.WorldName)))
                    {
                        obs.AddRange(entry.Observations);
                        coveredTargets.Add(t);
                    }
                }
            }
            if (coveredTargets.Count > 0)
            {
                var computed = ResolveGreensLocally(sPts, coveredTargets, obs);
                foreach (var kv in computed)
                {
                    if (kv.Value.Count > 0)
                    {
                        greens[kv.Key] = kv.Value;
                        nestHits++;
                    }
                }
            }
        }
        return (greens, bearHits, nestHits);
    }

    private static void AppendUniqueObservations(List<ParsedObservation> target, List<ParsedObservation> incoming)
    {
        if (incoming.Count == 0) return;
        var seen = new HashSet<ParsedObservation>(target);
        for (int i = 0; i < incoming.Count; i++)
        {
            var obs = incoming[i];
            if (seen.Add(obs)) target.Add(obs);
        }
    }

    public static List<ParsedTimerRow> ParseBearAllTimers(JsonElement root, uint mobId, IReadOnlyList<string> dcs, DateTimeOffset? referenceNow = null)
    {
        if (!MobIdToBearName.TryGetValue(mobId, out var expectedName)) return [];
        var dcSet = dcs.ToHashSet(StringComparer.Ordinal);
        var rows = new List<ParsedTimerRow>();
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("timers", out var timers) || timers.ValueKind != JsonValueKind.Array)
            return rows;

        var maxSeconds = (decimal)((referenceNow ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds() / 1000.0 + 30.0);
        var grouped = new Dictionary<string, List<(uint RawInst, DateTimeOffset? AnchorAt, bool Maint, bool Missing)>>(StringComparer.Ordinal);
        foreach (var tm in timers.EnumerateArray())
        {
            if (tm.ValueKind != JsonValueKind.Object) continue;
            var worldName = ReadString(tm, "worldName");
            if (string.IsNullOrEmpty(worldName)) continue;
            var dc = CnWorldCatalog.ResolveDataCenter(worldName);
            if (!dcSet.Contains(dc)) continue;

            var huntName = ReadString(tm, "huntName");
            var huntKey = ReadString(tm, "huntKey");
            if (!TryMatchBearHunt(huntKey.Length > 0 ? huntKey : huntName, expectedName, out var inst) &&
                !TryMatchBearHunt(huntName, expectedName, out inst))
                continue;

            var isMaint = tm.TryGetProperty("isMaint", out var mEl) && mEl.ValueKind == JsonValueKind.True;
            var missing = tm.TryGetProperty("missingCounter", out var mcEl) && mcEl.ValueKind == JsonValueKind.Number &&
                          mcEl.TryGetDecimal(out var mc) && mc != 0m;
            DateTimeOffset? anchor = null;
            if (!missing && tm.TryGetProperty("lastDeathTime", out var dEl) && dEl.ValueKind == JsonValueKind.Number &&
                dEl.TryGetDecimal(out var sec) && sec > 0m && sec <= maxSeconds)
            {
                var ms = (long)decimal.Truncate(sec * 1000m);
                if (ms > 0) anchor = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            }

            if (!grouped.TryGetValue(worldName, out var list))
                grouped[worldName] = list = new();
            list.Add((inst, anchor, isMaint, missing));
        }

        foreach (var dc in dcs)
        {
            if (!AfkSpotClient.DcWorlds.TryGetValue(dc, out var dcWorlds)) continue;
            foreach (var worldName in dcWorlds)
            {
                var label = WorldToNestLabel.TryGetValue(worldName, out var lbl) ? lbl : "";
                if (!grouped.TryGetValue(worldName, out var list) || list.Count == 0)
                {
                    rows.Add(new(dc, worldName, label, 0u, 0u, null, null, null, false, "unknown", null));
                    continue;
                }
                var multiInst = list.Count > 1 || list.Any(x => x.RawInst > 0);
                foreach (var item in list)
                {
                    var displayInst = multiInst ? Math.Clamp(item.RawInst == 0 ? 1u : item.RawInst, 1u, 9u) : 0u;
                    if (item.AnchorAt is not { } anchor)
                    {
                        rows.Add(new(dc, worldName, label, displayInst, item.RawInst, null, null, null, item.Maint, "unknown", null));
                        continue;
                    }
                    var minH = item.Maint ? 50.4 : 84.0;
                    var maxH = item.Maint ? 79.2 : 132.0;
                    rows.Add(new(dc, worldName, label, displayInst, item.RawInst, anchor,
                        anchor.AddHours(minH), anchor.AddHours(maxH), item.Maint, "bear", null));
                }
            }
        }
        return rows;
    }

    private static bool TryMatchBearHunt(string raw, string expectedBase, out uint instance)
    {
        instance = 0;
        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return false;
        if (string.Equals(trimmed, expectedBase, StringComparison.OrdinalIgnoreCase))
            return true;
        if (trimmed.Length >= expectedBase.Length + 2 &&
            trimmed.StartsWith(expectedBase, StringComparison.OrdinalIgnoreCase) &&
            trimmed[expectedBase.Length] == ' ' &&
            trimmed[^1] is >= '1' and <= '9' &&
            trimmed.AsSpan(expectedBase.Length).Trim().Length == 1)
        {
            instance = (uint)(trimmed[^1] - '0');
            return true;
        }
        return false;
    }

    public static List<ParsedTimerRow> ParseAllSRankTimers(JsonElement root, uint mobId, IReadOnlyList<string> dcs)
    {
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (var mob in results.EnumerateArray())
            {
                if (mob.ValueKind != JsonValueKind.Object) continue;
                if ((TryReadUInt(mob, "id", out var id) && id == mobId) ||
                    (TryReadUInt(mob, "rawId", out var rawId) && rawId == mobId))
                    return ParseMobTimers(mob, dcs);
            }
            return [];
        }
        return ParseMobTimers(root, dcs);
    }

    public static List<ParsedTimerRow> ParseMobTimers(JsonElement root, IReadOnlyList<string> dcs)
    {
        var dcSet = dcs.ToHashSet(StringComparer.Ordinal);
        var rows = new List<ParsedTimerRow>();
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("worlds", out var worlds) || worlds.ValueKind != JsonValueKind.Array)
            return rows;

        foreach (var w in worlds.EnumerateArray())
        {
            if (w.ValueKind != JsonValueKind.Object ||
                !w.TryGetProperty("world", out var wObj) || wObj.ValueKind != JsonValueKind.Object)
                continue;

            var worldName = ReadString(wObj, "name");
            var dc = ReadString(wObj, "dc");
            if (string.IsNullOrEmpty(dc)) dc = AfkSpotClient.ResolveDataCenter(worldName);
            if (string.IsNullOrEmpty(worldName) || !dcSet.Contains(dc)) continue;

            var label = ReadString(wObj, "label");
            if (string.IsNullOrEmpty(label) && WorldToNestLabel.TryGetValue(worldName, out var mapped))
                label = mapped;

            var instCount = w.TryGetProperty("instance_count", out var icEl) && icEl.TryGetInt32(out var ic) ? ic : 1;
            if (!w.TryGetProperty("timers", out var timersEl) || timersEl.ValueKind != JsonValueKind.Array || timersEl.GetArrayLength() == 0)
            {
                rows.Add(new(dc, worldName, label, 0u, 0u, null, null, null, false, "unknown", null));
                continue;
            }

            var multiInstance = instCount > 1 || timersEl.GetArrayLength() > 1;
            foreach (var tm in timersEl.EnumerateArray())
            {
                if (tm.ValueKind != JsonValueKind.Object) continue;
                var rawInst = tm.TryGetProperty("instance", out var iEl) && iEl.TryGetUInt32(out var iv) ? iv : 0u;
                var displayInst = multiInstance ? Math.Clamp(rawInst == 0 ? 1u : rawInst, 1u, 9u) : 0u;
                var anchorKind = ReadString(tm, "anchor");
                var maint = string.Equals(anchorKind, "reboot", StringComparison.OrdinalIgnoreCase);
                var anchorAt = ReadIsoTime(tm, "anchor_at") ?? ReadIsoTime(tm, "last_killed_at");
                var winStart = ReadIsoTime(tm, "window_start");
                var winEnd = ReadIsoTime(tm, "window_end");
                var state = ReadString(tm, "state");
                double? pct = tm.TryGetProperty("percent", out var pEl) && pEl.ValueKind == JsonValueKind.Number && pEl.TryGetDouble(out var pv) ? pv : null;
                rows.Add(new(dc, worldName, label, displayInst, rawInst, anchorAt, winStart, winEnd, maint, state, pct));
            }
        }
        return rows;
    }

    public static List<ParsedObservation> ParseObservations(JsonElement root, uint territoryFilter)
    {
        var list = new List<ParsedObservation>();
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("results", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            if (!TryReadUInt(row, "territoryId", out var tid) || (territoryFilter != 0 && tid != territoryFilter))
                continue;
            var worldName = ReadString(row, "worldName");
            if (string.IsNullOrEmpty(worldName)) continue;
            if (!TryReadFloat(row, "x", out var x) || !TryReadFloat(row, "y", out var y)) continue;
            if (x is < 1f or > 45f || y is < 1f or > 45f) continue;

            long ts = 0;
            if (row.TryGetProperty("lastUpdated", out var lu) && lu.ValueKind == JsonValueKind.Number && lu.TryGetInt64(out var luv) && luv > 0)
                ts = luv;
            else if (row.TryGetProperty("endedAt", out var ea) && ea.ValueKind == JsonValueKind.Number && ea.TryGetInt64(out var eav) && eav > 0)
                ts = eav;
            if (ts <= 0) continue;

            TryReadUInt(row, "instance", out var inst);
            if (inst > 9) continue;
            var rank = ReadString(row, "rank");
            if (!string.Equals(rank, "A", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(rank, "B", StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(new ParsedObservation(worldName, tid, inst, x, y, ts, rank));
        }
        return list;
    }

    private static IReadOnlyList<string> ResolveDcs(string dcFilter) =>
        !string.IsNullOrWhiteSpace(dcFilter) && AfkSpotClient.DcWorlds.ContainsKey(dcFilter)
            ? new[] { dcFilter }
            : AfkSpotClient.DataCenters.ToArray();

    private static string FormatScope(IReadOnlyList<string> dcs) =>
        dcs.Count >= 4 ? "四大区" : string.Join(" / ", dcs);

    private static int CountWorlds(IReadOnlyList<string> dcs)
    {
        int total = 0;
        foreach (var dc in dcs)
            if (AfkSpotClient.DcWorlds.TryGetValue(dc, out var ws)) total += ws.Length;
        return total;
    }

    private static string ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "") : "";

    private static DateTimeOffset? ReadIsoTime(JsonElement obj, string name)
    {
        var s = ReadString(obj, name);
        return s.Length > 0 && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt)
            ? dt : null;
    }

    private static bool TryReadFloat(JsonElement obj, string name, out float value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var p)) return false;
        if (p.ValueKind == JsonValueKind.Number) return p.TryGetSingle(out value) && float.IsFinite(value);
        if (p.ValueKind == JsonValueKind.String)
            return float.TryParse(p.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
        return false;
    }

    private static bool TryReadUInt(JsonElement obj, string name, out uint value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var p)) return false;
        if (p.ValueKind == JsonValueKind.Number) return p.TryGetUInt32(out value);
        if (p.ValueKind == JsonValueKind.String)
            return uint.TryParse(p.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
        return false;
    }

    public void Dispose()
    {
        if (_ownsCache) _cache.Dispose();
    }
}
