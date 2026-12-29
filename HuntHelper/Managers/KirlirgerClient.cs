using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Managers;

public enum KirlirgerWorldStage { Forced, Open, Cooling, Unknown }

public sealed record KirlirgerWeatherWindow(DateTimeOffset Begin, DateTimeOffset End)
{
    public int DurationMinutes => Math.Max(1, (int)Math.Round((End - Begin).TotalSeconds / 60.0));
    public bool IsActiveAt(DateTimeOffset now) => Begin <= now && now < End;
}

public sealed record KirlirgerWorldStatus(
    string DataCenter,
    string WorldName,
    KirlirgerWorldStage Stage,
    int WindowPercent,
    int CurrentPercent,
    string Tag,
    DateTimeOffset? OpenAt,
    DateTimeOffset? ForceAt,
    bool MaintenanceCycle,
    double KillUnix,
    IReadOnlyList<AfkSpotPointCoord> GreenPoints);

public sealed record KirlirgerActivePoint(
    int Id,
    float X,
    float Y,
    IReadOnlyList<KirlirgerWorldStatus> Worlds);

public sealed record KirlirgerDcBlock(
    string DataCenter,
    IReadOnlyList<KirlirgerWorldStatus> Worlds,
    int ForcedCount,
    int OpenOrForcedCount);

public sealed record KirlirgerSnapshot(
    DateTimeOffset FetchedAt,
    string DcScope,
    double RestartAtUnix,
    IReadOnlyList<KirlirgerWeatherWindow> NextWindows,
    IReadOnlyList<KirlirgerDcBlock> DataCenters,
    int TotalForced,
    int TotalOpenOrForced,
    int TotalWorlds,
    float GridDimension,
    IReadOnlyList<AfkSpotPointCoord> AllValidPoints,
    IReadOnlyList<KirlirgerActivePoint> ActivePoints,
    IReadOnlyList<KirlirgerWorldStatus> MultiPointWorlds,
    string? WarningNote = null,
    IReadOnlyList<KirlirgerWorldStatus>? CoolingWorlds = null,
    IReadOnlyList<KirlirgerWorldStatus>? UnmappedOpenWorlds = null,
    IReadOnlyList<KirlirgerWorldStatus>? UnknownWorlds = null,
    string? SourceSummary = null,
    IReadOnlyList<KirlirgerWorldStatus>? PendingPointWorlds = null,
    bool PointsLoading = false)
{
    public IReadOnlyList<KirlirgerWorldStatus> CoolingList => CoolingWorlds ?? Array.Empty<KirlirgerWorldStatus>();
    public IReadOnlyList<KirlirgerWorldStatus> UnmappedOpenList => UnmappedOpenWorlds ?? Array.Empty<KirlirgerWorldStatus>();
    public IReadOnlyList<KirlirgerWorldStatus> UnknownList => UnknownWorlds ?? Array.Empty<KirlirgerWorldStatus>();
    public IReadOnlyList<KirlirgerWorldStatus> PendingPointList => PendingPointWorlds ?? Array.Empty<KirlirgerWorldStatus>();
}

/// <summary>
/// Bear-first, Nest-fallback client for Urqopacha S-rank (Kirlirger the Abhorrent / 厌忌之人 奇里格)
/// across all 4 CN data centers (28 worlds) with exact Eorzea New Moon Fog window prediction.
/// </summary>
public sealed class KirlirgerClient : IDisposable
{
    public const string HuntKey = "Kirlirger the Abhorrent";
    public const string HuntNameCn = "厌忌之人 奇里格";
    public const string ZoneNameCn = "奥阔帕恰山";
    public const string ConditionText = "新月 ET 1–4日 00:00–08:00 薄雾";
    public const uint TerritoryId = 1187;
    public const uint MapId = 857;
    public const uint MobId = 13360;

    public const long SecPerEtHour = 175;
    public const long SecPerEtDay = 4200;
    public const long WeatherBlockSec = 1400; // 8 ET hours = 23m20s

    private readonly BucketFeedCache _cache;
    private readonly bool _ownsCache;
    private readonly NestDirectSpotService _direct;

    public KirlirgerClient(
        string baseUrl = AfkSpotClient.DefaultBaseUrl,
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

    public KirlirgerClient(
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

    public int GetRefreshCooldownSeconds() => _direct.GetKirlirgerRefreshCooldownSeconds();

    public Task<bool> FetchSingleWorldAsync(string dataCenter, string worldName, CancellationToken token) =>
        _direct.FetchSingleWorldPointAsync(MobId, HuntKey, TerritoryId, dataCenter, worldName, 0u, token);

    /// <summary>Eorzea day of month (1..32). New Moon = 1..4.</summary>
    public static int MoonDay(long unixSec)
    {
        var totalDays = FloorDiv(unixSec, SecPerEtDay);
        return (int)(((totalDays % 32) + 32) % 32) + 1;
    }

    /// <summary>SaintCoinach Eorzea weather PRNG seed (0..99). Urqopacha Fog is [70, 80).</summary>
    public static int CalcWeatherSeed(long unixSec)
    {
        var bell = FloorDiv(unixSec, SecPerEtHour);
        var mod8 = ((bell % 8) + 8) % 8;
        var inc = (uint)(((bell + 8 - mod8) % 24 + 24) % 24);
        var totalDays = unchecked((uint)FloorDiv(unixSec, SecPerEtDay));
        var calcBase = unchecked(totalDays * 100u + inc);
        var step1 = unchecked((calcBase << 11) ^ calcBase);
        var step2 = unchecked((step1 >> 8) ^ step1);
        return (int)(step2 % 100u);
    }

    /// <summary>Scans upcoming Urqopacha New Moon (dom 1..4) ET 00:00–08:00 Fog windows.</summary>
    public static IReadOnlyList<KirlirgerWeatherWindow> ScanFogWindows(DateTimeOffset afterUtc, int count = 5, int horizonDays = 120)
    {
        var startSec = afterUtc.ToUnixTimeSeconds();
        var k0 = FloorDiv(startSec, WeatherBlockSec);
        var endLimit = startSec + (long)horizonDays * 86400L;
        var target = Math.Clamp(count, 1, 20);
        var result = new List<KirlirgerWeatherWindow>(target);

        for (long k = k0; k < k0 + 50000; k++)
        {
            var b = k * WeatherBlockSec;
            if (b > endLimit) break;
            if (b + WeatherBlockSec <= startSec) continue;

            var dom = MoonDay(b);
            if (dom is < 1 or > 4) continue;

            var etHour = ((FloorDiv(b, SecPerEtHour) % 24) + 24) % 24;
            if (etHour != 0) continue;

            var seed = CalcWeatherSeed(b);
            if (seed is >= 70 and < 80)
            {
                result.Add(new(DateTimeOffset.FromUnixTimeSeconds(b), DateTimeOffset.FromUnixTimeSeconds(b + WeatherBlockSec)));
                if (result.Count >= target) break;
            }
        }
        return result;
    }

    public Task<KirlirgerSnapshot> FetchAsync(string dcFilter, CancellationToken token) =>
        FetchAsync(dcFilter, forceRefresh: false, token);

    public Task<KirlirgerSnapshot> FetchAsync(string dcFilter, bool forceRefresh, CancellationToken token) =>
        _direct.FetchKirlirgerAsync(dcFilter, forceRefresh, token, onProgress: null, cacheOnly: false);

    public Task<KirlirgerSnapshot> FetchCachedOnlyAsync(string dcFilter, CancellationToken token) =>
        _direct.FetchKirlirgerAsync(dcFilter, forceRefresh: false, token, onProgress: null, cacheOnly: true);

    public Task<KirlirgerSnapshot> FetchProgressiveAsync(
        string dcFilter, bool forceRefresh, Action<KirlirgerSnapshot> onProgress, CancellationToken token) =>
        _direct.FetchKirlirgerAsync(dcFilter, forceRefresh, token, onProgress, cacheOnly: false);

    public static string FormatDayTag(DateTimeOffset targetUtc, DateTimeOffset nowUtc)
    {
        var diff = (targetUtc.ToLocalTime().Date - nowUtc.ToLocalTime().Date).Days;
        return diff switch
        {
            0 => "今日",
            1 => "明日",
            2 => "后日",
            -1 => "昨日",
            _ => targetUtc.ToLocalTime().ToString("MM-dd")
        };
    }

    public static string FormatCompactDuration(TimeSpan span)
    {
        var sec = Math.Max(0, (long)span.TotalSeconds);
        var days = sec / 86400;
        var hours = (sec % 86400) / 3600;
        var mins = (sec % 3600) / 60;
        if (days > 0) return hours > 0 ? $"{days}d{hours}h" : $"{days}d";
        if (hours > 0) return mins > 0 ? $"{hours}h{mins}m" : $"{hours}h";
        return mins > 0 ? $"{mins}m" : "不足1m";
    }

    private static long FloorDiv(long a, long b)
    {
        var q = a / b;
        var r = a % b;
        if (r != 0 && ((r < 0) != (b < 0))) q--;
        return q;
    }

    public void Dispose()
    {
        if (_ownsCache) _cache.Dispose();
    }
}
