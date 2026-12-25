using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts.Models;

internal static partial class SonarEventChecks
{
    private static NestLiveEntry NestASample() => NestSample() with { MobId = 1, Rank = "A" };

    private static void NestPoll(LiveFixture fixture, long now)
    {
        fixture.Recorder.TickSRecording(now);
        fixture.Recorder.TickSRecording(now + 1);
    }

    private static void NestARecording()
    {
        using var f = new LiveFixture();
        var row = NestASample();
        var reads = 0;
        f.A.SelectWorld(102);
        f.Config.HuntTrainCaptureSonar = false;
        f.Recorder.ReadNest = _ =>
        {
            reads++;
            return Task.FromResult<IReadOnlyList<NestLiveEntry>>([
                row, NestSample(), row with { MobId = 2, Instance = 1 }, row with { WorldId = 102, WorldName = "水晶塔" },
                row with { Instance = 2, WorldName = "水晶塔" }, row with { Instance = 3, TerritoryId = 777 },
                row with { Instance = 4, Position = new(99, 20) }, row with { Instance = 5, Position = new(12, float.NaN) },
                row with { Instance = 6, SeenUtc = f.Now.AddSeconds(-121) }, row with { Instance = 7, SeenUtc = f.Now.AddMinutes(1) },
                row with { Instance = 8, Rank = "S" }, row with { Instance = 10 }]);
        };
        NestPoll(f, 0);
        if (reads != 0 || f.A.GetAllTrainRecords().Count != 0) throw new Exception("Closed A recorder queried Nest");
        f.A.RecordTrain = true;
        NestPoll(f, 10);
        var added = f.A.GetAllTrainRecords().Single();
        if (reads != 1 || added.WorldID != 101 || added.Instance != 0 || added.MobID != 1 || added.MapID != 30 ||
            added.Position != row.Position || added.Source != HuntRecordSource.Nest || added.WorldPosition.HasValue ||
            added.LastObservedUtc.HasValue || added.SonarReceivedUtc.HasValue || added.LastSeenUTC != row.SeenUtc ||
            added.NestUpdatedUtc != row.SeenUtc || added.Dead || f.S.GetAllTrainRecords().Count != 0 ||
            !f.Recorder.CombinedAStatus.Contains("雀巢"))
            throw new Exception("Nest A capture must use the visited world and preserve the board observation");
        f.Config.HuntTrainCaptureNest = false;
        NestPoll(f, 70_000);
        if (reads != 1) throw new Exception("Disabled A source continued to poll");
    }

    private static void NestAFinder()
    {
        using var f = new LiveFixture();
        f.A.RecordTrain = true;
        var selected = false;
        var calls = 0;
        f.Recorder.AcceptPatrolA = (world, territory, map, expansion) =>
        {
            calls++;
            return selected && (world, territory, map, expansion) == (101u, 134u, 30u, 5);
        };
        f.Recorder.ReadNest = _ => Task.FromResult<IReadOnlyList<NestLiveEntry>>([NestASample()]);
        NestPoll(f, 0);
        if (calls == 0 || f.A.GetAllTrainRecords().Count != 0) throw new Exception("Finder leaked unselected Nest A");
        selected = true;
        // Open-once mode: continuing recording does not auto-poll Nest; explicit manual sync refreshes.
        NestPoll(f, 90_000);
        if (f.A.GetAllTrainRecords().Count != 0) throw new Exception("Ongoing recording unexpectedly auto-polled Nest");
        f.Recorder.TriggerManualSync(false, 90_100);
        NestPoll(f, 90_101);
        if (f.A.GetTrainRecords(101).Single().MobID != 1) throw new Exception("Selected Nest A missing after manual sync");
    }

    private static void ManualAChat()
    {
        using var f = new LiveFixture();
        void Announce(string world, bool killed = false)
        {
            var msg = new SeString();
            msg.Payloads.Add(new TextPayload("Rank A: 女王蜂 "));
            msg.Payloads.Add(new MapLinkPayload(134, 30, 18.5f, 12.5f));
            msg.Payloads.Add(new TextPayload($" <{world}>" + (killed ? " was just killed" : "")));
            f.Chat.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, msg));
        }
        f.BeginManualA(6, 102);
        Announce("水晶塔");
        f.A.RecordTrain = false;
        f.BeginManualA(7, 102);
        Announce("银泪湖");
        if (f.A.GetAllTrainRecords().Count != 0) throw new Exception("Out-of-scope Sonar chat accepted");
        Announce("水晶塔");
        var row = f.A.GetAllTrainRecords().Single();
        if (row.WorldID != 102 || row.Dead) throw new Exception("Wrong chat world");
        f.A.RecordTrain = false;
        f.BeginManualA(6, 101);
        Announce("水晶塔", killed: true);
        if (!row.Dead) throw new Exception("Recording filters disabled existing Sonar death monitoring");
        f.A.TrainRemoveDead();
        f.A.RecordTrain = false;
        f.BeginManualA(7, 102);
        f.Entries.Add(f.Row(1, 102, 0, 5));
        f.Recorder.TickSRecording(1);
        if (f.A.GetAllTrainRecords().Count != 0) throw new Exception("Stale snapshot restored a confirmed kill");
    }

    private static void ManualANest()
    {
        using var f = new LiveFixture();
        f.Config.HuntTrainCaptureSonar = false;
        f.BeginManualA(7, 102);
        f.S.RecordTrain = true;
        var a = NestASample() with { WorldId = 102, WorldName = "水晶塔" };
        f.Recorder.ReadNest = _ => Task.FromResult<IReadOnlyList<NestLiveEntry>>(
            [NestASample(), a, a with { Instance = 1, SeenUtc = f.Now.AddSeconds(-121) },
             a with { MobId = 3, TerritoryId = 135 }, NestSample()]);
        NestPoll(f, 0);
        var row = f.A.GetAllTrainRecords().Single();
        if (row.WorldID != 102 || row.MobID != 1 || row.Source != HuntRecordSource.Nest ||
            f.S.GetTrainRecords(101).Single().MobID != 2) throw new Exception("Manual Nest filters leaked across ranks");
        f.A.TrainRemove(row);
        f.World = 0;
        f.Recorder.TickSRecording(1500);
        f.World = 102;
        NestPoll(f, 91_000);
        if (f.A.GetAllTrainRecords().Count != 0) throw new Exception("Changing worlds reinserted a deleted stop");
    }

    private static void ManualANestGeneration()
    {
        using var f = new LiveFixture();
        f.BeginManualA(7, 101);
        f.S.RecordTrain = true;
        var pending = new TaskCompletionSource<IReadOnlyList<NestLiveEntry>>();
        f.Recorder.ReadNest = _ => pending.Task;
        f.Recorder.TickSRecording(0);
        f.A.RecordTrain = false;
        f.BeginManualA(7, 102);
        var remote = NestASample() with { WorldId = 102, WorldName = "水晶塔" };
        pending.SetResult([NestASample(), remote, NestSample()]);
        f.Recorder.TickSRecording(1);
        if (f.A.GetAllTrainRecords().Count != 0 || f.S.GetAllTrainRecords().Single().MobID != 2)
            throw new Exception("An old request reached the new A scope or S was interrupted");
        f.Recorder.ReadNest = _ => Task.FromResult<IReadOnlyList<NestLiveEntry>>([remote with { Instance = 3 }]);
        NestPoll(f, 92_000);
        if (f.A.GetTrainRecords(102).Single().Instance != 3) throw new Exception("New A scope failed to load");
    }

    private static void NestSharedRequest()
    {
        using var f = new LiveFixture();
        var calls = 0;
        var a = NestASample();
        var s = NestSample();
        var updated = s.SeenUtc.AddSeconds(2);
        f.Recorder.ReadNest = _ =>
        {
            calls++;
            return Task.FromResult<IReadOnlyList<NestLiveEntry>>([
                calls == 2 ? a with { SeenUtc = updated } : a, a with { WorldId = 102, WorldName = "水晶塔" },
                calls == 2 ? s with { SeenUtc = updated, Position = new(17, 18) } : s,
                s with { WorldId = 102, WorldName = "水晶塔" }]);
        };
        f.S.RecordTrain = f.A.RecordTrain = true;
        NestPoll(f, 0);
        f.Recorder.TickSRecording(89_999);
        f.Recorder.TickSRecording(200_000);
        if (calls != 1 || f.A.GetAllTrainRecords().Single().MobID != 1 ||
            f.S.GetTrainRecords(101).Single().MobID != 2 || f.S.GetTrainRecords(102).Single().MobID != 2)
            throw new Exception("Two recorders must share one open-time request and never auto-poll while open");
        f.A.TrainRemove(f.A.GetTrainRecords(101).Single());
        var recorded = f.S.GetTrainRecords(101).Single().RecordedAtUtc;
        f.Recorder.TriggerManualSync(true, 300_100);
        NestPoll(f, 300_101);
        if (calls != 2 || f.A.GetAllTrainRecords().Count != 0 || f.S.GetAllTrainRecords().Count != 2)
            throw new Exception("Manual sync duplicated a row or restored a removed stop");
        var refreshed = f.S.GetTrainRecords(101).Single();
        if (refreshed.NestUpdatedUtc != updated || refreshed.RecordedAtUtc != recorded || refreshed.Position != s.Position ||
            f.S.GetTrainRecords(102).Single().NestUpdatedUtc != s.SeenUtc)
            throw new Exception("Nest refresh must only advance the matching board timestamp");
        f.Recorder.TriggerManualSync(true, 310_000);
        NestPoll(f, 310_001);
        if (calls != 2)
            throw new Exception("Manual sync within 5-minute Nest cooldown unexpectedly bypassed throttle");
        f.Recorder.TriggerManualSync(true, 600_200);
        NestPoll(f, 600_201);
        if (calls != 3 || f.S.GetTrainRecords(101).Single().NestUpdatedUtc != updated)
            throw new Exception("An older Nest report replaced a newer update");
    }

    private static void NestSharedStaggered()
    {
        foreach (var aFirst in new[] { false, true })
        foreach (var cached in new[] { false, true })
        {
            using var f = new LiveFixture();
            var calls = 0;
            var pending = new TaskCompletionSource<IReadOnlyList<NestLiveEntry>>();
            f.Recorder.ReadNest = _ => { calls++; return pending.Task; };
            var first = aFirst ? f.A : f.S;
            var second = aFirst ? f.S : f.A;
            first.RecordTrain = true;
            f.Recorder.TickSRecording(0);
            if (cached)
            {
                pending.SetResult([NestASample(), NestSample()]);
                f.Recorder.TickSRecording(1);
            }
            if (calls != 1 || second.GetAllTrainRecords().Count != 0)
                throw new Exception("First recorder accessed the second recorder's list");
            second.RecordTrain = true;
            f.Recorder.TickSRecording(2000);
            if (!cached) pending.SetResult([NestASample(), NestSample()]);
            NestPoll(f, 2100);
            if (calls != 1 || f.A.GetAllTrainRecords().Single().MobID != 1 || f.S.GetAllTrainRecords().Single().MobID != 2)
                throw new Exception($"Two recorders did not reuse a single query (A first={aFirst}, cached={cached})");
        }
    }

    private static void NestAStop()
    {
        foreach (var patrol in new[] { false, true })
        {
            using var f = new LiveFixture();
            var pending = new TaskCompletionSource<IReadOnlyList<NestLiveEntry>>();
            CancellationToken request = default;
            f.Recorder.ReadNest = token => { request = token; return pending.Task; };
            f.A.RecordTrain = f.S.RecordTrain = true;
            f.Recorder.TickSRecording(0);
            if (patrol) f.A.RecordingSuppressed = true;
            else f.A.RecordTrain = false;
            f.Recorder.TickSRecording(10);
            pending.SetResult([NestASample(), NestSample()]);
            f.Recorder.TickSRecording(20);
            if (request.IsCancellationRequested || f.S.GetAllTrainRecords().Single().MobID != 2 ||
                f.A.GetAllTrainRecords().Count != 0)
                throw new Exception("Closing or suppressing A capture should not discard S data or admit late A data");
        }
    }

    private static void NestAPatrol()
    {
        using var f = new LiveFixture();
        var queries = 0;
        f.Recorder.ReadNest = _ =>
        {
            queries++;
            return Task.FromResult<IReadOnlyList<NestLiveEntry>>([NestASample()]);
        };
        f.A.RecordTrain = true;
        f.A.RecordingSuppressed = true;
        f.Entries.Add(f.Row(1, 101, 0, 2));
        f.Recorder.PreloadA(101, [new() { TerritoryId = 134, MapId = 30, Expansion = 5, Points = [new()] }]);
        var msg = new SeString();
        msg.Payloads.Add(new TextPayload("Rank A: 女王蜂 "));
        msg.Payloads.Add(new MapLinkPayload(134, 30, 18.5f, 12.5f));
        msg.Payloads.Add(new TextPayload(" <银泪湖>"));
        f.Chat.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, msg));
        NestPoll(f, 0);
        if (queries != 0 || f.Reads != 0 || f.A.GetAllTrainRecords().Count != 0)
            throw new Exception("A sighting entered the list while recorded patrol was active");
        f.A.RecordingSuppressed = false;
        NestPoll(f, 100);
        if (!f.A.RecordTrain || queries != 1 || f.A.GetTrainRecords(101).Single().Source != HuntRecordSource.Nest)
            throw new Exception("A capture failed to resume after recorded patrol");
    }

    private static void NestAWorldChange()
    {
        using var f = new LiveFixture();
        var pending = new TaskCompletionSource<IReadOnlyList<NestLiveEntry>>();
        f.Recorder.ReadNest = _ => pending.Task;
        f.A.RecordTrain = true;
        f.Recorder.TickSRecording(0);
        f.World = 102;
        pending.SetResult([NestASample()]);
        f.Recorder.TickSRecording(5);
        if (f.A.GetAllTrainRecords().Count != 0) throw new Exception("Old world's Nest reply came through after arrival");

        var row = NestASample() with { WorldId = 102, WorldName = "水晶塔" };
        f.Recorder.ReadNest = _ => Task.FromResult<IReadOnlyList<NestLiveEntry>>([row]);
        NestPoll(f, 91_000);
        var existing = f.A.GetTrainRecords(102).Single();
        f.A.SetDead(existing, true);
        f.A.RecordTrain = false;
        f.Recorder.TickSRecording(92_000);
        f.A.RecordTrain = true;
        NestPoll(f, 93_000);
        if (!f.A.GetAllTrainRecords().Single().Dead) throw new Exception("Nest restored an existing death");
    }

    private static void NestAKill()
    {
        foreach (var alreadyRecorded in new[] { false, true })
        {
            using var f = new LiveFixture();
            var a = NestASample();
            if (alreadyRecorded)
                f.A.AddMob(new("女王蜂", 1, 134, 30, 0, "地图", a.Position, a.SeenUtc, worldId: 101, worldName: "银泪湖"));
            f.A.RecordTrain = f.S.RecordTrain = true;
            f.Recorder.ReadNest = _ => Task.FromResult<IReadOnlyList<NestLiveEntry>>([a, a with { Instance = 1 }, NestSample()]);
            f.Recorder.TickSRecording(0);
            var msg = new SeString();
            msg.Payloads.Add(new TextPayload("Rank A: 女王蜂 "));
            msg.Payloads.Add(new MapLinkPayload(134, 30, a.Position.X, a.Position.Y));
            msg.Payloads.Add(new TextPayload(" <银泪湖> was just killed"));
            f.Chat.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, msg));
            if (alreadyRecorded && f.A.TrainRemoveDead() != 1) throw new Exception("Expected one confirmed A kill");
            f.Recorder.TickSRecording(1);
            if (f.A.GetTrainRecords(101).Single().Instance != 1 || f.S.GetTrainRecords(101).Single().MobID != 2)
                throw new Exception("Kill protection must suppress only the matching A report");
        }
    }
}
