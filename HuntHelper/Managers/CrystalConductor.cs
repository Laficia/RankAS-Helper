using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using HuntHelper.Managers.Automation;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;

namespace HuntHelper.Managers;

public enum CrystalConductorPhase
{
    Idle,
    Teleporting,
    WaitingPull,
    ConfirmingDamage,
    Monitoring,
    Paused,
    Completed,
}

public sealed record CrystalConductorSnapshot(
    bool Active,
    bool Paused,
    string Phase,
    string PhaseLabel,
    string Status,
    uint WorldId,
    string WorldName,
    string CurrentName,
    string CurrentMap,
    uint CurrentTerritory,
    uint CurrentMobId,
    double CurrentHpPercent,
    bool CurrentSeen,
    bool NextAnnounced,
    bool ShoutSent,
    string NextName,
    string NextMap,
    int RemainingCount,
    int TotalCount);

/// <summary>
/// Stationary A-rank crystal conductor: stays in place at the aetheryte, monitors zone-wide
/// IBattleNpc HP/position data once a hunt is pulled, confirms damage for 1s before firing
/// the /sh shout-mob announcement, previews the next hunt below 25% HP, and auto-teleports
/// to the next zone once the current zone's A-ranks are cleared.
/// </summary>
public sealed class CrystalConductor
{
    private const double PullThresholdPercent = 99.5;
    private const double NextPreviewThresholdPercent = 25.0;
    private const long DamageConfirmDelayMs = 1000;
    private const long DisappearKillDelayMs = 3000;
    private const long ScanIntervalMs = 250;
    private const long TeleportRetryDelayMs = 6000;

    private readonly IClientState _clientState;
    private readonly IPlayerState _playerState;
    private readonly ICondition _condition;
    private readonly IObjectTable _objectTable;
    private readonly TrainManager _trainManager;
    private readonly HuntManager _huntManager;
    private readonly HuntAutomationManager _automation;
    private readonly HuntPointMacroManager _macros;

    private CrystalConductorPhase _phase = CrystalConductorPhase.Idle;
    private CrystalConductorPhase _pausedFrom = CrystalConductorPhase.Idle;
    private uint _worldId;
    private string _worldName = string.Empty;
    private List<HuntTrainMob> _queue = new();
    private HuntTrainMob? _current;
    private bool _shoutSent;
    private bool _nextAnnounced;
    private bool _seenAliveInZone;
    private double _lastHpPercent = 100.0;
    private double _confirmInitialHp = 100.0;
    private long _confirmDeadlineMs;
    private long _missingSinceMs;
    private long _nextScanMs;
    private long _teleportIssuedAtMs;
    private bool _teleportRequestedForCurrent;
    private string _status = string.Empty;
    private (HuntTrainMob Mob, string Template)? _pendingShout;

    public CrystalConductor(
        IClientState clientState,
        IPlayerState playerState,
        ICondition condition,
        IObjectTable objectTable,
        TrainManager trainManager,
        HuntManager huntManager,
        HuntAutomationManager automation,
        HuntPointMacroManager macros)
    {
        _clientState = clientState;
        _playerState = playerState;
        _condition = condition;
        _objectTable = objectTable;
        _trainManager = trainManager;
        _huntManager = huntManager;
        _automation = automation;
        _macros = macros;
    }

    public bool Active => _phase is not CrystalConductorPhase.Idle and not CrystalConductorPhase.Completed;

    public bool Start(uint worldId, IReadOnlyList<HuntTrainMob> orderedMobs, out string message)
    {
        if (!_clientState.IsLoggedIn || !_playerState.IsLoaded)
        {
            message = "请先登录并等待角色加载完成";
            return false;
        }
        var currentWorld = _playerState.CurrentWorld.RowId;
        var targetWorld = worldId != 0 ? worldId : currentWorld;
        if (targetWorld == 0)
        {
            message = "无法识别当前服务器";
            return false;
        }
        if (targetWorld != currentWorld)
        {
            message = "水晶带车仅支持当前所在服务器，请先切到对应服务器标签";
            return false;
        }

        var living = orderedMobs
            .Where(m => m.WorldID == targetWorld && !m.Dead)
            .ToList();
        if (living.Count == 0)
        {
            message = "当前服务器没有未击杀的 A 怪记录";
            return false;
        }

        _worldId = targetWorld;
        _worldName = living[0].WorldName;
        _queue = living;
        _pendingShout = null;
        _current = null;
        BeginMob(living[0], announce: true, allowTeleport: true, Environment.TickCount64);
        message = $"已启动水晶带车（{_worldName}，共 {living.Count} 只）";
        return true;
    }

    public void Stop(string reason = "已停止水晶带车")
    {
        _phase = CrystalConductorPhase.Idle;
        _pausedFrom = CrystalConductorPhase.Idle;
        _current = null;
        _pendingShout = null;
        _queue.Clear();
        _shoutSent = false;
        _nextAnnounced = false;
        _seenAliveInZone = false;
        _confirmDeadlineMs = 0;
        _missingSinceMs = 0;
        _teleportRequestedForCurrent = false;
        _status = reason;
    }

    public void TogglePause()
    {
        if (_phase == CrystalConductorPhase.Paused)
        {
            _phase = _pausedFrom == CrystalConductorPhase.Idle ? CrystalConductorPhase.WaitingPull : _pausedFrom;
            _status = "已恢复水晶带车";
        }
        else if (Active)
        {
            _pausedFrom = _phase;
            _phase = CrystalConductorPhase.Paused;
            _status = "已暂停水晶带车";
        }
    }

    public void SkipCurrent()
    {
        if (!Active || _current == null) return;
        var skipped = _current;
        _trainManager.SetDead(skipped, true);
        AdvanceToNext(Environment.TickCount64, $"已跳过 {skipped.Name}");
    }

    public void ShoutCurrentNow()
    {
        if (!Active || _current == null) return;
        var live = FindLiveMob(_current);
        if (live != null)
        {
            var coord = ToMapCoord(live);
            var hp = CalcHpPercent(live);
            var updated = CloneWithCoord(_current, coord);
            EnqueueShout(updated, BuildShoutMobTemplate(hp));
            _shoutSent = true;
            _status = $"已补发喊话：{updated.Name} ({FormatHp(hp)})";
        }
        else
        {
            EnqueueShout(_current, BuildAnnounceTemplate(_current, isCrossZone: false));
            _status = $"已补发报点：{_current.Name}";
        }
    }

    public void Tick(long nowMs)
    {
        FlushPendingShout();
        if (!Active || _phase == CrystalConductorPhase.Paused) return;
        if (nowMs < _nextScanMs) return;
        _nextScanMs = nowMs + ScanIntervalMs;

        if (!_clientState.IsLoggedIn || !_playerState.IsLoaded || _objectTable.LocalPlayer == null)
        {
            _status = "等待角色加载…";
            return;
        }
        if (_current == null)
        {
            AdvanceToNext(nowMs, "切换下一只目标");
            return;
        }

        // Pause damage/kill detection while loading between zones or casting teleport.
        var transitioning = _condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas]
            || _condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51]
            || _condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Casting];
        if (transitioning)
        {
            _status = _phase == CrystalConductorPhase.Teleporting
                ? $"正在传送前往【{_current.MapName}】…"
                : "正在切图读条，暂缓血量检测…";
            return;
        }

        if (_current.Dead)
        {
            AdvanceToNext(nowMs, $"{_current.Name} 已标记击杀");
            return;
        }

        var inTargetZone = _clientState.TerritoryType == _current.TerritoryID;
        if (_phase == CrystalConductorPhase.Teleporting)
        {
            if (inTargetZone)
            {
                _phase = CrystalConductorPhase.WaitingPull;
                _missingSinceMs = 0;
                _seenAliveInZone = false;
                _status = $"已抵达【{_current.MapName}】，等待【{_current.Name}】开怪…";
                return;
            }
            if (!_teleportRequestedForCurrent || (nowMs - _teleportIssuedAtMs >= TeleportRetryDelayMs && !_automation.CrystalTravelPending))
            {
                RequestTeleport(_current, nowMs);
            }
            return;
        }

        if (!inTargetZone)
        {
            _phase = CrystalConductorPhase.Teleporting;
            RequestTeleport(_current, nowMs);
            return;
        }

        var live = FindLiveMob(_current);
        switch (_phase)
        {
            case CrystalConductorPhase.WaitingPull:
            {
                if (live != null)
                {
                    _seenAliveInZone = true;
                    _missingSinceMs = 0;
                    _lastHpPercent = CalcHpPercent(live);
                    if (live.IsDead || live.CurrentHp == 0)
                    {
                        MarkKilledAndAdvance(_current, nowMs);
                        return;
                    }
                    if (_lastHpPercent < PullThresholdPercent)
                    {
                        _confirmInitialHp = _lastHpPercent;
                        _confirmDeadlineMs = nowMs + DamageConfirmDelayMs;
                        _phase = CrystalConductorPhase.ConfirmingDamage;
                        _status = $"检测到【{_current.Name}】接战 ({FormatHp(_lastHpPercent)})，1 秒后确认掉血…";
                        return;
                    }
                }
                else
                {
                    // If another living A-rank in the SAME zone from our queue is pulled first, switch to it cleanly.
                    var pulledAlt = FindPulledAlternativeInZone();
                    if (pulledAlt is { } alt)
                    {
                        _current = alt.Mob;
                        _shoutSent = false;
                        _nextAnnounced = false;
                        _seenAliveInZone = true;
                        _missingSinceMs = 0;
                        _lastHpPercent = CalcHpPercent(alt.Live);
                        _confirmInitialHp = _lastHpPercent;
                        _confirmDeadlineMs = nowMs + DamageConfirmDelayMs;
                        _phase = CrystalConductorPhase.ConfirmingDamage;
                        _status = $"检测到同图【{alt.Mob.Name}】已先开怪 ({FormatHp(_lastHpPercent)})，切换监控并 1 秒后确认…";
                        return;
                    }
                    _status = $"等待玩家接战【{_current.Name}】（{_current.MapName}）…";
                }
                break;
            }

            case CrystalConductorPhase.ConfirmingDamage:
            {
                if (live == null)
                {
                    if (_missingSinceMs == 0) _missingSinceMs = nowMs;
                    if (nowMs - _missingSinceMs >= DisappearKillDelayMs)
                    {
                        MarkKilledAndAdvance(_current, nowMs);
                    }
                    return;
                }
                _missingSinceMs = 0;
                var hp = CalcHpPercent(live);
                _lastHpPercent = hp;
                if (live.IsDead || live.CurrentHp == 0)
                {
                    MarkKilledAndAdvance(_current, nowMs);
                    return;
                }
                if (hp >= PullThresholdPercent)
                {
                    _phase = CrystalConductorPhase.WaitingPull;
                    _status = $"【{_current.Name}】已脱战回满，继续等待接战…";
                    return;
                }
                if (nowMs >= _confirmDeadlineMs)
                {
                    var confirmedHpDrop = hp < _confirmInitialHp || hp < 99.0;
                    if (confirmedHpDrop)
                    {
                        var coord = ToMapCoord(live);
                        var updated = CloneWithCoord(_current, coord);
                        EnqueueShout(updated, BuildShoutMobTemplate(hp));
                        _shoutSent = true;
                        _phase = CrystalConductorPhase.Monitoring;
                        _status = $"已确认掉血并喊话：【{_current.Name}】{FormatHp(hp)}，监控至 < 25% 预告下一只";
                    }
                    else
                    {
                        // Still taking no further damage yet; wait another 1s.
                        _confirmInitialHp = hp;
                        _confirmDeadlineMs = nowMs + DamageConfirmDelayMs;
                        _status = $"等待【{_current.Name}】持续掉血确认 ({FormatHp(hp)})…";
                    }
                }
                break;
            }

            case CrystalConductorPhase.Monitoring:
            {
                if (live == null)
                {
                    if (_seenAliveInZone)
                    {
                        if (_missingSinceMs == 0) _missingSinceMs = nowMs;
                        var leftSec = Math.Max(0, (DisappearKillDelayMs - (nowMs - _missingSinceMs)) / 1000.0);
                        _status = $"【{_current.Name}】已脱离全图列表，{leftSec:0.0}s 后判定击杀…";
                        if (nowMs - _missingSinceMs >= DisappearKillDelayMs)
                            MarkKilledAndAdvance(_current, nowMs);
                    }
                    return;
                }
                _missingSinceMs = 0;
                _seenAliveInZone = true;
                var hp = CalcHpPercent(live);
                _lastHpPercent = hp;

                if (live.IsDead || live.CurrentHp == 0)
                {
                    MarkKilledAndAdvance(_current, nowMs);
                    return;
                }

                if (!_nextAnnounced && hp < NextPreviewThresholdPercent)
                {
                    _nextAnnounced = true;
                    var next = FindNextLiving(_current);
                    if (next != null)
                    {
                        var crossZone = next.TerritoryID != _current.TerritoryID;
                        EnqueueShout(next, BuildNextPreviewTemplate(next, crossZone));
                        _status = crossZone
                            ? $"【{_current.Name}】剩余 {FormatHp(hp)}，已预告下一张图【{next.MapName}】{next.Name}，击杀后自动传送"
                            : $"【{_current.Name}】剩余 {FormatHp(hp)}，已预告同图下一只【{next.Name}】";
                    }
                    else
                    {
                        _status = $"【{_current.Name}】剩余 {FormatHp(hp)}（本服最后一只 A 怪）";
                    }
                }
                else
                {
                    _status = $"监控中：【{_current.Name}】剩余 {FormatHp(hp)}";
                }
                break;
            }
        }
    }

    public CrystalConductorSnapshot GetSnapshot()
    {
        var next = _current != null ? FindNextLiving(_current) : null;
        var livingList = _queue.Where(m => !m.Dead).ToList();
        var phaseLabel = _phase switch
        {
            CrystalConductorPhase.Teleporting => "传送切图中",
            CrystalConductorPhase.WaitingPull => "等待接战",
            CrystalConductorPhase.ConfirmingDamage => "1秒掉血确认",
            CrystalConductorPhase.Monitoring => _nextAnnounced ? "低血量已预告" : "血量监控中",
            CrystalConductorPhase.Paused => "已暂停",
            CrystalConductorPhase.Completed => "已全部完成",
            _ => "未启动",
        };
        return new CrystalConductorSnapshot(
            Active: Active,
            Paused: _phase == CrystalConductorPhase.Paused,
            Phase: _phase.ToString().ToLowerInvariant(),
            PhaseLabel: phaseLabel,
            Status: _status,
            WorldId: _worldId,
            WorldName: _worldName,
            CurrentName: _current?.Name ?? string.Empty,
            CurrentMap: _current?.MapName ?? string.Empty,
            CurrentTerritory: _current?.TerritoryID ?? 0,
            CurrentMobId: _current?.MobID ?? 0,
            CurrentHpPercent: Math.Round(_lastHpPercent, 1),
            CurrentSeen: _seenAliveInZone,
            NextAnnounced: _nextAnnounced,
            ShoutSent: _shoutSent,
            NextName: next?.Name ?? string.Empty,
            NextMap: next?.MapName ?? string.Empty,
            RemainingCount: livingList.Count,
            TotalCount: _queue.Count);
    }

    private void BeginMob(HuntTrainMob mob, bool announce, bool allowTeleport, long nowMs)
    {
        _current = mob;
        _shoutSent = false;
        _nextAnnounced = false;
        _seenAliveInZone = false;
        _lastHpPercent = 100.0;
        _confirmInitialHp = 100.0;
        _confirmDeadlineMs = 0;
        _missingSinceMs = 0;
        _teleportRequestedForCurrent = false;

        var inSameZone = _clientState.TerritoryType == mob.TerritoryID;
        if (announce)
            EnqueueShout(mob, BuildAnnounceTemplate(mob, isCrossZone: !inSameZone));

        if (!inSameZone && allowTeleport)
        {
            _phase = CrystalConductorPhase.Teleporting;
            RequestTeleport(mob, nowMs);
        }
        else
        {
            _phase = CrystalConductorPhase.WaitingPull;
            _status = $"已播报【{mob.Name}】，等待玩家接战…";
        }
    }

    private void MarkKilledAndAdvance(HuntTrainMob killed, long nowMs)
    {
        _trainManager.SetDead(killed, true);
        AdvanceToNext(nowMs, $"【{killed.Name}】已击杀");
    }

    private void AdvanceToNext(long nowMs, string prefix)
    {
        var next = _current != null ? FindNextLiving(_current) : _queue.FirstOrDefault(m => !m.Dead);
        if (next == null)
        {
            _phase = CrystalConductorPhase.Completed;
            _current = null;
            _status = $"{prefix}，本服务器 A 怪已全部击杀完成！";
            return;
        }
        var needAnnounce = !_nextAnnounced;
        var needTeleport = _clientState.TerritoryType != next.TerritoryID;
        BeginMob(next, announce: needAnnounce, allowTeleport: needTeleport, nowMs);
        _status = $"{prefix} → {(needTeleport ? $"播报并传送前往【{next.MapName}】{next.Name}" : $"切换同图下一只【{next.Name}】")}";
    }

    private void RequestTeleport(HuntTrainMob mob, long nowMs)
    {
        _teleportIssuedAtMs = nowMs;
        _teleportRequestedForCurrent = true;
        if (_automation.TryHuntTeleport(mob, true, out var error))
        {
            _status = $"已发起传送前往【{mob.MapName}】（下一只：{mob.Name}）";
        }
        else
        {
            _status = string.IsNullOrWhiteSpace(error) ? $"传送至【{mob.MapName}】等待中…" : $"传送提示：{error}";
        }
    }

    private HuntTrainMob? FindNextLiving(HuntTrainMob current)
    {
        var idx = _queue.IndexOf(current);
        // Prefer another living A-rank in the SAME zone first.
        var sameZone = _queue.FirstOrDefault(m => m != current && !m.Dead && m.TerritoryID == current.TerritoryID);
        if (sameZone != null) return sameZone;

        // Otherwise follow the queue order forward, wrapping around once.
        for (var i = 1; i < _queue.Count; i++)
        {
            var candidate = _queue[(idx + i + _queue.Count) % _queue.Count];
            if (!candidate.Dead && candidate != current)
                return candidate;
        }
        return null;
    }

    private (HuntTrainMob Mob, IBattleNpc Live)? FindPulledAlternativeInZone()
    {
        var territory = _clientState.TerritoryType;
        foreach (var mob in _queue)
        {
            if (mob.Dead || mob.TerritoryID != territory || mob == _current) continue;
            var live = FindLiveMob(mob);
            if (live != null && !live.IsDead && live.CurrentHp > 0 && CalcHpPercent(live) < PullThresholdPercent)
                return (mob, live);
        }
        return null;
    }

    private IBattleNpc? FindLiveMob(HuntTrainMob target)
    {
        foreach (var obj in _objectTable)
        {
            if (obj is IBattleNpc npc && npc.IsValid() && npc.NameId == target.MobID)
                return npc;
        }
        return null;
    }

    private Vector2 ToMapCoord(IBattleNpc npc)
    {
        var scale = _huntManager.GetMapZoneScale(_clientState.TerritoryType);
        return new Vector2(
            MapHelpers.ConvertToMapCoordinate(npc.Position.X, scale),
            MapHelpers.ConvertToMapCoordinate(npc.Position.Z, scale));
    }

    private HuntTrainMob CloneWithCoord(HuntTrainMob src, Vector2 coord) =>
        new(src.Name, src.MobID, src.TerritoryID, src.MapID, src.Instance, src.MapName, coord, DateTime.UtcNow,
            worldId: src.WorldID, worldName: src.WorldName, dataCenterName: src.DataCenterName);

    private static double CalcHpPercent(IBattleNpc npc) =>
        npc.MaxHp > 0 ? Math.Clamp(npc.CurrentHp * 100.0 / npc.MaxHp, 0.0, 100.0) : 100.0;

    private static string FormatHp(double hp) => $"{Math.Round(hp, 1):0.#}%";

    private static string BuildShoutMobTemplate(double hp) =>
        $"/sh 当前狩猎怪【<名字>】,剩余血量【{FormatHp(hp)}】,当前怪物坐标【<flag>】";

    private static string BuildAnnounceTemplate(HuntTrainMob mob, bool isCrossZone) =>
        isCrossZone
            ? $"/sh 下一站前往【{mob.MapName}】<名字><flag>"
            : $"/sh 当前狩猎怪【<名字>】,当前怪物坐标【<flag>】";

    private static string BuildNextPreviewTemplate(HuntTrainMob mob, bool isCrossZone) =>
        isCrossZone
            ? $"/sh 本图即将结束，下一站前往【{mob.MapName}】<名字><flag>"
            : $"/sh 本图下一只【<名字>】,坐标【<flag>】";

    private void EnqueueShout(HuntTrainMob mob, string template)
    {
        if (!_macros.Busy)
        {
            _macros.SendTemplate(template, mob, "A");
            _pendingShout = null;
        }
        else
        {
            _pendingShout = (mob, template);
        }
    }

    private void FlushPendingShout()
    {
        if (_pendingShout is not { } pending || _macros.Busy) return;
        _pendingShout = null;
        _macros.SendTemplate(pending.Template, pending.Mob, "A");
    }
}
