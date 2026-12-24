using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using HuntHelper.Gui.Native;
using HuntHelper.Managers.Automation;
using HuntHelper.Utilities;
using HuntHelper.Managers.Hunts.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace HuntHelper.Gui;

public sealed partial class HuntFinderUI
{
    internal bool NativePresentation { get; set; }
    private readonly HuntAutomationManager _automation;
    private readonly Configuration _config;
    private readonly HashSet<uint> _selectedMaps = new();
    private readonly PatrolOptions _options = new();
    private bool _open;
    private bool _quickPatrol;
    private int _expansion = -1;
    private string _feedback = string.Empty;
    private HuntFinderWorldCatalog _worldCatalog = HuntFinderWorldCatalog.Empty;
    private uint _catalogWorld;
    private readonly HuntWorldPicker _worldPicker = new();
    private readonly uint[] _singleWorldBuffer = new uint[1];
    private long _nextCatalogRefresh;
    private RecordingSelection? _recording;
    private int _recordingFocusId;

    // Manual recording never borrows the finder's saved worlds, expansion or routes.
    private sealed class RecordingSelection(Action<IReadOnlyList<uint>, int> start)
    {
        internal readonly Action<IReadOnlyList<uint>, int> Start = start;
        internal readonly HuntWorldPicker Picker = new(recording: true);
        internal readonly List<uint> Worlds = new();
        internal int Version;
        internal bool FocusRequested;
    }

    public HuntFinderUI(HuntAutomationManager automation, Configuration config)
    {
        _automation = automation; _config = config;
        _options.SmartTeleport = config.HuntFinderSmartTeleport;
        _options.TeleportSeconds = config.HuntFinderTeleportSeconds;
        _options.AdaptiveDetection = config.HuntFinderAdaptiveDetection;
        _options.UseRecordedHunts = config.HuntFinderUseRecordedHunts;
        _options.RecheckMissingOnce = config.HuntFinderRecheckMissingOnce;
        _options.RouteMode = Enum.IsDefined(config.HuntFinderRouteMode)
            ? config.HuntFinderRouteMode : PatrolRouteMode.DRCoverage;
        if (_options.RouteMode is PatrolRouteMode.DRCoverage or PatrolRouteMode.RecordedPatrol)
        { _options.RankA = true; _options.RankB = false; _options.Mount = true; _options.Takeoff = true; }
    }
    public void Open()
    {
        _recording = null;
        _open = true;
        _pendingCompactResize = true;
        if (_selectedMaps.Count == 0 && _automation.GetMaps(_options.RouteMode).Any(m => m.TerritoryId == _automation.Context.Territory))
            _selectedMaps.Add(_automation.Context.Territory);
    }

    internal void ToggleWindow()
    {
        if (_open) Close();
        else Open();
    }

    private void Close()
    {
        _open = false;
        _recording = null;
    }

    internal void OpenRecording(Action<IReadOnlyList<uint>, int> start)
    {
        if (_automation.Session.Active) return;
        // Both train windows must wait for explicit confirmation, even on a known hunt map.
        _recording ??= new(start);
        _recording.FocusRequested = true;
        _recordingFocusId++;
        _open = true;
        _pendingCompactResize = true;
        RefreshWorlds();
    }

    private void SelectLocalWorld(RecordingSelection selection)
    {
        var current = _automation.Context.World;
        if (current == 0 || _worldCatalog.Find(current) == null) return;
        selection.Worlds.Clear();
        selection.Worlds.Add(current);
        selection.Picker.DataCenter = _worldCatalog.CurrentGroup(current);
    }

    private bool CanStartRecording(RecordingSelection selection) =>
        !_automation.Session.Active && _catalogWorld != 0 && _catalogWorld == _automation.Context.World &&
        selection.Version is >= 2 and <= 7 && selection.Worlds.Count > 0 &&
        selection.Worlds.All(id => id != 0 && _worldCatalog.Find(id) != null);

    private void ConfirmRecording(RecordingSelection selection)
    {
        if (!_open || _recording != selection || !CanStartRecording(selection)) return;
        Close();
        selection.Start(selection.Worlds.ToArray(), selection.Version);
    }

    private static string RecordingStatus(RecordingSelection selection) =>
        selection.Version == 0 || selection.Worlds.Count == 0
            ? "请选择录制版本和服务器"
            : $"仅录制 {selection.Worlds.Count} 个服务器的 {selection.Version}A · 不自动移动";

    private const string QuickPatrolHelp = "巡查 A车各服未标死的记录，忽略下方筛选。\n核对存活与死亡（标灰保留记录），并自动补全该地图缺失的 A 怪。";
    private bool QuickPatrolActive => _quickPatrol && _automation.Session.Active && _automation.Session.RouteMode == PatrolRouteMode.RecordedPatrol;
    private string FinderActionLabel => _options.RouteMode == PatrolRouteMode.RecordedPatrol
        ? (_automation.Session.Active && !QuickPatrolActive ? "停止巡逻" : "按筛选巡逻")
        : (_automation.Session.Active && !QuickPatrolActive ? "停止找怪" : "开始找怪");

    private void ToggleFinderTask(bool quickPatrol)
    {
        var session = _automation.Session;
        if (session.Active)
        {
            // Only the button that started this run can stop it.
            if (quickPatrol != QuickPatrolActive) return;
            _feedback = string.Empty;
            session.Stop(session.RouteMode == PatrolRouteMode.RecordedPatrol ? "已停止巡逻" : "已停止找怪");
            return;
        }

        _quickPatrol = quickPatrol;
        _feedback = string.Empty;
        if (quickPatrol)
        {
            _automation.StartRecordedPatrol();
            return;
        }
        RefreshWorlds();
        StartPatrol();
    }

    private string FinderStatus()
    {
        var session = _automation.Session;
        if (_feedback.Length > 0) return _feedback;
        if (!session.Active) return session.Message;
        if (session.RouteMode == PatrolRouteMode.RecordedPatrol)
            return $"已核对 {session.PatrolChecked}/{session.PatrolTotal} · 存活 {session.PatrolAlive} · 标死 {session.PatrolMarkedDead}" +
                   (session.PatrolFilled > 0 ? $" · 补全 {session.PatrolFilled}" : "") + $"　{session.Message}";
        return session.Message + $" · 已发现 A {session.FoundA}" +
            (_options.RankB ? $" / B {session.FoundB}" : "") + (session.IsReviewPass ? " · 复核中" : "");
    }

    private void StartPatrol()
    {
        if (_automation.CrystalTravelPending) { _feedback = _automation.CrystalTravelStatus; return; }
        var current = _automation.Context.Territory;
        IEnumerable<PatrolRoute> routes = _options.RouteMode == PatrolRouteMode.RecordedPatrol
            ? (_automation.GetMaps(PatrolRouteMode.DRCoverage) is { Count: > 0 } drMaps ? drMaps : _automation.GetMaps(PatrolRouteMode.Preset))
            : _automation.GetMaps(_options.RouteMode).Where(m => _selectedMaps.Contains(m.TerritoryId))
                .OrderByDescending(m => m.TerritoryId == current)
                .ThenBy(m => HuntFinderMapOrder.SortKey(m.Expansion, m.TerritoryId));
        _options.ExpansionFilter = _expansion;
        _options.TerritoryFilter = _options.RouteMode == PatrolRouteMode.RecordedPatrol && _selectedMaps.Count > 0
            ? new HashSet<uint>(_selectedMaps)
            : null;
        _options.Worlds = _config.HuntFinderMultiWorld
            ? (_config.HuntFinderWorlds ??= new()).Select(_worldCatalog.Find).OfType<HuntTrainWorld>().ToList() : new();
        if (_options.RouteMode == PatrolRouteMode.DRCoverage && _automation.CoverageDataError.Length > 0) _feedback = _automation.CoverageDataError;
        else if (_config.HuntFinderMultiWorld && _options.Worlds.Count != _config.HuntFinderWorlds.Distinct().Count())
            _feedback = "部分已选服务器已不可用，请清空后重新勾选";
        else if (_config.HuntFinderMultiWorld && (!_options.RankA || _options.Worlds.Count == 0))
            _feedback = "多服务器找怪请勾选 A 怪，并按执行顺序勾选至少一个服务器";
        else { _feedback = string.Empty; _automation.Session.Start(routes, _options, Environment.TickCount64); }
    }

    private void TogglePause()
    {
        var session = _automation.Session;
        if (!session.Active) return;
        _feedback = string.Empty;
        if (session.Paused) session.Resume(Environment.TickCount64);
        else session.Pause(Environment.TickCount64);
    }

    private bool MatchesExpansion(PatrolRoute map) => _expansion < 0 || map.Expansion == _expansion;

    private static IReadOnlyList<PatrolRoute> SortedMaps(IReadOnlyList<PatrolRoute> maps) =>
        maps.OrderBy(m => HuntFinderMapOrder.SortKey(m.Expansion, m.TerritoryId)).ToList();

    private void SelectVisibleMaps(IReadOnlyList<PatrolRoute> maps)
    {
        foreach (var map in maps)
            if (MatchesExpansion(map)) _selectedMaps.Add(map.TerritoryId);
    }

    private void SelectCurrentMapOnly(IReadOnlyList<PatrolRoute> maps)
    {
        var current = _automation.Context.Territory;
        var found = maps.FirstOrDefault(m => m.TerritoryId == current);
        if (found == null)
        {
            _feedback = "当前所在地图不是可狩猎地图";
            return;
        }
        _selectedMaps.Clear();
        _selectedMaps.Add(found.TerritoryId);
        if (_expansion >= 0 && _expansion != found.Expansion) _expansion = found.Expansion;
        _feedback = string.Empty;
    }

    private void SetRouteMode(PatrolRouteMode mode)
    {
        if (_automation.Session.Active || _options.RouteMode == mode) return;
        _options.RouteMode = _config.HuntFinderRouteMode = mode;
        if (mode is PatrolRouteMode.DRCoverage or PatrolRouteMode.RecordedPatrol)
        { _options.RankA = true; _options.RankB = false; _options.Mount = true; _options.Takeoff = true; }
        if (mode != PatrolRouteMode.RecordedPatrol)
        {
            var maps = _automation.GetMaps(mode);
            _selectedMaps.IntersectWith(maps.Select(map => map.TerritoryId));
            if (_selectedMaps.Count == 0 && maps.Any(map => map.TerritoryId == _automation.Context.Territory))
                _selectedMaps.Add(_automation.Context.Territory);
            if (_expansion >= 0 && !maps.Any(map => map.Expansion == _expansion)) _expansion = -1;
        }
        _feedback = string.Empty;
        _config.Save();
    }

    internal static string RouteModeLabel(PatrolRouteMode mode) => mode switch
    {
        PatrolRouteMode.DRCoverage => "DR 巡航",
        PatrolRouteMode.RecordedPatrol => "巡逻模式",
        _ => "预设点位",
    };

    private string RecordedPatrolSummary()
    {
        IReadOnlyList<uint> worlds;
        if (_config.HuntFinderMultiWorld)
        {
            worlds = _config.HuntFinderWorlds ??= new();
            if (worlds.Count == 0) return "等待角色登录以读取已记录 A 怪点位。";
        }
        else
        {
            var currentWorld = _automation.Context.World;
            if (currentWorld == 0) return "等待角色登录以读取已记录 A 怪点位。";
            _singleWorldBuffer[0] = currentWorld;
            worlds = _singleWorldBuffer;
        }
        var filterMaps = _selectedMaps.Count > 0 ? _selectedMaps : null;
        _automation.GetRecordedPatrolCounts(worlds, _expansion, out var worldHits, out var mapCount, out var total, filterMaps);
        if (total == 0)
            return filterMaps != null
                ? "所选地图中没有未击杀的已记录 A 怪（清空地图可巡逻本版本全图）。"
                : "当前范围内没有未击杀的已记录 A 怪点位。";
        var scope = filterMaps != null ? $"指定 {mapCount} 张图" : $"本版本 {mapCount} 张图（勾选地图可限定）";
        return $"将巡逻 {worldHits} 服 · {scope}，共 {total} 只存活 A 怪。未发现仅标死不删除。";
    }

    private void RefreshWorlds()
    {
        var current = _automation.Context.World;
        var now = Environment.TickCount64;
        if (current == 0 || now < _nextCatalogRefresh || (_catalogWorld == current && _worldCatalog.Worlds.Count > 0)) return;
        var unopened = new HashSet<uint>();
        var worlds = MapHelpers.GetImportableWorlds(current, out var chineseRegion, unopened);
        _worldCatalog = new HuntFinderWorldCatalog(worlds, chineseRegion);
        if (worlds.Count > 0 && unopened.Count > 0)
        {
            // Keep other choices and their order, even while the sheet is partially loaded.
            unopened.ExceptWith(worlds.Select(w => w.WorldID));
            _recording?.Worlds.RemoveAll(unopened.Contains);
            if (_config.HuntFinderWorlds?.RemoveAll(unopened.Contains) > 0) _config.Save();
        }
        _catalogWorld = current;
        _nextCatalogRefresh = now + 3000;
    }

    private static readonly NativeFormChoice[] TravelChoices =
    {
        new(nameof(HuntWorldTravelProvider.DR), "DR"),
        new(nameof(HuntWorldTravelProvider.Lifestream), "Lifestream"),
    };
    private HuntWorldTravelProvider TravelProvider => _config.HuntFinderTravelProvider == HuntWorldTravelProvider.DR
        ? HuntWorldTravelProvider.DR : HuntWorldTravelProvider.Lifestream;
    private string TravelHelp => TravelProvider == HuntWorldTravelProvider.Lifestream
        ? "使用 Lifestream 时，请关闭 DR 的「替换游戏原生的跨界传送界面」。" : "在 Daily Routines 中启用「快捷跨界传送」。";

    private void SetTravelProvider(string id)
    {
        if (_automation.Session.Active || !_config.HuntFinderMultiWorld) return;
        if (!Enum.TryParse<HuntWorldTravelProvider>(id, out var next) || !Enum.IsDefined(next) ||
            next.ToString() != id || next == _config.HuntFinderTravelProvider) return;
        _config.HuntFinderTravelProvider = next;
        _config.Save();
        // Don't leave the previous provider's failure in the status bar.
        _feedback = $"跨服方式已切换为 {next}，找怪、巡逻和列表传送均使用此方式";
    }

    private void OpenTravelHelp()
    {
        var url = TravelProvider == HuntWorldTravelProvider.Lifestream
            ? "https://github.com/NightmareXIV/Lifestream"
            : "https://github.com/Dalamud-DailyRoutines/DailyRoutines";
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }
}
