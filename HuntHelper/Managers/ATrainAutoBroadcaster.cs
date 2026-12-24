using HuntHelper.Managers.Hunts.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HuntHelper.Managers;

public readonly record struct LiveAMobState(uint MobId, double HpPercent, bool IsDead);

/// <summary>
/// Tracks live HP for A-rank hunts in the current zone/world and fires:
/// 1) 80% HP announcement once per hunt when pulled (skipped if first seen already &lt;= 30% HP).
/// 2) 30% HP next-station announcement once per hunt if another living A-rank remains on the same world.
/// 3) Kill follow-up announcement once per hunt: re-announces the killed mob's own next living station (not the station after that).
/// Strictly opt-in (off by default via HuntTrainSettings.ATrainAutoBroadcast).
/// </summary>
public sealed class ATrainAutoBroadcaster
{
    public const double FirstCallThresholdPercent = 80.0;
    public const double NextStationThresholdPercent = 30.0;
    private const long PollIntervalMs = 250;

    private readonly Func<bool> _isEnabled;
    private readonly Func<bool> _isBusy;
    private readonly Func<bool> _canScan;
    private readonly Func<(uint WorldId, uint TerritoryId, uint Instance)> _readContext;
    private readonly Func<IReadOnlyList<HuntTrainMob>> _readWorldQueue;
    private readonly Func<IReadOnlyList<LiveAMobState>> _readLiveMobs;
    private readonly Func<uint> _readTargetMobId;
    private readonly Action<HuntTrainMob, double, bool> _send80Call;
    private readonly Action<HuntTrainMob> _sendNext;
    private readonly Action<HuntTrainMob>? _onMobKilled;
    private readonly Action<HuntTrainMob>? _onKillNextMap;

    private readonly HashSet<(uint World, uint Territory, uint Instance, uint MobId)> _sent80 = new();
    private readonly HashSet<(uint World, uint Territory, uint Instance, uint MobId)> _sent30 = new();
    private readonly HashSet<(uint World, uint Territory, uint Instance, uint MobId)> _reportedDead = new();
    private readonly Dictionary<(uint Territory, uint MobId), double> _liveHp = new();
    private readonly Queue<((uint World, uint Territory, uint Instance, uint MobId) SourceKey, string SourceName, HuntTrainMob NextMob)> _pendingKillNext = new();
    private (uint WorldId, uint TerritoryId, uint Instance) _lastContext;

    private long _nextPollMs;
    private bool _wasEnabled;
    public string LastStatus { get; private set; } = string.Empty;

    public ATrainAutoBroadcaster(
        Func<bool> isEnabled,
        Func<bool> isBusy,
        Func<bool> canScan,
        Func<(uint WorldId, uint TerritoryId, uint Instance)> readContext,
        Func<IReadOnlyList<HuntTrainMob>> readWorldQueue,
        Func<IReadOnlyList<LiveAMobState>> readLiveMobs,
        Func<uint> readTargetMobId,
        Action<HuntTrainMob, double, bool> send80Call,
        Action<HuntTrainMob> sendNext,
        Action<HuntTrainMob>? onMobKilled = null,
        Action<HuntTrainMob>? onKillNextMap = null)
    {
        _isEnabled = isEnabled;
        _isBusy = isBusy;
        _canScan = canScan;
        _readContext = readContext;
        _readWorldQueue = readWorldQueue;
        _readLiveMobs = readLiveMobs;
        _readTargetMobId = readTargetMobId;
        _send80Call = send80Call;
        _sendNext = sendNext;
        _onMobKilled = onMobKilled;
        _onKillNextMap = onKillNextMap;
    }

    public double? GetLiveHp(uint territoryId, uint mobId) =>
        _liveHp.TryGetValue((territoryId, mobId), out var hp) ? hp : null;

    public void Reset()
    {
        _sent80.Clear();
        _sent30.Clear();
        _reportedDead.Clear();
        _liveHp.Clear();
        _pendingKillNext.Clear();
        _lastContext = default;
        LastStatus = string.Empty;
    }

    public void Tick(long nowMs, bool force = false)
    {
        if (!force && nowMs < _nextPollMs) return;
        _nextPollMs = nowMs + PollIntervalMs;

        var enabled = _isEnabled();
        if (!enabled && _wasEnabled)
        {
            Reset();
            _wasEnabled = false;
            return;
        }
        _wasEnabled = enabled;

        if (!_canScan())
        {
            _liveHp.Clear();
            _pendingKillNext.Clear();
            return;
        }

        var (worldId, territoryId, instance) = _readContext();
        if (worldId == 0 || territoryId == 0)
        {
            _liveHp.Clear();
            _pendingKillNext.Clear();
            _lastContext = default;
            return;
        }

        var currentContext = (worldId, territoryId, instance);
        if (_lastContext != currentContext)
        {
            _pendingKillNext.Clear();
            _lastContext = currentContext;
        }

        var liveList = _readLiveMobs();
        _liveHp.Clear();
        var deadIds = (_onMobKilled != null || enabled) ? new HashSet<uint>() : null;
        foreach (var live in liveList)
        {
            if (live.MobId == 0) continue;
            if (!live.IsDead && live.HpPercent > 0)
                _liveHp[(territoryId, live.MobId)] = live.HpPercent;
            else if (live.IsDead && deadIds != null)
                deadIds.Add(live.MobId);
        }

        var queue = _readWorldQueue();
        if (queue.Count == 0) return;

        if (deadIds is { Count: > 0 })
        {
            List<(HuntTrainMob Mob, (uint World, uint Territory, uint Instance, uint MobId) Key, bool WasAliveInQueue, HuntTrainMob? Next)>? newlyKilled = null;
            foreach (var mob in queue)
            {
                if (mob.WorldID != worldId || mob.TerritoryID != territoryId || mob.Instance != instance) continue;
                if (!deadIds.Contains(mob.MobID)) continue;
                var deadKey = (worldId, territoryId, instance, mob.MobID);
                // Allow kill follow-up even if HuntDeathMonitor flagged Dead slightly earlier,
                // as long as we already saw this mob alive in combat via 80%/30% tracking.
                var seenInCombat = enabled && (_sent80.Contains(deadKey) || _sent30.Contains(deadKey));
                if (mob.Dead && !seenInCombat) continue;
                if (!_reportedDead.Add(deadKey)) continue;

                // Resolve the killed mob's own next living station BEFORE calling _onMobKilled,
                // so it always re-announces the current next station (e.g. M2), never M3.
                var next = enabled ? FindNextLiving(queue, mob, deadIds) : null;
                newlyKilled ??= new();
                newlyKilled.Add((mob, deadKey, !mob.Dead, next));
            }

            if (newlyKilled != null)
            {
                HuntTrainMob? mapTarget = null;
                foreach (var entry in newlyKilled)
                {
                    if (entry.WasAliveInQueue && _onMobKilled != null)
                        _onMobKilled(entry.Mob);
                    if (!enabled) continue;

                    if (entry.Next != null)
                    {
                        _pendingKillNext.Enqueue((entry.Key, entry.Mob.Name, entry.Next));
                        mapTarget = entry.Next;
                    }
                    else
                    {
                        LastStatus = $"【{entry.Mob.Name}】已击杀（本服最后一只 A 怪，未发下一站）";
                    }
                }
                if (mapTarget != null) _onKillNextMap?.Invoke(mapTarget);
            }
        }

        if (!enabled) return;

        var targetMobId = _readTargetMobId();
        var zoneLiving = queue.Where(m => m.WorldID == worldId && m.TerritoryID == territoryId && m.Instance == instance && !m.Dead).ToList();

        // Reset flags first if any monster pulled out and regenerated back to full HP.
        foreach (var mob in zoneLiving)
        {
            if (!_liveHp.TryGetValue((territoryId, mob.MobID), out var hp) || hp < 99.5) continue;
            var key = (worldId, territoryId, instance, mob.MobID);
            _sent80.Remove(key);
            _sent30.Remove(key);
            _reportedDead.Remove(key);
            RemovePendingForSource(key);
        }

        if (TryFlushPendingKillNext()) return;
        if (zoneLiving.Count == 0) return;

        foreach (var mob in zoneLiving)
        {
            if (!_liveHp.TryGetValue((territoryId, mob.MobID), out var hp) || hp >= 99.5) continue;
            var key = (worldId, territoryId, instance, mob.MobID);

            if (_isBusy()) return;

            if (hp <= NextStationThresholdPercent && !_sent30.Contains(key))
            {
                _sent80.Add(key); // Do not retroactively fire 80% call after passing 30%.
                _sent30.Add(key);
                var next = FindNextLiving(queue, mob);
                if (next != null)
                {
                    _sendNext(next);
                    LastStatus = $"【{mob.Name}】剩余 {hp:0}%，已自动播报下一站：{next.Name}";
                }
                else
                {
                    LastStatus = $"【{mob.Name}】剩余 {hp:0}%（本服最后一只 A 怪，未发下一站）";
                }
                return;
            }

            if (hp <= FirstCallThresholdPercent && !_sent80.Contains(key))
            {
                _sent80.Add(key);
                var isTarget = targetMobId == mob.MobID;
                _send80Call(mob, hp, isTarget);
                LastStatus = $"【{mob.Name}】血量 {hp:0}%，已自动播报";
                return;
            }
        }
    }

    private bool TryFlushPendingKillNext()
    {
        while (_pendingKillNext.Count > 0)
        {
            if (_isBusy()) return true;
            var pending = _pendingKillNext.Dequeue();
            if (pending.NextMob.Dead) continue;
            _sendNext(pending.NextMob);
            LastStatus = $"【{pending.SourceName}】已击杀，已补发下一站：{pending.NextMob.Name}";
            return true;
        }
        return false;
    }

    private void RemovePendingForSource((uint World, uint Territory, uint Instance, uint MobId) sourceKey)
    {
        if (_pendingKillNext.Count == 0) return;
        var count = _pendingKillNext.Count;
        for (int i = 0; i < count; i++)
        {
            var item = _pendingKillNext.Dequeue();
            if (item.SourceKey != sourceKey) _pendingKillNext.Enqueue(item);
        }
    }

    private static HuntTrainMob? FindNextLiving(IReadOnlyList<HuntTrainMob> queue, HuntTrainMob current, HashSet<uint>? alsoDeadIds = null)
    {
        bool IsEligible(HuntTrainMob m) =>
            !m.Dead && m.WorldID == current.WorldID && (alsoDeadIds == null || !alsoDeadIds.Contains(m.MobID));

        var idx = -1;
        for (int i = 0; i < queue.Count; i++)
            if (ReferenceEquals(queue[i], current) || (queue[i].WorldID == current.WorldID && queue[i].TerritoryID == current.TerritoryID && queue[i].Instance == current.Instance && queue[i].MobID == current.MobID))
            { idx = i; break; }

        if (idx >= 0)
        {
            for (int i = idx + 1; i < queue.Count; i++)
                if (IsEligible(queue[i])) return queue[i];
            for (int i = 0; i < idx; i++)
                if (IsEligible(queue[i])) return queue[i];
            return null;
        }
        return queue.FirstOrDefault(m => IsEligible(m) && m.MobID != current.MobID);
    }
}
