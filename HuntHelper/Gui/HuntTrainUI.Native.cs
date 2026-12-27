using Dalamud.Bindings.ImGui;
using HuntHelper.Gui.Native;
using HuntHelper.Gui.Resource;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace HuntHelper.Gui;

public partial class HuntTrainUI
{
    internal bool NativePresentation { get; set; }
    private string? _nativePanel;
    private string? _nativePopup;
    private bool _focusTrainSettings;
    private bool _nativeSettingsOpen;
    private int _nativeSettingsFocusId;
    private List<HuntTrainMob>? _nativeClearRecords;
    private uint? _nativeClearWorld;
    private string _nativeClearLabel = "";
    private string _nativeClearToken = "";
    private bool _nativeClearAll;
    private readonly HashSet<uint> _nativeVisitedWorlds = new();
    private static string NativeKey(HuntTrainMob mob) => $"{mob.WorldID}/{mob.TerritoryID}/{mob.MapID}/{mob.MobID}/{mob.Instance}";

    private static uint VersionKey(int? version) => version.HasValue ? (uint)version.Value : uint.MaxValue;

    // Both presentations need tab synchronization, but only native windows need native rows and labels.
    private (HuntTrainWorld Current, IReadOnlyList<HuntTrainWorld> Worlds, TrainView View) PrepareTrainTabs()
    {
        var current = _trainManager.GetCurrentWorld();
        var worlds = _trainManager.GetWorlds();
        EnsureVisibleWorld(worlds, current.WorldID);
        _settings.HuntTrainWorldTabOrder ??= new();
        var worldOrder = _settings.HuntTrainWorldTabOrder;
        if (WorldTabOrder.Synchronize(worldOrder, worlds.Select(w => w.WorldID))) _config.Save();
        var world = DisplayWorldId;
        // Optional placeholders only fill missing hunts in expansions with real records.
        _versions.ShowEmptyRosters = false;
        var groups = CurrentGroups();
        var orderChanged = false;
        if (!_settings.NativeVersionOrderInitialized)
        {
            foreach (var savedOrder in _settings.HuntTrainVersionTabOrders.Values)
                if (savedOrder.Remove(uint.MaxValue)) { savedOrder.Insert(0, uint.MaxValue); orderChanged = true; }
            _settings.NativeVersionOrderInitialized = true; orderChanged = true;
        }
        if (!_settings.HuntTrainVersionTabOrders.TryGetValue(world, out var versionOrder))
            _settings.HuntTrainVersionTabOrders[world] = versionOrder = new();
        var hadAll = versionOrder.Contains(uint.MaxValue);
        orderChanged |= WorldTabOrder.Synchronize(versionOrder, groups.Select(g => VersionKey(g.Version)));
        if (!hadAll && versionOrder.Remove(uint.MaxValue)) { versionOrder.Insert(0, uint.MaxValue); orderChanged = true; }
        if (orderChanged) _config.Save();
        if (_nativeVisitedWorlds.Add(world)) _versions.Select(world, null);
        var view = ResolveTrainView(groups);
        ClampSelection(view.Visible);
        return (current, worlds, view);
    }

    internal NativeTrainSnapshot NativeSnapshot()
    {
        var (current, worlds, view) = PrepareTrainTabs();
        var world = DisplayWorldId;
        var worldOrder = _settings.HuntTrainWorldTabOrder;
        var versionOrder = _settings.HuntTrainVersionTabOrders[world];
        var records = _mobList;
        var (groups, selected, visible) = view;
        var version = selected.Version;
        var nativeVisible = _huntTrainWindowVisible && NativePresentation;
        var leader = nativeVisible ? GetLeaderView() : null;
        var rows = (nativeVisible ? visible : Enumerable.Empty<int>()).Select(index =>
        {
            var mob = records[index];
            var mapName = MapHelpers.GetMapName(mob.TerritoryID);
            var tooltip = HuntRecordTooltip.Format(mob, mapName);
            var reason = GetMoveProblem(mob);
            var teleportProblem = _automation.GetHuntTeleportProblem(mob, !_isS);
            var displayName = _isS && HuntMobMarkerPalette.IsSSMain(mob.MobID) ? "[SS] " + mob.Name : mob.Name;
            return new NativeTrainRow(NativeKey(mob), mob.TerritoryID, mob.Instance, mapName,
                displayName, false, mob.Dead, index == _selectedIndex, teleportProblem.Length == 0, reason.Length == 0,
                reason, tooltip.Text,
                TeleportTooltip(mob, teleportProblem), mob.WorldID, mob.WorldName,
                IsLeaderCurrent(mob), TriggerLabel(mob), _automation.IsTravelTarget(mob), tooltip.Origin, tooltip.Update,
                _isS && HuntHelper.Managers.HuntPointMacroManager.UsesRiftPointMacro(mob, "S"));
        }).ToList();
        if (!AllWorldsSelected && rows.Count > 0 && _settings.HuntTrainShowMissingRoster && version is >= 2)
        {
            var roster = _roster.Snapshot(world, version.Value, records, territory => _automation.GetMapInstances(world, territory));
            rows.AddRange(roster.Missing.Select(slot => new NativeTrainRow("", slot.TerritoryId, slot.Instance,
                slot.TerritoryId == 0 ? "地图待识别" : MapHelpers.GetMapName(slot.TerritoryId), slot.Entry.Name,
                true, false, false, false, false, "尚未发现", "该服务器、该分线尚无此怪记录", WorldId: world)));
        }
        var status = new[] { _relayStatus?.Invoke(), _macros?.Status, _navigation.LastMessage, _automation.CrystalTravelStatus, _trainActionMessage, _trainManager.ActionError }
            .LastOrDefault(message => !string.IsNullOrWhiteSpace(message)) ?? "";
        var queueEst = _isS && nativeVisible ? ReadCurrentQueueEstimate() : WorldTravelQueueEstimate.Empty;
        var allFilterLabel = _isS
            ? (_allSFilter != STrainAllFilter.All ? STrainAllFilterHelper.ChipLabel(_allSFilter) : "全部")
            : (_allAFilter != ATrainAllFilter.All ? ATrainAllFilterHelper.ChipLabel(_allAFilter) : "全部");
        IReadOnlyList<NativeTrainTab>? allFilters = null;
        if (nativeVisible)
        {
            var allMobs = _trainManager.GetAllTrainRecords(_settings.HuntTrainWorldTabOrder);
            allFilters = _isS
                ? STrainAllFilterHelper.AllValues
                    .Select(f => new NativeTrainTab((uint)f, $"{STrainAllFilterHelper.Label(f)} ({STrainAllFilterHelper.CountMatches(allMobs, _versions.VersionOf, f)})", _allSFilter == f))
                    .ToArray()
                : ATrainAllFilterHelper.AllValues
                    .Select(f => new NativeTrainTab((uint)f, $"{ATrainAllFilterHelper.Label(f)} ({ATrainAllFilterHelper.CountMatches(allMobs, _versions.VersionOf, f)})", _allAFilter == f))
                    .ToArray();
        }
        return new(nativeVisible, _rankLabel, world, current.WorldName, NearbyPlayersText, _trainManager.CanRecord,
            _patrolActive(), _navigation.OwnsMovement, status,
            worldOrder.Select(id => worlds.First(w => w.WorldID == id)).Select(w => new NativeTrainTab(w.WorldID, $"{w.WorldName} ({w.Count})", w.WorldID == world)).ToArray(),
            versionOrder.Select(id => groups.First(g => VersionKey(g.Version) == id)).Select(g => new NativeTrainTab(VersionKey(g.Version), g.DisplayLabel, g.Version == version)).ToArray(), rows,
            _nativeClearRecords == null ? null : new NativeClearSnapshot(_nativeClearToken, _rankLabel, _nativeClearLabel,
                _nativeClearRecords.Count, _nativeClearRecords.Select(m => m.WorldID).Distinct().Count(), _nativeClearAll), AllWorldsSelected, leader, _trainManager.RecordingSuppressed, _trainManager.RecordingSummary,
            queueEst.Available ? queueEst.ChipText : string.Empty, allFilterLabel, allFilters);
    }

    internal void NativeDispatch(NativeTrainRequest request)
    {
        if (request.Action is >= NativeTrainAction.LeaderToggle and <= NativeTrainAction.LeaderUndo ||
            request.Action == NativeTrainAction.LeaderCoords)
        {
            DispatchLeader(request);
            return;
        }
        if (request.Action == NativeTrainAction.Close) { CancelNativeClear(); _nativeSettingsOpen = false; _huntTrainWindowVisible = false; return; }
        if (request.Action is NativeTrainAction.ConfirmClear or NativeTrainAction.CancelClear)
        {
            if (_nativeClearRecords == null || request.Key != _nativeClearToken) return;
            if (request.Action == NativeTrainAction.ConfirmClear) ConfirmNativeClear(); else CancelNativeClear();
            return;
        }
        if (request.Action == NativeTrainAction.World) { SelectDisplayedWorld(request.World); return; }
        if (request.Action == NativeTrainAction.AllWorlds) { SelectAllWorlds(); return; }
        if (request.Action == NativeTrainAction.AllFilter)
        {
            if (uint.TryParse(request.Key, out var filterId))
            {
                if (_isS && Enum.IsDefined(typeof(STrainAllFilter), (int)filterId))
                    SelectAllSFilter((STrainAllFilter)(int)filterId);
                else if (!_isS && Enum.IsDefined(typeof(ATrainAllFilter), (int)filterId))
                    SelectAllAFilter((ATrainAllFilter)(int)filterId);
            }
            return;
        }
        if (request.Action == NativeTrainAction.Finder) { _toggleFinder(); return; }
        // Recording belongs to the train, even if the displayed tab changed since the native snapshot.
        if (request.Action == NativeTrainAction.Recording) { ToggleRecording(request.Value); return; }
        if (request.Action == NativeTrainAction.NarrowRift) { ToggleRiftWindow(); return; }
        if (request.Action == NativeTrainAction.StopMovement)
        {
            if (!_patrolActive() && _navigation.OwnsMovement) _navigation.Stop();
            return;
        }
        if (request.Action == NativeTrainAction.ToggleHuntMap) { _toggleHuntMap(); return; }
        if (request.Action == NativeTrainAction.Macros) { _toggleMacros?.Invoke(); return; }
        if (request.Action == NativeTrainAction.OtherRank) { _toggleOther?.Invoke(); return; }
        if (request.Action == NativeTrainAction.SwitchLegacy) { _nativeSettingsOpen = false; _config.SetNativeHuntWindows(false); return; }
        if (request.Action == NativeTrainAction.ToggleQuickBar) { _settings.ShowQuickBar = !_settings.ShowQuickBar; _config.Save(); return; }
        if (request.Action == NativeTrainAction.Export) { _exportWindow.Toggle(); return; }
        if (request.Action == NativeTrainAction.Backups)
        {
            _backupWindow.Toggle();
            if (!_backupWindow.IsOpen) { _pendingRestore = null; _openRestore = false; }
            return;
        }
        if (request.Action == NativeTrainAction.Settings)
        {
            if (NativePresentation)
            {
                _nativeSettingsOpen = !_nativeSettingsOpen;
                if (_nativeSettingsOpen) _nativeSettingsFocusId++;
            }
            else
            {
                _nativePanel = _nativePanel == "设置" ? null : "设置";
                _focusTrainSettings = _nativePanel != null;
            }
            return;
        }
        if (request.Action == NativeTrainAction.Import)
        {
            var code = ""; try { code = ImGui.GetClipboardText(); } catch { }
            _trainManager.Import(code);
            if (!_importWindow.IsOpen) _importWindow.Toggle();
            return;
        }
        if (request.Action == NativeTrainAction.ClearDead)
        {
            if (request.Value && _isS) VerifySKillsOnly();
            else ClearDeadAcrossWorlds();
            return;
        }
        if (request.Action == NativeTrainAction.ClearAll) { RequestNativeClear(allWorlds: true); return; }
        // Discard stale row actions if the player changes tabs before a native click is processed.
        if (request.World != DisplayWorldId) return;
        var index = _mobList.FindIndex(m => NativeKey(m) == request.Key);
        var mob = index >= 0 ? _mobList[index] : null;
        if (mob != null && !VisibleIndices.Contains(index)) return;
        switch (request.Action)
        {
            case NativeTrainAction.Version:
                if (uint.TryParse(request.Key, out var key)) _versions.Select(request.World, key == uint.MaxValue ? null : (int)key);
                _trainActionMessage = ""; break;
            case NativeTrainAction.EditTrigger when _isS && mob != null: OpenTriggerEditor(mob); break;
            case NativeTrainAction.ThankTrigger when _isS && mob != null: OpenTriggerThanks(mob); break;
            case NativeTrainAction.Select when mob != null:
                SelectRecordAndOpenMap(index); break;
            case NativeTrainAction.SelectOnly when mob != null: _selectedIndex = index; break;
            case NativeTrainAction.Map when mob != null: _trainManager.OpenMap(mob, true); break;
            case NativeTrainAction.Teleport when mob != null: TeleportRecord(mob, _openMap); break;
            case NativeTrainAction.Move when mob != null && GetMoveProblem(mob).Length == 0:
                _navigation.TryMoveToHunt(mob); break;
            case NativeTrainAction.Coordinates when mob != null:
                if (_settings.ClickCoordOpensMap) SelectRecordAndOpenMap(index);
                else _selectedIndex = index;
                _macros?.Send(mob, _rankLabel);
                break;
            case NativeTrainAction.Dead when mob != null:
                _trainManager.SetDead(mob, request.Value); if (mob.Dead && index == _selectedIndex) SelectNext(); break;
            case NativeTrainAction.Revive:
                var count = _trainManager.RestoreRecords(VisibleMobs, AllWorldsSelected);
                _trainActionMessage = _trainManager.ActionError ?? $"已恢复 {count} 条记录为存活"; break;
            case NativeTrainAction.Clear:
                RequestNativeClear(); break;
            case NativeTrainAction.ClearVersion:
                if (uint.TryParse(request.Key, out var clearVersion))
                {
                    var group = CurrentGroups().Find(g => (g.Version.HasValue ? (uint)g.Version.Value : uint.MaxValue) == clearVersion);
                    if (group.Count > 0) ClearVersionTab(group.Version);
                }
                break;
            case NativeTrainAction.RowUp when mob != null:
            case NativeTrainAction.RowDown when mob != null:
                var indices = VisibleIndices;
                var rowPosition = indices.IndexOf(index);
                if (rowPosition < 0) break;
                var offset = rowPosition + (request.Action == NativeTrainAction.RowUp ? -1 : 1);
                if (offset < 0 || offset >= indices.Count) break;
                if (_isS && AllWorldsSelected)
                {
                    var original = VisibleMobs;
                    var moved = original.ToList();
                    (moved[rowPosition], moved[offset]) = (moved[offset], moved[rowPosition]);
                    ApplyTrainChange(() => ReorderSAll(original, moved));
                }
                else if (_mobList[indices[offset]].WorldID == mob.WorldID)
                    ApplyTrainChange(() => _trainManager.SwapTrainMobs(mob, _mobList[indices[offset]]));
                break;
            case NativeTrainAction.RemoveRow when mob != null:
                if (!VisibleMobs.Contains(mob)) break;
                if (_navigation.IsMovingTo(mob)) _navigation.Stop();
                ApplyTrainChange(() => _trainManager.TrainRemove(mob)); break;
            case NativeTrainAction.ShiftWorld:
            case NativeTrainAction.ShiftVersion:
                if (uint.TryParse(request.Key, out var tab))
                {
                    var tabOrder = request.Action == NativeTrainAction.ShiftWorld ? _settings.HuntTrainWorldTabOrder : _settings.HuntTrainVersionTabOrders[request.World];
                    if (WorldTabOrder.MoveBy(tabOrder, tab, request.Value ? 1 : -1)) _config.Save();
                }
                break;
            case NativeTrainAction.DeleteWorld:
                if (uint.TryParse(request.Key, out var deleted))
                {
                    var stop = _trainManager.GetTrainRecords(deleted).Any(_navigation.IsMovingTo);
                    if (_trainManager.DeleteWorld(deleted))
                    {
                        if (stop) _navigation.Stop();
                        _settings.HuntTrainWorldTabOrder.Remove(deleted); _selectedByWorld.Remove(deleted); _versions.Forget(deleted);
                        EnsureVisibleWorld(_trainManager.GetWorlds(), _trainManager.CurrentWorldId); _config.Save();
                    }
                }
                break;
            case NativeTrainAction.ReorderRow when mob != null:
                var currentVersion = _versions.Selected(request.World, _mobList);
                if (request.VersionTab != (currentVersion.HasValue ? (uint)currentVersion.Value : uint.MaxValue)) break;
                var target = _mobList.FirstOrDefault(m => NativeKey(m) == request.Target);
                var acrossS = _isS && AllWorldsSelected;
                if (target == null || target == mob || (!acrossS && target.WorldID != mob.WorldID)) break;
                var visible = acrossS ? VisibleMobs : VisibleMobs.Where(row => row.WorldID == mob.WorldID).ToList();
                if (!visible.Contains(target)) break;
                var reordered = visible.ToList(); reordered.Remove(mob);
                reordered.Insert(reordered.IndexOf(target) + (request.Value ? 1 : 0), mob);
                if (acrossS) ApplyTrainChange(() => ReorderSAll(visible, reordered));
                else ApplyTrainChange(() => _trainManager.ReorderTrainMobs(visible, reordered, AllWorldsSelected));
                break;
            case NativeTrainAction.ReorderWorld:
            case NativeTrainAction.ReorderVersion:
                if (uint.TryParse(request.Key, out var sourceId) && uint.TryParse(request.Target, out var targetId))
                {
                    var order = request.Action == NativeTrainAction.ReorderWorld ? _settings.HuntTrainWorldTabOrder : _settings.HuntTrainVersionTabOrders[request.World];
                    if (WorldTabOrder.MoveRelative(order, sourceId, targetId, request.Value)) _config.Save();
                }
                break;
        }
    }

    private void RequestNativeClear(bool allWorlds = false)
    {
        _nativeClearWorld = AllWorldsSelected || allWorlds ? null : DisplayWorldId;
        _nativeClearAll = allWorlds;
        _nativeClearToken = Guid.NewGuid().ToString("N");
        _nativeClearRecords = allWorlds ? _trainManager.GetAllTrainRecords() : VisibleMobs.ToList();
        var server = _nativeClearWorld.HasValue
            ? _trainManager.GetWorlds().FirstOrDefault(w => w.WorldID == _nativeClearWorld)?.WorldName ?? "当前服务器"
            : "全部服务器";
        _nativeClearLabel = allWorlds ? $"全部服务器 / 全部版本（{_rankLabel}怪）" : $"{server} / {VersionLabel}";
    }

    private void CancelNativeClear()
    {
        _nativeClearRecords = null; _nativeClearToken = "";
    }

    private void ConfirmNativeClear()
    {
        if (_nativeClearRecords == null) return;
        var captured = _nativeClearRecords;
        var stopNavigation = captured.Any(_navigation.IsMovingTo);
        var before = _trainManager.GetAllTrainRecords().Count;
        var previousWorld = _trainManager.SelectedWorldId;
        try
        {
            if (!_nativeClearWorld.HasValue) _trainManager.RemoveRecordsAcrossWorlds(captured);
            else
            {
                _trainManager.SelectWorld(_nativeClearWorld.Value);
                _trainManager.RemoveRecords(captured, pauseRecording: true);
            }
        }
        finally { _trainManager.SelectWorld(previousWorld); }
        var removed = before - _trainManager.GetAllTrainRecords().Count;
        if (_trainManager.ActionError == null && removed > 0)
        {
            if (stopNavigation) _navigation.Stop();
            if (_nativeClearAll && !_isS && _patrolActive()) _stopPatrol();
        }
        _trainActionMessage = _trainManager.ActionError ?? $"已清除 {removed} 条记录，可在备份撤销中恢复";
        CancelNativeClear(); ClampSelection();
    }

    private void DrawNativeDialogs()
    {
        if (_trainManager.ImportFromIPC)
        {
            _trainManager.ImportFromIPC = false;
            if (!_importWindow.IsOpen) _importWindow.Toggle();
        }
        if (_nativePanel == null) return;
        var scale = ImGui.GetFontSize() / 14f;
        using var surface = TrainTheme.NativeSurface(scale);
        using var polish = TrainTheme.Polish(scale);
        var open = true;
        if (_focusTrainSettings)
        {
            if (_nativePanel == "设置") ImGui.SetNextWindowFocus();
            _focusTrainSettings = false;
        }
        ImGui.SetNextWindowSize(new Vector2(420, 180), ImGuiCond.FirstUseEver);
        using var bgAlpha = TrainTheme.WindowBgAlpha(_config.WindowBgOpacity);
        if (ImGui.Begin($"{(_isS ? "S 怪记录" : "狩猎车")} · {_nativePanel}###NativeTrainTools{_rankLabel}", ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (_nativePopup != null) { ImGui.OpenPopup(_nativePopup); _nativePopup = null; }
            if (_nativePanel == "设置") DrawTrainSettings();
            if (_nativePanel == "导入" && ImGui.Button("重新读取剪贴板"))
            { _trainManager.Import(ImGui.GetClipboardText()); ImGui.OpenPopup($"{GuiResources.HuntTrainGuiText["ImportWindowTitle"]}##popup"); }
            DrawImportWindowModal();
            if (_teleportManager.TeleportPluginNotFound) ImGui.OpenPopup($"{GuiResources.HuntTrainGuiText["TeleportWindowTitle"]}##ModalPopupWindowThingymajig");
            DrawTeleportPluginNotFoundModal();
        }
        ImGui.End();
        if (!open) _nativePanel = null;
    }

    internal NativeFormSnapshot NativeSettingsSnapshot()
    {
        if (!_nativeSettingsOpen || !NativePresentation || !_huntTrainWindowVisible)
            return NativeFormSnapshot.Hidden;
        var rows = new List<NativeFormRow>
        {
            new("h-display", "显示与窗口", NativeFormKind.Heading),
            new("use-native", "使用游戏原生风格界面（取消切回原版）", NativeFormKind.Check, _config.UseNativeHuntWindows.ToString(),
                Tooltip: "取消勾选后立即切回原版 ImGui 界面，数据与设置完全保留。"),
            new("missing", "显示未发现占位（已有记录的版本）", NativeFormKind.Check, _settings.HuntTrainShowMissingRoster.ToString()),

            new("h-record", "录制与情报同步", NativeFormKind.Heading),
            new("capture-sonar", $"录制 Sonar 的 {_rankLabel} 怪", NativeFormKind.Check, _settings.HuntTrainCaptureSonar.ToString(),
                Tooltip: _isS
                    ? "开启录制时补录 Sonar 列表中存活的 S 怪，同服按发现时间排列。录制中也会接收聊天播报。"
                    : "开录时补录 Sonar 存活列表，之后接收聊天播报。只收所选服和版本，找怪时按任务地图筛选。"),
            new("capture-nest", $"录制雀巢的存活 {_rankLabel} 怪", NativeFormKind.Check, _settings.HuntTrainCaptureNest.ToString(),
                Tooltip: _isS
                    ? "开录时读取 1 次雀巢全服近 2 分钟存活播报（录制期间不再定时轮询），不覆盖已有记录。"
                    : "开录时读取 1 次雀巢存活播报与历史旧点（录制期间不再定时轮询）。找怪时只收所选地图，巡逻时暂停补录。"),
            new("sync-kills", _isS ? "同步 Sonar S 怪击杀标记" : "同步 A 怪击杀标记", NativeFormKind.Check,
                (_isS ? _config.SonarSyncSKills : _config.SonarSyncAKills).ToString()),
            new("death-monitor", $"自动监测 {_rankLabel} 怪死亡", NativeFormKind.Check,
                (_isS ? _config.HuntSDeathMonitoring : _config.HuntDeathMonitoring).ToString()),
        };
        if (!_isS)
        {
            rows.Add(new("h-link", "快捷与联动", NativeFormKind.Heading));
            rows.Add(new("traffic-mode", "堵车模式", NativeFormKind.Check, _settings.EnableTrafficMacro.ToString(),
                Tooltip: "默认关闭。开启后在 A 车悬浮条显示「堵车」按钮，自动发下一只怪最近大水晶等待（有分线则直接发 A 怪点位）。"));
            rows.Add(new("auto-broadcast", "自动播报", NativeFormKind.Check, _settings.ATrainAutoBroadcast.ToString(),
                Tooltip: "默认关闭。开启后，本服当前地图的 A 怪开怪降至 80% 血自动报点（模板可在 功能 → 喊话模板 → A 80%播报 修改）；降至 30% 血自动播报下一站；击杀后自动切换地图标点，并在奖励结算弹出后立即补发一次当前的下一站。"));
            rows.Add(new("click-coord-map", "点击坐标同时打开地图", NativeFormKind.Check, _settings.ClickCoordOpensMap.ToString(),
                Tooltip: "默认开启。点击怪行的「坐标」按钮时，与点击怪名一样弹出游戏地图并标点。"));
            rows.Add(new("auto-teleport-zone", "整图打完自动传送", NativeFormKind.Check, _settings.ATrainAutoTeleportOnZoneClear.ToString(),
                Tooltip: "默认关闭。本服当前地图（及当前分线）的 A 怪全部击杀后，自动传送到下一张图最近已解锁大水晶。战斗中会自动预存，脱战后传送；如同时开启自动播报，会先补发完下一站再传。"));
        }
        else
        {
            rows.Add(new("h-link", "快捷与联动", NativeFormKind.Heading));
            rows.Add(new("s-trigger-overlay", "触发悬浮窗", NativeFormKind.Check, _config.ShowSTriggerOverlay.ToString(),
                Tooltip: "默认关闭（也可用 /hhsc 切换）。开启后仅在进入 2.0~7.0 对应 S 怪地图时自动浮现，包含农怪/采集/舍弃(鱼粉、鸟蛋、秧鸡肉)/HQ 牛排/连续危命/小异亚人数统计与 ET 月相提示。"));
        }
        rows.Add(new("et-to-local", "ET 转换为现实时间", NativeFormKind.Check, _config.ConvertEtToLocalTime.ToString(),
            Tooltip: "默认关闭。开启后，在聊天栏中的 ET 时间（如 ET12:00、ET1200 或独立 ET 图标）末尾附加对应的本地时间。不影响 S 车带车模式读取公屏 ET。"));
        return new(true, Array.Empty<NativeFormChoice>(), rows, "所有修改立即生效并保存", FocusRequest: _nativeSettingsFocusId);
    }

    internal void NativeSettingsDispatch(NativeFormRequest request)
    {
        if (request.Key == "close") { _nativeSettingsOpen = false; return; }
        var on = request.Value == "True";
        var changed = true;
        switch (request.Key)
        {
            case "use-native":
                _nativeSettingsOpen = false;
                _config.SetNativeHuntWindows(on);
                return;
            case "missing": _settings.HuntTrainShowMissingRoster = on; break;
            case "capture-sonar": _settings.HuntTrainCaptureSonar = on; break;
            case "capture-nest": _settings.HuntTrainCaptureNest = on; break;
            case "sync-kills":
                if (_isS) _config.SonarSyncSKills = on; else _config.SonarSyncAKills = on; break;
            case "death-monitor":
                if (_isS) _config.HuntSDeathMonitoring = on; else _config.HuntDeathMonitoring = on; break;
            case "traffic-mode": if (!_isS) _settings.EnableTrafficMacro = on; else changed = false; break;
            case "auto-broadcast": if (!_isS) _settings.ATrainAutoBroadcast = on; else changed = false; break;
            case "auto-teleport-zone": if (!_isS) _settings.ATrainAutoTeleportOnZoneClear = on; else changed = false; break;
            case "s-trigger-overlay": if (_isS) _config.ShowSTriggerOverlay = on; else changed = false; break;
            case "click-coord-map": _settings.ClickCoordOpensMap = on; break;
            case "et-to-local": _config.ConvertEtToLocalTime = on; break;
            default: changed = false; break;
        }
        if (!changed) return;
        SaveSettings();
        _config.Save();
    }
}
