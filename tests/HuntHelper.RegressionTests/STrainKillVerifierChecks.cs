using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System.Net;
using System.Net.Http;
using System.Numerics;
using System.Text;
using System.Text.Json;

internal static class STrainKillVerifierChecks
{
    public static readonly (string Name, Action Run)[] Tests =
    [
        ("Bear lastDeathTimers parser resolves S, instanced S and all SS zones while ignoring maintenance resets", BearSKillParsing),
        ("Sonar and Nest S/SS kill readers accept confirmed S and spawned SS kills while rejecting minions", SonarAndNestSKillReaders),
        ("S-train kill verifier grays out confirmed three-source kills safely and supports two-step clear", ThreeSourceVerifyAndTwoStepClear),
        ("S-train kill verifier short-circuits across Sonar -> Bear -> Nest with exact remaining worlds and ranks", TieredWaterfallShortCircuit),
        ("S-train kill verifier reconciles previously revived rows, old kills beyond 6h, and sub-10s clock rounding", RevivedAndHistoricalKillsVerify),
        ("Nest S/SS kill reader caches per (world, rank) for 120s and honors 429 backoff without duplicate requests", NestSKillCacheAndBackoff),
    ];

    private sealed class QuietHost : IChatGui, IGameGui
    {
        public void Print(SeString _) { }
        public void OpenMapWithMapLink(MapLinkPayload _) { }
    }

    private sealed record SonarInfo(string Rank, IReadOnlySet<uint> ZoneIds);
    private sealed record SonarRelay(SonarInfo Info, uint Id, uint WorldId, uint ZoneId, uint InstanceId,
        uint ActorId = 501, uint CurrentHp = 0, uint MaxHp = 500, string Release = "Public");
    private sealed record SonarState(SonarRelay Relay, double LastSeenAgo, double LastSeen, double LastFound, double LastKilled, string Status);

    private static void BearSKillParsing()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var deathSec = 1_799_999_500.25;
        var json = JsonSerializer.Serialize(new
        {
            timers = new object[]
            {
                new { huntName = "The Pale Rider", huntKey = "The Pale Rider", worldName = "红玉海", lastDeathTime = deathSec, isMaint = false, missingCounter = 0.0 },
                new { huntName = "Narrow-rift 2", huntKey = "Narrow-rift 2", worldName = "红玉海", lastDeathTime = deathSec, isMaint = false, missingCounter = 0.0 },
                new { huntName = "Ker Elpis", huntKey = "Ker Elpis", worldName = "红玉海", lastDeathTime = deathSec, isMaint = false, missingCounter = 0.0 },
                new { huntName = "Arch Aethereater Urqopacha", huntKey = "Arch Aethereater Urqopacha", worldName = "红玉海", lastDeathTime = deathSec, isMaint = false, missingCounter = 0.0 },
                // Must be ignored: maintenance reset, missingCounter > 0, future timestamp, other world.
                new { huntName = "Ker Labyrinthos", huntKey = "Ker Labyrinthos", worldName = "红玉海", lastDeathTime = deathSec, isMaint = true, missingCounter = 0.0 },
                new { huntName = "Forgiven Rebellion Lakeland", huntKey = "Forgiven Rebellion Lakeland", worldName = "红玉海", lastDeathTime = deathSec, isMaint = false, missingCounter = 1.0 },
                new { huntName = "The Pale Rider", huntKey = "The Pale Rider", worldName = "银泪湖", lastDeathTime = deathSec, isMaint = false, missingCounter = 0.0 },
            }
        });

        using var doc = JsonDocument.Parse(json);
        var names = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
        {
            ["The Pale Rider"] = 4376,
            ["Narrow-rift"] = 10622,
        };
        var rows = BearSKillClient.ParseDeathTimers(doc.RootElement, new HashSet<string> { "红玉海" }, names, now);
        if (rows.Count != 4)
            throw new Exception($"Expected 4 valid Bear kill records, got {rows.Count}");
        if (!rows.Any(r => r.MobId == 4376 && r.Instance == 0 && r.TerritoryId == 0))
            throw new Exception("Missing normal S Bear kill");
        if (!rows.Any(r => r.MobId == 10622 && r.Instance == 2))
            throw new Exception("Missing instanced S Bear kill");
        if (!rows.Any(r => r.MobId == 10615 && r.TerritoryId == 961))
            throw new Exception("Missing Ker Elpis Bear SS kill");
        if (!rows.Any(r => r.MobId == 13406 && r.TerritoryId == 1187))
            throw new Exception("Missing Arch Aethereater Urqopacha Bear SS kill");
    }

    private static void SonarAndNestSKillReaders()
    {
        const double nowMs = 1_800_000_000_000;
        var sKilled = new SonarState(new(new("S", new HashSet<uint> { 813 }), 8905, 1167, 813, 0), 1000, nowMs, nowMs - 60000, nowMs, "Killed");
        var ssKilled = new SonarState(new(new("SS", new HashSet<uint> { 961 }), 10615, 1167, 961, 0), 1000, nowMs, nowMs - 60000, nowMs, "Killed");
        var minionKilled = new SonarState(new(new("SSMinion", new HashSet<uint> { 961 }), 10616, 1167, 961, 0), 1000, nowMs, nowMs - 60000, nowMs, "Killed");
        var aKilled = new SonarState(new(new("A", new HashSet<uint> { 813 }), 8900, 1167, 813, 0), 1000, nowMs, nowMs - 60000, nowMs, "Killed");
        var sAlive = new SonarState(new(new("S", new HashSet<uint> { 813 }), 8905, 1167, 813, 0, CurrentHp: 100), 1000, nowMs, nowMs - 60000, nowMs - 90000, "Updated");

        if (!SonarLiveReader.TryCopySKill(sKilled, 3_600_000, out var sk) || sk.MobId != 8905 || !sk.KilledUtc.HasValue)
            throw new Exception("Valid Sonar S kill rejected");
        if (!SonarLiveReader.TryCopySKill(ssKilled, 3_600_000, out var ssk) || ssk.MobId != 10615 || !ssk.KilledUtc.HasValue)
            throw new Exception("Valid Sonar SS kill rejected");
        foreach (var bad in new[] { minionKilled, aKilled, sAlive })
            if (SonarLiveReader.TryCopySKill(bad, 3_600_000, out _))
                throw new Exception($"Invalid Sonar S kill accepted: {bad}");

        var at = DateTimeOffset.FromUnixTimeMilliseconds((long)nowMs);
        var nestSBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "history", region = "cn", now = (long)nowMs,
            results = new object[]
            {
                new { type = "hunt", rank = "S", isFinished = true, endedReason = "killed", progress = 0, endedAt = (long)nowMs - 5000, rawId = "8905", worldId = "1167", worldName = "红玉海", territoryId = "813", instance = "" }
            }
        });
        var nestSSBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "history", region = "cn", now = (long)nowMs,
            results = new object[]
            {
                new { type = "hunt", rank = "SS", isFinished = true, endedReason = "killed", progress = 0, endedAt = (long)nowMs - 4000, rawId = "10615", worldId = "1167", worldName = "红玉海", territoryId = "961", instance = "" },
                new { type = "hunt", rank = "SS", isFinished = true, endedReason = "killed", progress = 0, endedAt = (long)nowMs - 4000, rawId = "10616", worldId = "1167", worldName = "红玉海", territoryId = "961", instance = "" }
            }
        });
        if (NestLiveReader.ParseKills(nestSBytes, at, "S").Single().MobId != 8905)
            throw new Exception("Nest S kill history parse failed");
        var ssParsed = NestLiveReader.ParseKills(nestSSBytes, at, "SS");
        if (ssParsed.Count != 1 || ssParsed[0].MobId != 10615)
            throw new Exception("Nest SS kill history should accept Ker and reject minion");
    }

    private static void ThreeSourceVerifyAndTwoStepClear()
    {
        using var dir = new TemporaryDirectory();
        var host = new QuietHost();
        var nowUtc = new DateTime(2026, 12, 19, 19, 0, 0, DateTimeKind.Utc);
        var seenAt = nowUtc.AddMinutes(-10);
        var killedAfter = nowUtc.AddMinutes(-2);
        var killedBefore = nowUtc.AddMinutes(-20);

        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "s.json"),
            () => new HuntTrainWorld(1167, "红玉海", "陆行鸟", 0),
            _ => true);

        // 1) Already manually dead row -> should be deleted on 1st click immediately.
        var manualDead = new HuntTrainMob("阿格拉俄珀", 8653, 816, 494, 0, "伊尔美格", new(12, 12), seenAt, dead: true, worldId: 1167, worldName: "红玉海");
        // 2) Alive row confirmed killed by Sonar.
        var sonarVictim = new HuntTrainMob("戾虫", 8905, 813, 491, 0, "雷克兰德", new(20, 20), seenAt, worldId: 1167, worldName: "红玉海");
        // 3) Alive row confirmed killed by Nest.
        var nestVictim = new HuntTrainMob("顾尼图", 8895, 818, 496, 0, "黑风海", new(15, 15), seenAt, worldId: 1167, worldName: "红玉海");
        // 4) Alive SS Ker in Elpis (961) confirmed killed by Bear; sibling Ker in Labyrinthos (956) must stay alive!
        var bearKerElpis = new HuntTrainMob("克尔", 10615, 961, 700, 0, "厄尔庇斯", new(22.7f, 19.8f), seenAt, worldId: 1167, worldName: "红玉海");
        var aliveKerLab = new HuntTrainMob("克尔", 10615, 956, 695, 0, "迷津", new(25.0f, 16.0f), seenAt, worldId: 1167, worldName: "红玉海");
        // 5) Alive row with ONLY an older kill (before seenAt) -> must stay alive!
        var freshlyRespawned = new HuntTrainMob("狭缝", 10622, 960, 699, 2, "天外天垓", new(18, 18), seenAt, worldId: 1167, worldName: "红玉海");

        foreach (var m in new[] { manualDead, sonarVictim, nestVictim, bearKerElpis, aliveKerLab, freshlyRespawned })
            s.AddMob(m);

        var species = new List<HuntRelaySpecies>
        {
            new("S", 8905, "戾虫", "Tyger", 813, 5),
            new("S", 8895, "顾尼图", "Gunitt", 818, 5),
            new("S", 10622, "狭缝", "Narrow-rift", 960, 6),
            new("SS", 10615, "克尔", "Ker", 0, 6),
        };

        var nestCalls = 0;
        var bearCalls = 0;
        using var verifier = new STrainKillVerifier(
            s,
            () => species,
            (_, territory) => territory == 960 ? [1u, 2u] : [0u],
            () => (true, [new SonarLiveEntry(8905, 1167, 813, 0, default, seenAt, killedAfter, killedAfter)]),
            (sWorlds, ssWorlds, _) =>
            {
                nestCalls++;
                if (!sWorlds.Contains(1167u) || !ssWorlds.Contains(1167u))
                    throw new Exception($"Expected both S and SS world 1167 in Nest fallback, got S=[{string.Join(",", sWorlds)}] SS=[{string.Join(",", ssWorlds)}]");
                return Task.FromResult<IReadOnlyList<NestLiveEntry>>([
                    new(8895, 1167, "红玉海", 818, 0, default, killedAfter, "S", killedAfter),
                    // Old kill before seenAt + wrong instance 0 on instanced zone 960 -> must NOT mark freshlyRespawned!
                    new(10622, 1167, "红玉海", 960, 2, default, killedBefore, "S", killedBefore),
                    new(10622, 1167, "红玉海", 960, 0, default, killedAfter, "S", killedAfter),
                ]);
            },
            (_, _, _) =>
            {
                bearCalls++;
                return Task.FromResult<IReadOnlyList<BearSKillRecord>>([
                    new("红玉海", 10615, 961, 0, killedAfter),
                ]);
            },
            utcNow: () => nowUtc);

        // Step 1: First click clears already-dead manualDead (1), then starts three-source verify on remaining alive rows.
        var preDead = s.GetAllTrainRecords().Where(m => m.Dead).ToList();
        if (verifier.ConsumeVerifiedDeadOverlap(preDead)) throw new Exception("Manual dead should not be treated as verified overlap");
        var removed1 = s.TrainRemoveDead();
        if (removed1 != 1) throw new Exception($"Expected 1 already-dead row cleared immediately, got {removed1}");

        if (!verifier.TryStartVerify(removed1, 100_000, out _))
            throw new Exception("Expected verification to start for remaining alive rows");

        // Drain async completion (test delegates returned completed Tasks).
        SKillVerifyOutcome? outcome = null;
        for (var i = 0; i < 20 && outcome == null; i++)
        {
            outcome = verifier.Drain();
            if (outcome == null) Thread.Sleep(5);
        }
        if (outcome == null || outcome.MarkedCount != 3 || nestCalls != 1 || bearCalls != 1)
            throw new Exception($"Expected 3 newly grayed kills from 3 sources: outcome={outcome}, nest={nestCalls}, bear={bearCalls}");

        var allAfterVerify = s.GetAllTrainRecords();
        if (allAfterVerify.Count != 5)
            throw new Exception("Verification must gray out (mark dead), NEVER delete newly dead rows on first click");
        if (!allAfterVerify.Single(m => m.MobID == 8905).Dead ||
            !allAfterVerify.Single(m => m.MobID == 8895).Dead ||
            !allAfterVerify.Single(m => m.MobID == 10615 && m.TerritoryID == 961).Dead)
            throw new Exception("Expected Sonar, Nest and Bear victims to be marked dead");
        if (allAfterVerify.Single(m => m.MobID == 10615 && m.TerritoryID == 956).Dead ||
            allAfterVerify.Single(m => m.MobID == 10622).Dead)
            throw new Exception("Alive sibling SS or freshly respawned instanced S was falsely marked dead");

        // Step 2: Second click recognizes verified dead overlap and deletes those 3 grayed rows without re-querying.
        var deadStep2 = s.GetAllTrainRecords().Where(m => m.Dead).ToList();
        if (!verifier.ConsumeVerifiedDeadOverlap(deadStep2))
            throw new Exception("Second click must recognize verified dead overlap");
        var removed2 = s.TrainRemoveDead();
        if (removed2 != 3 || s.GetAllTrainRecords().Count != 2)
            throw new Exception($"Second click clear failed: removed={removed2} remaining={s.GetAllTrainRecords().Count}");
    }

    private static SKillVerifyOutcome WaitDrain(STrainKillVerifier verifier)
    {
        for (var i = 0; i < 40; i++)
        {
            if (verifier.Drain() is { } outcome) return outcome;
            Thread.Sleep(5);
        }
        throw new Exception("Timed out waiting for STrainKillVerifier.Drain()");
    }

    private static void TieredWaterfallShortCircuit()
    {
        var nowUtc = new DateTime(2026, 12, 19, 19, 0, 0, DateTimeKind.Utc);
        var seenAt = nowUtc.AddMinutes(-10);
        var killedAfter = nowUtc.AddMinutes(-2);
        var species = new List<HuntRelaySpecies>
        {
            new("S", 8905, "戾虫", "Tyger", 813, 5),
            new("S", 8895, "顾尼图", "Gunitt", 818, 5),
            new("SS", 10615, "克尔", "Ker", 0, 6),
        };

        // Case A: Sonar confirms every alive row -> synchronous completion, 0 Bear calls, 0 Nest calls.
        {
            using var dir = new TemporaryDirectory();
            var host = new QuietHost();
            using var s = new TrainManager(host, host, Path.Combine(dir.Path, "sA.json"),
                () => new HuntTrainWorld(1167, "红玉海", "陆行鸟", 0), _ => true);
            s.AddMob(new HuntTrainMob("戾虫", 8905, 813, 491, 0, "雷克兰德", new(20, 20), seenAt, worldId: 1167, worldName: "红玉海"));

            int bearCalls = 0, nestCalls = 0;
            using var verifier = new STrainKillVerifier(
                s, () => species, (_, _) => [0u],
                () => (true, [new SonarLiveEntry(8905, 1167, 813, 0, default, seenAt, killedAfter, killedAfter)]),
                (_, _, _) => { nestCalls++; return Task.FromResult<IReadOnlyList<NestLiveEntry>>([]); },
                (_, _, _) => { bearCalls++; return Task.FromResult<IReadOnlyList<BearSKillRecord>>([]); },
                utcNow: () => nowUtc);

            var startedAsync = verifier.TryStartVerify(0, 100_000, out var msg);
            if (startedAsync) throw new Exception("Expected Sonar-complete verify to short-circuit synchronously");
            if (bearCalls != 0 || nestCalls != 0) throw new Exception($"Expected 0 Bear/Nest calls when Sonar matches all, got bear={bearCalls} nest={nestCalls}");
            if (!s.GetAllTrainRecords().Single().Dead || !msg.Contains("Sonar"))
                throw new Exception($"Expected Sonar short-circuit to mark row dead, msg={msg}");
        }

        // Case B: Sonar confirms world 1167 (红玉海), Bear confirms world 1106 (静语庄园) -> Bear ONLY queried for 静语庄园, Nest gets 0 calls!
        {
            using var dir = new TemporaryDirectory();
            var host = new QuietHost();
            var currentWorld = new HuntTrainWorld(1167, "红玉海", "陆行鸟", 0);
            using var s = new TrainManager(host, host, Path.Combine(dir.Path, "sB.json"), () => currentWorld, _ => true);
            s.AddMob(new HuntTrainMob("戾虫", 8905, 813, 491, 0, "雷克兰德", new(20, 20), seenAt, worldId: 1167, worldName: "红玉海"));
            currentWorld = new HuntTrainWorld(1106, "静语庄园", "猫小胖", 0);
            s.AddMob(new HuntTrainMob("顾尼图", 8895, 818, 496, 0, "黑风海", new(15, 15), seenAt, worldId: 1106, worldName: "静语庄园"));

            string[]? bearAskedWorlds = null;
            int nestCalls = 0;
            using var verifier = new STrainKillVerifier(
                s, () => species, (_, _) => [0u],
                () => (true, [new SonarLiveEntry(8905, 1167, 813, 0, default, seenAt, killedAfter, killedAfter)]),
                (_, _, _) => { nestCalls++; return Task.FromResult<IReadOnlyList<NestLiveEntry>>([]); },
                (worlds, _, _) =>
                {
                    bearAskedWorlds = worlds.ToArray();
                    return Task.FromResult<IReadOnlyList<BearSKillRecord>>([new("静语庄园", 8895, 0, 0, killedAfter)]);
                },
                utcNow: () => nowUtc);

            if (!verifier.TryStartVerify(0, 100_000, out _))
                throw new Exception("Expected async verify when Bear tier is needed");
            var outcome = WaitDrain(verifier);
            if (outcome.MarkedCount != 2) throw new Exception($"Expected 2 kills marked, got {outcome.MarkedCount}");
            if (bearAskedWorlds == null || bearAskedWorlds.Length != 1 || bearAskedWorlds[0] != "静语庄园")
                throw new Exception($"Bear should ONLY query remaining world 静语庄园, got [{string.Join(",", bearAskedWorlds ?? [])}]");
            if (nestCalls != 0) throw new Exception($"Expected 0 Nest calls after Bear confirms remaining rows, got {nestCalls}");
        }

        // Case C: Exact split of remaining (world, rank) into Nest:
        // 红玉海(1167): S confirmed by Bear + SS still unmatched -> Nest ssWorlds=[1167], NOT in sWorlds!
        // 静语庄园(1106): S still unmatched -> Nest sWorlds=[1106], NOT in ssWorlds!
        {
            using var dir = new TemporaryDirectory();
            var host = new QuietHost();
            var currentWorld = new HuntTrainWorld(1167, "红玉海", "陆行鸟", 0);
            using var s = new TrainManager(host, host, Path.Combine(dir.Path, "sC.json"), () => currentWorld, _ => true);
            s.AddMob(new HuntTrainMob("戾虫", 8905, 813, 491, 0, "雷克兰德", new(20, 20), seenAt, worldId: 1167, worldName: "红玉海"));
            s.AddMob(new HuntTrainMob("克尔", 10615, 961, 700, 0, "厄尔庇斯", new(22.7f, 19.8f), seenAt, worldId: 1167, worldName: "红玉海"));
            currentWorld = new HuntTrainWorld(1106, "静语庄园", "猫小胖", 0);
            s.AddMob(new HuntTrainMob("顾尼图", 8895, 818, 496, 0, "黑风海", new(15, 15), seenAt, worldId: 1106, worldName: "静语庄园"));

            uint[]? nestS = null;
            uint[]? nestSS = null;
            using var verifier = new STrainKillVerifier(
                s, () => species, (_, _) => [0u],
                () => (true, []),
                (sWorlds, ssWorlds, _) =>
                {
                    nestS = sWorlds.ToArray();
                    nestSS = ssWorlds.ToArray();
                    return Task.FromResult<IReadOnlyList<NestLiveEntry>>([
                        new(10615, 1167, "红玉海", 961, 0, default, killedAfter, "SS", killedAfter),
                    ]);
                },
                (_, _, _) => Task.FromResult<IReadOnlyList<BearSKillRecord>>([new("红玉海", 8905, 0, 0, killedAfter)]),
                utcNow: () => nowUtc);

            if (!verifier.TryStartVerify(0, 100_000, out _))
                throw new Exception("Expected async verify for Case C");
            var outcome = WaitDrain(verifier);
            if (outcome.MarkedCount != 2) throw new Exception($"Expected 2 kills marked in Case C, got {outcome.MarkedCount}");
            if (nestS == null || !nestS.SequenceEqual([1106u]))
                throw new Exception($"Expected Nest sWorlds=[1106], got [{string.Join(",", nestS ?? [])}]");
            if (nestSS == null || !nestSS.SequenceEqual([1167u]))
                throw new Exception($"Expected Nest ssWorlds=[1167], got [{string.Join(",", nestSS ?? [])}]");
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private static void NestSKillCacheAndBackoff()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var requests = new List<string>();
        var return429 = false;

        using var handler = new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            requests.Add(url);
            if (return429)
            {
                var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
                return r;
            }
            var nowMs = now.ToUnixTimeMilliseconds();
            var isSS = url.Contains("rank=SS", StringComparison.Ordinal);
            var payload = isSS
                ? JsonSerializer.Serialize(new
                {
                    type = "history", region = "cn", now = nowMs,
                    results = new object[]
                    {
                        new { type = "hunt", rank = "SS", isFinished = true, endedReason = "killed", progress = 0, endedAt = nowMs - 3000, rawId = "10615", worldId = "1167", worldName = "红玉海", territoryId = "961", instance = "" }
                    }
                })
                : JsonSerializer.Serialize(new
                {
                    type = "history", region = "cn", now = nowMs,
                    results = new object[]
                    {
                        new { type = "hunt", rank = "S", isFinished = true, endedReason = "killed", progress = 0, endedAt = nowMs - 3000, rawId = "8905", worldId = "1167", worldName = "红玉海", territoryId = "813", instance = "" },
                        new { type = "hunt", rank = "S", isFinished = true, endedReason = "killed", progress = 0, endedAt = nowMs - 3000, rawId = "8895", worldId = "1106", worldName = "静语庄园", territoryId = "818", instance = "" }
                    }
                });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });

        using var reader = new NestLiveReader(handler, () => now);

        // 1) Initial S query for 1167 (HongYuHai) -> 1 HTTP call.
        var first = reader.ReadSKillsAsync([1167u], [], CancellationToken.None).GetAwaiter().GetResult();
        if (requests.Count != 1 || first.Count != 1 || first[0].MobId != 8905)
            throw new Exception($"Initial Nest S query unexpected: reqs={requests.Count}, count={first.Count}");

        // 2) 20s later: same (1167, S) hits 120s cache -> 0 new HTTP calls!
        now = now.AddSeconds(20);
        var cached = reader.ReadSKillsAsync([1167u], [], CancellationToken.None).GetAwaiter().GetResult();
        if (requests.Count != 1 || cached.Count != 1 || cached[0].MobId != 8905)
            throw new Exception($"Expected 0 new HTTP calls during 120s cache window, got reqs={requests.Count}");

        // 3) 25s total: request S=[1167, 1106] and SS=[1167] -> ONLY 1106 requested for S (1167 reused from cache), and 1167 requested for SS!
        now = now.AddSeconds(5);
        var mixed = reader.ReadSKillsAsync([1167u, 1106u], [1167u], CancellationToken.None).GetAwaiter().GetResult();
        if (requests.Count != 3 || mixed.Count != 3)
            throw new Exception($"Expected 2 delta requests (S:1106, SS:1167) and 3 merged rows, got reqs={requests.Count} rows={mixed.Count}");
        if (!requests[1].Contains("rank=S") || !requests[1].Contains("worlds=JingYuZhuangYuan") || requests[1].Contains("HongYuHai"))
            throw new Exception($"Delta S request should exclude cached HongYuHai: {requests[1]}");
        if (!requests[2].Contains("rank=SS") || !requests[2].Contains("worlds=HongYuHai"))
            throw new Exception($"SS request unexpected: {requests[2]}");

        // 4) 305s after initial (expired 300s TTL): server returns 429 -> subsequent call within backoff window makes 0 HTTP requests!
        now = now.AddSeconds(280);
        return429 = true;
        var threw429 = false;
        try { reader.ReadSKillsAsync([1167u], [], CancellationToken.None).GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { threw429 = true; }
        if (!threw429 || requests.Count != 4)
            throw new Exception($"Expected 429 exception on expired retry, threw={threw429} reqs={requests.Count}");

        now = now.AddSeconds(10);
        var threwBackoff = false;
        try { reader.ReadSKillsAsync([1167u], [], CancellationToken.None).GetAwaiter().GetResult(); }
        catch (InvalidOperationException) { threwBackoff = true; }
        if (!threwBackoff || requests.Count != 4)
            throw new Exception($"Expected local backoff without HTTP call, threw={threwBackoff} reqs={requests.Count}");
    }

    private static void RevivedAndHistoricalKillsVerify()
    {
        using var dir = new TemporaryDirectory();
        var host = new QuietHost();
        var nowUtc = new DateTime(2026, 12, 19, 19, 33, 0, DateTimeKind.Utc);
        var currentWorld = new HuntTrainWorld(1042, "拉诺西亚", "陆行鸟", 0);
        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "sHist.json"), () => currentWorld, _ => true);

        // 1) Row killed 40m ago, manually unchecked/revived 33m ago (RestoredUtc > KilledUtc), with 2s clock rounding.
        var minhocao = new HuntTrainMob("蚓螈巨虫", 2961, 147, 24, 0, "北萨纳兰", new(23.3f, 26.1f),
            nowUtc.AddMinutes(-40), worldId: 1042, worldName: "拉诺西亚")
        {
            LastObservedUtc = nowUtc.AddMinutes(-40).AddSeconds(2),
            SonarKilledUtc = nowUtc.AddMinutes(-40),
            RestoredUtc = nowUtc.AddMinutes(-33),
            DismissedSonarKill = true,
        };
        s.AddMob(minhocao);

        // 2) Old row recorded 27h ago and killed 26h53m ago (far older than 6h!), also revived later.
        currentWorld = new HuntTrainWorld(1106, "静语庄园", "猫小胖", 0);
        var gunitt = new HuntTrainMob("顾尼图", 8895, 818, 496, 0, "黑风海", new(30.8f, 10.8f),
            nowUtc.AddHours(-27), worldId: 1106, worldName: "静语庄园")
        {
            RestoredUtc = nowUtc.AddHours(-2),
            DismissedSonarKill = true,
        };
        s.AddMob(gunitt);

        // 3) Truly living fresh sighting right now -> Bear returns an old kill from 40h ago -> must STAY ALIVE!
        currentWorld = new HuntTrainWorld(1174, "沃仙曦染", "陆行鸟", 0);
        var aliveMinhocao = new HuntTrainMob("蚓螈巨虫", 2961, 147, 24, 0, "北萨纳兰", new(23.7f, 24.1f),
            nowUtc.AddSeconds(-30), worldId: 1174, worldName: "沃仙曦染");
        s.AddMob(aliveMinhocao);

        var species = new List<HuntRelaySpecies>
        {
            new("S", 2961, "蚓螈巨虫", "Minhocao", 147, 2),
            new("S", 8895, "顾尼图", "Gunitt", 818, 5),
        };

        string[]? bearWorlds = null;
        uint[]? nestS = null;
        using var verifier = new STrainKillVerifier(
            s, () => species, (_, _) => [0u],
            // Sonar has ラノシア Minhocao killed 40m ago (2s before LastObservedUtc due to rounding/skew)
            () => (true, [new SonarLiveEntry(2961, 1042, 147, 0, default, nowUtc.AddMinutes(-42), nowUtc.AddMinutes(-40), nowUtc.AddMinutes(-40))]),
            (sWorlds, _, _) => { nestS = sWorlds.ToArray(); return Task.FromResult<IReadOnlyList<NestLiveEntry>>([]); },
            (worlds, _, _) =>
            {
                bearWorlds = worlds.ToArray();
                return Task.FromResult<IReadOnlyList<BearSKillRecord>>([
                    new("静语庄园", 8895, 0, 0, nowUtc.AddHours(-26).AddMinutes(-53)),
                    new("沃仙曦染", 2961, 0, 0, nowUtc.AddHours(-40)),
                ]);
            },
            utcNow: () => nowUtc);

        if (!verifier.TryStartVerify(0, 100_000, out _))
            throw new Exception("Expected async verify for remaining worlds");
        var outcome = WaitDrain(verifier);
        if (outcome.MarkedCount != 2)
            throw new Exception($"Expected 2 revived/historical dead rows marked, got {outcome.MarkedCount}: {outcome.Message}");

        // 拉诺西亚 was confirmed in Tier 1 (Sonar) -> must NOT be sent to Bear!
        if (bearWorlds == null || bearWorlds.Contains("拉诺西亚") || !bearWorlds.Contains("静语庄园") || !bearWorlds.Contains("沃仙曦染"))
            throw new Exception($"Bear worlds mismatch: [{string.Join(",", bearWorlds ?? [])}]");
        // 静语庄园 was confirmed in Tier 2 (Bear) -> Nest must ONLY receive 沃仙曦染 (1174)!
        if (nestS == null || !nestS.SequenceEqual([1174u]))
            throw new Exception($"Nest sWorlds should only contain remaining alive world 1174, got [{string.Join(",", nestS ?? [])}]");

        var rows = s.GetAllTrainRecords();
        if (!rows.Single(r => r.WorldID == 1042 && r.MobID == 2961).Dead)
            throw new Exception("Revived 拉诺西亚 Minhocao should be marked dead via Sonar");
        if (!rows.Single(r => r.WorldID == 1106 && r.MobID == 8895).Dead)
            throw new Exception("Historical 27h-old 静语庄园 Gunitt should be marked dead via Bear");
        if (rows.Single(r => r.WorldID == 1174 && r.MobID == 2961).Dead)
            throw new Exception("Freshly sighted 沃仙曦染 Minhocao must remain alive");
    }
}
