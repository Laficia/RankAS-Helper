using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;

internal static partial class SonarEventChecks
{
    private static NestLiveEntry NestSample() =>
        new(2, 101, "银泪湖", 134, 0, new(18.5f, 12.5f), DateTime.UtcNow.AddSeconds(-5));

    private static void NestSRecording()
    {
        using var f = new LiveFixture();
        f.Config.HuntTrainCaptureNest = false;
        f.Config.SRankTrain.HuntTrainCaptureSonar = false;
        var row = NestSample();
        var reads = 0;
        f.Recorder.ReadNest = _ =>
        {
            reads++;
            return Task.FromResult<IReadOnlyList<NestLiveEntry>>([
                row, row with { MobId = 1 }, row with { Instance = 10 }, row with { TerritoryId = 777 },
                row with { Instance = 1, WorldName = "水晶塔" }, row with { Instance = 2, Position = new(99, 20) },
                row with { Instance = 3, SeenUtc = f.Now.AddMinutes(-3) }, row with { Instance = 4, SeenUtc = f.Now.AddMinutes(1) },
                row with { Instance = 5, Position = new(float.NaN, 18) }]);
        };
        f.A.RecordTrain = true;
        f.Recorder.TickSRecording(0);
        if (reads != 0) throw new Exception("Disabled A source triggered Nest");
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(1);
        f.Recorder.TickSRecording(2);
        f.Recorder.TickSRecording(30000);
        if (reads != 1 || f.Reads != 0 || f.A.GetAllTrainRecords().Count != 0 || f.S.GetAllTrainRecords().Count != 1 ||
            !f.Recorder.CombinedSStatus.Contains("新增 1"))
            throw new Exception("Nest filters or polling: " + f.Recorder.SStatus);
        var added = f.S.GetAllTrainRecords().Single();
        if (added.Source != HuntRecordSource.Nest || added.Dead || added.SonarReceivedUtc.HasValue ||
            added.WorldPosition.HasValue || added.LastObservedUtc.HasValue || added.LastSeenUTC != row.SeenUtc ||
            added.NestUpdatedUtc != row.SeenUtc || !HuntRecordInfo.Describe(added).Contains("雀巢"))
            throw new Exception("Nest must not fabricate a Sonar event or a live scan");
        var shared = ExportImport.Import(f.S.ExportAllTrains(), new List<HuntTrainMob>()).Single();
        if (shared.Source == HuntRecordSource.Nest || shared.WorldID != row.WorldId || shared.MapID != 30 ||
            shared.Position != row.Position || shared.Instance != 0 || shared.MobID != 2)
            throw new Exception("Nest sharing compatibility");
        f.Config.SRankTrain.HuntTrainCaptureNest = false;
        f.Recorder.TickSRecording(60000);
        if (reads != 1) throw new Exception("Disabled Nest read");
    }

    private static void NestDeduplication()
    {
        using var f = new LiveFixture();
        f.Entries.Add(f.Row(2, 102, 0, 1));
        var row = NestSample();
        var polls = 0;
        f.Recorder.ReadNest = _ =>
        {
            polls++;
            return Task.FromResult<IReadOnlyList<NestLiveEntry>>([
                row, row with { WorldId = 102, WorldName = "水晶塔" }, row with { Instance = 1 },
                row with { Instance = polls == 1 ? 1u : 2u }]);
        };
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(0);
        var msg = new SeString();
        msg.Payloads.Add(new TextPayload("Rank S: 测试S "));
        msg.Payloads.Add(new MapLinkPayload(134, 30, 18.5f, 12.5f));
        msg.Payloads.Add(new TextPayload(" <银泪湖> was just killed"));
        f.Chat.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, msg));
        f.Recorder.TickSRecording(1);
        var sonar = f.S.GetTrainRecords(102).Single();
        var nest = f.S.GetTrainRecords(101).Single();
        if (nest.Instance != 1 || sonar.Source != HuntRecordSource.Sonar || !sonar.WorldPosition.HasValue ||
            sonar.NestUpdatedUtc != row.SeenUtc)
            throw new Exception("Stale Nest result replaced Sonar or superseded a kill");
        f.S.TrainRemove(nest);
        sonar.Dead = true;
        // Ongoing recording does NOT auto-poll Nest; manual sync within 5-min CD stays blocked, after 5 min fires the second read.
        f.Recorder.TickSRecording(180_000);
        if (polls != 1) throw new Exception("Ongoing recording unexpectedly auto-polled Nest");
        f.Recorder.TriggerManualSync(true, 180_100);
        f.Recorder.TickSRecording(180_101);
        if (polls != 1) throw new Exception("Manual sync within 5-minute Nest cooldown unexpectedly fired");
        f.Recorder.TriggerManualSync(true, 300_100);
        f.Recorder.TickSRecording(300_101);
        f.Recorder.TickSRecording(300_102);
        if (polls != 2 || f.S.GetTrainRecords(101).Single().Instance != 2 || !f.S.GetTrainRecords(102).Single().Dead)
            throw new Exception("Second Nest read reinserted an old spawn or missed a new line");
    }

    private static HuntTrainMob OldWorm(LiveFixture f)
    {
        var seen = f.Now.AddMinutes(-25);
        var row = new HuntTrainMob("测试S", 2, 134, 30, 0, "地图", new(18, 15), seen,
            worldId: 101, worldName: "银泪湖", source: HuntRecordSource.Scan, lastObservedUtc: seen,
            sonarKilledUtc: seen.AddMilliseconds(762));
        f.S.AddMob(row);
        return f.S.GetTrainRecords(101).Single();
    }

    private static void OldSKill()
    {
        using var f = new LiveFixture();
        var old = OldWorm(f);
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(0);
        if (!old.Dead) throw new Exception("Previous scan incorrectly won over a later kill");
        if (f.S.TrainRemoveDead() != 1) throw new Exception("Remove dead");
        f.S.RecordTrain = false; f.Recorder.TickSRecording(1);
        f.Entries.AddRange([f.Row(2, 101, 0, 26), f.Row(2, 101, 1, 1), f.Row(2, 102, 0, 1)]);
        f.Recorder.ReadNest = _ => Task.FromResult<IReadOnlyList<NestLiveEntry>>([NestSample()]);
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(2);
        f.Recorder.TickSRecording(3);
        if (f.S.GetTrainRecords(101).Single().Instance != 1 || f.S.GetTrainRecords(102).Single().Instance != 0)
            throw new Exception("Stale hunt inserted after clear or a different server/line was suppressed");
    }

    private static void RestoredS()
    {
        using var f = new LiveFixture();
        var old = OldWorm(f);
        f.S.RecordTrain = true; f.Recorder.TickSRecording(0);
        f.S.SetDead(old, false);
        f.S.RecordTrain = false; f.Recorder.TickSRecording(1);
        f.S.LoadHuntTrainRecord();
        f.S.RecordTrain = true; f.Recorder.TickSRecording(2);
        var restored = f.S.GetTrainRecords(101).Single();
        if (restored.Dead || restored.HasConfirmedKill || !restored.SonarKilledUtc.HasValue)
            throw new Exception("Manual restore must survive reopening without erasing the historical timestamp");
        if (!f.S.MarkSonarKilled(restored, f.Now, out _) || !restored.Dead || !restored.HasConfirmedKill)
            throw new Exception("New confirmed kill must clear the manual override");
    }

    private static void NestStop()
    {
        using var f = new LiveFixture();
        CancellationToken token = default;
        var late = new TaskCompletionSource<IReadOnlyList<NestLiveEntry>>();
        f.Recorder.ReadNest = t => { token = t; return late.Task; };
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(0);
        f.S.RecordTrain = false;
        f.Recorder.TickSRecording(1);
        late.SetResult([NestSample()]);
        f.Recorder.TickSRecording(2);
        if (!token.IsCancellationRequested || f.S.GetAllTrainRecords().Count > 0 || f.Recorder.CombinedSStatus.Contains("雀巢"))
            throw new Exception("Result arrived after stop");
        f.Recorder.ReadNest = _ => Task.FromResult<IReadOnlyList<NestLiveEntry>>([NestSample()]);
        f.S.RecordTrain = true;
        // Rapid stop/start inside the 90s reconnect cooldown must not hammer Nest again.
        f.Recorder.TickSRecording(3);
        if (f.S.GetAllTrainRecords().Count != 0) throw new Exception("Rapid stop/start bypassed reconnect cooldown");
        // After cooldown expires (or via manual sync), reopening refreshes cleanly.
        f.S.RecordTrain = false;
        f.Recorder.TickSRecording(90_000);
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(91_000);
        f.Recorder.TickSRecording(91_001);
        if (f.S.GetAllTrainRecords().Count != 1) throw new Exception("New S session after cooldown must refresh");
    }
}
