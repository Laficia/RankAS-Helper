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
    public const long KillRewardDelayMs = 0;
    public const long KillFallbackDelayMs = 1000;
    private const long PollIntervalMs = 250;

    private sealed class PendingKillNext(
        (uint World, uint Territory, uint Instance, uint MobId) sourceKey,
        string sourceName,
        HuntTrainMob nextMob,
        long readyAtMs)
    {
        public (uint World, uint Territory, uint Instance, uint MobId) SourceKey { get; } = sourceKey;
        public string SourceName { get; } = sourceName;
        public HuntTrainMob NextMob { get; } = nextMob;
        public long ReadyAtMs { get; set; } = readyAtMs;
        public bool RewardSeen { get; set; }
    }

    private sealed class PendingZoneTeleport(
        uint sourceWorldId,
        uint sourceTerritoryId,
        uint sourceInstance,
        HuntTrainMob nextMob,
        long fallbackAtMs)
    {
        public uint SourceWorldId { get; } = sourceWorldId;
        public uint SourceTerritoryId { get; } = sourceTerritoryId;
        public uint SourceInstance { get; } = sourceInstance;
        public HuntTrainMob NextMob { get; } = nextMob;
        public long FallbackAtMs { get; } = fallbackAtMs;
    }

    private readonly Func<bool> _isEnabled;
    private readonly Func<bool> _isAutoTeleportEnabled;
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
    private readonly Action<HuntTrainMob>? _onZoneClearedTeleport;

    private readonly HashSet<(uint World, uint Territory, uint Instance, uint MobId)> _sent80 = new();
    private readonly HashSet<(uint World, uint Territory, uint Instance, uint MobId)> _sent30 = new();
    private readonly HashSet<(uint World, uint Territory, uint Instance, uint MobId)> _reportedDead = new();
    private readonly Dictionary<(uint Territory, uint MobId), double> _liveHp = new();
    private readonly object _pendingLock = new();
    private readonly List<PendingKillNext> _pendingKillNext = new();
    private readonly List<HuntTrainMob> _zoneLivingBuffer = new();
    private PendingZoneTeleport? _pendingZoneTeleport;
    private uint _lastWorldId;

    private long _nextPollMs;
    private bool _wasEnabled;
    private bool _wasAutoTeleportEnabled;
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
        Action<HuntTrainMob>? onKillNextMap = null,
        Func<bool>? isAutoTeleportEnabled = null,
        Action<HuntTrainMob>? onZoneClearedTeleport = null)
    {
        _isEnabled = isEnabled;
        _isAutoTeleportEnabled = isAutoTeleportEnabled ?? (() => false);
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
        _onZoneClearedTeleport = onZoneClearedTeleport;
    }

    public bool HasPendingKillReward
    {
        get
        {
            lock (_pendingLock)
            {
                for (var i = 0; i < _pendingKillNext.Count; i++)
                    if (!_pendingKillNext[i].RewardSeen) return true;
                return false;
            }
        }
    }

    public static bool IsHuntRewardMessage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return (text.Contains("获得", StringComparison.Ordinal) || text.Contains("得到", StringComparison.Ordinal)) &&
               (text.Contains("魔物狩猎的战利品", StringComparison.Ordinal) ||
                text.Contains("兵团徽章", StringComparison.Ordinal) ||
                text.Contains("同盟徽章", StringComparison.Ordinal) ||
                text.Contains("神典石", StringComparison.Ordinal));
    }

    public void NotifyKillReward(long nowMs)
    {
        var readyAt = nowMs + KillRewardDelayMs;
        lock (_pendingLock)
        {
            var woke = false;
            for (var i = 0; i < _pendingKillNext.Count; i++)
            {
                var item = _pendingKillNext[i];
                if (item.RewardSeen) continue;
                item.RewardSeen = true;
                if (readyAt < item.ReadyAtMs) item.ReadyAtMs = readyAt;
                woke = true;
            }
            if (woke && _nextPollMs > nowMs) _nextPollMs = nowMs;
        }
    }

    public double? GetLiveHp(uint territoryId, uint mobId) =>
        _liveHp.TryGetValue((territoryId, mobId), out var hp) ? hp : null;

    public void Reset()
    {
        _sent80.Clear();
        _sent30.Clear();
        _reportedDead.Clear();
        _liveHp.Clear();
        lock (_pendingLock)
        {
            _pendingKillNext.Clear();
            _pendingZoneTeleport = null;
        }
        _lastWorldId = 0;
        LastStatus = string.Empty;
    }

    public void Tick(long nowMs, bool force = false)
    {
        lock (_pendingLock)
        {
            if (!force && nowMs < _nextPollMs) return;
            _nextPollMs = nowMs + PollIntervalMs;
        }

        var enabled = _isEnabled();
        var autoTeleport = _isAutoTeleportEnabled();
        if (!autoTeleport && _wasAutoTeleportEnabled)
        {
            lock (_pendingLock) _pendingZoneTeleport = null;
        }
        if (!enabled && _wasEnabled)
        {
            if (!autoTeleport)
            {
                Reset();
                _wasEnabled = false;
                _wasAutoTeleportEnabled = false;
                return;
            }
            _sent80.Clear();
            _sent30.Clear();
            lock (_pendingLock) _pendingKillNext.Clear();
        }
        _wasEnabled = enabled;
        _wasAutoTeleportEnabled = autoTeleport;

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

        if (_lastWorldId != 0 && _lastWorldId != worldId)
        {
            if (_sent80.Count > 256) _sent80.RemoveWhere(k => k.World != worldId);
            if (_sent30.Count > 256) _sent30.RemoveWhere(k => k.World != worldId);
            if (_reportedDead.Count > 256) _reportedDead.RemoveWhere(k => k.World != worldId);
            lock (_pendingLock)
            {
                _pendingKillNext.Clear();
                _pendingZoneTeleport = null;
            }
        }
        _lastWorldId = worldId;

        var liveList = _readLiveMobs();
        _liveHp.Clear();
        var deadIds = (_onMobKilled != null || enabled || autoTeleport) ? new HashSet<uint>() : null;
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
                var seenInCombat = (enabled || autoTeleport) && (_sent80.Contains(deadKey) || _sent30.Contains(deadKey));
                if (mob.Dead && !seenInCombat) continue;
                if (!_reportedDead.Add(deadKey)) continue;

                // Resolve the killed mob's own next living station BEFORE calling _onMobKilled,
                // so it always re-announces the current next station (e.g. M2), never M3.
                var next = (enabled || autoTeleport) ? FindNextLiving(queue, mob, deadIds) : null;
                newlyKilled ??= new();
                newlyKilled.Add((mob, deadKey, !mob.Dead, next));
            }

            if (newlyKilled != null)
            {
                HuntTrainMob? mapTarget = null;
                HuntTrainMob? zoneClearNext = null;
                var zoneCleared = autoTeleport && _onZoneClearedTeleport != null &&
                    !HasLivingInZone(queue, worldId, territoryId, instance, deadIds);
                foreach (var entry in newlyKilled)
                {
                    if (entry.WasAliveInQueue && _onMobKilled != null)
                        _onMobKilled(entry.Mob);

                    if (enabled)
                    {
                        if (entry.Next != null)
                        {
                            lock (_pendingLock) _pendingKillNext.Add(new(entry.Key, entry.Mob.Name, entry.Next, nowMs + KillFallbackDelayMs));
                            mapTarget = entry.Next;
                        }
                        else
                        {
                            LastStatus = $"【{entry.Mob.Name}】已击杀（本服最后一只 A 怪，未发下一站）";
                        }
                    }

                    if (zoneCleared && entry.Next != null && entry.Next.TerritoryID != territoryId)
                        zoneClearNext = entry.Next;
                }
                if (mapTarget != null) _onKillNextMap?.Invoke(mapTarget);
                if (zoneClearNext != null)
                {
                    if (enabled && HasPendingKillForNext(zoneClearNext))
                    {
                        // Wait for kill follow-up macro to finish before starting zone teleport.
                        lock (_pendingLock)
                            _pendingZoneTeleport = new(worldId, territoryId, instance, zoneClearNext, nowMs + KillFallbackDelayMs + 500);
                    }
                    else
                    {
                        _onZoneClearedTeleport?.Invoke(zoneClearNext);
                        LastStatus = $"本图 A 怪已清完，正在自动前往下一站：{zoneClearNext.Name}";
                    }
                }
            }
        }

        if (!enabled)
        {
            TryFlushPendingZoneTeleport(worldId, territoryId, instance, nowMs);
            return;
        }

        var targetMobId = _readTargetMobId();
        _zoneLivingBuffer.Clear();
        for (var i = 0; i < queue.Count; i++)
        {
            var m = queue[i];
            if (m.WorldID == worldId && m.TerritoryID == territoryId && m.Instance == instance && !m.Dead)
                _zoneLivingBuffer.Add(m);
        }
        var zoneLiving = _zoneLivingBuffer;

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

        var flushedKill = TryFlushPendingKillNext(nowMs);
        TryFlushPendingZoneTeleport(worldId, territoryId, instance, nowMs);
        if (flushedKill || zoneLiving.Count == 0) return;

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

    private bool TryFlushPendingKillNext(long nowMs)
    {
        PendingKillNext? ready = null;
        lock (_pendingLock)
        {
            for (var i = 0; i < _pendingKillNext.Count; i++)
            {
                var pending = _pendingKillNext[i];
                if (pending.NextMob.Dead)
                {
                    _pendingKillNext.RemoveAt(i--);
                    continue;
                }
                if (nowMs < pending.ReadyAtMs) continue;
                if (_isBusy()) return true;
                _pendingKillNext.RemoveAt(i);
                ready = pending;
                break;
            }
        }
        if (ready == null) return false;
        _sendNext(ready.NextMob);
        LastStatus = $"【{ready.SourceName}】已击杀，已补发下一站：{ready.NextMob.Name}";
        return true;
    }

    private void RemovePendingForSource((uint World, uint Territory, uint Instance, uint MobId) sourceKey)
    {
        lock (_pendingLock) _pendingKillNext.RemoveAll(item => item.SourceKey == sourceKey);
    }

    private bool HasPendingKillForNext(HuntTrainMob nextMob)
    {
        lock (_pendingLock)
        {
            for (var i = 0; i < _pendingKillNext.Count; i++)
                if (ReferenceEquals(_pendingKillNext[i].NextMob, nextMob)) return true;
            return false;
        }
    }

    private void TryFlushPendingZoneTeleport(uint worldId, uint territoryId, uint instance, long nowMs)
    {
        HuntTrainMob? ready = null;
        lock (_pendingLock)
        {
            var pending = _pendingZoneTeleport;
            if (pending == null) return;
            if (pending.NextMob.Dead || pending.SourceWorldId != worldId ||
                pending.SourceTerritoryId != territoryId || pending.SourceInstance != instance ||
                pending.NextMob.TerritoryID == territoryId)
            {
                _pendingZoneTeleport = null;
                return;
            }
            var stillWaitingMacro = false;
            for (var i = 0; i < _pendingKillNext.Count; i++)
            {
                if (ReferenceEquals(_pendingKillNext[i].NextMob, pending.NextMob))
                {
                    stillWaitingMacro = true;
                    break;
                }
            }
            if ((stillWaitingMacro || (_isEnabled() && _isBusy())) && nowMs < pending.FallbackAtMs) return;
            _pendingZoneTeleport = null;
            ready = pending.NextMob;
        }
        if (ready == null) return;
        _onZoneClearedTeleport?.Invoke(ready);
        LastStatus = $"本图 A 怪已清完，正在自动前往下一站：{ready.Name}";
    }

    private static bool HasLivingInZone(
        IReadOnlyList<HuntTrainMob> queue, uint worldId, uint territoryId, uint instance, HashSet<uint> deadIds)
    {
        for (var i = 0; i < queue.Count; i++)
        {
            var m = queue[i];
            if (m.WorldID != worldId || m.TerritoryID != territoryId || m.Instance != instance) continue;
            if (!m.Dead && !deadIds.Contains(m.MobID)) return true;
        }
        return false;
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
