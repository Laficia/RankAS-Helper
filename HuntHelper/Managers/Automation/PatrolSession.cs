using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using HuntHelper.Managers.Hunts.Models;

namespace HuntHelper.Managers.Automation;

public enum PatrolState
{
    Stopped, PreparingWorld, ChangingWorld, PreparingMap, Teleporting,
    PreparingMove, Moving, Scanning, PausedCombat, PausedManual, Completed
}

// A UI-thread state machine. Only normal crystal teleports and owned vnavmesh movement.
public sealed class PatrolSession
{
    private const float RecordedPatrolArrivalHorizontal = 30f;
    private const float RecordedPatrolStoppedHorizontal = 40f;
    private const float RecordedPatrolVerifyHorizontal = 45f;
    private const float RecordedPatrolArrivalVertical = 45f;
    private const float RecordedPatrolVerifyVertical = 55f;

    private const int MaxTeleportRetries = 3;
    private const long TeleportRetryIntervalMs = 6000;

    private readonly IPatrolHost _host;
    private List<PatrolRoute> _allRoutes = new();
    private PatrolRoute[] _sonarRoutes = Array.Empty<PatrolRoute>();
    private uint _sonarWorld;
    private List<PatrolRoute> _routes = new();
    private readonly Dictionary<uint, PatrolRecordedTarget[]> _recordedPlan = new();
    private readonly Dictionary<uint, PatrolRoute> _fillRoutesByTerritory = new();
    private bool _inRecordedFill;
    private int _recordedFillBaseCount;
    private List<List<PatrolRecordedTarget>> _patrolTargetsByRoute = new();
    private PatrolOptions _options = new();
    private readonly HashSet<uint> _foundA = new(), _foundB = new();
    private readonly HashSet<int> _visited = new();
    private readonly Dictionary<(uint, bool), PatrolDetection> _detections = new();
    private readonly HashSet<uint> _completedTerritoriesThisWorld = new();
    private uint _world, _instance;
    private int _route;
    private long _deadline, _scanUntil, _lastTeleportAt, _teleportIssuedAt;
    private long? _teleportStableSince;
    private bool _ownsNavigation, _travelConsidered, _forceClose, _extendedStop;
    private bool _sameMapTeleport, _teleportBusySeen;
    private PatrolTeleport? _teleportPlan;
    private Vector3 _target, _patrolAnchor, _teleportOrigin, _teleportStablePos;
    private uint _teleportOriginTerritory;
    private int _teleportRetries, _teleportStartFailures, _skippedPoints;
    private long _nextTeleportStartRetryAt;
    private List<HuntTrainWorld> _worlds = new();
    private int _worldIndex;
    private bool _ownsWorldTravel, _worldTravelBusySeen;
    private bool _ownsCoverageRange;
    private bool _worldReviewed;
    private PatrolState _resumeState;
    private bool _resumeCoverage;
    private DRCoveragePatrol? _coverage;
    private long? _worldTravelIdleSince;

    public HuntTrainWorld? TargetWorld => _worlds.Count > _worldIndex ? _worlds[_worldIndex] : null;
    public int WorldProgress => _worlds.Count == 0 ? 0 : _worldIndex + 1;
    public int WorldCount => _worlds.Count;
    private PatrolState _state;
    public PatrolState State
    {
        get => _state;
        private set
        {
            var wasActive = Active;
            _state = value;
            if (wasActive == Active) return;
            _host.SetPatrolRecording(Active);
        }
    }
    public string Message { get; private set; } = "未开始找怪";
    public bool Active => State is not (PatrolState.Stopped or PatrolState.Completed);
    public bool Paused => State == PatrolState.PausedManual;
    public bool IsReviewPass => _worldReviewed;
    internal bool WantsFlight => _options.Mount && _options.Takeoff;
    public int PointIndex { get; private set; }
    public int CompletedPoints => _coverage?.CoveredCount ?? _visited.Count;
    public PatrolRouteMode RouteMode => _options.RouteMode;
    public PatrolRoute? CurrentRoute => _route < _routes.Count ? _routes[_route] : null;
    public int FoundA => _foundA.Count;
    public int FoundB => _foundB.Count;
    public int PatrolTotal { get; private set; }
    public int PatrolChecked { get; private set; }
    public int PatrolAlive { get; private set; }
    public int PatrolMarkedDead { get; private set; }
    public int PatrolFilled { get; private set; }
    public float ObservedARange { get; private set; }
    public float ApproachRadius => _options.RouteMode == PatrolRouteMode.DRCoverage ? DRCoveragePlanner.PlanningRadius : _options.AdaptiveDetection && !_forceClose
        ? Math.Max(_options.Radius, Math.Min(150, ObservedARange * .7f - 10)) : _options.Radius;

    public PatrolSession(IPatrolHost host) => _host = host;

    public DRPatrolPreview? GetDRPreview(PatrolContext context)
    {
        if (!Active || _options.RouteMode != PatrolRouteMode.DRCoverage || _coverage == null ||
            State is PatrolState.Teleporting or PatrolState.PreparingWorld or PatrolState.ChangingWorld or PatrolState.PreparingMap or PatrolState.PausedCombat or PatrolState.PausedManual ||
            !context.LoggedIn || !context.Ready || context.World == 0 || context.World != _world ||
            CurrentRoute is not { } route || context.Territory != route.TerritoryId || context.Map != route.MapId ||
            context.Instance != _instance || !Utilities.NavigationRules.IsFinite(context.Position))
            return null;

        return new DRPatrolPreview
        {
            World = _world, Territory = route.TerritoryId, Map = route.MapId, Instance = _instance,
            MapName = route.Name, Status = Message, State = State, Player = context.Position,
            Target = _coverage.Target, SpawnTarget = _coverage.SpawnTarget,
            Points = _coverage.GetPreviewPoints(), FoundA = _foundA.Count,
            Monsters = _detections.Values.Where(d => d.IsA && d.Position is { } point && Utilities.NavigationRules.IsFinite(point))
                .Select(d => d.Position!.Value).Distinct().ToArray(),
        };
    }

    // Background scans also see hunts on maps passed through on the way to the target.
    internal bool AcceptsRecording(uint worldId, uint territoryId, bool isA)
    {
        if (!Active || State == PatrolState.ChangingWorld ||
            worldId == 0 || worldId != (TargetWorld?.WorldID ?? _world)) return false;
        if (RouteMode == PatrolRouteMode.RecordedPatrol)
            return isA && _routes.Any(r => r.TerritoryId == territoryId);
        if (isA) return worldId == _sonarWorld && _sonarRoutes.Any(r => r.TerritoryId == territoryId);
        return _options.RankB && _allRoutes.Any(r => r.TerritoryId == territoryId && r.Points.Any(p => p.ForB));
    }

    // Only admit live Sonar A records for the same visit as the preload. The UI may
    // have selected routes across multiple expansions, so match each route's version.
    internal bool AcceptsSonarA(uint worldId, uint territoryId, uint mapId, int expansion)
    {
        if (!Active || !_host.PatrolRecording || State == PatrolState.ChangingWorld ||
            worldId == 0 || worldId != _sonarWorld || worldId != (TargetWorld?.WorldID ?? _world)) return false;
        var context = _host.Context;
        return context.LoggedIn && context.Ready && !context.Dead && context.World == worldId &&
            _sonarRoutes.Any(r => r.TerritoryId == territoryId && r.MapId == mapId && r.Expansion == expansion);
    }

    private void PreloadCurrentWorld(PatrolContext context)
    {
        // Never preload a remote server from its tab or the transient world ID
        // seen during travel. Reviews reuse the same world visit.
        if (_sonarRoutes.Length == 0 || !context.LoggedIn || !context.Ready || context.Dead ||
            context.World == 0 || context.World == _sonarWorld ||
            context.World != (TargetWorld?.WorldID ?? _world)) return;
        _sonarWorld = context.World;
        if (_host.PatrolRecording) _host.PreloadSonarA(_sonarWorld, _sonarRoutes);
    }

    public bool Start(IEnumerable<PatrolRoute> routes, PatrolOptions options, long now)
    {
        if (Active) return false;
        var context = _host.Context;
        if (!Enum.IsDefined(options.RouteMode)) { Message = "请选择有效的寻路模式"; return false; }

        var worlds = options.Worlds.DistinctBy(w => w.WorldID).ToList();
        if (worlds.Count > 80 || worlds.Any(w => w.WorldID == 0 || string.IsNullOrWhiteSpace(w.WorldName)))
        { Message = "请选择有效服务器"; return false; }
        _recordedPlan.Clear();
        var territoryFilter = options.TerritoryFilter is { Count: > 0 } filter ? new HashSet<uint>(filter) : null;
        if (options.RouteMode == PatrolRouteMode.RecordedPatrol)
        {
            // Freeze the list before any travel, even for servers visited much later.
            // Empty servers do not need a travel provider or a world visit.
            foreach (var worldId in worlds.Select(w => w.WorldID).DefaultIfEmpty(context.World))
            {
                if (worldId == 0) continue;
                var targets = _host.RecordedPatrolTargets(worldId, options.ExpansionFilter)
                    .Where(t => t.WorldId == worldId && t.TerritoryId != 0 && t.MapId != 0 && t.MobId != 0 &&
                        (options.ExpansionFilter < 0 || t.Expansion == options.ExpansionFilter) &&
                        (territoryFilter == null || territoryFilter.Contains(t.TerritoryId)))
                    .DistinctBy(t => (t.TerritoryId, t.MapId, t.Instance, t.MobId))
                    .ToArray();
                if (targets.Length != 0) _recordedPlan.Add(worldId, targets);
            }
            worlds.RemoveAll(w => !_recordedPlan.ContainsKey(w.WorldID));
        }
        if (worlds.Any(w => w.WorldID != context.World))
        {
            if (_host.WorldTravelError.Length != 0) { Message = _host.WorldTravelError; return false; }
            if (_host.WorldTravelBusy) { Message = "正在跨服，请先等待其完成"; return false; }
            foreach (var world in worlds.Where(w => w.WorldID != context.World))
            { var reason = _host.WorldVisitProblem(world); if (reason.Length != 0) { Message = reason; return false; } }
        }

        if (!context.LoggedIn || !context.Ready || context.World == 0 || context.Dead ||
            context.InCombat && options.RouteMode != PatrolRouteMode.DRCoverage || _host.Navigating)
        { Message = "请等待角色就绪、脱战并停止已有移动"; return false; }

        if (options.RouteMode == PatrolRouteMode.RecordedPatrol)
            return StartRecordedPatrol(options, worlds, context, routes, now);

        var copy = routes.Where(r => r.Points.Any(p => options.RankA && p.ForA || options.RankB && p.ForB)).ToList();
        if (copy.Count == 0 || !PatrolRouteRules.Valid(copy) || (!options.RankA && !options.RankB))
        { Message = "请等待角色就绪、选择地图和 A/B 等级，并停止已有移动"; return false; }
        if (options.RouteMode == PatrolRouteMode.DRCoverage &&
            (!options.RankA || options.RankB || !options.Mount || !options.Takeoff ||
             copy.Any(r => r.Points.Any(p => !p.Position.HasValue))))
        { Message = "DR 覆盖扫描仅支持 A 怪、三维预设点和自动飞行，请检查点位及设置"; return false; }

        _allRoutes = copy.Select(r => new PatrolRoute
        {
            TerritoryId = r.TerritoryId, MapId = r.MapId,
            Expansion = r.Expansion, Name = r.Name,
            Points = r.Points.Where(p => options.RankA && p.ForA || options.RankB && p.ForB)
                .Select(p => new PatrolPoint { Position = p.Position, MapPosition = p.MapPosition, ForA = p.ForA, ForB = p.ForB }).ToList()
        }).ToList();
        _routes = _allRoutes.ToList();
        _patrolTargetsByRoute = new();
        _options = new()
        {
            RouteMode = options.RouteMode, RankA = options.RankA, RankB = options.RankB, Mount = options.Mount, Takeoff = options.Takeoff,
            SmartTeleport = options.SmartTeleport, AdaptiveDetection = options.AdaptiveDetection,
            UseRecordedHunts = options.UseRecordedHunts, RecheckMissingOnce = options.RecheckMissingOnce,
            ExpansionFilter = options.ExpansionFilter, TeleportSeconds = options.TeleportSeconds,
            Radius = Math.Clamp(options.Radius, 10, 150), WaitMs = Math.Clamp(options.WaitMs, 1000, 30000)
        };
        if (_options.RouteMode == PatrolRouteMode.DRCoverage)
        {
            _options.SmartTeleport = true; _options.TeleportSeconds = 10;
            if (!_host.BeginCoverage(out var rangeError)) { Message = rangeError; return false; }
            _ownsCoverageRange = true;
        }
        _world = context.World; _route = 0; PointIndex = 0; _ownsNavigation = false; _lastTeleportAt = now - 60000;
        _worlds = worlds; _worldIndex = 0; _ownsWorldTravel = false; _worldTravelBusySeen = false;
        _worldReviewed = false; _completedTerritoriesThisWorld.Clear();
        _resumeCoverage = false; _resumeState = PatrolState.Stopped;
        PatrolTotal = PatrolChecked = PatrolAlive = PatrolMarkedDead = 0;
        ResetMap();
        _sonarWorld = 0;
        _sonarRoutes = _options.RankA
            ? _allRoutes.Where(r => r.Points.Any(p => p.ForA)).ToArray() : Array.Empty<PatrolRoute>();
        State = worlds.Count == 0 ? PatrolState.PreparingMap : PatrolState.PreparingWorld; _deadline = now + 120000;
        Message = "准备开始找怪，自动跳过已收录齐全的地图";
        PreloadCurrentWorld(context);
        return true;
    }

    private bool StartRecordedPatrol(PatrolOptions options, List<HuntTrainWorld> worlds, PatrolContext context, IEnumerable<PatrolRoute> fillRoutes, long now)
    {
        var total = _recordedPlan.Values.Sum(targets => targets.Length);
        if (total == 0)
        {
            Message = "没有可巡逻的存活 A 怪记录";
            return false;
        }

        _options = new()
        {
            RouteMode = PatrolRouteMode.RecordedPatrol,
            RankA = true,
            RankB = false,
            Mount = options.Mount,
            Takeoff = options.Takeoff,
            SmartTeleport = options.SmartTeleport,
            AdaptiveDetection = false,
            UseRecordedHunts = false,
            RecheckMissingOnce = false,
            ExpansionFilter = options.ExpansionFilter,
            TerritoryFilter = options.TerritoryFilter is { Count: > 0 } tf ? new HashSet<uint>(tf) : null,
            TeleportSeconds = options.TeleportSeconds,
            Radius = RecordedPatrolArrivalHorizontal,
            WaitMs = Math.Clamp(options.WaitMs, 3000, 30000),
        };
        _fillRoutesByTerritory.Clear();
        if (fillRoutes != null)
        {
            foreach (var r in fillRoutes)
            {
                if (r == null || r.TerritoryId == 0 || r.Points.Count == 0 || !r.Points.Any(p => p.ForA)) continue;
                if (!_fillRoutesByTerritory.ContainsKey(r.TerritoryId))
                {
                    _fillRoutesByTerritory[r.TerritoryId] = new PatrolRoute
                    {
                        TerritoryId = r.TerritoryId,
                        MapId = r.MapId,
                        Name = r.Name,
                        Expansion = r.Expansion,
                        MapScale = r.MapScale,
                        Points = r.Points.Where(p => p.ForA).ToList(),
                    };
                }
            }
        }
        _allRoutes = new();
        _sonarRoutes = Array.Empty<PatrolRoute>();
        _sonarWorld = 0;
        _routes = new();
        _patrolTargetsByRoute = new();
        _world = context.World; _route = 0; PointIndex = 0; _ownsNavigation = false; _lastTeleportAt = now - 60000;
        _worlds = worlds; _worldIndex = 0; _ownsWorldTravel = false; _worldTravelBusySeen = false;
        _worldReviewed = false; _completedTerritoriesThisWorld.Clear();
        _resumeCoverage = false; _resumeState = PatrolState.Stopped;
        _inRecordedFill = false; _recordedFillBaseCount = 0;
        PatrolTotal = total; PatrolChecked = 0; PatrolAlive = 0; PatrolMarkedDead = 0; PatrolFilled = 0;
        ResetMap();
        if (worlds.Count == 0)
        {
            BuildRecordedPatrolRoutes(_world);
            State = PatrolState.PreparingMap;
        }
        else State = PatrolState.PreparingWorld;
        _deadline = now + 120000;
        Message = $"准备巡逻已记录点位（共 {PatrolTotal} 个存活 A 怪记录）";
        return true;
    }

    public void Stop(string reason = "已停止找怪")
    {
        if (RouteMode == PatrolRouteMode.RecordedPatrol && reason == "已停止找怪") reason = "已停止巡逻";
        State = PatrolState.Stopped;
        _coverage?.Stop(); _coverage = null;
        _inRecordedFill = false; _recordedFillBaseCount = 0;
        if (_options.RouteMode == PatrolRouteMode.RecordedPatrol) ReleaseCoverageRange();
        if (_ownsNavigation) _host.StopNavigation();
        if (_ownsWorldTravel)
        {
            var hint = _host.WorldTravelStopHint;
            _host.AbortWorldTravel();
            if (hint.Length != 0) reason += "；" + hint;
        }
        _ownsWorldTravel = false;
        _ownsNavigation = false;
        _resumeCoverage = false;
        _resumeState = PatrolState.Stopped;
        Message = reason;
        ReleaseCoverageRange();
    }

    public bool Pause(long now)
    {
        if (!Active || State == PatrolState.PausedManual) return false;
        if (State != PatrolState.PausedCombat)
            SuspendActiveMovement();
        State = PatrolState.PausedManual;
        _deadline = now + 120000;
        Message = RouteMode == PatrolRouteMode.RecordedPatrol
            ? "已暂停巡逻，点击「继续」从当前进度恢复"
            : "已暂停找怪，点击「继续」从当前进度恢复";
        return true;
    }

    public bool Resume(long now)
    {
        if (State != PatrolState.PausedManual) return false;
        var c = _host.Context;
        if (c.Dead || !c.LoggedIn) { Stop("角色状态无效，无法继续"); return false; }
        if (c.InCombat)
        {
            State = PatrolState.PausedCombat;
            _deadline = now + 120000;
            Message = "仍在战斗中，脱战后自动继续";
            return true;
        }
        var waitingWorld = _resumeState is PatrolState.PreparingWorld or PatrolState.ChangingWorld;
        if (!waitingWorld && c.World != 0 && c.World != _world)
        {
            if (_worlds.Count > _worldIndex)
            {
                _resumeCoverage = false;
                _coverage?.Stop(); _coverage = null;
                State = PatrolState.PreparingWorld;
                _deadline = now + 120000;
                Message = "区服变化，正在重新切回目标服务器继续";
                return true;
            }
            Stop("区服改变，已停止找怪");
            return false;
        }
        var sameRoute = CurrentRoute is { } route && c.Ready &&
            c.Territory == route.TerritoryId && c.Map == route.MapId && c.Instance == _instance;
        if (_resumeCoverage && _coverage != null)
        {
            if (sameRoute)
            {
                _coverage.ResumeFromCombat(c, now);
                State = _coverage.State;
                Message = "已恢复找怪 · " + _coverage.Message;
                _deadline = now + 180001;
                _resumeCoverage = false;
                return true;
            }
            _coverage.Stop(); _coverage = null; _resumeCoverage = false;
            State = PatrolState.PreparingMap;
            _deadline = now + 120000;
            Message = "已恢复找怪，重新返回目标地图继续";
            return true;
        }

        State = !waitingWorld && _resumeState is PatrolState.PreparingMove or PatrolState.Moving or PatrolState.Scanning && !sameRoute
            ? PatrolState.PreparingMap
            : _resumeState;
        _travelConsidered = false;
        _deadline = now + 120000;
        Message = RouteMode == PatrolRouteMode.RecordedPatrol ? "已恢复巡逻，继续执行" : "已恢复找怪，继续执行";
        return true;
    }

    internal void AdvanceCoveragePlanning()
    {
        if (State is not (PatrolState.PausedCombat or PatrolState.PausedManual) && _coverage is { IsPlanning: true } coverage)
            coverage.AdvancePlanning(_host.Context);
    }

    public void Tick(long now)
    {
        if (!Active) return;
        var c = _host.Context;
        if (State == PatrolState.PausedManual) { TickPausedManual(c, now); return; }
        if (State == PatrolState.PausedCombat) { TickPausedCombat(c, now); return; }
        var worldTransition = State == PatrolState.ChangingWorld && (!c.LoggedIn || !c.Ready || c.World == 0);
        if (!worldTransition && c.Dead) { Stop("角色死亡，已停止找怪"); return; }
        if (!worldTransition && c.InCombat) { PauseForCombat(c, now); return; }
        if (State is PatrolState.PreparingWorld or PatrolState.ChangingWorld) { TickWorld(c, now); return; }
        if (!c.LoggedIn || (c.World != 0 && c.World != _world)) { Stop("区服改变或退出登录，已停止找怪"); return; }
        if (now >= _deadline) { Stop("找怪步骤超时，请检查传送、坐骑或导航路线"); return; }

        if (_options.RouteMode == PatrolRouteMode.RecordedPatrol && _routes.Count == 0)
        {
            BuildRecordedPatrolRoutes(_world);
            if (_routes.Count == 0) { AdvanceWorldOrComplete(now, "当前服务器没有待巡逻的已记录 A 怪"); return; }
        }

        var route = CurrentRoute!;
        if (State == PatrolState.Moving && _options.RouteMode != PatrolRouteMode.DRCoverage && _coverage == null && _host.NavigationInterrupted)
        { Stop("vnavmesh 已中止移动，找怪已停止"); return; }
        if (_coverage != null)
        {
            if (c.Ready && (c.Territory != route.TerritoryId || c.Map != route.MapId || c.Instance != _instance))
            { Stop("地图或分线改变，已停止当前覆盖扫描"); return; }
            if (c.Ready && c.World != 0)
            {
                if (_options.UseRecordedHunts || _inRecordedFill)
                    Remember(_host.RecordedDetections(_world, route, c.Instance, true, false), c, false);
                if (Enough(route))
                {
                    if (_inRecordedFill) FinishRecordedFill(route, c, now, $"{route.Name} A 怪已补全");
                    else NextMap(now, $"{route.Name} 已收录齐 A 怪，跳过重复巡点", mapCompleted: true);
                    return;
                }
                Remember(_host.Scan(true, false), c, true);
                if (Enough(route))
                {
                    if (_inRecordedFill) FinishRecordedFill(route, c, now, $"{route.Name} 已补全缺失 A 怪，转往下一地图");
                    else NextMap(now, $"{route.Name} 已探测齐全，转往下一地图", mapCompleted: true);
                    return;
                }
            }
            _coverage.Tick(c with { Ready = c.Ready && c.World != 0 }, now);
            Message = _inRecordedFill ? $"补全 {route.Name}：{_coverage.Message}" : _coverage.Message;
            PointIndex = _coverage.Anchor;
            _deadline = now + 180001;
            if (_coverage.Failed)
            {
                if (_inRecordedFill) FinishRecordedFill(route, c, now, $"{route.Name} 补全跳过：{_coverage.Message}");
                else Stop(Message);
                return;
            }
            if (_coverage.Finished)
            {
                if (_inRecordedFill) FinishRecordedFill(route, c, now, $"{route.Name} 巡逻与补全完成");
                else NextMap(now, "DR 预设点覆盖完成，结果已按实际所在服务器保存", mapCompleted: Enough(route));
            }
            else State = _coverage.State;
            return;
        }
        if (State == PatrolState.Teleporting) _teleportBusySeen |= !c.Ready || c.World == 0 || _host.IsTeleportCasting;
        if (!c.Ready || c.World == 0)
        {
            // Loading/casting is not observation time. Require a fresh wait after recovery.
            if (RouteMode == PatrolRouteMode.RecordedPatrol && State == PatrolState.Scanning)
            {
                State = PatrolState.PreparingMove;
                _deadline = now + 120000;
            }
            return;
        }
        if (State is not (PatrolState.PreparingMap or PatrolState.Teleporting) &&
            (c.Territory != route.TerritoryId || c.Map != route.MapId || c.Instance != _instance))
        { Stop("地图或分线改变，已停止当前巡点"); return; }

        // Same-map teleport cannot finish merely because the old map ID is still visible.
        if (State == PatrolState.Teleporting)
        {
            if (c.Territory == route.TerritoryId && c.Map == route.MapId)
            {
                if (_sameMapTeleport)
                {
                    if (c.Instance != _instance) { Stop("水晶传送后分线改变，已停止，避免混用分线记录"); return; }
                    if (_teleportPlan?.WorldPosition is { } crystal)
                    {
                        var distance = Vector2.Distance(PatrolTravelPlanner.Horizontal(c.Position), crystal);
                        if (_teleportBusySeen)
                        {
                            if (distance <= 100) { State = PatrolState.PreparingMove; _deadline = now + 120000; return; }
                        }
                        else if (distance <= 30 && Vector2.Distance(PatrolTravelPlanner.Horizontal(_teleportOrigin), crystal) > 100)
                        {
                            // A fast same-map load can fall between 250ms ticks: confirm a distinct stable landing near the crystal.
                            if (!_teleportStableSince.HasValue || Vector3.DistanceSquared(_teleportStablePos, c.Position) > 1)
                            { _teleportStableSince = now; _teleportStablePos = c.Position; return; }
                            if (now - _teleportStableSince.Value >= 500)
                            { State = PatrolState.PreparingMove; _deadline = now + 120000; return; }
                            return;
                        }
                        else _teleportStableSince = null;
                    }
                    else if (_teleportBusySeen)
                    {
                        State = PatrolState.PreparingMove; _deadline = now + 120000;
                        return;
                    }
                }
                else
                {
                    if (_options.RouteMode != PatrolRouteMode.DRCoverage)
                    {
                        EnterMap(c, now);
                        return;
                    }
                    var nearArrival = _teleportPlan?.WorldPosition is not { } arrival ||
                        Vector2.Distance(PatrolTravelPlanner.Horizontal(c.Position), arrival) <= 100;
                    if (_teleportBusySeen && nearArrival)
                    {
                        EnterMap(c, now);
                        return;
                    }
                    if (!_teleportBusySeen && _teleportOriginTerritory != route.TerritoryId &&
                        (_teleportPlan?.WorldPosition is not { } knownCrystal ||
                         Vector2.Distance(PatrolTravelPlanner.Horizontal(c.Position), knownCrystal) <= 30))
                    {
                        if (!_teleportStableSince.HasValue || Vector3.DistanceSquared(_teleportStablePos, c.Position) > 1)
                        { _teleportStableSince = now; _teleportStablePos = c.Position; return; }
                        if (now - _teleportStableSince.Value >= 500)
                        { EnterMap(c, now); return; }
                        return;
                    }
                    _teleportStableSince = null;
                }
            }

            // If a teleport call was silently swallowed by brief movement inertia or animation lock,
            // auto-retry instead of stalling in Teleporting until the 120s deadline.
            if (!_teleportBusySeen && !_host.IsTeleportCasting && _host.ReadyToTeleport &&
                now - _teleportIssuedAt >= TeleportRetryIntervalMs)
            {
                if (_teleportRetries < MaxTeleportRetries)
                {
                    _teleportRetries++;
                    _teleportIssuedAt = now;
                    if (_host.Teleport(route, _teleportPlan, out _))
                    {
                        _lastTeleportAt = now;
                        Message = $"{ReviewPrefix()}未检测到传送读条，自动重试（{_teleportRetries}/{MaxTeleportRetries}）：{_teleportPlan?.Crystal.Name ?? route.Name}";
                    }
                    return;
                }
                if (_sameMapTeleport)
                {
                    State = PatrolState.PreparingMove;
                    _travelConsidered = true;
                    _deadline = now + 120000;
                    Message = $"{ReviewPrefix()}同图水晶传送未响应，改为直接飞往扫描点";
                    return;
                }
                Stop($"传送至 {route.Name} 多次未响应，请检查角色状态和水晶解锁");
            }
            return;
        }

        if (_options.RouteMode == PatrolRouteMode.RecordedPatrol)
        {
            TickRecordedPatrol(c, route, now);
            return;
        }

        while (State == PatrolState.PreparingMap)
        {
            var sameMap = c.Territory == route.TerritoryId && c.Map == route.MapId;
            if (!IsMapRecordedComplete(_world, route, sameMap ? c.Instance : null)) break;
            NextMap(now, $"{route.Name} 已收录齐 A 怪，跳过重复巡逻", mapCompleted: true);
            if (State != PatrolState.PreparingMap || CurrentRoute is not { } nextRoute) return;
            route = nextRoute;
        }

        if (c.Territory == route.TerritoryId && c.Map == route.MapId)
        {
            if (_options.UseRecordedHunts)
                Remember(_host.RecordedDetections(_world, route, c.Instance, _options.RankA, _options.RankB), c, false);
            if (Enough(route)) { NextMap(now, $"{route.Name} 已收录齐 A 怪，跳过重复巡点", mapCompleted: true); return; }
            Remember(_host.Scan(_options.RankA, _options.RankB), c, true);
            if (Enough(route)) { NextMap(now, $"{route.Name} 已探测齐全，转往下一地图", mapCompleted: true); return; }
        }

        switch (State)
        {
            case PatrolState.PreparingMap:
                ChoosePoint(route);
                if (c.Territory == route.TerritoryId && c.Map == route.MapId) EnterMap(c, now);
                else BeginTeleport(route, _host.PlanTeleport(route, route.Points[PointIndex], _options), false, now);
                break;
            case PatrolState.PreparingMove:
                if (!_travelConsidered)
                {
                    _travelConsidered = true;
                    if (_options.SmartTeleport && now - _lastTeleportAt >= 60000 &&
                        _host.PlanTeleport(route, route.Points[PointIndex], _options) is { } plan)
                    { BeginTeleport(route, plan, true, now); return; }
                }
                if (!_host.PrepareMount(_options.Mount, _options.Takeoff, out var prepare)) { Message = prepare; return; }
                if (_detections.Count != 0 && _host.ResolvePoint(route, route.Points[PointIndex], out var resolved) && PointConfirmed(resolved))
                { _target = resolved; BeginScan(route, c, now); return; }
                if (!_host.Move(route, route.Points[PointIndex], out _target, out var moveError))
                {
                    if (IsTransientNavigationError(moveError))
                    {
                        Message = $"{ReviewPrefix()}{route.Name}：等待导航就绪（{moveError}）";
                        return;
                    }
                    if (_options.RouteMode == PatrolRouteMode.Preset && IsUnresolvablePresetError(moveError) &&
                        _visited.Count + 1 < route.Points.Count)
                    {
                        var skippedIndex = PointIndex + 1;
                        _visited.Add(PointIndex);
                        _skippedPoints++;
                        if (_skippedPoints < route.Points.Count)
                        {
                            ChoosePoint(route);
                            _deadline = now + 120000;
                            Message = $"{ReviewPrefix()}{route.Name}：扫描点 {skippedIndex} 无法定位高度，已跳过并继续下一扫描点";
                            return;
                        }
                    }
                    Stop($"扫描点 {PointIndex + 1} 无法寻路：{moveError}"); return;
                }
                _ownsNavigation = true; State = PatrolState.Moving; _deadline = now + 180000;
                Message = $"{ReviewPrefix()}{route.Name}：前往扫描点 {PointIndex + 1}，已处理 {_visited.Count}/{route.Points.Count}";
                break;
            case PatrolState.Moving:
                if (_host.NavigationInterrupted) { Stop("vnavmesh 已中止移动，找怪已停止"); return; }
                if (PointConfirmed(_target) || Vector3.Distance(c.Position, _target) <= ApproachRadius)
                    BeginScan(route, c, now);
                else if (!_host.Navigating) Stop($"未到达扫描点：{_host.NavigationMessage}");
                break;
            case PatrolState.Scanning:
                if (now < _scanUntil) break;
                if (_extendedStop && !PointConfirmed(_target))
                {
                    // An empty object table at the learned distance does not prove absence.
                    _forceClose = true; State = PatrolState.PreparingMove; _deadline = now + 120000;
                    Message = "远距等待后仍未确认该点怪物，继续抵近补扫";
                    break;
                }
                _visited.Add(PointIndex);
                if (_visited.Count >= route.Points.Count) NextMap(now, mapCompleted: Enough(route));
                else { ChoosePoint(route); State = PatrolState.PreparingMove; _deadline = now + 120000; }
                break;
        }
    }

    private void SuspendActiveMovement()
    {
        if (State == PatrolState.ChangingWorld)
        {
            if (_ownsWorldTravel) { _host.AbortWorldTravel(); _ownsWorldTravel = false; }
            _resumeState = PatrolState.PreparingWorld;
            _resumeCoverage = false;
        }
        else if (State == PatrolState.PreparingWorld)
        {
            _resumeState = PatrolState.PreparingWorld;
            _resumeCoverage = false;
        }
        else if (_coverage != null)
        {
            _coverage.PauseForCombat();
            _resumeCoverage = true;
            _resumeState = PatrolState.PreparingMove;
        }
        else
        {
            if (_ownsNavigation) { _host.StopNavigation(); _ownsNavigation = false; }
            _resumeCoverage = false;
            _resumeState = State switch
            {
                PatrolState.Teleporting => _sameMapTeleport ? PatrolState.PreparingMove : PatrolState.PreparingMap,
                PatrolState.PreparingMap => PatrolState.PreparingMap,
                _ => PatrolState.PreparingMove,
            };
        }
    }

    private void PauseForCombat(PatrolContext c, long now)
    {
        SuspendActiveMovement();
        State = PatrolState.PausedCombat;
        _deadline = now + 120000;
        Message = "战斗中，已暂停找怪，脱战后自动继续";
    }

    private void TickPausedManual(PatrolContext c, long now)
    {
        if (c.Dead) { Stop("角色死亡，已停止找怪"); return; }
        if (!c.LoggedIn) { Stop("角色已退出登录，已停止找怪"); return; }
        _deadline = now + 120000;
    }

    private void TickPausedCombat(PatrolContext c, long now)
    {
        if (c.Dead) { Stop("角色死亡，已停止找怪"); return; }
        if (!c.LoggedIn) { Stop("角色已退出登录，已停止找怪"); return; }
        var waitingWorld = _resumeState is PatrolState.PreparingWorld or PatrolState.ChangingWorld;
        if (!waitingWorld && c.World != 0 && c.World != _world)
        { Stop("区服改变，已停止找怪"); return; }
        if ((_resumeCoverage || _resumeState is PatrolState.PreparingMove or PatrolState.Moving or PatrolState.Scanning) &&
            c.Ready && CurrentRoute is { } route &&
            (c.Territory != route.TerritoryId || c.Map != route.MapId || c.Instance != _instance))
        { Stop("战斗暂停期间地图或分线改变，已停止找怪"); return; }

        _deadline = now + 120000;
        if (c.InCombat) return;
        if (!c.Ready || c.World == 0) return;

        if (_resumeCoverage && _coverage != null)
        {
            _coverage.ResumeFromCombat(c, now);
            State = _coverage.State;
            Message = _coverage.Message;
            _deadline = now + 180001;
            _resumeCoverage = false;
            return;
        }

        State = _resumeState;
        _travelConsidered = false;
        _deadline = now + 120000;
        Message = "已脱战，继续执行找怪流程";
    }

    private void TickRecordedPatrol(PatrolContext c, PatrolRoute route, long now)
    {
        var targets = _patrolTargetsByRoute[_route];
        if (State == PatrolState.PreparingMap)
        {
            var current = _host.RecordedPatrolTargets(_world, _options.ExpansionFilter);
            for (var i = 0; i < targets.Count; i++)
                if (!current.Contains(targets[i])) _visited.Add(i);
            if (_visited.Count == targets.Count)
            {
                NextMap(now, $"{route.Name} 的记录已变化，跳过该图");
                return;
            }
            ChoosePoint(route);
            if (c.Territory == route.TerritoryId && c.Map == route.MapId) EnterMap(c, now);
            else BeginTeleport(route, _host.PlanTeleport(route, route.Points[PointIndex], _options), false, now);
            return;
        }

        if (c.Territory == route.TerritoryId && c.Map == route.MapId)
        {
            if (ScanRecordedPatrol(c, route, targets, now)) return;
        }

        switch (State)
        {
            case PatrolState.PreparingMove:
                if (!AdvanceValidRecordedPoint(c, route, targets, now)) return;
                var target = targets[PointIndex];
                if (TryGetRecordedAnchor(route, route.Points[PointIndex], target, out var anchor) &&
                    NearRecordedTarget(c.Position, anchor, RecordedPatrolArrivalHorizontal, RecordedPatrolArrivalVertical))
                {
                    _patrolAnchor = _target = anchor;
                    BeginRecordedPatrolScan(route, target, now);
                    return;
                }
                if (!_travelConsidered)
                {
                    _travelConsidered = true;
                    if (_options.SmartTeleport && now - _lastTeleportAt >= 60000 &&
                        _host.PlanTeleport(route, route.Points[PointIndex], _options) is { } plan)
                    { BeginTeleport(route, plan, true, now); return; }
                }
                if (!_host.PrepareMount(_options.Mount, _options.Takeoff, out var prepare)) { Message = prepare; return; }
                if (!_host.Move(route, route.Points[PointIndex], out _target, out var moveError))
                {
                    if (IsTransientNavigationError(moveError))
                    {
                        Message = $"巡逻 {route.Name}：等待导航就绪（{moveError}）";
                        return;
                    }
                    Stop($"巡逻点位（{target.MobName}）无法寻路：{moveError}"); return;
                }
                _patrolAnchor = target.WorldPosition is { } wp && Utilities.NavigationRules.IsFinite(wp) ? wp : _target;
                _ownsNavigation = true; State = PatrolState.Moving; _deadline = now + 180000;
                Message = $"巡逻 {route.Name}：前往 {target.MobName}（已核对 {PatrolChecked}/{PatrolTotal}）";
                break;
            case PatrolState.Moving:
                if (_host.NavigationInterrupted) { Stop("vnavmesh 已中止移动，巡逻已停止"); return; }
                var movingTarget = targets[PointIndex];
                if (NearRecordedTarget(c.Position, _patrolAnchor, RecordedPatrolArrivalHorizontal, RecordedPatrolArrivalVertical))
                    BeginRecordedPatrolScan(route, movingTarget, now);
                else if (!_host.Navigating)
                {
                    if (NearRecordedTarget(c.Position, _patrolAnchor, RecordedPatrolStoppedHorizontal, RecordedPatrolArrivalVertical))
                        BeginRecordedPatrolScan(route, movingTarget, now);
                    else Stop($"未到达巡逻点位（{movingTarget.MobName}）：{_host.NavigationMessage}");
                }
                break;
            case PatrolState.Scanning:
                var checking = targets[PointIndex];
                if (!NearRecordedTarget(c.Position, _patrolAnchor, RecordedPatrolVerifyHorizontal, RecordedPatrolVerifyVertical))
                {
                    State = PatrolState.PreparingMove;
                    _deadline = now + 120000;
                    Message = $"距离 {checking.MobName} 较远，重新接近核对";
                    return;
                }
                if (now < _scanUntil) break;
                _visited.Add(PointIndex);
                AdvanceAfterRecordedPoint(route, now, RecordPatrolResult(checking, alive: false));
                break;
        }
    }

    // A train can be edited or updated by Sonar while we travel. A move, deletion or
    // prior kill is not evidence about the replacement row and must not count as a hit.
    private string RecordPatrolResult(PatrolRecordedTarget target, bool alive, Vector3? livePosition = null)
    {
        var c = _host.Context;
        if (!Active || !c.LoggedIn || !c.Ready || c.InCombat || c.Dead || c.World != target.WorldId ||
            c.Territory != target.TerritoryId || c.Map != target.MapId || c.Instance != target.Instance ||
            !_host.RecordedPatrolTargets(_world, _options.ExpansionFilter).Contains(target) ||
            !(alive ? _host.ConfirmRecordedTargetAlive(target, livePosition) : _host.MarkRecordedTargetDead(target)))
            return $"{target.MobName} 的记录或状态已变化，已跳过";

        PatrolChecked++;
        if (alive)
        {
            PatrolAlive++;
            return $"{target.MapName}：已确认 {target.MobName} 存活";
        }
        PatrolMarkedDead++;
        return $"{target.MapName}：{target.MobName} 已标记死亡";
    }

    private bool ScanRecordedPatrol(PatrolContext c, PatrolRoute route, List<PatrolRecordedTarget> targets, long now)
    {
        var live = _host.Scan(true, false);
        var corpses = _host.ScanCorpses(true);
        if (!Active) return true;
        var currentResolved = false;
        string? resolvedMessage = null;

        for (var i = 0; i < targets.Count; i++)
        {
            if (_visited.Contains(i)) continue;
            var target = targets[i];
            if (target.Instance != c.Instance) continue;

            var aliveMatch = live.FirstOrDefault(d => d.IsA && d.Id == target.MobId);
            if (aliveMatch.Id == 0 && !corpses.Any(d => d.IsA && d.Id == target.MobId)) continue;
            var message = RecordPatrolResult(target, aliveMatch.Id != 0, aliveMatch.Position);
            _visited.Add(i);
            if (i == PointIndex) { currentResolved = true; resolvedMessage = message; }
        }

        if (!currentResolved) return false;
        if (_ownsNavigation) { _host.StopNavigation(); _ownsNavigation = false; }
        AdvanceAfterRecordedPoint(route, now, resolvedMessage);
        return true;
    }

    private bool AdvanceValidRecordedPoint(PatrolContext c, PatrolRoute route, List<PatrolRecordedTarget> targets, long now)
    {
        while (true)
        {
            if (_visited.Count >= targets.Count)
            {
                NextMap(now, $"{route.Name} 已记录点位巡逻完成");
                return false;
            }
            if (_visited.Contains(PointIndex)) ChoosePoint(route);
            var target = targets[PointIndex];
            if (target.Instance != c.Instance ||
                !_travelConsidered && !_host.RecordedPatrolTargets(_world, _options.ExpansionFilter).Contains(target))
            {
                // An unnumbered record is not a wildcard for all numbered instances.
                _visited.Add(PointIndex);
                continue;
            }
            return true;
        }
    }

    private void AdvanceAfterRecordedPoint(PatrolRoute route, long now, string? reason)
    {
        if (_visited.Count >= route.Points.Count)
        {
            if (TryBeginRecordedFill(route, _host.Context, now)) return;
            NextMap(now, reason);
        }
        else
        {
            ChoosePoint(route);
            State = PatrolState.PreparingMove;
            _deadline = now + 120000;
            if (!string.IsNullOrEmpty(reason)) Message = reason;
        }
    }

    private bool TryBeginRecordedFill(PatrolRoute route, PatrolContext c, long now)
    {
        if (!c.LoggedIn || !c.Ready || c.World != _world || c.Territory != route.TerritoryId || c.Map != route.MapId)
            return false;
        var recorded = _host.RecordedDetections(_world, route, c.Instance, true, false);
        var expected = route.Expansion == 0 ? 1 : 2;
        var have = recorded.Where(d => d.IsA && d.Id != 0).Select(d => d.Id).Distinct().Count();
        if (have >= expected) return false;
        if (!_fillRoutesByTerritory.TryGetValue(route.TerritoryId, out var fillRoute) || fillRoute.Points.Count == 0)
            return false;
        if (!fillRoute.Points.All(p => p.Position.HasValue && Utilities.NavigationRules.IsFinite(p.Position.Value)))
            return false;
        if (!_ownsCoverageRange)
        {
            if (!_host.BeginCoverage(out _)) return false;
            _ownsCoverageRange = true;
        }

        _foundA.Clear(); _detections.Clear();
        Remember(recorded, c, false);
        _inRecordedFill = true;
        _recordedFillBaseCount = have;
        _instance = c.Instance;
        _coverage = new(_host, fillRoute, _options, c, now);
        State = _coverage.State;
        _deadline = now + 180001;
        Message = $"补全 {route.Name}：目录已有 {have}/{expected} 只 A 怪，补扫剩余点位";
        return true;
    }

    private void FinishRecordedFill(PatrolRoute route, PatrolContext c, long now, string reason)
    {
        var recorded = _host.RecordedDetections(_world, route, c.Instance, true, false);
        var after = recorded.Where(d => d.IsA && d.Id != 0).Select(d => d.Id).Distinct().Count();
        if (after > _recordedFillBaseCount)
            PatrolFilled += after - _recordedFillBaseCount;
        _inRecordedFill = false;
        _recordedFillBaseCount = 0;
        NextMap(now, reason);
    }

    private void BeginRecordedPatrolScan(PatrolRoute route, PatrolRecordedTarget target, long now)
    {
        if (_ownsNavigation) _host.StopNavigation();
        _ownsNavigation = false;
        var waitMs = Math.Max(_options.WaitMs, 3000);
        State = PatrolState.Scanning;
        _scanUntil = now + waitMs;
        _deadline = now + waitMs + 10000;
        Message = $"巡逻 {route.Name}：核对 {target.MobName} 是否存活";
    }

    private bool TryGetRecordedAnchor(PatrolRoute route, PatrolPoint point, PatrolRecordedTarget target, out Vector3 anchor)
    {
        if (target.WorldPosition is { } wp && Utilities.NavigationRules.IsFinite(wp))
        {
            anchor = wp;
            return true;
        }
        return _host.ResolvePoint(route, point, out anchor);
    }

    private static bool NearRecordedTarget(Vector3 player, Vector3 target, float maxHorizontal, float maxVertical) =>
        Vector2.Distance(PatrolTravelPlanner.Horizontal(player), PatrolTravelPlanner.Horizontal(target)) <= maxHorizontal &&
        MathF.Abs(player.Y - target.Y) <= maxVertical;

    private void BuildRecordedPatrolRoutes(uint worldId)
    {
        // Keep train order within each map and visit each map once, in first-seen order.
        var grouped = _recordedPlan[worldId]
            .GroupBy(t => (t.TerritoryId, t.MapId))
            .ToList();
        _routes = new List<PatrolRoute>(grouped.Count);
        _patrolTargetsByRoute = new List<List<PatrolRecordedTarget>>(grouped.Count);
        foreach (var group in grouped)
        {
            var list = group.ToList();
            var first = list[0];
            _routes.Add(new PatrolRoute
            {
                TerritoryId = first.TerritoryId,
                MapId = first.MapId,
                Name = first.MapName,
                Expansion = first.Expansion,
                Points = list.Select(t => new PatrolPoint
                {
                    Position = t.WorldPosition,
                    MapPosition = t.MapPosition,
                    ForA = true,
                    ForB = false,
                }).ToList(),
            });
            _patrolTargetsByRoute.Add(list);
        }
        _route = 0;
        PointIndex = 0;
        ResetMap();
    }

    private bool IsMapRecordedComplete(uint worldId, PatrolRoute route, uint? instance)
    {
        if (!_options.UseRecordedHunts || _options.RouteMode == PatrolRouteMode.RecordedPatrol) return false;
        var recorded = _host.RecordedDetections(worldId, route, instance, _options.RankA, _options.RankB);
        if (recorded.Count == 0) return false;
        var expected = route.Expansion == 0 ? 1 : 2;
        uint a1 = 0, a2 = 0, b1 = 0, b2 = 0;
        var aCount = 0;
        var bCount = 0;
        for (var i = 0; i < recorded.Count; i++)
        {
            var d = recorded[i];
            if (d.Id == 0) continue;
            if (d.IsA)
            {
                if (aCount < expected && d.Id != a1 && d.Id != a2)
                {
                    if (aCount == 0) a1 = d.Id;
                    else a2 = d.Id;
                    aCount++;
                }
            }
            else
            {
                if (bCount < expected && d.Id != b1 && d.Id != b2)
                {
                    if (bCount == 0) b1 = d.Id;
                    else b2 = d.Id;
                    bCount++;
                }
            }
        }
        return (!_options.RankA || aCount >= expected) && (!_options.RankB || bCount >= expected);
    }

    private bool IsWorldAlreadyComplete(uint worldId, PatrolContext c)
    {
        if (_options.RouteMode == PatrolRouteMode.RecordedPatrol)
        {
            var current = _host.RecordedPatrolTargets(worldId, _options.ExpansionFilter);
            return !_recordedPlan[worldId].Any(current.Contains);
        }
        if (!_options.UseRecordedHunts || _allRoutes.Count == 0) return false;
        return _allRoutes.All(r => IsMapRecordedComplete(worldId, r,
            c.World == worldId && c.Territory == r.TerritoryId && c.Map == r.MapId ? c.Instance : null));
    }

    private string ReviewPrefix() => _worldReviewed ? "[复核] " : string.Empty;

    private bool Enough(PatrolRoute route)
    {
        var expected = route.Expansion == 0 ? 1 : 2;
        return (!_options.RankA || _foundA.Count >= expected) && (!_options.RankB || _foundB.Count >= expected);
    }

    private void Remember(IEnumerable<PatrolDetection> detections, PatrolContext c, bool live)
    {
        foreach (var found in detections)
        {
            if (found.Id == 0 || (found.IsA ? !_options.RankA : !_options.RankB)) continue;
            (found.IsA ? _foundA : _foundB).Add(found.Id);
            if (found.Position is not { } p || !Utilities.NavigationRules.IsFinite(p)) continue;
            // Old records seed the species count, but cannot prove that nearby unknown
            // spawn locations are currently loaded. Only this run's live view can do that.
            if (live) _detections[(found.Id, found.IsA)] = found;
            if (live && found.IsA) ObservedARange = Math.Max(ObservedARange, Vector3.Distance(c.Position, p));
        }
    }

    private bool PointConfirmed(Vector3 point) =>
        (!_options.RankA || _detections.Values.Any(d => d.IsA && d.Position is { } p && Vector3.Distance(p, point) <= Math.Min(25, _options.Radius))) &&
        (!_options.RankB || _detections.Values.Any(d => !d.IsA && d.Position is { } p && Vector3.Distance(p, point) <= Math.Min(25, _options.Radius)));

    private void BeginScan(PatrolRoute route, PatrolContext c, long now)
    {
        if (_ownsNavigation) _host.StopNavigation();
        _ownsNavigation = false;
        _extendedStop = Vector3.Distance(c.Position, _target) > _options.Radius && !PointConfirmed(_target);
        State = PatrolState.Scanning; _deadline = now + _options.WaitMs + 10000; _scanUntil = now + _options.WaitMs;
        Message = PointConfirmed(_target) ? "已确认该点附近怪物，无需继续飞到点位；等待补充加载" :
            $"{ReviewPrefix()}{route.Name}：距扫描点 {Vector3.Distance(c.Position, _target):0} 米，等待怪物加载";
    }

    private static bool IsTransientNavigationError(string error) =>
        error.Contains("网格尚未就绪") || error.Contains("正在寻路或移动") ||
        error.Contains("正在准备坐骑") || error.Contains("等待地图加载") ||
        error.Contains("无法读取玩家位置") || error.Contains("未接受移动请求");

    private static bool IsUnresolvablePresetError(string error) =>
        error.Contains("预设点无法确定高度") || error.Contains("可行走地面");

    private static bool IsTransientTeleportError(string error) =>
        error.Contains("水晶传送未成功") || error.Contains("角色暂时无法传送");

    private void BeginTeleport(PatrolRoute route, PatrolTeleport? plan, bool sameMap, long now)
    {
        if (!_host.ReadyToTeleport)
        {
            if (sameMap) _travelConsidered = false;
            Message = $"{ReviewPrefix()}等待角色停稳后传送至：{plan?.Crystal.Name ?? route.Name}";
            return;
        }
        if (!sameMap && now < _nextTeleportStartRetryAt) return;
        var c = _host.Context;
        _sameMapTeleport = sameMap; _teleportPlan = plan; _teleportBusySeen = false;
        _teleportOrigin = c.Position; _teleportOriginTerritory = c.Territory;
        _teleportStableSince = null; _teleportStablePos = c.Position;
        _teleportRetries = 0;
        if (!_host.Teleport(route, plan, out var error))
        {
            if (sameMap)
            {
                Message = $"{ReviewPrefix()}水晶快捷传送暂不可用，改为直接飞往扫描点";
                return;
            }
            if (IsTransientTeleportError(error) && _teleportStartFailures < 4)
            {
                _teleportStartFailures++;
                _nextTeleportStartRetryAt = now + 1000;
                Message = $"{ReviewPrefix()}角色暂不可传送，稍后自动重试（{_teleportStartFailures}/4）：{plan?.Crystal.Name ?? route.Name}";
                return;
            }
            Stop(error); return;
        }
        _teleportStartFailures = 0; _nextTeleportStartRetryAt = 0;
        _lastTeleportAt = now; _teleportIssuedAt = now; State = PatrolState.Teleporting; _deadline = now + 120000;
        Message = plan == null ? $"{ReviewPrefix()}正在正常传送至：{route.Name}" : sameMap
            ? $"{ReviewPrefix()}传送至{plan.Crystal.Name}后继续巡点，预计节省 {plan.DirectSeconds - plan.ViaSeconds:0} 秒"
            : $"{ReviewPrefix()}正常传送至{plan.Crystal.Name}，靠近下一扫描点";
    }

    private void ChoosePoint(PatrolRoute route)
    {
        for (var i = 0; i < route.Points.Count; i++)
            if (!_visited.Contains(i)) { PointIndex = i; break; }
        _travelConsidered = false; _forceClose = false; _extendedStop = false;
    }

    private void EnterMap(PatrolContext c, long now)
    {
        _instance = c.Instance; _deadline = now + 120000;
        if (_options.RouteMode == PatrolRouteMode.DRCoverage)
        {
            _coverage = new(_host, CurrentRoute!, _options, c, now);
            State = _coverage.State; Message = _coverage.Message;
        }
        else State = PatrolState.PreparingMove;
    }

    private void ResetMap()
    {
        _foundA.Clear(); _foundB.Clear(); _detections.Clear(); _visited.Clear();
        ObservedARange = 0; _travelConsidered = false; _forceClose = false; _extendedStop = false;
        _skippedPoints = 0; _teleportStartFailures = 0; _nextTeleportStartRetryAt = 0;
    }

    private void NextMap(long now, string? reason = null, bool mapCompleted = false)
    {
        if (mapCompleted && CurrentRoute is { } doneRoute)
            _completedTerritoriesThisWorld.Add(doneRoute.TerritoryId);
        _coverage?.Stop(); _coverage = null;
        _inRecordedFill = false; _recordedFillBaseCount = 0;
        if (_ownsNavigation) _host.StopNavigation();
        _ownsNavigation = false; _route++; PointIndex = 0; ResetMap();

        if (_route < _routes.Count)
        {
            State = PatrolState.PreparingMap; _deadline = now + 120000;
            Message = reason ?? $"{ReviewPrefix()}准备下一张地图";
            return;
        }

        if (_options.RouteMode != PatrolRouteMode.RecordedPatrol && _options.RankA && _options.RecheckMissingOnce && !_worldReviewed)
        {
            var c = _host.Context;
            var missing = _allRoutes.Where(r =>
                !_completedTerritoriesThisWorld.Contains(r.TerritoryId) &&
                !IsMapRecordedComplete(_world, r, c.World == _world && c.Territory == r.TerritoryId && c.Map == r.MapId ? c.Instance : null))
                .OrderByDescending(r => c.World == _world && c.Territory == r.TerritoryId && c.Map == r.MapId)
                .ToList();
            if (missing.Count > 0)
            {
                _worldReviewed = true;
                _routes = missing;
                _route = 0; PointIndex = 0; ResetMap();
                State = PatrolState.PreparingMap; _deadline = now + 120000;
                Message = $"本服仍有 {missing.Count} 张地图缺少 A 怪，开始复核（仅 1 次）：{missing[0].Name}";
                return;
            }
        }

        AdvanceWorldOrComplete(now, reason);
    }

    private void AdvanceWorldOrComplete(long now, string? reason)
    {
        if (_worldIndex + 1 < _worlds.Count)
        {
            _worldIndex++;
            _worldReviewed = false;
            _completedTerritoriesThisWorld.Clear();
            _routes = _options.RouteMode == PatrolRouteMode.RecordedPatrol ? new() : _allRoutes.ToList();
            _route = 0; PointIndex = 0; ResetMap();
            State = PatrolState.PreparingWorld; _deadline = now + 120000;
            Message = $"本服已完成，准备前往 {TargetWorld!.WorldName}";
            return;
        }
        State = PatrolState.Completed;
        Message = _options.RouteMode == PatrolRouteMode.RecordedPatrol
            ? $"巡逻完成：已核对 {PatrolChecked}/{PatrolTotal}，存活 {PatrolAlive}，标死 {PatrolMarkedDead}" +
                (PatrolFilled > 0 ? $"，补全 {PatrolFilled}" : "") +
                (PatrolChecked < PatrolTotal ? $"，跳过 {PatrolTotal - PatrolChecked}" : "")
            : reason ?? "所选地图巡点完成，结果已按实际所在服务器保存";
        ReleaseCoverageRange();
    }

    private void ReleaseCoverageRange()
    {
        if (!_ownsCoverageRange) return;
        _ownsCoverageRange = false; _host.EndCoverage();
    }

    private void TickWorld(PatrolContext c, long now)
    {
        var target = TargetWorld!;
        if (now >= _deadline) { Stop($"前往 {target.WorldName} 超时，请查看{_host.WorldTravelName}提示"); return; }
        if (State == PatrolState.PreparingWorld)
        {
            if (!c.LoggedIn) { Stop("角色已退出登录，已停止找怪"); return; }
            if (!c.Ready || c.World == 0) return;
            PreloadCurrentWorld(c);
            if (IsWorldAlreadyComplete(target.WorldID, c))
            {
                AdvanceWorldOrComplete(now, _options.RouteMode == PatrolRouteMode.RecordedPatrol
                    ? $"{target.WorldName} 没有待巡逻的已记录 A 怪，已跳过"
                    : $"{target.WorldName} 所选地图 A 怪均已收录齐全，已跳过");
                return;
            }
            if (c.World == target.WorldID)
            {
                _world = c.World;
                if (_options.RouteMode == PatrolRouteMode.RecordedPatrol) BuildRecordedPatrolRoutes(_world);
                State = PatrolState.PreparingMap; _deadline = now + 120000;
                return;
            }
            if (_host.WorldTravelError is { Length: > 0 } problem) { Stop(problem); return; }
            if (!_host.ChangeWorld(target, out var error)) { Stop(error); return; }
            _ownsWorldTravel = true; _worldTravelIdleSince = null; _worldTravelBusySeen = false;
            State = PatrolState.ChangingWorld; _deadline = now + 600000;
            Message = $"{_host.WorldTravelName} 正在前往 {target.WorldName}（{WorldProgress}/{WorldCount}），确认到服后再扫描";
            return;
        }
        // Logout and loading can briefly drop both provider IPC and the current world ID.
        if (!c.LoggedIn || !c.Ready || c.World == 0) { _worldTravelIdleSince = null; return; }
        if (_host.WorldTravelError is { Length: > 0 } travelError) { Stop(travelError); return; }
        if (_host.WorldTravelBusy)
        {
            _worldTravelBusySeen = true;
            _worldTravelIdleSince = null;
            return;
        }
        if (c.World == target.WorldID)
        {
            _host.ReleaseWorldTravel();
            _ownsWorldTravel = false; _world = c.World;
            if (_options.RouteMode == PatrolRouteMode.RecordedPatrol) BuildRecordedPatrolRoutes(_world);
            State = PatrolState.PreparingMap; _deadline = now + 120000;
            PreloadCurrentWorld(c);
            Message = _options.RouteMode == PatrolRouteMode.RecordedPatrol
                ? $"已确认到达 {target.WorldName}，开始巡逻已记录点位"
                : $"已确认到达 {target.WorldName}，开始所选地图找怪";
        }
        else
        {
            _worldTravelIdleSince ??= now;
            if (now - _worldTravelIdleSince.Value >= (_worldTravelBusySeen ? 3000 : 10000))
                Stop($"{_host.WorldTravelName}未到达 {target.WorldName}，已停止找怪");
        }
    }
}
