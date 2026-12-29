using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using HuntHelper.Gui.Native;
using HuntHelper.Gui.Resource;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace HuntHelper.Gui;

public partial class HuntTrainUI : IDisposable
{
    private readonly TrainManager _trainManager;
    private readonly Configuration _config;
    private readonly HuntTrainSettings _settings;
    private readonly string _rankLabel;
    private readonly bool _isS;
    private readonly Func<string>? _relayStatus;
    private readonly Action? _toggleOther;
    private readonly HuntPointMacroManager? _macros;
    private readonly Action? _toggleMacros;
    private readonly NavigationManager _navigation;
    private readonly Action _toggleFinder;
    private readonly Action _toggleHuntMap;
    private readonly Func<bool> _patrolActive;
    private readonly Action _stopPatrol;
    private readonly TrainVersionFilter _versions;
    private readonly HuntRoster _roster;
    private HuntRosterSnapshot? _rosterSnapshot;
    private readonly TrainVersionTabBar _versionTabs = new();
    private readonly Dictionary<uint, int> _selectedByWorld = new();
    private uint? _displayedWorld;
    private bool AllWorldsSelected { get; set; }
    private uint DisplayWorldId => AllWorldsSelected ? uint.MaxValue : _trainManager.SelectedWorldId;
    private STrainAllFilter _allSFilter = STrainAllFilter.All;
    private ATrainAllFilter _allAFilter = ATrainAllFilter.All;
    private bool HasActiveAllSFilter => _isS && AllWorldsSelected && _allSFilter != STrainAllFilter.All;
    private bool HasActiveAllAFilter => !_isS && AllWorldsSelected && _allAFilter != ATrainAllFilter.All;
    private bool HasActiveAllFilter => HasActiveAllSFilter || HasActiveAllAFilter;
    private bool MatchesActiveAllFilter(HuntTrainMob mob) =>
        HasActiveAllSFilter ? STrainAllFilterHelper.Matches(mob, _versions.VersionOf(mob), _allSFilter)
        : !HasActiveAllAFilter || ATrainAllFilterHelper.Matches(_versions.VersionOf(mob), _allAFilter);
    private int _allSelectedIndex;
    private List<HuntTrainMob> _allRecords = new();
    private long _allRecordsRevision = -1;
    private uint[] _allWorldOrder = Array.Empty<uint>();
    private readonly WorldTabBar _worldTabs = new();
    private readonly HuntRowDragGesture<HuntTrainMob> _rowDrag = new();

    private bool _huntTrainWindowVisible = false;
    private bool _focusWindowRequested = false;
    internal string NearbyPlayersText { private get; set; } = NearbyPlayerCounter.Unavailable;

    private readonly TrainExportWindow _exportWindow;
    private readonly TrainToolWindow _backupWindow;
    private readonly TrainToolWindow _importWindow;
    internal HuntMacroLibrary? MacroLibrary { private get; set; }
    internal Action<HuntMacroEntry, HuntTrainMob?>? UseQuickBarMacro { private get; set; }
    internal NarrowRiftUI? RiftWindow { get; set; }
    internal Action? OpenARecording { private get; set; }
    internal Action? RequestLiveSync { private get; set; }
    internal Func<string>? CompactRelayStatus { private get; set; }
    internal Func<uint, string, WorldTravelQueueEstimate>? ReadQueueEstimate { private get; set; }
    internal Action<int, uint, string>? SetQueueTailPosition { private get; set; }
    internal Action? ClearQueueTail { private get; set; }
    internal Func<int>? ReadQueueTailPosition { private get; set; }
    internal Action? ResetQueueSamples { private get; set; }
    internal Func<IReadOnlyCollection<HuntTrainMob>, bool>? ConsumeVerifiedDeadOverlap { private get; set; }
    internal Func<int, string>? StartSKillVerify { private get; set; }
    internal Func<bool>? IsSKillVerifyBusy { private get; set; }
    internal Func<uint, uint, double?>? ReadALiveHp { private get; set; }

    internal void SetActionMessage(string message) => _trainActionMessage = message;

    internal bool FocusRecord(uint worldId, uint mobId, uint instance, uint territoryId)
    {
        if (worldId == 0 || mobId == 0) return false;
        var worldRows = _trainManager.GetTrainRecords(worldId);
        HuntTrainMob? target = null;
        for (int i = 0; i < worldRows.Count; i++)
        {
            var m = worldRows[i];
            if (!m.Dead && m.MobID == mobId && m.Instance == instance && m.TerritoryID == territoryId)
            {
                target = m;
                break;
            }
        }
        if (target == null) return false;

        _huntTrainWindowVisible = true;
        _focusWindowRequested = true;
        if (!AllWorldsSelected || FindSelection(_mobList, target) < 0)
            SelectDisplayedWorld(worldId);
        else if (HasActiveAllFilter && !MatchesActiveAllFilter(target))
        {
            _allSFilter = STrainAllFilter.All;
            _allAFilter = ATrainAllFilter.All;
        }

        var idx = FindSelection(_mobList, target);
        if (!VisibleIndices.Contains(idx))
        {
            var targetVer = CurrentGroups().FirstOrDefault(g => g.Version.HasValue && _versions.IndicesForVersion(g.Version, _mobList).Contains(idx)).Version;
            _versions.Select(DisplayWorldId, targetVer);
        }
        _selectedIndex = FindSelection(_mobList, target);
        _trainActionMessage = $"已定位：{target.WorldName} · {target.Name}";
        return true;
    }

    private void VerifySKillsOnly()
    {
        if (!_isS || StartSKillVerify == null) return;
        var hasAlive = _trainManager.GetAllTrainRecords().Any(m => !m.Dead);
        if (!hasAlive)
        {
            _trainActionMessage = "当前没有可核对的存活 S 怪记录";
            return;
        }
        _trainActionMessage = StartSKillVerify(0);
    }

    private void ToggleRecording(bool reselect)
    {
        if (_trainManager.RecordingSuppressed) return;
        if (_isS)
        {
            if (reselect)
            {
                if (_trainManager.RecordTrain) RequestLiveSync?.Invoke();
                return;
            }
            _trainManager.RecordTrain = !_trainManager.RecordTrain;
            if (_trainManager.RecordTrain) RequestLiveSync?.Invoke();
            return;
        }
        if (reselect && _patrolActive()) return;
        if (!reselect && _trainManager.RecordTrain)
        {
            _trainManager.RecordTrain = false;
            return;
        }
        // An active search owns the scope even if the player pauses and resumes recording.
        if (_patrolActive()) _automation.SetPatrolRecording(true);
        else
        {
            if (reselect) _trainManager.RecordTrain = false;
            OpenARecording?.Invoke();
        }
    }

    private void ToggleRiftWindow()
    {
        if (_isS) RiftWindow?.Toggle(_trainManager.CurrentWorldId);
    }
    private string _trainActionMessage = string.Empty;
    private TrainSnapshot? _pendingRestore;
    private bool _openRestore;

    #region user customisable - config
    private Vector2 _huntTrainWindowSize = new Vector2(520, 300);
    private Vector2 _huntTrainWindowPos = new Vector2(150, 150);
    private Vector2 _savedWindowSize;
    private Vector2 _savedWindowPos;

    private bool _openMap = false;
    private bool _teleportMeOnCommand = true;
    private bool _showTrainUIDuringIPCImport = true;
    #endregion

    private int _selectedIndex = 0;
    private List<HuntTrainMob> _mobList
    {
        get
        {
            if (!AllWorldsSelected) return _trainManager.HuntTrain;
            var order = _settings.HuntTrainWorldTabOrder ??= new();
            if (_allRecordsRevision == _trainManager.RecordsRevision && order.SequenceEqual(_allWorldOrder)) return _allRecords;
            var selected = _allRecords.ElementAtOrDefault(_selectedIndex);
            _allWorldOrder = order.ToArray();
            _allRecords = _trainManager.GetAllTrainRecords(order);
            _allRecordsRevision = _trainManager.RecordsRevision;
            if (selected != null) _selectedIndex = FindSelection(_allRecords, selected);
            return _allRecords;
        }
    }
    private List<int> VisibleIndices => ResolveTrainView().Visible;
    private List<HuntTrainMob> VisibleMobs => VisibleIndices.Select(i => _mobList[i]).ToList();
    public HuntTrainMob? SelectedMacroMob => _selectedIndex >= 0 && _selectedIndex < _mobList.Count && VisibleIndices.Contains(_selectedIndex)
        ? _mobList[_selectedIndex] : null;
    private string VersionLabel => _versions.SelectedGroup(DisplayWorldId, CurrentGroups()).Label ?? "全部";
    private readonly IReadOnlyList<HuntTrainMob> _importedTrain;

    //import new is basically the same as import all but doesn't delete anything, think it's fine to leave as default
    private bool _importAll = false;
    private bool _importNew = true;
    private bool _importUpdateTime = true;
    private IReadOnlyList<HuntTrainWorld>? _importWorldCatalog;

    private readonly TeleportManager _teleportManager = new();
    private readonly Managers.Automation.HuntAutomationManager _automation;

    public bool HuntTrainWindowVisible
    {
        get => _huntTrainWindowVisible;
        set => _huntTrainWindowVisible = value;
    }

    internal void ToggleWindow()
    {
        _huntTrainWindowVisible = !_huntTrainWindowVisible;
        if (!_huntTrainWindowVisible) CancelNativeClear();
    }

    public HuntTrainUI(TrainManager trainManager, Configuration config, NavigationManager navigation, Managers.Automation.HuntAutomationManager automation,
        Action toggleFinder, Action toggleHuntMap, Func<bool> patrolActive, Action stopPatrol, Func<HuntTrainMob, int?> aRankVersion,
        IReadOnlyList<HuntRosterEntry> roster,
        string rankLabel = "A", Func<string>? relayStatus = null, Action? toggleOther = null, HuntPointMacroManager? macros = null, Action? toggleMacros = null)
    {
        _isS = rankLabel == "S"; _rankLabel = rankLabel;
        _exportWindow = new TrainExportWindow(rankLabel);
        _backupWindow = TrainToolWindow.Backups(rankLabel);
        _importWindow = new TrainToolWindow(rankLabel, "导入", "HHTTrainImport", 34);
        _settings = _isS ? (config.SRankTrain ??= new()) : config;
        _relayStatus = relayStatus; _toggleOther = toggleOther; _macros = macros; _toggleMacros = toggleMacros;
        _trainManager = trainManager;
        if (_isS) _leader = new(trainManager, _settings, macros);
        _trainManager.RecordInserted += OnRecordInserted;
        _navigation = navigation;
        _automation = automation;
        _toggleFinder = toggleFinder; _toggleHuntMap = toggleHuntMap; _patrolActive = patrolActive; _stopPatrol = stopPatrol;
        _roster = new HuntRoster(roster);
        _versions = new TrainVersionFilter(aRankVersion, _roster, rankLabel) { ShowEmptyRosters = _settings.HuntTrainShowMissingRoster };
        _settings.HuntTrainVersionTabOrders ??= new();
        _config = config;
        _importedTrain = _trainManager.ImportedTrain;
        LoadSettings();
    }

    public void Draw()
    {
        _versions.ShowEmptyRosters = _settings.HuntTrainShowMissingRoster;
        if (_showTrainUIDuringIPCImport && _trainManager.ImportFromIPC) { _huntTrainWindowVisible = true; }
        if (NativePresentation) DrawNativeDialogs();
        else DrawHuntTrainWindow();
        if (_exportWindow.IsOpen) _exportWindow.Draw(VersionLabel, CreateExportCode, CopyExportCode, !AllWorldsSelected, bgOpacity: _config.WindowBgOpacity);
        if (_backupWindow.IsOpen) _backupWindow.Draw(DrawBackups, _config.WindowBgOpacity);
        if (_trainManager.ImportFromIPC && _showTrainUIDuringIPCImport)
        {
            _trainManager.ImportFromIPC = false;
            if (!_importWindow.IsOpen) _importWindow.Toggle();
        }
        if (_importWindow.IsOpen) _importWindow.Draw(DrawImportWindowContents, _config.WindowBgOpacity);
        RiftWindow?.Draw();
        DrawLeaderClock();
    }

    public void Dispose()
    {
        _trainManager.RecordInserted -= OnRecordInserted;
        RiftWindow?.Dispose();
        //SaveSettings();
    }

    private void OnRecordInserted(uint world, int index, int previousCount)
    {
        if (!AllWorldsSelected && _displayedWorld == world)
            _selectedIndex = TrainVersionFilter.AfterInsertion(_selectedIndex, index, previousCount);
        else if (_selectedByWorld.TryGetValue(world, out var selected))
            _selectedByWorld[world] = TrainVersionFilter.AfterInsertion(selected, index, previousCount);
    }

    private void LoadSettings()
    {
        _huntTrainWindowSize = _settings.HuntTrainWindowSize;
        _huntTrainWindowPos = _settings.HuntTrainWindowPos;
        _savedWindowSize = _huntTrainWindowSize;
        _savedWindowPos = _huntTrainWindowPos;
        _openMap = _settings.HuntTrainNextOpensMap;
        _teleportMeOnCommand = _settings.HuntTrainNextTeleportMeOnCommand;
        _showTrainUIDuringIPCImport = _settings.HuntTrainShowUIDuringIPCImport;
    }

    public void SaveSettings()
    {
        //_settings.HuntTrainWindowVisible = HuntTrainWindowVisible;
        _settings.HuntTrainWindowSize = _huntTrainWindowSize;
        _settings.HuntTrainWindowPos = _huntTrainWindowPos;
        _settings.HuntTrainNextOpensMap = _openMap;
        _settings.HuntTrainNextTeleportMeOnCommand = _teleportMeOnCommand;
        _settings.HuntTrainShowUIDuringIPCImport = _showTrainUIDuringIPCImport;
    }


    // This view lives for one draw only. Rebuild it immediately when a tab action changes the records or filter.
    private readonly record struct TrainView(List<TrainVersionGroup> Groups, TrainVersionGroup Selected, List<int> Visible);

    private List<TrainVersionGroup> CurrentGroups()
    {
        var records = _mobList;
        if (!HasActiveAllFilter) return _versions.Groups(records);
        var matching = new List<HuntTrainMob>();
        for (var i = 0; i < records.Count; i++)
            if (MatchesActiveAllFilter(records[i]))
                matching.Add(records[i]);
        return _versions.Groups(matching);
    }

    private TrainView ResolveTrainView(List<TrainVersionGroup>? groups = null)
    {
        var records = _mobList;
        if (!HasActiveAllFilter)
        {
            groups ??= _versions.Groups(records);
            var selected = _versions.SelectedGroup(DisplayWorldId, groups);
            return new(groups, selected, _versions.IndicesForVersion(selected.Version, records));
        }
        var matching = new List<HuntTrainMob>();
        var map = new List<int>();
        for (var i = 0; i < records.Count; i++)
        {
            if (!MatchesActiveAllFilter(records[i])) continue;
            matching.Add(records[i]);
            map.Add(i);
        }
        groups ??= _versions.Groups(matching);
        var sel = _versions.SelectedGroup(DisplayWorldId, groups);
        var localVisible = _versions.IndicesForVersion(sel.Version, matching);
        var visible = new List<int>(localVisible.Count);
        for (var i = 0; i < localVisible.Count; i++) visible.Add(map[localVisible[i]]);
        return new(groups, sel, visible);
    }

    private void SelectAllSFilter(STrainAllFilter filter)
    {
        if (!_isS) return;
        _allSFilter = filter;
        SelectAllWorlds();
    }

    private void SelectAllAFilter(ATrainAllFilter filter)
    {
        if (_isS) return;
        _allAFilter = filter;
        SelectAllWorlds();
    }

    private TrainView DrawWorldTabs(HuntTrainWorld current, IReadOnlyList<HuntTrainWorld> worlds, TrainView view)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var compact = _settings.CompactLayoutMode;
        var pillHeight = MathF.Ceiling(Math.Max((compact ? 22 : 26) * scale, ImGui.GetFrameHeight()));
        DrawNearbyChip(scale, pillHeight, compact);
        ImGui.SameLine();
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 16 * scale);
        var allLabel = _isS
            ? (_allSFilter != STrainAllFilter.All ? STrainAllFilterHelper.ChipLabel(_allSFilter) : "全部")
            : (_allAFilter != ATrainAllFilter.All ? ATrainAllFilterHelper.ChipLabel(_allAFilter) : "全部");
        var allWidth = MathF.Ceiling(ImGui.CalcTextSize(allLabel).X + (compact ? 20 : 24) * scale);
        var showAll = new TrainTheme(AllWorldsSelected ? TrainButtonTone.Accent : TrainButtonTone.Ghost)
            .Button($"{allLabel}###AllTrainWorlds", new Vector2(allWidth, pillHeight));
        ImGui.PopStyleVar();
        if (showAll) SelectAllWorlds();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(_isS
                ? $"当前筛选：{STrainAllFilterHelper.Label(_allSFilter)}\n左键查看全部服务器；右键筛选 7S / 6S / 5S / 65S / 432S / 狭缝 / 奥山 / 预录点位S"
                : $"当前筛选：{ATrainAllFilterHelper.Label(_allAFilter)}\n左键查看全部服务器；右键筛选 7A / 6A / 5A / 4A / 65A / 其他");
        var filterChanged = false;
        if (ImGui.BeginPopupContextItem("###AllTrainWorldsFilterMenu"))
        {
            var allMobs = _trainManager.GetAllTrainRecords(_settings.HuntTrainWorldTabOrder);
            if (_isS)
            {
                foreach (var f in STrainAllFilterHelper.AllValues)
                {
                    var count = STrainAllFilterHelper.CountMatches(allMobs, _versions.VersionOf, f);
                    if (ImGui.MenuItem($"{STrainAllFilterHelper.Label(f)} ({count})", string.Empty, _allSFilter == f))
                    {
                        SelectAllSFilter(f);
                        filterChanged = true;
                    }
                }
            }
            else
            {
                foreach (var f in ATrainAllFilterHelper.AllValues)
                {
                    var count = ATrainAllFilterHelper.CountMatches(allMobs, _versions.VersionOf, f);
                    if (ImGui.MenuItem($"{ATrainAllFilterHelper.Label(f)} ({count})", string.Empty, _allAFilter == f))
                    {
                        SelectAllAFilter(f);
                        filterChanged = true;
                    }
                }
            }
            ImGui.EndPopup();
        }
        if (_isS)
        {
            DrawQueueEstimateChip(scale, pillHeight, compact);
            DrawSplitMacroChip(scale, pillHeight, compact);
        }
        var action = _worldTabs.Draw(worlds, DisplayWorldId, _settings.HuntTrainWorldTabOrder, scale, compact);
        if (action.Selected is { } selected) SelectDisplayedWorld(selected);
        if (action.Deleted is { } deleted)
        {
            var stop = _trainManager.GetTrainRecords(deleted).Any(_navigation.IsMovingTo);
            if (_trainManager.DeleteWorld(deleted))
            {
                if (stop) _navigation.Stop();
                _settings.HuntTrainWorldTabOrder.Remove(deleted);
                EnsureVisibleWorld(_trainManager.GetWorlds(), current.WorldID);
                _selectedByWorld.Remove(deleted);
                _versions.Forget(deleted);
            }
        }
        if (action.OrderChanged || action.Deleted.HasValue) _config.Save();
        if (showAll || filterChanged || action.Selected.HasValue || action.Deleted.HasValue || action.OrderChanged)
            view = ResolveTrainView();
        ClampSelection(view.Visible);
        return view;
    }

    private void EnsureVisibleWorld(IReadOnlyList<HuntTrainWorld> worlds, uint currentWorld)
    {
        if (AllWorldsSelected) return;
        if (worlds.Count == 0)
        {
            _displayedWorld = null;
            _selectedIndex = 0;
            _trainManager.SelectWorld(currentWorld);
            return;
        }
        if (_displayedWorld is { } displayed && (worlds.Any(w => w.WorldID == displayed) ||
            (displayed == currentWorld && currentWorld != 0 && _roster.Entries.Count > 0))) return;
        var selected = _trainManager.SelectedWorldId;
        if (_displayedWorld == null && currentWorld != 0 && selected == currentWorld && _roster.Entries.Count > 0)
        { SelectDisplayedWorld(currentWorld); return; }
        var next = worlds.FirstOrDefault(w => w.WorldID == selected)
            ?? worlds.FirstOrDefault(w => w.WorldID == currentWorld)
            ?? worlds.OrderBy(w => { var idx = _settings.HuntTrainWorldTabOrder?.IndexOf(w.WorldID) ?? -1; return idx >= 0 ? idx : int.MaxValue; }).First();
        SelectDisplayedWorld(next.WorldID);
    }

    private void SelectDisplayedWorld(uint worldId)
    {
        if (!AllWorldsSelected && _displayedWorld == worldId) return;
        if (AllWorldsSelected) _allSelectedIndex = _selectedIndex;
        else if (_displayedWorld is { } previous) _selectedByWorld[previous] = _selectedIndex;
        AllWorldsSelected = false;
        _trainManager.SelectWorld(worldId);
        _selectedIndex = _selectedByWorld.GetValueOrDefault(worldId);
        _displayedWorld = worldId;
        _trainActionMessage = string.Empty;
    }

    private void SelectAllWorlds()
    {
        if (!AllWorldsSelected)
        {
            if (_displayedWorld is { } previous) _selectedByWorld[previous] = _selectedIndex;
            _selectedIndex = _allSelectedIndex;
            AllWorldsSelected = true;
        }
        _versions.Select(DisplayWorldId, null);
        _trainActionMessage = string.Empty;
        ClampSelection();
    }

    private string? CreateExportCode(TrainExportScope scope, bool aliveOnly)
    {
        var records = scope switch
        {
            TrainExportScope.Version => VisibleMobs,
            TrainExportScope.Server => AllWorldsSelected ? new List<HuntTrainMob>() : _trainManager.HuntTrain,
            _ => _trainManager.GetAllTrainRecords(_settings.HuntTrainWorldTabOrder),
        };
        if (aliveOnly) records = records.Where(m => !m.Dead).ToList();
        return records.Count > 0 ? ExportImport.Export(records) : null;
    }

    private static bool CopyExportCode(string code)
    {
        try
        {
            ImGui.SetClipboardText(code);
            return string.Equals(ImGui.GetClipboardText(), code, StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            PluginLog.Warning(ex, "Could not copy a hunt train export to the clipboard");
            return false;
        }
    }

    private void ClampSelection(List<int>? visible = null)
    {
        visible ??= VisibleIndices;
        _selectedIndex = TrainVersionFilter.Clamp(_selectedIndex, visible);
    }

    private TrainView DrawVersionTabs(TrainView view)
    {
        var world = DisplayWorldId;
        if (!_settings.HuntTrainVersionTabOrders.TryGetValue(world, out var order))
            _settings.HuntTrainVersionTabOrders[world] = order = new();
        var action = _versionTabs.Draw(view.Groups, view.Selected.Version, ImGuiHelpers.GlobalScale, order, _settings.CompactLayoutMode);
        if (action.OrderChanged) _config.Save();
        if (action.Changed) { _versions.Select(world, action.Version); _trainActionMessage = string.Empty; }
        if (action.ClearVersion is { } clearVersion && view.Groups.Find(g => g.Version == clearVersion) is { Count: > 0 } target)
            ClearVersionTab(target.Version);
        if (action.Changed || action.ClearVersion.HasValue) view = ResolveTrainView();
        var version = view.Selected.Version;
        _rosterSnapshot = !AllWorldsSelected && _settings.HuntTrainShowMissingRoster && version is >= 2
            ? _roster.Snapshot(world, version.Value, _mobList, territory => _automation.GetMapInstances(world, territory))
            : null;
        ClampSelection(view.Visible);
        return view;
    }

    private void ClearVersionTab(int? version)
    {
        var records = _mobList;
        var indices = _versions.IndicesForVersion(version, records);
        if (HasActiveAllFilter)
            indices = indices.Where(i => MatchesActiveAllFilter(records[i])).ToList();
        ClearDisplayedRecords(indices.Select(i => records[i]).ToList());
    }

    private void ClearDisplayedRecords(IReadOnlyList<HuntTrainMob> records)
    {
        if (records.Count == 0) return;
        var before = _mobList.Count;
        var stopNavigation = records.Any(_navigation.IsMovingTo);
        if (AllWorldsSelected) _trainManager.RemoveRecordsAcrossWorlds(records);
        else _trainManager.RemoveRecords(records, pauseRecording: true);
        var removed = before - _mobList.Count;
        if (removed > 0 && stopNavigation) _navigation.Stop();
        _trainActionMessage = _trainManager.ActionError ?? $"已清除 {removed} 条记录，可在备份与撤销中恢复";
        ClampSelection();
    }

    private void DrawTrainSettings()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var changed = false;
        var cardWidth = MathF.Max(220f * scale, ImGui.GetContentRegionAvail().X);
        var cardPad = new Vector2(12f, 9f) * scale;
        var cardBg = TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface
            ? ImGui.GetColorU32(new Vector4(0.90f, 0.92f, 0.96f, 0.42f))
            : ImGui.GetColorU32(new Vector4(0.106f, 0.129f, 0.180f, 0.56f));
        var cardBorder = TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface
            ? ImGui.GetColorU32(new Vector4(0.55f, 0.60f, 0.72f, 0.55f))
            : ImGui.GetColorU32(new Vector4(0.282f, 0.349f, 0.459f, 0.52f));
        var headAccent = TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface
            ? new Vector4(0.16f, 0.36f, 0.68f, 1f)
            : new Vector4(0.576f, 0.773f, 0.992f, 1f);
        var pctAccent = TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface
            ? new Vector4(0.12f, 0.36f, 0.74f, 1f)
            : new Vector4(0.576f, 0.773f, 0.992f, 1f);

        bool DrawCard(string id, string title, string rightHint, Action<float> drawBody, bool showNativeSwitch = false)
        {
            var switched = false;
            var draw = ImGui.GetWindowDrawList();
            draw.ChannelsSplit(2);
            draw.ChannelsSetCurrent(1);
            var outerPos = ImGui.GetCursorScreenPos();
            var innerWidth = MathF.Max(180f * scale, cardWidth - cardPad.X * 2f);
            ImGui.PushID(id);
            ImGui.SetCursorScreenPos(outerPos + cardPad);
            ImGui.BeginGroup();
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8f, 7f) * scale);
            ImGui.PushItemWidth(innerWidth);

            var headPos = ImGui.GetCursorScreenPos();
            var headerH = MathF.Ceiling(ImGui.GetTextLineHeight() + 6f * scale);
            ImGui.SetCursorScreenPos(new Vector2(headPos.X, headPos.Y + (headerH - ImGui.GetTextLineHeight()) * 0.5f));
            ImGui.TextColored(headAccent, title);
            var afterTitleX = headPos.X + ImGui.CalcTextSize(title).X + 8f * scale;
            var rightEdge = headPos.X + innerWidth;
            if (showNativeSwitch)
            {
                var btnW = MathF.Ceiling(ImGui.CalcTextSize("原生").X + 18f * scale);
                var btnX = rightEdge - btnW;
                if (btnX > afterTitleX + 8f * scale)
                {
                    ImGui.SetCursorScreenPos(new Vector2(btnX, headPos.Y));
                    if (new TrainTheme(TrainButtonTone.Neutral).Button("原生###SwitchToNativeBtn", new Vector2(btnW, headerH)))
                    {
                        _nativePanel = null;
                        _config.SetNativeHuntWindows(true);
                        switched = true;
                    }
                    ImGuiUtil.ImGui_HoveredToolTip("切换到 FFXIV 游戏原生风格界面（/hht native），数据与设置完全保留。");
                    rightEdge = btnX - 10f * scale;
                }
            }
            if (rightHint.Length > 0)
            {
                var hw = ImGui.CalcTextSize(rightHint).X;
                if (rightEdge - hw > afterTitleX)
                {
                    ImGui.SetCursorScreenPos(new Vector2(rightEdge - hw, headPos.Y + (headerH - ImGui.GetTextLineHeight()) * 0.5f));
                    ImGui.TextDisabled(rightHint);
                }
            }
            var sepY = headPos.Y + headerH + 4f * scale;
            draw.AddLine(new(headPos.X, sepY), new(headPos.X + innerWidth, sepY), cardBorder, 1f);
            ImGui.SetCursorScreenPos(new Vector2(headPos.X, sepY + 7f * scale));
            ImGui.Dummy(new Vector2(innerWidth, 0f));

            if (!switched) drawBody(innerWidth);

            ImGui.PopItemWidth();
            ImGui.PopStyleVar();
            ImGui.EndGroup();
            var contentMaxY = ImGui.GetItemRectMax().Y;
            ImGui.PopID();

            var cardMax = new Vector2(outerPos.X + cardWidth, contentMaxY + cardPad.Y);
            draw.ChannelsSetCurrent(0);
            draw.AddRectFilled(outerPos, cardMax, cardBg, 8f * scale);
            draw.AddRect(outerPos, cardMax, cardBorder, 8f * scale, ImDrawFlags.None, 1f * scale);
            draw.ChannelsMerge();

            ImGui.SetCursorScreenPos(new Vector2(outerPos.X, cardMax.Y + 6f * scale));
            ImGui.Dummy(Vector2.Zero);
            return switched;
        }

        if (DrawCard("##SetCardDisplay", "显示与窗口", "底色透明度全窗口统一", innerWidth =>
        {
            if (!NativePresentation)
            {
                if (ImGui.BeginTable("##DisplayCols", 2, ImGuiTableFlags.SizingStretchSame, new Vector2(innerWidth, 0)))
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    var location = _settings.CompactShowLocationColumn;
                    if (ImGui.Checkbox("显示地点列", ref location))
                    {
                        _settings.CompactShowLocationColumn = location;
                        _compactLocationColumn.Cancel();
                        changed = true;
                    }
                    ImGui.TableSetColumnIndex(1);
                    var compactMode = _settings.CompactLayoutMode;
                    if (ImGui.Checkbox("紧凑模式", ref compactMode))
                    {
                        _settings.CompactLayoutMode = compactMode;
                        changed = true;
                    }
                    ImGuiUtil.ImGui_HoveredToolTip("勾选后使用更紧凑的间距与行高；取消勾选切换为宽松舒适间距（A 车与 S 车各自独立记忆）。");
                    ImGui.EndTable();
                }
            }
            var bgPct = Math.Clamp((int)MathF.Round(_config.WindowBgOpacity * 100f), 15, 100);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("窗口底色透明度");
            ImGui.SameLine(0, 10f * scale);
            var pctLabel = $"{bgPct}%";
            var pctW = ImGui.CalcTextSize("100%").X + 4f * scale;
            var labelW = ImGui.CalcTextSize("窗口底色透明度").X;
            ImGui.SetNextItemWidth(MathF.Max(100f * scale, innerWidth - labelW - pctW - 20f * scale));
            if (ImGui.SliderInt("##TrainWinOpacity", ref bgPct, 15, 100, ""))
            {
                _config.WindowBgOpacity = bgPct / 100f;
                changed = true;
            }
            ImGuiUtil.ImGui_HoveredToolTip("仅调整窗口底色透明度，外框、文字与按钮保持清晰不透明（A车 / S车 / 悬浮条 / 功能窗 / 工具窗 / 点位中心统一共用）。");
            ImGui.SameLine(0, 8f * scale);
            ImGui.TextColored(pctAccent, pctLabel);
            var missing = _settings.HuntTrainShowMissingRoster;
            if (ImGui.Checkbox("显示未发现占位（已有记录的版本）", ref missing))
            { _settings.HuntTrainShowMissingRoster = missing; changed = true; }
            if (!NativePresentation && HuntTrainWindowLayout.DrawSizeControls(scale, ref _huntTrainWindowSize, ref _huntTrainWindowPos))
                _applyCompactWindowBounds = true;
        }, showNativeSwitch: true)) return;

        ImGui.Spacing();
        DrawCard("##SetCardRecord", "录制与情报", "", innerWidth =>
        {
            var twoCols = ImGui.GetContentRegionAvail().X >= 280 * scale;
            if (twoCols && ImGui.BeginTable("##TrainRecordSettingsGrid", 2, ImGuiTableFlags.SizingStretchSame, new Vector2(innerWidth, 0)))
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0); DrawSonarCaptureCheck();
                ImGui.TableSetColumnIndex(1); DrawNestCaptureCheck();
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0); DrawSyncKillsCheck();
                ImGui.TableSetColumnIndex(1); DrawDeathMonitorCheck();
                ImGui.EndTable();
            }
            else
            {
                DrawSonarCaptureCheck();
                DrawNestCaptureCheck();
                DrawSyncKillsCheck();
                DrawDeathMonitorCheck();
            }
        });

        ImGui.Spacing();
        DrawCard("##SetCardQuick", "快捷与联动", "", innerWidth =>
        {
            if (!_isS)
            {
                if (ImGui.BeginTable("##TrainQuickGrid", 2, ImGuiTableFlags.SizingStretchSame, new Vector2(innerWidth, 0)))
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    var enableTraffic = _settings.EnableTrafficMacro;
                    if (ImGui.Checkbox("堵车模式", ref enableTraffic))
                    { _settings.EnableTrafficMacro = enableTraffic; changed = true; }
                    ImGuiUtil.ImGui_HoveredToolTip("默认关闭。开启后在 A 车悬浮条显示「堵车」按钮，自动发下一只怪最近大水晶等待（有分线则直接发 A 怪点位）。");
                    ImGui.TableSetColumnIndex(1);
                    var autoBroadcast = _settings.ATrainAutoBroadcast;
                    if (ImGui.Checkbox("自动播报", ref autoBroadcast))
                    { _settings.ATrainAutoBroadcast = autoBroadcast; changed = true; }
                    ImGuiUtil.ImGui_HoveredToolTip("默认关闭。开启后，本服当前地图的 A 怪开怪降至 80% 血自动报点（模板可在「功能 → 喊话模板 → A 80%播报」修改）；降至 30% 血自动播报下一站；击杀后自动切换地图标点，并在奖励结算弹出后立即补发一次当前的下一站。");
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    var clickCoordOpensMap = _settings.ClickCoordOpensMap;
                    if (ImGui.Checkbox("点击坐标同时打开地图", ref clickCoordOpensMap))
                    { _settings.ClickCoordOpensMap = clickCoordOpensMap; changed = true; }
                    ImGuiUtil.ImGui_HoveredToolTip("默认开启。点击 A/S 怪行的「坐标」按钮（或悬浮条发坐标）时，与点击怪名一样弹出游戏地图并标点。");
                    ImGui.TableSetColumnIndex(1);
                    var autoTeleportZone = _settings.ATrainAutoTeleportOnZoneClear;
                    if (ImGui.Checkbox("整图打完自动传送", ref autoTeleportZone))
                    { _settings.ATrainAutoTeleportOnZoneClear = autoTeleportZone; changed = true; }
                    ImGuiUtil.ImGui_HoveredToolTip("默认关闭。本服当前地图（及当前分线）的 A 怪全部击杀后，自动传送到下一张图最近已解锁大水晶。战斗中会自动预存，脱战后传送；如同时开启自动播报，会先补发完下一站再传。");
                    ImGui.EndTable();
                }
            }
            var convertEt = _config.ConvertEtToLocalTime;
            if (ImGui.Checkbox("ET 转换为现实时间", ref convertEt))
            { _config.ConvertEtToLocalTime = convertEt; changed = true; }
            ImGuiUtil.ImGui_HoveredToolTip("默认关闭。开启后，在聊天栏中的 ET 时间（如 ET12:00、ET1200 或独立 ET 图标）末尾附加对应的本地时间。不影响 S 车带车模式读取公屏 ET。");
            if (!_patrolActive() && _navigation.OwnsMovement && new TrainTheme(TrainButtonTone.Neutral).Button("停止移动"))
                _navigation.Stop();
        });

        if (!changed) return;
        SaveSettings();
        _config.Save();

        void DrawSonarCaptureCheck()
        {
            var capture = _settings.HuntTrainCaptureSonar;
            if (ImGui.Checkbox($"录制 Sonar 的 {_rankLabel} 怪", ref capture))
            { _settings.HuntTrainCaptureSonar = capture; changed = true; }
            ImGuiUtil.ImGui_HoveredToolTip(_isS
                ? "开启录制时补录 Sonar 列表中存活的 S 怪，同服按发现时间排列。录制中也会接收聊天播报。"
                : "开录时补录 Sonar 存活列表，之后接收聊天播报。只收所选服和版本，找怪时按任务地图筛选。");
        }

        void DrawNestCaptureCheck()
        {
            var nest = _settings.HuntTrainCaptureNest;
            if (ImGui.Checkbox($"录制雀巢的存活 {_rankLabel} 怪", ref nest))
            { _settings.HuntTrainCaptureNest = nest; changed = true; }
            ImGuiUtil.ImGui_HoveredToolTip(_isS
                ? "开录时读取 1 次雀巢全服近 2 分钟存活播报（录制期间不再定时轮询），不覆盖已有记录。"
                : "开录时读取 1 次雀巢存活播报与历史旧点（录制期间不再定时轮询）。找怪时只收所选地图，巡逻时暂停补录。");
        }

        void DrawSyncKillsCheck()
        {
            var syncKills = _isS ? _config.SonarSyncSKills : _config.SonarSyncAKills;
            if (ImGui.Checkbox(_isS ? "同步 Sonar S 怪击杀标记" : "同步 A 怪击杀标记", ref syncKills))
            {
                if (_isS) _config.SonarSyncSKills = syncKills;
                else _config.SonarSyncAKills = syncKills;
                changed = true;
            }
            if (!_isS) ImGuiUtil.ImGui_HoveredToolTip("开录时按所选服务器和版本核对已录入的 A 怪。\n使用已开启的 Sonar 和雀巢，雀巢击杀查询间隔至少 5 分钟。\nSonar 聊天击杀播报仍可在停录时同步。");
        }

        void DrawDeathMonitorCheck()
        {
            var monitor = _isS ? _config.HuntSDeathMonitoring : _config.HuntDeathMonitoring;
            if (ImGui.Checkbox($"自动监测 {_rankLabel} 怪死亡", ref monitor))
            {
                if (_isS) _config.HuntSDeathMonitoring = monitor;
                else _config.HuntDeathMonitoring = monitor;
                changed = true;
            }
        }
    }

    private void ApplyTrainChange(Action change)
    {
        var rows = _mobList;
        var selected = rows.ElementAtOrDefault(_selectedIndex);
        change();
        _selectedIndex = selected == null ? 0 : FindSelection(_mobList, selected);
        ClampSelection();
    }

    private static int FindSelection(List<HuntTrainMob> rows, HuntTrainMob selected)
    {
        var index = rows.IndexOf(selected);
        if (index >= 0) return index;
        // Imports and undo replace row objects. A matching monster on a different world must not take the selection.
        return Math.Max(0, rows.FindIndex(m => m.IsSameAs(selected.MobID, selected.Instance, selected.WorldID) &&
            m.TerritoryID == selected.TerritoryID && m.MapID == selected.MapID));
    }

    private void ClearDeadAcrossWorlds()
    {
        var allRecords = _trainManager.GetAllTrainRecords();
        var alreadyDead = allRecords.Where(m => m.Dead).ToList();
        var stop = alreadyDead.Any(_navigation.IsMovingTo);
        var clearedVerified = _isS && ConsumeVerifiedDeadOverlap != null && ConsumeVerifiedDeadOverlap(alreadyDead);

        int removed = 0;
        if (alreadyDead.Count > 0)
        {
            ApplyTrainChange(() => removed = _trainManager.TrainRemoveDead());
            if (removed > 0)
            {
                if (stop) _navigation.Stop();
                if (!AllWorldsSelected && _mobList.Count == 0)
                {
                    var next = _trainManager.GetAllTrainRecords(_settings.HuntTrainWorldTabOrder).FirstOrDefault();
                    if (next != null) SelectDisplayedWorld(next.WorldID);
                }
            }
        }

        if (_isS && StartSKillVerify != null)
        {
            var hasAlive = _trainManager.GetAllTrainRecords().Any(m => !m.Dead);
            if (clearedVerified || !hasAlive)
            {
                _trainActionMessage = _trainManager.ActionError ??
                    (removed > 0 ? $"已清理所有服务器的死亡记录，共 {removed} 条" : "当前没有已死亡的 S 怪记录");
                return;
            }
            _trainActionMessage = StartSKillVerify(removed);
            return;
        }

        _trainActionMessage = _trainManager.ActionError ?? $"已清理所有服务器的死亡记录，共 {removed} 条";
    }

    private bool CanTeleport(HuntTrainMob mob) => mob.WorldID != 0 && mob.WorldID == _trainManager.CurrentWorldId;

    private void SelectRecordAndOpenMap(int index)
    {
        _selectedIndex = index;
        _trainManager.OpenMap(_mobList[index], true);
    }

    internal void SelectMobAndOpenMap(HuntTrainMob mob)
    {
        var list = _mobList;
        for (var i = 0; i < list.Count; i++)
        {
            var m = list[i];
            if (m.WorldID == mob.WorldID && m.TerritoryID == mob.TerritoryID && m.Instance == mob.Instance && m.MobID == mob.MobID)
            {
                _selectedIndex = i;
                break;
            }
        }
        if (mob.MapLink?.Payloads.Count > 0)
            _trainManager.OpenMap(mob, true);
    }

    private string TeleportTooltip(HuntTrainMob mob, string problem)
    {
        if (problem.Length != 0) return problem;
        if (_automation.IsTravelTarget(mob))
            return _automation.HasQueuedTeleport ? "取消预存传送" : "取消到服后的水晶传送。需要时请在跨服插件中停止换服。";
        var action = CanTeleport(mob) ? "传送至最近的已解锁水晶"
            : $"通过 {_automation.WorldTravelName} 前往「{mob.WorldName}」，到服后传送至最近的已解锁水晶";
        if (_isS) return action;
        if (_automation.HasQueuedTeleport) return $"替换预存目标，脱战后{action}";
        return _automation.InCombat ? $"预存传送，脱战后{action}" : action;
    }

    private void TeleportRecord(HuntTrainMob mob, bool openMap)
    {
        var cancelling = _automation.IsTravelTarget(mob);
        var accepted = _automation.TryHuntTeleport(mob, !_isS, out var error);
        _trainActionMessage = error;
        if (accepted && !cancelling && openMap) _trainManager.OpenMap(mob, true);
    }

    private string GetMoveProblem(HuntTrainMob mob)
    {
        if (_automation.CrystalTravelPending) return _automation.CrystalTravelStatus;
        if (_patrolActive()) return "请先停止找怪";
        return _navigation.GetDisabledReason(mob);
    }

    private void DrawTeleportPluginNotFoundModal()
    {
        var center = ImGui.GetWindowPos() + ImGui.GetWindowSize() / 2;
        ImGui.SetNextWindowPos(center, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new Vector2(315 * ImGuiHelpers.GlobalScale, 120 * ImGuiHelpers.GlobalScale), ImGuiCond.Always);
        ImGui.PushStyleColor(ImGuiCol.ResizeGrip, 0);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8));
        if (ImGui.BeginPopupModal($"{GuiResources.HuntTrainGuiText["TeleportWindowTitle"]}##ModalPopupWindowThingymajig"))
        {
            ImGui.TextWrapped(GuiResources.HuntTrainGuiText["TeleportWindowMessage"]);
            ImGui.Dummy(Vector2.One);
            ImGui.SetCursorPosX(ImGui.GetWindowSize().X - 80f * ImGuiHelpers.GlobalScale);
            if (ImGui.Button(GuiResources.HuntTrainGuiText["TeleportWindowButton"]))
            {
                _teleportManager.TeleportPluginNotFound = false;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    }

    private void DrawImportWindowModal()
    {
        if (ImGui.BeginPopupModal($"{GuiResources.HuntTrainGuiText["ImportWindowTitle"]}##popup"))
        {
            DrawImportWindowContents(closePopup: true);
            ImGui.EndPopup();
        }
    }

    private void DrawImportWindowContents() => DrawImportWindowContents(closePopup: false);

    private void DrawImportWindowContents(bool closePopup)
    {
        void CloseImport()
        {
            if (closePopup) ImGui.CloseCurrentPopup();
            else if (_importWindow.IsOpen) _importWindow.Toggle();
        }

        var scale = ImGuiHelpers.GlobalScale;
        var accent = new TrainTheme(TrainButtonTone.Accent);
        var neutral = new TrainTheme(TrainButtonTone.Neutral);
        if (neutral.Button("重新读取剪贴板", new Vector2(-1, 0)))
        {
            var code = ""; try { code = ImGui.GetClipboardText(); } catch { }
            _trainManager.Import(code);
        }
        ImGui.Spacing();
        {
            //if count is zero -> show message
            if (_importedTrain.Count == 0)
            {
                ImGui.TextWrapped(GuiResources.HuntTrainGuiText["ImportWindowErrorMessage"]);
                ImGui.Dummy(new Vector2(0, 14 * scale));
                if (neutral.Button(GuiResources.HuntTrainGuiText["ImportWindowCloseButton"], new Vector2(84 * scale, 26 * scale)))
                    CloseImport();
                return;
            }

            TrainTheme.DrawSectionHeader($"{GuiResources.HuntTrainGuiText["ImportWindowImportedMessage"]}{_importedTrain.Count}", scale);

            if (_trainManager.CanChooseImportWorld)
            {
                var destination = _trainManager.ImportWorldPreview!;
                var untagged = _trainManager.HasUntaggedImportRows;
                ImGui.TextUnformatted(untagged ? "未标注区服的点位" : "导入服务器");
                ImGui.SetNextItemWidth(-1);
                var preview = _trainManager.NeedsImportWorld ? "请选择点位所属服务器" : destination.WorldName;
                if (ImGui.BeginCombo("##ImportDestination", preview, ImGuiComboFlags.HeightLarge))
                {
                    if (_importWorldCatalog == null || ImGui.IsWindowAppearing())
                        _importWorldCatalog = MapHelpers.GetImportableWorlds(_trainManager.CurrentWorldId);
                    var options = _importWorldCatalog.Concat(_trainManager.GetImportWorlds())
                        .Where(w => (!untagged || w.WorldID != 0) && !HuntWorldCatalog.IsUnopened(w.WorldName))
                        .DistinctBy(w => w.WorldID)
                        .OrderBy(w => w.WorldID == 0)
                        .ThenBy(w => CnWorldCatalog.GetBearWorldRank(w.WorldName))
                        .ThenBy(w => w.WorldName);
                    foreach (var world in options)
                    {
                        var selected = world.WorldID == destination.WorldID;
                        if (ImGui.Selectable($"{world.WorldName}##ImportWorld{world.WorldID}", selected))
                            _trainManager.SetImportWorld(world);
                        if (selected) ImGui.SetItemDefaultFocus();
                    }
                    ImGui.EndCombo();
                }
                ImGui.TextDisabled(untagged ? "所选服务器只用于未标注区服的记录。" : "可更改本次导入的目标服务器。");
            }
            else ImGui.TextDisabled("分享码包含多个服务器，将按各自区服导入。");

            var previewHeight = Math.Clamp((ImGui.GetTextLineHeightWithSpacing() + 5 * scale) * (_importedTrain.Count + 1) + 12 * scale,
                110 * scale, 280 * scale);
            if (ImGui.BeginChild("tablechild", new Vector2(0, previewHeight), true))
            {
                if (ImGui.BeginTable("ImportTable", 2, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn(GuiResources.HuntTrainGuiText["NameHeader"], ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("信息时间", ImGuiTableColumnFlags.WidthFixed, 68 * scale);
                    ImGui.TableHeadersRow();
                    foreach (var m in _importedTrain)
                    {
                        var isNew = !_trainManager.ContainsMob(m);
                        var rowColor = isNew
                            ? (TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface ? new Vector4(0.08f, 0.44f, 0.24f, 1f) : new Vector4(0.24f, 0.92f, 0.58f, 1f))
                            : TrainTheme.Color(ImGuiCol.TextDisabled);
                        ImGui.TableNextRow();
                        ImGui.PushStyleColor(ImGuiCol.Text, rowColor);
                        ImGui.TableSetColumnIndex(0);
                        ImGui.TextUnformatted($"[{m.WorldName}] {m.Name}{m.Instance.GetInstanceGlyph()}");
                        ImGui.TableSetColumnIndex(1);
                        ImGui.TextUnformatted($"{(DateTime.Now.ToUniversalTime() - m.LastSeenUTC).TotalMinutes:0}分");
                        ImGui.PopStyleColor();
                    }
                    ImGui.EndTable();
                }
            }
            ImGui.EndChild();

            ImGui.Spacing();
            if (ImGui.Checkbox(GuiResources.HuntTrainGuiText["ImportAllCheckbox"], ref _importAll))
            {
                _importNew = false;
                _importUpdateTime = false;
            }
            ImGui.SameLine(); ImGuiUtil.ImGui_HelpMarker(GuiResources.HuntTrainGuiText["ImportAllCheckboxToolTip"]);
            ImGui.Separator();

            if (ImGui.Checkbox(GuiResources.HuntTrainGuiText["ImportNewCheckbox"], ref _importNew))
            {
                _importAll = false;
                if (!_importNew) _importUpdateTime = false;
            }
            ImGui.SameLine(); ImGuiUtil.ImGui_HelpMarker(GuiResources.HuntTrainGuiText["ImportNewCheckboxToolTip"]);

            if (ImGui.Checkbox("更新已有记录的信息时间与坐标", ref _importUpdateTime))
            {
                _importNew = true;
                _importAll = false;
            }
            ImGui.SameLine(); ImGuiUtil.ImGui_HelpMarker("合并新增记录；已有记录仅在导入信息更新时替换时间和坐标。导入接收时间与现场发现时间分别保存。");

            if (_trainManager.ActionError != null) ImGui.TextWrapped(_trainManager.ActionError);
            ImGui.Separator();
            ImGui.BeginDisabled(_trainManager.NeedsImportWorld);
            if (accent.Button(GuiResources.HuntTrainGuiText["ImportButton"], new Vector2(88 * scale, 26 * scale)))
            {
                if (_importNew || _importUpdateTime || _importAll)
                {
                    if (ImportTrainData())
                    {
                        _trainManager.ClearImportPreview();
                        CloseImport();
                    }
                }
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (neutral.Button(GuiResources.HuntTrainGuiText["CancelButton"], new Vector2(80 * scale, 26 * scale)))
            {
                _trainManager.ClearImportPreview();
                CloseImport();
            }
        }
    }

    private bool ImportTrainData()
    {
        _selectedIndex = 0;
        if (_importAll)
        {
            return _trainManager.ImportTrainAll();
        }
        return _trainManager.ImportTrainNew(_importUpdateTime);
    }

    private void DrawBackups()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var neutral = new TrainTheme(TrainButtonTone.Neutral);
        ImGui.TextDisabled("保留最近 10 次变更前快照（A/S 车分开备份），恢复仅替换涉及服务器记录。");
        ImGui.Spacing();
        var snapshots = _trainManager.Snapshots.List();
        if (snapshots.Count == 0 && _trainManager.Snapshots.Error == null)
        {
            ImGui.TextDisabled("暂无可恢复的备份记录。");
        }
        else if (snapshots.Count > 0 && ImGui.BeginTable("##TrainBackupList", 2, ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("快照", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 62 * scale);
            foreach (var snapshot in snapshots)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"{snapshot.CreatedUtc.ToLocalTime():MM-dd HH:mm:ss} · {snapshot.Operation}");
                ImGui.SameLine(0, 6 * scale);
                ImGui.TextDisabled($"{snapshot.Worlds.Length}服 {snapshot.Records.Count}条");
                ImGui.TableSetColumnIndex(1);
                if (neutral.Button($"恢复##{snapshot.Id}", new Vector2(-1, 0)))
                    RequestRestore(snapshot);
            }
            ImGui.EndTable();
        }
        if (_trainManager.Snapshots.Error != null) ImGui.TextWrapped(_trainManager.Snapshots.Error);
        DrawRestoreModal();
    }

    private void RequestRestore(TrainSnapshot snapshot)
    {
        _pendingRestore = snapshot;
        _openRestore = true;
    }

    private void DrawRestoreModal()
    {
        if (!HuntSnapshotRestorePopup.Begin(ref _openRestore, ImGuiHelpers.GlobalScale)) return;
        var accent = new TrainTheme(TrainButtonTone.Accent);
        var neutral = new TrainTheme(TrainButtonTone.Neutral);
        if (_pendingRestore is { } snapshot)
        {
            ImGui.TextWrapped($"恢复「{snapshot.Operation}」之前的记录？时间：{snapshot.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
            var names = new Dictionary<uint, string>();
            foreach (var w in _trainManager.GetImportWorlds()) names.TryAdd(w.WorldID, w.WorldName);
            ImGui.TextWrapped("涉及服务器：" + string.Join("、", snapshot.Worlds.Select(w => names.GetValueOrDefault(w, $"区服{w}"))));
            ImGui.TextDisabled("这些服务器在此操作之后新增或修改的记录会被替换；本模块其它服和另一模块不受影响。恢复前会再备份当前状态，可再次撤销。涉及当前服时暂停该模块录制及对应巡点。");
            ImGui.Separator();
            if (accent.Button("确认恢复"))
            {
                var stop = snapshot.Worlds.SelectMany(w => _trainManager.GetTrainRecords(w)).Any(_navigation.IsMovingTo);
                if (_trainManager.RestoreSnapshot(snapshot.Id))
                {
                    if (stop) _navigation.Stop();
                    ClampSelection(); _trainActionMessage = "已恢复涉及服务器的备份记录";
                    _pendingRestore = null; ImGui.CloseCurrentPopup();
                }
            }
            ImGui.SameLine();
            if (neutral.Button("取消")) { _pendingRestore = null; ImGui.CloseCurrentPopup(); }
            if (_trainManager.ActionError != null) ImGui.TextWrapped(_trainManager.ActionError);
        }
        else ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    /// <summary>
    /// called from command /hhn, sets current mob as dead, selects next, sends flag.
    /// </summary>
    public void GetNextMobCommand()
    {
        ClampSelection();
        if (VisibleIndices.Count == 0) return;
        if (_selectedIndex < _mobList.Count) _trainManager.SetDead(_mobList[_selectedIndex], true);
        if (_trainManager.ActionError != null) return;
        SelectNext();
        if (!_mobList[_selectedIndex].Dead)
        {
            var mob = _mobList[_selectedIndex];
            if (_settings.ClickCoordOpensMap) _trainManager.OpenMap(mob, true);
            if (_teleportMeOnCommand && CanTeleport(mob)) _teleportManager.TeleportToHunt(mob);
        }
    }

    /// <summary>
    /// called from command /hhna, gets flag of closest aetheryte to the next hunt mob
    /// </summary>
    public void GetNextMobNearestAetheryte()
    {
        ClampSelection();
        var nextIndex = GetNextIndex();
        if (nextIndex == -1) return;

        if (!_mobList[nextIndex].Dead)
        {
            var mob = _mobList[nextIndex];
            var aeth = _teleportManager.GetNearestAetheryte(mob.TerritoryID, mob.Position);
            if (aeth == null) return;
            _trainManager.OpenMap((AetheryteData)aeth, mob);
        }
    }

    /// <summary>
    /// returns -1 if no living mobs remain
    /// </summary>
    /// <returns></returns>
    private int GetNextIndex()
    {
        ClampSelection();
        return TrainVersionFilter.NextLiving(_selectedIndex, VisibleIndices, _mobList);
    }

    private void SelectNext()
    {
        var nextIndex = GetNextIndex();
        _selectedIndex = nextIndex == -1 ? VisibleIndices.FirstOrDefault(0) : nextIndex;
    }

    private readonly List<int> _qbLiving = new();
    private HuntTrainMob? _transferCacheTarget;
    private long _transferCacheAtMs;
    private uint _transferCacheWorldId;
    private bool _transferCacheAllWorlds;
    private ATrainAllFilter _transferCacheAllFilter;
    private int? _transferCacheVersion;
    private int _transferCacheOrderCount;

    internal HuntTrainMob? ResolveTransferTarget(HuntTrainMob? current = null, bool useCache = false)
    {
        var currentWorldId = current?.WorldID
            ?? (!AllWorldsSelected ? _trainManager.SelectedWorldId : (SelectedMacroMob?.WorldID ?? _trainManager.CurrentWorldId));
        var orderCount = _settings.HuntTrainWorldTabOrder?.Count ?? 0;
        var hasAllFilter = HasActiveAllAFilter;
        int? selVer = null;
        if (!hasAllFilter)
        {
            selVer = AllWorldsSelected
                ? _versions.SelectedGroup(DisplayWorldId, CurrentGroups()).Version
                : _versions.SelectedGroup(DisplayWorldId, _versions.Groups(_trainManager.HuntTrain)).Version;
        }
        var now = Environment.TickCount64;
        if (useCache && now - _transferCacheAtMs < 250 &&
            _transferCacheWorldId == currentWorldId &&
            _transferCacheAllWorlds == AllWorldsSelected &&
            _transferCacheAllFilter == (hasAllFilter ? _allAFilter : ATrainAllFilter.All) &&
            _transferCacheVersion == selVer &&
            _transferCacheOrderCount == orderCount)
        {
            if (_transferCacheTarget is not { Dead: true })
                return _transferCacheTarget;
        }

        var allMobs = _trainManager.GetAllTrainRecords(_settings.HuntTrainWorldTabOrder);
        HuntTrainMob? result = null;
        if (allMobs.Count > 0)
        {
            Func<HuntTrainMob, bool>? preferred = null;
            if (hasAllFilter)
            {
                var filter = _allAFilter;
                preferred = m => ATrainAllFilterHelper.Matches(_versions.VersionOf(m), filter);
            }
            else if (selVer.HasValue)
            {
                var v = selVer.Value;
                preferred = m => _versions.VersionOf(m) == v;
            }
            result = TrainVersionFilter.FindNextWorldFirstLiving(allMobs, currentWorldId, preferred);
        }

        _transferCacheTarget = result;
        _transferCacheAtMs = now;
        _transferCacheWorldId = currentWorldId;
        _transferCacheAllWorlds = AllWorldsSelected;
        _transferCacheAllFilter = hasAllFilter ? _allAFilter : ATrainAllFilter.All;
        _transferCacheVersion = selVer;
        _transferCacheOrderCount = orderCount;
        return result;
    }

    internal void DrawQuickBar()
    {
        if (!_settings.ShowQuickBar) return;
        var records = _mobList;
        var visible = ResolveTrainView().Visible;
        if (!_isS)
        {
            if (_selectedIndex >= 0 && _selectedIndex < records.Count && records[_selectedIndex].Dead)
                SelectNext();
            _qbLiving.Clear();
            var living = _qbLiving;
            for (var i = 0; i < visible.Count; i++)
                if (!records[visible[i]].Dead) living.Add(visible[i]);
            var curIdx = _selectedIndex >= 0 && _selectedIndex < records.Count && !records[_selectedIndex].Dead && visible.Contains(_selectedIndex)
                ? _selectedIndex
                : (living.Count > 0 ? living[0] : -1);
            if (curIdx >= 0) _selectedIndex = curIdx;
            var current = curIdx >= 0 ? records[curIdx] : null;
            var nextIdx = curIdx >= 0 ? TrainVersionFilter.NextLiving(curIdx, visible, records) : -1;
            var next = nextIdx >= 0 ? records[nextIdx] : null;
            var livingPos = curIdx >= 0 ? living.IndexOf(curIdx) + 1 : 0;
            var hp = current != null ? ReadALiveHp?.Invoke(current.TerritoryID, current.MobID) : null;
            var tpHint = current != null ? _automation.GetHuntTeleportProblem(current, true) : "";

            var prevDeadAIdx = -1;
            var aSearchBefore = curIdx >= 0 ? visible.IndexOf(curIdx) : visible.Count;
            for (var i = aSearchBefore - 1; i >= 0; i--)
                if (records[visible[i]].Dead) { prevDeadAIdx = visible[i]; break; }
            if (prevDeadAIdx < 0)
                for (var i = visible.Count - 1; i >= 0; i--)
                    if (records[visible[i]].Dead) { prevDeadAIdx = visible[i]; break; }

            var transferTarget = ResolveTransferTarget(current, useCache: true);
            HuntQuickBarUI.DrawA(
                _settings, _config.WindowBgOpacity, v => { _config.WindowBgOpacity = v; _config.Save(); }, _config.Save,
                current, next, transferTarget, livingPos, living.Count, hp,
                current != null && tpHint.Length == 0,
                current != null ? TeleportTooltip(current, tpHint) : "",
                living.Count > 0,
                prevDeadAIdx >= 0,
                _macros is { Busy: true },
                MacroLibrary,
                entry => UseQuickBarMacro?.Invoke(entry, current),
                onResendCoord: () =>
                {
                    if (current == null) return;
                    if (_settings.ClickCoordOpensMap) _trainManager.OpenMap(current, true);
                    _macros?.Send(current, "A");
                },
                onTeleport: () => { if (current != null) TeleportRecord(current, _openMap); },
                onNext: () =>
                {
                    if (next == null) return;
                    var isFirstInNewMap = current == null
                        || current.WorldID != next.WorldID
                        || current.TerritoryID != next.TerritoryID;
                    if (_settings.EnableTrafficMacro && isFirstInNewMap)
                        _macros?.SendTrafficMacro(next);
                    else
                        _macros?.Send(next, "A");
                },
                onTraffic: () =>
                {
                    var target = next ?? current;
                    if (target != null) _macros?.SendTrafficMacro(target);
                },
                onTransfer: () =>
                {
                    var target = ResolveTransferTarget(current);
                    if (target != null) _macros?.SendTransferMacro(target);
                    else _trainActionMessage = "暂无下一个有存活 A 怪的服务器";
                },
                onCopyRoute: () =>
                {
                    var code = CreateExportCode(AllWorldsSelected ? TrainExportScope.AllServers : TrainExportScope.Server, aliveOnly: true)
                        ?? CreateExportCode(TrainExportScope.Version, aliveOnly: true);
                    if (code != null && CopyExportCode(code)) _trainActionMessage = "已复制 A 车存活车序";
                },
                onUndo: () =>
                {
                    if (prevDeadAIdx < 0 || prevDeadAIdx >= records.Count) return;
                    _trainManager.SetDead(records[prevDeadAIdx], false);
                    _selectedIndex = prevDeadAIdx;
                    _trainActionMessage = $"已撤回并恢复：{records[prevDeadAIdx].Name}";
                },
                onOpenMain: () => { _huntTrainWindowVisible = true; _focusWindowRequested = true; },
                onCancelMacro: () => _macros?.Cancel(),
                nextPreviewText: next == null ? null : (
                    _settings.EnableTrafficMacro && (current == null || current.WorldID != next.WorldID || current.TerritoryID != next.TerritoryID)
                        ? _macros?.PreviewTraffic(next)
                        : _macros?.PreviewA(next)));
            return;
        }

        var leaderView = GetLeaderView();
        var useLeader = leaderView is { Enabled: true };
        HuntTrainMob? sCur, sNext;
        int sStation, sTotal;
        string countdown, triggerText;
        bool canReport, canEditTime, canNext, canThank, canUndo, canCopyRoute;
        int sCurIdx = -1;
        var prevDeadSIdx = -1;
        if (useLeader && _leader != null)
        {
            sCur = _leader.Current;
            sNext = _leader.Next;
            sStation = leaderView!.CurrentStation;
            sTotal = leaderView.TotalStations;
            countdown = string.IsNullOrWhiteSpace(leaderView.Countdown) ? leaderView.Clock : leaderView.Countdown;
            triggerText = leaderView.CurrentTrigger;
            canReport = leaderView.CanReport;
            canEditTime = sCur != null;
            canNext = leaderView.CanNext;
            canThank = leaderView.CanThank;
            canUndo = leaderView.CanUndo;
            canCopyRoute = sTotal > 0;
        }
        else
        {
            var living = new List<int>();
            for (var i = 0; i < visible.Count; i++)
                if (!records[visible[i]].Dead) living.Add(visible[i]);
            sCurIdx = _selectedIndex >= 0 && _selectedIndex < records.Count && !records[_selectedIndex].Dead && visible.Contains(_selectedIndex)
                ? _selectedIndex
                : (living.Count > 0 ? living[0] : -1);
            sCur = sCurIdx >= 0 ? records[sCurIdx] : null;
            var sNextIdx = sCurIdx >= 0 ? TrainVersionFilter.NextLiving(sCurIdx, visible, records) : -1;
            sNext = sNextIdx >= 0 ? records[sNextIdx] : null;
            sStation = sCurIdx >= 0 ? living.IndexOf(sCurIdx) + 1 : 0;
            sTotal = living.Count;
            countdown = "未定";
            triggerText = sCur != null ? TriggerLabel(sCur) : "";
            canReport = false;
            canEditTime = false;
            canNext = sNext != null;
            canThank = sCur != null && triggerText.Length > 0 && ThankLeader != null;
            var sSearchBefore = sCurIdx >= 0 ? visible.IndexOf(sCurIdx) : visible.Count;
            for (var i = sSearchBefore - 1; i >= 0; i--)
                if (records[visible[i]].Dead) { prevDeadSIdx = visible[i]; break; }
            if (prevDeadSIdx < 0)
                for (var i = visible.Count - 1; i >= 0; i--)
                    if (records[visible[i]].Dead) { prevDeadSIdx = visible[i]; break; }
            canUndo = prevDeadSIdx >= 0;
            canCopyRoute = living.Count > 0;
        }
        var queueEst = ReadCurrentQueueEstimate();
        HuntQuickBarUI.DrawS(
            _settings, _config.WindowBgOpacity, v => { _config.WindowBgOpacity = v; _config.Save(); }, _config.Save,
            sCur, sNext, sStation, sTotal, countdown, triggerText,
            canReport, canEditTime, canNext, canThank, canUndo, canCopyRoute, queueEst,
            _macros is { Busy: true },
            MacroLibrary,
            entry => UseQuickBarMacro?.Invoke(entry, sCur),
            onCurrentCoords: () =>
            {
                if (sCur != null && _settings.ClickCoordOpensMap) _trainManager.OpenMap(sCur, true);
                if (useLeader && leaderView != null)
                    DispatchLeader(new(NativeTrainAction.LeaderCoords, Key: leaderView.CurrentKey), bypassVisibilityCheck: true);
                else if (sCur != null)
                    _macros?.Send(sCur, "S");
            },
            onReport: () =>
            {
                if (useLeader && leaderView != null)
                    DispatchLeader(new(NativeTrainAction.LeaderReport, Key: leaderView.CurrentKey), bypassVisibilityCheck: true);
            },
            onEditTime: () =>
            {
                if (useLeader && leaderView != null)
                    DispatchLeader(new(NativeTrainAction.LeaderTime, Key: leaderView.CurrentKey), bypassVisibilityCheck: true);
            },
            onNext: () =>
            {
                if (useLeader && leaderView != null)
                    DispatchLeader(new(NativeTrainAction.LeaderNext, Key: leaderView.CurrentKey), bypassVisibilityCheck: true);
                else if (sNext != null)
                    _macros?.Send(sNext, "S");
            },
            onThank: () =>
            {
                if (useLeader && leaderView != null)
                    DispatchLeader(new(NativeTrainAction.LeaderThank, Key: leaderView.CurrentKey), bypassVisibilityCheck: true);
                else if (sCur != null && ThankLeader != null && _macros is { Busy: false })
                    _trainActionMessage = ThankLeader(sCur, () => !sCur.Dead);
            },
            onAdvance: () =>
            {
                if (useLeader && leaderView != null)
                    DispatchLeader(new(NativeTrainAction.LeaderAdvance, Key: leaderView.CurrentKey), bypassVisibilityCheck: true);
                else if (sCur != null)
                {
                    _trainManager.SetDead(sCur, true);
                    _selectedIndex = sCurIdx;
                    SelectNext();
                }
            },
            onUndo: () =>
            {
                if (useLeader && leaderView != null)
                    DispatchLeader(new(NativeTrainAction.LeaderUndo, Key: leaderView.CurrentKey), bypassVisibilityCheck: true);
                else if (prevDeadSIdx >= 0 && prevDeadSIdx < records.Count)
                {
                    _trainManager.SetDead(records[prevDeadSIdx], false);
                    _selectedIndex = prevDeadSIdx;
                    _trainActionMessage = $"已撤回并恢复：{records[prevDeadSIdx].Name}";
                }
            },
            onCopyRoute: () =>
            {
                if (useLeader && leaderView != null)
                    DispatchLeader(new(NativeTrainAction.LeaderCopy, Key: leaderView.CurrentKey), bypassVisibilityCheck: true);
                else
                {
                    var code = CreateExportCode(AllWorldsSelected ? TrainExportScope.AllServers : TrainExportScope.Server, aliveOnly: true);
                    if (code != null && CopyExportCode(code)) _trainActionMessage = "已复制 S 车存活车序";
                }
            },
            onSplit: () =>
            {
                if (_macros is not { Busy: false }) return;
                var tpl = string.IsNullOrWhiteSpace(_config.PointMacros.SplitShoutTemplate)
                    ? HuntPointMacroSettings.DefaultSplitMacro
                    : _config.PointMacros.SplitShoutTemplate;
                _macros.SendTemplate(tpl, sCur ?? SelectedMacroMob, "S");
                _trainActionMessage = _macros.Busy ? "" : _macros.Status;
            },
            onQueueShout: () =>
            {
                if (_macros is not { Busy: false }) return;
                if (queueEst.QueuePosition <= 0 && queueEst.EstimatedSeconds <= 0) return;
                var text = WorldTravelQueueModel.RenderQueueShout(_config.PointMacros.QueueShoutTemplate, queueEst);
                _macros.SendTemplate(text, null, "S");
                _trainActionMessage = _macros.Busy ? "" : _macros.Status;
            },
            onOpenPoints: ToggleRiftWindow,
            onOpenMain: () => { _huntTrainWindowVisible = true; _focusWindowRequested = true; },
            onCancelMacro: () => _macros?.Cancel(),
            onEditTrigger: () =>
            {
                if (sCur != null && !sCur.Dead) EditTrigger?.Invoke(sCur);
            },
            nextPreviewText: sNext != null ? _macros?.PreviewNextS(sNext) : null);
    }

}
