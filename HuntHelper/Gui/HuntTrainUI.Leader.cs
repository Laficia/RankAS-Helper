using Dalamud.Bindings.ImGui;
using HuntHelper.Gui.Native;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;

namespace HuntHelper.Gui;

public partial class HuntTrainUI
{
    private readonly STrainLeader? _leader;
    private readonly TrainToolWindow _leaderClock = new("S", "开怪时间", "HHSPullTime", 24);
    private string _editingStation = "", _timeDraft = "";
    private bool _focusLeaderTime, _localTimeDraft, _countdownDraft;

    internal void AcceptPublicEt(int minute, uint world, uint territory, uint instance)
    {
        if (_leader is not { Enabled: true } || _leaderClock.IsOpen) return;
        _leader.TryApplyPublicEt(minute, world, territory, instance, DateTimeOffset.UtcNow);
    }

    private TrainLeaderView? GetLeaderView() =>
        _leader?.View(DateTimeOffset.UtcNow, _macros is { Busy: false });

    private bool IsLeaderCurrent(HuntTrainMob mob) => _leader is { Enabled: true } && _leader.Current == mob;
    private string TriggerLabel(HuntTrainMob mob) => _isS ? mob.TriggerLabel : "";
    internal Action<HuntTrainMob>? EditTrigger { private get; set; }
    internal Func<HuntTrainMob, (bool CanThank, string Preview)>? LeaderThanksState
    {
        set { if (_leader != null) _leader.ThanksState = value; }
    }
    internal Func<HuntTrainMob, Func<bool>, string>? ThankLeader { private get; set; }

    internal Action<HuntTrainMob, Func<bool>>? ChooseThanks { private get; set; }

    private void OpenTriggerThanks(HuntTrainMob mob)
    {
        if (!_isS || ChooseThanks == null || mob.TriggerLabel.Length == 0) return;
        var index = _mobList.IndexOf(mob);
        if (index < 0 || !VisibleIndices.Contains(index)) return;
        _selectedIndex = index;
        ChooseThanks(mob, () => _huntTrainWindowVisible && ReferenceEquals(SelectedMacroMob, mob));
    }

    private void OpenTriggerEditor(HuntTrainMob mob)
    {
        if (!_isS || EditTrigger == null) return;
        var index = _mobList.IndexOf(mob);
        if (index < 0 || !VisibleIndices.Contains(index)) return;
        _selectedIndex = index;
        EditTrigger(mob);
    }

    private bool ReorderSAll(IReadOnlyList<HuntTrainMob> visible, IReadOnlyList<HuntTrainMob> reordered) =>
        _isS && AllWorldsSelected && _trainManager.ReorderSAll(_settings.HuntTrainWorldTabOrder, visible, reordered);

    private void FollowLeader()
    {
        SelectAllWorlds();
        if (_leader?.Current is not { } current) return;
        var index = _mobList.IndexOf(current);
        if (index >= 0) _selectedIndex = index;
    }

    private void DispatchLeader(NativeTrainRequest request, bool bypassVisibilityCheck = false)
    {
        if (_leader == null || (!bypassVisibilityCheck && !_huntTrainWindowVisible)) return;
        var now = DateTimeOffset.UtcNow;
        if (request.Action == NativeTrainAction.LeaderToggle)
        {
            _settings.STrainLeaderEnabled = !_settings.STrainLeaderEnabled;
            _config.Save();
            _leader.Notify("", now);
            if (_leader.Enabled)
            {
                _leader.Refresh();
                FollowLeader();
            }
            return;
        }
        if (!_leader.Matches(request.Key))
        {
            _leader.Notify("车序已变更，请重新选择操作", now);
            return;
        }

        switch (request.Action)
        {
            case NativeTrainAction.LeaderTime when _leader.Current != null:
                _leaderClock.Toggle();
                _editingStation = request.Key;
                _timeDraft = _leader.Input;
                _localTimeDraft = _leader.LocalInput;
                _countdownDraft = _leader.CountdownInput;
                _focusLeaderTime = true;
                break;
            case NativeTrainAction.LeaderCopy:
                _leader.CopyRoute(CopyExportCode, now);
                break;
            case NativeTrainAction.LeaderThank:
                if (ThankLeader == null || _leader.Current is not { } station || station.TriggerLabel == "") break;
                if (_macros == null || _macros.Busy) { _leader.Notify("请等待当前宏结束", now); break; }
                var contributor = station.TriggerLabel;
                var status = ThankLeader(station, () => _leader.Matches(request.Key) && _leader.Current == station &&
                    contributor == station.TriggerLabel);
                _leader.Notify(_macros.Busy ? "" : status, now);
                break;
            case NativeTrainAction.LeaderNext:
                if (_macros == null || _macros.Busy) { _leader.Notify("请等待当前宏结束", now); break; }
                if (_leader.Next is not { } next) { _leader.Notify("没有下一站", now); break; }
                _macros.SendNextS(_leader, request.Key, next);
                _leader.Notify(_macros.Busy ? "" : _macros.Status, now);
                break;
            case NativeTrainAction.LeaderCoords when _leader.Current is { Dead: false } currentStop:
                if (_macros == null || _macros.Busy) { _leader.Notify("请等待当前宏结束", now); break; }
                _macros.SendCurrentS(_leader, request.Key, currentStop);
                _leader.Notify(_macros.Busy ? "" : _macros.Status, now);
                break;
            case NativeTrainAction.LeaderCall when _leader.Current is { Dead: false } stop:
                if (_macros == null || _macros.Busy) { _leader.Notify("请等待当前宏结束", now); break; }
                var shout = _leader.CurrentShout();
                _macros.SendTemplate(shout, stop, "S",
                    () => _leader.Matches(request.Key) && _leader.Current == stop && !stop.Dead && _leader.CurrentShout() == shout);
                _leader.Notify(_macros.Busy ? "" : _macros.Status, now);
                break;
            case NativeTrainAction.LeaderReport:
                if (_macros == null || _macros.Busy) { _leader.Notify("请等待当前宏结束", now); break; }
                var text = _leader.Announcement(request.Key);
                if (text == null) { _leader.Notify("请核对当前站的服务器和怪物信息", now); break; }
                _macros.SendTemplate(text, _leader.Current, "S", () =>
                {
                    if (_leader.Announcement(request.Key) != text)
                        throw new InvalidOperationException("当前站或开怪时间已变更，已取消报时");
                    return true;
                });
                _leader.Notify(_macros.Busy ? "" : _macros.Status, now);
                break;
            case NativeTrainAction.LeaderAdvance:
                if (_leader.Advance(request.Key, now)) FollowLeader();
                break;
            case NativeTrainAction.LeaderUndo:
                if (_leader.Undo(request.Key, now)) FollowLeader();
                break;
        }
    }

    private void DrawLeaderClock()
    {
        if (!_leaderClock.IsOpen) return;
        if ((!_huntTrainWindowVisible && !_settings.ShowQuickBar) || _leader == null || !_leader.Matches(_editingStation))
        {
            _leaderClock.Toggle();
            return;
        }
        _leaderClock.Draw(DrawLeaderTimeInput);
    }

    private void DrawLeaderTimeInput()
    {
        if (_leader?.Current == null) return;
        var now = DateTimeOffset.UtcNow;
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(_leader.View(now, _macros is { Busy: false }).Current);
        ImGui.PopTextWrapPos();
        CompactTrainLeader.DrawTimeMode(ref _localTimeDraft, ref _countdownDraft);
        ImGui.SetNextItemWidth(-1);
        if (_focusLeaderTime) { ImGui.SetKeyboardFocusHere(); _focusLeaderTime = false; }
        ImGui.InputTextWithHint("##PullTime", _localTimeDraft ? "本地时间，如 18:00、1800" : "艾欧泽亚时间，如 18:00、1800", ref _timeDraft, 32);
        bool enter = ImGui.IsItemDeactivated() && (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter));
        var valid = EorzeaChatTime.TryParseInput(_timeDraft, out int minute, _localTimeDraft);
        ImGui.TextUnformatted(_timeDraft.Length == 0 ? "开怪时间未定" :
            !valid ? "请输入有效时间（00:00～23:59）" :
            _localTimeDraft ? STrainLeader.PreviewLocal(minute, now, _countdownDraft) :
            EorzeaChatTime.FormatInput(_timeDraft, now, TimeZoneInfo.Local));
        ImGui.BeginDisabled(!valid);
        bool save = ImGui.Button("确定") || enter;
        ImGui.EndDisabled();
        ImGui.SameLine();
        bool clear = ImGui.Button("未定");
        ImGui.SameLine();
        bool cancel = ImGui.Button("取消");
        if ((save && valid) || clear)
        {
            if (!_leader.SetTime(_editingStation, clear ? null : minute, now, _localTimeDraft, _countdownDraft))
                _leader.Notify("当前站已变更，未修改时间", now);
            cancel = true;
        }
        if (cancel && _leaderClock.IsOpen) _leaderClock.Toggle();
    }
}
