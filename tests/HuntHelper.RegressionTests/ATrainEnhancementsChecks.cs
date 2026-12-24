using HuntHelper;
using HuntHelper.Gui.Native;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using Newtonsoft.Json;
using System.Numerics;

internal static class ATrainEnhancementsChecks
{
    public static readonly (string Name, Action Run)[] Tests =
    [
        ("A auto broadcaster fires 80% once, 30% next-station once, re-announces the same next station on kill, skips 80% if seen <= 30%, resets on full HP and honours opt-in toggle", AutoBroadcasterFlow),
        ("Traffic macro uses crystal flag without instance, direct spawn flag with instance, and new quick bar defaults persist", TrafficMacroAndQuickBarDefaults),
        ("Crystal offset stays beside aetheryte, clamps to map bounds, and new transfer/80% defaults never overwrite existing user macros", CrystalOffsetAndMacroDefaults),
        ("A all-world filter matches 7A, 6A, 5A, 4A, 65A and Other and feeds native menu items", AAllFilterMatchesAndMenu),
        ("A route optimizer orders same-zone mobs by crystal-aware shortest path, sorts instances ascending, locks on manual reorder and unlocks when emptied", ARouteOptimizationAndManualLock),
        ("Transfer macro target always resolves to the first living A-rank in the next world with version preference and wrap-around", TransferMacroTargetChecks),
        ("Auto teleport on zone clear defaults off, skips when same-zone mob remains, works standalone, and waits for kill follow-up macro", AutoTeleportOnZoneClearChecks),
    ];

    private static void Check(bool condition, string? message = null)
    {
        if (!condition) throw new Exception(message ?? "ATrainEnhancementsChecks assertion failed");
    }

    private static HuntTrainMob AMob(uint id, uint territory, uint instance, Vector2 pos, uint worldId = 101, string worldName = "红玉海", bool dead = false) =>
        new($"A怪{id}", id, territory, 100 + territory, instance, $"地图{territory}", pos,
            DateTime.UtcNow, dead, worldId, worldName, "猫小胖");

    private static void AutoBroadcasterFlow()
    {
        var enabled = false;
        var busy = false;
        uint targetMobId = 0;
        var mob1 = AMob(1001, 1187, 1, new(10, 10));
        var mob2 = AMob(1002, 1187, 1, new(25, 25));
        var queue = new List<HuntTrainMob> { mob1, mob2 };
        var live = new List<LiveAMobState> { new(1001, 79.0, false) };
        var calls80 = new List<(uint MobId, double Hp, bool IsTarget)>();
        var callsNext = new List<uint>();

        var broadcaster = new ATrainAutoBroadcaster(
            () => enabled,
            () => busy,
            () => true,
            () => (101, 1187, 1),
            () => queue,
            () => live,
            () => targetMobId,
            (mob, hp, isTarget) => calls80.Add((mob.MobID, hp, isTarget)),
            next => callsNext.Add(next.MobID));

        // Disabled by default: still tracks live HP for quick bar without sending.
        broadcaster.Tick(1000, force: true);
        Check(calls80.Count == 0 && callsNext.Count == 0, "must not fire while disabled");
        Check(Math.Abs((broadcaster.GetLiveHp(1187, 1001) ?? 0) - 79.0) < 0.01, "live HP should still be readable");

        // Enable: fires 80% once (not targeted).
        enabled = true;
        broadcaster.Tick(2000, force: true);
        Check(calls80.Count == 1 && calls80[0] == (1001, 79.0, false), "80% call should fire once");
        broadcaster.Tick(3000, force: true);
        Check(calls80.Count == 1, "80% call must not repeat");

        // Drop to 28%: fires next-station once while busy guard blocks duplicate ticks.
        live[0] = new(1001, 28.0, false);
        busy = true;
        broadcaster.Tick(4000, force: true);
        Check(callsNext.Count == 0, "busy macro queue pauses auto broadcast");
        busy = false;
        broadcaster.Tick(5000, force: true);
        Check(callsNext.Count == 1 && callsNext[0] == 1002, "30% should announce next living mob");
        broadcaster.Tick(6000, force: true);
        Check(callsNext.Count == 1, "30% must not repeat");

        // Reset back to full HP clears both flags and allows re-triggering.
        live[0] = new(1001, 100.0, false);
        broadcaster.Tick(7000, force: true);
        targetMobId = 1001;
        live[0] = new(1001, 25.0, false);
        broadcaster.Tick(8000, force: true);
        Check(calls80.Count == 1, "seeing <= 30% first after reset must skip 80% call");
        Check(callsNext.Count == 2 && callsNext[1] == 1002, "30% call should fire again after reset");

        // Turning off resets history and clears errors cleanly.
        enabled = false;
        broadcaster.Tick(9000, force: true);
        Check(broadcaster.LastStatus.Length == 0, "disabling resets status");

        // Live death callback fires even while auto-broadcast is disabled, once per mob, without sending next-station.
        var killed = new List<uint>();
        var killNexts = new List<uint>();
        var killWatcher = new ATrainAutoBroadcaster(
            () => false,
            () => false,
            () => true,
            () => (101, 1187, 1),
            () => queue,
            () => [new(1001, 0, true)],
            () => 0u,
            (_, _, _) => { },
            m => killNexts.Add(m.MobID),
            m => killed.Add(m.MobID));
        killWatcher.Tick(1000, force: true);
        killWatcher.Tick(2000, force: true);
        Check(killed.Count == 1 && killed[0] == 1001 && killNexts.Count == 0,
            "live death callback fires once while auto-broadcast is off without announcing");

        // Kill follow-up with 3 mobs: 80% -> 30% (mob2) -> kill mob1 (re-sends mob2, NOT mob3), even when busy at kill frame.
        var m1 = AMob(2001, 1187, 1, new(10, 10));
        var m2 = AMob(2002, 1187, 1, new(20, 20));
        var m3 = AMob(2003, 1187, 1, new(30, 30));
        var staleDead = AMob(2004, 1187, 1, new(5, 5), dead: true);
        var q3 = new List<HuntTrainMob> { staleDead, m1, m2, m3 };
        var live3 = new List<LiveAMobState> { new(2004, 0, true), new(2001, 75.0, false) };
        var sent80_3 = new List<uint>();
        var sentNext_3 = new List<uint>();
        var mapSwitched_3 = new List<uint>();
        var busy3 = false;
        var b3 = new ATrainAutoBroadcaster(
            () => true,
            () => busy3,
            () => true,
            () => (101, 1187, 1),
            () => q3,
            () => live3,
            () => 0u,
            (mob, _, _) => sent80_3.Add(mob.MobID),
            next => sentNext_3.Add(next.MobID),
            dead => dead.Dead = true,
            next => mapSwitched_3.Add(next.MobID));

        b3.Tick(1000, force: true);
        Check(sent80_3.SequenceEqual([2001u]) && sentNext_3.Count == 0 && mapSwitched_3.Count == 0, "m1 80% fires once and stale corpse is ignored");
        live3[1] = new(2001, 25.0, false);
        b3.Tick(2000, force: true);
        Check(sentNext_3.SequenceEqual([2002u]) && mapSwitched_3.Count == 0, "m1 30% sends m2 without switching map yet");

        // Busy during kill tick: m1 is marked dead immediately, map switches to m2 immediately,
        // and m2 follow-up sends immediately once reward notification arrives (and unbusy).
        busy3 = true;
        live3[1] = new(2001, 0, true);
        b3.Tick(3000, force: true);
        Check(m1.Dead && b3.HasPendingKillReward && sentNext_3.SequenceEqual([2002u]) && mapSwitched_3.SequenceEqual([2002u]),
            "m1 kill marks dead and switches map to m2 immediately while macro follow-up awaits reward");
        Check(ATrainAutoBroadcaster.IsHuntRewardMessage("获得了40点魔物狩猎的战利品。") &&
              ATrainAutoBroadcaster.IsHuntRewardMessage("获得了30点美学神典石。") &&
              ATrainAutoBroadcaster.IsHuntRewardMessage("获得了100点兵团徽章。") &&
              ATrainAutoBroadcaster.IsHuntRewardMessage("获得了100点同盟徽章。") &&
              !ATrainAutoBroadcaster.IsHuntRewardMessage("你好"), "reward message matcher");
        b3.NotifyKillReward(3600);
        busy3 = false;
        b3.Tick(3600);
        Check(sentNext_3.SequenceEqual([2002u, 2002u]) && mapSwitched_3.SequenceEqual([2002u]),
            "kill follow-up re-sends m2 (NOT m3) immediately after reward without waiting 250ms poll");
        b3.Tick(5000, force: true);
        Check(sentNext_3.SequenceEqual([2002u, 2002u]) && mapSwitched_3.SequenceEqual([2002u]), "kill follow-up does not repeat");

        // HuntDeathMonitor pre-marking m2 dead before broadcaster sees live death still re-sends m3 via fallback delay when no reward line arrives.
        live3.Clear();
        live3.Add(new(2002, 70.0, false));
        b3.Tick(6000, force: true);
        live3[0] = new(2002, 20.0, false);
        b3.Tick(7000, force: true);
        Check(sentNext_3.SequenceEqual([2002u, 2002u, 2003u]) && mapSwitched_3.SequenceEqual([2002u]), "m2 30% sends m3");
        m2.Dead = true; // simulate HuntDeathMonitor setting Dead slightly before broadcaster tick
        live3[0] = new(2002, 0, true);
        b3.Tick(8000, force: true);
        Check(sentNext_3.SequenceEqual([2002u, 2002u, 2003u]) && mapSwitched_3.SequenceEqual([2002u, 2003u]),
            "pre-marked death switches map immediately and waits for reward/fallback");
        b3.Tick(8000 + ATrainAutoBroadcaster.KillFallbackDelayMs - 1, force: true);
        Check(sentNext_3.SequenceEqual([2002u, 2002u, 2003u]), "fallback delay has not elapsed yet");
        b3.Tick(8000 + ATrainAutoBroadcaster.KillFallbackDelayMs, force: true);
        Check(sentNext_3.SequenceEqual([2002u, 2002u, 2003u, 2003u]) && mapSwitched_3.SequenceEqual([2002u, 2003u]),
            "pre-marked death re-sends m3 after fallback delay when no reward seen");

        // Last living mob killed sends nothing extra and does not switch map.
        live3[0] = new(2003, 0, true);
        b3.Tick(12000, force: true);
        Check(m3.Dead && sentNext_3.Count == 4 && mapSwitched_3.Count == 2, "last living mob killed emits no extra next-station or map switch");
    }

    private static void AutoTeleportOnZoneClearChecks()
    {
        var cfg = new Configuration();
        Check(!cfg.ATrainAutoTeleportOnZoneClear, "auto teleport on zone clear defaults off");
        cfg.ATrainAutoTeleportOnZoneClear = true;
        var reloaded = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(cfg))!;
        Check(reloaded.ATrainAutoTeleportOnZoneClear, "auto teleport on zone clear persists");

        // 1. Standalone mode (auto-broadcast OFF, auto-teleport ON): zero shouts, skips first mob of 2, teleports after second mob.
        var m1 = AMob(5001, 1187, 0, new(10, 10));
        var m2 = AMob(5002, 1187, 0, new(14, 14));
        var m3 = AMob(5003, 1188, 0, new(20, 20));
        var q = new List<HuntTrainMob> { m1, m2, m3 };
        var live = new List<LiveAMobState> { new(5001, 100, false), new(5002, 100, false) };
        var shouts = 0;
        var teleports = new List<uint>();
        var b1 = new ATrainAutoBroadcaster(
            () => false, () => false, () => true,
            () => (101, 1187, 0), () => q, () => live, () => 0u,
            (_, _, _) => shouts++, _ => shouts++,
            dead => dead.Dead = true,
            null,
            () => true,
            next => teleports.Add(next.MobID));

        live[0] = new(5001, 0, true);
        b1.Tick(1000, force: true);
        Check(m1.Dead && shouts == 0 && teleports.Count == 0, "killing first mob of a 2-mob zone must not teleport");

        live[1] = new(5002, 0, true);
        b1.Tick(2000, force: true);
        Check(m2.Dead && shouts == 0 && teleports.SequenceEqual([5003u]), "clearing the zone teleports immediately to next map in standalone mode");

        // Last living mob on the server does not trigger teleport.
        var curTerr = 1188u;
        var liveLast = new List<LiveAMobState> { new(5003, 0, true) };
        var lastTeleports = new List<uint>();
        var bLast = new ATrainAutoBroadcaster(
            () => false, () => false, () => true,
            () => (101, curTerr, 0), () => q, () => liveLast, () => 0u,
            (_, _, _) => { }, _ => { },
            dead => dead.Dead = true,
            null,
            () => true,
            next => lastTeleports.Add(next.MobID));
        bLast.Tick(3000, force: true);
        Check(m3.Dead && lastTeleports.Count == 0, "killing last mob on the world must not teleport");

        // 2. Combined mode (auto-broadcast ON + auto-teleport ON): waits for kill follow-up macro and busy flag to clear before teleporting.
        var z1 = AMob(6001, 1187, 0, new(10, 10));
        var z2 = AMob(6002, 1188, 0, new(20, 20));
        var q2 = new List<HuntTrainMob> { z1, z2 };
        var live2 = new List<LiveAMobState> { new(6001, 70, false) };
        var events = new List<string>();
        var busy = false;
        var b2 = new ATrainAutoBroadcaster(
            () => true, () => busy, () => true,
            () => (101, 1187, 0), () => q2, () => live2, () => 0u,
            (_, _, _) => events.Add("80"),
            next => { events.Add($"next:{next.MobID}"); busy = true; },
            dead => dead.Dead = true,
            next => events.Add($"map:{next.MobID}"),
            () => true,
            next => events.Add($"tp:{next.MobID}"));

        b2.Tick(1000, force: true);
        Check(events.SequenceEqual(["80"]), "combined mode emits 80% call");
        busy = false;
        live2[0] = new(6001, 0, true);
        b2.Tick(2000, force: true);
        Check(z1.Dead && events.SequenceEqual(["80", "map:6002"]),
            "combined mode holds teleport until kill follow-up macro fires");

        b2.NotifyKillReward(2300);
        b2.Tick(2300);
        Check(events.SequenceEqual(["80", "map:6002", "next:6002"]),
            "combined mode waits while macro sender is still busy after submitting follow-up");

        busy = false;
        b2.Tick(2550, force: true);
        Check(events.SequenceEqual(["80", "map:6002", "next:6002", "tp:6002"]),
            "combined mode fires teleport right after follow-up macro finishes");
    }

    private static void TrafficMacroAndQuickBarDefaults()
    {
        var cfg = new Configuration();
        Check(!cfg.EnableTrafficMacro, "traffic macro defaults off");
        Check(Math.Abs(cfg.WindowBgOpacity - 0.94f) < 0.001f, "window bg default opacity");
        Check(cfg.QuickBarMacroIds.Count == 0, "quick bar macro dock starts empty");
        Check(HuntPointMacroSettings.DefaultTrafficMacro == "/sh 在这里<flag>取景一下，等等库啵！", "traffic macro text");

        var noInst = AMob(3001, 1187, 0, new(12f, 18f));
        var withInst = AMob(3002, 1187, 2, new(12f, 18f));
        var tplNoInst = HuntPointMacroSettings.DefaultTrafficMacro.Replace("<flag>", "<水晶坐标>", StringComparison.OrdinalIgnoreCase);
        var builtNoInst = HuntPointChatDelivery.Build(HuntPointMacro.Expand(tplNoInst, noInst, "A", 102));
        var builtInst = HuntPointChatDelivery.Build(HuntPointMacro.Expand(HuntPointMacroSettings.DefaultTrafficMacro, withInst, "A", 102));
        Check(builtNoInst.Single().UsesCrystalFlag, "non-instanced traffic macro uses crystal flag");
        Check(builtInst.Single().UsesFlag && !builtInst.Single().UsesCrystalFlag, "instanced traffic macro uses spawn flag");

        cfg.QuickBarMacroIds.Add("abc");
        cfg.WindowBgOpacity = 0.65f;
        cfg.EnableTrafficMacro = true;
        var reloaded = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(cfg))!;
        Check(reloaded.EnableTrafficMacro && Math.Abs(reloaded.WindowBgOpacity - 0.65f) < 0.001f &&
              reloaded.QuickBarMacroIds.SequenceEqual(["abc"]), "quick bar settings round-trip");
    }

    private static void CrystalOffsetAndMacroDefaults()
    {
        var crystal = new Vector2(20f, 20f);
        var mob = new Vector2(30f, 20f);
        var offset = HuntPointMacro.OffsetNearAetheryte(crystal, mob);
        Check(Math.Abs(offset.X - 20.45f) < 0.01f && Math.Abs(offset.Y - 20f) < 0.01f, "offsets 0.45 toward mob");

        var samePoint = HuntPointMacro.OffsetNearAetheryte(crystal, crystal);
        Check(Math.Abs(Vector2.Distance(crystal, samePoint) - 0.45f) < 0.01f, "zero vector falls back to default offset");

        var clamped = HuntPointMacro.OffsetNearAetheryte(new(40.9f, 1.05f), new(50f, -5f));
        Check(clamped.X <= 41.0f && clamped.Y >= 1.0f, "offset clamps within [1, 41]");

        // Verify defaults include PUA glyphs requested by the user and expand properly.
        Check(HuntPointMacroSettings.DefaultAAuto80Call.Contains("\uE034") &&
              HuntPointMacroSettings.DefaultAAuto80Call.Contains("\uE071") &&
              HuntPointMacroSettings.DefaultAAuto80Call.Contains("<t>") &&
              HuntPointMacroSettings.DefaultAAuto80Call.Contains("<targethpp>"), "80% default template glyphs");

        Check(HuntPointMacroSettings.DefaultTransferMacroText.Contains("<水晶坐标>") &&
              HuntPointMacroSettings.DefaultTransferMacroText.Contains("下一站\uE034【<服务器>】<水晶坐标>\uE034") &&
              HuntPointMacroSettings.DefaultTransferMacroText.Contains("\uE034约5分钟后发车\uE034"), "transfer default text");
        Check(SSMinionCatalog.DefaultBossMacro == "/sh \uE083\uE083<名字>位置<flag>", "SS boss macro keeps double star glyph");

        var sampleMob = AMob(2001, 1187, 1, new(15f, 18f));
        var transferLines = HuntPointChatDelivery.Build(HuntPointMacro.Expand(HuntPointMacroSettings.DefaultTransferMacroText, sampleMob, "A", 102));
        Check(transferLines.Count == 2 && transferLines[0].UsesCrystalFlag && transferLines[0].UsesFlag && !transferLines[1].UsesCrystalFlag,
            "transfer macro flags first line with crystal flag");

        var mixedLines = HuntPointChatDelivery.Build(HuntPointMacro.Expand(
            "/sh 怪<flag>\n/sh 水晶<大水晶坐标>\n/sh 别名<水晶flag>", sampleMob, "A", 102));
        Check(mixedLines.Count == 3 &&
              mixedLines[0].UsesFlag && !mixedLines[0].UsesCrystalFlag &&
              mixedLines[1].UsesCrystalFlag &&
              mixedLines[2].UsesCrystalFlag, "mixed flag tokens stay separated per line");

        // Fresh install gets updated transfer macro.
        var freshCfg = new Configuration();
        freshCfg.PointMacros.UpgradeLegacyDefaults(isFreshInstall: true);
        var seededTransfer = freshCfg.PointMacros.Custom.Single(m => m.Id == HuntPointMacroSettings.DefaultTransferMacroId);
        Check(seededTransfer.Text == HuntPointMacroSettings.DefaultTransferMacroText, "fresh install gets new transfer macro");

        // Legacy user upgrading to v5 gets the built-in 转站宏 force-updated to the dynamic <水晶坐标> template once.
        const string legacyJson = """
        {
          "PointMacros": {
            "DefaultsVersion": 3,
            "Custom": [
              { "Id": "e7ea70faab5f49dbb23af0754eb80b2b", "Name": "转站宏", "Text": "/sh 我的旧转站<flag>" }
            ],
            "Collection": ["e7ea70faab5f49dbb23af0754eb80b2b"]
          }
        }
        """;
        var oldCfg = JsonConvert.DeserializeObject<Configuration>(legacyJson)!;
        Check(oldCfg.PointMacros.UpgradeLegacyDefaults(isFreshInstall: false));
        Check(oldCfg.PointMacros.DefaultsVersion == 5);
        Check(oldCfg.PointMacros.Custom.Single().Text == HuntPointMacroSettings.DefaultTransferMacroText, "v5 force-updates transfer macro once");
        // Subsequent edits after v5 are preserved.
        oldCfg.PointMacros.Custom.Single().Text = "/sh 升级后再改<水晶坐标>";
        Check(!oldCfg.PointMacros.UpgradeLegacyDefaults(isFreshInstall: false));
        Check(oldCfg.PointMacros.Custom.Single().Text == "/sh 升级后再改<水晶坐标>", "edits after v5 stay untouched");
        Check(oldCfg.ATrainAutoBroadcast == false && oldCfg.ClickCoordOpensMap == true && oldCfg.ShowQuickBar == false,
            "new settings defaults match specification");
        var quickBarSavedJson = """{"ShowQuickBar": true, "SRankTrain": {"ShowQuickBar": true}}""";
        var quickBarCfg = JsonConvert.DeserializeObject<Configuration>(quickBarSavedJson)!;
        Check(!quickBarCfg.ShowQuickBar && !quickBarCfg.SRankTrain.ShowQuickBar,
            "quick bar never auto-opens on restart even if older config stored true");
        quickBarCfg.ShowQuickBar = true;
        quickBarCfg.SRankTrain.ShowQuickBar = true;
        var reserialized = JsonConvert.SerializeObject(quickBarCfg);
        Check(!reserialized.Contains("ShowQuickBar", StringComparison.Ordinal),
            "quick bar open state is session-only and not persisted");
    }

    private static void AAllFilterMatchesAndMenu()
    {
        var all = new List<HuntTrainMob>
        {
            AMob(71, 1187, 1, new(10, 10)),
            AMob(72, 1188, 1, new(11, 11)),
            AMob(61, 956, 1, new(12, 12)),
            AMob(51, 813, 1, new(13, 13)),
            AMob(41, 612, 1, new(14, 14)),
            AMob(31, 397, 1, new(15, 15)),
        };
        static int? VersionOf(HuntTrainMob m) => (m.MobID / 10) switch
        {
            7 => 7,
            6 => 6,
            5 => 5,
            4 => 4,
            3 => 3,
            _ => null,
        };
        Check(ATrainAllFilterHelper.CountMatches(all, VersionOf, ATrainAllFilter.All) == 6);
        Check(ATrainAllFilterHelper.CountMatches(all, VersionOf, ATrainAllFilter.V7A) == 2);
        Check(ATrainAllFilterHelper.CountMatches(all, VersionOf, ATrainAllFilter.V6A) == 1);
        Check(ATrainAllFilterHelper.CountMatches(all, VersionOf, ATrainAllFilter.V5A) == 1);
        Check(ATrainAllFilterHelper.CountMatches(all, VersionOf, ATrainAllFilter.V4A) == 1);
        Check(ATrainAllFilterHelper.CountMatches(all, VersionOf, ATrainAllFilter.V65A) == 2);
        Check(ATrainAllFilterHelper.CountMatches(all, VersionOf, ATrainAllFilter.Other) == 1);
        Check(ATrainAllFilterHelper.ChipLabel(ATrainAllFilter.V65A) == "全部·65A");

        var tabs = ATrainAllFilterHelper.AllValues
            .Select(f => new NativeTrainTab((uint)f, $"{ATrainAllFilterHelper.Label(f)} ({ATrainAllFilterHelper.CountMatches(all, VersionOf, f)})", f == ATrainAllFilter.V65A))
            .ToArray();
        var menu = NativeTrainMenus.SAllFilter(uint.MaxValue, tabs);
        Check(menu.Count == 7 && menu.All(c => c.Request.Action == NativeTrainAction.AllFilter));
    }

    private static void ARouteOptimizationAndManualLock()
    {
        // Crystal at (5, 5). Mob A at (25, 5) far east, Mob B at (7, 5) close to crystal, Mob C at (9, 5).
        // Optimal open route starting from crystal is B -> C -> A (cost 2 + 2 + 16 = 20), not A -> B -> C.
        var list = new List<HuntTrainMob>
        {
            AMob(1, 1187, 1, new(25, 5)),
            AMob(2, 1187, 1, new(9, 5)),
            AMob(3, 1187, 1, new(7, 5)),
        };
        var changed = ARankMapOrder.OptimizeZoneRoutes(list, _ => [new(5, 5)]);
        Check(changed, "optimizer should reorder A -> C -> B");
        Check(list.Select(m => m.MobID).SequenceEqual(new uint[] { 3, 2, 1 }), "expected B -> C -> A shortest route");

        // Same map insertion keeps instances ascending.
        var instList = new List<HuntTrainMob> { AMob(10, 1187, 2, new(10, 10)) };
        var idx = ARankMapOrder.InsertionIndex(instList, AMob(11, 1187, 1, new(12, 12)));
        Check(idx == 0, "instance 1 must insert before instance 2");

        // TrainManager integration: auto-optimize until manual reorder locks the world, unlock after clear.
        var dir = Path.Combine(Path.GetTempPath(), "hht-aroute-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "train.json");
            var manualWorlds = new HashSet<uint>();
            var saves = 0;
            using var mgr = new TrainManager(StubHost.Instance, StubHost.Instance, path,
                () => new HuntTrainWorld(101, "红玉海", "猫小胖", 0), _ => true, defaultARankMapOrder: true)
            {
                ManualOrderWorlds = manualWorlds,
                ManualOrderChanged = () => saves++,
                RouteCrystalPoints = _ => [new(5, 5)],
            };
            mgr.RecordTrain = true;
            mgr.AddMob(AMob(1, 1187, 1, new(25, 5)));
            mgr.AddMob(AMob(2, 1187, 1, new(9, 5)));
            mgr.AddMob(AMob(3, 1187, 1, new(7, 5)));
            Check(mgr.GetTrainRecords(101).Select(m => m.MobID).SequenceEqual(new uint[] { 3, 2, 1 }),
                "auto route should optimize on insert");

            // Manual swap locks world 101.
            mgr.SwapTrainMobs(0, 2);
            Check(manualWorlds.Contains(101) && saves == 1, "manual swap locks world order");
            var afterSwap = mgr.GetTrainRecords(101).Select(m => m.MobID).ToArray();
            Check(afterSwap.SequenceEqual(new uint[] { 1, 2, 3 }), "swap applied");

            // Inserting a new mob must NOT reorder the locked world.
            mgr.AddMob(AMob(4, 1187, 1, new(6, 5)));
            Check(mgr.GetTrainRecords(101)[0].MobID == 1, "locked world preserves manual leading mob");

            // Deleting the world clears manual lock so future recordings optimize again.
            Check(mgr.DeleteWorld(101));
            Check(!manualWorlds.Contains(101), "DeleteWorld unlocks manual order");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TransferMacroTargetChecks()
    {
        var w1Dead = AMob(71, 1187, 1, new(10, 10), worldId: 101, worldName: "水晶塔", dead: true);
        var w1Live = AMob(72, 1187, 1, new(12, 12), worldId: 101, worldName: "水晶塔", dead: false);
        var w2AllDead = AMob(73, 1187, 1, new(14, 14), worldId: 102, worldName: "银泪湖", dead: true);
        var w3SixA = AMob(61, 956, 1, new(15, 15), worldId: 103, worldName: "太阳海岸", dead: false);
        var w3SevenA = AMob(74, 1187, 1, new(16, 16), worldId: 103, worldName: "太阳海岸", dead: false);
        var w4SevenA = AMob(75, 1188, 1, new(17, 17), worldId: 104, worldName: "伊修加德", dead: false);
        var ordered = new List<HuntTrainMob> { w1Dead, w1Live, w2AllDead, w3SixA, w3SevenA, w4SevenA };

        static int? Ver(HuntTrainMob m) => (int)(m.MobID / 10);

        // From w1 (viewing 7A): skips dead w2, picks w3's first living 7A (not w3's 6A).
        var fromW1V7 = TrainVersionFilter.FindNextWorldFirstLiving(ordered, 101, m => Ver(m) == 7);
        Check(fromW1V7 != null && fromW1V7.WorldID == 103 && fromW1V7.MobID == 74, "picks next world's first living 7A");

        // From w1 (no version filter): skips dead w2, picks w3's first living mob regardless of version.
        var fromW1Any = TrainVersionFilter.FindNextWorldFirstLiving(ordered, 101);
        Check(fromW1Any != null && fromW1Any.WorldID == 103 && fromW1Any.MobID == 61, "picks next world's first living mob when unfiltered");

        // From w4 (last world): wraps around to w1's first living 7A.
        var fromW4Wrap = TrainVersionFilter.FindNextWorldFirstLiving(ordered, 104, m => Ver(m) == 7);
        Check(fromW4Wrap != null && fromW4Wrap.WorldID == 101 && fromW4Wrap.MobID == 72, "wraps around to first living world");

        // From w3 (viewing 6A): no other world has 6A, falls back to w4's first living A-rank.
        var fallback = TrainVersionFilter.FindNextWorldFirstLiving(ordered, 103, m => Ver(m) == 6);
        Check(fallback != null && fallback.WorldID == 104 && fallback.MobID == 75, "falls back to next living world when no world matches version");

        // Single world only: returns null rather than selecting the current world.
        Check(TrainVersionFilter.FindNextWorldFirstLiving([w1Dead, w1Live], 101, m => Ver(m) == 7) == null,
            "returns null when no other world has living mobs");
    }

    private sealed class StubHost : Dalamud.Plugin.Services.IChatGui, Dalamud.Plugin.Services.IGameGui
    {
        public static readonly StubHost Instance = new();
        public void Print(Dalamud.Game.Text.SeStringHandling.SeString _) { }
        public void OpenMapWithMapLink(Dalamud.Game.Text.SeStringHandling.Payloads.MapLinkPayload _) { }
    }
}
