using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Managers;

internal readonly record struct SKillEvidence(
    uint WorldId,
    string WorldName,
    uint MobId,
    uint TerritoryId,
    uint Instance,
    DateTime KilledUtc,
    string SourceLabel,
    HuntRecordSource RecordSource);

internal sealed record SKillVerifyOutcome(
    int MarkedCount,
    int RemovedBeforeCount,
    string Message);

/// <summary>
/// Tiered waterfall S/SS kill verifier (zero redundant external traffic):
/// Tier 1: Sonar local tracker (0 HTTP requests) -> confirm & remove matched rows from pending list.
/// Tier 2: Bear Tracker batch /api/lastDeathTimers (ONLY for worlds still having unmatched rows).
/// Tier 3: Nest /api/hunts/history (ONLY for worlds and ranks still having unmatched rows after Tier 1 & 2).
/// Confirmed kills are grayed out (marked dead) without deleting; a second click removes them.
/// </summary>
internal sealed class STrainKillVerifier : IDisposable
{
    private const long VerifyCooldownMs = 120_000;
    private static readonly TimeSpan KillClockTolerance = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromSeconds(30);

    private sealed record RowSnapshot(
        HuntTrainMob Row,
        uint WorldId,
        string WorldName,
        uint MobId,
        uint TerritoryId,
        uint Instance,
        bool IsSS,
        bool ZoneHasInstances,
        DateTime AnchorUtc);

    private sealed record PendingResult(
        List<SKillEvidence> Evidence,
        List<string> CheckedSources,
        List<string> FailedSources);

    private readonly TrainManager _sTrain;
    private readonly Func<IReadOnlyList<HuntRelaySpecies>> _speciesProvider;
    private readonly Func<uint, uint, IReadOnlyList<uint>> _mapInstances;
    private readonly Func<(bool Ok, List<SonarLiveEntry> Kills)> _readSonarKills;
    private readonly Func<IReadOnlyList<uint>, IReadOnlyList<uint>, CancellationToken, Task<IReadOnlyList<NestLiveEntry>>> _readNestKills;
    private readonly Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, uint>, CancellationToken, Task<IReadOnlyList<BearSKillRecord>>> _readBearKills;
    private readonly Action<HuntTrainMob, DateTime>? _rememberKill;
    private readonly Func<DateTime> _utcNow;

    private readonly HashSet<HuntTrainMob> _recentlyVerifiedDead = new();
    private CancellationTokenSource? _cts;
    private Task<PendingResult>? _inflight;
    private long _lastVerifyMs;
    private int _pendingRemovedBefore;
    private bool _disposed;

    internal bool Busy => _inflight != null;

    internal STrainKillVerifier(
        TrainManager sTrain,
        Func<IReadOnlyList<HuntRelaySpecies>> speciesProvider,
        Func<uint, uint, IReadOnlyList<uint>> mapInstances,
        Func<(bool Ok, List<SonarLiveEntry> Kills)> readSonarKills,
        Func<IReadOnlyList<uint>, IReadOnlyList<uint>, CancellationToken, Task<IReadOnlyList<NestLiveEntry>>> readNestKills,
        Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, uint>, CancellationToken, Task<IReadOnlyList<BearSKillRecord>>> readBearKills,
        Action<HuntTrainMob, DateTime>? rememberKill = null,
        Func<DateTime>? utcNow = null)
    {
        _sTrain = sTrain;
        _speciesProvider = speciesProvider;
        _mapInstances = mapInstances;
        _readSonarKills = readSonarKills;
        _readNestKills = readNestKills;
        _readBearKills = readBearKills;
        _rememberKill = rememberKill;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>
    /// Returns true if the dead rows being cleared include rows just grayed out by verification
    /// (meaning this click is the user's "second click" to remove them).
    /// </summary>
    internal bool ConsumeVerifiedDeadOverlap(IReadOnlyCollection<HuntTrainMob> deadRows)
    {
        if (_recentlyVerifiedDead.Count == 0 || deadRows.Count == 0) return false;
        var overlap = false;
        foreach (var row in deadRows)
        {
            if (_recentlyVerifiedDead.Remove(row))
                overlap = true;
        }
        return overlap;
    }

    internal bool TryStartVerify(int removedBefore, long nowMs, out string immediateMessage)
    {
        immediateMessage = string.Empty;
        if (_disposed) return false;

        var alive = _sTrain.GetAllTrainRecords().Where(m => !m.Dead && m.WorldID != 0).ToList();
        if (alive.Count == 0)
        {
            immediateMessage = removedBefore > 0
                ? $"已清理所有服务器的死亡记录，共 {removedBefore} 条"
                : "当前没有可核对的存活 S 怪记录";
            return false;
        }

        if (_inflight != null)
        {
            immediateMessage = removedBefore > 0
                ? $"已清理 {removedBefore} 条已死亡记录；正在逐层核对击杀信息…"
                : "正在逐层核对击杀信息，请稍候…";
            return false;
        }

        var utcNow = _utcNow();
        var snapshots = CaptureSnapshots(alive);

        // Tier 1: Sonar local tracker (0 HTTP requests). Immediately filter out everything already confirmed dead.
        var sonarEvidence = new List<SKillEvidence>();
        var sonarChecked = false;
        try
        {
            var (ok, sonarKills) = _readSonarKills();
            if (ok)
            {
                sonarChecked = true;
                foreach (var k in sonarKills)
                {
                    if (k.KilledUtc is { } killedUtc)
                        sonarEvidence.Add(new SKillEvidence(k.WorldId, string.Empty, k.MobId, k.TerritoryId, k.Instance, killedUtc, "Sonar", HuntRecordSource.Sonar));
                }
            }
        }
        catch (Exception ex)
        {
            PluginLog.Warning(ex, "Unable to read local Sonar S kill list");
        }

        var unmatchedAfterSonar = FilterUnmatched(snapshots, sonarEvidence, utcNow);
        PluginLog.Log(
            $"[S车击杀核对] 存活待核={snapshots.Count}，Tier1 Sonar读到={sonarEvidence.Count}条(可用={sonarChecked})，Sonar后剩余={unmatchedAfterSonar.Count}");

        // Short-circuit: Sonar already confirmed every living S/SS record -> 0 Bear requests, 0 Nest requests!
        if (unmatchedAfterSonar.Count == 0)
        {
            var marked = ApplyEvidence(sonarEvidence, out var hitSources);
            var cleanPrefix = removedBefore > 0 ? $"已清理 {removedBefore} 条死亡记录；" : "";
            var srcText = hitSources.Count > 0 ? string.Join("/", hitSources) : "Sonar";
            immediateMessage = marked > 0
                ? $"{cleanPrefix}已核对 {srcText}：标记 {marked} 只已死亡（置灰），再点一次即可清理"
                : (removedBefore > 0 ? $"已清理所有服务器的死亡记录，共 {removedBefore} 条" : "已核对 Sonar，暂无新增已死亡 S 怪");
            return false;
        }

        // Within rapid re-click cooldown, apply any instant local Sonar hits without hitting remote servers.
        if (_lastVerifyMs != 0 && nowMs - _lastVerifyMs < VerifyCooldownMs)
        {
            var localMarked = ApplyEvidence(sonarEvidence, out _);
            if (localMarked > 0)
            {
                var prefix = removedBefore > 0 ? $"已清理 {removedBefore} 条死亡记录；" : "";
                immediateMessage = $"{prefix}Sonar 新标记 {localMarked} 只已击杀（置灰），再点一次即可清理";
            }
            else if (removedBefore > 0)
            {
                immediateMessage = $"已清理所有服务器的死亡记录，共 {removedBefore} 条";
            }
            else
            {
                var remain = Math.Max(1, (int)Math.Ceiling((VerifyCooldownMs - (nowMs - _lastVerifyMs)) / 1000.0));
                immediateMessage = $"刚刚已核对过击杀信息（{remain} 秒后可再次联网核对）";
            }
            return false;
        }

        _lastVerifyMs = nowMs;
        _pendingRemovedBefore = removedBefore;

        var mobIdByEnglish = BuildEnglishNameMap(_speciesProvider());
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token = _cts.Token;

        _inflight = RunTieredFetchAsync(sonarEvidence, sonarChecked, unmatchedAfterSonar, mobIdByEnglish, utcNow, token);
        _ = _inflight.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        immediateMessage = removedBefore > 0
            ? $"已清理 {removedBefore} 条死亡记录，正在逐层核对击杀信息（Sonar → 熊站 → 雀巢）…"
            : "正在逐层核对击杀信息（Sonar → 熊站 → 雀巢）…";
        return true;
    }

    internal SKillVerifyOutcome? Drain()
    {
        if (_inflight == null || !_inflight.IsCompleted) return null;
        var task = _inflight;
        _inflight = null;
        var removedBefore = _pendingRemovedBefore;
        _pendingRemovedBefore = 0;

        PendingResult result;
        try
        {
            result = task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            PluginLog.Warning(ex, "S-rank kill verification failed");
            var prefix = removedBefore > 0 ? $"已清理 {removedBefore} 条死亡记录；" : "";
            return new SKillVerifyOutcome(0, removedBefore, $"{prefix}击杀核对失败，请稍后重试");
        }

        var marked = ApplyEvidence(result.Evidence, out var hitSources);
        var checkedText = result.CheckedSources.Count > 0 ? string.Join(" → ", result.CheckedSources) : "无可用源";
        var failedNote = result.FailedSources.Count > 0 ? $"（{string.Join("/", result.FailedSources)} 暂不可用）" : "";
        var cleanPrefix = removedBefore > 0 ? $"已清理 {removedBefore} 条死亡记录；" : "";

        string message;
        if (marked < 0)
        {
            message = $"{cleanPrefix}{_sTrain.ActionError ?? "标记 S 怪死亡失败"}";
        }
        else if (marked > 0)
        {
            var srcSummary = hitSources.Count > 0 ? string.Join("/", hitSources) : checkedText;
            message = $"{cleanPrefix}已核对 {srcSummary}：标记 {marked} 只已死亡（置灰），再点一次即可清理{failedNote}";
        }
        else
        {
            message = $"{cleanPrefix}已核对 {checkedText}，暂无新增已死亡 S 怪{failedNote}";
        }
        return new SKillVerifyOutcome(Math.Max(0, marked), removedBefore, message);
    }

    private async Task<PendingResult> RunTieredFetchAsync(
        List<SKillEvidence> evidence,
        bool sonarChecked,
        List<RowSnapshot> remaining,
        Dictionary<string, uint> mobIdByEnglish,
        DateTime utcNow,
        CancellationToken token)
    {
        var checkedSources = new List<string>(3);
        var failedSources = new List<string>(2);
        if (sonarChecked) checkedSources.Add("Sonar");

        // Tier 2: Bear Tracker — ONLY query worlds that still have unmatched rows after Sonar.
        var bearWorlds = remaining
            .Select(r => r.WorldName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (bearWorlds.Length > 0 && mobIdByEnglish.Count > 0)
        {
            var (bearOk, bearRows) = await FetchBearSafeAsync(bearWorlds, mobIdByEnglish, token).ConfigureAwait(false);
            if (bearOk)
            {
                checkedSources.Add("熊站");
                var bearEvidence = new List<SKillEvidence>(bearRows.Count);
                foreach (var b in bearRows)
                {
                    var ev = new SKillEvidence(0, b.WorldName, b.MobId, b.TerritoryId, b.Instance, b.KilledUtc, "熊站", HuntRecordSource.Nest);
                    bearEvidence.Add(ev);
                    evidence.Add(ev);
                }
                remaining = FilterUnmatched(remaining, bearEvidence, utcNow);
                PluginLog.Log(
                    $"[S车击杀核对] Tier2 熊站查服=[{string.Join(",", bearWorlds)}] 返回={bearRows.Count}条，熊站后剩余={remaining.Count}");
            }
            else
            {
                failedSources.Add("熊站");
                PluginLog.Log($"[S车击杀核对] Tier2 熊站查服=[{string.Join(",", bearWorlds)}] 失败，降级至雀巢");
            }
        }

        // Short-circuit: if every row was already confirmed by Sonar + Bear, make 0 Nest requests!
        if (remaining.Count == 0)
            return new PendingResult(evidence, checkedSources, failedSources);

        // Tier 3: Nest — ONLY query exact (worlds, rank) pairs that still remain unmatched after Sonar + Bear.
        var nestSWorldIds = remaining.Where(r => !r.IsSS).Select(r => r.WorldId).Distinct().ToArray();
        var nestSSWorldIds = remaining.Where(r => r.IsSS).Select(r => r.WorldId).Distinct().ToArray();

        if (nestSWorldIds.Length > 0 || nestSSWorldIds.Length > 0)
        {
            var (nestOk, nestRows) = await FetchNestSafeAsync(nestSWorldIds, nestSSWorldIds, token).ConfigureAwait(false);
            if (nestOk)
            {
                checkedSources.Add("雀巢");
                foreach (var n in nestRows)
                {
                    if (n.KilledUtc is { } killedUtc)
                        evidence.Add(new SKillEvidence(n.WorldId, n.WorldName, n.MobId, n.TerritoryId, n.Instance, killedUtc, "雀巢", HuntRecordSource.Nest));
                }
                PluginLog.Log(
                    $"[S车击杀核对] Tier3 雀巢查S=[{string.Join(",", nestSWorldIds)}] SS=[{string.Join(",", nestSSWorldIds)}] 返回={nestRows.Count}条");
            }
            else
            {
                failedSources.Add("雀巢");
                PluginLog.Log(
                    $"[S车击杀核对] Tier3 雀巢查S=[{string.Join(",", nestSWorldIds)}] SS=[{string.Join(",", nestSSWorldIds)}] 失败");
            }
        }

        return new PendingResult(evidence, checkedSources, failedSources);
    }

    private List<RowSnapshot> CaptureSnapshots(IReadOnlyList<HuntTrainMob> aliveRows)
    {
        var list = new List<RowSnapshot>(aliveRows.Count);
        foreach (var row in aliveRows)
        {
            if (row.Dead || row.WorldID == 0 || row.MobID == 0) continue;
            var anchor = ComputeAnchor(row);
            if (anchor == default) continue;
            var zoneHasInstances = row.Instance != 0 ||
                (row.TerritoryID != 0 && _mapInstances(row.WorldID, row.TerritoryID).Any(i => i > 0));
            list.Add(new RowSnapshot(
                row, row.WorldID, row.WorldName, row.MobID, row.TerritoryID, row.Instance,
                HuntMobMarkerPalette.IsSSMain(row.MobID), zoneHasInstances, anchor));
        }
        return list;
    }

    private static List<RowSnapshot> FilterUnmatched(
        List<RowSnapshot> pending,
        IReadOnlyList<SKillEvidence> tierEvidence,
        DateTime utcNow)
    {
        if (pending.Count == 0 || tierEvidence.Count == 0) return pending;
        var latest = utcNow + MaxClockSkew;
        var remaining = new List<RowSnapshot>(pending.Count);
        foreach (var snap in pending)
        {
            var matched = false;
            foreach (var ev in tierEvidence)
            {
                if (MatchesSnapshot(snap, ev, latest))
                {
                    matched = true;
                    break;
                }
            }
            if (!matched) remaining.Add(snap);
        }
        return remaining;
    }

    private static bool MatchesSnapshot(RowSnapshot snap, SKillEvidence ev, DateTime latest)
    {
        if (ev.MobId != snap.MobId) return false;
        // Any confirmed kill occurring at/after this sighting (allowing small cross-machine clock skew)
        // proves this recorded spawn is dead, regardless of how many hours ago it was killed.
        if (ev.KilledUtc > latest || ev.KilledUtc < snap.AnchorUtc - KillClockTolerance) return false;

        var worldMatch = ev.WorldId != 0
            ? ev.WorldId == snap.WorldId
            : !string.IsNullOrWhiteSpace(ev.WorldName) && string.Equals(ev.WorldName, snap.WorldName, StringComparison.Ordinal);
        if (!worldMatch) return false;

        if (snap.IsSS)
        {
            if (ev.TerritoryId == 0 || ev.TerritoryId != snap.TerritoryId) return false;
        }
        else if (ev.TerritoryId != 0 && snap.TerritoryId != 0 && ev.TerritoryId != snap.TerritoryId)
        {
            return false;
        }

        if (snap.ZoneHasInstances)
            return ev.Instance != 0 && ev.Instance == snap.Instance;
        return ev.Instance == 0;
    }

    // Use only genuine living sighting timestamps (never RestoredUtc) so manual verification
    // accurately reconciles rows the user previously unchecked or revived.
    internal static DateTime ComputeAliveAnchor(HuntTrainMob row)
    {
        var anchor = row.LastSeenUTC;
        if (row.LastObservedUtc is { } obs && obs > anchor) anchor = obs;
        if (row.SonarUpdatedUtc is { } su && su > anchor) anchor = su;
        if (row.NestUpdatedUtc is { } nu && nu > anchor) anchor = nu;
        return anchor;
    }

    private static DateTime ComputeAnchor(HuntTrainMob row) => ComputeAliveAnchor(row);

    private int ApplyEvidence(IReadOnlyList<SKillEvidence> evidence, out List<string> hitSources)
    {
        hitSources = new List<string>();
        var alive = _sTrain.GetAllTrainRecords().Where(m => !m.Dead && m.WorldID != 0).ToList();
        if (alive.Count == 0 || evidence.Count == 0) return 0;

        var matched = MatchKills(alive, evidence, _mapInstances, _utcNow());
        if (matched.Count == 0) return 0;

        var toApply = new Dictionary<HuntTrainMob, (DateTime KilledUtc, HuntRecordSource Source)>(matched.Count);
        var sourceSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (mob, info) in matched)
        {
            toApply[mob] = (info.KilledUtc, info.RecordSource);
            foreach (var s in info.Sources) sourceSet.Add(s);
        }

        var marked = _sTrain.ApplySKillReconciliation(toApply);
        if (marked > 0)
        {
            _recentlyVerifiedDead.Clear();
            foreach (var (mob, info) in toApply)
            {
                if (mob.Dead)
                {
                    _recentlyVerifiedDead.Add(mob);
                    _rememberKill?.Invoke(mob, info.KilledUtc);
                }
            }
            foreach (var label in new[] { "Sonar", "熊站", "雀巢" })
                if (sourceSet.Contains(label)) hitSources.Add(label);
        }
        return marked;
    }

    private async Task<(bool Ok, IReadOnlyList<NestLiveEntry> Rows)> FetchNestSafeAsync(
        uint[] sWorldIds, uint[] ssWorldIds, CancellationToken token)
    {
        if (sWorldIds.Length == 0 && ssWorldIds.Length == 0) return (false, Array.Empty<NestLiveEntry>());
        try
        {
            var rows = await _readNestKills(sWorldIds, ssWorldIds, token).ConfigureAwait(false);
            return (true, rows);
        }
        catch (Exception ex)
        {
            PluginLog.Warning(ex, "Could not fetch Nest S/SS kill history");
            return (false, Array.Empty<NestLiveEntry>());
        }
    }

    private async Task<(bool Ok, IReadOnlyList<BearSKillRecord> Rows)> FetchBearSafeAsync(
        string[] worldNames, Dictionary<string, uint> mobIdByEnglish, CancellationToken token)
    {
        if (worldNames.Length == 0 || mobIdByEnglish.Count == 0) return (false, Array.Empty<BearSKillRecord>());
        try
        {
            var rows = await _readBearKills(worldNames, mobIdByEnglish, token).ConfigureAwait(false);
            return (true, rows);
        }
        catch (Exception ex)
        {
            PluginLog.Warning(ex, "Could not fetch Bear S/SS death timers");
            return (false, Array.Empty<BearSKillRecord>());
        }
    }

    internal static Dictionary<HuntTrainMob, (DateTime KilledUtc, HuntRecordSource RecordSource, HashSet<string> Sources)> MatchKills(
        IReadOnlyList<HuntTrainMob> aliveRows,
        IReadOnlyList<SKillEvidence> evidence,
        Func<uint, uint, IReadOnlyList<uint>> mapInstances,
        DateTime utcNow)
    {
        var result = new Dictionary<HuntTrainMob, (DateTime KilledUtc, HuntRecordSource RecordSource, HashSet<string> Sources)>();
        if (aliveRows.Count == 0 || evidence.Count == 0) return result;

        var latest = utcNow + MaxClockSkew;

        foreach (var row in aliveRows)
        {
            if (row.Dead || row.WorldID == 0 || row.MobID == 0) continue;
            var anchor = ComputeAnchor(row);
            if (anchor == default) continue;

            var zoneHasInstances = row.Instance != 0 ||
                (row.TerritoryID != 0 && mapInstances(row.WorldID, row.TerritoryID).Any(i => i > 0));
            var snap = new RowSnapshot(
                row, row.WorldID, row.WorldName, row.MobID, row.TerritoryID, row.Instance,
                HuntMobMarkerPalette.IsSSMain(row.MobID), zoneHasInstances, anchor);

            DateTime bestKilled = default;
            var bestSource = HuntRecordSource.Sonar;
            HashSet<string>? sources = null;

            foreach (var ev in evidence)
            {
                if (!MatchesSnapshot(snap, ev, latest)) continue;
                sources ??= new HashSet<string>(StringComparer.Ordinal);
                sources.Add(ev.SourceLabel);
                if (ev.KilledUtc > bestKilled)
                {
                    bestKilled = ev.KilledUtc;
                    bestSource = ev.RecordSource;
                }
            }

            if (sources != null && bestKilled != default)
                result[row] = (bestKilled, bestSource, sources);
        }

        return result;
    }

    internal static Dictionary<string, uint> BuildEnglishNameMap(IReadOnlyList<HuntRelaySpecies> species)
    {
        var map = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in species)
        {
            if (s.Rank is not ("S" or "SS") || HuntMobMarkerPalette.IsSSMinion(s.NameId)) continue;
            if (!string.IsNullOrWhiteSpace(s.Alias))
                map.TryAdd(s.Alias.Trim(), s.NameId);
        }
        return map;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
