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
/// Shares BucketFeedCache's single HttpClient, CSRF session, 1-concurrent gate, 1.5s pacing,
/// RateLimit-Remaining reserve, RateLimit-Reset backoff, covered-world merge, and 25-min disk cache
/// with Point Center so S-train kill verification and Point Center never double-fetch.
/// </summary>
internal sealed class BearSKillClient : IDisposable
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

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

    private readonly BucketFeedCache _sharedCache;
    private readonly bool _ownsCache;
    private readonly string _trackerRootUrl;
    private readonly Func<DateTimeOffset> _utcNow;
    private bool _disposed;

    internal BearSKillClient(
        BucketFeedCache sharedCache,
        string trackerRootUrl = BucketFeedCache.DefaultBearTrackerRoot,
        Func<DateTimeOffset>? utcNow = null)
    {
        _sharedCache = sharedCache;
        _ownsCache = false;
        _trackerRootUrl = trackerRootUrl;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    internal BearSKillClient(HttpMessageHandler handler, Func<DateTimeOffset>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _sharedCache = new BucketFeedCache(handler, _utcNow);
        _ownsCache = true;
        _trackerRootUrl = BucketFeedCache.DefaultBearTrackerRoot;
    }

    internal async Task<IReadOnlyList<BearSKillRecord>> QueryKillsAsync(
        IReadOnlyCollection<string> worldNames,
        IReadOnlyDictionary<string, uint> mobIdByEnglishName,
        CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var wanted = worldNames.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct(StringComparer.Ordinal).Take(40).ToHashSet(StringComparer.Ordinal);
        if (wanted.Count == 0) return [];

        var result = await _sharedCache
            .PostBearLastDeathTimersAsync(_trackerRootUrl, wanted, forceRefresh: false, token, maxAgeOverride: CacheTtl)
            .ConfigureAwait(false);
        using (result.Doc)
        {
            if (result.Doc == null)
            {
                if (result.RateLimited)
                    throw new InvalidOperationException("熊站限流或维护中，已跳过熊站");
                throw new InvalidOperationException("熊站查询失败，已跳过熊站");
            }
            return ParseDeathTimers(result.Doc.RootElement, wanted, mobIdByEnglishName, _utcNow());
        }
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
        if (_ownsCache) _sharedCache.Dispose();
    }
}
