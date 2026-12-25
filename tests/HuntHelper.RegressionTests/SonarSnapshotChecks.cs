using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using HuntHelper;
using HuntHelper.Managers;
using HuntHelper.Managers.Automation;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;

internal static partial class SonarEventChecks
{
    private sealed class LiveFixture : IDisposable
    {
        private readonly TemporaryDirectory _dir = new();
        internal readonly Host Chat = new();
        internal readonly TrainManager A, S;
        internal readonly Configuration Config = new();
        internal readonly SonarChatRecorder Recorder;
        internal readonly List<SonarLiveEntry> Entries = [];
        internal readonly DateTime Now = DateTime.UtcNow;
        internal int Reads, Saves;
        internal bool Fail;
        internal uint World = 101;
        internal LiveFixture()
        {
            var host = Chat;
            HuntTrainWorld Visited() => new(World, World == 101 ? "银泪湖" : "水晶塔", "", 0);
            A = new(host, host, Path.Combine(_dir.Path, "a.json"), Visited, defaultARankMapOrder: true);
            S = new(host, host, Path.Combine(_dir.Path, "s.json"), Visited, m => m.MobID == 2 || m.MobID == 10615);
            Recorder = new(host, new Client(), new Data(), new HuntManager(), A, S, Config, (_, _) => [0])
            {
                ReadSnapshot = (bool sRank, out List<SonarLiveEntry> rows, out string error) =>
                {
                    Reads++;
                    rows = Entries;
                    error = Fail ? "Sonar 未加载" : "";
                    return !Fail;
                },
                ResolveMap = id => id switch
                {
                    134 => new(30, 100, 5, "地图"),
                    135 => new(31, 100, 4, "旧图"),
                    956 => new(695, 100, 4, "迷津"),
                    961 => new(700, 100, 4, "厄尔庇斯"),
                    _ => default
                },
                SaveWorldOrder = () => Saves++,
            };
        }
        internal void BeginManualA(int version, params uint[] worlds) =>
            A.StartManualARecording(worlds, version, id => id switch { 1 => 7, 3 => 6, _ => null });
        internal SonarLiveEntry Row(uint id, uint world, uint instance, int minutes) =>
            new(id, world, 134, instance, new(15, 30, 48), Now.AddMinutes(-minutes), Now.AddMinutes(-minutes + 1));
        public void Dispose() { Recorder.Dispose(); S.Dispose(); A.Dispose(); _dir.Dispose(); }
    }

    private static void SonarRelayBatches()
    {
        using var f = new LiveFixture();
        var requests = 0;
        f.Recorder.RequestRelayData = () => { requests++; return SonarRelayRequest.Sent; };
        f.BeginManualA(7, 102);
        f.S.RecordTrain = true;
        f.Entries.Add(f.Row(2, 101, 0, 8));
        f.Recorder.TickSRecording(0);
        f.Recorder.TickSRecording(999);
        if (requests != 1 || f.Reads != 2) throw new Exception("Expected one request and one initial read per rank");
        f.Entries.AddRange([f.Row(1, 101, 0, 3), f.Row(1, 102, 0, 4), f.Row(2, 101, 0, 3),
            f.Row(3, 102, 1, 2) with { TerritoryId = 135 }]);
        f.Recorder.TickSRecording(1000);
        var a = f.A.GetAllTrainRecords().Single();
        if (a.WorldID != 102 || a.MobID != 1 || f.S.GetAllTrainRecords().Single().MobID != 2)
            throw new Exception("Late data escaped rank/server/version filters");
        if (a.SonarUpdatedUtc != f.Now.AddMinutes(-3) || !a.SonarReceivedUtc.HasValue || a.SonarReceivedUtc == a.SonarUpdatedUtc ||
            f.S.GetAllTrainRecords().Single().SonarUpdatedUtc != f.Now.AddMinutes(-2))
            throw new Exception("Sonar update time must be the platform's last sighting, separate from local receipt");
        f.A.TrainRemove(a);
        f.S.RecordTrain = false;
        f.Entries.AddRange([f.Row(2, 102, 1, 4), f.Row(1, 102, 1, 4)]);
        f.Recorder.TickSRecording(4000);
        if (f.A.GetAllTrainRecords().Single().Instance != 1 || f.S.GetAllTrainRecords().Count != 1)
            throw new Exception("A deletion undone or stopped S recording mutated");
        f.Entries.Add(f.Row(1, 102, 2, 4));
        f.Entries.Add(f.Row(1, 102, 1, 4) with { SeenUtc = f.Now, Position = new(28, 30, 46) });
        f.Recorder.TickSRecording(10000);
        if (f.A.GetAllTrainRecords().Count != 2) throw new Exception("Late relay batch missed");
        var refreshed = f.A.GetTrainRecords(102).Single(m => m.Instance == 1);
        if (refreshed.SonarUpdatedUtc != f.Now || refreshed.WorldPosition?.X != 15)
            throw new Exception("A later Sonar batch should only refresh the existing row's source timestamp");
        f.A.RecordTrain = false;
        f.Entries.Add(f.Row(1, 102, 3, 4));
        f.Recorder.TickSRecording(20000);
        if (requests != 1 || f.Reads != 6 || f.A.GetAllTrainRecords().Count != 2)
            throw new Exception("Pending reader outlived recording");
    }

    private static void SonarRelayFinder()
    {
        using var f = new LiveFixture();
        var requests = 0;
        f.Recorder.RequestRelayData = () => { requests++; return SonarRelayRequest.Sent; };
        var route = new PatrolRoute { TerritoryId = 134, MapId = 30, Expansion = 5, Points = [new()] };
        f.A.StartFinderRecording((world, _, _) => world == f.World);
        f.Recorder.TickSRecording(Environment.TickCount64);
        f.Recorder.PreloadA(102, [route]);
        if (requests != 0 || f.Reads != 0) throw new Exception("Travel is not a confirmed arrival");
        f.Recorder.PreloadA(101, [route]);
        if (requests != 1 || f.Reads != 1) throw new Exception("No finder preload");
        var msg = new SeString();
        msg.Payloads.Add(new TextPayload("Rank A: 女王蜂 "));
        msg.Payloads.Add(new MapLinkPayload(134, 30, 20, 20));
        msg.Payloads.Add(new TextPayload(" <银泪湖> was just killed"));
        f.Chat.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, msg));
        f.Entries.AddRange([f.Row(1, 101, 0, 2), f.Row(1, 102, 0, 3), f.Row(1, 101, 1, 2),
            f.Row(3, 101, 0, 3) with { TerritoryId = 135 }]);
        f.Recorder.TickSRecording(Environment.TickCount64 + 1000);
        if (f.A.GetAllTrainRecords().Single().Instance != 1) throw new Exception("Kill or route ignored");
        f.World = 102;
        f.Recorder.TickSRecording(Environment.TickCount64 + 5000);
        if (f.A.GetAllTrainRecords().Count != 1) throw new Exception("Previous visit followed a world change");
        f.Recorder.PreloadA(102, [route]);
        if (f.A.GetTrainRecords(102).Single().MobID != 1 || requests != 1) throw new Exception("Finder repeated request");
    }

    private static void SonarRelayRetry()
    {
        using var f = new LiveFixture();
        var attempts = 0;
        f.Recorder.RequestRelayData = () => ++attempts == 1 ? SonarRelayRequest.Unavailable : SonarRelayRequest.Filtered;
        f.BeginManualA(7, 101);
        f.Config.HuntTrainCaptureSonar = false;
        f.Recorder.TickSRecording(0);
        f.Config.HuntTrainCaptureSonar = true;
        f.A.RecordingSuppressed = true;
        f.Recorder.TickSRecording(1);
        if (attempts != 0 || f.Reads != 0) throw new Exception("Disabled reader requested relay");
        f.A.RecordingSuppressed = false;
        f.Entries.Add(f.Row(1, 101, 0, 1));
        f.Recorder.TickSRecording(10);
        if (attempts != 1 || f.A.GetAllTrainRecords().Single().WorldID != 101)
            throw new Exception("No local fallback");
        f.Recorder.TickSRecording(2510);
        f.BeginManualA(6, 102);
        f.Recorder.TickSRecording(2520);
        if (!f.Recorder.AStatus.Contains("追踪范围")) throw new Exception("No partial-tracking notice");
        f.Entries.AddRange([f.Row(1, 101, 2, 3), f.Row(3, 102, 0, 2) with { TerritoryId = 135 }]);
        foreach (var now in new[] { 3520, 6520, 12520, 22520, 37520, 60000, 120000 }) f.Recorder.TickSRecording(now);
        if (f.A.GetAllTrainRecords().Count != 2 || f.A.GetTrainRecords(102).Single().MobID != 3 ||
            attempts != 2 || f.Reads != 8) throw new Exception("Retry budget, recording generation or shared cooldown");
        f.A.RecordTrain = false;
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(120001);
        if (attempts != 3) throw new Exception("New S session did not refresh");
    }

    private static void SnapshotS()
    {
        using var f = new LiveFixture();
        f.Entries.AddRange([f.Row(2, 101, 1, 4), f.Row(2, 102, 2, 5), f.Row(2, 101, 2, 6), f.Row(2, 102, 1, 10),
            f.Row(1, 101, 1, 14), f.Row(2, 999, 1, 15), f.Row(2, 101, 2, 3) with { Position = new(20, 30, 47), FoundUtc = f.Now.AddMinutes(-6) },
            f.Row(2, 101, 3, 4) with { Position = new(float.NaN, 100, 100) }, f.Row(2, 101, 4, 1) with { TerritoryId = 777 }]);
        f.A.RecordTrain = true;
        f.Recorder.TickSRecording(0);
        if (f.Reads != 0) throw new Exception("A must not trigger S snapshot");
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(1);
        var order = f.Config.SRankTrain.HuntTrainWorldTabOrder;
        var rows = f.S.GetAllTrainRecords(order);
        if (f.Saves != 1 || !rows.Select(m => (m.WorldID, m.Instance)).SequenceEqual([(102u, 1u), (102u, 2u), (101u, 2u), (101u, 1u)]) ||
            rows.Any(m => m.MobID != 2 || m.Dead || m.LastObservedUtc.HasValue || m.Source != HuntRecordSource.Sonar) ||
            rows[2].WorldPosition?.X != 20 || rows[2].Position != MapHelpers.ConvertToMapCoordinate(new(20, 30, 47), 100))
            throw new Exception("S grouping or coordinates: " + f.Recorder.SStatus);
        f.S.TrainRemove(rows[0]);
        f.Recorder.TickSRecording(20000);
        if (f.Reads != 1 || f.S.GetAllTrainRecords().Count != 3 || f.A.GetAllTrainRecords().Count != 0)
            throw new Exception("No re-add during recording");
        f.S.RecordTrain = false;
        f.Recorder.TickSRecording(21000);
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(22000);
        if (f.Reads != 2 || f.S.GetAllTrainRecords().Count != 4) throw new Exception("New session resync");
        var previous = f.S.GetAllTrainRecords(order);
        var manual = previous.AsEnumerable().Reverse().ToList();
        if (!f.S.ReorderSAll(order, previous, manual)) throw new Exception("manual order");
        f.S.RecordTrain = false; f.Recorder.TickSRecording(23000);
        f.S.RecordTrain = true; f.Entries.Add(f.Row(2, 101, 5, 1)); f.Recorder.TickSRecording(24000);
        var after = f.S.GetAllTrainRecords(order);
        if (after.Count != 5 || after[2].Instance != 5 || !after.Where(m => m.Instance != 5).SequenceEqual(manual))
            throw new Exception("Existing manual order lost");
    }

    private static void SnapshotA()
    {
        using var f = new LiveFixture();
        f.Entries.AddRange([f.Row(1, 101, 0, 2), f.Row(1, 102, 0, 3), f.Row(2, 101, 1, 5)]);
        var route = new PatrolRoute { TerritoryId = 134, MapId = 30, Expansion = 5, Points = [new()] };
        f.Recorder.PreloadA(101, [route]);
        f.A.RecordTrain = true;
        f.Recorder.TickSRecording(0);
        f.Recorder.PreloadA(102, [route]);
        if (f.Reads != 0) throw new Exception("Manual A recording or travel started a read");
        route.Expansion = 4; f.Recorder.PreloadA(101, [route]);
        route.Expansion = 5; route.MapId = 31; f.Recorder.PreloadA(101, [route]);
        route.MapId = 30; route.Points[0].ForA = false; f.Recorder.PreloadA(101, [route]);
        if (f.A.GetAllTrainRecords().Count != 0) throw new Exception("unselected results");
        route.Points[0].ForA = true;
        f.Recorder.PreloadA(101, [route]);
        var a = f.A.GetAllTrainRecords().Single();
        if (a.WorldID != 101 || a.MobID != 1 || f.S.GetAllTrainRecords().Count != 0) throw new Exception("Wrong rank or world");
        a.Dead = true;
        f.Recorder.PreloadA(101, [route]);
        if (!a.Dead || f.A.GetAllTrainRecords().Count != 1) throw new Exception("Duplicate or stale revival");
        f.World = 102;
        f.Recorder.PreloadA(102, [route]);
        if (f.A.GetTrainRecords(102).Single().MobID != 1 || f.A.GetAllTrainRecords().Count != 2)
            throw new Exception("arrival did not load second server");
    }

    private static void ManualASnapshot()
    {
        using var f = new LiveFixture();
        f.Entries.AddRange([f.Row(1, 101, 0, 2), f.Row(1, 102, 0, 3), f.Row(2, 102, 1, 1),
            f.Row(3, 102, 0, 2) with { TerritoryId = 135 }, f.Row(3, 101, 0, 2) with { TerritoryId = 135 }]);
        f.Recorder.TickSRecording(0);
        if (f.Reads != 0) throw new Exception("Sonar queried before confirmation");
        f.BeginManualA(7, 102);
        f.Recorder.TickSRecording(10);
        var row = f.A.GetAllTrainRecords().Single();
        if (row.WorldID != 102 || row.MobID != 1 || row.Source != HuntRecordSource.Sonar)
            throw new Exception("Manual snapshot used the player's server or the wrong version");
        f.A.TrainRemove(row);
        f.Recorder.TickSRecording(30_000);
        if (f.Reads != 1 || f.A.GetAllTrainRecords().Count != 0) throw new Exception("Repeated manual snapshot");
        f.A.RecordTrain = false;
        f.BeginManualA(6, 101, 102);
        f.Recorder.TickSRecording(30_001);
        var rows = f.A.GetAllTrainRecords();
        if (f.Reads != 2 || rows.Count != 2 || rows.Any(r => r.MobID != 3) || rows.Select(r => r.WorldID).Distinct().Count() != 2)
            throw new Exception("Second manual scope must replace the first in the same frame");
    }

    private static void ManualASnapshotRetry()
    {
        using var f = new LiveFixture();
        f.BeginManualA(7, 101);
        f.Config.HuntTrainCaptureSonar = false;
        f.Recorder.TickSRecording(0);
        f.Config.HuntTrainCaptureSonar = true;
        f.A.RecordingSuppressed = true;
        f.Recorder.TickSRecording(1);
        if (f.Reads != 0) throw new Exception("Disabled Sonar read");
        f.A.RecordingSuppressed = false;
        f.Fail = true;
        foreach (var now in new[] { 10, 11, 2510, 5010, 7510, 10010 }) f.Recorder.TickSRecording(now);
        if (f.Reads != 3) throw new Exception("Sonar retry budget should be three per session");
        f.A.RecordTrain = false;
        f.Recorder.TickSRecording(11000);
        f.BeginManualA(7, 101);
        f.Fail = false;
        f.Entries.Add(f.Row(1, 101, 0, 1));
        f.Recorder.TickSRecording(11001);
        if (f.Reads != 4 || f.A.GetTrainRecords(101).Single().MobID != 1) throw new Exception("Retry state leaked");
    }

    private static void SnapshotUnavailable()
    {
        using var f = new LiveFixture();
        f.Entries.Add(f.Row(2, 101, 0, 1));
        f.Fail = true;
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(0);
        if (!f.S.RecordTrain || !f.Recorder.SStatus.Contains("未加载")) throw new Exception("unavailable");
        f.S.RecordTrain = false;
        f.Fail = false;
        f.Recorder.TickSRecording(3000);
        f.S.RecordTrain = true; f.Config.SRankTrain.HuntTrainCaptureSonar = false;
        f.Recorder.TickSRecording(6000);
        if (f.S.GetAllTrainRecords().Count != 0 || f.Reads != 1) throw new Exception("recorded while disabled");
    }

    private static void SManualSyncBypassesSharedCooldownWithGuard()
    {
        using var f = new LiveFixture();
        var sonarRequests = 0;
        var nestRequests = 0;
        f.Recorder.RequestRelayData = () => { sonarRequests++; return SonarRelayRequest.Sent; };
        f.Recorder.ReadNest = _ =>
        {
            nestRequests++;
            return Task.FromResult<IReadOnlyList<NestLiveEntry>>([
                new(2, 102, "水晶塔", 134, 1, new(18.5f, 12.5f), DateTime.UtcNow.AddSeconds(-4))
            ]);
        };

        // First trigger A recording so the 30s shared cooldown is active.
        f.BeginManualA(7, 101);
        f.Recorder.TickSRecording(1_000);
        if (sonarRequests != 1 || nestRequests != 1) throw new Exception("Expected initial A relay + Nest request");

        // 2 seconds later (still inside A's 30s Sonar cooldown and 5m Nest cooldown):
        // S manual sync refreshes Sonar immediately while reusing the fresh all-world Nest snapshot (no duplicate Nest hit).
        f.Entries.Add(f.Row(2, 101, 0, 2));
        f.S.RecordTrain = true;
        f.Recorder.TriggerManualSync(true, 3_000);
        f.Recorder.TickSRecording(3_001);
        if (sonarRequests != 2 || nestRequests != 1)
            throw new Exception($"Expected S manual sync to refresh Sonar and reuse fresh Nest snapshot: sonar={sonarRequests} nest={nestRequests}");
        if (!f.Recorder.SStatus.Contains("已请求同步") || !f.Recorder.CompactSStatus.Contains("Sonar"))
            throw new Exception($"Missing explicit sync status: SStatus={f.Recorder.SStatus} Compact={f.Recorder.CompactSStatus}");
        if (f.S.GetAllTrainRecords().Count != 2)
            throw new Exception($"Expected both Sonar (101) and Nest (102) S rows, got {f.S.GetAllTrainRecords().Count}");

        // Rapid click 1 second later must be throttled by both Sonar (5s) and Nest (5m) guards.
        f.Recorder.TriggerManualSync(true, 4_000);
        if (sonarRequests != 2 || nestRequests != 1)
            throw new Exception($"Anti-spam guard failed: sonar={sonarRequests} nest={nestRequests}");

        // After 5 seconds Sonar refreshes locally, while Nest stays blocked by its 5-minute manual cooldown.
        f.Recorder.TriggerManualSync(true, 9_000);
        f.Recorder.TickSRecording(9_001);
        if (sonarRequests != 3 || nestRequests != 1)
            throw new Exception($"Expected Sonar refresh + Nest 5-min cooldown at +6s, got sonar={sonarRequests} nest={nestRequests}");

        // After 5 minutes from the initial Nest fetch (t=1000), Nest refreshes again.
        f.Recorder.TriggerManualSync(true, 302_000);
        f.Recorder.TickSRecording(302_001);
        if (sonarRequests != 4 || nestRequests != 2)
            throw new Exception($"Manual refresh after 5-min Nest cooldown did not fire: sonar={sonarRequests} nest={nestRequests}");
    }

    private static void SManualSyncRecoversRecentKillsFirst()
    {
        using var f = new LiveFixture();
        var old = OldWorm(f);
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(1_000);
        if (f.S.TrainRemoveDead() != 1) throw new Exception("Expected dead S row removal");
        f.S.RecordTrain = false;
        f.Recorder.TickSRecording(2_000);

        // Fresh manual S start must recover the snapshot death before reading stale Sonar live rows.
        f.Entries.Add(f.Row(2, 101, 0, 26));
        f.S.RecordTrain = true;
        f.Recorder.TriggerManualSync(true, 10_000);
        if (f.S.GetAllTrainRecords().Count != 0)
            throw new Exception("Manual sync resurrected a recently killed S mob before BeginSRecording ran");
    }

    private static void AOnlyLocalSonarKillPollAndFreshNotifyGuard()
    {
        using var f = new LiveFixture();
        // Record only A-rank (S is OFF) to ensure PollLocalSonarKills still runs before the S early return.
        f.Recorder.ReadLocalAKills = () => f.Entries.Where(e => e.KilledUtc.HasValue).ToList();
        f.Entries.Add(f.Row(1, 101, 0, 10));
        f.BeginManualA(7, 101);
        f.Recorder.TickSRecording(1_000);
        // Drain RelayDelays so captureA.NextRead becomes long.MaxValue.
        for (long t = 2_000; t <= 80_000; t += 16_000)
            f.Recorder.TickSRecording(t);
        var aliveRow = f.A.GetTrainRecords(101).SingleOrDefault();
        if (aliveRow == null || aliveRow.Dead)
            throw new Exception("Expected living A row before local Sonar kill poll");

        // Now Sonar memory reports the A mob killed (with no chat message).
        var killedAt = DateTime.UtcNow;
        f.Entries.Clear();
        f.Entries.Add(new(1, 101, 134, 0, default, killedAt.AddMinutes(-5), killedAt, killedAt));
        f.Recorder.TickSRecording(110_000);
        if (!aliveRow.Dead)
            throw new Exception("A-only recording failed to mark A mob dead via zero-traffic local Sonar memory poll");
    }

    private static void SpawnedSSMainEntersSTrainMultiZoneAndKillSync()
    {
        using var f = new LiveFixture();
        f.S.RecordTrain = true;

        // 1. Sonar live snapshot reports Ker (10615) in Labyrinthos (956) + Nest reports Ker (10615) in Elpis (961) on the SAME world,
        // plus an SS minion (10616) that must be ignored.
        f.Entries.Add(new SonarLiveEntry(10615, 101, 956, 0, new(10, 20, 30), f.Now.AddMinutes(-3), f.Now.AddMinutes(-1)));
        f.Entries.Add(new SonarLiveEntry(10616, 101, 956, 0, new(12, 20, 32), f.Now.AddMinutes(-2), f.Now.AddMinutes(-1)));
        f.Recorder.ReadNest = _ => Task.FromResult<IReadOnlyList<NestLiveEntry>>([
            new(10615, 101, "银泪湖", 961, 0, new(22.7f, 19.8f), DateTime.UtcNow.AddSeconds(-4), "SS"),
            new(10616, 101, "银泪湖", 961, 0, new(17.2f, 6.8f), DateTime.UtcNow.AddSeconds(-4), "SS"),
        ]);

        f.Recorder.TickSRecording(1_000);
        f.Recorder.TickSRecording(1_001);
        var rows = f.S.GetTrainRecords(101);
        if (rows.Count != 2 || !rows.Any(m => m.MobID == 10615 && m.TerritoryID == 956) || !rows.Any(m => m.MobID == 10615 && m.TerritoryID == 961))
            throw new Exception($"Expected two Ker SS entries across distinct zones on same world, got {rows.Count}");

        // 2. Sonar chat report for Ker in Elpis on world 102 also enters S train.
        var chatSpawn = new SeString();
        chatSpawn.Payloads.Add(new TextPayload("Rank SS: 克尔 "));
        chatSpawn.Payloads.Add(new MapLinkPayload(961, 700, 22.7f, 19.8f));
        chatSpawn.Payloads.Add(new TextPayload(" <水晶塔>"));
        f.Chat.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, chatSpawn));
        if (f.S.GetTrainRecords(102).Single().MobID != 10615)
            throw new Exception("Sonar Rank SS chat message did not enter S train");

        // 3. Sonar kill for Ker in Labyrinthos (956) marks ONLY 956 dead, leaving Elpis (961) alive.
        var chatKill = new SeString();
        chatKill.Payloads.Add(new TextPayload("Rank SS: 克尔 "));
        chatKill.Payloads.Add(new MapLinkPayload(956, 695, 25.0f, 16.0f));
        chatKill.Payloads.Add(new TextPayload(" <银泪湖> was just killed"));
        f.Chat.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, chatKill));
        var lab = f.S.GetTrainRecords(101).Single(m => m.TerritoryID == 956);
        var elpis = f.S.GetTrainRecords(101).Single(m => m.TerritoryID == 961);
        if (!lab.Dead || elpis.Dead)
            throw new Exception($"Expected only Labyrinthos Ker dead: lab={lab.Dead}, elpis={elpis.Dead}");
    }
}
