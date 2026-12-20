using Dalamud.Bindings.ImGui;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace HuntHelper.Gui;

public sealed partial class HuntPointMacroUI
{
    private readonly TrainToolWindow _presetWindow = new("预填触发管理###HHSTriggerPresets", 38);
    private readonly HuntRowDragGesture<HuntTrigger> _presetDrag = new();
    private string _presetNewName = "";
    private uint _presetNewWorldId;
    private string _presetNewWorldName = "";
    private string _presetHistoryFilter = "";
    private string _presetStatus = "";
    private bool _quickPickShowHistory;

    internal void ToggleTriggerPresetsWindow()
    {
        if (!_hasThanksCatalog) RefreshThanksCatalog();
        if (_presetNewWorldId == 0)
        {
            var cur = _currentWorld?.Invoke() ?? 0;
            if (cur != 0 && _thanksCatalog.Find(cur) is { } cw)
            {
                _presetNewWorldId = cw.WorldID;
                _presetNewWorldName = cw.WorldName;
            }
        }
        _presetStatus = "";
        _presetWindow.Toggle();
    }

    internal void OpenTriggerPresetsWindow()
    {
        if (!_presetWindow.IsOpen) ToggleTriggerPresetsWindow();
    }

    private void DrawTriggerPresetsWindow()
    {
        if (!_presetWindow.IsOpen) return;
        _presetWindow.Draw(DrawTriggerPresetsContents);
    }

    private void DrawTriggerPresetsContents()
    {
        if (!_hasThanksCatalog) RefreshThanksCatalog();
        var scale = MathF.Max(0.85f, ImGui.GetFontSize() / 14f);
        var style = ImGui.GetStyle();
        var pad2 = style.FramePadding.X * 2f;

        _settings.TriggerPresets ??= new();
        _settings.TriggerHistory ??= new();

        var isLight = TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface;
        var cardBg = isLight
            ? new Vector4(0.95f, 0.96f, 0.98f, 0.92f)
            : TrainTheme.Color(ImGuiCol.ChildBg) with { W = MathF.Max(TrainTheme.Color(ImGuiCol.ChildBg).W, 0.52f) };
        var cardBorder = isLight
            ? new Vector4(0.62f, 0.64f, 0.68f, 0.65f)
            : TrainTheme.Color(ImGuiCol.Border) with { W = MathF.Max(TrainTheme.Color(ImGuiCol.Border).W, 0.38f) };

        // ── Top Card: Quick Add New Preset ──
        ImGui.PushStyleColor(ImGuiCol.ChildBg, cardBg);
        ImGui.PushStyleColor(ImGuiCol.Border, cardBorder);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(9f, 7f) * scale);
        var addCardH = MathF.Max(62f * scale, ImGui.GetFrameHeight() * 2f + 22f * scale);
        if (ImGui.BeginChild("##PresetAddCard", new Vector2(-1, addCardH), true, ImGuiWindowFlags.NoScrollbar))
        {
            DrawPresetBadge("预填触发", TrainTheme.Color(ImGuiCol.Button), Vector4.One, scale);
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("提前维护常用触发人，并按自定义顺序排列");

            var curS = _selectedSMob?.Invoke();
            if (curS != null)
            {
                var curTxt = $"当前站：{curS.WorldName} · {curS.Name}";
                var cw = ImGui.CalcTextSize(curTxt).X;
                var avail = ImGui.GetContentRegionAvail().X;
                if (avail > cw + 12f * scale)
                {
                    ImGui.SameLine(0, 8f * scale);
                    var rem = ImGui.GetContentRegionAvail().X;
                    if (rem > cw) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + rem - cw);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextDisabled(curTxt);
                }
            }

            var availW = ImGui.GetContentRegionAvail().X;
            var worldW = MathF.Max(92f * scale, ImGui.GetFontSize() * 5.8f);
            var targetW = ImGui.CalcTextSize("当前目标").X + pad2 + 4f * scale;
            var addW = ImGui.CalcTextSize("+ 加入预填").X + pad2 + 6f * scale;
            var nameW = MathF.Max(96f * scale, availW - worldW - targetW - addW - 18f * scale);

            ImGui.SetNextItemWidth(nameW);
            if (ImGui.InputTextWithHint("##PresetNewName", "角色名（ID 服 / 服 ID）", ref _presetNewName, 128,
                ImGuiInputTextFlags.None))
            {
                if (HuntTriggerThanks.TryParseNameAndWorld(_presetNewName, _thanksCatalog, out var pn, out var pwid, out var pwn))
                {
                    _presetNewName = pn;
                    _presetNewWorldId = pwid;
                    _presetNewWorldName = pwn;
                    _presetStatus = $"已识别：{pn}@{pwn}";
                }
            }
            var enterAdd = ImGui.IsItemDeactivatedAfterEdit() &&
                (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter));

            ImGui.SameLine(0, 6f * scale);
            ImGui.SetNextItemWidth(worldW);
            if (ImGui.BeginCombo("##PresetNewWorld", _presetNewWorldId == 0 ? "原属服" : _presetNewWorldName, ImGuiComboFlags.HeightLarge))
            {
                foreach (var dc in _thanksCatalog.DataCenters)
                {
                    var choices = _thanksCatalog.VisibleWorlds(dc);
                    if (choices.Count == 0) continue;
                    ImGui.Separator();
                    ImGui.TextDisabled(dc);
                    foreach (var w in choices)
                    {
                        var sel = _presetNewWorldId == w.WorldID;
                        if (ImGui.Selectable(w.WorldName, sel))
                        {
                            _presetNewWorldId = w.WorldID;
                            _presetNewWorldName = w.WorldName;
                        }
                        if (sel) ImGui.SetItemDefaultFocus();
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.SameLine(0, 6f * scale);
            if (ImGui.Button("当前目标", new Vector2(targetW, 0)))
            {
                if (TargetPlayer?.Invoke() is { } tp &&
                    HuntTriggerThanks.TryValidateRecipient(tp.Name, _thanksCatalog, tp.WorldId, out var wn, out _) &&
                    wn == tp.WorldName)
                {
                    _presetNewName = tp.Name.Trim();
                    _presetNewWorldId = tp.WorldId;
                    _presetNewWorldName = wn;
                    _presetStatus = $"已读取当前目标：{_presetNewName}@{_presetNewWorldName}";
                }
                else
                {
                    _presetStatus = "请先在游戏中选中一名有效玩家作为目标。";
                }
            }
            if (ImGui.IsItemHovered()) TextTooltip("自动填充当前选中玩家的角色名和原属服务器。");

            ImGui.SameLine(0, 6f * scale);
            if (new TrainTheme(TrainButtonTone.Accent).Button("+ 加入预填", new Vector2(addW, 0)) || enterAdd)
                TryAddNewTriggerPreset();
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);

        ImGui.Spacing();

        // ── Section 1: Custom-ordered Trigger Presets (draggable + up/down) ──
        var presets = _settings.TriggerPresets;
        TrainTheme.DrawSectionHeader($"自定义顺序 · 预填触发名单 ({presets.Count})", scale,
            presets.Count > 1 ? "长按行拖动或点 ↑/↓ 调整顺序" : "在「填写触发人」中将按此顺序展示");

        var presetListH = Math.Clamp(MathF.Max(1, presets.Count) * (ImGui.GetFrameHeight() + 6f * scale) + 16f * scale,
            72f * scale, 188f * scale);

        ImGui.PushStyleColor(ImGuiCol.ChildBg, cardBg);
        ImGui.PushStyleColor(ImGuiCol.Border, cardBorder);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 6f) * scale);
        if (ImGui.BeginChild("##PresetOrderList", new Vector2(-1, presetListH), true))
        {
            if (presets.Count == 0)
            {
                ImGui.TextDisabled("暂无预填触发人。可在上方输入添加，或直接从下方「历史记录」一键存入。");
            }
            else
            {
                _presetDrag.Begin("presets", presets);
                int moveFrom = -1, moveTo = -1, removeIdx = -1;
                var canApply = CanQuickApplyToTarget();
                var applyLabel = _thanksWindow.IsOpen && _editingTrigger != null ? "填入" : "填入当前S";
                var upW = ImGui.CalcTextSize("↑").X + pad2;
                var downW = ImGui.CalcTextSize("↓").X + pad2;
                var rmW = ImGui.CalcTextSize("移除").X + pad2;
                var appW = canApply ? ImGui.CalcTextSize(applyLabel).X + pad2 + 4f * scale : 0f;
                var rightW = appW + upW + downW + rmW + 14f * scale;

                for (int i = 0; i < presets.Count; i++)
                {
                    var p = presets[i];
                    if (p == null) continue;
                    ImGui.PushID($"PresetRow_{i}");

                    var dc = _thanksCatalog.CurrentGroup(p.WorldId);
                    if (dc.Length > 0)
                    {
                        DrawPresetBadge(PresetDcShortBadge(dc), PresetDcColor(dc), Vector4.One, scale);
                        ImGui.SameLine(0, 5f * scale);
                    }

                    var textAvail = MathF.Max(80f * scale, ImGui.GetContentRegionAvail().X - rightW - 6f * scale);
                    ImGui.AlignTextToFramePadding();
                    _presetDrag.Selectable(p, $"{i + 1}. {p.Label}", false, textAvail);

                    ImGui.SameLine(0, 6f * scale);
                    var remX = ImGui.GetContentRegionAvail().X;
                    if (remX > rightW) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + remX - rightW);

                    if (canApply)
                    {
                        if (ImGui.SmallButton(applyLabel))
                            ApplyQuickTriggerFromPresets(p);
                        ImGui.SameLine(0, 4f * scale);
                    }

                    ImGui.BeginDisabled(i == 0);
                    if (ImGui.SmallButton("↑")) { moveFrom = i; moveTo = i - 1; }
                    ImGui.EndDisabled();

                    ImGui.SameLine(0, 3f * scale);
                    ImGui.BeginDisabled(i == presets.Count - 1);
                    if (ImGui.SmallButton("↓")) { moveFrom = i; moveTo = i + 1; }
                    ImGui.EndDisabled();

                    ImGui.SameLine(0, 4f * scale);
                    if (ImGui.SmallButton("移除")) removeIdx = i;

                    ImGui.PopID();
                }

                if (_presetDrag.FinishDrop(scale) is { } drop)
                {
                    var from = presets.IndexOf(drop.Source);
                    var to = presets.IndexOf(drop.Target);
                    if (from >= 0 && to >= 0)
                    {
                        if (drop.After) to++;
                        if (from < to) to--;
                        moveFrom = from;
                        moveTo = Math.Clamp(to, 0, presets.Count - 1);
                    }
                }

                if (removeIdx >= 0 && _settings.RemoveTriggerPreset(removeIdx))
                {
                    _save();
                    _presetStatus = "已移出预填触发名单。";
                }
                else if (moveFrom >= 0 && moveTo >= 0 && _settings.MoveTriggerPreset(moveFrom, moveTo))
                {
                    _save();
                    _presetStatus = "已保存自定义触发人顺序。";
                }
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);

        ImGui.Spacing();

        // ── Section 2: Saved Trigger History ──
        var history = _settings.TriggerHistory;
        TrainTheme.DrawSectionHeader($"触发人历史记录 ({history.Count})", scale, "保存过触发人后自动收录");

        var clearW = ImGui.CalcTextSize("清空历史").X + pad2 + 4f * scale;
        var filterW = MathF.Max(120f * scale, ImGui.GetContentRegionAvail().X - clearW - 8f * scale);
        ImGui.SetNextItemWidth(filterW);
        ImGui.InputTextWithHint("##PresetHistFilter", "筛选历史触发人（角色名 / 服务器）", ref _presetHistoryFilter, 64);
        ImGui.SameLine(0, 6f * scale);
        ImGui.BeginDisabled(history.Count == 0);
        if (new TrainTheme(TrainButtonTone.Ghost).WithHover(TrainTheme.Danger).Button("清空历史", new Vector2(clearW, 0)))
        {
            if (_settings.ClearTriggerHistory())
            {
                _save();
                _presetStatus = "已清空触发人历史记录。";
            }
        }
        ImGui.EndDisabled();

        var histH = MathF.Max(90f * scale, ImGui.GetContentRegionAvail().Y - (_presetStatus.Length > 0 ? 24f * scale : 4f * scale));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, cardBg);
        ImGui.PushStyleColor(ImGuiCol.Border, cardBorder);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 6f) * scale);
        if (ImGui.BeginChild("##PresetHistoryList", new Vector2(-1, histH), true))
        {
            var kw = _presetHistoryFilter.Trim();
            int shown = 0;
            int delHistIdx = -1;
            var canApply = CanQuickApplyToTarget();
            var applyLabel = _thanksWindow.IsOpen && _editingTrigger != null ? "填入" : "填入当前S";

            for (int i = 0; i < history.Count; i++)
            {
                var h = history[i];
                if (h == null) continue;
                if (kw.Length > 0 &&
                    !h.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) &&
                    !h.WorldName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    continue;

                shown++;
                ImGui.PushID($"HistRow_{i}");

                var dc = _thanksCatalog.CurrentGroup(h.WorldId);
                if (dc.Length > 0)
                {
                    DrawPresetBadge(PresetDcShortBadge(dc), PresetDcColor(dc), Vector4.One, scale);
                    ImGui.SameLine(0, 5f * scale);
                }
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(h.Label);

                var inPreset = presets.Any(x => x != null && HuntPointMacroSettings.SameTrigger(x, h));
                var pinTxt = inPreset ? "已预填" : "+ 存入预填";
                var pinW = ImGui.CalcTextSize(pinTxt).X + pad2;
                var appW = canApply ? ImGui.CalcTextSize(applyLabel).X + pad2 + 4f * scale : 0f;
                var delW = ImGui.CalcTextSize("删").X + pad2;
                var rW = appW + pinW + delW + 10f * scale;

                ImGui.SameLine(0, 6f * scale);
                var avail = ImGui.GetContentRegionAvail().X;
                if (avail > rW) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - rW);

                if (canApply)
                {
                    if (ImGui.SmallButton(applyLabel))
                        ApplyQuickTriggerFromPresets(h);
                    ImGui.SameLine(0, 4f * scale);
                }

                ImGui.BeginDisabled(inPreset);
                if (ImGui.SmallButton(pinTxt))
                {
                    if (_settings.AddTriggerPreset(h))
                    {
                        _save();
                        _presetStatus = $"已存入预填名单：{h.Label}";
                    }
                }
                ImGui.EndDisabled();

                ImGui.SameLine(0, 4f * scale);
                if (ImGui.SmallButton("删")) delHistIdx = i;

                ImGui.PopID();
            }

            if (delHistIdx >= 0 && _settings.RemoveTriggerHistory(delHistIdx))
            {
                _save();
                _presetStatus = "已删除该条历史记录。";
            }

            if (shown == 0)
            {
                ImGui.TextDisabled(history.Count == 0
                    ? "尚无历史记录。每次在「填写触发人」点击保存后，写过的触发人会自动保存在这里。"
                    : "没有匹配该关键字的历史触发人。");
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);

        if (_presetStatus.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(TrainTheme.Success, _presetStatus);
        }
    }

    private void TryAddNewTriggerPreset()
    {
        if (HuntTriggerThanks.TryParseNameAndWorld(_presetNewName, _thanksCatalog, out var pn, out var pwid, out var pwn))
        {
            _presetNewName = pn;
            _presetNewWorldId = pwid;
            _presetNewWorldName = pwn;
        }
        if (!HuntTriggerThanks.TryValidateRecipient(_presetNewName, _thanksCatalog, _presetNewWorldId, out var world, out var err) ||
            world != _presetNewWorldName)
        {
            _presetStatus = err.Length > 0 ? err : "请填写有效的角色名并选择原属服务器。";
            return;
        }
        var entry = new HuntTrigger(_presetNewName.Trim(), _presetNewWorldId, world);
        if (!_settings.AddTriggerPreset(entry))
        {
            _presetStatus = $"「{entry.Label}」已在预填名单中。";
            return;
        }
        _save();
        _presetNewName = "";
        _presetStatus = $"已添加到预填名单：{entry.Label}";
    }

    private bool CanQuickApplyToTarget() =>
        (_thanksWindow.IsOpen && _editingTrigger != null) ||
        (SaveTrigger != null && _selectedSMob?.Invoke() != null);

    private void ApplyQuickTriggerFromPresets(HuntTrigger person)
    {
        var checkedPerson = WithCheckedWorld(person);
        if (checkedPerson.WorldId == 0)
        {
            _presetStatus = $"「{person.Label}」的原属服务器不在当前大区目录中。";
            return;
        }

        // If the trigger editor popup is currently open, inject right into the draft rows
        if (_thanksWindow.IsOpen && _editingTrigger != null)
        {
            _presetStatus = ApplyQuickTriggerToDraft(checkedPerson);
            return;
        }

        // Otherwise bind directly onto the currently selected S-rank record
        if (SaveTrigger != null && _selectedSMob?.Invoke() is { } mob)
        {
            var existing = mob.GetTriggers().ToList();
            if (existing.Any(x => HuntPointMacroSettings.SameTrigger(x, checkedPerson)))
            {
                _presetStatus = $"「{checkedPerson.Label}」已在当前 S 怪触发名单中。";
                return;
            }
            existing.Add(checkedPerson);
            if (SaveTrigger(mob, existing))
            {
                if (_settings.RecordTriggerHistory([checkedPerson])) _save();
                _leaderPreview = null;
                _presetStatus = $"已将「{checkedPerson.Label}」填入 {mob.WorldName} · {mob.Name}";
            }
            else
            {
                _presetStatus = "写入当前 S 怪触发人失败，请检查当前选中记录。";
            }
        }
    }

    /// <summary>Fills the first empty trigger draft row or appends a new non-duplicate row in the open editor.</summary>
    internal string ApplyQuickTriggerToDraft(HuntTrigger person)
    {
        var checkedPerson = WithCheckedWorld(person);
        if (checkedPerson.WorldId == 0)
            return $"「{person.Label}」的服务器信息无效，请手动选择。";

        for (int i = 0; i < _triggerDrafts.Count; i++)
        {
            if (HuntPointMacroSettings.SameTrigger(_triggerDrafts[i], checkedPerson))
                return $"「{checkedPerson.Label}」已在当前触发名单中。";
        }

        var emptyIdx = _triggerDrafts.FindIndex(d => string.IsNullOrWhiteSpace(d.Name));
        if (emptyIdx >= 0)
        {
            SetTriggerDraft(emptyIdx, checkedPerson);
        }
        else
        {
            _triggerDrafts.Add(checkedPerson);
            _clearedRoster = false;
            _draftError = ValidateTriggerDrafts();
        }
        _thanksStatus = $"已快速填入：{checkedPerson.Label}";
        _editSession++;
        return _thanksStatus;
    }

    private void DrawQuickPickStripInThanks(float scale)
    {
        _settings.TriggerPresets ??= new();
        _settings.TriggerHistory ??= new();
        var presets = _settings.TriggerPresets;
        var history = _settings.TriggerHistory;
        if (presets.Count == 0 && history.Count == 0) return;

        if (_quickPickShowHistory && history.Count == 0) _quickPickShowHistory = false;
        if (!_quickPickShowHistory && presets.Count == 0) _quickPickShowHistory = true;

        ImGui.Separator();

        // Tab switch pills: 常用预填 / 历史记录
        var activeCol = TrainTheme.Color(ImGuiCol.Button);
        var idleCol = TrainTheme.Color(ImGuiCol.FrameBg);
        var pad2 = ImGui.GetStyle().FramePadding.X * 2f;

        if (presets.Count > 0)
        {
            var lbl = $"常用预填 ({presets.Count})";
            if (DrawMiniTabChip(lbl, !_quickPickShowHistory, activeCol, idleCol))
                _quickPickShowHistory = false;
            if (history.Count > 0) ImGui.SameLine(0, 4f * scale);
        }
        if (history.Count > 0)
        {
            var lbl = $"历史记录 ({history.Count})";
            if (DrawMiniTabChip(lbl, _quickPickShowHistory, activeCol, idleCol))
                _quickPickShowHistory = true;
        }
        ImGui.SameLine(0, 8f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(_quickPickShowHistory ? "点击填入 · 右键收藏/删除" : "按自定义顺序 · 点击填入");

        var items = _quickPickShowHistory ? history : presets;
        var maxH = MathF.Min(68f * scale, MathF.Max(28f * scale, ((items.Count + 2) / 3) * (ImGui.GetFrameHeight() + 4f * scale) + 6f * scale));
        if (ImGui.BeginChild("##TriggerQuickChips", new Vector2(-1, maxH), false))
        {
            var availX = ImGui.GetContentRegionAvail().X;
            var cursorX = 0f;
            int delHistIdx = -1;
            HuntTrigger? pinFromHist = null;

            for (int i = 0; i < items.Count; i++)
            {
                var p = items[i];
                if (p == null) continue;
                var inDraft = _triggerDrafts.Any(d => HuntPointMacroSettings.SameTrigger(d, p));
                var chipText = inDraft ? $"✓ {p.Label}" : p.Label;
                var chipW = ImGui.CalcTextSize(chipText).X + pad2 + 4f * scale;

                if (cursorX > 0 && cursorX + chipW > availX)
                {
                    cursorX = 0f;
                }
                else if (cursorX > 0)
                {
                    ImGui.SameLine(0, 4f * scale);
                }

                ImGui.PushID($"QuickChip_{(_quickPickShowHistory ? "H" : "P")}_{i}");
                if (inDraft)
                {
                    var okCol = new Vector4(0.16f, 0.54f, 0.36f, 0.85f);
                    ImGui.PushStyleColor(ImGuiCol.Button, okCol);
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, okCol with { W = 0.96f });
                }
                if (ImGui.SmallButton(chipText))
                {
                    ApplyQuickTriggerToDraft(p);
                }
                if (inDraft) ImGui.PopStyleColor(2);

                if (_quickPickShowHistory && ImGui.BeginPopupContextItem("##HistChipCtx"))
                {
                    var alreadyPreset = presets.Any(x => x != null && HuntPointMacroSettings.SameTrigger(x, p));
                    if (ImGui.MenuItem("收藏到常用预填", "", false, !alreadyPreset))
                        pinFromHist = p;
                    if (ImGui.MenuItem("从历史记录删除"))
                        delHistIdx = i;
                    ImGui.EndPopup();
                }

                ImGui.PopID();
                cursorX += chipW + 4f * scale;
            }

            if (pinFromHist != null && _settings.AddTriggerPreset(pinFromHist))
            {
                _save();
                _thanksStatus = $"已收藏到常用预填：{pinFromHist.Label}";
            }
            if (delHistIdx >= 0 && _settings.RemoveTriggerHistory(delHistIdx))
            {
                _save();
                _thanksStatus = "已从历史记录移除。";
            }
        }
        ImGui.EndChild();
    }

    private static bool DrawMiniTabChip(string label, bool active, Vector4 activeCol, Vector4 idleCol)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, active ? activeCol : idleCol);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, active ? activeCol with { W = 1f } : activeCol with { W = 0.65f });
        var clicked = ImGui.SmallButton(label);
        ImGui.PopStyleColor(2);
        return clicked;
    }

    private static string PresetDcShortBadge(string dc) => dc switch
    {
        "豆豆柴" => "狗",
        "猫小胖" => "猫",
        "陆行鸟" => "鸟",
        "莫古力" => "猪",
        _ => dc.Length > 0 ? dc[..1] : "?"
    };

    private static Vector4 PresetDcColor(string dc) => dc switch
    {
        "豆豆柴" => new Vector4(0.06f, 0.54f, 0.80f, 1f),
        "猫小胖" => new Vector4(0.36f, 0.34f, 0.86f, 1f),
        "陆行鸟" => new Vector4(0.84f, 0.50f, 0.08f, 1f),
        "莫古力" => new Vector4(0.82f, 0.20f, 0.48f, 1f),
        _ => new Vector4(0.45f, 0.48f, 0.54f, 1f),
    };

    private static void DrawPresetBadge(string text, Vector4 bgColor, Vector4 fgColor, float scale)
    {
        var pad = new Vector2(5f, 2f) * scale;
        var textSize = ImGui.CalcTextSize(text);
        var size = textSize + pad * 2f;
        var pos = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + size, ImGui.GetColorU32(bgColor), 4f * scale);
        draw.AddText(pos + pad, ImGui.GetColorU32(fgColor), text);
        ImGui.Dummy(size);
    }
}
