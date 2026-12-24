using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Config;
using Dalamud.Plugin.Services;
using Dalamud.Plugin;
using Dalamud.Interface.Textures.TextureWraps;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Managers.MapData;
using HuntHelper.Utilities;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Numerics;

namespace HuntHelper.Managers.Automation;

public sealed class HuntAutomationManager : IPatrolHost, IDisposable
{
    private readonly IClientState _client;
    private readonly IPlayerState _player;
    private readonly IObjectTable _objects;
    private readonly ICondition _condition;
    private readonly IAetheryteList _aetherytes;
    private readonly IDataManager _data;
    private readonly TrainManager _trains;
    private readonly HuntManager _hunts;
    private readonly NavigationManager _navigation;
    private readonly Configuration _config;
    private readonly MapDataManager _mapData;
    private readonly Dictionary<uint, string> _previewImageNames;
    private DRPatrolPreview? _preview;
    private readonly IGameConfig _gameConfig;
    private readonly IFramework _framework;
    private readonly HuntInstanceLayout _mapInstances = new();
    private long _nextInstanceObservation;
    private readonly CoverageRangeLease _coverageRange;
    private System.Threading.Tasks.Task? _rangeRestoreTask;
    private readonly string _coverageDataPath;
    private IReadOnlyList<PatrolRoute>? _coverageMaps;
    public string CoverageDataError { get; private set; } = string.Empty;
    private readonly DRWorldTravel _drTravel;
    private readonly LifestreamWorldTravel _lifestreamTravel;
    private IPatrolWorldTravel? _pendingTravel;
    private IPatrolWorldTravel SelectedTravel => _config.HuntFinderTravelProvider == HuntWorldTravelProvider.DR
        ? _drTravel : _lifestreamTravel;
    private IPatrolWorldTravel PatrolTravel => _pendingTravel ?? SelectedTravel;
    private readonly HuntCrystalTravel _crystalTravel;
    private IReadOnlyDictionary<uint, HuntTrainWorld> _teleportWorlds = new Dictionary<uint, HuntTrainWorld>();
    private uint _teleportCatalogWorld;
    private long _retryTeleportCatalogAt;
    private readonly Dictionary<uint, bool> _huntCrystalAvailability = new();
    private readonly Dictionary<uint, string> _huntWorldAvailability = new();
    private HashSet<uint> _huntUnlockedCrystals = new();
    private uint _huntAvailabilityWorld;
    private IPatrolWorldTravel? _huntAvailabilityProvider;
    private long _nextHuntAvailabilityRefresh;
    public bool CrystalTravelPending => _crystalTravel.Busy;
    public bool IsTravelTarget(HuntTrainMob mob) => ReferenceEquals(_crystalTravel.ActiveRecord, mob);
    public bool HasQueuedTeleport => _crystalTravel.QueuedRecord != null;
    public bool InCombat => _condition[ConditionFlag.InCombat];
    public string CrystalTravelStatus => _crystalTravel.Status;
    public string WorldTravelName => PatrolTravel.Name;
    public string WorldTravelError => PatrolTravel.Error;
    public bool WorldTravelBusy => PatrolTravel.Busy;
    public string WorldTravelStopHint => PatrolTravel.StopHint;
    public string WorldVisitProblem(HuntTrainWorld world) => PatrolTravel.VisitProblem(world);

    public bool ChangeWorld(HuntTrainWorld world, out string error)
    {
        var provider = PatrolTravel;
        PluginLog.Log($"[找怪] 跨服请求 {provider.Name} → {world.WorldID}");
        if (!provider.Change(world, out error)) return false;
        _pendingTravel = provider;
        return true;
    }

    public void ReleaseWorldTravel()
    {
        _pendingTravel?.ReleaseOwnedRequest();
        _pendingTravel = null;
    }

    public void AbortWorldTravel()
    {
        _pendingTravel?.AbortOwnedRequest();
        _pendingTravel = null;
    }

    private readonly HuntDeathMonitor _deaths = new();
    private readonly HuntDeathMonitor _sDeaths = new();
    private readonly SpotArrivalState _spotArrival = new();
    private readonly TrainManager? _sTrains;
    private long _nextTick, _nextAction, _nextDeath, _takeoffStarted, _nextSlowVoxelLog, _lastMovedAt;
    private Vector3 _lastObservedPos;
    private bool _hasObservedPos;
    private bool _disposed;
    public PatrolSession Session { get; }
    public DRPatrolPreview? Preview
    {
        get
        {
            if (_disposed || _preview is not { } preview) return null;
            if (preview.State == PatrolState.Stopped)
            {
                if (!_config.HuntFinderKeepPreviewOpen) return null;
            }
            else if (!Session.Active || Session.RouteMode != PatrolRouteMode.DRCoverage ||
                Session.State is not (PatrolState.Scanning or PatrolState.PreparingMove or PatrolState.Moving) ||
                Session.CurrentRoute is not { } route || route.TerritoryId != preview.Territory || route.MapId != preview.Map)
                return null;
            if (Session.State == PatrolState.Moving && _navigation.Interrupted) return null;
            var context = Context;
            return context.LoggedIn && context.Ready && !context.Dead && !context.InCombat && context.World != 0 && context.World == preview.World &&
                context.Territory == preview.Territory && context.Map == preview.Map && context.Instance == preview.Instance
                ? preview : null;
        }
    }
    public List<PatrolRoute> Maps { get; } = new();
    private readonly Dictionary<uint, PatrolRoute> _mapsByTerritory = new();
    public bool Navigating => _navigation.OwnsMovement;
    public bool NavigationInterrupted => _navigation.Interrupted;
    public string NavigationMessage => _navigation.LastMessage;
    public bool SpotTravelActive => _spotArrival.Active;
    public string SpotTravelStatus => _spotArrival.Status;
    private bool AreaReady => _player.IsLoaded && _objects.LocalPlayer != null && _client.TerritoryType != 0 &&
        _client.MapId != 0 && !_condition[ConditionFlag.BetweenAreas] && !_condition[ConditionFlag.BetweenAreas51];
    private bool VisitingWorld => _condition[ConditionFlag.WaitingToVisitOtherWorld] ||
        _condition[ConditionFlag.ReadyingVisitOtherWorld];
    public PatrolContext Context => new(_player.CurrentWorld.RowId, _client.TerritoryType, _client.MapId,
        MapHelpers.CurrentInstance, _objects.LocalPlayer?.Position ?? Vector3.Zero,
        _client.IsLoggedIn,
        AreaReady && (_coverageRange.Active || !_condition[ConditionFlag.Casting]),
        _condition[ConditionFlag.InCombat], _objects.LocalPlayer?.IsDead ?? false);

    public HuntAutomationManager(IClientState client, IPlayerState player, IObjectTable objects, ICondition condition,
        IAetheryteList aetherytes, IDataManager data, TrainManager trains, HuntManager hunts, NavigationManager navigation,
        MapDataManager maps, Configuration config, IDalamudPluginInterface pluginInterface, IGameConfig gameConfig, IFramework framework, ICommandManager commands, IGameGui gameGui, TrainManager? sTrains = null)
    {
        _client = client; _player = player; _objects = objects; _condition = condition; _aetherytes = aetherytes;
        _data = data; _trains = trains; _hunts = hunts; _navigation = navigation; _config = config;
        _mapData = maps;
        _previewImageNames = maps.SpawnPointsList.GroupBy(map => (uint)map.MapID)
            .ToDictionary(group => group.Key, group => group.First().MapName);
        _gameConfig = gameConfig;
        _framework = framework;
        _coverageRange = new(ReadCoverageRange, ApplyCoverageRange);
        _gameConfig.SystemChanged += OnSystemConfigChanged;
        _coverageDataPath = Path.Combine(pluginInterface.AssemblyLocation.Directory!.FullName, "Data", "DRSpawnPoints.json");
        _lifestreamTravel = new(pluginInterface, () => _client.IsLoggedIn && AreaReady && !VisitingWorld &&
            gameGui.GetAddonByName("DRFastWorldTravel") is { IsNull: false, IsVisible: true } &&
            gameGui.GetAddonByName("WorldTravelSelect") is not { IsNull: false, IsVisible: true });
        _drTravel = new(pluginInterface, commands,
            () => { var c = Context; return (c.World, c.LoggedIn && c.Ready); },
            () => VisitingWorld);
        _crystalTravel = new(() => SelectedTravel, SendHuntCrystal);
        _sTrains = sTrains;
        if (_sTrains != null) _sTrains.ManualDeadStateChanged += _sDeaths.ManualChange;
        Session = new(this);
        _trains.ManualDeadStateChanged += _deaths.ManualChange;
        _trains.WorldDeleted += OnWorldDeleted;
        foreach (var map in maps.SpawnPointsList)
        {
            var zone = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(map.MapID);
            if (zone == null || zone.Value.Map.RowId == 0) continue;
            var route = new PatrolRoute { TerritoryId = map.MapID, MapId = zone.Value.Map.RowId,
                Name = zone.Value.PlaceName.ValueNullable?.Name.ToString() ?? map.MapName,
                Expansion = (int)zone.Value.ExVersion.RowId,
                MapScale = _hunts.GetMapZoneScale(map.MapID),
                Points = map.Positions.Where(p => p.A || p.B).GroupBy(p => p.Position)
                    .Select(g => new PatrolPoint { MapPosition = g.Key, ForA = g.Any(p => p.A), ForB = g.Any(p => p.B) }).ToList() };
            Maps.Add(route);
            _mapsByTerritory[route.TerritoryId] = route;
        }
        _framework.Update += ObserveCurrentInstance;
    }

    private void ObserveCurrentInstance(IFramework framework)
    {
        var now = Environment.TickCount64;
        if (now < _nextInstanceObservation) return;
        _nextInstanceObservation = now + 500;
        if (!_client.IsLoggedIn || !_player.IsLoaded || _objects.LocalPlayer == null ||
            _client.TerritoryType == 0 || _client.MapId == 0 || _condition[ConditionFlag.BetweenAreas] ||
            _condition[ConditionFlag.BetweenAreas51] || _condition[ConditionFlag.LoggingOut] ||
            _condition[ConditionFlag.ReadyingVisitOtherWorld] || _condition[ConditionFlag.WaitingToVisitOtherWorld]) return;
        _mapInstances.Observe(_player.CurrentWorld.RowId, _client.TerritoryType, MapHelpers.CurrentInstance);
    }

    internal IReadOnlyList<uint> GetMapInstances(uint world, uint territory)
    {
        var records = _trains.GetTrainRecords(world);
        return _mapInstances.Instances(world, territory,
            _sTrains == null ? records : records.Concat(_sTrains.GetTrainRecords(world)));
    }

    private void OnWorldDeleted(uint id) { if (id == Context.World && Session.Active) Session.Stop("已删除当前服记录，停止找怪"); }

    public IReadOnlyList<PatrolRoute> GetMaps(PatrolRouteMode mode)
    {
        if (mode != PatrolRouteMode.DRCoverage) return Maps;
        if (_coverageMaps != null) return _coverageMaps;
        if (DRPatrolRoutes.TryLoad(_coverageDataPath, Maps, out var routes, out var error))
        {
            CoverageDataError = string.Empty;
            return _coverageMaps = routes;
        }
        CoverageDataError = error;
        return _coverageMaps = Array.Empty<PatrolRoute>();
    }

    public bool BeginCoverage(out string error)
    {
        if (_rangeRestoreTask is { IsCompleted: false })
        { error = "正在恢复上次找怪的显示范围，请稍后重试"; return false; }
        error = _navigation.GetCoverageDisabledReason();
        return error.Length == 0 && _coverageRange.TryAcquire(out error);
    }

    public void EndCoverage()
    {
        if (!_framework.IsInFrameworkUpdateThread)
        {
            // Unload can arrive outside the game thread. Keep the lease alive in
            // the queued action so restoring the runtime setting remains safe.
            if (_rangeRestoreTask == null || _rangeRestoreTask.IsCompleted)
                _rangeRestoreTask = _framework.RunOnFrameworkThread(RestoreCoverageRange);
            return;
        }
        RestoreCoverageRange();
    }

    private void RestoreCoverageRange()
    {
        try { _coverageRange.Release(); }
        catch (Exception ex) { PluginLog.Warning(ex, "Could not restore object display range; will retry while idle"); }
    }

    private uint? ReadCoverageRange() => _gameConfig.System.TryGetUInt(nameof(SystemConfigOption.DynamicAroundRangeMode), out var mode) ? mode : null;

    private static unsafe void ApplyCoverageRange(uint mode)
    {
        // The normal ConfigModule application path updates runtime state as well
        // as the stored option. IGameConfig.System.Set alone can defer its effect.
        var module = ConfigModule.Instance();
        if (module == null) throw new InvalidOperationException("游戏系统设置尚未就绪");
        for (var index = 0; index < module->Options.Length; index++)
        {
            if (module->Options[index].GetName() != nameof(SystemConfigOption.DynamicAroundRangeMode)) continue;
            if (!module->SetValueByIndex(index, checked((int)mode), 0, true, true))
                throw new InvalidOperationException("游戏无法应用角色与物体显示范围设置");
            return;
        }
        throw new InvalidOperationException("当前国服客户端未找到角色与物体显示范围设置");
    }

    private void OnSystemConfigChanged(object? sender, ConfigChangeEvent change)
    {
        if (change.Option is SystemConfigOption.DynamicAroundRangeMode ||
            change.Name == nameof(SystemConfigOption.DynamicAroundRangeMode))
            _coverageRange.NotifyExternalChange();
    }

    public bool TryCoverageDestination(Vector3 candidate, out Vector3 destination)
    {
        var start = Environment.TickCount64;
        var resolved = _navigation.TryResolveCoveragePoint(candidate, out destination);
        var now = Environment.TickCount64;
        if (now - start >= 100 && now >= _nextSlowVoxelLog)
        {
            _nextSlowVoxelLog = now + 15000;
            ReportCoverageIssue($"地图 {_client.TerritoryType}，飞行网格查询耗时 {now - start} ms，候选点 {candidate:F1}");
        }
        return resolved;
    }

    public IReadOnlyList<PatrolCoverageCrystal> CoverageCrystals(PatrolRoute route)
    {
        var scale = MapScale(route);
        if (scale <= 0) return Array.Empty<PatrolCoverageCrystal>();
        return AvailableCrystals(route.TerritoryId).Where(c => c.Position.HasValue && DRScanRules.CrystalAllowed(c.Id))
            .Select(c => new PatrolCoverageCrystal(c, PatrolTravelPlanner.Horizontal(c.WorldPosition ??
                NavigationRules.FromHuntMapCoordinates(c.Position!.Value, scale))))
            .Where(c => float.IsFinite(c.Position.X) && float.IsFinite(c.Position.Y)).ToList();
    }

    public float CoverageSpeed(PatrolOptions options) => TravelSpeed(options);
    public string CoverageMountError => _condition[ConditionFlag.Mounted] &&
        Control.GetFlightAllowedStatus() != Control.FlightAllowedStatus.CanFly
        ? "DR 巡航需要当前地图已解锁飞行" : string.Empty;
    public bool CoveragePathPending => _navigation.CoveragePathPending;
    public bool CoverageNavigationReady => _navigation.CoverageNavigationReady;
    public string CoveragePathStartProblem => _navigation.GetIdleProblem();
    private HuntTrainMob CoverageTarget(PatrolRoute route, Vector3 destination)
    {
        var world = _trains.GetCurrentWorld();
        return new("找怪扫描点", 0, route.TerritoryId, route.MapId, Context.Instance, route.Name, Vector2.Zero,
            DateTime.UtcNow, false, world.WorldID, world.WorldName, world.DataCenterName, destination);
    }
    public bool BeginCoveragePath(PatrolRoute route, Vector3 destination)
    {
        var safeDestination = _navigation.LiftFlightPoint(destination, PatrolTravelPlanner.FlightClearance(route.TerritoryId));
        return _navigation.BeginCoveragePath(CoverageTarget(route, safeDestination));
    }
    public List<Vector3>? TakeCoveragePath() => _navigation.TakeCoveragePath();
    // Only adjust the goal before pathfinding. Moving individual nodes after
    // pathfinding can turn a clear segment into a collision with an overhang.
    public bool FollowCoveragePath(PatrolRoute route, List<Vector3> path) =>
        path.Count != 0 && _navigation.FollowCoveragePath(CoverageTarget(route, path[^1]), path);

    public void ReportCoverageIssue(string message) => PluginLog.Warning("DR 巡航：{Issue}", message);

    private IGameObject? GetRubySeaFerry() => _objects.FirstOrDefault(o => o.ObjectKind == ObjectKind.EventNpc &&
        o.BaseId == DRScanRules.RubySeaFerryNpc &&
        Vector3.DistanceSquared(o.Position, DRScanRules.RubySeaFerryDock) <= 25);

    public bool StartRubySeaSweep(PatrolRoute route, Vector3 position) => _navigation.TryMoveTo(CoverageTarget(route, position), fly: true);

    public Vector3? FindRubySeaFerry() => GetRubySeaFerry()?.Position;

    public bool ApproachRubySeaFerry(PatrolRoute route, Vector3 position) => _navigation.TryMoveTo(CoverageTarget(route, position));

    public bool RubySeaFerryAirborne => _condition[ConditionFlag.InFlight];
    public bool CanBoardRubySeaFerry => !RubySeaFerryAirborne && !_condition[ConditionFlag.Mounted];

    public bool LandAtRubySeaFerry(PatrolRoute route, Vector3 dock)
    {
        // The flight solver can stop just above the deck within its path tolerance.
        // A short downward input lets the client collide with the deck and land.
        var belowDeck = dock - Vector3.UnitY * 4;
        return _navigation.FollowCoveragePath(CoverageTarget(route, belowDeck), [belowDeck]);
    }

    public unsafe void DismountAtRubySeaFerry()
    {
        var now = Environment.TickCount64;
        if (now < _nextAction || RubySeaFerryAirborne || !_condition[ConditionFlag.Mounted]) return;
        _nextAction = now + 1000;
        var actions = ActionManager.Instance();
        if (actions != null) actions->UseAction(ActionType.GeneralAction, 23);
    }

    public unsafe bool BoardRubySeaFerry()
    {
        var context = Context;
        if (context.Territory != DRScanRules.RubySea || !context.Ready || context.InCombat || context.Dead ||
            !CanBoardRubySeaFerry || GetRubySeaFerry() is not { IsTargetable: true } ferry ||
            Vector3.DistanceSquared(context.Position, ferry.Position) >
                DRScanRules.RubySeaFerryInteractionRange * DRScanRules.RubySeaFerryInteractionRange)
            return false;
        var targets = TargetSystem.Instance();
        if (targets == null) return false;
        targets->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)ferry.Address);
        return true;
    }

    public IDalamudTextureWrap? GetPreviewMapImage(uint territory)
    {
        if (Preview?.Territory != territory || !_previewImageNames.TryGetValue(territory, out var mapName)) return null;
        _hunts.EnsureMapImages(_mapData.SpawnPointsList);
        return _hunts.GetMapImage(mapName);
    }

    private void UpdatePreview()
    {
        var context = Context;
        var preview = Session.GetDRPreview(context);
        if (preview == null && _config.HuntFinderKeepPreviewOpen && context.LoggedIn && context.Ready &&
            context.World != 0 && NavigationRules.IsFinite(context.Position))
        {
            var map = GetMaps(PatrolRouteMode.DRCoverage).FirstOrDefault(r => r.TerritoryId == context.Territory && r.MapId == context.Map);
            var points = _preview is { State: PatrolState.Stopped } previous && previous.Territory == context.Territory && previous.Map == context.Map
                ? previous.Points
                : map?.Points.Select(p => new DRPreviewPoint(p.Position!.Value, false)).ToArray() ?? Array.Empty<DRPreviewPoint>();
            preview = new DRPatrolPreview
            {
                World = context.World, Territory = context.Territory, Map = context.Map, Instance = context.Instance,
                MapName = map?.Name ?? string.Empty, State = PatrolState.Stopped, Player = context.Position, Points = points,
                Status = Session.Active ? Session.Message : map == null ? "常驻开启 · 当前地图无 DR 巡点" : "常驻开启 · 等待开始找怪"
            };
        }
        if (preview == null) { _preview = null; return; }
        IReadOnlyList<Vector3> path = Array.Empty<Vector3>();
        var pathStatus = string.Empty;
        if (preview.State == PatrolState.Moving)
        {
            var remaining = _navigation.GetOwnedPath(out pathStatus);
            if (remaining.Count > 0)
            {
                var connected = new Vector3[remaining.Count + 1];
                connected[0] = preview.Player;
                for (var index = 0; index < remaining.Count; index++) connected[index + 1] = remaining[index];
                path = connected;
            }
        }
        var mapScale = _hunts.GetMapZoneScale(preview.Territory);
        _preview = preview with
        {
            WorldName = _trains.GetCurrentWorld().WorldName,
            MapScale = mapScale,
            SpawnMapCoordinates = preview.SpawnTarget is { } spawn ? MapHelpers.ConvertToMapCoordinate(spawn, mapScale) : null,
            Path = path,
            PathStatus = pathStatus
        };
    }

    public void Tick()
    {
        if (_disposed) return;
        var now = Environment.TickCount64;
        try
        {
            if (now < _nextTick)
            {
                if (!_coverageRange.ChangedExternally) Session.AdvanceCoveragePlanning();
                return;
            }
            _nextTick = now + 250;
            UpdateMotionTracker(now);
            if (_crystalTravel.Busy)
            {
                try
                {
                    TickHuntTeleport(Context, now);
                }
                catch (Exception ex)
                {
                    _crystalTravel.Cancel("传送失败，请检查角色状态和跨服插件");
                    PluginLog.Warning(ex, "Hunt crystal travel failed");
                }
            }
            if (Session.Active && _spotArrival.Active) _spotArrival.Cancel("已切换为找怪模式，取消单点前往");
            if (_spotArrival.Active) TickSpotArrival(Context, now);
            if (Session.Active && _coverageRange.Active && (_coverageRange.ChangedExternally || ReadCoverageRange() != 2))
                Session.Stop("角色与物体显示范围已改变，DR 覆盖扫描已停止");
            if (!Session.Active && _coverageRange.Active) EndCoverage();
            Session.Tick(now);
            UpdatePreview();
            if ((_config.HuntDeathMonitoring || _config.HuntSDeathMonitoring) && now >= _nextDeath)
            {
                _nextDeath = now + 500;
                var context = Context;
                // During verification only the patrol may decide the result for an A record.
                var monitorA = _config.HuntDeathMonitoring && !_trains.RecordingSuppressed;
                IReadOnlyList<HuntTrainMob> aRecords = monitorA ? _trains.GetAllTrainRecords() : Array.Empty<HuntTrainMob>();
                IReadOnlyList<HuntTrainMob> sRecords = _config.HuntSDeathMonitoring && _sTrains != null ? _sTrains.GetAllTrainRecords() : Array.Empty<HuntTrainMob>();
                var hasInZone = context.LoggedIn && context.Ready && context.World != 0 &&
                    (HasRecordInZone(aRecords, context) || HasRecordInZone(sRecords, context));
                IReadOnlyList<HuntObservation> observations = hasInZone
                    ? _objects.OfType<IBattleNpc>().Select(n => new HuntObservation(n.NameId, n.Position, n.CurrentHp, n.MaxHp)).ToList()
                    : Array.Empty<HuntObservation>();
                if (monitorA && _deaths.Update(context, aRecords, observations, now, _trains.CanRecord, _trains.AllowsRecording))
                    _trains.SaveHuntTrainRecord();
                if (_config.HuntSDeathMonitoring && _sTrains != null && _sDeaths.Update(context, sRecords, observations, now, _sTrains.RecordTrain))
                    _sTrains.SaveHuntTrainRecord();
            }
            if (!_config.HuntDeathMonitoring) _deaths.Reset();
            if (!_config.HuntSDeathMonitoring) _sDeaths.Reset();
        }
        catch (Exception ex)
        {
            _preview = null;
            Session.Stop($"找怪暂停：{ex.Message}");
            PluginLog.Warning(ex, "Hunt automation stopped");
        }
    }

    private static bool HasRecordInZone(IReadOnlyList<HuntTrainMob> records, PatrolContext context)
    {
        for (var i = 0; i < records.Count; i++)
        {
            var m = records[i];
            if (m.WorldID == context.World && m.TerritoryID == context.Territory && m.MapID == context.Map && m.Instance == context.Instance)
                return true;
        }
        return false;
    }

    private IReadOnlyList<PatrolCrystal> AvailableCrystals(uint territory, HashSet<uint>? unlocked = null)
    {
        unlocked ??= ReadUnlockedCrystals();
        var sheet = _data.GetExcelSheet<Aetheryte>();
        var positions = TeleportManager.GetPatrolCrystals(territory).ToDictionary(a => a.AetheryteID);
        var crystals = new List<PatrolCrystal>();
        foreach (var id in unlocked.Order())
        {
            if (sheet.GetRowOrDefault(id) is not { } row || !row.IsAetheryte || row.Territory.RowId != territory) continue;
            var data = positions.GetValueOrDefault(id);
            crystals.Add(new(id, row.PlaceName.ValueNullable?.Name.ToString() ?? $"水晶 {id}",
                data.Position.X > 1 && data.Position.Y > 1 ? data.Position : null) { WorldPosition = data.WorldPosition });
        }
        return crystals;
    }

    private CombatTravelOrigin TravelOrigin(PatrolContext context) =>
        new(_player.IsLoaded ? _player.ContentId : 0, context.World, context.Territory, context.Instance);

    private void UpdateMotionTracker(long now)
    {
        var lp = _objects.LocalPlayer;
        if (lp == null || !NavigationRules.IsFinite(lp.Position))
        {
            _hasObservedPos = false;
            return;
        }
        var pos = lp.Position;
        if (_hasObservedPos && Vector3.DistanceSquared(pos, _lastObservedPos) > 0.0225f) // > 0.15m in 250ms
            _lastMovedAt = now;
        _lastObservedPos = pos;
        _hasObservedPos = true;
    }

    private bool IsRecentlyMoving() =>
        _hasObservedPos && Environment.TickCount64 - _lastMovedAt < 350;

    public bool ReadyToTeleport =>
        Context.Ready && !Context.InCombat && !Context.Dead && !VisitingWorld &&
        !_condition[ConditionFlag.Casting] && !_condition[ConditionFlag.BetweenAreas] &&
        !_condition[ConditionFlag.BetweenAreas51] && !IsRecentlyMoving() && TeleportActionReady();

    public bool IsTeleportCasting => _condition[ConditionFlag.Casting];

    private static unsafe bool TeleportActionReady()
    {
        var actions = ActionManager.Instance();
        return actions != null && actions->AnimationLock <= 0 && actions->GetActionStatus(ActionType.Action, 5) == 0;
    }

    private void TickHuntTeleport(PatrolContext context, long now)
    {
        if (_crystalTravel.ActiveRecord is { } target &&
            !_trains.GetTrainRecords(target.WorldID).Contains(target) &&
            _sTrains?.GetTrainRecords(target.WorldID).Contains(target) != true)
        {
            _crystalTravel.CancelContinuation();
            return;
        }
        var ready = context.LoggedIn && context.Ready && !VisitingWorld;
        var canTeleport = ready && !context.InCombat && !context.Dead &&
            !_condition[ConditionFlag.Casting] && !IsRecentlyMoving() && TeleportActionReady();
        if (HasQueuedTeleport)
        {
            var valid = context.LoggedIn && AreaReady && !context.Dead && !Session.Active && !_navigation.OwnsMovement &&
                !VisitingWorld;
            _crystalTravel.TickCombat(TravelOrigin(context), valid, canTeleport && !_lifestreamTravel.Busy, now);
            return;
        }
        _crystalTravel.Tick(context.World, ready, canTeleport, now);
    }

    public string GetHuntTeleportProblem(HuntTrainMob mob, bool isA)
    {
        if (IsTravelTarget(mob)) return "";
        var problem = GetHuntTravelContextProblem(mob, isA, out var currentWorld);
        if (problem.Length != 0) return problem;

        // Rendering multiple rows must share the same native aetheryte list and
        // provider preflight. Recheck live state separately when a button is clicked.
        var now = Environment.TickCount64;
        if (currentWorld != _huntAvailabilityWorld || _huntAvailabilityProvider != SelectedTravel || now >= _nextHuntAvailabilityRefresh)
        {
            _huntUnlockedCrystals = ReadUnlockedCrystals();
            _huntCrystalAvailability.Clear();
            _huntWorldAvailability.Clear();
            _huntAvailabilityWorld = currentWorld;
            _huntAvailabilityProvider = SelectedTravel;
            _nextHuntAvailabilityRefresh = now + 1000;
        }

        if (!_huntCrystalAvailability.TryGetValue(mob.TerritoryID, out var hasCrystal))
        {
            hasCrystal = AvailableCrystals(mob.TerritoryID, _huntUnlockedCrystals).Count > 0;
            _huntCrystalAvailability[mob.TerritoryID] = hasCrystal;
        }
        if (!hasCrystal) return "该地图没有已解锁的可用水晶";
        if (mob.WorldID == currentWorld) return string.Empty;

        if (!_huntWorldAvailability.TryGetValue(mob.WorldID, out problem))
            _huntWorldAvailability[mob.WorldID] = problem = GetHuntWorldProblem(currentWorld, mob.WorldID, out _);
        return problem;
    }

    private string GetHuntTravelContextProblem(HuntTrainMob mob, bool isA, out uint currentWorld)
    {
        currentWorld = 0;
        if (mob.Dead) return "该怪物已标记死亡";
        if (mob.WorldID == 0) return "该记录未标注服务器";
        if (_crystalTravel.Busy && !(isA && HasQueuedTeleport)) return _crystalTravel.Status;
        if (Session.Active) return "请先停止找怪";
        if (_navigation.OwnsMovement) return "请先停止移动";

        var context = Context;
        var queue = isA && (context.InCombat || HasQueuedTeleport);
        if (!context.LoggedIn || !(queue ? AreaReady : context.Ready && !context.InCombat) ||
            context.Dead || context.World == 0 || VisitingWorld)
            return "角色当前无法传送，请等待加载或当前操作完成";
        currentWorld = context.World;
        return string.Empty;
    }

    private HashSet<uint> ReadUnlockedCrystals() => _aetherytes.Select(a => a.AetheryteId).ToHashSet();

    private string GetHuntWorldProblem(uint currentWorld, uint targetWorld, out HuntTrainWorld? destinationWorld)
    {
        destinationWorld = null;
        if (currentWorld == targetWorld) return string.Empty;
        if (_teleportCatalogWorld != currentWorld || _teleportWorlds.Count == 0 && Environment.TickCount64 >= _retryTeleportCatalogAt)
        {
            _teleportWorlds = MapHelpers.GetImportableWorlds(currentWorld).ToDictionary(world => world.WorldID);
            _teleportCatalogWorld = currentWorld;
            _retryTeleportCatalogAt = Environment.TickCount64 + 2000;
        }
        if (!_teleportWorlds.TryGetValue(targetWorld, out destinationWorld)) return "该记录的服务器无法访问";
        return SelectedTravel.VisitProblem(destinationWorld);
    }

    public bool TryHuntTeleport(HuntTrainMob mob, bool isA, out string error)
    {
        if (IsTravelTarget(mob))
        {
            _crystalTravel.CancelContinuation();
            error = "";
            return true;
        }
        error = GetHuntTravelContextProblem(mob, isA, out var currentWorld);
        if (error.Length != 0) return false;
        var crystal = PatrolTravelPlanner.NearestHuntCrystal(mob, AvailableCrystals(mob.TerritoryID));
        if (crystal == 0) { error = "该地图没有已解锁的可用水晶"; return false; }
        error = GetHuntWorldProblem(currentWorld, mob.WorldID, out var destinationWorld);
        if (error.Length != 0) return false;
        if (isA && (InCombat || HasQueuedTeleport))
        {
            if (_crystalTravel.Queue(TravelOrigin(Context), mob, destinationWorld ?? _trains.GetCurrentWorld(),
                    crystal, SendQueuedCrystal, Environment.TickCount64)) return true;
            error = "无法预存传送，请确认当前角色和区服";
            return false;
        }
        if (destinationWorld != null) PluginLog.Log($"[车序] 跨服请求 {SelectedTravel.Name} → {destinationWorld.WorldID}");
        var accepted = destinationWorld == null
            ? _crystalTravel.Send(crystal, _trains.GetCurrentWorld().WorldName)
            : _crystalTravel.Begin(destinationWorld, crystal, Environment.TickCount64, mob);
        if (!accepted) error = _crystalTravel.Status;
        return accepted;
    }

    public bool TryTeleportToSpot(uint worldId, uint territoryId, uint mapId, Vector2 position, string label, out string error)
    {
        error = string.Empty;
        if (territoryId == 0 || mapId == 0 || !float.IsFinite(position.X) || !float.IsFinite(position.Y))
        {
            error = "目标点位坐标无效";
            return false;
        }
        var current = Context;
        var targetWorldId = worldId != 0 ? worldId : current.World;
        var synthetic = new HuntTrainMob(label, 0, territoryId, mapId, 0, MapHelpers.GetMapName(territoryId),
            position, DateTime.UtcNow, false, targetWorldId);
        error = GetHuntTravelContextProblem(synthetic, isA: false, out var currentWorld);
        if (error.Length != 0) return false;
        var crystal = PatrolTravelPlanner.NearestHuntCrystal(synthetic, AvailableCrystals(territoryId));
        if (crystal == 0) { error = "该地图没有已解锁的可用水晶"; return false; }
        error = GetHuntWorldProblem(currentWorld, targetWorldId, out var destinationWorld);
        if (error.Length != 0) return false;
        if (destinationWorld != null) PluginLog.Log($"[点位中心] 跨服请求 {SelectedTravel.Name} → {destinationWorld.WorldID} ({label})");
        var accepted = destinationWorld == null
            ? _crystalTravel.Send(crystal, _trains.GetCurrentWorld().WorldName)
            : _crystalTravel.Begin(destinationWorld, crystal, Environment.TickCount64, record: null);
        if (!accepted) error = _crystalTravel.Status;
        return accepted;
    }

    public void CancelSpotTravel(string reason = "已停止前往点位")
    {
        var wasActive = _spotArrival.Active;
        _spotArrival.Cancel(reason);
        if (wasActive)
        {
            if (_crystalTravel.Busy) _crystalTravel.Cancel(reason);
            if (_navigation.OwnsMovement) _navigation.Stop();
        }
    }

    /// <summary>
    /// Full end-to-end spot travel: cross-world / nearest crystal teleport (skipped if already
    /// closer on the same world &amp; zone), auto-mount flight to exact ground coordinate, and touch down.
    /// </summary>
    public bool TryGoToSpotAndLand(uint worldId, uint territoryId, uint mapId, Vector2 position, string label, out string error)
    {
        error = string.Empty;
        if (territoryId == 0 || mapId == 0 || !float.IsFinite(position.X) || !float.IsFinite(position.Y))
        {
            error = "目标点位坐标无效";
            return false;
        }
        if (Session.Active)
        {
            error = "请先停止找怪";
            return false;
        }

        if (_spotArrival.Active) CancelSpotTravel("已切换新的点位目标");

        var ctx = Context;
        if (!ctx.LoggedIn || !ctx.Ready || ctx.InCombat || ctx.Dead || ctx.World == 0 || VisitingWorld)
        {
            error = "角色当前无法出发，请等待加载、脱战或当前操作完成";
            return false;
        }

        var targetWorldId = worldId != 0 ? worldId : ctx.World;
        if (targetWorldId != ctx.World)
        {
            var curWorld = _trains.GetCurrentWorld();
            var targetWorldInfo = MapHelpers.GetImportableWorlds(ctx.World)
                .FirstOrDefault(w => w.WorldID == targetWorldId);
            var targetWorldName = targetWorldInfo?.WorldName ?? label;
            var targetDcName = targetWorldInfo?.DataCenterName ?? "";
            if (!SpotArrivalState.TryCheckSameDataCenterForSpot(curWorld.WorldName, curWorld.DataCenterName, targetWorldName, targetDcName, out error))
                return false;
        }
        var needTeleport = true;

        if (ctx.World == targetWorldId && ctx.Territory == territoryId && ctx.Map == mapId)
        {
            // Already on the target server and zone: skip crystal teleport if player is already closer than (or near) the nearest crystal.
            var crystals = AvailableCrystals(territoryId);
            var scale = _hunts.GetMapZoneScale(territoryId);
            if (scale > 0 && NavigationRules.IsFinite(ctx.Position))
            {
                var player2D = MapHelpers.ConvertToMapCoordinate(ctx.Position, scale);
                var playerDist = Vector2.Distance(player2D, position);
                var bestCrystalDist = float.MaxValue;
                foreach (var c in crystals)
                {
                    if (c.Position is { } cp)
                    {
                        var d = Vector2.Distance(cp, position);
                        if (d < bestCrystalDist) bestCrystalDist = d;
                    }
                }
                if (bestCrystalDist == float.MaxValue || playerDist <= bestCrystalDist + 2.0f)
                    needTeleport = false;
            }
            else
            {
                needTeleport = false;
            }
        }

        if (needTeleport)
        {
            if (!TryTeleportToSpot(targetWorldId, territoryId, mapId, position, label, out error))
                return false;
        }
        else if (_navigation.OwnsMovement)
        {
            _navigation.Stop();
        }

        _spotArrival.Begin(targetWorldId, territoryId, mapId, position, label, needTeleport, Environment.TickCount64);
        return true;
    }

    private unsafe void TickSpotArrival(PatrolContext context, long now)
    {
        var input = new SpotArrivalContext(
            LoggedIn: context.LoggedIn,
            AreaReady: AreaReady,
            VisitingWorld: VisitingWorld,
            InCombat: context.InCombat,
            Dead: context.Dead,
            Casting: _condition[ConditionFlag.Casting],
            InFlight: _condition[ConditionFlag.InFlight],
            Mounted: _condition[ConditionFlag.Mounted],
            CurrentWorld: context.World,
            CurrentTerritory: context.Territory,
            CurrentMap: context.Map,
            PlayerPosition: context.Position,
            CrystalTravelBusy: _crystalTravel.Busy,
            CrystalTravelStatus: _crystalTravel.Status,
            NavOwnsMovement: _navigation.OwnsMovement,
            NavInterrupted: _navigation.Interrupted,
            NavMessage: _navigation.LastMessage);

        var cmd = _spotArrival.Step(input, now);
        switch (cmd)
        {
            case SpotArrivalCommand.ResolveAndMove:
            {
                if (!_navigation.TryResolvePatrolPointWithFallback(_spotArrival.TargetMapId, _spotArrival.TargetMapCoord,
                        preferFlight: false, out var floorPos, out var resolveErr))
                {
                    // Keep waiting while mesh loads; surface error only if non-mesh failure persists.
                    if (!resolveErr.Contains("网格尚未就绪"))
                        PluginLog.Log($"[点位前往] 地面解析重试中：{resolveErr}");
                    break;
                }
                var world = _trains.GetCurrentWorld();
                var targetMob = new HuntTrainMob(
                    _spotArrival.TargetLabel, 0, _spotArrival.TargetTerritoryId, _spotArrival.TargetMapId,
                    context.Instance, MapHelpers.GetMapName(_spotArrival.TargetTerritoryId),
                    _spotArrival.TargetMapCoord, DateTime.UtcNow, false,
                    world.WorldID, world.WorldName, world.DataCenterName, floorPos);
                if (_navigation.TryMoveToHunt(targetMob))
                    _spotArrival.NotifyMoveStarted(floorPos, now);
                else if (_navigation.LastMessage.Contains("安装并启用") || _navigation.LastMessage.Contains("暂停"))
                    _spotArrival.Cancel(_navigation.LastMessage);
                break;
            }
            case SpotArrivalCommand.RetryLowerFlight:
            {
                if (_spotArrival.ResolvedFloor is not { } floor) break;
                var world = _trains.GetCurrentWorld();
                var targetMob = new HuntTrainMob(
                    _spotArrival.TargetLabel, 0, _spotArrival.TargetTerritoryId, _spotArrival.TargetMapId,
                    context.Instance, MapHelpers.GetMapName(_spotArrival.TargetTerritoryId),
                    _spotArrival.TargetMapCoord, DateTime.UtcNow, false,
                    world.WorldID, world.WorldName, world.DataCenterName, floor);
                if (_navigation.TryMoveTo(targetMob, fly: true))
                    _spotArrival.NotifyLowerFlightRetried(now);
                break;
            }
            case SpotArrivalCommand.RequestDismount:
            {
                var actions = ActionManager.Instance();
                if (actions != null) actions->UseAction(ActionType.GeneralAction, 23);
                break;
            }
        }
    }

    private bool SendQueuedCrystal(uint crystal) => _aetherytes.Any(a => a.AetheryteId == crystal) &&
        (_lifestreamTravel.TeleportCrystal(crystal) ?? SendHuntCrystal(crystal));

    private unsafe bool SendHuntCrystal(uint crystal)
    {
        try
        {
            var telepo = Telepo.Instance();
            return telepo != null && _aetherytes.Any(a => a.AetheryteId == crystal) && telepo->Teleport(crystal, 0);
        }
        catch (Exception ex)
        {
            PluginLog.Warning(ex, "Hunt crystal teleport failed");
            return false;
        }
    }

    private float MapScale(PatrolRoute route) => _data.GetExcelSheet<Lumina.Excel.Sheets.Map>().GetRowOrDefault(route.MapId)?.SizeFactor ?? 0;
    private float TravelSpeed(PatrolOptions options) => options.Mount || _condition[ConditionFlag.Mounted]
        ? (options.Takeoff && Control.GetFlightAllowedStatus() == Control.FlightAllowedStatus.CanFly || _condition[ConditionFlag.InFlight] ? 20 : 9) : 6;

    public PatrolTeleport? PlanTeleport(PatrolRoute route, PatrolPoint point, PatrolOptions options) =>
        PatrolTravelPlanner.Select(Context, route, point, options, AvailableCrystals(route.TerritoryId), MapScale(route), TravelSpeed(options));

    public bool ResolvePoint(PatrolRoute route, PatrolPoint point, out Vector3 destination)
    {
        destination = point.Position ?? default;
        var preferFlight = _condition[ConditionFlag.InFlight] ||
            (Session.WantsFlight && _condition[ConditionFlag.Mounted] && Control.GetFlightAllowedStatus() == Control.FlightAllowedStatus.CanFly);
        if (!point.Position.HasValue && !_navigation.TryResolvePatrolPointWithFallback(route.MapId, point.MapPosition, preferFlight, out destination, out _)) return false;
        if (preferFlight)
            destination = _navigation.CoverageNavigationReady
                ? _navigation.LiftFlightPoint(destination, PatrolTravelPlanner.FlightClearance(route.TerritoryId))
                : PatrolTravelPlanner.FlightTarget(route.TerritoryId, destination, true);
        return true;
    }

    public IReadOnlyList<PatrolDetection> KnownDetections(bool rankA, bool rankB)
    {
        var c = Context;
        return _trains.GetTrainRecords(c.World)
            .Where(m => PatrolTravelPlanner.RecordedLivingHunt(m, c.World, c.Territory, c.Map, c.Instance) && _hunts.IsHunt(m.MobID))
            .Where(m => rankA && _hunts.GetHuntRank(m.MobID) == HuntRank.A || rankB && _hunts.GetHuntRank(m.MobID) == HuntRank.B)
            .Select(m => new PatrolDetection(m.MobID, _hunts.GetHuntRank(m.MobID) == HuntRank.A, m.WorldPosition)).ToList();
    }

    public IReadOnlyList<PatrolDetection> RecordedDetections(uint worldId, PatrolRoute route, uint? instance, bool rankA, bool rankB) =>
        _trains.GetTrainRecords(worldId)
            .Where(m => PatrolTravelPlanner.RecordedLivingHunt(m, worldId, route.TerritoryId, route.MapId, instance) && _hunts.IsHunt(m.MobID))
            .Where(m => rankA && _hunts.GetHuntRank(m.MobID) == HuntRank.A || rankB && _hunts.GetHuntRank(m.MobID) == HuntRank.B)
            .Select(m => new PatrolDetection(m.MobID, _hunts.GetHuntRank(m.MobID) == HuntRank.A, m.WorldPosition)).ToList();

    // Quick verification follows the A train, independently of the finder's saved filters.
    internal void StartRecordedPatrol()
    {
        if (_disposed || Session.Active) return;
        if (CrystalTravelPending) { Session.Stop(CrystalTravelStatus); return; }
        var worlds = _trains.GetWorlds().Where(w => w.WorldID != 0 && !HuntWorldCatalog.IsUnopened(w.WorldName))
            .ToDictionary(w => w.WorldID);
        var order = new List<uint>(_config.HuntTrainWorldTabOrder ?? new());
        WorldTabOrder.Synchronize(order, worlds.Keys);
        var fillRoutes = GetMaps(PatrolRouteMode.DRCoverage) is { Count: > 0 } drMaps ? drMaps : Maps;
        Session.Start(fillRoutes, new PatrolOptions
        {
            RouteMode = PatrolRouteMode.RecordedPatrol,
            Worlds = order.Select(id => worlds[id]).ToList(),
            ExpansionFilter = -1,
            SmartTeleport = _config.HuntFinderSmartTeleport,
            TeleportSeconds = _config.HuntFinderTeleportSeconds,
            WaitMs = 5000
        }, Environment.TickCount64);
    }

    public IReadOnlyList<PatrolRecordedTarget> RecordedPatrolTargets(uint worldId, int expansionFilter)
    {
        if (worldId == 0) return Array.Empty<PatrolRecordedTarget>();
        var targets = new List<PatrolRecordedTarget>();
        foreach (var mob in _trains.GetTrainRecords(worldId))
        {
            if (mob.Dead || mob.TerritoryID == 0 || mob.MapID == 0 || !_hunts.IsHunt(mob.MobID) || _hunts.GetHuntRank(mob.MobID) != HuntRank.A)
                continue;
            var expansion = _mapsByTerritory.TryGetValue(mob.TerritoryID, out var route) ? route.Expansion : 0;
            if (expansionFilter >= 0 && expansion != expansionFilter) continue;
            var mapName = route?.Name ?? (!string.IsNullOrWhiteSpace(mob.MapName) ? mob.MapName : MapHelpers.GetMapName(mob.TerritoryID));
            targets.Add(new PatrolRecordedTarget(
                mob.WorldID, mob.TerritoryID, mob.MapID, mob.Instance,
                mob.MobID, mob.Name, mapName, expansion, mob.Position, mob.WorldPosition));
        }
        return targets;
    }

    public void GetRecordedPatrolCounts(IReadOnlyList<uint> worldIds, int expansionFilter,
        out int worldHits, out int mapCount, out int targetCount, IReadOnlySet<uint>? territories = null)
    {
        worldHits = 0; mapCount = 0; targetCount = 0;
        if (worldIds.Count == 0) return;
        var filterMaps = territories is { Count: > 0 };
        HashSet<uint>? worldMaps = null;
        for (var i = 0; i < worldIds.Count; i++)
        {
            var worldId = worldIds[i];
            if (worldId == 0) continue;
            var duplicate = false;
            for (var prev = 0; prev < i; prev++)
                if (worldIds[prev] == worldId) { duplicate = true; break; }
            if (duplicate) continue;
            var records = _trains.GetTrainRecords(worldId);
            if (records.Count == 0) continue;
            worldMaps?.Clear();
            var hitsInWorld = 0;
            for (var j = 0; j < records.Count; j++)
            {
                var mob = records[j];
                if (mob.Dead || mob.TerritoryID == 0 || mob.MapID == 0 || !_hunts.IsHunt(mob.MobID) || _hunts.GetHuntRank(mob.MobID) != HuntRank.A)
                    continue;
                var expansion = _mapsByTerritory.TryGetValue(mob.TerritoryID, out var route) ? route.Expansion : 0;
                if (expansionFilter >= 0 && expansion != expansionFilter) continue;
                if (filterMaps && !territories!.Contains(mob.TerritoryID)) continue;
                hitsInWorld++;
                (worldMaps ??= new HashSet<uint>()).Add(mob.TerritoryID);
            }
            if (hitsInWorld == 0) continue;
            worldHits++;
            targetCount += hitsInWorld;
            mapCount += worldMaps!.Count;
        }
    }

    public bool MarkRecordedTargetDead(PatrolRecordedTarget target) =>
        _trains.MarkPatrolMissingDead(target.WorldId, target.MobId, target.TerritoryId, target.MapId, target.Instance) != null;

    public bool ConfirmRecordedTargetAlive(PatrolRecordedTarget target, Vector3? livePosition) =>
        _trains.ConfirmPatrolAlive(target.WorldId, target.MobId, target.TerritoryId, target.MapId, target.Instance);

    public bool Teleport(PatrolRoute route, out string error) => Teleport(route,
        PlanTeleport(route, route.Points[0], new PatrolOptions()), out error);

    public unsafe bool Teleport(PatrolRoute route, PatrolTeleport? plan, out string error)
    {
        error = string.Empty;
        if (!Context.Ready || Context.InCombat || Context.Dead) { error = "角色暂时无法传送"; return false; }
        if (plan == null || _coverageRange.Active && !DRScanRules.CrystalAllowed(plan.Crystal.Id) ||
            !AvailableCrystals(route.TerritoryId).Any(c => c.Id == plan.Crystal.Id))
        { error = $"{route.Name} 没有已解锁的可用水晶，请手动进入该地图后开始"; return false; }
        // Standard game teleport to an unlocked crystal. No arbitrary-coordinate teleport exists here.
        if (Telepo.Instance() == null || !Telepo.Instance()->Teleport(plan.Crystal.Id, 0))
        { error = "水晶传送未成功，可能正在移动或不可传送"; return false; }
        return true;
    }

    public unsafe bool PrepareMount(bool mount, bool takeoff, out string message)
    {
        var c = Context;
        var world = _trains.GetCurrentWorld();
        var probe = new HuntTrainMob("找怪扫描点", 0, c.Territory, c.Map, c.Instance, "", Vector2.Zero,
            DateTime.UtcNow, false, world.WorldID, world.WorldName, world.DataCenterName, c.Position);
        // Always check live mesh state after transitions so cached readiness from a previous zone cannot trigger a false failure.
        var navigationReason = _navigation.GetDisabledReason(probe, refresh: true);
        if (navigationReason.Length > 0) { message = $"等待导航就绪：{navigationReason}"; return false; }
        message = "等待坐骑准备";
        if (!mount) { _takeoffStarted = 0; return true; }
        if (_condition[ConditionFlag.Mounted])
        {
            // DR mounts, verifies flight access and lets Path.MoveTo(fly: true)
            // take off. No additional HHT jump, altitude or takeoff delay.
            if (_coverageRange.Active) return CoverageMountError.Length == 0;
            if (!takeoff || _condition[ConditionFlag.InFlight]) { _takeoffStarted = 0; return true; }
            if (Control.GetFlightAllowedStatus() != Control.FlightAllowedStatus.CanFly)
            {
                _takeoffStarted = 0;
                if (_coverageRange.Active) { message = "DR 覆盖模式需要当前地图已解锁飞行，请解锁后重试"; return false; }
                return true;
            }
            var now = Environment.TickCount64;
            if (_takeoffStarted == 0) _takeoffStarted = now;
            // After a brief double-jump attempt (~2.4s), hand off to vnavmesh with fly:true so low eaves or jump timing never trap the player hopping in place.
            if (now - _takeoffStarted >= 2400)
            {
                _takeoffStarted = 0;
                return true;
            }
            message = "正在起飞";
            if (now >= _nextAction)
            {
                _nextAction = now + 350;
                if (ActionManager.Instance() != null) ActionManager.Instance()->UseAction(ActionType.GeneralAction, 2);
            }
            return false;
        }
        _takeoffStarted = 0;
        if (!_condition[ConditionFlag.Casting] && Environment.TickCount64 >= _nextAction)
        { _nextAction = Environment.TickCount64 + (_coverageRange.Active ? 1000 : 1500); if (ActionManager.Instance() != null) ActionManager.Instance()->UseAction(ActionType.GeneralAction, 9); }
        return false;
    }

    public bool Move(PatrolRoute route, PatrolPoint point, out Vector3 destination, out string error)
    {
        destination = point.Position ?? default; error = string.Empty;
        var canFly = _condition[ConditionFlag.InFlight] ||
            (Session.WantsFlight && _condition[ConditionFlag.Mounted] && Control.GetFlightAllowedStatus() == Control.FlightAllowedStatus.CanFly);
        if (!point.Position.HasValue && !_navigation.TryResolvePatrolPointWithFallback(route.MapId, point.MapPosition, canFly, out destination, out error)) return false;
        if (!point.IsObservationPoint && canFly)
            destination = _navigation.CoverageNavigationReady
                ? _navigation.LiftFlightPoint(destination, PatrolTravelPlanner.FlightClearance(route.TerritoryId))
                : PatrolTravelPlanner.FlightTarget(route.TerritoryId, destination, true);
        var world = _trains.GetCurrentWorld();
        var target = new HuntTrainMob("找怪扫描点", 0, route.TerritoryId, route.MapId, Context.Instance, route.Name,
            point.MapPosition, DateTime.UtcNow, false, world.WorldID, world.WorldName, world.DataCenterName, destination);
        if (_navigation.TryMoveTo(target, fly: canFly)) return true;
        error = _navigation.LastMessage;
        return false;
    }

    public void StopNavigation() => _navigation.Stop();

    public void SetPatrolRecording(bool enabled)
    {
        if (!enabled) _trains.RecordTrain = false;
        else _trains.StartFinderRecording((world, mob, territory) =>
            Session.AcceptsRecording(world, territory, _hunts.GetARankVersion(mob).HasValue));
    }
    void IPatrolHost.SuppressRecordingForVerification(bool active)
    {
        _trains.RecordingSuppressed = active;
        _deaths.Reset();
    }
    bool IPatrolHost.PatrolRecording => _trains.RecordTrain;
    internal Action<uint, IReadOnlyList<PatrolRoute>>? PreloadSonarA { get; set; }

    void IPatrolHost.PreloadSonarA(uint worldId, IReadOnlyList<PatrolRoute> routes)
    {
        if (_disposed || !_trains.CanRecord || PreloadSonarA == null) return;
        try
        {
            if (_trains.CurrentWorldId == worldId) PreloadSonarA(worldId, routes);
        }
        catch (Exception ex)
        {
            // Sonar is optional. A missing or incompatible provider must not cancel a live patrol.
            PluginLog.Warning(ex, "Could not preload Sonar A ranks for world {World}", worldId);
        }
    }

    public IReadOnlyList<PatrolDetection> Scan(bool rankA, bool rankB)
    {
        var result = new List<PatrolDetection>();
        var c = Context;
        foreach (var npc in _objects.OfType<IBattleNpc>())
        {
            if (npc.CurrentHp == 0 || !_hunts.IsHunt(npc.NameId)) continue;
            var rank = _hunts.GetHuntRank(npc.NameId);
            if (!(rankA && rank == HuntRank.A) && !(rankB && rank == HuntRank.B)) continue;
            if (_trains.CanRecord)
                _trains.RecordScannedLivingMob(npc, c.Territory, c.Map, c.Instance, MapHelpers.GetMapName(c.Territory), _hunts.GetMapZoneScale(c.Territory));
            result.Add(new PatrolDetection(npc.NameId, rank == HuntRank.A, npc.Position));
        }
        return result;
    }

    public IReadOnlyList<PatrolDetection> ScanCorpses(bool rankA)
    {
        if (!rankA) return Array.Empty<PatrolDetection>();
        var result = new List<PatrolDetection>();
        foreach (var npc in _objects.OfType<IBattleNpc>())
        {
            if (npc.CurrentHp != 0 || npc.MaxHp == 0 || !_hunts.IsHunt(npc.NameId) || _hunts.GetHuntRank(npc.NameId) != HuntRank.A) continue;
            result.Add(new PatrolDetection(npc.NameId, true, npc.Position));
        }
        return result;
    }

    public void Dispose()
    {
        _disposed = true;
        PreloadSonarA = null;
        _framework.Update -= ObserveCurrentInstance;
        _preview = null;
        Session.Stop("插件已卸载");
        CancelSpotTravel("插件已卸载");
        _crystalTravel.Cancel("插件已卸载");
        EndCoverage();
        _gameConfig.SystemChanged -= OnSystemConfigChanged;
        _trains.ManualDeadStateChanged -= _deaths.ManualChange;
        if (_sTrains != null) _sTrains.ManualDeadStateChanged -= _sDeaths.ManualChange;
        _trains.WorldDeleted -= OnWorldDeleted;
    }
}
