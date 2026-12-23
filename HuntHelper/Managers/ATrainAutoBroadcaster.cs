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

    private readonly HashSet<(uint World, uint Territory, uint Instance, uint MobId)> _sent80 = new();
    private readonly HashSet<(uint World, uint Territory, uint Instance, uint MobId)> _sent30 = new();
    private readonly HashSet<(uint World, uint Territory, uint Instance, uint MobId)> _reportedDead = new();
    private readonly Dictionary<(uint Territory, uint MobId), double> _liveHp = new();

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
        Action<HuntTrainMob>? onMobKilled = null)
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
    }

    public double? GetLiveHp(uint territoryId, uint mobId) =>
        _liveHp.TryGetValue((territoryId, mobId), out var hp) ? hp : null;

    public void Reset()
    {
        _sent80.Clear();
        _sent30.Clear();
        _reportedDead.Clear();
        _liveHp.Clear();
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
            return;
        }

        var (worldId, territoryId, instance) = _readContext();
        if (worldId == 0 || territoryId == 0)
        {
            _liveHp.Clear();
            return;
        }

        var liveList = _readLiveMobs();
        _liveHp.Clear();
        var deadIds = _onMobKilled != null ? new HashSet<uint>() : null;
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

        if (_onMobKilled != null && deadIds is { Count: > 0 })
        {
            foreach (var mob in queue)
            {
                if (mob.Dead || mob.WorldID != worldId || mob.TerritoryID != territoryId || mob.Instance != instance) continue;
                if (!deadIds.Contains(mob.MobID)) continue;
                var deadKey = (worldId, territoryId, instance, mob.MobID);
                if (_reportedDead.Add(deadKey))
                    _onMobKilled(mob);
            }
        }

        if (!enabled) return;

        var targetMobId = _readTargetMobId();
        var zoneLiving = queue.Where(m => m.WorldID == worldId && m.TerritoryID == territoryId && m.Instance == instance && !m.Dead).ToList();
        if (zoneLiving.Count == 0) return;

        foreach (var mob in zoneLiving)
        {
            if (!_liveHp.TryGetValue((territoryId, mob.MobID), out var hp)) continue;
            var key = (worldId, territoryId, instance, mob.MobID);

            // Reset flags if the monster pulled out and regenerated back to full HP.
            if (hp >= 99.5)
            {
                _sent80.Remove(key);
                _sent30.Remove(key);
                _reportedDead.Remove(key);
                continue;
            }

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

    private static HuntTrainMob? FindNextLiving(IReadOnlyList<HuntTrainMob> queue, HuntTrainMob current)
    {
        var idx = -1;
        for (int i = 0; i < queue.Count; i++)
            if (ReferenceEquals(queue[i], current) || (queue[i].WorldID == current.WorldID && queue[i].TerritoryID == current.TerritoryID && queue[i].Instance == current.Instance && queue[i].MobID == current.MobID))
            { idx = i; break; }

        if (idx >= 0)
        {
            for (int i = idx + 1; i < queue.Count; i++)
                if (!queue[i].Dead && queue[i].WorldID == current.WorldID) return queue[i];
            for (int i = 0; i < idx; i++)
                if (!queue[i].Dead && queue[i].WorldID == current.WorldID) return queue[i];
            return null;
        }
        return queue.FirstOrDefault(m => !m.Dead && m.WorldID == current.WorldID && m.MobID != current.MobID);
    }
}
