using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using HuntHelper;
using HuntHelper.Managers.Automation;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using Newtonsoft.Json;

internal static class PatrolEnhancementChecks
{
    public static readonly (string Name, Action Run)[] Tests =
    [
        ("finder owns A recording from successful start through stop and failure", FinderRecordingLifecycle),
        ("Sonar preload follows selected A maps and versions after recording starts", SonarScope),
        ("Sonar preloads once per actual world arrival before map completion checks", SonarWorldArrival),
        ("Sonar preload respects disabled recording and B-only sessions", SonarDisabled),
        ("Sonar multi-instance records cannot jointly complete a map", SonarInstances),
        ("recorded living hunts skip complete maps before teleporting regardless of source or age", SkipCompleteMapsBeforeTeleport),
        ("dead records do not count as complete and multi-world skips completely recorded servers", DeadRecordsAndWorldSkip),
        ("recorded living hunt rule respects instance isolation when inside vs outside a zone", RecordedHuntInstanceRule),
        ("missing A ranks trigger exactly one review pass only on incomplete maps", MissingRecheckOnce),
        ("review pass stops early when the missing A rank is found", MissingRecheckEarlyComplete),
        ("multi-world grants each world its own single review pass for missing A ranks", MultiWorldRecheckOnce),
        ("DR coverage mode also rechecks incomplete maps once and only once", DRCoverageRecheckOnce),
        ("recorded patrol checks all living points confirms alive marks missing dead and skips other instances", RecordedPatrolMarksMissingWithoutDeleting),
        ("recorded patrol enables recording to catch missing A ranks while verifying without Sonar preload", RecordedPatrolRecording),
        ("recorded patrol fills missing A ranks on a map after verifying existing records", RecordedPatrolFillsMissingA),
        ("recorded patrol visits only the starting list across expansions and worlds, even for identical A ranks", RecordedPatrolWorldSnapshot),
        ("recorded patrol never treats an unnumbered instance as a wildcard", RecordedPatrolStrictInstances),
        ("recorded patrol cannot mark missing after interruption, map, world or line changes", RecordedPatrolInterrupted),
        ("recorded patrol waits a full interval again after loading and accepts a last-second live sighting", RecordedPatrolReadyWait),
        ("recorded patrol skips deleted and relocated records during the observation wait", RecordedPatrolStaleRecord),
        ("recorded patrol does not count a rejected death mark, even when a corpse is visible", RecordedPatrolRejectedMark),
        ("recorded patrol pauses on combat without falsely marking missing and resumes after leaving combat", RecordedPatrolCombatPause),
        ("preset patrol pauses on combat without timeout and resumes to completion after leaving combat", PresetCombatPauseResume),
        ("DR coverage pauses on combat keeps covered progress and resumes after leaving combat", DRCoverageCombatPauseResume),
        ("TrainManager marks missing patrol targets dead without deleting and revives on fresh live scan", TrainManagerPatrolPersistence),
        ("Configuration persists RecordedPatrol mode and RecheckMissingOnce default true", ConfigPersistence),
        ("consecutive complete maps skip in a single tick without idle wait", ConsecutiveCompleteMapsSkipInSingleTick),
        ("HuntDeathMonitor short-circuits safely on empty or out-of-zone records", DeathMonitorShortCircuitSafety),
        ("recorded patrol respects TerritoryFilter to patrol only specified maps", RecordedPatrolTerritoryFilter),
        ("manual pause halts movement without timeout and resumes to completion", ManualPauseAndResume),
        ("HuntTrainMob.Clone deep copies trigger lists independently", HuntTrainMobCloneDeepCopiesTriggers),
    ];

    private static void Check(bool condition, string message = "Patrol enhancement assertion failed")
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static PatrolRoute Route(uint territory, params float[] xs) => new()
    {
        TerritoryId = territory,
        MapId = territory + 100,
        Expansion = 5,
        Name = $"地图{territory}",
        Points = (xs.Length == 0 ? [200f] : xs).Select(x => new PatrolPoint { Position = new(x, 0, 0), ForA = true, ForB = false }).ToList(),
    };

    private static PatrolOptions PresetOptions(bool recheck = true) => new()
    {
        RouteMode = PatrolRouteMode.Preset,
        RankA = true,
        RankB = false,
        Mount = false,
        Takeoff = false,
        Radius = 10,
        WaitMs = 1000,
        UseRecordedHunts = true,
        RecheckMissingOnce = recheck,
    };

    private static void FinderRecordingLifecycle()
    {
        var host = new Host();
        var session = new PatrolSession(host);
        var route = Route(10, 100);
        var options = PresetOptions(recheck: false);

        foreach (var manuallyRecording in new[] { false, true })
        {
            host.Recording = manuallyRecording;
            Check(!session.Start([], options, 0));
            session.Stop();
            Check(host.Recording == manuallyRecording && host.RecordingChanges.Count == 0);
        }

        Check(session.Start([route], options, 0) && host.Recording);
        session.Stop();
        Check(!host.Recording && host.RecordingChanges.SequenceEqual([true, false]));

        host.RecordingChanges.Clear();
        Check(session.Start([route], options, 1) && host.Recording);
        host.Recording = false;
        Check(!session.Start([route], options, 2));
        session.Tick(2);
        Check(session.Active && !host.Recording && host.RecordingChanges.SequenceEqual([true]));
        host.Context = host.Context with { LoggedIn = false };
        session.Tick(3);
        Check(!session.Active && !host.Recording && host.RecordingChanges.SequenceEqual([true, false]));

        host.Recording = true;
        session.Tick(4);
        session.Stop();
        Check(host.Recording && host.RecordingChanges.SequenceEqual([true, false]));
    }

    private static void SonarScope()
    {
        var host = new Host();
        var session = new PatrolSession(host);
        var other = Route(11);
        other.Expansion = 4;
        var bOnly = Route(12);
        bOnly.Points[0].ForA = false;
        bOnly.Points[0].ForB = true;
        var options = PresetOptions();
        options.RankB = true;
        options.ExpansionFilter = 5; // currently displayed tab, not a filter on the selected maps
        Check(!session.Start([], options, 0) && host.Preloaded.Count == 0);
        Check(session.Start([Route(10), other, bOnly], options, 0));
        Check(host.Preloaded.Count == 1 && host.Preloaded[0].Routes.Select(r => r.TerritoryId).SequenceEqual([10u, 11u]));
        Check(session.AcceptsSonarA(101, 10, 110, 5));
        Check(session.AcceptsSonarA(101, 11, 111, 4));
        Check(!session.AcceptsSonarA(102, 10, 110, 5));
        Check(!session.AcceptsSonarA(101, 11, 111, 5));
        Check(!session.AcceptsSonarA(101, 10, 111, 5));
        Check(!session.AcceptsSonarA(101, 12, 112, 5));
        host.Recording = false;
        Check(!session.AcceptsSonarA(101, 10, 110, 5));
        host.Recording = true;
        host.Context = host.Context with { Ready = false };
        Check(!session.AcceptsSonarA(101, 10, 110, 5));
        host.Context = host.Context with { Ready = true };
        session.Stop();
        Check(!session.AcceptsSonarA(101, 10, 110, 5) && !host.Recording);

        host.OnPreload = (world, routes) => host.RecordedByMap[(world, routes.Single().TerritoryId)] =
            [new(1, true), new(2, true)];
        foreach (var useRecords in new[] { false, true })
        {
            var selected = PresetOptions(recheck: false);
            selected.UseRecordedHunts = useRecords;
            host.RecordedByMap.Clear();
            Check(session.Start([Route(10)], selected, 1));
            session.Tick(2);
            Check(session.Active != useRecords, "Prefetch must not change the skip-complete setting");
            session.Stop();
        }
        Check(host.Preloaded.Count == 3);
    }

    private static void SonarWorldArrival()
    {
        var host = new Host();
        var session = new PatrolSession(host);
        var options = PresetOptions();
        options.Worlds = [new(101, "甲", "", 0), new(102, "乙", "", 0), new(103, "丙", "", 0)];
        host.RecordedByMap[(103, 10)] = [new(1, true), new(2, true)];
        host.OnPreload = (world, routes) =>
        {
            Check(session.AcceptsSonarA(world, 10, 110, 5));
            host.RecordedByMap[(world, routes.Single().TerritoryId)] = [new(1, true), new(2, true)];
        };
        Check(session.Start([Route(10)], options, 0));
        Check(host.Preloaded.Count == 1);
        session.Tick(1);
        Check(session.TargetWorld?.WorldID == 102 && host.ChangedWorlds.Count == 0);
        Check(!session.AcceptsSonarA(101, 10, 110, 5));
        session.Tick(2);
        Check(session.State == PatrolState.ChangingWorld && host.ChangedWorlds.SequenceEqual([102u]));
        host.Context = host.Context with { World = 0, LoggedIn = false, Ready = false };
        session.Tick(3);
        host.Context = host.Context with { World = 102, LoggedIn = true, Ready = true };
        session.Tick(4);
        Check(host.Preloaded.Count == 1 && !session.AcceptsSonarA(102, 10, 110, 5), "Provider still busy");
        host.ArriveWorld(102);
        session.Tick(5);
        Check(session.AcceptsSonarA(102, 10, 110, 5));
        session.Tick(6);
        session.Tick(7);
        Check(session.State == PatrolState.Completed && !host.Recording);
        Check(host.Preloaded.Select(p => p.World).SequenceEqual([101u, 102u]));
        Check(host.MovedTerritories.Count == 0 && host.TeleportedTerritories.Count == 0);
        Check(host.ChangedWorlds.SequenceEqual([102u]), "Already complete remote worlds are not visited or preloaded");
    }

    private static void SonarDisabled()
    {
        var host = new Host();
        var session = new PatrolSession(host);
        var options = PresetOptions();
        options.Worlds = [new(102, "乙", "", 0)];
        Check(session.Start([Route(10)], options, 0) && host.Preloaded.Count == 0);
        session.Tick(1);
        host.Recording = false;
        host.ArriveWorld(102);
        session.Tick(2);
        Check(!session.AcceptsSonarA(102, 10, 110, 5) && !host.Recording && host.Preloaded.Count == 0);
        session.Stop();
        var b = Route(10);
        b.Points[0].ForB = true;
        options.Worlds.Clear();
        options.RankA = false;
        options.RankB = true;
        Check(session.Start([b], options, 3));
        Check(!session.AcceptsSonarA(102, 10, 110, 5) && host.Preloaded.Count == 0);
    }

    private static void SonarInstances()
    {
        foreach (var pair in new[] { (0u, 0u), (1u, 2u), (0u, 2u), (2u, 2u), (1u, 1u) })
        {
            var host = new Host();
            var session = new PatrolSession(host);
            host.OnPreload = (world, _) =>
            {
                foreach (var (id, line) in new[] { (1u, pair.Item1), (2u, pair.Item2) })
                    host.InstanceRecords.Add(new HuntTrainMob("A", id, 11, 111, line, "地图11", new(12, 12),
                        DateTime.UtcNow, false, world, "甲服") { Source = HuntRecordSource.Sonar });
            };
            Check(session.Start([Route(11)], PresetOptions(recheck: false), 0));
            session.Tick(1);
            if (pair == (0u, 0u))
            {
                Check(!session.Active && host.TeleportedTerritories.Count == 0);
                continue;
            }
            Check(session.State == PatrolState.Teleporting, "Only uninstanced records can skip a remote map");
            host.Context = host.Context with { Instance = 2 };
            session.Tick(2);
            session.Tick(3);
            Check((session.State == PatrolState.Completed) == (pair == (2u, 2u)));
        }
    }

    private static void SkipCompleteMapsBeforeTeleport()
    {
        var host = new Host();
        host.RecordedByMap[(101, 10)] = [new PatrolDetection(1, true), new PatrolDetection(2, true)];
        host.RecordedByMap[(101, 11)] = [new PatrolDetection(3, true), new PatrolDetection(4, true)];
        host.RecordedByMap[(101, 12)] = [new PatrolDetection(5, true)]; // Still missing 1 A rank

        var session = new PatrolSession(host);
        var routes = new[] { Route(10, 100), Route(11, 200), Route(12, 300) };
        Check(session.Start(routes, PresetOptions(recheck: false), 0));
        long now = 0;
        for (var i = 0; i < 30 && session.Active; i++)
        {
            session.Tick(now);
            if (session.State == PatrolState.Moving) host.Context = host.Context with { Position = host.LastTarget };
            now += 1100;
        }
        Check(session.State == PatrolState.Completed);
        Check(!host.TeleportedTerritories.Contains(11), "Complete map 11 should be skipped without teleporting");
        Check(host.TeleportedTerritories.SequenceEqual(new uint[] { 12 }), "Only incomplete map 12 should be teleported to");
        Check(host.MovedTerritories.SequenceEqual(new uint[] { 12 }), "Only incomplete map 12 should be patrolled");
    }

    private static void DeadRecordsAndWorldSkip()
    {
        var worldA = new HuntTrainWorld(101, "A服", "测试", 0);
        var worldB = new HuntTrainWorld(102, "B服", "测试", 0);
        var host = new Host();
        // World A already has 2 living A ranks recorded on its only map; World B has only 1.
        host.RecordedByMap[(101, 10)] = [new PatrolDetection(1, true), new PatrolDetection(2, true)];
        host.RecordedByMap[(102, 10)] = [new PatrolDetection(1, true)];
        host.Context = host.Context with { World = 103 };

        var options = PresetOptions(recheck: false);
        options.Worlds = [worldA, worldB];
        var session = new PatrolSession(host);
        Check(session.Start([Route(10, 100)], options, 0));
        long now = 0;
        for (var i = 0; i < 40 && session.Active; i++)
        {
            session.Tick(now);
            if (session.State == PatrolState.ChangingWorld) { host.ArriveWorld(session.TargetWorld!.WorldID); session.Tick(++now); }
            if (session.State == PatrolState.Moving) host.Context = host.Context with { Position = host.LastTarget };
            now += 1100;
        }
        Check(session.State == PatrolState.Completed);
        Check(host.ChangedWorlds.SequenceEqual(new uint[] { 102 }), "World 101 was already complete and must not trigger world travel");
        Check(host.MovedTerritories.SequenceEqual(new uint[] { 10 }));
    }

    private static void RecordedHuntInstanceRule()
    {
        var staleSonar = new HuntTrainMob("A怪", 1, 1190, 860, 0, "荒野", new(10, 10), DateTime.UtcNow.AddHours(-5), false, 101, "A服")
        { Source = HuntRecordSource.Sonar };
        var imported = new HuntTrainMob("A怪2", 2, 1190, 860, 0, "荒野", new(20, 20), DateTime.UtcNow.AddHours(-3), false, 101, "A服")
        { Source = HuntRecordSource.Import };
        var dead = new HuntTrainMob("死怪", 3, 1190, 860, 0, "荒野", new(30, 30), DateTime.UtcNow, true, 101, "A服");
        var instanced = new HuntTrainMob("分线怪", 4, 1190, 860, 2, "荒野", new(25, 25), DateTime.UtcNow, false, 101, "A服");

        Check(PatrolTravelPlanner.RecordedLivingHunt(staleSonar, 101, 1190, 860, null));
        Check(PatrolTravelPlanner.RecordedLivingHunt(imported, 101, 1190, 860, 0));
        Check(!PatrolTravelPlanner.RecordedLivingHunt(dead, 101, 1190, 860, null));
        Check(!PatrolTravelPlanner.RecordedLivingHunt(instanced, 101, 1190, 860, null), "Instanced record must not pre-skip before entering zone");
        Check(PatrolTravelPlanner.RecordedLivingHunt(instanced, 101, 1190, 860, 2));
        Check(!PatrolTravelPlanner.RecordedLivingHunt(instanced, 101, 1190, 860, 1));
    }

    private static void MissingRecheckOnce()
    {
        var host = new Host();
        host.ScanByMap[10] = [new PatrolDetection(1, true), new PatrolDetection(2, true)]; // Map 10 finds both A ranks
        host.ScanByMap[11] = [new PatrolDetection(3, true)]; // Map 11 misses 1 A rank permanently

        var session = new PatrolSession(host);
        Check(session.Start([Route(10, 100), Route(11, 200)], PresetOptions(recheck: true), 0));
        var sawReview = false;
        long now = 0;
        for (var i = 0; i < 60 && session.Active; i++)
        {
            session.Tick(now);
            sawReview |= session.IsReviewPass;
            if (session.State == PatrolState.Moving) host.Context = host.Context with { Position = host.LastTarget };
            now += 1100;
        }
        Check(session.State == PatrolState.Completed && sawReview);
        Check(host.MovedTerritories.Count(t => t == 10) == 0, "Complete map 10 must not be patrolled or rechecked");
        Check(host.MovedTerritories.Count(t => t == 11) == 2, $"Incomplete map 11 must run initial + exactly 1 review pass, got {host.MovedTerritories.Count(t => t == 11)}");
    }

    private static void MissingRecheckEarlyComplete()
    {
        var host = new Host();
        host.ScanByMap[10] = [new PatrolDetection(1, true)];
        var session = new PatrolSession(host);
        Check(session.Start([Route(10, 100, 200)], PresetOptions(recheck: true), 0));
        long now = 0;
        var injected = false;
        for (var i = 0; i < 60 && session.Active; i++)
        {
            session.Tick(now);
            if (session.IsReviewPass && !injected)
            {
                injected = true;
                host.ScanByMap[10] = [new PatrolDetection(1, true), new PatrolDetection(2, true)];
            }
            if (session.State == PatrolState.Moving) host.Context = host.Context with { Position = host.LastTarget };
            now += 1100;
        }
        Check(session.State == PatrolState.Completed && injected);
        Check(host.MovedTerritories.Count == 2, "Review pass should complete immediately upon finding the second A rank without extra moves");
    }

    private static void MultiWorldRecheckOnce()
    {
        var host = new Host();
        var options = PresetOptions(recheck: true);
        options.Worlds = [new(101, "A服", "测试", 0), new(102, "B服", "测试", 0)];
        var session = new PatrolSession(host);
        Check(session.Start([Route(10, 100)], options, 0));
        long now = 0;
        for (var i = 0; i < 80 && session.Active; i++)
        {
            session.Tick(now);
            if (session.State == PatrolState.ChangingWorld) { host.ArriveWorld(session.TargetWorld!.WorldID); session.Tick(++now); }
            if (session.State == PatrolState.Moving) host.Context = host.Context with { Position = host.LastTarget };
            now += 1100;
        }
        Check(session.State == PatrolState.Completed);
        Check(host.RecordingChanges.SequenceEqual([true, false]), "World travel and review must share one recording session");
        Check(host.Preloaded.Select(p => p.World).SequenceEqual([101u, 102u]));
        Check(host.MovesByWorld.GetValueOrDefault(101u) == 2 && host.MovesByWorld.GetValueOrDefault(102u) == 2,
            $"Each server must run initial + 1 recheck: A={host.MovesByWorld.GetValueOrDefault(101u)}, B={host.MovesByWorld.GetValueOrDefault(102u)}");
    }

    private static void DRCoverageRecheckOnce()
    {
        var host = new Host();
        var options = new PatrolOptions
        {
            RouteMode = PatrolRouteMode.DRCoverage,
            RankA = true,
            RankB = false,
            Mount = true,
            Takeoff = true,
            UseRecordedHunts = true,
            RecheckMissingOnce = true,
        };
        var session = new PatrolSession(host);
        Check(session.Start([Route(10, 100)], options, 0));
        long now = 0;
        var reviewSeen = 0;
        for (var i = 0; i < 60 && session.Active; i++)
        {
            session.Tick(now);
            if (session.IsReviewPass) reviewSeen++;
            now += 300;
        }
        Check(session.State == PatrolState.Completed && reviewSeen > 0 && host.Ends == 1);
        Check(host.RecordingChanges.SequenceEqual([true, false]), "Completing a DR map must keep recording through the review pass");
        Check(host.Preloaded.Count == 1, "DR review must not repeat the Sonar preload");
    }

    private static void RecordedPatrolMarksMissingWithoutDeleting()
    {
        var host = new Host();
        var aliveTarget = new PatrolRecordedTarget(101, 10, 110, 0, 1001, "存活怪", "地图10", 5, new(10, 10), new(100, 0, 0));
        var missingTarget = new PatrolRecordedTarget(101, 10, 110, 0, 1002, "丢失怪", "地图10", 5, new(20, 20), new(500, 0, 0));
        var otherLine = new PatrolRecordedTarget(101, 10, 110, 2, 1003, "异线怪", "地图10", 5, new(25, 25), new(600, 0, 0));
        var corpseTarget = new PatrolRecordedTarget(101, 11, 111, 0, 1004, "尸体怪", "地图11", 5, new(15, 15), new(300, 0, 0));
        host.PatrolTargets[101] = [aliveTarget, missingTarget, otherLine, corpseTarget];
        host.ScanByMap[10] = [new PatrolDetection(1001, true, new(100, 0, 0))];
        host.CorpsesByMap[11] = [new PatrolDetection(1004, true, new(300, 0, 0))];

        var options = new PatrolOptions { RouteMode = PatrolRouteMode.RecordedPatrol, Mount = false, Takeoff = false, WaitMs = 3000 };
        var session = new PatrolSession(host);
        Check(session.Start(Array.Empty<PatrolRoute>(), options, 0));
        long now = 0;
        for (var i = 0; i < 80 && session.Active; i++)
        {
            session.Tick(now);
            if (session.State == PatrolState.Moving)
                host.Context = host.Context with { Position = host.LastTarget };
            now += 1000;
        }
        Check(session.State == PatrolState.Completed);
        Check(session.PatrolAlive == 1 && session.PatrolMarkedDead == 2 && session.PatrolChecked == 3);
        Check(host.RecordingChanges.SequenceEqual([true, false]) && !host.Recording, "Recorded patrol enables recording while active and closes on completion");
        Check(host.Preloaded.Count == 0, "Do not import new Sonar records during recorded patrol");
        Check(host.AliveConfirmed.SequenceEqual(new uint[] { 1001 }));
        Check(host.MarkedDead.Order().SequenceEqual(new uint[] { 1002, 1004 }));
        Check(!host.MarkedDead.Contains(1003), "Monster on a different instance must never be marked dead");
    }

    private static PatrolRecordedTarget RecordedA => new(101, 10, 110, 0, 1001, "待确认", "地图10", 5, new(10, 10), new(10, 0, 0));

    private static PatrolOptions RecordedOptions() => new()
    {
        RouteMode = PatrolRouteMode.RecordedPatrol,
        ExpansionFilter = -1,
        WaitMs = 3000,
    };

    private static PatrolSession BeginRecordedScan(Host host)
    {
        host.PatrolTargets[101] = [RecordedA];
        var session = new PatrolSession(host);
        Check(session.Start([], RecordedOptions(), 0));
        session.Tick(0);
        session.Tick(100);
        Check(session.State == PatrolState.Scanning && host.Results.Count == 0);
        return session;
    }

    private static void RecordedPatrolRecording()
    {
        foreach (var recording in new[] { false, true })
        {
            var host = new Host { Recording = recording };
            Check(!new PatrolSession(host).Start([], RecordedOptions(), 0));
            var session = BeginRecordedScan(host);
            Check(host.Recording && !host.Suppressed && session.AcceptsRecording(101, 10, true) && !session.AcceptsSonarA(101, 10, 110, 5));
            session.Stop();
            session.Tick(5000);
            Check(!host.Recording && !host.Suppressed && host.Results.Count == 0);
            Check(session.Start([], RecordedOptions(), 6000));
            host.ScanByMap[10] = [new(1001, true, RecordedA.WorldPosition), new(9911, true)];
            session.Tick(6000);
            session.Tick(6100);
            Check(session.State == PatrolState.Completed && host.AliveConfirmed.SequenceEqual([1001u]));
            Check(!host.Recording && !host.Suppressed && host.Preloaded.Count == 0);
        }
    }

    private static void RecordedPatrolFillsMissingA()
    {
        var host = new Host();
        var existingA = new PatrolRecordedTarget(101, 10, 110, 0, 1001, "已有A", "地图10", 7, new(10, 10), new(100, 0, 0));
        host.PatrolTargets[101] = [existingA];
        host.RecordedByMap[(101, 10)] = [new PatrolDetection(1001, true, new(100, 0, 0))];
        // First scan finds only 1001 (dead/missing simulated by no live spawn at start); fill scan discovers 1002.
        host.ScanByMap[10] = [new PatrolDetection(1001, true, new(100, 0, 0))];
        var fillRoute = new PatrolRoute
        {
            TerritoryId = 10, MapId = 110, Name = "地图10", Expansion = 7,
            Points = [new() { Position = new(100, 0, 0), ForA = true }, new() { Position = new(600, 0, 0), ForA = true }]
        };
        var session = new PatrolSession(host);
        Check(session.Start([fillRoute], RecordedOptions(), 0));
        // After 1001 is confirmed alive, recorded patrol should enter DR coverage fill for the missing second A-rank.
        var enteredFill = false;
        for (var now = 0; now < 30000 && session.Active; now += 200)
        {
            session.Tick(now);
            if (!enteredFill && session.Message.Contains("补全"))
            {
                enteredFill = true;
                // Simulate discovering the missing second A-rank during fill scan.
                host.RecordedByMap[(101, 10)] = [new(1001, true, new(100, 0, 0)), new(1002, true, new(600, 0, 0))];
                host.ScanByMap[10] = [new(1001, true, new(100, 0, 0)), new(1002, true, new(600, 0, 0))];
            }
            if (session.State == PatrolState.Moving)
                host.Context = host.Context with { Position = host.LastTarget };
        }
        Check(enteredFill, "Should enter fill pass when map has fewer A-ranks than expected");
        Check(session.State == PatrolState.Completed && session.PatrolAlive == 1 && session.PatrolFilled == 1,
            $"Unexpected fill result: state={session.State} alive={session.PatrolAlive} filled={session.PatrolFilled}");
        Check(!host.Recording && host.Preloaded.Count == 0);
    }

    private static void RecordedPatrolWorldSnapshot()
    {
        var host = new Host();
        var otherMap = RecordedA with { MobId = 1002, TerritoryId = 11, MapId = 111, Expansion = 7, WorldPosition = new(250, 0, 0) };
        var remote = RecordedA with { WorldId = 102 };
        host.PatrolTargets[101] = [RecordedA, otherMap];
        host.PatrolTargets[102] = [remote];
        host.ScanByMap[10] = [new(1001, true, RecordedA.WorldPosition), new(9000, true)];
        var options = RecordedOptions();
        options.Worlds = [new(101, "甲", "", 2), new(102, "乙", "", 1)];
        var session = new PatrolSession(host);
        Check(session.Start([], options, 0) && session.PatrolTotal == 3);
        host.PatrolTargets[102] = [remote, otherMap with { WorldId = 102 }];
        for (var now = 0; now < 60000 && session.Active; now += 500)
        {
            session.Tick(now);
            if (session.State == PatrolState.Moving) host.Context = host.Context with { Position = host.LastTarget };
            if (session.State != PatrolState.ChangingWorld) continue;
            Check(session.PatrolChecked == 2);
            host.ArriveWorld(102);
            host.ScanByMap[10] = [new(1001, false), new(9000, true)];
        }
        Check(session.State == PatrolState.Completed && session.PatrolChecked == 3 && session.PatrolTotal == 3);
        Check(host.ChangedWorlds.SequenceEqual([102u]) && host.Preloaded.Count == 0);
        Check(host.Results.SequenceEqual([(101u, 1001u, true), (101u, 1002u, false), (102u, 1001u, false)]));
        Check(session.PatrolAlive == 1 && session.PatrolMarkedDead == 2 && host.RecordingChanges.SequenceEqual([true, false]));
    }

    private static void RecordedPatrolStrictInstances()
    {
        foreach (var (record, current) in new[] { (0u, 1u), (1u, 0u), (1u, 2u) })
        {
            var host = new Host();
            host.Context = host.Context with { Instance = current };
            host.PatrolTargets[101] = [RecordedA with { Instance = record }];
            host.CorpsesByMap[10] = [new(1001, true, RecordedA.WorldPosition)];
            var session = new PatrolSession(host);
            Check(session.Start([], RecordedOptions(), 0));
            for (var now = 0; now < 10000 && session.Active; now += 500) session.Tick(now);
            Check(!session.Active && session.PatrolChecked == 0 && host.Results.Count == 0 && host.MovedTerritories.Count == 0);
        }
    }

    private static void RecordedPatrolInterrupted()
    {
        var far = new Host();
        far.PatrolTargets[101] = [RecordedA with { WorldPosition = new(800, 0, 0) }];
        var moving = new PatrolSession(far);
        Check(moving.Start([], RecordedOptions(), 0));
        moving.Tick(0);
        moving.Tick(100);
        Check(moving.State == PatrolState.Moving);
        far.Navigating = false;
        moving.Tick(5000);
        Check(!moving.Active && far.MarkedDead.Count == 0 && moving.PatrolChecked == 0);

        var origin = new Host().Context;
        foreach (var switched in new[] { origin with { World = 102 }, origin with { Map = 111 },
                     origin with { Territory = 11 }, origin with { Instance = 1 }, origin with { LoggedIn = false } })
        {
            var host = new Host();
            var session = BeginRecordedScan(host);
            host.Context = switched;
            session.Tick(3100);
            Check(!session.Active && host.Results.Count == 0 && session.PatrolChecked == 0);
        }
    }

    private static void RecordedPatrolReadyWait()
    {
        var host = new Host();
        var session = BeginRecordedScan(host);
        host.Context = host.Context with { Ready = false };
        session.Tick(2900);
        session.Tick(6000);
        host.Context = host.Context with { Ready = true };
        session.Tick(6100);
        session.Tick(9099);
        Check(session.State == PatrolState.Scanning && host.Results.Count == 0);
        host.ScanByMap[10] = [new(1001, true, RecordedA.WorldPosition)];
        session.Tick(9100);
        Check(session.State == PatrolState.Completed && session.PatrolAlive == 1 && host.MarkedDead.Count == 0);
    }

    private static void RecordedPatrolStaleRecord()
    {
        foreach (var deleted in new[] { false, true })
        {
            var host = new Host();
            var session = BeginRecordedScan(host);
            host.PatrolTargets[101] = deleted ? [] : [RecordedA with { MapPosition = new(20, 20), WorldPosition = new(800, 0, 0) }];
            session.Tick(3100);
            Check(!session.Active && host.Results.Count == 0 && session.PatrolChecked == 0);
        }
    }

    private static void RecordedPatrolRejectedMark()
    {
        foreach (var corpse in new[] { false, true })
        {
            var host = new Host { RejectDeath = true };
            var session = BeginRecordedScan(host);
            if (corpse) host.CorpsesByMap[10] = [new(1001, true, RecordedA.WorldPosition)];
            session.Tick(3100);
            Check(!session.Active && session.PatrolMarkedDead == 0 && session.PatrolChecked == 0);
        }
    }

    private static void RecordedPatrolCombatPause()
    {
        var host = new Host();
        var missingTarget = new PatrolRecordedTarget(101, 10, 110, 0, 2001, "待核对怪", "地图10", 5, new(10, 10), new(500, 0, 0));
        host.PatrolTargets[101] = [missingTarget];
        var options = new PatrolOptions { RouteMode = PatrolRouteMode.RecordedPatrol, Mount = false, Takeoff = false, WaitMs = 3000 };
        var session = new PatrolSession(host);
        Check(session.Start(Array.Empty<PatrolRoute>(), options, 0));
        session.Tick(0); session.Tick(100);
        host.Context = host.Context with { Position = new(500, 22, 0) }; // Hovering 22m above recorded ground point
        session.Tick(200);
        Check(session.State == PatrolState.Scanning);
        // Enter combat during verification wait: must pause and NOT mark missing even after 150s in combat
        host.Context = host.Context with { InCombat = true };
        session.Tick(500);
        Check(session.State == PatrolState.PausedCombat && session.Active && host.MarkedDead.Count == 0);
        session.Tick(150000);
        Check(session.State == PatrolState.PausedCombat && session.Active && host.MarkedDead.Count == 0);
        // Leave combat: resumes, waits full duration, then marks missing dead
        host.Context = host.Context with { InCombat = false };
        session.Tick(151000);
        Check(session.State == PatrolState.PreparingMove);
        session.Tick(151500);
        Check(session.State == PatrolState.Scanning && host.MarkedDead.Count == 0);
        session.Tick(154500);
        Check(session.State == PatrolState.Completed && host.MarkedDead.SequenceEqual(new uint[] { 2001 }));
    }

    private static void PresetCombatPauseResume()
    {
        var host = new Host();
        var session = new PatrolSession(host);
        Check(session.Start([Route(10, 100, 200)], PresetOptions(recheck: false), 0));
        session.Tick(0); session.Tick(100);
        Check(session.State == PatrolState.Moving && host.Navigating);
        // Aggro mob: stops navigation and pauses instead of terminating
        host.Context = host.Context with { InCombat = true };
        session.Tick(200);
        Check(session.State == PatrolState.PausedCombat && session.Active && !host.Navigating && host.Stops == 1);
        // Stay in combat for 5 minutes: no timeout
        session.Tick(300200);
        Check(session.State == PatrolState.PausedCombat && session.Active);
        // Leave combat: automatically resumes and finishes patrol
        host.Context = host.Context with { InCombat = false };
        long now = 301000;
        for (var i = 0; i < 30 && session.Active; i++)
        {
            session.Tick(now);
            if (session.State == PatrolState.Moving) host.Context = host.Context with { Position = host.LastTarget };
            now += 1100;
        }
        Check(session.State == PatrolState.Completed);
    }

    private static void DRCoverageCombatPauseResume()
    {
        var host = new Host();
        var options = new PatrolOptions
        {
            RouteMode = PatrolRouteMode.DRCoverage,
            RankA = true,
            RankB = false,
            Mount = true,
            Takeoff = true,
            UseRecordedHunts = false,
            RecheckMissingOnce = false,
        };
        var session = new PatrolSession(host);
        Check(session.Start([Route(10, 100, 700)], options, 0));
        long now = 0;
        for (; now <= 5000 && session.State != PatrolState.Moving; now += 100) session.Tick(now);
        Check(session.State == PatrolState.Moving && session.CompletedPoints == 1 && host.Navigating);
        // Pull aggro mid-flight: stops movement, preserves covered point count, never releases coverage lease
        host.Context = host.Context with { InCombat = true };
        session.Tick(now += 100);
        Check(session.State == PatrolState.PausedCombat && session.Active && !host.Navigating && session.CompletedPoints == 1 && host.Ends == 0);
        // Long fight does not time out
        session.Tick(now += 250000);
        Check(session.State == PatrolState.PausedCombat && session.Active && host.Ends == 0);
        // Leave combat: resumes and finishes remaining point
        host.Context = host.Context with { InCombat = false };
        var sawResumeMove = false;
        for (var i = 0; i < 60 && session.Active; i++)
        {
            now += 200;
            session.Tick(now);
            if (session.State == PatrolState.Moving)
            {
                sawResumeMove = true;
                host.Context = host.Context with { Position = host.LastTarget };
            }
        }
        Check(session.State == PatrolState.Completed && sawResumeMove && host.Ends == 1);
    }

    private static void TrainManagerPatrolPersistence()
    {
        using var dir = new TemporaryDirectory();
        var file = Path.Combine(dir.Path, "HuntTrain.json");
        var world = new HuntTrainWorld(101, "A服", "测试大区", 0);
        using (var manager = new TrainManager(NullGui.Instance, NullGui.Instance, file, () => world))
        {
            var mob = new HuntTrainMob("荒野怪", 13400, 1190, 860, 0, "夏劳尼荒野", new(12.3f, 14.5f), DateTime.UtcNow, false, 101, "A服", "测试大区", new(-624, 30, -244));
            manager.AddMob(mob);
            manager.RecordTrain = true;
            manager.RecordingSuppressed = true;
            manager.RecordScannedLivingMob(new FakeNpc(13401, new(-200, 10, 170)), 1190, 860, 0, "夏劳尼荒野", 100);
            Check(manager.RecordTrain && !manager.CanRecord && manager.GetTrainRecords(101).Count == 1);
            manager.RecordingSuppressed = false;
            Check(manager.CanRecord);
            manager.RecordTrain = false;
            var marked = manager.MarkPatrolMissingDead(101, 13400, 1190, 860, 0);
            Check(marked != null && marked.Dead);
            Check(manager.GetTrainRecords(101).Count == 1, "Marking missing patrol target dead must preserve the record without deleting");
            Check(manager.MarkPatrolMissingDead(101, 13400, 1190, 860, 0) == null, "Already-dead record should not be marked twice");

            var observed = new FakeNpc(13400, new(-400, 10, 290));
            manager.RecordScannedLivingMob(observed, 1190, 860, 0, "夏劳尼荒野", 100);
            manager.RecordScannedLivingMob(new FakeNpc(13401, new(-200, 10, 170)), 1190, 860, 0, "夏劳尼荒野", 100);
            Check(manager.GetTrainRecords(101).Count == 1);
            Check(marked!.Dead && marked.WorldPosition == new Vector3(-624, 30, -244));
            manager.RecordTrain = true;
            manager.RecordScannedLivingMob(observed, 1190, 860, 0, "夏劳尼荒野", 100);
            var revived = manager.GetTrainRecords(101).Single();
            Check(!revived.Dead && revived.WorldPosition == new Vector3(-400, 10, 290));
        }

        using var reloaded = new TrainManager(NullGui.Instance, NullGui.Instance, file, () => world);
        Check(reloaded.GetTrainRecords(101).Count == 1 && !reloaded.GetTrainRecords(101)[0].Dead);
    }

    private static void ConfigPersistence()
    {
        var defaults = JsonConvert.DeserializeObject<Configuration>("{}")!;
        Check(defaults.HuntFinderRecheckMissingOnce);
        defaults.HuntFinderRouteMode = PatrolRouteMode.RecordedPatrol;
        defaults.HuntFinderRecheckMissingOnce = false;
        var roundTrip = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(defaults))!;
        Check(roundTrip.HuntFinderRouteMode == PatrolRouteMode.RecordedPatrol && !roundTrip.HuntFinderRecheckMissingOnce);
    }

    private static void ConsecutiveCompleteMapsSkipInSingleTick()
    {
        var host = new Host();
        host.Context = host.Context with { Territory = 9, Map = 109 };
        host.RecordedByMap[(101, 10)] = [new PatrolDetection(1, true), new PatrolDetection(2, true)];
        host.RecordedByMap[(101, 11)] = [new PatrolDetection(3, true), new PatrolDetection(4, true)];
        host.RecordedByMap[(101, 12)] = [new PatrolDetection(5, true)];

        var session = new PatrolSession(host);
        Check(session.Start([Route(10, 100), Route(11, 200), Route(12, 300)], PresetOptions(recheck: false), 0));
        session.Tick(0);
        Check(session.CurrentRoute?.TerritoryId == 12, $"Expected single tick to skip maps 10 & 11 directly to 12, got {session.CurrentRoute?.TerritoryId}");
        Check(host.TeleportedTerritories.SequenceEqual(new uint[] { 12 }), "Expected immediate teleport to map 12 on the same tick");
    }

    private static void RecordedPatrolTerritoryFilter()
    {
        var host = new Host();
        host.Context = host.Context with { Territory = 10, Map = 110, Position = new(0, 0, 0) };
        host.PatrolTargets[101] =
        [
            new(101, 10, 110, 0, 1001, "目标A", "地图10", 5, new(10, 10), new(20, 0, 0)),
            new(101, 11, 111, 0, 1002, "目标B", "地图11", 5, new(12, 12), new(25, 0, 0)),
        ];
        var session = new PatrolSession(host);
        var options = new PatrolOptions
        {
            RouteMode = PatrolRouteMode.RecordedPatrol,
            Mount = false,
            Takeoff = false,
            WaitMs = 3000,
            TerritoryFilter = new HashSet<uint> { 10 },
        };
        Check(session.Start(Array.Empty<PatrolRoute>(), options, 0));
        Check(session.PatrolTotal == 1, $"Expected only 1 target in filtered territory, got {session.PatrolTotal}");
        session.Tick(100);
        host.Context = host.Context with { Position = new(20, 0, 0) };
        session.Tick(200);
        session.Tick(3300);
        Check(session.State == PatrolState.Completed, $"Expected completed patrol, got {session.State}");
        Check(session.PatrolMarkedDead == 1 && host.MarkedDead.SequenceEqual(new uint[] { 1001 }),
            "Only the filtered map target should be checked and marked");
        Check(!host.TeleportedTerritories.Contains(11u), "Unselected map 11 must never be visited");
    }

    private static void ManualPauseAndResume()
    {
        var host = new Host();
        host.Context = host.Context with { Territory = 10, Map = 110, Position = Vector3.Zero };
        var session = new PatrolSession(host);
        Check(session.Start([Route(10, 200f)], PresetOptions(recheck: false), 0));
        session.Tick(100);
        session.Tick(200);
        Check(session.State == PatrolState.Moving && host.Navigating, "Session should be actively navigating");
        Check(session.Pause(300) && session.Paused && session.State == PatrolState.PausedManual && !host.Navigating,
            "Manual pause must stop navigation immediately");
        // Stay paused well beyond the normal 120s step deadline without timing out.
        session.Tick(300_000);
        Check(session.Paused && session.Active, "Manual pause must not time out");
        Check(session.Resume(300_100) && !session.Paused && session.State == PatrolState.PreparingMove,
            "Resume must restore movement preparation");
        session.Tick(300_200);
        Check(session.State == PatrolState.Moving && host.Navigating, "Resumed session must continue navigating");
        host.Context = host.Context with { Position = new(200, 0, 0) };
        host.ScanByMap[10] = [new PatrolDetection(1, true), new PatrolDetection(2, true)];
        session.Tick(300_300);
        Check(session.State == PatrolState.Completed, $"Expected completed after resume, got {session.State}");
    }

    private static void HuntTrainMobCloneDeepCopiesTriggers()
    {
        var original = new HuntTrainMob("内尤佐提", 13406, 1188, 862, 0, "亚克特尔树海", new(12.3f, 23.4f), DateTime.UtcNow, false, 1183, "银泪湖", "豆豆柴");
        original.SetTriggers([new HuntTrigger("甲", 1183, "银泪湖"), new HuntTrigger("乙", 1186, "太阳海岸")]);
        var copy = original.Clone();
        copy.Dead = true;
        copy.SetTriggers([new HuntTrigger("丙", 1183, "银泪湖")]);
        Check(!original.Dead && original.TriggerLabel == "甲@银泪湖、乙@太阳海岸",
            "Mutating cloned HuntTrainMob must never affect original record or trigger list");
    }

    private static void DeathMonitorShortCircuitSafety()
    {
        var monitor = new HuntDeathMonitor();
        var zoneA = new PatrolContext(101, 10, 110, 0, new(100, 0, 0), true, true, false, false);
        var zoneB = new PatrolContext(101, 11, 111, 0, new(100, 0, 0), true, true, false, false);
        var mob = new HuntTrainMob("A怪", 5001, 11, 111, 0, "地图11", new(10, 10), DateTime.UtcNow, false, 101, "A服", "测试", new(100, 0, 0));

        // Empty records and records in another zone must short-circuit without mutating dead state
        Check(!monitor.Update(zoneA, Array.Empty<HuntTrainMob>(), Array.Empty<HuntObservation>(), 1000));
        Check(!monitor.Update(zoneA, [mob], [new HuntObservation(5001, new(100, 0, 0), 0, 100)], 2000));
        Check(!mob.Dead);

        // Entering the matching zone with a corpse observation marks dead as expected
        Check(monitor.Update(zoneB, [mob], [new HuntObservation(5001, new(100, 0, 0), 0, 100)], 3000));
        Check(mob.Dead);
    }

    private sealed class NullGui : IChatGui, IGameGui
    {
        public static readonly NullGui Instance = new();
        public void Print(SeString _) { }
        public void OpenMapWithMapLink(MapLinkPayload _) { }
    }

    private sealed record FakeNpc(uint NameId, Vector3 Position) : IBattleNpc
    {
        public SeString Name => new() { TextValue = $"怪{NameId}" };
    }

    private sealed class Host : IPatrolHost
    {
        public PatrolContext Context { get; set; } = new(101, 10, 110, 0, Vector3.Zero, true, true, false, false);
        public bool Navigating { get; set; }
        public string NavigationMessage => "停止";
        public string WorldTravelError => string.Empty;
        public bool WorldTravelBusy { get; set; }
        public bool Recording;
        public bool PatrolRecording => Recording;
        public bool Suppressed { get; private set; }
        public void SuppressRecordingForVerification(bool active) => Suppressed = active;
        public List<(uint World, IReadOnlyList<PatrolRoute> Routes)> Preloaded { get; } = new();
        public Action<uint, IReadOnlyList<PatrolRoute>>? OnPreload;
        public List<HuntTrainMob> InstanceRecords { get; } = new();
        public void PreloadSonarA(uint worldId, IReadOnlyList<PatrolRoute> routes)
        {
            Check(Recording && Context.LoggedIn && Context.Ready && Context.World == worldId && !WorldTravelBusy);
            Preloaded.Add((worldId, routes));
            OnPreload?.Invoke(worldId, routes);
        }
        public List<bool> RecordingChanges { get; } = new();
        public void SetPatrolRecording(bool enabled)
        {
            Recording = enabled;
            RecordingChanges.Add(enabled);
        }
        public int Stops, Ends;
        public Vector3 LastTarget;
        public List<uint> ChangedWorlds = new();
        public List<uint> TeleportedTerritories = new();
        public List<uint> MovedTerritories = new();
        public Dictionary<uint, int> MovesByWorld = new();
        public Dictionary<(uint World, uint Territory), IReadOnlyList<PatrolDetection>> RecordedByMap = new();
        public Dictionary<uint, IReadOnlyList<PatrolDetection>> ScanByMap = new();
        public Dictionary<uint, IReadOnlyList<PatrolDetection>> CorpsesByMap = new();
        public Dictionary<uint, IReadOnlyList<PatrolRecordedTarget>> PatrolTargets = new();
        public List<uint> AliveConfirmed = new();
        public List<uint> MarkedDead = new();
        public bool RejectDeath;
        public List<(uint World, uint Id, bool Alive)> Results = new();

        public string WorldVisitProblem(HuntTrainWorld world) => string.Empty;
        public bool ChangeWorld(HuntTrainWorld world, out string error)
        { ChangedWorlds.Add(world.WorldID); WorldTravelBusy = true; error = string.Empty; return true; }
        public void AbortWorldTravel() => WorldTravelBusy = false;
        public void ArriveWorld(uint world)
        { WorldTravelBusy = false; Context = Context with { World = world, Ready = true, LoggedIn = true }; }

        public bool BeginCoverage(out string error) { error = string.Empty; return true; }
        public void EndCoverage() => Ends++;
        public bool BeginCoveragePath(PatrolRoute route, Vector3 destination) { LastTarget = destination; return true; }
        public List<Vector3>? TakeCoveragePath() => [LastTarget];
        public bool FollowCoveragePath(PatrolRoute route, List<Vector3> path)
        { LastTarget = path[^1]; Navigating = true; return true; }

        public bool Teleport(PatrolRoute route, out string error)
        {
            TeleportedTerritories.Add(route.TerritoryId);
            Context = Context with { Territory = route.TerritoryId, Map = route.MapId, Position = Vector3.Zero };
            error = string.Empty;
            return true;
        }

        public bool PrepareMount(bool mount, bool takeoff, out string message) { message = string.Empty; return true; }
        public bool Move(PatrolRoute route, PatrolPoint point, out Vector3 destination, out string error)
        {
            MovedTerritories.Add(route.TerritoryId);
            MovesByWorld[Context.World] = MovesByWorld.GetValueOrDefault(Context.World) + 1;
            destination = LastTarget = point.Position ?? new Vector3(point.MapPosition.X, 0, point.MapPosition.Y);
            Navigating = true;
            error = string.Empty;
            return true;
        }
        public void StopNavigation() { Stops++; Navigating = false; }
        public IReadOnlyList<PatrolDetection> Scan(bool rankA, bool rankB) =>
            ScanByMap.GetValueOrDefault(Context.Territory) ?? Array.Empty<PatrolDetection>();
        public IReadOnlyList<PatrolDetection> ScanCorpses(bool rankA) =>
            CorpsesByMap.GetValueOrDefault(Context.Territory) ?? Array.Empty<PatrolDetection>();
        public IReadOnlyList<PatrolDetection> RecordedDetections(uint worldId, PatrolRoute route, uint? instance, bool rankA, bool rankB) =>
            RecordedByMap.GetValueOrDefault((worldId, route.TerritoryId)) ?? InstanceRecords
                .Where(m => PatrolTravelPlanner.RecordedLivingHunt(m, worldId, route.TerritoryId, route.MapId, instance))
                .Select(m => new PatrolDetection(m.MobID, true)).ToArray();
        public IReadOnlyList<PatrolRecordedTarget> RecordedPatrolTargets(uint worldId, int expansionFilter) =>
            (PatrolTargets.GetValueOrDefault(worldId) ?? Array.Empty<PatrolRecordedTarget>())
            .Where(t => expansionFilter < 0 || t.Expansion == expansionFilter).ToArray();
        public bool ConfirmRecordedTargetAlive(PatrolRecordedTarget target, Vector3? livePosition) => Resolve(target, true);
        public bool MarkRecordedTargetDead(PatrolRecordedTarget target) => Resolve(target, false);
        private bool Resolve(PatrolRecordedTarget target, bool alive)
        {
            Check(Context.Ready && Context.LoggedIn && !Context.InCombat && !Context.Dead);
            Check((target.WorldId, target.TerritoryId, target.MapId, target.Instance) ==
                (Context.World, Context.Territory, Context.Map, Context.Instance));
            if (!alive && RejectDeath) return false;
            (alive ? AliveConfirmed : MarkedDead).Add(target.MobId);
            Results.Add((target.WorldId, target.MobId, alive));
            return true;
        }
    }
}
