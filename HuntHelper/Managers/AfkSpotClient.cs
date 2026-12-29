using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HuntHelper.Utilities;

namespace HuntHelper.Managers;

public enum AfkSpotStage { Forced, Open, Soon }

public sealed record AfkHuntDefinition(
    string HuntKey,
    string NameCn,
    string ZoneCn,
    string Expansion,
    uint TerritoryId,
    uint MapId,
    uint MobId,
    double MinHours = 84.0,
    double MaxHours = 132.0);

public sealed record AfkSpotPointCoord(int Id, float X, float Y);

public sealed record AfkSpotWorldEntry(
    string DataCenter,
    string WorldName,
    AfkSpotStage Stage,
    int Percent,
    string Tag,
    string ShortTag,
    string SubText,
    long RemainingToOpenSec,
    int GreenCount,
    int[] GreenPointIds);

public sealed record AfkSpotActivePoint(
    int Id,
    float X,
    float Y,
    IReadOnlyList<AfkSpotWorldEntry> Worlds);

public sealed record AfkSpotMultiPointWorld(
    string DataCenter,
    string WorldName,
    AfkSpotStage Stage,
    string ShortTag,
    int GreenCount,
    int[] PointIds);

public sealed record AfkSpotZoneBlock(
    AfkHuntDefinition Hunt,
    float GridDimension,
    IReadOnlyList<AfkSpotPointCoord> AllValidPoints,
    IReadOnlyList<AfkSpotActivePoint> ActivePoints,
    IReadOnlyList<AfkSpotMultiPointWorld> MultiPointWorlds,
    int OpenWorldCount,
    int ForcedWorldCount,
    int SoonWorldCount,
    IReadOnlyList<AfkSpotNearestPreview>? CoolingWorlds = null,
    IReadOnlyList<AfkSpotWorldEntry>? UnmappedOpenWorlds = null,
    IReadOnlyList<AfkSpotWorldEntry>? PendingPointWorlds = null,
    bool PointsLoading = false)
{
    public IReadOnlyList<AfkSpotNearestPreview> CoolingList => CoolingWorlds ?? Array.Empty<AfkSpotNearestPreview>();
    public IReadOnlyList<AfkSpotWorldEntry> UnmappedOpenList => UnmappedOpenWorlds ?? Array.Empty<AfkSpotWorldEntry>();
    public IReadOnlyList<AfkSpotWorldEntry> PendingPointList => PendingPointWorlds ?? Array.Empty<AfkSpotWorldEntry>();
}

public sealed record AfkSpotNearestPreview(
    string DataCenter,
    string WorldName,
    string ZoneCn,
    string NameCn,
    DateTimeOffset OpensAt,
    long RemainingSec);

public sealed record AfkSpotSnapshot(
    DateTimeOffset FetchedAt,
    string DcScope,
    bool IncludeSoon,
    IReadOnlyList<AfkSpotZoneBlock> Blocks,
    IReadOnlyList<AfkSpotNearestPreview> Nearest,
    string? WarningNote = null,
    string? SourceSummary = null);

/// <summary>
/// Bear-first, Nest-fallback client for CN AFK S-rank spawn points (Ihnuxokiy / Burfurlur / Aglaope).
/// Shares the 15-minute BucketFeedCache with polite rate-limit protection for both upstream services.
/// </summary>
public sealed class AfkSpotClient : IDisposable
{
    public const string DefaultBaseUrl = NestDirectSpotService.DefaultNestBaseUrl;
    public const long SoonWindowSeconds = 3 * 3600;

    public static readonly IReadOnlyList<string> DataCenters = CnWorldCatalog.DataCenters;

    public static readonly IReadOnlyDictionary<string, string[]> DcWorlds = CnWorldCatalog.DcWorlds;

    public static readonly IReadOnlyList<AfkHuntDefinition> AfkHunts =
    [
        new("Ihnuxokiy", "伊努索奇", "克扎玛乌卡湿地", "7.0", 1188, 858, 13444),
        new("Burfurlur the Canny", "布弗鲁", "迷津", "6.0", 956, 695, 10617),
        new("Aglaope", "阿格拉俄珀", "伊尔美格", "5.0", 816, 494, 8653),
    ];

    public static string ResolveDataCenter(string worldName) => CnWorldCatalog.ResolveDataCenter(worldName);

    public static string DcShortBadge(string dc) => dc switch
    {
        "豆豆柴" => "狗",
        "猫小胖" => "猫",
        "陆行鸟" => "鸟",
        "莫古力" => "猪",
        _ => dc.Length > 0 ? dc[..1] : "?"
    };

    internal static string FormatDur(long seconds) =>
        BearRiftWindow.FormatDuration(TimeSpan.FromSeconds(Math.Max(0, seconds)));

    private readonly BucketFeedCache _cache;
    private readonly bool _ownsCache;
    private readonly NestDirectSpotService _direct;

    public AfkSpotClient(
        string baseUrl = DefaultBaseUrl,
        BucketFeedCache? sharedCache = null,
        Func<DateTimeOffset>? utcNow = null,
        string bearHuntMapUrl = NestDirectSpotService.DefaultBearHuntMapUrl,
        bool useBuiltInZonePoints = true,
        string bearTrackerRootUrl = BucketFeedCache.DefaultBearTrackerRoot)
    {
        var clock = utcNow ?? (() => DateTimeOffset.UtcNow);
        _ownsCache = sharedCache == null;
        _cache = sharedCache ?? new BucketFeedCache(utcNow: clock);
        _direct = new NestDirectSpotService(_cache, baseUrl, clock, bearHuntMapUrl, useBuiltInZonePoints, bearTrackerRootUrl);
    }

    public AfkSpotClient(
        HttpMessageHandler handler,
        string baseUrl = DefaultBaseUrl,
        Func<DateTimeOffset>? utcNow = null,
        string bearHuntMapUrl = NestDirectSpotService.DefaultBearHuntMapUrl)
    {
        var clock = utcNow ?? (() => DateTimeOffset.UtcNow);
        _ownsCache = true;
        _cache = new BucketFeedCache(handler, clock);
        _direct = new NestDirectSpotService(_cache, baseUrl, clock, bearHuntMapUrl);
    }

    public int GetRefreshCooldownSeconds() => _direct.GetAfkRefreshCooldownSeconds();

    public PointCenterCacheSummary GetCacheSummary() => _direct.GetCacheSummary();

    public Task<bool> FetchSingleWorldAsync(uint mobId, string huntKey, uint territoryId, string dataCenter, string worldName, CancellationToken token) =>
        _direct.FetchSingleWorldPointAsync(mobId, huntKey, territoryId, dataCenter, worldName, 0u, token);

    public Task<AfkSpotSnapshot> FetchAsync(string dcFilter, bool includeSoon, CancellationToken token) =>
        FetchAsync(dcFilter, includeSoon, forceRefresh: false, token);

    public Task<AfkSpotSnapshot> FetchAsync(string dcFilter, bool includeSoon, bool forceRefresh, CancellationToken token) =>
        _direct.FetchAfkAsync(dcFilter, includeSoon, forceRefresh, token, activeHuntKey: null, onProgress: null, cacheOnly: false);

    public Task<AfkSpotSnapshot> FetchCachedOnlyAsync(string dcFilter, bool includeSoon, string? activeHuntKey, CancellationToken token) =>
        _direct.FetchAfkAsync(dcFilter, includeSoon, forceRefresh: false, token, activeHuntKey, onProgress: null, cacheOnly: true);

    public Task<AfkSpotSnapshot> FetchProgressiveAsync(
        string dcFilter, bool includeSoon, bool forceRefresh, string? activeHuntKey,
        Action<AfkSpotSnapshot> onProgress, CancellationToken token) =>
        _direct.FetchAfkAsync(dcFilter, includeSoon, forceRefresh, token, activeHuntKey, onProgress, cacheOnly: false);

    public void Dispose()
    {
        if (_ownsCache) _cache.Dispose();
    }
}
