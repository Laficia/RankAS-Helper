using HuntHelper.Managers;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using Newtonsoft.Json;

internal static partial class SonarEventChecks
{
    private static HuntTrainMob StopA(LiveFixture f, uint world = 101, uint line = 0, uint id = 1)
    {
        var original = f.World;
        f.World = world;
        var seen = f.Now.AddMinutes(-40);
        f.A.AddMob(new("测试", id, id == 1 ? 134u : 135u, id == 1 ? 30u : 31u, line, "地图",
            new(10, 20), seen, source: HuntRecordSource.Scan, lastObservedUtc: seen));
        f.World = original;
        return f.A.GetTrainRecords(world).Single(m => m.Instance == line && m.MobID == id);
    }

    private static void SonarHistoryA()
    {
        using var f = new LiveFixture();
        var time = f.Now.AddMinutes(-10);
        var target = StopA(f, line: 1);
        var newer = StopA(f, line: 2);
        newer.NestUpdatedUtc = time.AddSeconds(1);
        var other = StopA(f, 102, 1);
        var otherVersion = StopA(f, id: 3);
        var kill = new SonarLiveEntry(1, 101, 134, 1, default, DateTime.UnixEpoch, time, time);
        f.Entries.AddRange([kill, kill with { WorldId = 102 }, kill with { Instance = 2 },
            kill with { Instance = 0 }, kill with { Instance = 9 }, kill with { MobId = 3, TerritoryId = 135 }]);
        f.Recorder.TickSRecording(0);
        if (target.Dead || f.Reads != 0) throw new Exception("Closed recording reconciled a kill");
        f.BeginManualA(7, 101);
        f.Recorder.TickSRecording(10);
        if (!target.Dead || target.SonarKilledUtc != time || target.SonarUpdatedUtc != time || target.NestKilledUtc != null ||
            target.Source != HuntRecordSource.Scan || target.Position.X != 10 || other.Dead || otherVersion.Dead || newer.Dead ||
            f.A.GetAllTrainRecords().Count != 4 || f.A.Snapshots.List().Count != 1)
            throw new Exception("Sonar kill scope or timestamp mismatch");
        f.A.SetDead(target, false);
        f.BeginManualA(7, 101);
        f.Recorder.TickSRecording(100);
        if (target.Dead) throw new Exception("Replay overrode manual restore");
        f.Config.SonarSyncAKills = false;
        f.BeginManualA(7, 102);
        f.Recorder.TickSRecording(200);
        if (other.Dead) throw new Exception("Disabled sync marked a kill");
    }

    private static void NestHistoryA()
    {
        using var f = new LiveFixture();
        var time = f.Now.AddMinutes(-5);
        var first = StopA(f);
        var second = StopA(f, 102);
        var newer = StopA(f, 102, 1);
        newer.LastObservedUtc = time;
        var other = StopA(f, id: 3);
        var report = NestASample() with { SeenUtc = time, KilledUtc = time };
        var remote = report with { WorldId = 102, WorldName = "水晶塔" };
        int history = 0, live = 0;
        f.Recorder.ReadNest = _ => { live++; return Task.FromResult<IReadOnlyList<NestLiveEntry>>([]); };
        f.Recorder.ReadNestKills = (ids, _) =>
        {
            history++;
            if (!ids.Order().SequenceEqual([101u, 102u])) throw new Exception("Missing world in combined query");
            return Task.FromResult<IReadOnlyList<NestLiveEntry>>([report, remote with { Instance = 1 },
                report with { MobId = 3, TerritoryId = 135 }, remote, report with { Instance = 6 }]);
        };
        f.BeginManualA(7, 101, 102);
        NestPoll(f, 0);
        // Instance zero is ambiguous if the same server already has split rows.
        if (!first.Dead || second.Dead || newer.Dead || other.Dead || first.NestKilledUtc != time ||
            first.SonarKilledUtc != null || !first.HasConfirmedKill || f.A.Snapshots.List().Count != 1 ||
            f.A.GetAllTrainRecords().Count != 4 || !f.Recorder.CombinedAStatus.Contains("雀巢已标记"))
            throw new Exception("Nest history scope, status or safety guard failed");
        if (JsonConvert.SerializeObject(first.ForSharing()).Contains("NestKilledUtc"))
            throw new Exception("Local kill metadata escaped into share code");
        f.A.SetDead(first, false);
        f.A.LoadHuntTrainRecord();
        f.A.RecordTrain = false;
        f.Recorder.TickSRecording(4);
        f.BeginManualA(7, 101, 102);
        NestPoll(f, 10);
        if (live != 1 || history != 1) throw new Exception("Quick stop/start repeated an API request");
        // Ongoing recording does NOT auto-poll Nest live snapshot.
        NestPoll(f, 95_001);
        if (history != 1 || live != 1 || f.A.GetAllTrainRecords().Any(m => m.Dead))
            throw new Exception("Ongoing recording unexpectedly refetched Nest snapshot or history");
        // 5-min Nest history cooldown holds through 121s; expires after 300s.
        NestPoll(f, 121_000);
        if (history != 1) throw new Exception("History polled during ongoing recording");
        f.BeginManualA(7, 101, 102);
        NestPoll(f, 301_000);
        if (history != 2 || live != 2 || f.A.GetAllTrainRecords().Any(m => m.Dead)) throw new Exception("New session did not refresh safely");
    }

    private static void NestHistoryGuards()
    {
        using var f = new LiveFixture();
        var pending = new TaskCompletionSource<IReadOnlyList<NestLiveEntry>>();
        var calls = 0;
        f.Recorder.ReadNest = _ => Task.FromResult<IReadOnlyList<NestLiveEntry>>([]);
        f.Recorder.ReadNestKills = (_, _) => { calls++; return pending.Task; };
        f.BeginManualA(7, 101);
        NestPoll(f, 0);
        var stop = StopA(f);
        f.Config.SonarSyncAKills = false;
        f.BeginManualA(7, 101);
        NestPoll(f, 100);
        if (calls != 0) throw new Exception("Disabled or empty session requested history");
        f.Config.SonarSyncAKills = true;
        f.BeginManualA(7, 101);
        NestPoll(f, 200);
        f.BeginManualA(7, 102);
        var time = f.Now.AddMinutes(-1);
        pending.SetResult([NestASample() with { SeenUtc = time, KilledUtc = time }]);
        NestPoll(f, 300);
        if (calls != 1 || stop.Dead) throw new Exception("Old history reply escaped its recording scope");
        f.Recorder.ReadNestKills = (_, _) => { calls++; return Task.FromException<IReadOnlyList<NestLiveEntry>>(new IOException()); };
        f.BeginManualA(7, 101);
        NestPoll(f, 301_000);
        NestPoll(f, 440_000);
        if (calls != 2 || stop.Dead || !f.Recorder.CombinedAStatus.Contains("核对失败"))
            throw new Exception("Failed history retried or changed a record");
    }
}
