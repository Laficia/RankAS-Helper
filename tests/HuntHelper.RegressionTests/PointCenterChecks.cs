using System.Net;
using System.Net.Http;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Dalamud.Plugin.Services;
using HuntHelper;
using HuntHelper.Managers;
using HuntHelper.Managers.Automation;
using HuntHelper.Utilities;

internal static class PointCenterChecks
{
    public static readonly (string Name, Action Run)[] Tests =
    [
        ("BearRiftWindow computes progress percent, forced status and maintenance cycle durations", RiftTriggerProgress),
        ("Bear-first dual-source engine prioritizes Bear, enforces polite rate-limit reserve and falls back to Nest cleanly", BearFirstDualSourceAndRateLimit),
        ("Dual-source intersection narrows Bear multi-point worlds via Nest and falls back to Bear on disjoint conflict", DualSourceCrossCheckIntersection),
        ("Bear huntmap alignment strictly excludes non-S points such as Il Mheg B-rank spawn (29.35, 5.39)", BearAlignmentDropsNonSPoints),
        ("KirlirgerClient matches exact Eorzea New Moon Fog windows and fetches dual-source Urqopacha spawn points", KirlirgerWeatherAndCycles),
        ("SpotArrivalState enforces same-DC guard and orchestrates flight, lower retry, dismount landing and user cancel", SpotArrivalStateLifecycle),
        ("SSMinionCatalog covers all 18 zones across 5.0-7.0 with fixed boss coordinates and parses numbered flags safely", SSMinionCatalogParsing),
        ("SSMinionSessionTracker triggers SS boss broadcast only after confirmed minion clear and never on failure", SSSessionLifecycleGuards),
        ("HuntPointMacroManager dispatches SS minion and fixed SS boss broadcasts with distinct flags and restores user flag", SSMinionMultiFlagDispatch),
        ("Rift sorting, S-train live insertion, cooling lists and trigger presets/history persist cleanly", PointCenterV84Upgrades),
        ("NestDirectSpotService computes local golden-rule exclusions, ignores live S sightings, shares 5-minute cache and persists tab order", SharedBucketCacheAndRiftClient),
        ("Nest 429/failure never poisons 25-min CoveredLabels cache, never emits fake all-green stops and recovers after backoff", Nest429NoCachePoison),
        ("Bear-first timers, manual cacheOnly mode, 2-hour single-point cache persistence and Nest fallback", BearFirstTimersAndManualCacheOnly),
        ("Shared Bear timers eliminate duplicate fetches, enforce CSRF rate-limit pause, isolate instance evictions and reject invalid bounds", SharedBearTimersAndAuditFixes),
        ("Planned Bear+Nest complement narrows multi-point worlds, skips Nest for single-locked worlds, persists Nest obs and validates macro share codes", ComplementAndMacroShareChecks),
        ("Trigger thanks auto-switches single vs joint wording and splits oversized shouts safely under 500 bytes", TriggerThanksAutoAndSplitChecks),
    ];

    private static void RiftTriggerProgress()
    {
        var baseTime = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        var cycle = baseTime.ToUnixTimeMilliseconds();

        // Standard cycle: opens at 84h, forced at 132h (48h window)
        var cooling = new BearRiftWindow("银泪湖", 0, cycle, false, baseTime.AddHours(60));
        Check(!cooling.IsOpen(baseTime.AddHours(60)));
        Check(!cooling.IsForced(baseTime.AddHours(60)));
        Check(cooling.ProgressPercent(baseTime.AddHours(60)) == 0);
        Check(cooling.ProgressBadge(baseTime.AddHours(60)) == "冷却中");

        var halfway = baseTime.AddHours(84 + 24);
        var openWin = new BearRiftWindow("银泪湖", 0, cycle, false, halfway);
        Check(openWin.IsOpen(halfway) && !openWin.IsForced(halfway));
        Check(openWin.ProgressPercent(halfway) == 50);
        Check(openWin.ProgressBadge(halfway) == "进闸 50%");
        Check(openWin.ProgressDetail(halfway).Contains("距强制 24h"));

        var forcedAt = baseTime.AddHours(135);
        var forcedWin = new BearRiftWindow("银泪湖", 0, cycle, false, forcedAt);
        Check(forcedWin.IsForced(forcedAt));
        Check(forcedWin.ProgressPercent(forcedAt) == 100);
        Check(forcedWin.ProgressBadge(forcedAt) == "强制 100%");
        Check(forcedWin.ProgressDetail(forcedAt).Contains("已超强制 3h"));

        // Maintenance cycle: opens at 50.4h, forced at 79.2h
        var maintNow = baseTime.AddHours(79.5);
        var maintWin = new BearRiftWindow("延夏", 0, cycle, true, maintNow);
        Check(maintWin.IsForced(maintNow) && maintWin.ProgressDetail(maintNow).Contains("维护周期"));
    }

    private static void DualSourceCrossCheckIntersection()
    {
        // Unit checks on CombineDualSourcePoints
        var p3 = new AfkSpotPointCoord(3, 13.28f, 10.44f);
        var p4 = new AfkSpotPointCoord(4, 14.92f, 36.14f);
        var p7 = new AfkSpotPointCoord(7, 19.31f, 9.82f);

        // Single-side missed kill: Bear {3, 4}, Nest {3} -> {3}
        var narrowed = NestDirectSpotService.CombineDualSourcePoints([p3, p4], [p3]);
        Check(narrowed.Count == 1 && narrowed[0].Id == 3, "Expected intersection to narrow Bear {3,4} with Nest {3} -> {3}");

        // Complementary exclusions: Bear {3, 7}, Nest {3, 4} -> {3}
        var cross = NestDirectSpotService.CombineDualSourcePoints([p3, p7], [p3, p4]);
        Check(cross.Count == 1 && cross[0].Id == 3, "Expected intersection {3,7} ∩ {3,4} -> {3}");

        // Complete conflict: Bear {3}, Nest {4} -> Bear-first fallback {3}
        var conflict = NestDirectSpotService.CombineDualSourcePoints([p3], [p4]);
        Check(conflict.Count == 1 && conflict[0].Id == 3, "Expected Bear-first fallback when Bear and Nest are disjoint");

        // End-to-end Moduna Narrow-rift scenario: Bear returns 2 points (#3 and #4),
        // Nest has rank-A kill (伊塔总领 14.85, 36.26) eliminating #4 -> result converges to single point #3!
        var now = new DateTimeOffset(2026, 12, 20, 11, 45, 0, TimeSpan.Zero);
        var anchor = now.AddHours(-106);
        var killA = now.AddDays(-2).ToUnixTimeMilliseconds();
        var zone960 = """
        {
          "type": "zone",
          "id": 960,
          "spawn_points": [
            { "x": 8.23, "y": 20.42, "eligible_ranks": ["S"] },
            { "x": 11.93, "y": 22.02, "eligible_ranks": ["S"] },
            { "x": 13.28, "y": 10.44, "eligible_ranks": ["S"] },
            { "x": 14.92, "y": 36.14, "eligible_ranks": ["S"] }
          ]
        }
        """;
        var timers10622 = $$"""
        {
          "type": "timers", "region": "cn", "rank": "S",
          "results": [
            {
              "id": 10622,
              "worlds": [
                { "world": { "id": 1045, "name": "摩杜纳", "label": "MoDuNa", "dc": "猫小胖" }, "instance_count": 1,
                  "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{anchor:O}}", "window_start": "{{anchor.AddHours(84):O}}", "window_end": "{{anchor.AddHours(132):O}}", "state": "window", "percent": 45.6 }] }
              ]
            }
          ]
        }
        """;
        var nestHistHits = 0;
        var handler = new DualSourceStubHandler((req, body) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/public/huntmap"))
                return MakeJsonResp("""{"spawnPoints":[{"x":13.28,"y":10.44,"state":false},{"x":14.92,"y":36.14,"state":false}]}""", remaining: 18);
            if (url.Contains("/api/hunts/zones/960")) return MakeJsonResp(zone960);
            if (url.Contains("/api/hunts/timers")) return MakeJsonResp(timers10622);
            if (url.Contains("/api/hunts/snapshot")) return MakeJsonResp("""{"results":[]}""");
            if (url.Contains("/api/hunts/history"))
            {
                nestHistHits++;
                return MakeJsonResp("""{"hasMore":false,"results":[]}""");
            }
            return MakeJsonResp("{}");
        });

        using var rift = new NarrowRiftBucketClient(handler, NestDirectSpotService.DefaultNestBaseUrl, () => now);
        var snap = rift.FetchAsync("猫小胖", forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        // Planned complement: Bear returning >=2 candidate points triggers at most 1 B + 1 A Nest /history check to cross-verify;
        // single-point locked Bear worlds stay at 0 Nest calls (verified in ComplementAndMacroShareChecks).
        Check(nestHistHits <= 2, $"Expected at most 2 Nest history hits (1 B + 1 A) for multi-point complement, got {nestHistHits}");
        Check(snap.OpenStops.Count == 2 && snap.MultiPointWorlds.Count == 1,
            $"Expected Moduna Narrow-rift to keep Bear's 2 points when Nest has no extra exclusions, got {snap.OpenStops.Count} stops");
        Check(snap.SourceSummary == "熊站直连 1/1", $"Unexpected SourceSummary: {snap.SourceSummary}");

        // Pure helper intersection still works as designed.
        var combined = NestDirectSpotService.CombineDualSourcePoints(
            [new(3, 13.28f, 10.44f), new(4, 14.92f, 36.14f)],
            [new(3, 13.28f, 10.44f)]);
        Check(combined.Count == 1 && combined[0].Id == 3, "CombineDualSourcePoints intersection check failed");

        // If Nest history fails completely, Bear's {3,4} stays untouched.
        var failNestHandler = new DualSourceStubHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/public/huntmap"))
                return MakeJsonResp("""{"spawnPoints":[{"x":13.28,"y":10.44,"state":false},{"x":14.92,"y":36.14,"state":false}]}""", remaining: 18);
            if (url.Contains("/api/hunts/zones/960")) return MakeJsonResp(zone960);
            if (url.Contains("/api/hunts/timers")) return MakeJsonResp(timers10622);
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        using var riftFail = new NarrowRiftBucketClient(failNestHandler, NestDirectSpotService.DefaultNestBaseUrl, () => now);
        var snapFail = riftFail.FetchAsync("猫小胖", forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(snapFail.OpenStops.Count == 2 && snapFail.SourceSummary == "熊站直连 1/1",
            $"Expected untouched Bear 2 points on Nest failure, got {snapFail.OpenStops.Count} ({snapFail.SourceSummary})");
    }

    private static void BearAlignmentDropsNonSPoints()
    {
        // Canonical S points for Il Mheg (816): #1 (7.53, 22.91), #12 (24.91, 37.23).
        // (29.35, 5.39) is a B-rank-only spawn point that Bear Tracker may include in /public/huntmap.
        var canonical = new List<AfkSpotPointCoord>
        {
            new(1, 7.53f, 22.91f),
            new(12, 24.91f, 37.23f),
        };
        using var doc = JsonDocument.Parse("""
        {
          "spawnPoints": [
            { "x": 24.90, "y": 37.24, "state": false },
            { "x": 29.35, "y": 5.39, "state": false },
            { "x": 7.53, "y": 22.91, "state": true }
          ]
        }
        """);
        var aligned = NestDirectSpotService.ParseAndAlignBearSpawnPoints(doc.RootElement, canonical);
        Check(aligned.Count == 1 && aligned[0].Id == 12 && MathF.Abs(aligned[0].X - 24.91f) < 0.01f,
            $"Expected only canonical S point #12, got [{string.Join(", ", aligned.Select(p => $"#{p.Id}({p.X},{p.Y})"))}]");

        // If Bear returns ONLY non-S points, alignment returns empty so caller cleanly falls back to Nest.
        using var bOnlyDoc = JsonDocument.Parse("""{ "spawnPoints": [{ "x": 29.35, "y": 5.39, "state": false }] }""");
        var bOnlyAligned = NestDirectSpotService.ParseAndAlignBearSpawnPoints(bOnlyDoc.RootElement, canonical);
        Check(bOnlyAligned.Count == 0, $"Expected 0 aligned points for B-only Bear payload, got {bOnlyAligned.Count}");

        // Bear 502 Bad Gateway immediately trips the short circuit-breaker so remaining worlds don't hammer a downed Bear server.
        var now502 = new DateTimeOffset(2026, 12, 20, 4, 0, 0, TimeSpan.Zero);
        var bear502Hits = 0;
        var h502 = new DualSourceStubHandler((_, _) =>
        {
            bear502Hits++;
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        });
        using var cache502 = new BucketFeedCache(h502, () => now502);
        var r502First = cache502.PostBearHuntMapAsync(NestDirectSpotService.DefaultBearHuntMapUrl, "Aglaope", "银泪湖", false, CancellationToken.None).GetAwaiter().GetResult();
        var r502Second = cache502.PostBearHuntMapAsync(NestDirectSpotService.DefaultBearHuntMapUrl, "Aglaope", "水晶塔", false, CancellationToken.None).GetAwaiter().GetResult();
        Check(r502First.Doc == null && r502First.RateLimited && r502Second.Doc == null && r502Second.RateLimited && bear502Hits == 1,
            $"Expected 502 circuit-breaker after 1 hit, got hits={bear502Hits}");
    }

    private static void BearFirstDualSourceAndRateLimit()
    {
        var now = new DateTimeOffset(2026, 12, 20, 1, 0, 0, TimeSpan.Zero);
        var forcedAnchor = now.AddHours(-135);
        var openAnchor = now.AddHours(-108);
        var soonAnchor = now.AddHours(-82.5);
        var coolAnchor = now.AddHours(-40);
        var obsMs = now.AddMinutes(-20).ToUnixTimeMilliseconds();

        // 2 S spawn points on Kozama'uka (1188)
        var zone1188 = """{ "type": "zone", "id": 1188, "spawn_points": [{ "x": 10.04, "y": 20.08, "eligible_ranks": ["S"] }, { "x": 29.96, "y": 15.03, "eligible_ranks": ["S"] }] }""";
        var zone956 = """{ "type": "zone", "id": 956, "spawn_points": [{ "x": 16.54, "y": 16.79, "eligible_ranks": ["S"] }] }""";
        var zone816 = """{ "type": "zone", "id": 816, "spawn_points": [{ "x": 25.00, "y": 18.00, "eligible_ranks": ["S"] }] }""";

        var timers13444 = $$"""
        {
          "type": "timers", "region": "cn", "rank": "S",
          "results": [
            {
              "id": 13444,
              "worlds": [
                { "world": { "id": 1180, "name": "太阳海岸", "label": "TaiYangHaiAn2", "dc": "豆豆柴" }, "instance_count": 1,
                  "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{forcedAnchor:O}}", "window_start": "{{forcedAnchor.AddHours(84):O}}", "window_end": "{{forcedAnchor.AddHours(132):O}}", "state": "forced", "percent": 100 }] },
                { "world": { "id": 1192, "name": "水晶塔", "label": "ShuiJingTa2", "dc": "豆豆柴" }, "instance_count": 1,
                  "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{openAnchor:O}}", "window_start": "{{openAnchor.AddHours(84):O}}", "window_end": "{{openAnchor.AddHours(132):O}}", "state": "window", "percent": 50 }] },
                { "world": { "id": 1183, "name": "银泪湖", "label": "YinLeiHu2", "dc": "豆豆柴" }, "instance_count": 1,
                  "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{soonAnchor:O}}", "window_start": "{{soonAnchor.AddHours(84):O}}", "window_end": "{{soonAnchor.AddHours(132):O}}", "state": "cooldown", "percent": 0 }] },
                { "world": { "id": 1181, "name": "伊修加德", "label": "YiXiuJiaDe2", "dc": "豆豆柴" }, "instance_count": 1,
                  "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{coolAnchor:O}}", "window_start": "{{coolAnchor.AddHours(84):O}}", "window_end": "{{coolAnchor.AddHours(132):O}}", "state": "cooldown", "percent": 0 }] }
              ]
            }
          ]
        }
        """;

        // Scenario 1: Bear covers ALL 3 active worlds (太阳海岸, 水晶塔, 银泪湖) -> ZERO Nest history/snapshot requests and ONLY 1 shared timers call!
        int bearHits = 0, nestTimerHits = 0, nestHistoryHits = 0, nestSnapshotHits = 0;
        var allBearHandler = new DualSourceStubHandler((req, body) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/public/huntmap"))
            {
                bearHits++;
                // Return exact single built-in point #1 (5.32, 28.86) with healthy RateLimit-Remaining: 17
                return MakeJsonResp("""{"spawnPoints":[{"x":5.32,"y":28.86,"key":"SpawnPoint01","state":false}]}""", remaining: 17);
            }
            if (url.Contains("/api/hunts/zones/1188")) return MakeJsonResp(zone1188);
            if (url.Contains("/api/hunts/zones/956")) return MakeJsonResp(zone956);
            if (url.Contains("/api/hunts/zones/816")) return MakeJsonResp(zone816);
            if (url.Contains("/api/hunts/timers")) { nestTimerHits++; return MakeJsonResp(timers13444); }
            if (url.Contains("/api/hunts/snapshot")) { nestSnapshotHits++; return MakeJsonResp("""{"results":[]}"""); }
            if (url.Contains("/api/hunts/history")) { nestHistoryHits++; return MakeJsonResp("""{"hasMore":false,"results":[]}"""); }
            return MakeJsonResp("{}");
        });

        using var shared1 = new BucketFeedCache(allBearHandler, () => now);
        using var afk1 = new AfkSpotClient(NestDirectSpotService.DefaultNestBaseUrl, shared1, () => now);
        var snap1 = afk1.FetchAsync("豆豆柴", includeSoon: true, forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(bearHits == 3 && nestTimerHits == 1 && nestHistoryHits == 0 && nestSnapshotHits == 0,
            $"Expected 3 Bear hits, 1 shared timers hit, 0 Nest history/snapshot hits, got bear={bearHits}, timers={nestTimerHits}, hist={nestHistoryHits}, snap={nestSnapshotHits}");
        Check(snap1.SourceSummary == "熊站直连 3/3");
        var block1 = snap1.Blocks[0];
        Check(block1.ForcedWorldCount == 1 && block1.OpenWorldCount == 1 && block1.SoonWorldCount == 1);
        Check(block1.ActivePoints.Single().Id == 1 && block1.ActivePoints.Single().Worlds.Count == 3);
        Check(block1.CoolingList.Single().WorldName == "伊修加德");
        // Check cached reuse at +20 min (still within 25-min TTL) and verify 5-min (300s) manual refresh cooldown
        now = now.AddMinutes(20);
        var hitsBeforeReuse = bearHits;
        _ = afk1.FetchAsync("豆豆柴", includeSoon: true, forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(bearHits == hitsBeforeReuse, $"Expected 25-min cache reuse at +20m, got bear={bearHits} (was {hitsBeforeReuse})");
        now = now.AddMinutes(-20);
        Check(afk1.GetRefreshCooldownSeconds() == 300);
        now = now.AddSeconds(301);
        Check(afk1.GetRefreshCooldownSeconds() == 0);

        // Scenario 2: Bear returns RateLimit-Remaining <= 6 after 1st world -> immediately pauses Bear (circuit-breaker!)
        // and falls back to Nest for remaining worlds without ever hitting 429!
        var now2 = new DateTimeOffset(2026, 12, 20, 2, 0, 0, TimeSpan.Zero);
        int bearHits2 = 0, nestHist2 = 0;
        var throttledHandler = new DualSourceStubHandler((req, body) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/public/huntmap"))
            {
                bearHits2++;
                // First Bear call returns remaining=5 (below polite reserve 6!) -> triggers circuit-breaker!
                return MakeJsonResp("""{"spawnPoints":[{"x":10.04,"y":20.08,"key":"SpawnPoint01","state":false}]}""", remaining: 5, resetSec: 40);
            }
            if (url.Contains("/api/hunts/zones/1188")) return MakeJsonResp(zone1188);
            if (url.Contains("/api/hunts/zones/956")) return MakeJsonResp(zone956);
            if (url.Contains("/api/hunts/zones/816")) return MakeJsonResp(zone816);
            if (url.Contains("/api/hunts/timers")) return MakeJsonResp(timers13444);
            if (url.Contains("/api/hunts/snapshot")) return MakeJsonResp("""{"results":[]}""");
            if (url.Contains("/api/hunts/history"))
            {
                nestHist2++;
                // Exclude point #1 for 水晶塔 via Nest rank=B -> locks 水晶塔 to #2 (29.96, 15.03)!
                return MakeJsonResp($$"""{"hasMore":false,"results":[{"worldName":"水晶塔","territoryId":"1188","instance":"","x":"10.02","y":"20.05","lastUpdated":{{obsMs}},"rank":"B"}]}""");
            }
            return MakeJsonResp("{}");
        });

        using var shared2 = new BucketFeedCache(throttledHandler, () => now2);
        using var afk2 = new AfkSpotClient(NestDirectSpotService.DefaultNestBaseUrl, shared2, () => now2);
        var snap2 = afk2.FetchAsync("豆豆柴", includeSoon: false, forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(shared2.IsBearPaused);
        Check(bearHits2 == 1); // Strictly serialized (1 concurrent) so breaker trips after 1st Bear call
        // Follow-up call while Bear is paused makes ZERO Bear calls and falls back cleanly to Nest!
        var bearBeforeFollowup = bearHits2;
        using var rift2 = new NarrowRiftBucketClient(shared2, NestDirectSpotService.DefaultNestBaseUrl, () => now2);
        _ = rift2.FetchAsync("豆豆柴", forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(bearHits2 == bearBeforeFollowup);
        Check(snap2.Blocks[0].ActivePoints.Count >= 1);
    }

    private static void SSMinionCatalogParsing()
    {
        Check(SSMinionCatalog.Zones.Count == 18);
        Check(SSMinionCatalog.Zones.Select(z => z.TerritoryId).Distinct().Count() == 18);
        foreach (var z in SSMinionCatalog.Zones)
        {
            Check(z.Points.Count == 4);
            Check(z.BossNameId != 0 && !string.IsNullOrWhiteSpace(z.BossName));
            Check(z.BossPoint.X is >= 1f and <= 42f && z.BossPoint.Y is >= 1f and <= 42f);
            foreach (var p in z.Points)
                Check(p.X is >= 1f and <= 42f && p.Y is >= 1f and <= 42f);
        }
        // Verify exact Elpis Ker fixed point
        Check(SSMinionCatalog.TryGetZone(961, out var elpis));
        Check(elpis.BossName == "克尔" && Math.Abs(elpis.BossPoint.X - 22.7f) < 0.01f && Math.Abs(elpis.BossPoint.Y - 19.8f) < 0.01f);

        var lines = SSMinionCatalog.ParseLines(SSMinionCatalog.DefaultMacro, forceEcho: false);
        Check(lines.Count == 6);
        Check(lines[0].FlagSlot == 0 && lines[1].FlagSlot == 0);
        Check(lines[2].FlagSlot == 1 && lines[2].TemplateLine.Contains("<flag>") && !lines[2].TemplateLine.Contains("<flag1>"));
        Check(lines[3].FlagSlot == 2 && lines[4].FlagSlot == 3 && lines[5].FlagSlot == 4);

        var echoLines = SSMinionCatalog.ParseLines(SSMinionCatalog.DefaultMacro, forceEcho: true);
        Check(echoLines.All(l => l.TemplateLine.StartsWith("/e [SS测试] ", StringComparison.Ordinal)));

        var threw = false;
        try { SSMinionCatalog.ParseLines("/sh <flag1> <flag2>"); }
        catch (ArgumentException) { threw = true; }
        Check(threw);
    }

    private static void SSMinionMultiFlagDispatch()
    {
        var config = new Configuration();
        var player = new StubPlayerState(1183, "银泪湖");
        var client = new StubClientState();
        var framework = new StubFramework();
        var host = new RecordingChatHost { CurrentFlag = new(134, 30, 9.5f, 8.5f) };
        long now = 0;

        using var sender = new HuntPointMacroManager(config, player, client, framework, host, () => now);
        Check(SSMinionCatalog.TryGetZone(1188, out var wetland));

        const string macro = "/sh 1号 <flag1><wait.2>\n/sh 2号 <flag2><wait.2>\n/sh 3号 <flag3><wait.2>\n/sh 4号 <flag4>";
        sender.SendSSMinionBroadcast(macro, wetland.TerritoryId, 858, wetland.ZoneName, wetland.MinionName, wetland.Points, echoTest: false);
        Check(sender.Busy);

        for (int step = 0; step < 4; step++)
        {
            framework.Step();
            now += 2100;
        }
        Check(!sender.Busy);
        Check(host.Sent.Count == 4);
        for (int i = 0; i < 4; i++)
        {
            Check(host.Sent[i].Text == $"/sh {i + 1}号 <flag>");
            Check(host.Sent[i].Flag.TerritoryId == 1188 && host.Sent[i].Flag.MapId == 858);
            Check(Math.Abs(host.Sent[i].Flag.X - wetland.Points[i].X) < 0.01f);
            Check(Math.Abs(host.Sent[i].Flag.Z - wetland.Points[i].Y) < 0.01f);
        }
        // User's original flag must remain restored after all leases dispose
        Check(host.CurrentFlag == new HuntPointChatFlag(134, 30, 9.5f, 8.5f));

        // Echo test mode rewrites channels to /e
        sender.SendSSMinionBroadcast("/sh 测试 <地图> <flag2>", wetland.TerritoryId, 858, wetland.ZoneName, wetland.MinionName, wetland.Points, echoTest: true);
        framework.Step();
        Check(!sender.Busy && host.Sent.Count == 5);
        Check(host.Sent[4].Text == "/e [SS测试] 测试 克扎玛乌卡湿地 <flag>");
        Check(Math.Abs(host.Sent[4].Flag.X - wetland.Points[1].X) < 0.01f);

        // Fixed SS Boss broadcast: Elpis Ker (22.7, 19.8), including appendIfBusy while minion macro waits
        Check(SSMinionCatalog.TryGetZone(961, out var elpis));
        sender.SendSSMinionBroadcast("/sh 1号 <flag1><wait.2>", elpis.TerritoryId, 696, elpis.ZoneName, elpis.MinionName, elpis.Points, echoTest: false);
        Check(sender.Busy);
        sender.SendSSBossBroadcast(SSMinionCatalog.DefaultBossMacro, elpis.TerritoryId, 696, elpis.ZoneName, elpis.BossName, elpis.BossPoint, echoTest: false, appendIfBusy: true);
        framework.Step();
        now += 2100;
        framework.Step();
        Check(!sender.Busy && host.Sent.Count == 7);
        Check(host.Sent[6].Text == "/sh \uE083\uE083克尔位置<flag>");
        Check(host.Sent[6].Flag.TerritoryId == 961 && host.Sent[6].Flag.MapId == 696);
        Check(Math.Abs(host.Sent[6].Flag.X - 22.7f) < 0.01f && Math.Abs(host.Sent[6].Flag.Z - 19.8f) < 0.01f);
        Check(host.CurrentFlag == new HuntPointChatFlag(134, 30, 9.5f, 8.5f));
    }

    private static void KirlirgerWeatherAndCycles()
    {
        // Match verified Eorzea weather calculation: 2026-12-19 23:47 +08:00 -> next window 12-20 14:10-14:33 (+08:00)
        var tz8 = TimeSpan.FromHours(8);
        var refTime = new DateTimeOffset(2026, 12, 19, 23, 47, 0, tz8).ToUniversalTime();
        var wins = KirlirgerClient.ScanFogWindows(refTime, count: 3);
        Check(wins.Count == 3);
        var firstLocal = wins[0].Begin.ToOffset(tz8);
        var firstEndLocal = wins[0].End.ToOffset(tz8);
        Check(firstLocal.Year == 2026 && firstLocal.Month == 12 && firstLocal.Day == 20 && firstLocal.Hour == 14 && firstLocal.Minute == 10,
            $"Unexpected window start: {firstLocal:yyyy-MM-dd HH:mm:ss}");
        Check(firstEndLocal.Hour == 14 && firstEndLocal.Minute == 33, $"Unexpected window end: {firstEndLocal:yyyy-MM-dd HH:mm:ss}");
        Check(wins[0].DurationMinutes == 23);

        // Verify KirlirgerClient Bear-first + maintenance/normal stages + cooling list
        var anchorForced = refTime.AddHours(-150);
        var anchorOpen = refTime.AddHours(-108);
        var anchorCool = refTime.AddHours(-40);
        var zone1187 = """{ "type": "zone", "id": 1187, "spawn_points": [{ "x": 11.50, "y": 9.12, "eligible_ranks": ["S"] }, { "x": 28.82, "y": 9.46, "eligible_ranks": ["S"] }] }""";
        var timers13360 = $$"""
        {
          "type": "timers", "region": "cn", "rank": "S",
          "results": [
            {
              "id": 13360,
              "worlds": [
                { "world": { "id": 1201, "name": "红茶川", "label": "HongChaChuan2", "dc": "豆豆柴" }, "instance_count": 1,
                  "timers": [{ "instance": 0, "anchor": "reboot", "anchor_at": "{{anchorForced:O}}", "window_start": "{{anchorForced.AddHours(50.4):O}}", "window_end": "{{anchorForced.AddHours(79.2):O}}", "state": "forced", "percent": 100 }] },
                { "world": { "id": 1180, "name": "太阳海岸", "label": "TaiYangHaiAn2", "dc": "豆豆柴" }, "instance_count": 1,
                  "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{anchorOpen:O}}", "window_start": "{{anchorOpen.AddHours(84):O}}", "window_end": "{{anchorOpen.AddHours(132):O}}", "state": "window", "percent": 50 }] },
                { "world": { "id": 1192, "name": "水晶塔", "label": "ShuiJingTa2", "dc": "豆豆柴" }, "instance_count": 1,
                  "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{anchorCool:O}}", "window_start": "{{anchorCool.AddHours(84):O}}", "window_end": "{{anchorCool.AddHours(132):O}}", "state": "cooldown", "percent": 0 }] }
              ]
            }
          ]
        }
        """;

        var handler = new DualSourceStubHandler((req, body) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/public/huntmap"))
            {
                if (body.Contains("红茶川"))
                    return MakeJsonResp("""{"spawnPoints":[{"x":11.50,"y":9.12,"key":"SpawnPoint01","state":false}]}""", remaining: 18);
                return MakeJsonResp("""{"spawnPoints":[{"x":11.50,"y":9.12,"key":"SpawnPoint01","state":false},{"x":28.82,"y":9.46,"key":"SpawnPoint02","state":false}]}""", remaining: 17);
            }
            if (url.Contains("/api/hunts/zones/1187")) return MakeJsonResp(zone1187);
            if (url.Contains("/api/hunts/timers")) return MakeJsonResp(timers13360);
            return MakeJsonResp("""{"hasMore":false,"results":[]}""");
        });

        using var kirl = new KirlirgerClient(handler, NestDirectSpotService.DefaultNestBaseUrl, () => refTime);
        var snap = kirl.FetchAsync("豆豆柴", forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(snap.TotalForced == 1 && snap.TotalOpenOrForced == 2);
        Check(snap.AllValidPoints.Count == 7 && snap.ActivePoints.Count == 2);
        var dog = snap.DataCenters.Single();
        var tea = dog.Worlds.Single(w => w.WorldName == "红茶川");
        Check(tea.MaintenanceCycle && tea.Stage == KirlirgerWorldStage.Forced && tea.WindowPercent == 100);
        var sun = dog.Worlds.Single(w => w.WorldName == "太阳海岸");
        Check(sun.Stage == KirlirgerWorldStage.Open && sun.CurrentPercent == 50 && sun.WindowPercent == 80 && sun.Tag == "高概率");
        Check(snap.MultiPointWorlds.Single().WorldName == "太阳海岸");
        Check(snap.CoolingList.Single().WorldName == "水晶塔");
    }

    private static void PointCenterV84Upgrades()
    {
        // 1. Rift store sorting by continuous progress score preserves hidden rows and sorts Forced > High > Low
        var now = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        var lowStop = new HuntRiftStop(1183, "银泪湖", 0, 12f, 20f, now, now.AddHours(-90).ToUnixTimeMilliseconds());
        var forcedStop = new HuntRiftStop(1192, "水晶塔", 0, 22f, 15f, now, now.AddHours(-140).ToUnixTimeMilliseconds());
        var midStop = new HuntRiftStop(1170, "延夏", 2, 18f, 30f, now, now.AddHours(-115).ToUnixTimeMilliseconds());
        var hiddenStop = new HuntRiftStop(1171, "紫水栈桥", 0, 10f, 10f, now, now.AddHours(-100).ToUnixTimeMilliseconds());
        var rows = new List<HuntRiftStop> { lowStop, hiddenStop, midStop, forcedStop };
        var saves = 0;
        var store = new HuntRiftStore(rows, () => saves++, () => now);
        var wLow = new BearRiftWindow(lowStop.WorldName, lowStop.Instance, lowStop.Cycle, false, now);
        var wMid = new BearRiftWindow(midStop.WorldName, midStop.Instance, midStop.Cycle, false, now);
        var wForced = new BearRiftWindow(forcedStop.WorldName, forcedStop.Instance, forcedStop.Cycle, false, now);
        store.ApplyVerification(lowStop.WorldId, lowStop.WorldName, lowStop.Instance, wLow, [lowStop]);
        store.ApplyVerification(midStop.WorldId, midStop.WorldName, midStop.Instance, wMid, [midStop]);
        store.ApplyVerification(forcedStop.WorldId, forcedStop.WorldName, forcedStop.Instance, wForced, [forcedStop]);
        var scores = new Dictionary<uint, double> { [1183] = wLow.ProgressScore(now), [1170] = wMid.ProgressScore(now), [1192] = wForced.ProgressScore(now) };
        Check(scores[1192] > scores[1170] && scores[1170] > scores[1183]);
        var visible = new List<HuntRiftStop>();
        store.CopyEligibleStops(visible);
        Check(store.SortVisible(visible, (a, b) => scores[b.WorldId].CompareTo(scores[a.WorldId])));
        Check(saves == 1);
        store.CopyEligibleStops(visible);
        Check(visible[0].WorldName == "水晶塔" && visible[1].WorldName == "延夏" && visible[2].WorldName == "银泪湖");
        Check(rows[1].WorldName == "紫水栈桥"); // unverified hidden row preserved in place

        // 2. Trigger history & custom-ordered presets
        var settings = new HuntPointMacroSettings();
        var t1 = new HuntHelper.Managers.Hunts.Models.HuntTrigger("骑猪", 1167, "红玉海");
        var t2 = new HuntHelper.Managers.Hunts.Models.HuntTrigger("白茶", 1169, "延夏");
        var t3 = new HuntHelper.Managers.Hunts.Models.HuntTrigger("青柠", 1192, "水晶塔");
        Check(settings.RecordTriggerHistory([t1, t2]));
        Check(settings.TriggerHistory.Count == 2 && settings.TriggerHistory[0] == t1 && settings.TriggerHistory[1] == t2);
        Check(settings.RecordTriggerHistory([t3, t2]));
        Check(settings.TriggerHistory.Count == 3 && settings.TriggerHistory[0] == t3 && settings.TriggerHistory[1] == t2 && settings.TriggerHistory[2] == t1);
        Check(settings.AddTriggerPreset(t1) && settings.AddTriggerPreset(t2) && settings.AddTriggerPreset(t3));
        Check(!settings.AddTriggerPreset(t2)); // duplicate rejected
        Check(settings.MoveTriggerPreset(2, 0)); // custom order: t3, t1, t2
        Check(settings.TriggerPresets[0] == t3 && settings.TriggerPresets[1] == t1 && settings.TriggerPresets[2] == t2);
        Check(settings.RemoveTriggerPreset(1) && settings.TriggerPresets.Count == 2);
        Check(settings.ClearTriggerHistory() && settings.TriggerHistory.Count == 0);
    }

    private static void SharedBucketCacheAndRiftClient()
    {
        var now = new DateTimeOffset(2026, 12, 20, 1, 0, 0, TimeSpan.Zero);
        var anchorForced = now.AddHours(-140);
        var anchorOpen = now.AddHours(-108);
        var anchorCool = now.AddHours(-20);
        var obsRecentMs = now.AddMinutes(-30).ToUnixTimeMilliseconds();
        var obsOlderMs = now.AddHours(-2).ToUnixTimeMilliseconds();

        // 3 valid S spawn points for Ultima Thule (960): #1 (11.93, 22.02), #2 (27.97, 12.43), #3 (17.61, 30.31)
        // Plus one A-only point that must be filtered out by ParseZoneSPoints
        var zone960 = """
        {
          "type": "zone",
          "id": 960,
          "spawn_points": [
            { "x": 8.20, "y": 20.42, "eligible_ranks": ["A"] },
            { "x": 11.93, "y": 22.02, "eligible_ranks": ["S"] },
            { "x": 27.97, "y": 12.43, "eligible_ranks": ["S"] },
            { "x": 17.61, "y": 30.31, "eligible_ranks": ["S"] }
          ]
        }
        """;
        var zone1188 = """{ "type": "zone", "id": 1188, "spawn_points": [{ "x": 10.04, "y": 20.08, "eligible_ranks": ["S"] }, { "x": 29.96, "y": 15.03, "eligible_ranks": ["S"] }] }""";
        var zone956 = """{ "type": "zone", "id": 956, "spawn_points": [{ "x": 16.54, "y": 16.79, "eligible_ranks": ["S"] }] }""";
        var zone816 = """{ "type": "zone", "id": 816, "spawn_points": [{ "x": 25.00, "y": 18.00, "eligible_ranks": ["S"] }] }""";
        var zone1187 = """{ "type": "zone", "id": 1187, "spawn_points": [{ "x": 11.50, "y": 9.12, "eligible_ranks": ["S"] }, { "x": 28.82, "y": 9.46, "eligible_ranks": ["S"] }] }""";

        string MakeTimersJson(bool multiCrystal = false)
        {
            var extraInst = multiCrystal
                ? $$"""
                ,
                {
                  "instance": 2, "anchor": "kill",
                  "anchor_at": "{{anchorOpen:O}}", "last_killed_at": "{{anchorOpen:O}}",
                  "window_start": "{{anchorOpen.AddHours(84):O}}", "window_end": "{{anchorOpen.AddHours(132):O}}",
                  "state": "window", "percent": 50
                }
                """
                : "";
            return $$"""
        {
          "worlds": [
            {
              "world": { "id": 1183, "name": "银泪湖", "label": "YinLeiHu2", "dc": "豆豆柴" },
              "instance_count": 1,
              "timers": [
                {
                  "instance": 0, "anchor": "kill",
                  "anchor_at": "{{anchorForced:O}}", "last_killed_at": "{{anchorForced:O}}",
                  "window_start": "{{anchorForced.AddHours(84):O}}", "window_end": "{{anchorForced.AddHours(132):O}}",
                  "state": "forced", "percent": 100
                }
              ]
            },
            {
              "world": { "id": 1192, "name": "水晶塔", "label": "ShuiJingTa2", "dc": "豆豆柴" },
              "instance_count": {{(multiCrystal ? 2 : 1)}},
              "timers": [
                {
                  "instance": {{(multiCrystal ? 1 : 0)}}, "anchor": "kill",
                  "anchor_at": "{{anchorOpen:O}}", "last_killed_at": "{{anchorOpen:O}}",
                  "window_start": "{{anchorOpen.AddHours(84):O}}", "window_end": "{{anchorOpen.AddHours(132):O}}",
                  "state": "window", "percent": 50
                }{{extraInst}}
              ]
            },
            {
              "world": { "id": 1180, "name": "太阳海岸", "label": "TaiYangHaiAn2", "dc": "豆豆柴" },
              "instance_count": 1,
              "timers": [
                {
                  "instance": 0, "anchor": "kill",
                  "anchor_at": "{{anchorCool:O}}", "last_killed_at": "{{anchorCool:O}}",
                  "window_start": "{{anchorCool.AddHours(84):O}}", "window_end": "{{anchorCool.AddHours(132):O}}",
                  "state": "cooldown", "percent": 0
                }
              ]
            }
          ]
        }
        """;
        }

        // Snapshot includes a LIVE S-rank sighting at 银泪湖 #3 (17.61, 30.31) -> MUST NOT exclude #3!
        // Plus a LIVE B-rank at 银泪湖 #1 (11.90, 22.00) -> DOES exclude #1!
        var liveSnap = $$"""
        {
          "type": "snapshot",
          "results": [
            { "worldName": "银泪湖", "territoryId": "960", "instance": "", "x": "17.61", "y": "30.31", "lastUpdated": {{obsRecentMs}}, "rank": "S" },
            { "worldName": "银泪湖", "territoryId": "960", "instance": "", "x": "11.90", "y": "22.00", "lastUpdated": {{obsRecentMs}}, "rank": "B" }
          ]
        }
        """;

        // History for 960 rank=B: excludes #2 on 银泪湖 (locking 银泪湖 to #3!)
        // Also tests golden rule: even if an older B sighting hit #3, #3 MUST NOT be wiped out once #1 & #2 are excluded!
        var hist960B = $$"""
        {
          "hasMore": false,
          "results": [
            { "worldName": "银泪湖", "territoryId": "960", "instance": "", "x": "27.95", "y": "12.40", "lastUpdated": {{obsRecentMs}}, "rank": "B" },
            { "worldName": "银泪湖", "territoryId": "960", "instance": "", "x": "17.62", "y": "30.30", "lastUpdated": {{obsOlderMs}}, "rank": "B" },
            { "worldName": "水晶塔", "territoryId": "960", "instance": "1", "x": "11.91", "y": "22.01", "lastUpdated": {{obsRecentMs}}, "rank": "B" }
          ]
        }
        """;
        var hist960A = $$"""
        {
          "hasMore": false,
          "results": [
            { "worldName": "水晶塔", "territoryId": "960", "instance": "1", "x": "27.99", "y": "12.42", "lastUpdated": {{obsRecentMs}}, "rank": "A" },
            { "worldName": "水晶塔", "territoryId": "960", "instance": "2", "x": "17.60", "y": "30.30", "lastUpdated": {{obsRecentMs}}, "rank": "A" }
          ]
        }
        """;
        var histOther = """{ "hasMore": false, "results": [] }""";

        var hits = 0;
        var handler = new CountingStubHandler(url =>
        {
            hits++;
            if (url.Contains("/api/hunts/zones/960")) return zone960;
            if (url.Contains("/api/hunts/zones/1188")) return zone1188;
            if (url.Contains("/api/hunts/zones/956")) return zone956;
            if (url.Contains("/api/hunts/zones/816")) return zone816;
            if (url.Contains("/api/hunts/zones/1187")) return zone1187;
            if (url.Contains("/api/hunts/timers"))
            {
                var multi = MakeTimersJson(multiCrystal: true);
                var single = MakeTimersJson(multiCrystal: false);
                return $$"""
                {
                  "type": "timers", "region": "cn", "rank": "S",
                  "results": [
                    { "id": 10622, "worlds": {{JsonDocument.Parse(multi).RootElement.GetProperty("worlds").GetRawText()}} },
                    { "id": 13444, "worlds": {{JsonDocument.Parse(single).RootElement.GetProperty("worlds").GetRawText()}} },
                    { "id": 10617, "worlds": {{JsonDocument.Parse(single).RootElement.GetProperty("worlds").GetRawText()}} },
                    { "id": 8653, "worlds": {{JsonDocument.Parse(single).RootElement.GetProperty("worlds").GetRawText()}} },
                    { "id": 13360, "worlds": {{JsonDocument.Parse(single).RootElement.GetProperty("worlds").GetRawText()}} }
                  ]
                }
                """;
            }
            if (url.Contains("/api/hunts/snapshot")) return liveSnap;
            if (url.Contains("territory=960") && url.Contains("rank=B")) return hist960B;
            if (url.Contains("territory=960") && url.Contains("rank=A")) return hist960A;
            return histOther;
        });

        using var shared = new BucketFeedCache(handler, () => now);
        // Disable Bear URL here so this test explicitly exercises pure Nest golden-rule local exclusion
        using var rift = new NarrowRiftBucketClient(shared, NestDirectSpotService.DefaultNestBaseUrl, () => now, bearHuntMapUrl: "", useBuiltInZonePoints: false, bearTrackerRootUrl: "");
        using var afk = new AfkSpotClient(NestDirectSpotService.DefaultNestBaseUrl, shared, () => now, bearHuntMapUrl: "", useBuiltInZonePoints: false, bearTrackerRootUrl: "");
        using var kirl = new KirlirgerClient(NestDirectSpotService.DefaultNestBaseUrl, shared, () => now, bearHuntMapUrl: "", useBuiltInZonePoints: false, bearTrackerRootUrl: "");

        // 1. First Rift load hits Nest directly and locks 银泪湖 to built-in #6 (17.61, 30.31) via golden rule + ignoring live S
        var r1 = rift.FetchAsync("豆豆柴", forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(!r1.FromCache && r1.AllValidPoints.Count == 3);
        Check(r1.TotalForced == 1 && r1.TotalOpen == 2);
        var yinStops = r1.OpenStops.Where(s => s.WorldName == "银泪湖").ToList();
        Check(yinStops.Count == 1 && yinStops[0].Instance == 0 && yinStops[0].PointId == 3 && Math.Abs(yinStops[0].X - 17.61f) < 0.01f);
        // Multi-instance 水晶塔 keeps instance 1 and 2 distinct
        Check(r1.OpenStops.Single(s => s.WorldName == "水晶塔" && s.Instance == 1).PointId == 3);
        Check(r1.OpenStops.Count(s => s.WorldName == "水晶塔" && s.Instance == 2) == 2);
        Check(r1.CoolingWorlds.Single().WorldName == "太阳海岸");

        // 2. Reopening Rift within 5 minutes causes ZERO additional HTTP hits (shared 25m cache + built-in static zones)
        var hitsAfterRift = hits;
        now = now.AddMinutes(2);
        var r2 = rift.FetchAsync("豆豆柴", forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(hits == hitsAfterRift && r2.FromCache);

        // 3. Switching to AFK and Kirlirger reuses cached /api/hunts/snapshot and returns valid snapshots
        var a1 = afk.FetchAsync("豆豆柴", includeSoon: true, forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        var k1 = kirl.FetchAsync("豆豆柴", forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(a1.Blocks.Count == 3 && k1.TotalForced == 1 && k1.AllValidPoints.Count == 2);
        var hitsAfterAllThree = hits;
        var a2 = afk.FetchAsync("豆豆柴", includeSoon: true, forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        var k2 = kirl.FetchAsync("豆豆柴", forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(hits == hitsAfterAllThree && a2.Blocks.Count == 3 && k2.TotalForced == 1);

        // 4. Rapid manual refresh within 30s is served from cache without hitting Nest again
        var nowEarly = new DateTimeOffset(2026, 12, 20, 1, 0, 5, TimeSpan.Zero);
        using var shared2 = new BucketFeedCache(handler, () => nowEarly);
        using var rift2 = new NarrowRiftBucketClient(shared2, NestDirectSpotService.DefaultNestBaseUrl, () => nowEarly, bearHuntMapUrl: "", bearTrackerRootUrl: "");
        var prevHits = hits;
        _ = rift2.FetchAsync("豆豆柴", forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        var afterFirst = hits;
        Check(afterFirst > prevHits);
        nowEarly = nowEarly.AddSeconds(5);
        var rSpam = rift2.FetchAsync("豆豆柴", forceRefresh: true, CancellationToken.None).GetAwaiter().GetResult();
        Check(hits == afterFirst && rSpam.FromCache);

        // 5. Progressive loading emits an early timer snapshot before cold green points arrive,
        //    and 15-min cache persists until either a local kill or newer upstream anchor_at evicts only that world.
        ProgressiveCacheAndKillInvalidation();

        // 5. PointCenter top-tab drag reorder & normalization (4 fixed tabs 0..3)
        uint[] defaults = [0u, 1u, 2u, 3u];
        var order = new List<uint> { 2u, 99u, 2u, 0u }; // duplicate + invalid + missing 1,3
        Check(WorldTabOrder.SynchronizeUnique(order, defaults));
        Check(order.SequenceEqual([2u, 0u, 1u, 3u]));
        Check(WorldTabOrder.MoveRelative(order, 3u, 2u, after: false)); // drag SS tab before Kirlirger
        Check(order.SequenceEqual([3u, 2u, 0u, 1u]));
        Check(!WorldTabOrder.SynchronizeUnique(order, defaults)); // already valid & complete
    }

    private static void ProgressiveCacheAndKillInvalidation()
    {
        var now = new DateTimeOffset(2026, 12, 24, 6, 0, 0, TimeSpan.Zero);
        var anchorA = now.AddHours(-135);
        var anchorB = now.AddHours(-108);
        var anchorBNew = now.AddHours(-107); // > 60s newer -> indicates upstream kill!
        var useNewAnchorB = false;

        var zone960 = """{ "type": "zone", "id": 960, "spawn_points": [{ "x": 13.28, "y": 10.44, "eligible_ranks": ["S"] }, { "x": 14.92, "y": 36.14, "eligible_ranks": ["S"] }] }""";

        string RiftTimers() => $$"""
        {
          "worlds": [
            { "world": { "id": 1192, "name": "水晶塔", "label": "ShuiJingTa2", "dc": "豆豆柴" }, "instance_count": 1,
              "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{anchorA:O}}", "window_start": "{{anchorA.AddHours(84):O}}", "window_end": "{{anchorA.AddHours(132):O}}", "state": "forced", "percent": 100 }] },
            { "world": { "id": 1183, "name": "银泪湖", "label": "YinLeiHu2", "dc": "豆豆柴" }, "instance_count": 1,
              "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{(useNewAnchorB ? anchorBNew : anchorB):O}}", "window_start": "{{(useNewAnchorB ? anchorBNew : anchorB).AddHours(84):O}}", "window_end": "{{(useNewAnchorB ? anchorBNew : anchorB).AddHours(132):O}}", "state": "window", "percent": 50 }] }
          ]
        }
        """;

        var afkTimers = $$"""
        {
          "worlds": [
            { "world": { "id": 1192, "name": "水晶塔", "label": "ShuiJingTa2", "dc": "豆豆柴" }, "instance_count": 1,
              "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{anchorA:O}}", "window_start": "{{anchorA.AddHours(84):O}}", "window_end": "{{anchorA.AddHours(132):O}}", "state": "forced", "percent": 100 }] }
          ]
        }
        """;

        string AllTimers() => $$"""
        {
          "type": "timers", "region": "cn", "rank": "S",
          "results": [
            { "id": 10622, "worlds": {{JsonDocument.Parse(RiftTimers()).RootElement.GetProperty("worlds").GetRawText()}} },
            { "id": 13444, "worlds": {{JsonDocument.Parse(afkTimers).RootElement.GetProperty("worlds").GetRawText()}} },
            { "id": 10617, "worlds": {{JsonDocument.Parse(afkTimers).RootElement.GetProperty("worlds").GetRawText()}} },
            { "id": 8653, "worlds": {{JsonDocument.Parse(afkTimers).RootElement.GetProperty("worlds").GetRawText()}} },
            { "id": 13360, "worlds": {{JsonDocument.Parse(afkTimers).RootElement.GetProperty("worlds").GetRawText()}} }
          ]
        }
        """;

        var bearCalls = new List<(string Hunt, string World)>();
        var nestTimerCalls = 0;
        var nestZoneCalls = 0;
        var nest429Hits = 0;
        var nest429Handler = new DualSourceStubHandler((req, _) =>
        {
            nest429Hits++;
            var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            return r;
        });
        using (var nCache = new BucketFeedCache(nest429Handler, () => now))
        {
            var r1 = nCache.GetJsonOptionalAsync("https://nest.garlandtools.cn/api/hunts/timers?tracker=1&all_worlds=1&rank=S", false, CancellationToken.None).GetAwaiter().GetResult();
            var r2 = nCache.GetJsonOptionalAsync("https://nest.garlandtools.cn/api/hunts/timers?tracker=1&all_worlds=1&rank=S", false, CancellationToken.None).GetAwaiter().GetResult();
            Check(r1.Doc == null && r2.Doc == null && nest429Hits == 1 && nCache.IsNestPaused,
                $"Expected Nest 429 breaker after 1 hit, got hits={nest429Hits}, paused={nCache.IsNestPaused}");
        }
        // Disk cache persistence test: new instance within 25 min loads shared timers with 0 HTTP hits.
        var tempCachePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"hht-cache-{Guid.NewGuid():N}.json");
        try
        {
            var diskHits = 0;
            var diskHandler = new DualSourceStubHandler((_, _) => { diskHits++; return MakeJsonResp(AllTimers()); });
            using (var writer = new BucketFeedCache(diskHandler, () => now, diskCachePath: tempCachePath))
            {
                var (d1, c1) = writer.GetJsonOptionalAsync("https://nest.garlandtools.cn/api/hunts/timers?tracker=1&all_worlds=1&rank=S", false, CancellationToken.None).GetAwaiter().GetResult();
                using (d1) Check(d1 != null && !c1 && diskHits == 1, "Expected initial timers fetch to populate disk cache");
            }
            using (var readerCache = new BucketFeedCache(diskHandler, () => now.AddMinutes(10), diskCachePath: tempCachePath))
            {
                var (d2, c2) = readerCache.GetJsonOptionalAsync("https://nest.garlandtools.cn/api/hunts/timers?tracker=1&all_worlds=1&rank=S", false, CancellationToken.None).GetAwaiter().GetResult();
                using (d2) Check(d2 != null && c2 && diskHits == 1, $"Expected disk cache reuse within 25 min, got hits={diskHits}");
            }
        }
        finally
        {
            try { if (System.IO.File.Exists(tempCachePath)) System.IO.File.Delete(tempCachePath); } catch { }
        }
        var handler = new DualSourceStubHandler((req, body) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/public/huntmap"))
            {
                using var bd = JsonDocument.Parse(body);
                var hName = bd.RootElement.GetProperty("HuntName").GetString() ?? "";
                var wName = bd.RootElement.GetProperty("WorldName").GetString() ?? "";
                bearCalls.Add((hName, wName));
                var respBody = hName == "Narrow-rift"
                    ? """{"spawnPoints":[{"x":13.28,"y":10.44,"state":false}]}"""
                    : """{"spawnPoints":[{"x":15.83,"y":23.67,"state":false}]}""";
                return MakeJsonResp(respBody, remaining: 18);
            }
            if (url.Contains("/api/hunts/zones/")) { nestZoneCalls++; return MakeJsonResp(zone960); }
            if (url.Contains("/api/hunts/timers")) { nestTimerCalls++; return MakeJsonResp(AllTimers()); }
            return MakeJsonResp("""{"hasMore":false,"results":[]}""");
        });

        using var shared = new BucketFeedCache(handler, () => now);
        using var rift = new NarrowRiftBucketClient(shared, NestDirectSpotService.DefaultNestBaseUrl, () => now);
        using var afk = new AfkSpotClient(NestDirectSpotService.DefaultNestBaseUrl, shared, () => now);

        // 1. Progressive Rift fetch emits early timer snapshot first, then resolves green points one world at a time.
        var progressSnapshots = new List<NarrowRiftBucketSnapshot>();
        var finalRift = rift.FetchProgressiveAsync("豆豆柴", forceRefresh: false, s => progressSnapshots.Add(s), CancellationToken.None).GetAwaiter().GetResult();
        Check(progressSnapshots.Count >= 2 && progressSnapshots[0].PointsLoading && progressSnapshots[0].PendingPointList.Count == 2,
            $"Expected early pending snapshot with 2 worlds, got count={progressSnapshots.Count}, firstPending={progressSnapshots.FirstOrDefault()?.PendingPointList.Count}");
        Check(!finalRift.PointsLoading && finalRift.OpenStops.Count == 2 && bearCalls.Count == 2,
            $"Expected final 2 locked stops with 2 Bear calls, got stops={finalRift.OpenStops.Count}, bear={bearCalls.Count}");

        // 2. Reopening 10 minutes later stays completely cached (15-min TTL -> 0 new Bear calls).
        now = now.AddMinutes(10);
        var beforeReuse = bearCalls.Count;
        var reused = rift.FetchProgressiveAsync("豆豆柴", forceRefresh: false, _ => { }, CancellationToken.None).GetAwaiter().GetResult();
        Check(bearCalls.Count == beforeReuse && reused.OpenStops.Count == 2,
            $"Expected zero Bear calls within 15-min TTL, got {bearCalls.Count - beforeReuse}");

        // 3. Local kill invalidates ONLY the killed world's Bear cache (水晶塔), leaving 银泪湖 and shared Nest timers cached!
        bearCalls.Clear();
        var evicted = shared.InvalidateMobDeath(NarrowRiftBucketClient.MobId, NarrowRiftBucketClient.TerritoryId,
            NarrowRiftBucketClient.HuntKey, "水晶塔", "ShuiJingTa2", invalidateTimers: false);
        Check(evicted, "Expected local kill to evict 水晶塔 Bear cache");
        _ = rift.FetchProgressiveAsync("豆豆柴", forceRefresh: false, _ => { }, CancellationToken.None).GetAwaiter().GetResult();
        Check(bearCalls.Count == 1 && bearCalls[0].World == "水晶塔" && nestTimerCalls == 1,
            $"Expected only 水晶塔 re-queried and shared timers kept at 1, got bear=[{string.Join(",", bearCalls.Select(x => x.World))}] timers={nestTimerCalls}");

        // 4. Newer upstream anchor_at for 银泪湖 invalidates ONLY 银泪湖 (forceRefresh after 5-min manual cooldown).
        bearCalls.Clear();
        useNewAnchorB = true;
        now = now.AddMinutes(6);
        _ = rift.FetchProgressiveAsync("豆豆柴", forceRefresh: true, _ => { }, CancellationToken.None).GetAwaiter().GetResult();
        Check(bearCalls.Any(x => x.World == "银泪湖"), "Expected 银泪湖 re-queried on newer anchor_at");

        // Verify non-forced anchor_at detection directly leaves untouched worlds intact.
        bearCalls.Clear();
        shared.RecordAnchorAndDetectNewKill(NarrowRiftBucketClient.MobId, NarrowRiftBucketClient.TerritoryId,
            NarrowRiftBucketClient.HuntKey, "银泪湖", "YinLeiHu2", 0u, anchorBNew.AddMinutes(10).ToUnixTimeMilliseconds());
        _ = rift.FetchProgressiveAsync("豆豆柴", forceRefresh: false, _ => { }, CancellationToken.None).GetAwaiter().GetResult();
        Check(bearCalls.Count == 1 && bearCalls[0].World == "银泪湖",
            $"Expected only 银泪湖 re-queried after anchor_at change, got [{string.Join(",", bearCalls.Select(x => x.World))}]");

        // 5. Progressive AFK fetch with activeHuntKey fetches Bear points ONLY for the active hunt (zero traffic for unselected zones).
        bearCalls.Clear();
        var afkProg = new List<AfkSpotSnapshot>();
        var afkFinal = afk.FetchProgressiveAsync("豆豆柴", includeSoon: false, forceRefresh: false, "Ihnuxokiy",
            s => afkProg.Add(s), CancellationToken.None).GetAwaiter().GetResult();
        Check(afkProg.Count >= 1 && bearCalls.Count == 1 && bearCalls[0].Hunt == "Ihnuxokiy" && nestTimerCalls == 2,
            $"Expected only active AFK hunt Ihnuxokiy queried reusing shared timers, got bear=[{string.Join(",", bearCalls.Select(x => x.Hunt))}] timers={nestTimerCalls}");
        Check(afkFinal.Blocks.All(b => b.ForcedWorldCount == 1),
            "Expected all 3 AFK cards to report timer counts even while only active hunt fetches green points");

        // 6. Bear network exception trips the 15s circuit-breaker immediately.
        var netHits = 0;
        var netFailHandler = new DualSourceStubHandler((_, _) =>
        {
            netHits++;
            throw new HttpRequestException("simulated outage");
        });
        using var netCache = new BucketFeedCache(netFailHandler, () => now);
        var nf1 = netCache.PostBearHuntMapAsync(NestDirectSpotService.DefaultBearHuntMapUrl, "Aglaope", "银泪湖", false, CancellationToken.None).GetAwaiter().GetResult();
        var nf2 = netCache.PostBearHuntMapAsync(NestDirectSpotService.DefaultBearHuntMapUrl, "Aglaope", "水晶塔", false, CancellationToken.None).GetAwaiter().GetResult();
        Check(nestZoneCalls == 0, $"Expected 0 HTTP zone calls with built-in spawn points, got {nestZoneCalls}");
        // 7. Zero-traffic local Sonar S-rank kill immediately transitions a cached world to Cooling without re-querying timers.
        var timersBeforeLocalKill = nestTimerCalls;
        shared.RecordLocalSKill(NarrowRiftBucketClient.MobId, "水晶塔", 0u, now.AddMinutes(-1).ToUnixTimeMilliseconds());
        var afterLocalKill = rift.FetchProgressiveAsync("豆豆柴", forceRefresh: false, _ => { }, CancellationToken.None).GetAwaiter().GetResult();
        Check(nestTimerCalls == timersBeforeLocalKill && afterLocalKill.CoolingWorlds.Any(w => w.WorldName == "水晶塔"),
            $"Expected local Sonar S kill to mark 水晶塔 Cooling with 0 timer requests, got timers={nestTimerCalls} (was {timersBeforeLocalKill})");
        // Verify exact instance isolation: a line-0 or line-1 local kill must NOT falsely cool line 2.
        shared.RecordLocalSKill(NarrowRiftBucketClient.MobId, "多线测试服", 0u, now.AddMinutes(-1).ToUnixTimeMilliseconds());
        shared.RecordLocalSKill(NarrowRiftBucketClient.MobId, "多线测试服", 1u, now.AddMinutes(-1).ToUnixTimeMilliseconds());
        Check(shared.GetLatestLocalSKillMs(NarrowRiftBucketClient.MobId, "多线测试服", 1u) > 0 &&
              shared.GetLatestLocalSKillMs(NarrowRiftBucketClient.MobId, "多线测试服", 2u) == 0,
            "Local S kill on line 0/1 must never leak onto line 2");
        Check(nf1.Doc == null && nf2.Doc == null && nf2.RateLimited && netHits == 1 && netCache.IsBearPaused,
            $"Expected Bear network failure circuit-breaker after 1 hit, got hits={netHits}, paused={netCache.IsBearPaused}");
    }

    private static HttpResponseMessage MakeJsonResp(string body, int? remaining = null, int? resetSec = null)
    {
        var resp = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (remaining.HasValue) resp.Headers.TryAddWithoutValidation("RateLimit-Remaining", remaining.Value.ToString());
        if (resetSec.HasValue) resp.Headers.TryAddWithoutValidation("RateLimit-Reset", resetSec.Value.ToString());
        return resp;
    }

    private sealed class DualSourceStubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false) : "";
            return responder(request, body);
        }
    }

    private sealed class CountingStubHandler(Func<string, string> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = responder(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private static void SpotArrivalStateLifecycle()
    {
        // Same-DC guard: allow same DC, block cross-DC cleanly before starting travel
        Check(SpotArrivalState.TryCheckSameDataCenterForSpot("红茶川", "豆豆柴", "水晶塔", "豆豆柴", out var sameErr) && sameErr.Length == 0);
        Check(!SpotArrivalState.TryCheckSameDataCenterForSpot("红茶川", "", "红玉海", "", out var crossErr) &&
              crossErr.Contains("陆行鸟") && crossErr.Contains("豆豆柴"));

        var sm = new SpotArrivalState();
        long t = 1000;
        sm.Begin(1192, 956, 695, new Vector2(16.54f, 16.79f), "水晶塔 迷津 #5", needTeleport: true, t);
        Check(sm.Active && sm.Phase == SpotArrivalPhase.WaitingForZone);

        // Still travelling cross-world -> stays WaitingForZone
        var travelCtx = new SpotArrivalContext(
            LoggedIn: true, AreaReady: true, VisitingWorld: true, InCombat: false, Dead: false, Casting: false,
            InFlight: false, Mounted: false, CurrentWorld: 1183, CurrentTerritory: 130, CurrentMap: 13,
            PlayerPosition: Vector3.Zero, CrystalTravelBusy: true, CrystalTravelStatus: "正在前往水晶塔",
            NavOwnsMovement: false, NavInterrupted: false, NavMessage: "");
        Check(sm.Step(travelCtx, t += 500) == SpotArrivalCommand.None);
        Check(sm.Phase == SpotArrivalPhase.WaitingForZone);

        // Arrived in 水晶塔 · 迷津 -> switches to WaitingForNavMesh and emits ResolveAndMove
        var arrivedCtx = travelCtx with
        {
            VisitingWorld = false, CrystalTravelBusy = false, CurrentWorld = 1192, CurrentTerritory = 956, CurrentMap = 695
        };
        Check(sm.Step(arrivedCtx, t += 500) == SpotArrivalCommand.None);
        Check(sm.Phase == SpotArrivalPhase.WaitingForNavMesh);
        Check(sm.Step(arrivedCtx, t += 500) == SpotArrivalCommand.ResolveAndMove);

        // Flight starts toward floor Y=10 -> finishes while hovering at Y=15 (>3.2m above floor) -> RetryLowerFlight once -> then RequestDismount -> InFlight=false completes!
        sm.NotifyMoveStarted(new Vector3(100, 10, 200), t);
        Check(sm.Phase == SpotArrivalPhase.MovingToSpot);
        var hoveringHigh = arrivedCtx with { NavOwnsMovement = false, InFlight = true, Mounted = true, PlayerPosition = new Vector3(100, 15, 200) };
        Check(sm.Step(hoveringHigh, t += 500) == SpotArrivalCommand.None);
        Check(sm.Phase == SpotArrivalPhase.Landing);
        Check(sm.Step(hoveringHigh, t += 100) == SpotArrivalCommand.RetryLowerFlight);
        sm.NotifyLowerFlightRetried(t);
        Check(sm.Phase == SpotArrivalPhase.MovingToSpot);

        // Now hovering near ground Y=11.5 -> enters Landing -> issues RequestDismount -> lands!
        var hoveringLow = hoveringHigh with { PlayerPosition = new Vector3(100, 11.5f, 200) };
        Check(sm.Step(hoveringLow, t += 500) == SpotArrivalCommand.None);
        Check(sm.Phase == SpotArrivalPhase.Landing);
        Check(sm.Step(hoveringLow, t += 100) == SpotArrivalCommand.RequestDismount);

        var landed = hoveringLow with { InFlight = false, Mounted = false, PlayerPosition = new Vector3(100, 10.1f, 200) };
        Check(sm.Step(landed, t += 300) == SpotArrivalCommand.None);
        Check(!sm.Active && sm.Status.Contains("已抵达并落地"));

        // User interruption during flight immediately stops without retrying
        sm.Begin(1192, 956, 695, new Vector2(16.54f, 16.79f), "水晶塔 迷津 #5", needTeleport: false, t);
        sm.NotifyMoveStarted(new Vector3(100, 10, 200), t);
        var interrupted = arrivedCtx with { NavOwnsMovement = false, NavInterrupted = true, NavMessage = "用户已停止移动" };
        Check(sm.Step(interrupted, t += 300) == SpotArrivalCommand.None);
        Check(!sm.Active && sm.Status.Contains("用户已停止移动"));
    }

    private static void SSSessionLifecycleGuards()
    {
        var tracker = new SSMinionSessionTracker();
        var t0 = new DateTimeOffset(2026, 12, 19, 15, 0, 0, TimeSpan.Zero);

        // 1. Ordinary S spawn (9331 without prior 9332) must NOT trigger boss broadcast
        Check(tracker.HandleLogMessage(SSMinionCatalog.BossSpawnedLogMessageId, 961, 1183, t0) == SSLogOutcome.None);

        // 2. Recon started (9332) -> all minions killed (9331) -> BossSpawned ONCE; second 9331 ignored
        Check(tracker.HandleLogMessage(SSMinionCatalog.ReconStartedLogMessageId, 961, 1183, t0) == SSLogOutcome.ReconStarted);
        Check(tracker.HandleLogMessage(SSMinionCatalog.BossSpawnedLogMessageId, 961, 1183, t0.AddMinutes(3)) == SSLogOutcome.BossSpawned);
        Check(tracker.HandleLogMessage(SSMinionCatalog.BossSpawnedLogMessageId, 961, 1183, t0.AddMinutes(4)) == SSLogOutcome.None);

        // 3. Recon started (9332) -> failed/withdrawn (9334) -> subsequent 9331 MUST NOT broadcast
        Check(tracker.HandleLogMessage(SSMinionCatalog.ReconStartedLogMessageId, 961, 1183, t0.AddMinutes(10)) == SSLogOutcome.ReconStarted);
        Check(tracker.HandleLogMessage(SSMinionCatalog.ReconFailedLogMessageId, 961, 1183, t0.AddMinutes(15)) == SSLogOutcome.ReconFailed);
        Check(tracker.HandleLogMessage(SSMinionCatalog.BossSpawnedLogMessageId, 961, 1183, t0.AddMinutes(16)) == SSLogOutcome.None);

        // 4. Zone change or timeout clears recon session
        Check(tracker.HandleLogMessage(SSMinionCatalog.ReconStartedLogMessageId, 961, 1183, t0.AddMinutes(20)) == SSLogOutcome.ReconStarted);
        tracker.OnTerritoryChanged(960);
        Check(tracker.HandleLogMessage(SSMinionCatalog.BossSpawnedLogMessageId, 961, 1183, t0.AddMinutes(21)) == SSLogOutcome.None);

        Check(tracker.HandleLogMessage(SSMinionCatalog.ReconStartedLogMessageId, 961, 1183, t0.AddMinutes(30)) == SSLogOutcome.ReconStarted);
        Check(tracker.HandleLogMessage(SSMinionCatalog.BossSpawnedLogMessageId, 961, 1183, t0.AddMinutes(45)) == SSLogOutcome.None);

        // 5. Late arrival sighting of a living minion arms session -> 9331 fires BossSpawned
        tracker.ArmFromSighting(1187, 1183, t0.AddMinutes(50));
        Check(tracker.HandleLogMessage(SSMinionCatalog.BossSpawnedLogMessageId, 1187, 1183, t0.AddMinutes(52)) == SSLogOutcome.BossSpawned);
    }

    private static void Nest429NoCachePoison()
    {
        var now = new DateTimeOffset(2026, 12, 28, 1, 0, 0, TimeSpan.Zero);
        var anchor = now.AddHours(-100);
        var timersJson = $$"""
        {
          "type": "timers", "region": "cn", "rank": "S",
          "results": [
            {
              "id": 10622,
              "worlds": [
                { "world": { "id": 1201, "name": "红茶川", "label": "HongChaChuan2", "dc": "豆豆柴" }, "instance_count": 1,
                  "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{anchor:O}}", "window_start": "{{anchor.AddHours(84):O}}", "window_end": "{{anchor.AddHours(132):O}}", "state": "window", "percent": 33.3 }] }
              ]
            }
          ]
        }
        """;
        var obsTs = anchor.AddHours(2).ToUnixTimeMilliseconds();
        var histOkJson = $$"""
        {
          "type": "history", "hasMore": false, "results": [
            { "territoryId": "960", "worldName": "红茶川", "rank": "B", "x": "8.23", "y": "20.42", "lastUpdated": {{obsTs}} }
          ]
        }
        """;
        var rateLimitNest = true;
        var histHits = 0;
        var handler = new DualSourceStubHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/public/huntmap"))
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            if (url.Contains("/api/hunts/timers"))
                return MakeJsonResp(timersJson);
            if (url.Contains("/api/hunts/snapshot"))
                return rateLimitNest
                    ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}", Encoding.UTF8, "application/json") }
                    : MakeJsonResp("""{"results":[]}""");
            if (url.Contains("/api/hunts/history"))
            {
                histHits++;
                if (rateLimitNest)
                {
                    var r429 = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
                    r429.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
                    return r429;
                }
                return MakeJsonResp(histOkJson);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var cache = new BucketFeedCache(handler, () => now);
        using var service = new NestDirectSpotService(cache, utcNow: () => now);
        var snap1 = service.FetchNarrowRiftAsync("豆豆柴", forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(snap1.OpenStops.Count == 0, $"Expected 0 stops when Nest returns 429, got {snap1.OpenStops.Count}");
        Check(snap1.UnmappedOpenWorlds.Count == 1, $"Expected 1 unmapped world when Nest fails, got {snap1.UnmappedOpenWorlds.Count}");
        Check(snap1.SourceSummary != null && snap1.SourceSummary.Contains("限流"), $"Expected rate-limit status hint, got '{snap1.SourceSummary}'");

        // Advance past the 60s Nest backoff (still well inside 25-min TTL) and recover Nest.
        now = now.AddSeconds(65);
        rateLimitNest = false;
        var snap2 = service.FetchNarrowRiftAsync("豆豆柴", forceRefresh: false, CancellationToken.None).GetAwaiter().GetResult();
        Check(histHits >= 1, $"Expected Nest history retry after backoff (cache must not be poisoned), histHits={histHits}");
        // Built-in 960 has 9 S points; 1 observation (8.23, 20.42) eliminates point #1 -> 8 remaining green points.
        Check(snap2.OpenStops.Count == 8 && !snap2.OpenStops.Any(s => s.PointId == 1),
            $"Expected 8 real green stops excluding #1 after recovery, got {snap2.OpenStops.Count}");
    }

    private static void BearFirstTimersAndManualCacheOnly()
    {
        var now = new DateTimeOffset(2026, 12, 28, 2, 0, 0, TimeSpan.Zero);
        var deathSec = now.AddHours(-100).ToUnixTimeSeconds();
        var bearTimersJson = $$"""
        {
          "timers": [
            { "huntName": "Narrow-rift", "huntKey": "Narrow-rift", "worldName": "红茶川", "lastDeathTime": {{deathSec}}, "isMaint": false, "missingCounter": 0.0 }
          ]
        }
        """;
        var bearSingleMapJson = """{"spawnPoints":[{"x":17.61,"y":30.31,"state":false}]}""";
        var tempPath = Path.Combine(Path.GetTempPath(), $"hh_bear_pc_{Guid.NewGuid():N}.json");
        int bearPageHits = 0, bearTimerHits = 0, bearMapHits = 0, nestHits = 0;
        var failBear = false;

        var handler = new DualSourceStubHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("nest.garlandtools.cn"))
            {
                nestHits++;
                var anchor = now.AddHours(-100);
                return MakeJsonResp($$"""
                {
                  "type": "timers", "region": "cn", "rank": "S",
                  "results": [
                    { "id": 10622, "worlds": [
                      { "world": { "id": 1201, "name": "红茶川", "label": "HongChaChuan2", "dc": "豆豆柴" }, "instance_count": 1,
                        "timers": [{ "instance": 0, "anchor": "kill", "anchor_at": "{{anchor:O}}", "window_start": "{{anchor.AddHours(84):O}}", "window_end": "{{anchor.AddHours(132):O}}", "state": "window", "percent": 33.3 }] }
                    ]}
                  ]
                }
                """);
            }
            if (url == "https://tracker.beartoolkit.com/")
            {
                bearPageHits++;
                return new HttpResponseMessage(failBear ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
                {
                    Content = new StringContent("""<input name="csrfmiddlewaretoken" value="test-csrf-token-123456">""", Encoding.UTF8, "text/html")
                };
            }
            if (url.Contains("/api/lastDeathTimers"))
            {
                bearTimerHits++;
                return failBear
                    ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}", Encoding.UTF8, "application/json") }
                    : MakeJsonResp(bearTimersJson, remaining: 18);
            }
            if (url.Contains("/public/huntmap"))
            {
                bearMapHits++;
                return MakeJsonResp(bearSingleMapJson, remaining: 17);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        try
        {
            using (var cache = new BucketFeedCache(handler, () => now, diskCachePath: tempPath))
            using (var service = new NestDirectSpotService(cache, utcNow: () => now, bearTrackerRootUrl: BucketFeedCache.DefaultBearTrackerRoot))
            {
                // 1. cacheOnly with empty disk performs 0 HTTP requests
                var empty = service.FetchNarrowRiftAsync("豆豆柴", forceRefresh: false, CancellationToken.None, cacheOnly: true).GetAwaiter().GetResult();
                Check(bearPageHits == 0 && bearTimerHits == 0 && bearMapHits == 0 && nestHits == 0, "cacheOnly must make 0 HTTP calls");
                Check(empty.OpenStops.Count == 0 && empty.WarningNote != null && empty.WarningNote.Contains("刷新"), "Expected manual refresh prompt when uncached");

                // 2. Manual fetch hits Bear ONLY (0 Nest calls) and locks single point #6 (17.61, 30.31)
                var live = service.FetchNarrowRiftAsync("豆豆柴", forceRefresh: true, CancellationToken.None, cacheOnly: false).GetAwaiter().GetResult();
                Check(bearPageHits == 1 && bearTimerHits == 1 && bearMapHits == 1 && nestHits == 0,
                    $"Expected Bear-only fetch (1/1/1/0), got page={bearPageHits} timers={bearTimerHits} map={bearMapHits} nest={nestHits}");
                Check(live.OpenStops.Count == 1 && live.OpenStops[0].WorldName == "红茶川" && live.OpenStops[0].PointId == 6,
                    $"Expected 1 locked Bear stop #6, got {live.OpenStops.Count}");
            }

            // 3. Reload from disk after 90 min: single-point Bear map stays valid (2h TTL) -> 0 HTTP calls in cacheOnly
            now = now.AddMinutes(90);
            using (var reloaded = new BucketFeedCache(handler, () => now, diskCachePath: tempPath))
            using (var svc2 = new NestDirectSpotService(reloaded, utcNow: () => now, bearTrackerRootUrl: BucketFeedCache.DefaultBearTrackerRoot))
            {
                var fromDisk = svc2.FetchNarrowRiftAsync("豆豆柴", forceRefresh: false, CancellationToken.None, cacheOnly: true).GetAwaiter().GetResult();
                Check(bearTimerHits == 1 && bearMapHits == 1 && nestHits == 0, "cacheOnly disk reload must make 0 HTTP calls");
                Check(fromDisk.OpenStops.Count == 1 && fromDisk.OpenStops[0].PointId == 6, "Expected persisted single-point stop #6");

                // 4. Manual refresh at +90m refreshes timers (25m TTL expired) while reusing single-point map (2h TTL still fresh!)
                var refreshed = svc2.FetchNarrowRiftAsync("豆豆柴", forceRefresh: false, CancellationToken.None, cacheOnly: false).GetAwaiter().GetResult();
                Check(bearTimerHits == 2 && bearMapHits == 1 && nestHits == 0,
                    $"Expected single-point 2h TTL reuse (timers=2 map=1 nest=0), got timers={bearTimerHits} map={bearMapHits} nest={nestHits}");
                Check(refreshed.OpenStops.Count == 1 && refreshed.OpenStops[0].PointId == 6, "Expected stop #6 preserved");
            }

            // 5. When Bear timers fail, service falls back to Nest timers cleanly
            failBear = true;
            using (var fbCache = new BucketFeedCache(handler, () => now.AddMinutes(10)))
            using (var fbSvc = new NestDirectSpotService(fbCache, utcNow: () => now.AddMinutes(10), bearTrackerRootUrl: BucketFeedCache.DefaultBearTrackerRoot))
            {
                var fb = fbSvc.FetchNarrowRiftAsync("豆豆柴", forceRefresh: true, CancellationToken.None, cacheOnly: false).GetAwaiter().GetResult();
                Check(nestHits >= 1 && fb.TotalOpen == 1, $"Expected Nest timers fallback when Bear fails, nestHits={nestHits} open={fb.TotalOpen}");
            }
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static void SharedBearTimersAndAuditFixes()
    {
        var now = new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
        var killSec = now.AddHours(-10).ToUnixTimeSeconds();
        var postCalls = 0;
        var csrfCalls = 0;
        var handler = new DualSourceStubHandler((req, body) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.EndsWith("api/lastDeathTimers", StringComparison.OrdinalIgnoreCase))
            {
                postCalls++;
                if (body.Contains("红茶川") && body.Contains("水晶塔"))
                    return MakeJsonResp($$"""{"timers":[{"worldName":"红茶川","huntName":"Narrow-rift","huntKey":"Narrow-rift","isMaint":false,"missingCounter":0,"lastDeathTime":{{killSec}}},{"worldName":"水晶塔","huntName":"Narrow-rift","huntKey":"Narrow-rift","isMaint":false,"missingCounter":0,"lastDeathTime":{{killSec}}}]}""");
                if (body.Contains("紫水栈桥"))
                    return MakeJsonResp($$"""{"timers":[{"worldName":"紫水栈桥","huntName":"Narrow-rift","huntKey":"Narrow-rift","isMaint":false,"missingCounter":0,"lastDeathTime":{{killSec}}}]}""");
                return MakeJsonResp("""{"timers":[]}""");
            }
            if (url.Contains("tracker.beartoolkit.com"))
            {
                csrfCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""<input name="csrfmiddlewaretoken" value="tok1">""", Encoding.UTF8, "text/html")
                };
            }
            return MakeJsonResp("""{"timers":[]}""");
        });

        using (var shared = new BucketFeedCache(handler, () => now))
        using (var bear = new BearSKillClient(shared, utcNow: () => now))
        {
            var mobMap = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase) { ["Narrow-rift"] = NarrowRiftBucketClient.MobId };
            // 1. First query populates shared cache for 红茶川 + 水晶塔
            var r1 = shared.PostBearLastDeathTimersAsync(BucketFeedCache.DefaultBearTrackerRoot, ["红茶川", "水晶塔"], false, CancellationToken.None).GetAwaiter().GetResult();
            using (r1.Doc) { Check(r1.Doc != null && postCalls == 1 && csrfCalls == 1); }

            // 2. BearSKillClient querying a subset (红茶川) MUST hit shared cache with 0 extra HTTP requests!
            var k1 = bear.QueryKillsAsync(["红茶川"], mobMap, CancellationToken.None).GetAwaiter().GetResult();
            Check(k1.Count == 1 && k1[0].WorldName == "红茶川" && postCalls == 1 && csrfCalls == 1,
                $"Expected BearSKillClient to reuse shared cache with 0 extra POSTs, got postCalls={postCalls}");

            // 3. Querying an uncovered world (紫水栈桥) fetches ONLY 紫水栈桥 and merges into cache without losing 红茶川!
            var k2 = bear.QueryKillsAsync(["紫水栈桥"], mobMap, CancellationToken.None).GetAwaiter().GetResult();
            Check(k2.Count == 1 && k2[0].WorldName == "紫水栈桥" && postCalls == 2,
                $"Expected merge fetch for uncovered world, got postCalls={postCalls}, count={k2.Count}");
            var rMerged = shared.PostBearLastDeathTimersAsync(BucketFeedCache.DefaultBearTrackerRoot, ["红茶川", "水晶塔", "紫水栈桥"], false, CancellationToken.None).GetAwaiter().GetResult();
            using (rMerged.Doc) { Check(rMerged.Doc != null && rMerged.FromCache && postCalls == 2, "Expected merged 3-world cache hit"); }

            // 4. Instance-precise eviction: killing line 1 must NOT evict line 2 Bear huntmap cache
            var hpCalls = 0;
            var instHandler = new DualSourceStubHandler((req, _) =>
            {
                hpCalls++;
                return MakeJsonResp("""{"spawnPoints":[{"x":8.23,"y":20.42,"state":false}]}""");
            });
            using var instCache = new BucketFeedCache(instHandler, () => now);
            var h1 = instCache.PostBearHuntMapAsync(NestDirectSpotService.DefaultBearHuntMapUrl, "Narrow-rift 1", "红茶川", false, CancellationToken.None).GetAwaiter().GetResult();
            var h2 = instCache.PostBearHuntMapAsync(NestDirectSpotService.DefaultBearHuntMapUrl, "Narrow-rift 2", "红茶川", false, CancellationToken.None).GetAwaiter().GetResult();
            using (h1.Doc) using (h2.Doc) { Check(hpCalls == 2); }
            instCache.InvalidateMobDeath(NarrowRiftBucketClient.MobId, NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.HuntKey, "红茶川", displayInst: 1u);
            Check(!instCache.HasFreshBearCache(NestDirectSpotService.DefaultBearHuntMapUrl, "Narrow-rift 1", "红茶川", false), "Line 1 cache should be evicted");
            Check(instCache.HasFreshBearCache(NestDirectSpotService.DefaultBearHuntMapUrl, "Narrow-rift 2", "红茶川", false), "Line 2 cache must stay intact");
        }

        // 5. CSRF page returning low RateLimit-Remaining must pause immediately and NEVER send POST api/lastDeathTimers
        var pausedPostCalls = 0;
        var pausedHandler = new DualSourceStubHandler((req, _) =>
        {
            if (req.RequestUri!.ToString().EndsWith("api/lastDeathTimers", StringComparison.OrdinalIgnoreCase))
            {
                pausedPostCalls++;
                return MakeJsonResp("""{"timers":[]}""");
            }
            var page = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""<input name="csrfmiddlewaretoken" value="tok2">""", Encoding.UTF8, "text/html")
            };
            page.Headers.TryAddWithoutValidation("RateLimit-Remaining", "5");
            page.Headers.TryAddWithoutValidation("RateLimit-Reset", "30");
            return page;
        });
        using (var pausedCache = new BucketFeedCache(pausedHandler, () => now))
        {
            var pr = pausedCache.PostBearLastDeathTimersAsync(BucketFeedCache.DefaultBearTrackerRoot, ["红茶川"], false, CancellationToken.None).GetAwaiter().GetResult();
            using (pr.Doc) { Check(pr.Doc == null && pr.RateLimited && pausedPostCalls == 0 && pausedCache.IsBearPaused, "CSRF rate-limit must block POST"); }
        }

        // 6. ParseBearAllTimers drops out-of-range future lastDeathTime; ParseObservations drops inst > 9
        using (var badTimerDoc = JsonDocument.Parse("""{"timers":[{"worldName":"红茶川","huntName":"Narrow-rift","huntKey":"Narrow-rift","isMaint":false,"missingCounter":0,"lastDeathTime":9999999999999}]}"""))
        {
            var rows = NestDirectSpotService.ParseBearAllTimers(badTimerDoc.RootElement, NarrowRiftBucketClient.MobId, ["豆豆柴"], now);
            Check(rows.Any(r => r.WorldName == "红茶川" && r.AnchorAt == null), "Extreme future timestamp must not throw or populate anchor");
        }
        using (var badObsDoc = JsonDocument.Parse($$"""{"results":[{"worldName":"红茶川","territoryId":960,"instance":12,"x":8.23,"y":20.42,"lastUpdated":{{now.ToUnixTimeMilliseconds()}},"rank":"B"}]}"""))
        {
            var obs = NestDirectSpotService.ParseObservations(badObsDoc.RootElement, 960);
            Check(obs.Count == 0, "Instance > 9 must be skipped instead of folded into instance 0");
        }
    }

    private static void ComplementAndMacroShareChecks()
    {
        // 1. Macro share code round-trip and tamper rejection
        var src = new HuntPointMacroSettings
        {
            A = "/sh A测试<flag>",
            S = "/sh S测试<flag>",
            TrafficMacroTemplate = "/sh 堵车测试<flag>",
            TriggerThanksTemplate = "/sh 谢谢<名单>",
            Custom = [new HuntCustomMacro { Id = HuntPointMacroSettings.DefaultTransferMacroId, Name = "转站宏", Text = "/sh 转站测试<水晶坐标>" }],
        };
        var code = HuntMacroShareCode.Export(src, "/sh 狭缝测试<flag>");
        Check(code.StartsWith(HuntMacroShareCode.Prefix, StringComparison.Ordinal));
        var dst = new HuntPointMacroSettings();
        Check(HuntMacroShareCode.TryImport(code, dst, out var riftOut, out var err) && err.Length == 0, $"Import failed: {err}");
        Check(dst.A == src.A && dst.S == src.S && dst.TrafficMacroTemplate == src.TrafficMacroTemplate &&
              riftOut == "/sh 狭缝测试<flag>" &&
              dst.Custom.First(m => m.Id == HuntPointMacroSettings.DefaultTransferMacroId).Text == "/sh 转站测试<水晶坐标>");
        Check(!HuntMacroShareCode.TryImport(code[..^1] + (code[^1] == 'A' ? 'B' : 'A'), new HuntPointMacroSettings(), out _, out _),
            "Tampered share code must fail checksum");

        // 2. Bear single-point skips Nest; Bear multi-point triggers Nest complement and narrows via intersection + persists nest-obs to disk
        var now = new DateTimeOffset(2026, 12, 30, 1, 0, 0, TimeSpan.Zero);
        var anchorSec = now.AddHours(-100).ToUnixTimeSeconds();
        var obsMs = now.AddHours(-5).ToUnixTimeMilliseconds();
        var tempCache = Path.Combine(Path.GetTempPath(), $"hht-comp-{Guid.NewGuid():N}.json");
        var nestCalls = 0;
        var bearMultiMode = false;
        var handler = new DualSourceStubHandler((req, body) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.EndsWith("api/lastDeathTimers", StringComparison.OrdinalIgnoreCase))
                return MakeJsonResp($$"""{"timers":[{"worldName":"红茶川","huntName":"Narrow-rift","huntKey":"Narrow-rift","isMaint":false,"missingCounter":0,"lastDeathTime":{{anchorSec}}}]}""");
            if (url.Contains("tracker.beartoolkit.com") && !url.Contains("huntmap"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""<input name="csrfmiddlewaretoken" value="t">""", Encoding.UTF8, "text/html") };
            if (url.Contains("public/huntmap"))
                return bearMultiMode
                    ? MakeJsonResp("""{"spawnPoints":[{"x":8.23,"y":20.42,"state":false},{"x":11.93,"y":22.02,"state":false}]}""")
                    : MakeJsonResp("""{"spawnPoints":[{"x":8.23,"y":20.42,"state":false}]}""");
            if (url.Contains("/api/hunts/snapshot"))
            {
                nestCalls++;
                return MakeJsonResp("""{"results":[]}""");
            }
            if (url.Contains("/api/hunts/history"))
            {
                nestCalls++;
                return url.Contains("rank=B")
                    ? MakeJsonResp($$"""{"hasMore":false,"results":[{"worldName":"红茶川","territoryId":960,"instance":0,"x":8.23,"y":20.42,"lastUpdated":{{obsMs}},"rank":"B"}]}""")
                    : MakeJsonResp("""{"hasMore":false,"results":[]}""");
            }
            return MakeJsonResp("""{"results":[]}""");
        });

        try
        {
            // Single-point Bear lock => ZERO Nest calls!
            using (var c1 = new BucketFeedCache(handler, () => now))
            using (var s1 = new NestDirectSpotService(c1, utcNow: () => now, bearTrackerRootUrl: BucketFeedCache.DefaultBearTrackerRoot))
            {
                var snap = s1.FetchNarrowRiftAsync("豆豆柴", false, CancellationToken.None).GetAwaiter().GetResult();
                Check(snap.OpenStops.Count == 1 && nestCalls == 0, $"Single-locked Bear world must make 0 Nest calls, got {nestCalls}");
            }

            // Multi-point Bear (points #1 & #2) => Nest complement excludes #1 => narrows to #2 AND persists nest-obs across reload!
            bearMultiMode = true;
            using (var c2 = new BucketFeedCache(handler, () => now, diskCachePath: tempCache))
            using (var s2 = new NestDirectSpotService(c2, utcNow: () => now, bearTrackerRootUrl: BucketFeedCache.DefaultBearTrackerRoot))
            {
                var snap = s2.FetchNarrowRiftAsync("豆豆柴", false, CancellationToken.None).GetAwaiter().GetResult();
                Check(snap.OpenStops.Count == 1 && snap.OpenStops[0].PointId == 2 && nestCalls >= 2,
                    $"Expected Bear+Nest complement to narrow to #2, got count={snap.OpenStops.Count}, pid={(snap.OpenStops.Count > 0 ? snap.OpenStops[0].PointId : 0)}, nestCalls={nestCalls}");
                var summary = s2.GetCacheSummary();
                Check(summary.HasTimers && summary.BearPointCount >= 1 && summary.NestObsGroupCount >= 1,
                    $"Expected cache summary populated, got {summary}");
            }

            // Reload from disk: cacheOnly read uses persisted nest-obs too with 0 HTTP calls!
            var callsBeforeReload = nestCalls;
            using (var c3 = new BucketFeedCache(handler, () => now.AddMinutes(5), diskCachePath: tempCache))
            {
                Check(c3.GetPointCenterCacheSummary(BucketFeedCache.DefaultBearTrackerRoot).NestObsGroupCount >= 1 &&
                      nestCalls == callsBeforeReload, "Persisted nest-obs must survive reload with 0 HTTP calls");
            }
        }
        finally
        {
            if (File.Exists(tempCache)) File.Delete(tempCache);
        }
    }

    private static void TriggerThanksAutoAndSplitChecks()
    {
        var catalog = HuntFinderWorldCatalog.ForTriggerThanks(
            [new(101, "银泪湖", "猫小胖", 0), new(102, "水晶塔", "豆豆柴", 0), new(103, "紫水栈桥", "猫小胖", 0)], true);
        var p1 = new HuntHelper.Managers.Hunts.Models.HuntTrigger("甲", 101, "银泪湖");
        var p2 = new HuntHelper.Managers.Hunts.Models.HuntTrigger("乙", 102, "水晶塔");

        // 1. Single unified template with <共同词> handles both 1 and 2+ automatically
        Check(HuntTriggerThanks.TryRenderAuto("/sh 感谢【<名单>】的<共同词>触发", "/sh ignored", [p1], catalog, out var one, out _) &&
              one == "/sh 感谢【甲@银泪湖】的触发", $"Unexpected 1-player <共同词> result: {one}");
        Check(HuntTriggerThanks.TryRenderAuto("/sh 感谢【<名单>】的<共同词>触发", "/sh ignored", [p1, p2], catalog, out var two, out _) &&
              two == "/sh 感谢【甲@银泪湖、乙@水晶塔】的共同触发", $"Unexpected 2-player <共同词> result: {two}");

        // 2. Legacy two-template configs auto-switch by player count without user prompt
        Check(HuntTriggerThanks.TryRenderAuto(HuntPointMacroSettings.DefaultTriggerThanksTemplate, HuntPointMacroSettings.DefaultJointThanksTemplate, [p1], catalog, out var l1, out _) &&
              l1 == "/sh 感谢本S的触发【甲@银泪湖】");
        Check(HuntTriggerThanks.TryRenderAuto(HuntPointMacroSettings.DefaultTriggerThanksTemplate, HuntPointMacroSettings.DefaultJointThanksTemplate, [p1, p2], catalog, out var l2, out _) &&
              l2 == "/sh 感谢【甲@银泪湖、乙@水晶塔】的共同触发");

        // 3. Oversized list (>500 UTF-8 bytes) auto-splits into multiple valid <=500-byte /sh lines
        var crowd = Enumerable.Range(1, 30)
            .Select(i => new HuntHelper.Managers.Hunts.Models.HuntTrigger($"超长触发测试名{i:00}", 101, "银泪湖"))
            .ToArray();
        Check(!HuntTriggerThanks.TryBuildAutoCommands(HuntPointMacroSettings.DefaultTriggerThanksTemplate, HuntPointMacroSettings.DefaultJointThanksTemplate,
                crowd, catalog, allowSplit: false, out _, out _, out _, out _), "Oversized single line must fail when split disabled");
        Check(HuntTriggerThanks.TryBuildAutoCommands(HuntPointMacroSettings.DefaultTriggerThanksTemplate, HuntPointMacroSettings.DefaultJointThanksTemplate,
                crowd, catalog, allowSplit: true, out var splitCmd, out var splitErr, out var msgCount, out var maxBytes),
            $"Expected auto-split to succeed, err={splitErr}");
        var lines = splitCmd.Split('\n');
        Check(msgCount >= 2 && lines.Length == msgCount && maxBytes <= 500 &&
              lines.All(l => l.StartsWith("/sh ", StringComparison.Ordinal) && HuntTriggerThanks.MeasureUtf8Bytes(l) <= 500),
            $"Invalid split output: count={msgCount}, maxBytes={maxBytes}");
    }

    private static void Check(bool condition, string? message = null)
    {
        if (!condition) throw new InvalidOperationException(message ?? "PointCenterChecks assertion failed.");
    }

    internal sealed class StubPlayerState(uint worldId, string worldName) : IPlayerState
    {
        public TestWorldReference CurrentWorld => new(worldId, new TestWorldRow(worldName, new TestDataCenterReference(null)));
    }

    internal sealed class StubClientState : IClientState
    {
        public bool IsLoggedIn => true;
    }

    internal sealed class StubFramework : IFramework
    {
        public event Action<IFramework>? Update;
        public void Step() => Update?.Invoke(this);
    }

    internal sealed class RecordingChatHost : IHuntPointChatHost
    {
        public HuntPointChatFlag CurrentFlag { get; set; }
        public List<(string Text, HuntPointChatFlag Flag)> Sent { get; } = [];

        public IDisposable UseFlag(HuntPointChatFlag flag)
        {
            var prev = CurrentFlag;
            CurrentFlag = flag;
            return new Restore(() => CurrentFlag = prev);
        }

        public void SendText(string text) => Sent.Add((text, CurrentFlag));

        private sealed class Restore(Action onDispose) : IDisposable
        {
            public void Dispose() => onDispose();
        }
    }
}
