using Dalamud.Bindings.ImGui;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace HuntHelper.Gui;

public sealed partial class HuntPointMacroUI
{
    private readonly TrainToolWindow _thanksWindow = new("填写触发人###HHSTriggerThanks", 30);
    private readonly HuntPointMacroSettings _settings;
    private HuntFinderWorldCatalog _thanksCatalog = HuntFinderWorldCatalog.Empty;
    private string _thanksStatus = "";
    internal Func<HuntFinderWorldCatalog>? ThanksWorlds { get; set; }

    internal Func<HuntTrainMob, IReadOnlyList<HuntTrigger>, bool>? SaveTrigger { get; set; }
    internal Func<(string Name, uint WorldId, string WorldName)?>? TargetPlayer { get; set; }
    internal Func<string, Func<bool>, string>? SendBoundThanks { get; set; }

    private sealed record LeaderThanksPreview(HuntTrainMob Mob, IReadOnlyList<HuntTrigger> People,
        string Template, string Command, string Error)
    {
        internal bool Matches(HuntTrainMob? selected, string template) =>
            ReferenceEquals(Mob, selected) && Mob.MatchesTriggers(People) && Template == template;
    }

    private LeaderThanksPreview? _leaderPreview;
    private HuntTrainMob? _editingTrigger;
    private IReadOnlyList<HuntTrigger> _beforeEdit = [];
    private readonly List<HuntTrigger> _triggerDrafts = [];
    private int _focusTriggerRow = -1;
    private bool _clearedRoster;
    private string _draftError = "";
    private int _editSession;
    private bool _hasThanksCatalog;

    private void RefreshThanksCatalog()
    {
        _thanksCatalog = ThanksWorlds?.Invoke() ?? HuntFinderWorldCatalog.Empty;
        _hasThanksCatalog = true;
        _leaderPreview = null;
    }

    internal void OpenTriggerEditor(HuntTrainMob mob)
    {
        if (SaveTrigger == null || !ReferenceEquals(_selectedSMob?.Invoke(), mob)) return;
        CloseThanksChoices();
        if (_thanksWindow.IsOpen) CloseThanks();
        RefreshThanksCatalog();
        _editingTrigger = mob;
        _beforeEdit = mob.GetTriggers();
        _triggerDrafts.Clear();
        _thanksStatus = "";
        _clearedRoster = false;
        foreach (var person in _beforeEdit)
            _triggerDrafts.Add(WithCheckedWorld(person));
        if (_triggerDrafts.Count == 0)
        {
            _triggerDrafts.Add(EmptyTrigger(mob));
            FillTriggerFromTarget(0, silent: true);
        }
        _focusTriggerRow = 0;
        _draftError = ValidateTriggerDrafts();
        _editSession++;
        _thanksWindow.Toggle();
    }

    private void CloseThanks()
    {
        if (_thanksWindow.IsOpen) _thanksWindow.Toggle();
        _editingTrigger = null;
        _beforeEdit = [];
        _triggerDrafts.Clear();
        _focusTriggerRow = -1;
        _clearedRoster = false;
    }

    private bool EditingCurrentTrigger(HuntTrainMob mob) =>
        SaveTrigger != null && ReferenceEquals(mob, _selectedSMob?.Invoke()) && mob.MatchesTriggers(_beforeEdit);

    private void DrawThanksWindow()
    {
        if (!_thanksWindow.IsOpen) return;
        if (_editingTrigger is not { } mob || !EditingCurrentTrigger(mob))
        {
            CloseThanks();
            return;
        }
        _thanksWindow.Draw(DrawThanksContents);
        if (!_thanksWindow.IsOpen) CloseThanks();
    }

    private static string Station(HuntTrainMob mob) =>
        $"{mob.WorldName} · {mob.Name}" + (string.IsNullOrWhiteSpace(mob.MapName) ? "" : $" · {mob.MapName}") +
        (mob.Instance == 0 ? "" : $" {mob.Instance}线");

    private LeaderThanksPreview BuildLeaderPreview(HuntTrainMob mob)
    {
        if (!_hasThanksCatalog) RefreshThanksCatalog();
        var template = _settings.TriggerThanksTemplate;
        var people = mob.GetTriggers();
        string command = "", error = "";
        if (people.Count == 0) error = "该记录尚未填写触发人";
        else if (people.Count > 1)
            HuntTriggerThanks.TryRenderStandard(template, people, _thanksCatalog, out command, out error);
        else
        {
            var binding = people[0];
            if (_thanksCatalog.Find(binding.WorldId)?.WorldName != binding.WorldName)
                error = "触发人服务器信息有变，请重新选择。";
            else HuntTriggerThanks.TryRender(template, binding.Name, _thanksCatalog, binding.WorldId, out command, out error);
        }
        return new(mob, people, template, command, error);
    }

    // Never use the function window's selection or draft as the current station.
    internal (bool CanThank, string Preview) LeaderThanksState(HuntTrainMob mob)
    {
        if (ReferenceEquals(mob, _editingTrigger)) return (false, "请先保存或取消触发人编辑。");
        if (_leaderPreview?.Matches(mob, _settings.TriggerThanksTemplate) != true)
            _leaderPreview = BuildLeaderPreview(mob);
        if (_leaderPreview.People.Count > 1 && _thanksWindow.IsOpen)
            return (false, "请先关闭触发人窗口。");
        if (_leaderPreview.Command.Length == 0 && _leaderPreview.People.Count <= 1) return (false, _leaderPreview.Error);
        if (SendBoundThanks == null) return (false, "发送接口尚未就绪。");
        return (!_busy(), _leaderPreview.Command.Length == 0 ? _leaderPreview.Error : _leaderPreview.Command);
    }

    internal string ThankLeader(HuntTrainMob mob, Func<bool> stillCurrent)
    {
        if (!stillCurrent()) return "当前站已变更，已取消感谢。";
        var state = LeaderThanksState(mob);
        if (!state.CanThank) return _busy() ? "请等待当前宏结束。" : state.Preview;
        return SubmitThanks(_leaderPreview!, () => stillCurrent() && !ReferenceEquals(mob, _editingTrigger));
    }

    private string SubmitThanks(LeaderThanksPreview panel, Func<bool> stillCurrent)
    {
        if (panel.People.Count > 1)
        {
            OpenThanksChoices(panel.Mob, stillCurrent);
            return "请选择感谢方式。";
        }
        var person = panel.People[0];
        bool Current() => stillCurrent() && panel.Matches(panel.Mob, _settings.TriggerThanksTemplate) &&
            _thanksCatalog.Find(person.WorldId)?.WorldName == person.WorldName;
        return SendBoundThanks!(panel.Command, Current);
    }

    private void FillTriggerFromTarget(int index, bool silent = false)
    {
        try
        {
            if (TargetPlayer?.Invoke() is not { } player)
            {
                if (!silent) _thanksStatus = "请先在游戏中选中一名玩家。";
                return;
            }
            if (!HuntTriggerThanks.TryValidateRecipient(player.Name, _thanksCatalog, player.WorldId,
                    out var worldName, out _) || worldName != player.WorldName)
            {
                if (!silent) _thanksStatus = "无法确认目标的角色名或原属服务器，请手动填写。";
                return;
            }
            SetTriggerDraft(index, new(player.Name.Trim(), player.WorldId, worldName));
        }
        catch (Exception) { if (!silent) _thanksStatus = "目标已失效，请重新选择玩家。"; }
    }

    // A reassigned world ID must not silently switch a saved player's home world.
    private HuntTrigger WithCheckedWorld(HuntTrigger person) =>
        _thanksCatalog.Find(person.WorldId)?.WorldName == person.WorldName
            ? person : new(person.Name, 0, "");

    private HuntTrigger EmptyTrigger(HuntTrainMob mob) => WithCheckedWorld(new("", mob.WorldID, mob.WorldName));

    private void SetTriggerDraft(int index, HuntTrigger person)
    {
        _triggerDrafts[index] = person;
        _clearedRoster = false;
        _thanksStatus = "";
        _draftError = ValidateTriggerDrafts();
    }

    private void ClearTriggerDrafts(HuntTrainMob mob)
    {
        _triggerDrafts.Clear();
        _triggerDrafts.Add(EmptyTrigger(mob));
        _focusTriggerRow = 0;
        _clearedRoster = _beforeEdit.Count > 0;
        _thanksStatus = _clearedRoster ? "已清空，保存后生效。" : "";
        _draftError = ValidateTriggerDrafts();
        _editSession++;
    }

    private string ValidateTriggerDrafts()
    {
        for (int i = 0; i < _triggerDrafts.Count; i++)
        {
            var person = _triggerDrafts[i];
            if (!HuntTriggerThanks.TryValidateRecipient(person.Name, _thanksCatalog, person.WorldId,
                    out var world, out var error) || world != person.WorldName)
            {
                if (error.Length == 0) error = "请重新选择原属服务器。";
                return _triggerDrafts.Count == 1 ? error : $"第 {i + 1} 位：{error}";
            }
            for (int j = 0; j < i; j++)
                if (_triggerDrafts[j].WorldId == person.WorldId &&
                    string.Equals(_triggerDrafts[j].Name.Trim(), person.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                    return $"第 {i + 1} 位与第 {j + 1} 位触发人重复。";
        }
        return "";
    }

    private void DrawThanksContents()
    {
        if (_editingTrigger is not { } mob) return;
        ImGui.PushID(_editSession);
        var font = ImGui.GetFontSize();
        var style = ImGui.GetStyle();
        var gap = style.ItemSpacing.X;
        var padding = style.FramePadding.X * 2;
        var available = ImGui.GetContentRegionAvail().X;
        var left = ImGui.GetCursorPosX();
        var right = left + available;
        const string add = "+ 添加";
        const string managePresets = "预填管理";
        var addWidth = ImGui.CalcTextSize(add).X + padding;
        var manageWidth = ImGui.CalcTextSize(managePresets).X + padding;
        var rightGroupWidth = addWidth + manageWidth + gap;
        ImGui.AlignTextToFramePadding();
        ImGui.PushTextWrapPos(Math.Max(left + font * 5, right - rightGroupWidth - gap));
        ImGui.TextUnformatted(Station(mob));
        ImGui.PopTextWrapPos();
        if (available > rightGroupWidth + gap + font * 5) ImGui.SameLine(right - rightGroupWidth);
        if (new TrainTheme(TrainButtonTone.Ghost).Button(managePresets))
            ToggleTriggerPresetsWindow();
        if (ImGui.IsItemHovered()) TextTooltip("打开预填触发管理模块：自定义常用触发顺序与管理历史记录。");
        ImGui.SameLine();
        ImGui.BeginDisabled(_draftError.Length > 0);
        if (new TrainTheme(TrainButtonTone.Row).Button(add))
        {
            _focusTriggerRow = _triggerDrafts.Count;
            _triggerDrafts.Add(EmptyTrigger(mob));
            _thanksStatus = "";
            _draftError = ValidateTriggerDrafts();
        }
        Remember("trigger-add");
        ImGui.EndDisabled();
        ImGui.Separator();

        var rowHeight = ImGui.GetFrameHeightWithSpacing();
        var maxRows = Math.Clamp((int)(ImGui.GetMainViewport().WorkSize.Y * .48f / rowHeight), 2, 6);
        var scroll = _triggerDrafts.Count > maxRows;
        var area = available - (scroll ? style.ScrollbarSize : 0);
        var removeWidth = ImGui.CalcTextSize("移除").X + padding;
        var worldWidth = MathF.Ceiling(font * 5 + padding + ImGui.GetFrameHeight());
        var target = area >= worldWidth + removeWidth + font * 12 + padding + 3 * gap ? "使用当前目标" : "目标";
        var targetWidth = ImGui.CalcTextSize(target).X + padding;
        var nameWidth = MathF.Floor(area - worldWidth - targetWidth - removeWidth - 3 * gap);
        var stacked = nameWidth < font * 5;
        if (stacked)
        {
            nameWidth = MathF.Max(1, area);
            worldWidth = MathF.Max(1, area - targetWidth - removeWidth - 2 * gap);
        }
        if (!stacked)
        {
            ImGui.TextDisabled("角色名");
            ImGui.SameLine(left + nameWidth + gap);
            ImGui.TextDisabled("原属服务器");
        }
        int remove = -1;
        bool enter = false;
        bool draw = !scroll || ImGui.BeginChild("##TriggerRows",
            new Vector2(0, maxRows * rowHeight * (stacked ? 2 : 1)), false, ImGuiWindowFlags.AlwaysVerticalScrollbar);
        if (draw)
        {
            for (var i = 0; i < _triggerDrafts.Count; i++)
            {
                ImGui.PushID(i);
                var person = _triggerDrafts[i];
                var name = person.Name;
                ImGui.SetNextItemWidth(nameWidth);
                bool focus = _focusTriggerRow == i;
                if (focus)
                {
                    ImGui.SetKeyboardFocusHere();
                    _focusTriggerRow = -1;
                }
                if (ImGui.InputTextWithHint("##TriggerName", "角色名（ID 服 / 服 ID）", ref name, 128))
                {
                    if (HuntTriggerThanks.TryParseNameAndWorld(name, _thanksCatalog, out var parsedName, out var parsedWid, out var parsedWorld))
                    {
                        SetTriggerDraft(i, new(parsedName, parsedWid, parsedWorld));
                        _thanksStatus = $"已识别：{parsedName}@{parsedWorld}";
                    }
                    else
                    {
                        SetTriggerDraft(i, person with { Name = name });
                    }
                }
                enter |= ImGui.IsItemDeactivated() && (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter));
                Remember("trigger-name:" + i);
                if (!stacked) ImGui.SameLine();
                DrawTriggerWorld(i, worldWidth);
                ImGui.SameLine();
                if (ImGui.Button(target, new Vector2(targetWidth, 0))) FillTriggerFromTarget(i);
                Remember("trigger-target:" + i);
                if (ImGui.IsItemHovered()) TextTooltip("将当前目标的角色名和原属服务器填到这一行。");
                ImGui.SameLine();
                ImGui.BeginDisabled(_triggerDrafts.Count == 1 && person.Name.Length == 0 && (_beforeEdit.Count == 0 || _clearedRoster));
                if (ImGui.Button("移除", new Vector2(removeWidth, 0))) remove = i;
                Remember("trigger-remove:" + i);
                if (scroll && focus) ImGui.SetScrollHereY(i == 0 ? 0 : 1);
                ImGui.EndDisabled();
                ImGui.PopID();
            }
        }
        if (scroll) ImGui.EndChild();
        if (remove >= 0)
        {
            if (_triggerDrafts.Count == 1) ClearTriggerDrafts(mob);
            else
            {
                _triggerDrafts.RemoveAt(remove);
                _thanksStatus = "";
                _draftError = ValidateTriggerDrafts();
                // A different player now occupies the old row index. Retire its input state.
                _editSession++;
            }
        }
        DrawQuickPickStripInThanks(MathF.Max(0.85f, font / 14f));
        ImGui.Separator();
        DrawBoundEditor(mob, enter);
        ImGui.PopID();
        if (!_thanksWindow.IsOpen) return;
        if (_thanksStatus.Length > 0) MutedWrapped(_thanksStatus);
        else if (_draftError.Length > 0 && !_clearedRoster && (_triggerDrafts.Count > 1 || _triggerDrafts[0].Name.Length > 0))
            MutedWrapped(_draftError);
    }

    private void DrawTriggerWorld(int index, float width)
    {
        var person = _triggerDrafts[index];
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##TriggerWorld", person.WorldId == 0 ? "选择服务器" : person.WorldName, ImGuiComboFlags.HeightLarge))
        {
            foreach (var group in _thanksCatalog.DataCenters)
            {
                var choices = _thanksCatalog.VisibleWorlds(group);
                if (choices.Count == 0) continue;
                ImGui.Separator();
                ImGui.TextDisabled(group);
                foreach (var choice in choices)
                {
                    bool selected = person.WorldId == choice.WorldID;
                    if (ImGui.Selectable(choice.WorldName, selected))
                        SetTriggerDraft(index, new(person.Name, choice.WorldID, choice.WorldName));
                    Remember("thanks-world:" + choice.WorldID);
                    if (selected) ImGui.SetItemDefaultFocus();
                }
            }
            ImGui.EndCombo();
        }
        Remember("trigger-world:" + index);
    }

    private void DrawBoundEditor(HuntTrainMob mob, bool enter)
    {
        var style = ImGui.GetStyle();
        var gap = style.ItemSpacing.X;
        var right = ImGui.GetWindowContentRegionMax().X;
        var width = MathF.Max(ImGui.CalcTextSize("保存").X + style.FramePadding.X * 2, ImGui.GetFontSize() * 3.5f);
        var valid = _clearedRoster || _draftError.Length == 0;
        ImGui.BeginDisabled(_clearedRoster || _triggerDrafts.Count == 1 && _triggerDrafts[0].Name.Length == 0 && _beforeEdit.Count == 0);
        var clear = ImGui.Button("清空名单");
        Remember("trigger-clear");
        ImGui.EndDisabled();
        var x = right - width * 2 - gap;
        if (x >= ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + gap) ImGui.SameLine(x);
        var cancel = ImGui.Button("取消", new Vector2(width, 0));
        Remember("trigger-cancel");
        ImGui.SameLine();
        ImGui.BeginDisabled(!valid);
        bool save = new TrainTheme(TrainButtonTone.Accent).Button("保存", new Vector2(width, 0)) || enter;
        Remember("trigger-save");
        ImGui.EndDisabled();
        if (cancel || ImGui.IsKeyPressed(ImGuiKey.Escape)) CloseThanks();
        else if (clear) ClearTriggerDrafts(mob);
        else if (valid && save)
            CommitTrigger(mob, _clearedRoster ? [] : _triggerDrafts.ConvertAll(p => p with { Name = p.Name.Trim() }).ToArray());
    }

    private void CommitTrigger(HuntTrainMob mob, HuntTrigger[] recipients)
    {
        if (!EditingCurrentTrigger(mob)) { CloseThanks(); return; }
        int session = _editSession;
        try
        {
            if (!SaveTrigger!(mob, recipients) || !mob.MatchesTriggers(recipients))
            {
                _thanksStatus = "触发人未保存，请核对记录后重试。";
                return;
            }
        }
        catch (Exception ex) { _thanksStatus = $"保存失败：{ex.Message}"; return; }
        if (recipients.Length > 0 && _settings.RecordTriggerHistory(recipients))
        {
            try { _save(); } catch { }
        }
        _leaderPreview = null;
        if (session == _editSession) CloseThanks();
    }
}
