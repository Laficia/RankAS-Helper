using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Managers;

public sealed partial class SonarChatRecorder
{
    internal Func<IReadOnlyList<uint>, CancellationToken, Task<IReadOnlyList<NestLiveEntry>>>? ReadNestKills { get; set; }
    private Task<IReadOnlyList<NestLiveEntry>>? _killRequest;
    private NestCapture? _killOwner;
    private IReadOnlyList<NestLiveEntry>? _killCache;
    private uint[] _killWorlds = [];
    private long _nextKillQuery, _nextKillCheck;

    // History must identify one existing stop. Never infer a death from an absent live report.
    private void CollectAKill(Dictionary<HuntTrainMob, DateTime> kills, uint world, uint mob, uint territory,
        uint map, uint instance, DateTime killed)
    {
        if (!_a.AllowsRecording(world, mob, territory) || instance > 9 || world == 0 || territory == 0 || map == 0) return;
        HuntTrainMob? stop = null;
        foreach (var row in _a.GetTrainRecords(world))
        {
            if (row.MobID != mob || row.TerritoryID != territory || row.MapID != map) continue;
            if (instance == 0 && row.Instance != 0) return;
            if (row.Instance != instance) continue;
            if (stop != null) return;
            stop = row;
        }
        if (stop != null && !stop.Dead && killed > kills.GetValueOrDefault(stop)) kills[stop] = killed;
    }

    private int CommitAKills(Dictionary<HuntTrainMob, DateTime> kills, HuntRecordSource source)
    {
        if (kills.Count == 0 || !_config.SonarSyncAKills || !_client.IsLoggedIn) return 0;
        var changed = _a.ApplyAKillHistory(kills, source);
        if (changed > 0)
            foreach (var (row, time) in kills)
                if (row.Dead && row.LatestKillUtc == time) RememberNestAKill(row, time);
        return changed;
    }

    // A single history page per opening, independent of the 30-second shared live feed.
    // Keep the cooldown across stops, failures, world changes and rapid re-selection.
    private void TickNestAKills(long now)
    {
        var capture = _nestA;
        if (capture == null || capture.HistoryChecked || !CaptureNestA || !_config.SonarSyncAKills ||
            !_client.IsLoggedIn || capture.Generation != _a.RecordingGeneration || ResolveMap == null ||
            (ReadNestKills == null && NestReader == null)) return;
        try
        {
            if (_killRequest != null)
            {
                if (!_killRequest.IsCompleted) return;
                var completed = _killRequest;
                _killRequest = null;
                if (capture == _killOwner)
                {
                    capture.HistoryChecked = true;
                    _killCache = completed.GetAwaiter().GetResult();
                    ApplyNestAKills(capture, _killCache);
                    return;
                }
            }
            if (now < _nextKillCheck) return;
            _nextKillCheck = now + 1000;
            var current = _a.CurrentWorldId;
            if (current == 0 || !_a.ManualARecording && current != capture.World) return;
            var worlds = _a.GetAllTrainRecords().Where(row => !row.Dead && row.WorldID != 0 &&
                    (_a.ManualARecording || row.WorldID == current) && _a.AllowsRecording(row.WorldID, row.MobID, row.TerritoryID))
                .Select(row => row.WorldID).Distinct().ToArray();
            if (worlds.Length == 0)
            {
                // No existing stops to reconcile. Finder arrivals can become eligible a little later.
                if (_a.ManualARecording || _a.GetTrainRecords(current).Count == 0) capture.HistoryChecked = true;
                return;
            }
            if (now < _nextKillQuery)
            {
                if (_killCache != null && worlds.All(_killWorlds.Contains))
                {
                    capture.HistoryChecked = true;
                    ApplyNestAKills(capture, _killCache);
                }
                else _nextKillCheck = _nextKillQuery;
                return;
            }
            if (_nestSession == null) return;
            // Skip redundant /history?outcome=killed request when ReadALiveHistoryAsync already holds a fresh cache,
            // AND still apply any confirmed kills captured in that history page so dead A ranks are marked gray.
            if (ReadNestKills == null && NestReader != null && NestReader.HasFreshAKillsFromLiveHistory(worlds))
            {
                _killWorlds = worlds;
                var cachedKills = NestReader.GetCachedAKillsFromLiveHistory(worlds);
                _killCache = cachedKills;
                capture.HistoryChecked = true;
                ApplyNestAKills(capture, cachedKills);
                return;
            }
            _nextKillQuery = now + 300_000;
            _killWorlds = worlds;
            _killCache = null;
            _killOwner = capture;
            _killRequest = (ReadNestKills ?? NestReader!.ReadAKillsAsync)(worlds, _nestSession.Token);
            _ = _killRequest.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            capture.HistoryChecked = true;
            capture.HistoryStatus = "雀巢击杀核对失败，已保留原记录";
            PluginLog.Warning(ex, "Could not reconcile A kills from Nest");
        }
    }

    private void ApplyNestAKills(NestCapture capture, IReadOnlyList<NestLiveEntry> reports)
    {
        var current = _a.CurrentWorldId;
        if (current == 0 || !_a.ManualARecording && current != capture.World || ResolveMap == null) return;
        var worlds = _worlds.Get(current, []).ToDictionary(w => w.WorldID);
        var kills = new Dictionary<HuntTrainMob, DateTime>();
        var now = DateTime.UtcNow;
        foreach (var report in reports)
        {
            if (report.Rank != "A" || report.KilledUtc is not { } killed || killed != report.SeenUtc ||
                killed < now.AddHours(-6) || killed > now.AddSeconds(15) || !_killWorlds.Contains(report.WorldId) ||
                !worlds.TryGetValue(report.WorldId, out var world) || world.WorldName != report.WorldName ||
                !_a.AllowsRecording(report.WorldId, report.MobId, report.TerritoryId) ||
                !_a.ManualARecording && report.WorldId != current) continue;
            var species = _hunts.RelaySpecies.FirstOrDefault(h => h.Rank == "A" && h.NameId == report.MobId);
            if (species == null || species.TerritoryId != 0 && species.TerritoryId != report.TerritoryId) continue;
            var map = ResolveMap(report.TerritoryId);
            if (map.MapId == 0 || map.Expansion + 2 != species.Version ||
                !_a.ManualARecording && AcceptPatrolA?.Invoke(report.WorldId, report.TerritoryId, map.MapId, map.Expansion) == false ||
                report.Instance == 0 && _mapInstances(report.WorldId, report.TerritoryId).Any(i => i > 0)) continue;
            CollectAKill(kills, report.WorldId, report.MobId, report.TerritoryId, map.MapId, report.Instance, killed);
        }
        var marked = CommitAKills(kills, HuntRecordSource.Nest);
        if (marked < 0) throw new InvalidOperationException(_a.ActionError);
        if (marked > 0) capture.HistoryStatus = $"雀巢已标记 {marked} 只 A 怪死亡";
    }
}
