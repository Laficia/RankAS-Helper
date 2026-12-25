using HuntHelper.Managers;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System.Net;
using System.Text;

internal static partial class SonarEventChecks
{
    public static readonly (string Name, Func<Task> Run)[] NestALiveHistoryTests =
    [
        ("Nest A live history parses timers and missing sightings while excluding killed mobs", RunReaderRules),
        ("Nest A live history caches per world/dc and backs off on HTTP 429", RunCacheAndBackoff),
        ("A recorder runs Nest live history once per opening with version lookback (4A=7.5h, 7A=24h)", () => { RunRecorderIntegration(); return Task.CompletedTask; }),
        ("Nest and Bear HTTP clients send unified RankA-helper User-Agent header", RunUserAgentChecks),
    ];

    private static async Task RunUserAgentChecks()
    {
        var seenUas = new List<string>();
        var handler = new FuncHandler(req =>
        {
            seenUas.Add(req.Headers.UserAgent.ToString());
            var url = req.RequestUri!.ToString();
            if (url.Contains("/timers?")) return JsonResponse("""{"type":"timers","region":"cn","rank":"A","results":[]}""");
            if (url.Contains("/history?")) return JsonResponse("""{"type":"history","region":"cn","world":"HongChaChuan2","hasMore":false,"results":[]}""");
            if (url.Contains("api/lastDeathTimers")) return JsonResponse("""{"timers":[]}""");
            if (url.Contains("tracker.beartoolkit.com")) return JsonResponse("""<input name="csrfmiddlewaretoken" value="tok">""");
            return JsonResponse("""{"results":[]}""");
        });

        using (var cache = new BucketFeedCache(handler))
            _ = await cache.GetJsonOptionalAsync("https://nest.garlandtools.cn/api/hunts/snapshot?all_worlds=1&type=hunt", false, CancellationToken.None);
        using (var nest = new NestLiveReader(handler))
            _ = await nest.ReadALiveHistoryAsync([1201u], 24.0, CancellationToken.None);
        using (var bear = new BearSKillClient(handler))
            _ = await bear.QueryKillsAsync(["红茶川"], new Dictionary<string, uint>(), CancellationToken.None);

        if (seenUas.Count < 3) throw new Exception($"Expected at least 3 requests, got {seenUas.Count}");
        foreach (var ua in seenUas)
        {
            if (!ua.Contains("RankA-helper/") || !ua.Contains("github.com/Laficia/RankAS-Helper"))
                throw new Exception($"Unexpected User-Agent header: '{ua}'");
        }
    }

    private sealed class FuncHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(send(request));
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static async Task RunReaderRules()
    {
        var now = new DateTimeOffset(2026, 12, 24, 10, 45, 0, TimeSpan.Zero);
        var requests = new List<string>();
        var killOldIso = now.AddHours(-10).ToString("o");
        var killRecentIso = now.AddMinutes(-20).ToString("o");

        var missingAliveMs = now.AddHours(-2).ToUnixTimeMilliseconds();
        var missingOld4AMs = now.AddHours(-8).ToUnixTimeMilliseconds();
        var missingTooOldMs = now.AddHours(-25).ToUnixTimeMilliseconds();
        var missingKilledMs = now.AddMinutes(-20).AddSeconds(25).ToUnixTimeMilliseconds(); // within +30s grace => treat as killed
        var historyKillMs = now.AddMinutes(-30).ToUnixTimeMilliseconds();
        var missingBeforeHistKillMs = now.AddMinutes(-35).ToUnixTimeMilliseconds();
        var liveMs = now.AddMinutes(-1).ToUnixTimeMilliseconds();

        var timersJson = $$"""
        {
          "type": "timers",
          "region": "cn",
          "rank": "A",
          "results": [
            {
              "type": "hunt", "id": 13361, "rawId": null, "name": "女王鹰蜂", "rank": "A",
              "worlds": [{
                "world": { "id": 1201, "name": "红茶川", "label": "HongChaChuan2", "dc": "豆豆柴" },
                "timers": [{ "instance": 0, "last_killed_at": "{{killOldIso}}" }]
              }]
            },
            {
              "type": "hunt", "id": 13442, "rawId": null, "name": "惊雨蟾蜍", "rank": "A",
              "worlds": [{
                "world": { "id": 1201, "name": "红茶川", "label": "HongChaChuan2", "dc": "豆豆柴" },
                "timers": [{ "instance": 0, "last_killed_at": "{{killRecentIso}}" }]
              }]
            },
            {
              "type": "hunt", "id": 13443, "rawId": null, "name": "普库恰", "rank": "A",
              "worlds": [{
                "world": { "id": 1201, "name": "红茶川", "label": "HongChaChuan2", "dc": "豆豆柴" },
                "timers": [{ "instance": 0, "last_killed_at": "{{killOldIso}}" }]
              }]
            }
          ]
        }
        """;

        var historyJson = $$"""
        {
          "type": "history",
          "region": "cn",
          "world": "HongChaChuan2",
          "hasMore": false,
          "results": [
            { "rawId": "13361", "type": "hunt", "rank": "A", "worldId": "1201", "worldName": "红茶川", "territoryId": "1187", "instance": "", "x": "21.8", "y": "20.5", "lastUpdated": {{missingAliveMs}}, "endedAt": {{missingAliveMs + 60000}}, "isFinished": true, "endedReason": "missing" },
            { "rawId": "13442", "type": "hunt", "rank": "A", "worldId": "1201", "worldName": "红茶川", "territoryId": "1188", "instance": "", "x": "9.6", "y": "7.7", "lastUpdated": {{missingKilledMs}}, "endedAt": {{missingKilledMs + 60000}}, "isFinished": true, "endedReason": "missing" },
            { "rawId": "13443", "type": "hunt", "rank": "A", "worldId": "1201", "worldName": "红茶川", "territoryId": "1188", "instance": "", "x": "16.1", "y": "17.1", "lastUpdated": {{historyKillMs}}, "endedAt": {{historyKillMs}}, "isFinished": true, "endedReason": "killed" },
            { "rawId": "13443", "type": "hunt", "rank": "A", "worldId": "1201", "worldName": "红茶川", "territoryId": "1188", "instance": "", "x": "16.1", "y": "17.1", "lastUpdated": {{missingBeforeHistKillMs}}, "endedAt": {{missingBeforeHistKillMs + 60000}}, "isFinished": true, "endedReason": "missing" },
            { "rawId": "13500", "type": "hunt", "rank": "A", "worldId": "1201", "worldName": "红茶川", "territoryId": "1189", "instance": "", "x": "12.0", "y": "18.0", "lastUpdated": {{missingOld4AMs}}, "endedAt": {{missingOld4AMs + 60000}}, "isFinished": true, "endedReason": "missing" },
            { "rawId": "13501", "type": "hunt", "rank": "A", "worldId": "1201", "worldName": "红茶川", "territoryId": "1189", "instance": "", "x": "13.0", "y": "19.0", "lastUpdated": {{missingTooOldMs}}, "endedAt": {{missingTooOldMs + 60000}}, "isFinished": true, "endedReason": "missing" },
            { "rawId": "13502", "type": "hunt", "rank": "A", "worldId": "1201", "worldName": "红茶川", "territoryId": "1190", "instance": "", "x": "20.0", "y": "21.0", "lastUpdated": {{liveMs}}, "isFinished": false, "endedReason": null }
          ]
        }
        """;

        using var reader = new NestLiveReader(new FuncHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            requests.Add(url);
            if (url.Contains("/timers?")) return JsonResponse(timersJson);
            if (url.Contains("/history?")) return JsonResponse(historyJson);
            return JsonResponse("{}", HttpStatusCode.NotFound);
        }), () => now);

        var rows7A = await reader.ReadALiveHistoryAsync([1201u], CnWorldCatalog.GetALiveHistoryLookbackHours(7), CancellationToken.None);
        if (requests.Count != 2) throw new Exception($"Expected 1 timers + 1 history call, got {requests.Count}");
        if (!requests[0].Contains("dc=DouDouChai")) throw new Exception($"Expected single-DC timers query: {requests[0]}");
        if (requests[1].Contains("outcome=killed") || !requests[1].Contains("world=HongChaChuan2"))
            throw new Exception($"History query must not filter outcome=killed and must use Nest label: {requests[1]}");

        var ids7A = rows7A.Select(r => r.MobId).Order().ToArray();
        if (!ids7A.SequenceEqual([13361u, 13500u, 13502u]))
            throw new Exception($"7A live history mismatch: [{string.Join(",", ids7A)}]");
        if (rows7A.Any(r => r.KilledUtc != null))
            throw new Exception("Live history must never emit killed records");
        var queen = rows7A.Single(r => r.MobId == 13361u);
        if (queen.SeenUtc != DateTimeOffset.FromUnixTimeMilliseconds(missingAliveMs).UtcDateTime)
            throw new Exception("Original missing sighting timestamp was not preserved");

        // 4A live history lookback (7.5h) reuses cache with 0 extra HTTP calls.
        var rows4A = await reader.ReadALiveHistoryAsync([1201u], CnWorldCatalog.GetALiveHistoryLookbackHours(4), CancellationToken.None);
        if (requests.Count != 2) throw new Exception($"Expected cache hit, got {requests.Count} requests");
        var ids4A = rows4A.Select(r => r.MobId).Order().ToArray();
        if (!ids4A.SequenceEqual([13361u, 13502u]))
            throw new Exception($"4A live history lookback (7.5h) mismatch: [{string.Join(",", ids4A)}]");
        if (!reader.HasFreshAKillsFromLiveHistory([1201u]))
            throw new Exception("Expected fresh A kill cache flag after ReadALiveHistoryAsync");
        var cachedAKills = reader.GetCachedAKillsFromLiveHistory([1201u]);
        if (cachedAKills.Count != 1 || cachedAKills[0].MobId != 13443u || cachedAKills[0].KilledUtc == null || requests.Count != 2)
            throw new Exception($"Expected 1 cached killed A record (13443) with 0 extra HTTP requests, got count={cachedAKills.Count}, reqs={requests.Count}");
    }

    private static async Task RunCacheAndBackoff()
    {
        var now = new DateTimeOffset(2026, 12, 24, 10, 45, 0, TimeSpan.Zero);
        var hits = 0;
        var rateLimit = true;
        using var reader = new NestLiveReader(new FuncHandler(_ =>
        {
            hits++;
            return rateLimit
                ? JsonResponse("{}", HttpStatusCode.TooManyRequests)
                : JsonResponse("""{"type":"timers","region":"cn","rank":"A","results":[]}""");
        }), () => now);

        var threw = false;
        try { await reader.ReadALiveHistoryAsync([1201u], 24.0, CancellationToken.None); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("限流")) { threw = true; }
        if (!threw || hits != 1) throw new Exception("Expected HTTP 429 to trigger backoff");

        rateLimit = false;
        threw = false;
        try { await reader.ReadALiveHistoryAsync([1201u], 24.0, CancellationToken.None); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("限流")) { threw = true; }
        if (!threw || hits != 1) throw new Exception("Expected backoff to suppress immediate retry");
    }

    private static void RunRecorderIntegration()
    {
        using var f = new LiveFixture();
        f.Config.HuntTrainCaptureSonar = false;
        var calls = 0;
        double lastHours = 0;
        var seen2h = f.Now.AddHours(-2);
        var seen8h = f.Now.AddHours(-8);
        var seen20h = f.Now.AddHours(-20);
        f.Recorder.ReadNest = _ => Task.FromResult<IReadOnlyList<NestLiveEntry>>([]);
        f.Recorder.ReadNestALiveHistory = (worlds, hours, _) =>
        {
            calls++;
            lastHours = hours;
            if (!worlds.SequenceEqual([102u])) throw new Exception($"Unexpected world list: [{string.Join(",", worlds)}]");
            return Task.FromResult<IReadOnlyList<NestLiveEntry>>([
                new(1, 102, "水晶塔", 134, 0, new(15, 22), seen2h, "A", null),
                new(3, 102, "水晶塔", 135, 0, new(11, 14), seen8h, "A", null),
                new(1, 102, "水晶塔", 134, 1, new(19, 25), seen20h, "A", null),
                new(1, 102, "水晶塔", 134, 2, new(12, 12), f.Now.AddMinutes(-5), "A", f.Now.AddMinutes(-5)), // killed must be ignored
            ]);
        };

        // Closed recording must never call history.
        f.Recorder.TickSRecording(0);
        f.Recorder.TickSRecording(1);
        if (calls != 0) throw new Exception("Closed A recorder queried Nest live history");

        // Manual 4A -> 7.5h lookback (should keep 2h only if matching version; here mob 1 is v7, mob 3 is v4).
        f.BeginManualA(4, 102);
        f.Recorder.TickSRecording(10);
        f.Recorder.TickSRecording(11);
        if (calls != 1 || Math.Abs(lastHours - 7.5) > 0.001 || f.A.GetAllTrainRecords().Count != 0)
            throw new Exception($"Manual 4A expected 7.5h lookback and 8h old mob filtered (calls={calls}, hours={lastHours}, count={f.A.GetAllTrainRecords().Count})");

        // Subsequent 30s live poll must NOT re-query Nest live history.
        f.Recorder.TickSRecording(31_000);
        f.Recorder.TickSRecording(31_001);
        if (calls != 1) throw new Exception($"30s live poll unexpectedly re-queried live history (calls={calls})");

        // Restart as manual 7A -> 24h lookback; accepts 2h and 20h old missing mobs, never killed mob (instance 2).
        f.A.RecordTrain = false;
        f.BeginManualA(7, 102);
        f.Recorder.TickSRecording(64_000);
        f.Recorder.TickSRecording(64_001);
        if (calls != 2 || Math.Abs(lastHours - 24.0) > 0.001)
            throw new Exception($"Manual 7A expected 24h lookback (calls={calls}, hours={lastHours})");
        var rows = f.A.GetTrainRecords(102).OrderBy(r => r.Instance).ToArray();
        if (rows.Length != 2 || rows[0].Instance != 0 || rows[0].LastSeenUTC != seen2h ||
            rows[1].Instance != 1 || rows[1].LastSeenUTC != seen20h ||
            rows.Any(r => r.Dead || r.Source != HuntRecordSource.Nest))
            throw new Exception($"Manual 7A live history rows mismatch: count={rows.Length}");
        if (!f.Recorder.CombinedAStatus.Contains("雀巢历史") || !f.Recorder.CompactAStatus.Contains("历史+2"))
            throw new Exception($"Status missing history summary: '{f.Recorder.CombinedAStatus}' / '{f.Recorder.CompactAStatus}'");
    }
}
