using HuntHelper.Managers.Automation;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HuntHelper.Managers;

internal enum SonarRelayRequest { Unavailable, Sent, Filtered }

public sealed partial class SonarChatRecorder
{
    internal delegate bool SnapshotReader(bool sRank, out List<SonarLiveEntry> entries, out string error);
    internal readonly record struct SnapshotMap(uint MapId, float Scale, int Expansion, string Name);
    internal SnapshotReader? ReadSnapshot { get; set; }
    internal Func<SonarRelayRequest>? RequestRelayData { get; set; }
    internal Func<uint, SnapshotMap>? ResolveMap { get; set; }
    internal Action? SaveWorldOrder { get; set; }

    internal event Action<uint, uint, string>? SKillObserved;
    internal event Action<uint, uint, string, uint, DateTime>? SKillObservedTimed;
    private bool _sRecording;
    private readonly Dictionary<(uint World, uint Mob, uint Territory, uint Instance), DateTime> _sKills = new();

    private static (uint World, uint Mob, uint Territory, uint Instance) SpawnKey(uint world, uint mob, uint territory, uint instance) =>
        (world, mob, HuntMobMarkerPalette.IsSSMain(mob) ? territory : 0u, instance);

    internal void RememberSKill(HuntTrainMob mob, DateTime time) => RememberSKillCore(mob, time, notify: true);

    private void RememberSKillCore(HuntTrainMob mob, DateTime time, bool notify)
    {
        var key = SpawnKey(mob.WorldID, mob.MobID, mob.TerritoryID, mob.Instance);
        var updated = false;
        if (!_sKills.TryGetValue(key, out var previous) || previous < time)
        {
            _sKills[key] = time;
            updated = true;
        }
        if (notify && updated && !string.IsNullOrWhiteSpace(mob.WorldName))
        {
            SKillObserved?.Invoke(mob.MobID, mob.TerritoryID, mob.WorldName);
            SKillObservedTimed?.Invoke(mob.MobID, mob.TerritoryID, mob.WorldName, mob.Instance, time);
        }
    }

    private bool StaleSReport(uint world, uint mob, uint territory, uint instance, DateTime sighting) =>
        _sKills.TryGetValue(SpawnKey(world, mob, territory, instance), out var killed) &&
        sighting - killed < TimeSpan.FromMinutes(30);

    private void BeginSRecording()
    {
        // Recover recent kills even after a clear and reload. Never use a backup to add train rows.
        foreach (var snapshot in _s.Snapshots.List())
            foreach (var row in snapshot.Records)
                if (row.HasConfirmedKill) RememberSKillCore(row, row.LatestKillUtc!.Value, notify: false);
                else if (row.Dead && snapshot.Operation == "清理死亡") RememberSKillCore(row, row.LastSeenUTC, notify: false);
        foreach (var row in _s.GetAllTrainRecords())
            if (row.HasConfirmedKill) RememberSKillCore(row, row.LatestKillUtc!.Value, notify: false);
        _s.ReconcileRecordedSKills();
    }

    private sealed class SonarCapture(long generation)
    {
        internal readonly long Generation = generation;
        internal readonly HashSet<(uint World, uint Mob, uint Territory, uint Instance)> Seen = [];
        internal uint FinderWorld;
        internal IReadOnlyList<PatrolRoute> Routes = [];
        internal long NextRead;
        internal int Failures, FollowUps;
        internal SonarRelayRequest Relay;
        internal bool ReadOnce;
    }

    private SonarCapture? _captureA, _captureS;
    private SonarRelayRequest _lastRelay;
    private long _nextRelayRequest;
    private long _lastManualRelayRequest;
    private const long ManualSyncCooldownMs = 5_000;

    internal void TriggerManualSync(bool sRank, long now)
    {
        if (!_client.IsLoggedIn) return;
        if (sRank)
        {
            if (!_s.CanRecord) return;
            if (!_sRecording)
            {
                try { BeginSRecording(); }
                catch (Exception ex) { PluginLog.Warning(ex, "Unable to check previous S deaths"); }
                _sRecording = true;
            }
            if (_config.SRankTrain.HuntTrainCaptureSonar)
            {
                _captureS = new(_s.RecordingGeneration);
                if (_lastManualRelayRequest == 0 || now - _lastManualRelayRequest >= ManualSyncCooldownMs)
                {
                    if (now < _nextRelayRequest) _nextRelayRequest = now;
                    _lastManualRelayRequest = now;
                }
                ReadSonar(_captureS, true, now);
            }
            if (_config.SRankTrain.HuntTrainCaptureNest)
                RequestManualNestSync(true, now);
            return;
        }
        if (!_a.CanRecord) return;
        if (_config.HuntTrainCaptureSonar)
        {
            _captureA = new(_a.RecordingGeneration);
            if (_lastManualRelayRequest == 0 || now - _lastManualRelayRequest >= ManualSyncCooldownMs)
            {
                if (now < _nextRelayRequest) _nextRelayRequest = now;
                _lastManualRelayRequest = now;
            }
            ReadSonar(_captureA, false, now);
        }
        if (_config.HuntTrainCaptureNest)
            RequestManualNestSync(false, now);
    }

    // A and S share Sonar's request. Only poll its local tracker while the reply is
    // arriving in batches. No timers, background plugin calls or per-frame scans.
    internal Func<IReadOnlyList<SonarLiveEntry>>? ReadLocalAKills { get; set; }
    internal Func<IReadOnlyList<SonarLiveEntry>>? ReadLocalSKills { get; set; }
    private long _nextLocalKillPoll;
    private const long LocalKillPollIntervalMs = 15_000;

    private static readonly int[] RelayDelays = [1000, 3000, 6000, 10000, 15000];
    private void ReadSonar(SonarCapture capture, bool sRank, long now)
    {
        if (now < capture.NextRead) return;
        var world = sRank ? _s.CurrentWorldId : _a.CurrentWorldId;
        if (world == 0 || capture.FinderWorld != 0 && capture.FinderWorld != world) return;
        if (RequestRelayData != null && capture.Relay == SonarRelayRequest.Unavailable && capture.Failures < 3)
        {
            if (now >= _nextRelayRequest)
            {
                _lastRelay = RequestRelayData();
                _nextRelayRequest = now + (_lastRelay == SonarRelayRequest.Unavailable ? 2500 : 30000);
            }
            capture.Relay = _lastRelay;
        }

        var ok = Snapshot(sRank, world, capture);
        if (ok && !capture.ReadOnce && RequestRelayData != null)
        {
            var rank = sRank ? "S" : "A";
            if (capture.Relay == SonarRelayRequest.Filtered)
                Report(rank, "已请求同步，仅接收 Sonar 追踪范围内的狩猎");
            else if (capture.Relay == SonarRelayRequest.Unavailable)
                Report(rank, "暂时无法请求同步，已读取本地列表");
        }
        capture.ReadOnce |= ok;
        if ((!ok || RequestRelayData != null && capture.Relay == SonarRelayRequest.Unavailable) && ++capture.Failures < 3)
            capture.NextRead = now + 2500;
        else if (capture.Relay != SonarRelayRequest.Unavailable && capture.FollowUps < RelayDelays.Length)
            capture.NextRead = now + RelayDelays[capture.FollowUps++];
        else capture.NextRead = long.MaxValue;
    }

    internal void TickSRecording(long now)
    {
        var active = _s.RecordTrain && _client.IsLoggedIn;
        if (active && !_sRecording)
        {
            try { BeginSRecording(); }
            catch (Exception ex) { PluginLog.Warning(ex, "Unable to check previous S deaths"); }
        }
        _sRecording = active;
        if (!_a.CanRecord || !_client.IsLoggedIn || !_config.HuntTrainCaptureSonar ||
            _captureA?.Generation != _a.RecordingGeneration) _captureA = null;
        if (_a.ManualARecording && _a.CanRecord && _client.IsLoggedIn && _config.HuntTrainCaptureSonar)
            _captureA ??= new(_a.RecordingGeneration);
        if (_captureA != null) ReadSonar(_captureA, false, now);
        TickNest(now);
        TickNestALiveHistory(now);
        TickNestAKills(now);
        // Must run before the S-train early return so A-only recordings still poll local Sonar kills.
        PollLocalSonarKills(now);
        if (!_s.CanRecord || !_config.SRankTrain.HuntTrainCaptureSonar || !_client.IsLoggedIn)
        {
            _captureS = null;
            return;
        }
        if (_captureS?.Generation != _s.RecordingGeneration) _captureS = new(_s.RecordingGeneration);
        ReadSonar(_captureS, true, now);
    }

    // Zero-traffic local Sonar memory check every 15s (never calls RequestRelayData or any HTTP endpoint).
    // Ensures ongoing recordings still catch A/S kills received by Sonar even if chat output is disabled.
    private void PollLocalSonarKills(long now)
    {
        if (now < _nextLocalKillPoll) return;
        _nextLocalKillPoll = now + LocalKillPollIntervalMs;
        if (!_client.IsLoggedIn) return;
        try
        {
            if (_a.CanRecord && _config.SonarSyncAKills && (_captureA == null || _captureA.NextRead == long.MaxValue) && ReadLocalAKills != null)
            {
                var currentA = _a.CurrentWorldId;
                if (currentA != 0)
                {
                    var aKills = ReadLocalAKills();
                    if (aKills.Count > 0)
                        ApplyLocalAKillsOnly(currentA, aKills);
                }
            }
            if (_s.CanRecord && _config.SonarSyncSKills && ReadLocalSKills != null)
            {
                var sKills = ReadLocalSKills();
                var freshCutoff = DateTime.UtcNow.AddMinutes(-30);
                for (var i = 0; i < sKills.Count; i++)
                {
                    var k = sKills[i];
                    if (k.KilledUtc is not { } killedUtc) continue;
                    var wName = CnWorldCatalog.ResolveWorldName(k.WorldId);
                    if (string.IsNullOrEmpty(wName)) continue;
                    var spawnKey = SpawnKey(k.WorldId, k.MobId, k.TerritoryId, k.Instance);
                    if (_sKills.TryGetValue(spawnKey, out var prev) && killedUtc <= prev) continue;
                    var synthetic = new HuntHelper.Managers.Hunts.Models.HuntTrainMob(
                        "", k.MobId, k.TerritoryId, 0, k.Instance, "", default, killedUtc,
                        dead: true, worldId: k.WorldId, worldName: wName);
                    var isFresh = killedUtc >= freshCutoff;
                    RememberSKillCore(synthetic, killedUtc, notify: isFresh);
                    if (isFresh && k.TerritoryId != 0 &&
                        !(k.Instance == 0 && _mapInstances(k.WorldId, k.TerritoryId).Any(x => x > 0)) &&
                        ResolveMap?.Invoke(k.TerritoryId) is { MapId: > 0 } map)
                    {
                        var killMob = new HuntHelper.Managers.Hunts.Models.HuntTrainMob(
                            "", k.MobId, k.TerritoryId, map.MapId, k.Instance, map.Name, default, killedUtc,
                            dead: true, worldId: k.WorldId, worldName: wName);
                        _s.MarkSonarKilled(killMob, killedUtc, out _);
                    }
                }
            }
        }
        catch
        {
            // Strictly best-effort local memory poll.
        }
    }

    private void ApplyLocalAKillsOnly(uint currentWorld, IReadOnlyList<SonarLiveEntry> entries)
    {
        if (ResolveMap == null || entries.Count == 0) return;
        var kills = new Dictionary<HuntHelper.Managers.Hunts.Models.HuntTrainMob, DateTime>();
        var now = DateTime.UtcNow;
        foreach (var entry in entries)
        {
            if (entry.KilledUtc is not { } killed || killed != entry.SeenUtc || killed <= entry.FoundUtc || killed > now.AddMinutes(2))
                continue;
            if (!_a.ManualARecording && entry.WorldId != currentWorld) continue;
            if (!_a.AllowsRecording(entry.WorldId, entry.MobId, entry.TerritoryId)) continue;
            var species = _hunts.RelaySpecies.FirstOrDefault(h => h.Rank == "A" && h.NameId == entry.MobId);
            if (species == null || species.TerritoryId != 0 && species.TerritoryId != entry.TerritoryId) continue;
            var map = ResolveMap(entry.TerritoryId);
            if (map.MapId == 0 || species.Version != map.Expansion + 2) continue;
            if (entry.Instance == 0 && _mapInstances(entry.WorldId, entry.TerritoryId).Any(i => i > 0)) continue;
            CollectAKill(kills, entry.WorldId, entry.MobId, entry.TerritoryId, map.MapId, entry.Instance, killed);
        }
        if (kills.Count > 0)
            CommitAKills(kills, HuntRecordSource.Sonar);
    }

    // Called by the finder only after it has confirmed arrival on this world, before checking map completion.
    internal void PreloadA(uint visitedWorld, IReadOnlyList<PatrolRoute> routes)
    {
        if (_a.ManualARecording || !_a.CanRecord || !_client.IsLoggedIn || routes.Count == 0 ||
            visitedWorld == 0 || visitedWorld != _a.CurrentWorldId) return;
        if (_config.HuntTrainCaptureSonar)
        {
            if (_captureA?.Generation != _a.RecordingGeneration) _captureA = new(_a.RecordingGeneration);
            _captureA.FinderWorld = visitedWorld;
            _captureA.Routes = routes;
            _captureA.NextRead = 0;
            ReadSonar(_captureA, false, Environment.TickCount64);
        }
        if (_config.HuntTrainCaptureNest)
        {
            _nextNestWorldCheck = 0;
            // A board may have arrived while the travel provider still reported busy.
            // Re-apply its current visit now that the finder accepts this world's routes.
            if (_nestA?.World == visitedWorld && _nestA == _requestA && _latestNest != null &&
                Environment.TickCount64 < _nextNest) ApplyNest(_nestA, _latestNest);
        }
    }

    // Keep manually arranged tabs. Append new servers in order of the first reported hunt.
    private void SynchronizeWorlds(List<HuntTrainMob> candidates)
    {
        var order = _config.SRankTrain.HuntTrainWorldTabOrder ??= new();
        var incoming = candidates.Select(m => m.WorldID).Distinct();
        var occupied = _s.GetAllTrainRecords().Select(m => m.WorldID).Distinct();
        if (WorldTabOrder.Synchronize(order, incoming.Concat(occupied))) SaveWorldOrder?.Invoke();
    }

    private bool Snapshot(bool sRank, uint currentWorld, SonarCapture capture)
    {
        var rank = sRank ? "S" : "A";
        var manager = sRank ? _s : _a;
        var manualA = !sRank && manager.ManualARecording;
        try
        {
            if (ReadSnapshot == null || ResolveMap == null) return false;
            if (!ReadSnapshot(sRank, out var entries, out var error))
            {
                Report(rank, error + "，仍可现场录制");
                return false;
            }
            if (!sRank && !capture.ReadOnce) RecoverNestAKills();
            if (entries.Count == 0)
            {
                if (!capture.ReadOnce)
                {
                    var prefix = RequestRelayData != null && capture.Relay == SonarRelayRequest.Sent ? "已请求同步，" : string.Empty;
                    Report(rank, $"{prefix}暂无存活的 {rank} 怪");
                }
                return true;
            }
            var worlds = _worlds.Get(currentWorld, []).ToDictionary(w => w.WorldID);
            if (!worlds.ContainsKey(currentWorld)) return false;
            var maps = new Dictionary<uint, SnapshotMap>();
            var candidates = new List<HuntTrainMob>();
            var kills = new Dictionary<HuntTrainMob, DateTime>();
            var now = DateTime.UtcNow;
            // Deduplicate before ordering. A repeated report can give a more recent position for the same spawn.
            var newest = entries.Where(e => sRank || (manualA || e.WorldId == currentWorld) &&
                    manager.AllowsRecording(e.WorldId, e.MobId, e.TerritoryId))
                .OrderByDescending(e => e.SeenUtc).ThenBy(e => e.KilledUtc.HasValue)
                .DistinctBy(e => (e.WorldId, e.TerritoryId, e.Instance, e.MobId))
                .OrderBy(e => e.FoundUtc).ThenBy(e => e.WorldId).ThenBy(e => e.MobId);
            foreach (var entry in newest)
            {
                var seenKey = SpawnKey(entry.WorldId, entry.MobId, entry.TerritoryId, entry.Instance);
                // Later relay batches can refresh a timestamp, but must not recreate a deleted row.
                if (!entry.KilledUtc.HasValue && capture.Seen.Contains(seenKey) &&
                    !manager.GetTrainRecords(entry.WorldId).Any(row => !row.Dead && row.TerritoryID == entry.TerritoryId &&
                        row.IsSameAs(entry.MobId, entry.Instance) && (row.SonarUpdatedUtc ?? DateTime.MinValue) < entry.SeenUtc)) continue;
                if (sRank && StaleSReport(entry.WorldId, entry.MobId, entry.TerritoryId, entry.Instance, entry.FoundUtc)) continue;
                if (!sRank && !entry.KilledUtc.HasValue && StaleAReport(entry.WorldId, entry.MobId, entry.Instance, entry.FoundUtc)) continue;
                if (!worlds.TryGetValue(entry.WorldId, out var world) || entry.TerritoryId == 0 || entry.Instance > 9 ||
                    entry.FoundUtc == default || entry.SeenUtc < entry.FoundUtc || entry.SeenUtc > now.AddMinutes(2)) continue;
                var species = _hunts.RelaySpecies.FirstOrDefault(h =>
                    (sRank ? h.Rank == "S" || (h.Rank == "SS" && HuntMobMarkerPalette.IsSSMain(h.NameId)) : h.Rank == "A") &&
                    h.NameId == entry.MobId);
                if (species == null || species.TerritoryId != 0 && species.TerritoryId != entry.TerritoryId) continue;
                if (!maps.TryGetValue(entry.TerritoryId, out var map))
                    maps[entry.TerritoryId] = map = ResolveMap(entry.TerritoryId);
                if (map.MapId == 0 || !float.IsFinite(map.Scale) || map.Scale <= 0 || species.Version != map.Expansion + 2) continue;
                if (!sRank && !manualA && (!capture.Routes.Any(r => r.TerritoryId == entry.TerritoryId && r.MapId == map.MapId &&
                    r.Expansion == map.Expansion && r.Points.Any(p => p.ForA)) ||
                    AcceptPatrolA?.Invoke(entry.WorldId, entry.TerritoryId, map.MapId, map.Expansion) == false)) continue;
                if (entry.Instance == 0 && _mapInstances(entry.WorldId, entry.TerritoryId).Any(i => i > 0)) continue;
                if (entry.KilledUtc is { } killed)
                {
                    if (!sRank && _config.SonarSyncAKills && killed == entry.SeenUtc && killed > entry.FoundUtc)
                        CollectAKill(kills, entry.WorldId, entry.MobId, entry.TerritoryId, map.MapId, entry.Instance, killed);
                    continue;
                }
                var pos = entry.Position;
                if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z) || pos == default ||
                    Math.Abs(pos.X) > 102400f / map.Scale || Math.Abs(pos.Z) > 102400f / map.Scale) continue;
                candidates.Add(new(species.Name, entry.MobId, entry.TerritoryId, map.MapId, entry.Instance, map.Name,
                    MapHelpers.ConvertToMapCoordinate(pos, map.Scale), entry.SeenUtc, false, entry.WorldId, world.WorldName,
                    world.DataCenterName, pos, HuntRecordSource.Sonar, recordedAtUtc: now, sonarReceivedUtc: now)
                {
                    // Sonar RelayState.LastUpdated aliases LastSeen, independent of local receipt.
                    SonarUpdatedUtc = entry.SeenUtc,
                });
            }
            if (!manager.CanRecord || !_client.IsLoggedIn || manager.CurrentWorldId != currentWorld ||
                manager.RecordingGeneration != capture.Generation ||
                !(sRank ? _config.SRankTrain.HuntTrainCaptureSonar : _config.HuntTrainCaptureSonar)) return true;
            var marked = CommitAKills(kills, HuntRecordSource.Sonar);
            if (marked < 0) { Report(rank, manager.ActionError ?? "击杀核对失败"); return true; }
            if (marked > 0) Report(rank, $"已标记 {marked} 只 A 怪死亡");
            if (capture.ReadOnce && candidates.Count == 0) return true;
            var count = manager.AddLiveSnapshot(candidates);
            if (count < 0) { Report(rank, manager.ActionError ?? "补录失败"); return true; }
            // Never restore a row the user removed between two batches of one request.
            foreach (var row in candidates) capture.Seen.Add(SpawnKey(row.WorldID, row.MobID, row.TerritoryID, row.Instance));
            if (sRank && count > 0) SynchronizeWorlds(candidates);
            if (marked == 0 && (!capture.ReadOnce || count > 0))
            {
                var prefix = !capture.ReadOnce && RequestRelayData != null && capture.Relay == SonarRelayRequest.Sent ? "已请求同步 · " : string.Empty;
                Report(rank, $"{prefix}已补录 {count} 只存活的 {rank} 怪");
            }
            return true;
        }
        catch (Exception ex)
        {
            Report(rank, "读取狩猎列表失败，仍可现场录制");
            PluginLog.Warning(ex, "Unable to read the local Sonar hunt list");
            return false;
        }
    }
}
