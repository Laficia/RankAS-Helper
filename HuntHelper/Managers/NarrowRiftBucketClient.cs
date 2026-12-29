using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Managers;

public enum RiftBucketStage { Forced, Open, Cooling, Unknown }

public sealed record RiftBucketWorldStatus(
    string DataCenter,
    string WorldName,
    uint Instance,
    RiftBucketStage Stage,
    int Percent,
    double ProgressScore,
    string Tag,
    string Detail,
    DateTimeOffset? OpensAt,
    DateTimeOffset? ForcedAt,
    bool MaintenanceCycle,
    double KillUnix,
    IReadOnlyList<AfkSpotPointCoord> GreenPoints)
{
    public string ScopeKey => $"{WorldName}#{Instance}";
}

public sealed record RiftBucketStopRow(
    string DataCenter,
    string WorldName,
    uint Instance,
    RiftBucketStage Stage,
    int Percent,
    double ProgressScore,
    string Tag,
    string Detail,
    DateTimeOffset? OpensAt,
    DateTimeOffset? ForcedAt,
    bool MaintenanceCycle,
    int PointId,
    float X,
    float Y,
    int GreenCount,
    int[] GreenPointIds)
{
    public string RowKey => $"{WorldName}#{Instance}#{PointId}";
}

public sealed record RiftBucketActivePoint(
    int Id,
    float X,
    float Y,
    IReadOnlyList<RiftBucketStopRow> Stops);

public sealed record NarrowRiftBucketSnapshot(
    DateTimeOffset FetchedAt,
    string DcScope,
    bool FromCache,
    float GridDimension,
    IReadOnlyList<AfkSpotPointCoord> AllValidPoints,
    IReadOnlyList<RiftBucketStopRow> OpenStops,
    IReadOnlyList<RiftBucketActivePoint> ActivePoints,
    IReadOnlyList<RiftBucketWorldStatus> MultiPointWorlds,
    IReadOnlyList<RiftBucketWorldStatus> UnmappedOpenWorlds,
    IReadOnlyList<RiftBucketWorldStatus> CoolingWorlds,
    IReadOnlyList<RiftBucketWorldStatus> UnknownWorlds,
    int TotalForced,
    int TotalOpen,
    int TotalWorlds,
    string? WarningNote = null,
    string? SourceSummary = null,
    IReadOnlyList<RiftBucketWorldStatus>? PendingPointWorlds = null,
    bool PointsLoading = false)
{
    public IReadOnlyList<RiftBucketWorldStatus> PendingPointList => PendingPointWorlds ?? Array.Empty<RiftBucketWorldStatus>();
}

/// <summary>
/// Bear-first, Nest-fallback client for Ultima Thule S-rank (Narrow-rift / 狭缝).
/// Shares the 15-minute BucketFeedCache across all Point Center tabs with polite rate-limit
/// protection for both upstream services.
/// </summary>
public sealed class NarrowRiftBucketClient : IDisposable
{
    public const string HuntKey = "Narrow-rift";
    public const string HuntNameCn = "狭缝";
    public const string ZoneNameCn = "天外天垓";
    public const uint TerritoryId = 960;
    public const uint MapId = 699;
    public const uint MobId = 10622;

    private readonly BucketFeedCache _cache;
    private readonly bool _ownsCache;
    private readonly NestDirectSpotService _direct;

    public NarrowRiftBucketClient(
        BucketFeedCache? sharedCache = null,
        string baseUrl = AfkSpotClient.DefaultBaseUrl,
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

    public NarrowRiftBucketClient(
        HttpMessageHandler handler,
        string baseUrl = AfkSpotClient.DefaultBaseUrl,
        Func<DateTimeOffset>? utcNow = null,
        string bearHuntMapUrl = NestDirectSpotService.DefaultBearHuntMapUrl)
    {
        var clock = utcNow ?? (() => DateTimeOffset.UtcNow);
        _ownsCache = true;
        _cache = new BucketFeedCache(handler, clock);
        _direct = new NestDirectSpotService(_cache, baseUrl, clock, bearHuntMapUrl);
    }

    public int GetRefreshCooldownSeconds() => _direct.GetRiftRefreshCooldownSeconds();

    public PointCenterCacheSummary GetCacheSummary() => _direct.GetCacheSummary();

    public Task<bool> FetchSingleWorldAsync(string dataCenter, string worldName, uint displayInstance, CancellationToken token) =>
        _direct.FetchSingleWorldPointAsync(MobId, HuntKey, TerritoryId, dataCenter, worldName, displayInstance, token);

    public Task<NarrowRiftBucketSnapshot> FetchAsync(string dcFilter, bool forceRefresh, CancellationToken token) =>
        _direct.FetchNarrowRiftAsync(dcFilter, forceRefresh, token, onProgress: null, cacheOnly: false);

    public Task<NarrowRiftBucketSnapshot> FetchCachedOnlyAsync(string dcFilter, CancellationToken token) =>
        _direct.FetchNarrowRiftAsync(dcFilter, forceRefresh: false, token, onProgress: null, cacheOnly: true);

    public Task<NarrowRiftBucketSnapshot> FetchProgressiveAsync(
        string dcFilter, bool forceRefresh, Action<NarrowRiftBucketSnapshot> onProgress, CancellationToken token) =>
        _direct.FetchNarrowRiftAsync(dcFilter, forceRefresh, token, onProgress, cacheOnly: false);

    public void Dispose()
    {
        if (_ownsCache) _cache.Dispose();
    }
}
