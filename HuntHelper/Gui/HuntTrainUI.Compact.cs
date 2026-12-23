using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using HuntHelper.Gui.Native;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace HuntHelper.Gui;

public partial class HuntTrainUI
{
    internal Func<IDisposable>? CopyLabelFont { get; set; }
    private readonly CompactTrainColumnResize _compactColumn = new();
    private readonly CompactTrainColumnResize _compactLocationColumn = new(defaultWidth: 128);
    private readonly CompactTrainToolbar _compactToolbar = new();
    private readonly List<HuntTrainMob> _compactRows = new();
    private readonly HashSet<uint> _compactWorlds = new();
    private static readonly Dictionary<(float FontSize, int Icon, string Label), (Vector2 TextSize, Vector2 GlyphSize)> IconLabelSizeCache = new();
    private long _cachedQueueRevision = -1;
    private uint _cachedQueueCurrentWorld;
    private uint _cachedQueueSelectedWorld;
    private bool _cachedQueueAllWorlds;
    private int _cachedQueueSelectedIndex = -1;
    private string _cachedQueueLeaderKey = string.Empty;
    private int _cachedQueueOrderHash;
    private (uint WorldId, string WorldName) _cachedQueueTarget;
    private int _queueTailDraft = 100;
    private bool _focusQueueTailInput;
    private bool _applyCompactWindowBounds;
    private bool _compactWasLeading;
    private (Vector2 Size, Vector2 Position)? _temporaryLeaderBounds;
    private string CompactWindowTitle => _isS ? "S车###SRankWindow" : "A车###HuntTrainWindow";

    public void DrawHuntTrainWindow()
    {
        if (!_huntTrainWindowVisible)
        {
            _rowDrag.Cancel();
            _compactColumn.Cancel();
            _compactLocationColumn.Cancel();
            _compactToolbar.Cancel();
            if (_nativePanel != null) DrawNativeDialogs();
            SaveCompactWindowBounds();
            return;
        }
        var scale = ImGuiHelpers.GlobalScale;
        var compact = _settings.CompactLayoutMode;
        using var polish = TrainTheme.Polish(scale);
        var (current, worlds, view) = PrepareTrainTabs();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, (compact ? new Vector2(10, 8) : new Vector2(14, 12)) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, (compact ? new Vector2(6, 5) : new Vector2(6, 8)) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, (compact ? new Vector2(7, 4) : new Vector2(8, 5)) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, (compact ? new Vector2(4, 6) : new Vector2(4, 8)) * scale);
        var leading = _isS && _settings.STrainLeaderEnabled;
        if (leading != _compactWasLeading || _applyCompactWindowBounds)
        {
            // A freshly installed 520x300 S window has no room left for stops below the open panel.
            // Keep the original bounds for saving and restore them unless the user resized the window.
            var restore = _temporaryLeaderBounds.HasValue;
            _temporaryLeaderBounds = leading && !_applyCompactWindowBounds
                ? CompactTrainLeader.ExpandedBounds(_huntTrainWindowSize, _huntTrainWindowPos, scale) : null;
            _applyCompactWindowBounds |= restore || _temporaryLeaderBounds.HasValue;
            _compactWasLeading = leading;
        }
        var bounds = _temporaryLeaderBounds ?? (Size: _huntTrainWindowSize, Position: _huntTrainWindowPos);
        if (_focusWindowRequested)
        {
            ImGui.SetNextWindowCollapsed(false);
            ImGui.SetNextWindowFocus();
            _focusWindowRequested = false;
        }
        using var bgAlpha = TrainTheme.WindowBgAlpha(_config.WindowBgOpacity);
        var drawWindow = HuntTrainWindowLayout.Begin(CompactWindowTitle, ref _huntTrainWindowVisible,
            bounds.Size, bounds.Position, scale, _applyCompactWindowBounds);
        _applyCompactWindowBounds = false;
        NativeTrainRequest? leaderRequest = null;
        if (drawWindow)
        {
            var actual = (Size: ImGui.GetWindowSize(), Position: ImGui.GetWindowPos());
            if (_temporaryLeaderBounds == null || actual.Size != bounds.Size)
            {
                _temporaryLeaderBounds = null;
                (_huntTrainWindowSize, _huntTrainWindowPos) = actual;
            }
            else if (actual.Position != bounds.Position)
            {
                _huntTrainWindowPos = actual.Position;
                _temporaryLeaderBounds = actual;
            }
            var leader = _isS ? GetLeaderView() : null;
            if (DrawCompactHeader(scale, leader, compact))
                leaderRequest = new(NativeTrainAction.LeaderToggle);
            if (leader is { Enabled: true } && CompactTrainLeader.Draw(leader, scale, copyFont: CopyLabelFont, compact: compact) is { } action)
                leaderRequest = new(action, Key: leader.CurrentKey);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6, compact ? 4 : 7) * scale);
            view = DrawWorldTabs(current, worlds, view);
            view = DrawVersionTabs(view);
            ImGui.PopStyleVar();
            ImGui.Separator();
            DrawCompactRows(scale, view, leader?.Enabled == true, compact);
            DrawCompactToolbar(scale, compact);
            DrawCompactStatus(scale, leader, compact);
            var message = _trainManager.ActionError ?? (_trainActionMessage.Length > 0 ? _trainActionMessage : _automation.CrystalTravelStatus);
            if (message.Length > 0) ImGui.TextWrapped(message);
            if (_trainManager.PersistenceError is { } error) ImGui.TextWrapped($"记录文件异常：{error}");
        }
        else { _rowDrag.Cancel(); _compactColumn.Cancel(); _compactLocationColumn.Cancel(); _compactToolbar.Cancel(); }
        HuntTrainWindowLayout.End(); ImGui.PopStyleVar(4);
        // Advancing can change the active world and record. Finish drawing the original snapshot first.
        if (leaderRequest != null) NativeDispatch(leaderRequest);
        DrawNativeDialogs();
        SaveCompactWindowBounds();
    }

    private void SaveCompactWindowBounds()
    {
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && (_huntTrainWindowSize != _savedWindowSize || _huntTrainWindowPos != _savedWindowPos))
        { SaveSettings(); _config.Save(); _savedWindowSize = _huntTrainWindowSize; _savedWindowPos = _huntTrainWindowPos; }
    }

    private bool DrawCompactHeader(float scale, TrainLeaderView? leader, bool compact)
    {
        const ImGuiTableFlags flags = ImGuiTableFlags.NoPadOuterX | ImGuiTableFlags.NoPadInnerX;
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, Vector2.Zero);
        if (!ImGui.BeginTable("CompactTrainHeader", 2, flags))
        {
            ImGui.PopStyleVar();
            return false;
        }
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var height = (compact ? 24 : 28) * scale;
        ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("##settings", ImGuiTableColumnFlags.WidthFixed, height + 6 * scale + spacing);
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);

        string finder = _isS ? "点位中心" : "找怪";
        string otherRank = _isS ? "A车" : "S车";
        var neutral = new TrainTheme(TrainButtonTone.Neutral);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(4, compact ? 3 : 5) * scale);
        float MinWidth(string label) => MathF.Ceiling(ImGui.CalcTextSize(label).X + 2 * ImGui.GetStyle().FramePadding.X);
        float finderMin = MinWidth(finder);
        float functionMin = MinWidth("功能");
        float otherMin = MinWidth(otherRank);
        float gaps = 2 * spacing;
        float minimum = finderMin + functionMin + otherMin + gaps;
        float preferred = 242 * scale + gaps;
        float available = ImGui.GetContentRegionAvail().X;
        float right = ImGui.GetCursorScreenPos().X + available;
        float toggleWidth = leader == null ? 0 : CompactTrainLeader.ToggleWidth(scale);
        float reserved = leader != null && minimum + spacing + toggleWidth <= available ? toggleWidth + spacing : 0;
        float fraction = Math.Clamp((available - reserved - minimum) / Math.Max(1, preferred - minimum), 0, 1);
        bool first = true;
        bool Button(TrainTheme theme, FontAwesomeIcon icon, string label, float min, float ideal)
        {
            float width = MathF.Floor(min + Math.Max(0, ideal * scale - min) * fraction);
            if (!first && ImGui.GetItemRectMax().X + spacing + width <= right + .5f)
                ImGui.SameLine();
            first = false;
            return IconLabelButton(theme, icon, label, new Vector2(width, height), scale);
        }

        var world = DisplayWorldId;
        if (Button(new TrainTheme(TrainButtonTone.Accent), FontAwesomeIcon.Search, finder, finderMin, 88))
            NativeDispatch(new(_isS ? NativeTrainAction.NarrowRift : NativeTrainAction.Finder, world));
        if (Button(neutral, FontAwesomeIcon.SlidersH, "功能", functionMin, 68)) _toggleMacros?.Invoke();
        if (Button(neutral, _isS ? FontAwesomeIcon.Paw : FontAwesomeIcon.Crown, otherRank, otherMin, 86)) _toggleOther?.Invoke();
        var qbWidth = height + 4 * scale;
        if (ImGui.GetItemRectMax().X + spacing + qbWidth <= right + .5f)
            ImGui.SameLine();
        ImGui.PushFont(UiBuilder.IconFont);
        var qbTheme = _settings.ShowQuickBar ? new TrainTheme(TrainButtonTone.Accent) : new TrainTheme(TrainButtonTone.Ghost);
        var qbClicked = qbTheme.Button(FontAwesomeIcon.WindowRestore.ToIconString() + "###CompactQuickBarToggle", new Vector2(qbWidth, height));
        ImGui.PopFont();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(_settings.ShowQuickBar ? $"关闭 {_rankLabel} 车快捷悬浮条（/hhbar）" : $"打开 {_rankLabel} 车快捷悬浮条（/hhbar）");
        if (qbClicked) { _settings.ShowQuickBar = !_settings.ShowQuickBar; _config.Save(); }
        var toggle = false;
        if (leader != null)
        {
            if (ImGui.GetItemRectMax().X + spacing + toggleWidth <= right + .5f)
                ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - toggleWidth));
            toggle = CompactTrainLeader.Toggle(leader.Enabled, scale, new(toggleWidth, height));
        }
        ImGui.PopStyleVar();

        ImGui.TableSetColumnIndex(1);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + spacing);
        ImGui.PushFont(UiBuilder.IconFont);
        var settingsClicked = new TrainTheme(TrainButtonTone.Ghost).Button(FontAwesomeIcon.Cog.ToIconString() + "###CompactTrainSettings", new Vector2(height + 6 * scale, height));
        ImGui.PopFont();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("设置");
        if (settingsClicked) NativeDispatch(new(NativeTrainAction.Settings, world));
        ImGui.EndTable();
        ImGui.PopStyleVar();
        return toggle;
    }

    private void DrawCompactRows(float scale, TrainView view, bool leading, bool compact)
    {
        _compactRows.Clear();
        _compactWorlds.Clear();
        var visible = view.Visible;
        var missing = _settings.HuntTrainShowMissingRoster && _rosterSnapshot != null ? _rosterSnapshot.Missing : Array.Empty<HuntRosterSlot>();
        bool showStatus = _trainManager.ActionError != null || _trainActionMessage.Length > 0 || _automation.CrystalTravelStatus.Length > 0 || _trainManager.PersistenceError != null;
        // Toolbar, one status line with its progress bar, and an optional message line.
        var statusLine = ImGui.GetTextLineHeightWithSpacing();
        float footerHeight = CompactTrainToolbar.Height(scale, compact) + statusLine + (compact ? 8 : 12) * scale + (showStatus ? statusLine : 0);
        float height = Math.Max(42 * scale, ImGui.GetContentRegionAvail().Y - footerHeight);
        if (visible.Count == 0 && missing.Count == 0)
        {
            _rowDrag.Cancel();
            _compactColumn.Cancel();
            _compactLocationColumn.Cancel();
            DrawCompactEmptyState(scale, Math.Max(0, ImGui.GetContentRegionAvail().Y - footerHeight));
            return;
        }
        var records = _mobList;
        var mobs = _compactRows;
        bool mergedS = _isS && AllWorldsSelected;
        float worldWidth = mergedS ? 62 * scale : 0;
        foreach (var index in visible)
        {
            var mob = records[index];
            mobs.Add(mob);
            if (AllWorldsSelected && _compactWorlds.Add(mob.WorldID) && mergedS)
                worldWidth = Math.Max(worldWidth, ImGui.CalcTextSize(mob.WorldName).X);
        }
        _rowDrag.Begin($"compact/{DisplayWorldId}/{view.Selected.Label ?? "全部"}", mobs);
        float columnWidth = _compactColumn.Width(_settings.CompactMonsterColumnWidth);
        bool showLocation = _settings.CompactShowLocationColumn;
        float? locationWidth = showLocation ? _compactLocationColumn.Width(_settings.CompactLocationColumnWidth) : null;
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, (compact ? new Vector2(3, 2) : new Vector2(4, 6)) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, (compact ? new Vector2(4, 2) : new Vector2(6, 4)) * scale);
        var groupHeaders = mergedS ? 0 : _compactWorlds.Count;
        if (!CompactTrainTable.Begin(height, columnWidth, locationWidth, scale, visible.Count + missing.Count + groupHeaders,
            worldWidth, out var stackedWorld, compact))
        {
            _rowDrag.Cancel();
            _compactColumn.Cancel();
            _compactLocationColumn.Cancel();
            ImGui.PopStyleVar(2);
            return;
        }
        var worldColumn = mergedS && !stackedWorld;
        int locationColumn = worldColumn ? 3 : 2;
        int actionColumn = locationColumn + (showLocation ? 2 : 0);
        // Quiet column captions: muted text on the window background instead of a filled header bar.
        ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.Text, Vector4.Lerp(TrainTheme.Color(ImGuiCol.Text), TrainTheme.Color(ImGuiCol.TextDisabled), .45f));
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        ImGui.TableSetColumnIndex(0); ImGui.TableHeader("怪物");
        var openColumns = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        ImGui.TableSetColumnIndex(1);
        var savedWidth = _settings.CompactMonsterColumnWidth;
        if (_compactColumn.Draw(scale, ref savedWidth))
        {
            _settings.CompactMonsterColumnWidth = savedWidth;
            _config.Save();
        }
        if (worldColumn)
        {
            ImGui.TableSetColumnIndex(2); ImGui.TableHeader("区服");
            openColumns |= ImGui.IsItemClicked(ImGuiMouseButton.Right);
        }
        if (showLocation)
        {
            ImGui.TableSetColumnIndex(locationColumn); ImGui.TableHeader("地点");
            openColumns |= ImGui.IsItemClicked(ImGuiMouseButton.Right);
            ImGui.TableSetColumnIndex(locationColumn + 1);
            var savedLocationWidth = _settings.CompactLocationColumnWidth;
            if (_compactLocationColumn.Draw(scale, ref savedLocationWidth, "地点"))
            {
                _settings.CompactLocationColumnWidth = savedLocationWidth;
                _config.Save();
            }
        }
        ImGui.TableSetColumnIndex(actionColumn);
        var buttonSize = CompactTrainTable.ActionButtonSize(scale, compact);
        ImGui.TableHeader("操作");
        openColumns |= ImGui.IsItemClicked(ImGuiMouseButton.Right);
        ImGui.TableSetColumnIndex(actionColumn + 1); ImGui.TableHeader("死亡");
        openColumns |= ImGui.IsItemClicked(ImGuiMouseButton.Right);
        ImGui.PopStyleColor(2);
        // Read row colors AFTER popping the muted header style so rows and action buttons keep full brightness.
        var rowAction = new TrainTheme(TrainButtonTone.Action);
        var text = TrainTheme.Color(ImGuiCol.Text);
        var mutedText = TrainTheme.Color(ImGuiCol.TextDisabled);
        var locationText = Vector4.Lerp(text, mutedText, .22f);
        var accent = ImGui.GetColorU32(Vector4.Lerp(text, TrainTheme.Color(ImGuiCol.CheckMark), .55f));
        var stripe = ImGui.GetColorU32(ImGuiCol.ButtonHovered);
        var cellPadding = ImGui.GetStyle().CellPadding.Y;
        var rowHeight = CompactTrainTable.RowHeight(scale, stackedWorld, compact);
        var innerHeight = rowHeight - 2 * cellPadding;
        var textOffset = Math.Max(0, (innerHeight - ImGui.GetTextLineHeight()) / 2);
        var checkOffset = Math.Max(0, (innerHeight - ImGui.GetFrameHeight()) / 2);
        var drawList = ImGui.GetWindowDrawList();
        var mouseY = ImGui.GetMousePos().Y;
        var tableHovered = ImGui.IsWindowHovered();
        bool changed = false;
        for (int row = 0; row < visible.Count; row++)
        {
            var index = visible[row]; var mob = mobs[row];
            if (groupHeaders > 0 && (row == 0 || mobs[row - 1].WorldID != mob.WorldID))
                DrawCompactWorldGroup(mob, mobs, row, scale, locationText);
            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight); ImGui.TableSetColumnIndex(0);
            var rowY = ImGui.GetCursorPosY();
            var rowTop = ImGui.GetCursorScreenPos().Y - cellPadding;
            if (rowTop + rowHeight <= drawList.GetClipRectMin().Y || rowTop >= drawList.GetClipRectMax().Y)
                continue;
            ImGui.PushID(NativeKey(mob));
            ImGui.SetCursorPosY(rowY + (stackedWorld ? 0 : textOffset));
            var current = leading && IsLeaderCurrent(mob);
            var selectedRow = _selectedIndex == index;
            var dragged = _rowDrag.IsDragging(mob);
            if (current || selectedRow || dragged)
            {
                // Selected / current rows get a clear accent background and an inset rounded bar inside the cell clip rect.
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ImGuiCol.Header, current || dragged ? 1 : .82f));
                var x = ImGui.GetCursorScreenPos().X - ImGui.GetStyle().CellPadding.X + 1 * scale;
                var inset = (compact ? 4 : 6) * scale;
                drawList.AddRectFilled(new(x, rowTop + inset), new(x + 3 * scale, rowTop + rowHeight - inset), stripe, 1.5f * scale);
            }
            else if (tableHovered && !_rowDrag.Dragging && mouseY >= rowTop && mouseY < rowTop + rowHeight)
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ImGuiCol.FrameBg, .55f));
            var trigger = _isS ? TriggerLabel(mob) : "";
            var glyph = mob.Instance.GetInstanceGlyph();
            var isSSMain = _isS && HuntMobMarkerPalette.IsSSMain(mob.MobID);
            var baseName = glyph.Length == 0 ? mob.Name : mob.Name + " " + glyph;
            var name = isSSMain ? "[SS] " + baseName : baseName;
            var origin = ImGui.GetCursorScreenPos();
            var nameWidth = ImGui.GetContentRegionAvail().X;
            var icon = CompactTrainTable.TriggerButton(scale, name, trigger);
            var rowText = mob.Dead ? mutedText
                : isSSMain ? Vector4.Lerp(text, HuntMobMarkerPalette.DefaultSSMinionMobColour, .48f) : text;
            // The row background already shows selection and hover; keep the name cell transparent.
            ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.HeaderActive, Vector4.Zero);
            if (_rowDrag.Selectable(mob, "##Name", selectedRow, rowTop, rowHeight,
                stackedWorld ? new Vector2(0, innerHeight) : default) && !icon.Hovered)
                SelectRecordAndOpenMap(index);
            ImGui.PopStyleColor(3);
            CompactTrainTable.DrawSName(origin, nameWidth, scale, name, stackedWorld ? mob.WorldName : null,
                icon, ImGui.GetColorU32(rowText), ImGui.GetColorU32(mob.Dead ? mutedText : locationText),
                mob.Dead ? ImGui.GetColorU32(mutedText) : accent, strike: mob.Dead);
            if (icon.Clicked && !_rowDrag.Dragging) OpenTriggerThanks(mob);
            if (!icon.Hovered && !_rowDrag.Dragging && ImGui.IsItemHovered())
            {
                var title = _isS ? $"{name}\n" : "";
                if (trigger.Length > 0) title += $"触发人：{trigger}\n";
                HuntRecordTooltip.Draw(mob, MapHelpers.GetMapName(mob.TerritoryID), title);
            }
            if (ImGui.BeginPopupContextItem("CompactRowMenu"))
            {
                if (_isS && ImGui.MenuItem(trigger.Length > 0 ? "修改触发人" : "填写触发人")) OpenTriggerEditor(mob);
                if (!_isS && ImGui.MenuItem("选择")) _selectedIndex = index;
                if (ImGui.MenuItem("查看地图")) _trainManager.OpenMap(mob, true);
                if (ImGui.MenuItem("上移", enabled: row > 0 && (mergedS || mobs[row - 1].WorldID == mob.WorldID))) MoveBy(-1);
                if (ImGui.MenuItem("下移", enabled: row + 1 < mobs.Count && (mergedS || mobs[row + 1].WorldID == mob.WorldID))) MoveBy(1);
                if (ImGui.MenuItem("删除记录")) { if (_navigation.IsMovingTo(mob)) _navigation.Stop(); ApplyTrainChange(() => _trainManager.TrainRemove(mob)); changed = true; }
                ImGui.EndPopup();

                void MoveBy(int offset)
                {
                    if (mergedS)
                    {
                        var order = mobs.ToArray();
                        (order[row], order[row + offset]) = (order[row + offset], order[row]);
                        ApplyTrainChange(() => ReorderSAll(mobs, order));
                    }
                    else ApplyTrainChange(() => _trainManager.SwapTrainMobs(mob, mobs[row + offset]));
                    changed = true;
                }
            }
            if (worldColumn)
            {
                ImGui.TableSetColumnIndex(2);
                ImGui.SetCursorPosY(rowY + textOffset);
                ImGui.TextColored(mob.Dead ? mutedText : locationText, mob.WorldName);
            }
            if (showLocation)
            {
                ImGui.TableSetColumnIndex(locationColumn);
                ImGui.SetCursorPosY(rowY + textOffset);
                var map = MapHelpers.GetMapName(mob.TerritoryID);
                ImGui.PushStyleColor(ImGuiCol.Text, mob.Dead ? mutedText : locationText);
                if (ImGui.Selectable(map + "##location")) _trainManager.OpenMap(mob, true);
                ImGui.PopStyleColor();
                openColumns |= ImGui.IsItemClicked(ImGuiMouseButton.Right);
                if (ImGui.IsItemHovered() && !_rowDrag.Dragging) HuntRecordTooltip.Draw(mob, map);
            }
            ImGui.TableSetColumnIndex(actionColumn);
            ImGui.SetCursorPosY(rowY + Math.Max(0, (innerHeight - buttonSize.Y) / 2));
            var teleportProblem = _automation.GetHuntTeleportProblem(mob, !_isS);
            var travelling = _automation.IsTravelTarget(mob);
            var travelTheme = travelling ? TrainTheme.Tinted(TrainTheme.Warning, .4f) : rowAction;
            if (DrawCompactAction(travelTheme, travelling ? FontAwesomeIcon.Times : FontAwesomeIcon.Gem, travelling ? "取消" : "传送",
                buttonSize, teleportProblem.Length == 0, TeleportTooltip(mob, teleportProblem), scale))
                TeleportRecord(mob, false);
            ImGui.SameLine();
            var reason = GetMoveProblem(mob);
            if (DrawCompactAction(rowAction, FontAwesomeIcon.LocationArrow, "移动", buttonSize, reason.Length == 0,
                reason.Length == 0 ? "使用 vnavmesh 前往该点位" : reason, scale))
                _navigation.TryMoveToHunt(mob);
            ImGui.SameLine();
            var coordTip = _isS && HuntHelper.Managers.HuntPointMacroManager.UsesRiftPointMacro(mob, "S")
                ? (_settings.ClickCoordOpensMap ? "发送狭缝点位宏（同时打开地图并标点）" : "发送狭缝点位宏（预录点位）")
                : (_settings.ClickCoordOpensMap ? "发送点位预设宏（同时打开地图并标点）" : "发送点位预设宏");
            if (DrawCompactAction(rowAction, FontAwesomeIcon.MapMarkerAlt, "坐标", buttonSize, !mob.Dead, coordTip, scale))
            {
                if (_settings.ClickCoordOpensMap) SelectRecordAndOpenMap(index);
                _macros?.Send(mob, _rankLabel);
            }
            ImGui.TableSetColumnIndex(actionColumn + 1);
            ImGui.SetCursorPosY(rowY + checkOffset);
            var dead = mob.Dead;
            if (!changed && DeadToggle(ref dead, scale, compact)) { _trainManager.SetDead(mob, dead); if (dead && index == _selectedIndex) SelectNext(); }
            ImGui.PopID(); if (changed) break;
        }
        if (!changed) foreach (var slot in missing)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight); ImGui.TableSetColumnIndex(0);
            var textY = ImGui.GetCursorPosY() + textOffset;
            ImGui.SetCursorPosY(textY);
            DrawStatusTag("未发现", TrainTheme.Warning, scale);
            ImGui.SameLine(0, 5 * scale);
            ImGui.TextColored(locationText, slot.Entry.Name);
            if (showLocation)
            {
                ImGui.TableSetColumnIndex(locationColumn);
                ImGui.SetCursorPosY(textY);
                ImGui.TextDisabled(slot.TerritoryId == 0 ? "地图待识别" : MapHelpers.GetMapName(slot.TerritoryId));
            }
        }
        var reordered = _rowDrag.Finish(scale, mergedS ? null : static (source, target) => source.WorldID == target.WorldID);
        ImGui.EndTable();
        ImGui.PopStyleVar(2);
        if (CompactTrainTable.LocationToggleRequested(openColumns, showLocation))
        {
            _settings.CompactShowLocationColumn = !showLocation;
            _compactLocationColumn.Cancel();
            _config.Save();
        }
        if (changed) _rowDrag.Cancel();
        else if (reordered != null)
        {
            if (mergedS) ApplyTrainChange(() => ReorderSAll(mobs, reordered));
            else ApplyTrainChange(() => _trainManager.ReorderTrainMobs(mobs, reordered, AllWorldsSelected));
        }
    }

    // A server caption inside the "全部" view: muted name, record count and a hairline to the right edge.
    private static void DrawCompactWorldGroup(HuntTrainMob mob, List<HuntTrainMob> mobs, int row, float scale, Vector4 color)
    {
        int count = 0;
        for (int i = row; i < mobs.Count && mobs[i].WorldID == mob.WorldID; i++) count++;
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);
        var label = $"{mob.WorldName}  {count}";
        var start = ImGui.GetCursorScreenPos();
        ImGui.TextColored(color, label);
        var y = MathF.Round(start.Y + ImGui.GetTextLineHeight() / 2);
        var left = start.X + ImGui.CalcTextSize(label).X + 8 * scale;
        var right = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        if (right <= left) return;
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(new(left, y - scale), new(right, y + scale), false);
        draw.AddLine(new(left, y), new(right, y), ImGui.GetColorU32(ImGuiCol.Separator), Math.Max(1, scale));
        draw.PopClipRect();
    }

    private void DrawCompactEmptyState(float scale, float height)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.Dummy(new(width, height));
        var line = ImGui.GetTextLineHeight();
        var radius = 18 * scale;
        var block = 2 * radius + 10 * scale + 3 * line + 4 * scale;
        if (height < block || width < 120 * scale)
        {
            // A very small window: keep the old single caption.
            if (height >= line) ImGui.GetWindowDrawList().AddText(start, ImGui.GetColorU32(ImGuiCol.TextDisabled), "暂无记录");
            return;
        }
        var draw = ImGui.GetWindowDrawList();
        var centerX = start.X + width / 2;
        var top = start.Y + MathF.Floor((height - block) / 2);
        var circle = new Vector2(centerX, top + radius);
        draw.AddCircleFilled(circle, radius, ImGui.GetColorU32(ImGuiCol.FrameBg, .7f));
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var glyph = FontAwesomeIcon.MapMarkedAlt.ToIconString();
            var size = ImGui.CalcTextSize(glyph);
            draw.AddText(circle - size / 2, ImGui.GetColorU32(ImGuiCol.TextDisabled), glyph);
        }
        var y = top + 2 * radius + 10 * scale;
        void Centered(string value, uint color)
        {
            var size = ImGui.CalcTextSize(value);
            draw.AddText(new(MathF.Round(centerX - size.X / 2), y), color, value);
            y += line + 2 * scale;
        }
        Centered("还没有记录", TrainTheme.Muted(.2f));
        var muted = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        if (_isS)
        {
            Centered("开启录制后自动收录 Sonar 播报的 S 怪", muted);
            Centered("也可以从剪贴板导入车序", muted);
        }
        else
        {
            Centered("点「找怪」自动巡图，或点右下角录制按钮", muted);
            Centered("也可以从剪贴板导入车序", muted);
        }
    }

    private void DrawCompactStatus(float scale, TrainLeaderView? leader, bool compact)
    {
        var recording = _trainManager.CanRecord;
        var dot = ImGui.GetCursorScreenPos() + new Vector2(4 * scale, ImGui.GetTextLineHeight() / 2);
        var draw = ImGui.GetWindowDrawList();
        if (recording)
        {
            draw.AddCircleFilled(dot, 6 * scale, ImGui.GetColorU32(TrainTheme.Success with { W = .2f }));
            draw.AddCircleFilled(dot, 3.5f * scale, ImGui.GetColorU32(TrainTheme.Success));
        }
        else draw.AddCircle(dot, 3.5f * scale, ImGui.GetColorU32(ImGuiCol.TextDisabled), 0, 1.3f * scale);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 14 * scale);
        var stateLabel = recording
            ? (_trainManager.ManualARecording ? $"录制中 · {_trainManager.RecordingSummary}" : "正在录制")
            : (_trainManager.RecordingSuppressed ? "巡逻中 · 暂停录制" : "录制关闭");
        if (recording) ImGui.TextUnformatted(stateLabel);
        else ImGui.TextDisabled(stateLabel);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"当前区服：{_trainManager.GetCurrentWorld().WorldName}\n已录入 {_compactRows.Count} 条\n{HuntFinderUI.RouteModeLabel(_config.HuntFinderRouteMode)}\n{_relayStatus?.Invoke()}\n{_navigation.LastMessage}\n{_macros?.Status}");
        int dead = 0;
        foreach (var row in _compactRows) if (row.Dead) dead++;
        var progress = leader is { Enabled: true } ? leader.Progress : $"已击杀 {dead} / {_compactRows.Count}";
        var progressX = ImGui.GetWindowContentRegionMax().X - ImGui.CalcTextSize(progress).X;
        if (recording)
        {
            var syncSummary = CompactRelayStatus?.Invoke() ?? string.Empty;
            if (syncSummary.Length > 0)
            {
                var syncText = " · " + syncSummary;
                var syncWidth = ImGui.CalcTextSize(syncText).X;
                var afterStateX = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X;
                if (afterStateX + syncWidth + 10 * scale <= progressX)
                {
                    ImGui.SameLine(0, 0);
                    ImGui.TextDisabled(syncText);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(_relayStatus?.Invoke() ?? syncSummary);
                }
            }
        }
        var x = progressX;
        if (x >= ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + ImGui.GetStyle().ItemSpacing.X)
            ImGui.SameLine();
        ImGui.SetCursorPosX(Math.Max(x, ImGui.GetCursorPosX()));
        ImGui.TextColored(Vector4.Lerp(TrainTheme.Color(ImGuiCol.Text), TrainTheme.Color(ImGuiCol.TextDisabled), .28f), progress);

        // Thin kill-progress bar under the status line.
        var barStart = ImGui.GetCursorScreenPos();
        var barWidth = ImGui.GetContentRegionAvail().X;
        var barHeight = MathF.Max(2, MathF.Round((compact ? 3 : 4) * scale));
        var end = barStart + new Vector2(barWidth, barHeight);
        draw.AddRectFilled(barStart, end, ImGui.GetColorU32(ImGuiCol.FrameBg), barHeight / 2);
        if (_compactRows.Count > 0 && dead > 0)
            draw.AddRectFilled(barStart, barStart + new Vector2(barWidth * dead / _compactRows.Count, barHeight),
                ImGui.GetColorU32(ImGuiCol.ButtonHovered), barHeight / 2);
        ImGui.Dummy(new(barWidth, barHeight));
    }

    private void DrawCompactToolbar(float scale, bool compact)
    {
        ImGui.Separator();
        var order = _settings.HuntTrainToolbarOrder ??= new();
        var clicked = _compactToolbar.Draw(order, scale, DrawCompactToolIcon, out var reordered, compact);
        if (reordered) _config.Save();
        if (clicked is not { } action) return;
        if (action == NativeTrainAction.Clear) ClearDisplayedRecords(VisibleMobs);
        else NativeDispatch(new(action, DisplayWorldId));
    }

    private bool DrawCompactToolIcon(NativeTrainAction action, Vector2 size)
    {
        var (icon, description) = action switch
        {
            NativeTrainAction.ClearDead when _isS => (FontAwesomeIcon.History, "清理死亡\n左键：先清理点击时已标死的 S/SS 怪，再按 Sonar → 熊站 → 雀巢 逐层核对置灰（再点一次清理）。\n右键：打开菜单，可选择「仅核对（不删除）」。"),
            NativeTrainAction.ClearDead => (FontAwesomeIcon.History, $"清理死亡\n只删除所有服务器中「死亡」已勾选的 {_rankLabel} 怪，可撤销。"),
            NativeTrainAction.Revive => (FontAwesomeIcon.Syringe, "恢复存活\n清除当前标签中记录的死亡标记。"),
            NativeTrainAction.Backups => (FontAwesomeIcon.Archive, "备份与撤销\n点击查看备份，再点关闭。"),
            NativeTrainAction.ToggleHuntMap => (FontAwesomeIcon.Map, "狩猎地图\n单击打开或关闭 /hh 狩猎地图。"),
            NativeTrainAction.Recording when _trainManager.RecordingSuppressed => (FontAwesomeIcon.Pause, "巡逻中暂停录制，结束后恢复之前的录制状态。"),
            NativeTrainAction.Recording when !_isS && !_patrolActive() =>
                _trainManager.RecordTrain ? (FontAwesomeIcon.Pause, "左键停止录制，右键重选服务器和版本。")
                : (FontAwesomeIcon.Play, "左键选择服务器和版本，确认后开始录制。"),
            NativeTrainAction.Recording when _isS && _trainManager.RecordTrain => (FontAwesomeIcon.Pause, "停止录制\n左键停止录制，保留已有车序。\n右键立即重新请求 Sonar 中继数据并刷新雀巢。"),
            NativeTrainAction.Recording when _isS => (FontAwesomeIcon.Play, "开始录制\n左键开录：自动请求 Sonar 中继数据并拉取雀巢存活 S 怪，同时收录聊天播报与现场扫描。"),
            NativeTrainAction.Recording when _trainManager.RecordTrain => (FontAwesomeIcon.Pause, "停止录制\n停止扫描录入，保留已有车序。"),
            NativeTrainAction.Recording => (FontAwesomeIcon.Play, "开始录制\n将扫描到的怪物保存到当前所在服务器。"),
            NativeTrainAction.Clear => (FontAwesomeIcon.Skull, AllWorldsSelected ? "清空当前标签\n删除全部服务器中当前版本标签的记录，包括未勾选死亡的记录。可撤销。" : "清空当前标签\n删除当前服务器、当前标签的记录，包括未勾选死亡的记录。可撤销。"),
            NativeTrainAction.Export => (FontAwesomeIcon.SignOutAlt, "导出\n点击选择车序导出范围，再点关闭。"),
            _ => (FontAwesomeIcon.SignInAlt, "导入\n从剪贴板读取狩猎车序代码。"),
        };
        // Only recording keeps a strong color: accent when idle, red while recording, amber while patrol pauses it.
        var theme = action switch
        {
            NativeTrainAction.ClearDead when _isS && IsSKillVerifyBusy?.Invoke() == true => TrainTheme.Tinted(TrainTheme.Warning, .42f),
            NativeTrainAction.Recording when _trainManager.RecordingSuppressed => TrainTheme.Tinted(TrainTheme.Warning, .45f),
            NativeTrainAction.Recording when _trainManager.RecordTrain => TrainTheme.Tinted(TrainTheme.Danger, .55f),
            NativeTrainAction.Recording => new TrainTheme(TrainButtonTone.Accent),
            NativeTrainAction.Clear => new TrainTheme(TrainButtonTone.Ghost).WithHover(
                Vector4.Lerp(TrainTheme.Color(ImGuiCol.FrameBg) with { W = 1 }, TrainTheme.Danger, .6f)),
            _ => new TrainTheme(TrainButtonTone.Ghost),
        };
        ImGui.PushFont(UiBuilder.IconFont);
        var clicked = theme.Button($"{icon.ToIconString()}###CompactTrainTool{(uint)action}", size);
        ImGui.PopFont();
        if (action == NativeTrainAction.Recording && ImGui.IsItemClicked(ImGuiMouseButton.Right) && (!_isS || _trainManager.RecordTrain))
            ToggleRecording(reselect: true);
        if (action == NativeTrainAction.ClearDead && _isS && ImGui.BeginPopupContextItem("##ClearDeadMenu"))
        {
            if (ImGui.MenuItem("仅核对击杀（不删除）")) VerifySKillsOnly();
            if (ImGui.MenuItem("清理已死并核对")) ClearDeadAcrossWorlds();
            ImGui.EndPopup();
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) ImGuiUtil.ImGui_HoveredToolTip(description);
        return clicked;
    }

    private static bool DrawCompactAction(TrainTheme theme, FontAwesomeIcon icon, string label, Vector2 size, bool enabled, string hint, float scale)
    {
        ImGui.BeginDisabled(!enabled);
        var clicked = IconLabelButton(theme, icon, label, size, scale);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(hint);
        return clicked;
    }

    /// <summary>
    /// A theme button showing an icon before its text. Narrow buttons fall back to the text alone,
    /// so the minimum widths used by the layout code are unchanged.
    /// </summary>
    private static bool IconLabelButton(TrainTheme theme, FontAwesomeIcon icon, string label, Vector2 size, float scale)
    {
        ImGui.PushID(label);
        var clicked = theme.Button("##IconLabel", size);
        ImGui.PopID();
        var min = ImGui.GetItemRectMin();
        var box = ImGui.GetItemRectSize();
        var color = theme.LabelColor;
        var iconFont = UiBuilder.IconFont;
        var fontSize = ImGui.GetFontSize();
        var iconSize = MathF.Round(fontSize * .82f);
        var cacheKey = (fontSize, (int)icon, label);
        Vector2 textSize;
        Vector2 glyphSize;
        var glyph = icon.ToIconString();
        if (!IconLabelSizeCache.TryGetValue(cacheKey, out var cached))
        {
            if (IconLabelSizeCache.Count > 256) IconLabelSizeCache.Clear();
            textSize = ImGui.CalcTextSize(label);
            float nativeSize;
            using (ImRaii.PushFont(iconFont))
            {
                glyphSize = ImGui.CalcTextSize(glyph);
                nativeSize = ImGui.GetFontSize();
            }
            glyphSize *= iconSize / Math.Max(1, nativeSize);
            IconLabelSizeCache[cacheKey] = (textSize, glyphSize);
        }
        else
        {
            (textSize, glyphSize) = cached;
        }
        var gap = 4 * scale;
        var withIcon = glyphSize.X + gap + textSize.X <= box.X - 8 * scale;
        var total = withIcon ? glyphSize.X + gap + textSize.X : textSize.X;
        var x = min.X + MathF.Floor((box.X - total) / 2);
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(min, min + box, true);
        if (withIcon)
        {
            draw.AddText(iconFont, iconSize, new(x, min.Y + MathF.Floor((box.Y - glyphSize.Y) / 2)), color, glyph, 0);
            x += glyphSize.X + gap;
        }
        draw.AddText(new(x, min.Y + MathF.Floor((box.Y - textSize.Y) / 2)), color, label);
        draw.PopClipRect();
        return clicked;
    }

    private void DrawNearbyChip(float scale, float height, bool compact)
    {
        var label = NearbyPlayersText.StartsWith("附近人数：", StringComparison.Ordinal)
            ? "附近 " + NearbyPlayersText["附近人数：".Length..] : NearbyPlayersText;
        var glyph = FontAwesomeIcon.Users.ToIconString();
        var iconSize = MathF.Round(ImGui.GetFontSize() * .78f);
        Vector2 glyphSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            glyphSize = ImGui.CalcTextSize(glyph) * (iconSize / Math.Max(1, ImGui.GetFontSize()));
        var textSize = ImGui.CalcTextSize(label);
        var padding = (compact ? 9 : 11) * scale;
        var gap = 5 * scale;
        var size = new Vector2(MathF.Ceiling(padding * 2 + glyphSize.X + gap + textSize.X), height);
        var min = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("附近玩家数量（不含自己）");
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, min + size, ImGui.GetColorU32(ImGuiCol.FrameBg, .45f), height / 2);
        var color = TrainTheme.Muted(.22f);
        draw.AddText(UiBuilder.IconFont, iconSize, new(min.X + padding, min.Y + MathF.Floor((height - glyphSize.Y) / 2)), color, glyph, 0);
        draw.AddText(new(min.X + padding + glyphSize.X + gap, min.Y + MathF.Floor((height - textSize.Y) / 2)), color, label);
    }

    private (uint WorldId, string WorldName) ResolveNextQueueTarget()
    {
        if (!_isS) return (0, string.Empty);
        var currentWorld = _trainManager.CurrentWorldId;
        var rev = _trainManager.RecordsRevision;
        var selectedWorld = _trainManager.SelectedWorldId;
        var leaderKey = _leader is { Enabled: true } ? $"{_leader.CurrentKey}|{_leader.Next?.WorldID ?? 0}" : string.Empty;
        var orderHash = 17;
        var tabOrder = _settings.HuntTrainWorldTabOrder;
        if (tabOrder != null)
            for (int i = 0; i < tabOrder.Count; i++) orderHash = unchecked(orderHash * 31 + (int)tabOrder[i]);

        if (_cachedQueueRevision == rev && _cachedQueueCurrentWorld == currentWorld &&
            _cachedQueueSelectedWorld == selectedWorld && _cachedQueueAllWorlds == AllWorldsSelected &&
            _cachedQueueSelectedIndex == _selectedIndex && _cachedQueueLeaderKey == leaderKey &&
            _cachedQueueOrderHash == orderHash)
            return _cachedQueueTarget;

        var result = ComputeNextQueueTarget(currentWorld);
        _cachedQueueRevision = rev;
        _cachedQueueCurrentWorld = currentWorld;
        _cachedQueueSelectedWorld = selectedWorld;
        _cachedQueueAllWorlds = AllWorldsSelected;
        _cachedQueueSelectedIndex = _selectedIndex;
        _cachedQueueLeaderKey = leaderKey;
        _cachedQueueOrderHash = orderHash;
        _cachedQueueTarget = result;
        return result;
    }

    private (uint WorldId, string WorldName) ComputeNextQueueTarget(uint currentWorld)
    {
        if (_leader is { Enabled: true })
        {
            if (_leader.Next is { WorldID: > 0 } leaderNext)
                return (leaderNext.WorldID, leaderNext.WorldName);
            if (_leader.Current is { WorldID: > 0 } leaderCurrent)
                return (leaderCurrent.WorldID, leaderCurrent.WorldName);
        }
        var selected = SelectedMacroMob;
        if (selected is { Dead: false, WorldID: > 0 })
        {
            if (selected.WorldID != currentWorld)
                return (selected.WorldID, selected.WorldName);
            var ordered = _trainManager.GetAllTrainRecords(_settings.HuntTrainWorldTabOrder);
            var idx = ordered.IndexOf(selected);
            if (idx >= 0)
            {
                for (var i = idx + 1; i < ordered.Count; i++)
                    if (!ordered[i].Dead && ordered[i].WorldID != 0)
                        return (ordered[i].WorldID, ordered[i].WorldName);
            }
            return (selected.WorldID, selected.WorldName);
        }
        foreach (var mob in _trainManager.GetAllTrainRecords(_settings.HuntTrainWorldTabOrder))
            if (!mob.Dead && mob.WorldID != 0)
                return (mob.WorldID, mob.WorldName);
        return (0, string.Empty);
    }

    private WorldTravelQueueEstimate ReadCurrentQueueEstimate()
    {
        if (!_isS || ReadQueueEstimate == null) return WorldTravelQueueEstimate.Empty;
        var (worldId, worldName) = ResolveNextQueueTarget();
        return ReadQueueEstimate(worldId, worldName);
    }

    private void DrawQueueEstimateChip(float scale, float height, bool compact)
    {
        var estimate = ReadCurrentQueueEstimate();
        if (!estimate.Available || string.IsNullOrEmpty(estimate.ChipText)) return;

        var icon = estimate.Level switch
        {
            WorldTravelQueueLevel.Queuing => FontAwesomeIcon.HourglassHalf,
            WorldTravelQueueLevel.Moderate => FontAwesomeIcon.Users,
            WorldTravelQueueLevel.Ready => FontAwesomeIcon.CheckCircle,
            WorldTravelQueueLevel.SameWorld => FontAwesomeIcon.Check,
            _ => FontAwesomeIcon.Clock,
        };
        var glyph = icon.ToIconString();
        var iconSize = MathF.Round(ImGui.GetFontSize() * .76f);
        Vector2 glyphSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            glyphSize = ImGui.CalcTextSize(glyph) * (iconSize / Math.Max(1, ImGui.GetFontSize()));

        var padding = (compact ? 9 : 11) * scale;
        var gap = 5 * scale;
        float MeasureWidth(string text) => MathF.Ceiling(padding * 2 + glyphSize.X + gap + ImGui.CalcTextSize(text).X);

        var fullWidth = MeasureWidth(estimate.ChipText);
        var compactWidth = MeasureWidth(estimate.CompactText);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var sameLineAvail = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X - ImGui.GetItemRectMax().X - spacing;

        string label;
        float width;
        if (fullWidth <= sameLineAvail + 0.5f)
        {
            ImGui.SameLine();
            label = estimate.ChipText;
            width = fullWidth;
        }
        else if (compactWidth <= sameLineAvail + 0.5f)
        {
            ImGui.SameLine();
            label = estimate.CompactText;
            width = compactWidth;
        }
        else
        {
            label = estimate.ChipText;
            width = MathF.Min(fullWidth, MathF.Max(compactWidth, ImGui.GetContentRegionAvail().X));
        }

        var size = new Vector2(width, height);
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##SQueueEstimateChip", size);
        var hovered = ImGui.IsItemHovered();
        var canSendQueueMacro = _macros != null && (estimate.QueuePosition > 0 || estimate.EstimatedSeconds > 0);
        var queueMacroText = canSendQueueMacro
            ? WorldTravelQueueModel.RenderQueueShout(_config.PointMacros.QueueShoutTemplate, estimate)
            : string.Empty;
        if (clicked && canSendQueueMacro)
        {
            if (_macros!.Busy) _trainActionMessage = "坐标宏正在发送，请稍候完成后再发排队宏";
            else
            {
                _macros.SendTemplate(queueMacroText, null, "S");
                _trainActionMessage = _macros.Busy ? "" : _macros.Status;
            }
        }
        if (hovered && estimate.Tooltip.Length > 0)
        {
            var tip = estimate.Tooltip;
            if (canSendQueueMacro)
                tip += _macros!.Busy
                    ? "\n宏正在发送中，请稍后再点发送排队宏"
                    : $"\n左键发送排队宏：{queueMacroText}";
            else if (_macros != null)
                tip += "\n有排队或队尾估算时，左键可发送排队宏（可在「功能 → 喊话模板 → 排队宏」修改）";
            ImGui.SetTooltip(tip);
        }
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
        {
            var currentTail = ReadQueueTailPosition?.Invoke() ?? 0;
            if (currentTail > 0) _queueTailDraft = currentTail;
            else if (_queueTailDraft <= 0) _queueTailDraft = 100;
            _focusQueueTailInput = true;
        }
        if (ImGui.BeginPopupContextItem("##SQueueEstimateMenu"))
        {
            ImGui.TextUnformatted("输入队尾人数估算等待时间");
            ImGui.SetNextItemWidth(120f * scale);
            if (_focusQueueTailInput)
            {
                ImGui.SetKeyboardFocusHere();
                _focusQueueTailInput = false;
            }
            // Do not use EnterReturnsTrue: clicking the adjacent 计算 button blurs InputInt and reverts uncommitted edits.
            ImGui.InputInt("##QueueTailInput", ref _queueTailDraft, 10, 50, flags: ImGuiInputTextFlags.AutoSelectAll);
            var enterPressed = ImGui.IsItemDeactivatedAfterEdit() &&
                (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter));
            _queueTailDraft = Math.Clamp(_queueTailDraft, 0, 5000);
            ImGui.SameLine(0, 6f * scale);
            if (ImGui.Button("计算") || enterPressed)
            {
                var (targetId, targetName) = ResolveNextQueueTarget();
                if (_queueTailDraft > 0) SetQueueTailPosition?.Invoke(_queueTailDraft, targetId, targetName);
                else ClearQueueTail?.Invoke();
                ImGui.CloseCurrentPopup();
            }
            var hasTail = (ReadQueueTailPosition?.Invoke() ?? 0) > 0;
            if (ImGui.MenuItem(hasTail ? "归零 / 清除队尾估算" : "归零（当前无估算）", enabled: hasTail))
            {
                ClearQueueTail?.Invoke();
                ImGui.CloseCurrentPopup();
            }
            ImGui.Separator();
            var canReset = estimate.SampleCount > 0 && ResetQueueSamples != null;
            if (ImGui.MenuItem(canReset ? $"重置跨服学习样本（已累计 {estimate.SampleCount} 次）" : "暂无本地跨服学习样本", enabled: canReset))
                ResetQueueSamples?.Invoke();
            ImGui.EndPopup();
        }

        var text = TrainTheme.Color(ImGuiCol.Text);
        var muted = TrainTheme.Muted(.22f);
        var (bgCol, fgCol) = estimate.Level switch
        {
            WorldTravelQueueLevel.SameWorld => (
                ImGui.GetColorU32(TrainTheme.Success with { W = hovered ? .19f : .12f }),
                ImGui.GetColorU32(Vector4.Lerp(text, TrainTheme.Success, .42f))),
            WorldTravelQueueLevel.Moderate => (
                ImGui.GetColorU32(TrainTheme.Warning with { W = hovered ? .21f : .14f }),
                ImGui.GetColorU32(Vector4.Lerp(text, TrainTheme.Warning, .38f))),
            WorldTravelQueueLevel.Busy => (
                ImGui.GetColorU32(Vector4.Lerp(TrainTheme.Warning, TrainTheme.Danger, .45f) with { W = hovered ? .24f : .16f }),
                ImGui.GetColorU32(Vector4.Lerp(text, TrainTheme.Warning, .48f))),
            WorldTravelQueueLevel.Queuing => (
                ImGui.GetColorU32(ImGuiCol.ButtonHovered, hovered ? .28f : .20f),
                ImGui.GetColorU32(text)),
            WorldTravelQueueLevel.Ready => (
                ImGui.GetColorU32(TrainTheme.Success with { W = hovered ? .28f : .20f }),
                ImGui.GetColorU32(Vector4.Lerp(text, TrainTheme.Success, .35f))),
            _ => (
                ImGui.GetColorU32(ImGuiCol.FrameBg, hovered ? .60f : .45f),
                muted),
        };

        var draw = ImGui.GetWindowDrawList();
        var radius = height / 2;
        draw.AddRectFilled(min, min + size, bgCol, radius);
        if (estimate.Level is WorldTravelQueueLevel.Queuing or WorldTravelQueueLevel.Moderate && estimate.QueueProgress > 0.01f)
        {
            var barH = MathF.Max(2f, 2f * scale);
            var barInset = radius * 0.65f;
            var barMaxW = MathF.Max(4f, size.X - barInset * 2);
            var barMin = new Vector2(min.X + barInset, min.Y + size.Y - barH - 1f);
            var barFill = new Vector2(barMin.X + barMaxW * Math.Clamp(estimate.QueueProgress, 0.04f, 1f), barMin.Y + barH);
            draw.AddRectFilled(barMin, barFill, ImGui.GetColorU32(ImGuiCol.ButtonHovered, .85f), barH / 2);
        }

        var textSize = ImGui.CalcTextSize(label);
        draw.PushClipRect(min, min + size, true);
        draw.AddText(UiBuilder.IconFont, iconSize, new(min.X + padding, min.Y + MathF.Floor((height - glyphSize.Y) / 2)), fgCol, glyph, 0);
        draw.AddText(new(min.X + padding + glyphSize.X + gap, min.Y + MathF.Floor((height - textSize.Y) / 2)), fgCol, label);
        draw.PopClipRect();
    }

    private void DrawSplitMacroChip(float scale, float height, bool compact)
    {
        if (!_isS || _macros == null) return;
        var glyph = FontAwesomeIcon.Bullhorn.ToIconString();
        var iconSize = ImGui.GetFontSize() * (compact ? 0.85f : 0.90f);
        Vector2 glyphSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            glyphSize = ImGui.CalcTextSize(glyph) * (iconSize / MathF.Max(1f, ImGui.GetFontSize()));

        var padding = (compact ? 9 : 11) * scale;
        var gap = 5 * scale;
        float MeasureWidth(string text) => MathF.Ceiling(padding * 2 + glyphSize.X + gap + ImGui.CalcTextSize(text).X);

        const string fullLabel = "分流宏";
        const string compactLabel = "分流";
        var fullWidth = MeasureWidth(fullLabel);
        var compactWidth = MeasureWidth(compactLabel);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var sameLineAvail = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X - ImGui.GetItemRectMax().X - spacing;

        string label;
        float width;
        if (fullWidth <= sameLineAvail + 0.5f)
        {
            ImGui.SameLine();
            label = fullLabel;
            width = fullWidth;
        }
        else if (compactWidth <= sameLineAvail + 0.5f)
        {
            ImGui.SameLine();
            label = compactLabel;
            width = compactWidth;
        }
        else
        {
            label = fullLabel;
            width = fullWidth;
        }

        var size = new Vector2(width, height);
        var min = ImGui.GetCursorScreenPos();
        var busy = _macros.Busy;
        var template = string.IsNullOrWhiteSpace(_config.PointMacros.SplitShoutTemplate)
            ? HuntPointMacroSettings.DefaultSplitMacro
            : _config.PointMacros.SplitShoutTemplate;
        var clicked = ImGui.InvisibleButton("##SSplitMacroChip", size);
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();
        if (clicked && !busy)
        {
            _macros.SendTemplate(template, SelectedMacroMob, "S");
            _trainActionMessage = _macros.Busy ? "" : _macros.Status;
        }
        if (hovered)
        {
            var tip = busy
                ? "坐标宏正在发送，请稍候完成后再发分流宏"
                : $"点击发送分流宏（可在「功能 → 喊话模板 → 分流宏」修改）\n{template}";
            ImGui.SetTooltip(tip);
        }

        var text = TrainTheme.Color(ImGuiCol.Text);
        var fg = busy
            ? ImGui.GetColorU32(TrainTheme.Muted(.35f))
            : ImGui.GetColorU32(hovered ? Vector4.One : Vector4.Lerp(text, TrainTheme.Color(ImGuiCol.CheckMark), .18f));
        var bg = busy
            ? ImGui.GetColorU32(ImGuiCol.FrameBg, .35f)
            : active
                ? ImGui.GetColorU32(ImGuiCol.ButtonActive, .85f)
                : hovered
                    ? ImGui.GetColorU32(ImGuiCol.ButtonHovered, .42f)
                    : ImGui.GetColorU32(ImGuiCol.FrameBg, .55f);

        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, min + size, bg, height / 2);
        var textSize = ImGui.CalcTextSize(label);
        draw.PushClipRect(min, min + size, true);
        draw.AddText(UiBuilder.IconFont, iconSize, new(min.X + padding, min.Y + MathF.Floor((height - glyphSize.Y) / 2)), fg, glyph, 0);
        draw.AddText(new(min.X + padding + glyphSize.X + gap, min.Y + MathF.Floor((height - textSize.Y) / 2)), fg, label);
        draw.PopClipRect();
    }

    private static void DrawStatusTag(string label, Vector4 hue, float scale)
    {
        var textSize = ImGui.CalcTextSize(label);
        var size = new Vector2(textSize.X + 10 * scale, textSize.Y + 2 * scale);
        var min = ImGui.GetCursorScreenPos() - new Vector2(0, scale);
        ImGui.Dummy(new(size.X, textSize.Y));
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, min + size, ImGui.GetColorU32(hue with { W = .16f }), 3 * scale);
        draw.AddText(min + new Vector2(5 * scale, scale), ImGui.GetColorU32(hue), label);
    }

    /// <summary>Round kill marker: an empty ring while alive, a filled red check once killed.</summary>
    private static bool DeadToggle(ref bool dead, float scale, bool compact)
    {
        var side = ImGui.GetFrameHeight();
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##dead", new(side, side));
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetTooltip(dead ? "取消死亡标记" : "标记为已击杀");
        if (clicked) dead = !dead;
        var draw = ImGui.GetWindowDrawList();
        var center = min + new Vector2(side / 2);
        var radius = compact ? MathF.Min(side * .42f, 8.0f * scale) : MathF.Min(side * .46f, 9.5f * scale);
        if (dead)
        {
            draw.AddCircleFilled(center, radius, ImGui.GetColorU32(hovered ? Vector4.Lerp(TrainTheme.Danger, Vector4.One, .15f) : TrainTheme.Danger));
            var r = radius * .5f;
            var white = ImGui.GetColorU32(new Vector4(1, 1, 1, 1));
            var stroke = MathF.Max(1.5f, 1.8f * scale);
            draw.AddLine(center + new Vector2(-r, 0), center + new Vector2(-r * .3f, r * .7f), white, stroke);
            draw.AddLine(center + new Vector2(-r * .3f, r * .7f), center + new Vector2(r, -r * .6f), white, stroke);
        }
        else
        {
            if (hovered) draw.AddCircleFilled(center, radius, ImGui.GetColorU32(ImGuiCol.FrameBgHovered));
            draw.AddCircle(center, radius, hovered ? ImGui.GetColorU32(ImGuiCol.Text) : TrainTheme.Muted(.45f), 0, MathF.Max(1.2f, 1.5f * scale));
        }
        return clicked;
    }
}
