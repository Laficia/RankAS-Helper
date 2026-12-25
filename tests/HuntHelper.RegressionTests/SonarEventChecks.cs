using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using HuntHelper;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;

internal static partial class SonarEventChecks
{
    public static readonly (string Name, Action Run)[] Tests =
    [
        ("A recording reconciles explicit Sonar deaths without touching newer, foreign or ambiguous records", SonarHistoryA),
        ("A history batches selected worlds and honors restore, cache, cooldown and stop", NestHistoryA),
        ("A history ignores late replies and failures and never polls when disabled or empty", NestHistoryGuards),
        ("A and S share a single Sonar relay request, filter late batches and stop independently", SonarRelayBatches),
        ("Sonar relay follows only confirmed finder arrivals and never resurrects a kill", SonarRelayFinder),
        ("Sonar relay respects opt-outs, scope changes and offline retries without re-requesting per poll", SonarRelayRetry),
        ("S snapshot requires active S recording, groups worlds by first discovery and reads just once", SnapshotS),
        ("Nest S capture requires S recording and preserves map links across sharing", NestSRecording),
        ("Nest A capture requires recording and validates the visited world, rank, timestamp and position", NestARecording),
        ("Nest A captures only selected finder routes without consuming out-of-scope reports", NestAFinder),
        ("Nest A and S recorders share a single request and handle each rank independently", NestSharedRequest),
        ("Staggered A and S starts share the in-flight or cached Nest snapshot in either order", NestSharedStaggered),
        ("Stopping or suppressing A recording discards pending A data while S continues", NestAStop),
        ("Recorded patrol blocks Nest, Sonar preload and Sonar chat without changing the recording preference", NestAPatrol),
        ("Late Nest A data never follows a world visit or overwrites an existing death", NestAWorldChange),
        ("A Sonar kill wins against a pending Nest result even after cleanup or before insertion", NestAKill),
        ("Nest never overwrites Sonar, restores a deleted row or ignores a matching death", NestDeduplication),
        ("Stopping S recording cancels and discards an in-flight Nest request", NestStop),
        ("Confirmed S kill wins over stale scans and both feeds while a fresh line or other server remains independent", OldSKill),
        ("Manual S restoration persists through reload and a subsequent kill takes precedence again", RestoredS),
        ("A snapshot is limited to patrol maps, version, rank and the visited server", SnapshotA),
        ("Manual A Sonar snapshot reads selected worlds and version once per confirmation", ManualASnapshot),
        ("Manual A Sonar chat filters world and version without suppressing death sync", ManualAChat),
        ("Manual A Sonar reads respect disabled capture, retries and patrol suppression", ManualASnapshotRetry),
        ("Manual A Nest records selected remote worlds, preserves S and excludes old sightings", ManualANest),
        ("Manual A scope changes discard in-flight Nest results without stopping S", ManualANestGeneration),
        ("Sonar snapshot errors do not block recording, and closed gates never mutate a train", SnapshotUnavailable),
        ("Actual Sonar chat event marks A dead without requiring A recording", () => Test()),
        ("Unnumbered Sonar kills respect only evidence for the target world and map", TestDetectedInstances),
        ("Disabled Sonar kill setting leaves existing records alive", () => Test(enabled: false)),
        ("Untagged player text cannot spoof a Sonar killed announcement", () => Test(sender: "玩家")),
        ("S killed messages never mark an A record with the same numeric id", () => Test(rank: "S")),
        ("Sonar kill preserves other servers and reports an explicit world mismatch", () => Test(world: "水晶塔")),
        ("Sonar sightings require the recording switch of the matching rank", TestRankRecordingGate),
        ("Disabling SRankTrain HuntTrainCaptureSonar stops S-rank Sonar capture", TestSRankCaptureDisabled),
        ("Sonar S-rank killed message with Lifestream trailing line marks S dead without adding dead record", TestSRankKillSyncWithLifestream),
        ("Sonar A-rank killed message with Lifestream trailing line still marks A dead", TestARankKillSyncWithLifestream),
        ("Stale dead S-rank record revives when a fresh Sonar spawn arrives after 30 minutes", TestSRankStaleDeadRevival),
        ("S manual recording start immediately triggers Sonar relay + Nest sync even within A shared cooldown and guards rapid clicks", SManualSyncBypassesSharedCooldownWithGuard),
        ("S manual sync recovers prior S deaths before importing live snapshots", SManualSyncRecoversRecentKillsFirst),
        ("A-only recording still catches A kills from zero-traffic local Sonar poll", AOnlyLocalSonarKillPollAndFreshNotifyGuard),
        ("Spawned SS bosses enter S train via chat, Sonar snapshot and Nest across multiple zones while minions stay excluded", SpawnedSSMainEntersSTrainMultiZoneAndKillSync),
    ];
    private sealed class Host : IChatGui, IGameGui
    {
        public event Action<IHandleableChatMessage>? ChatMessage;
        public void Raise(IHandleableChatMessage message) => ChatMessage?.Invoke(message);
        public void Print(SeString _) => throw new Exception("Unexpected outgoing chat");
        public void OpenMapWithMapLink(MapLinkPayload _) => throw new Exception("Unexpected map open");
    }
    private sealed record RelayMessage(SeString Sender, SeString MessageBody) : IHandleableChatMessage
    { public SeString Message { get; set; } = MessageBody; }
    private sealed class Client : IClientState { public bool IsLoggedIn => true; }
    private sealed class Data : IDataManager
    { public TestSheet<T> GetExcelSheet<T>() where T : struct => new(); }
    private static void TestDetectedInstances()
    {
        var layout = new HuntInstanceLayout();
        layout.Observe(101, 134, 1);
        Test(instances: layout, expectInstanced: true);
        layout.Observe(101, 134, 0);
        layout.Observe(102, 134, 3);
        layout.Observe(101, 200, 2);
        Test(instances: layout);
    }

    private static void Test(bool enabled = true, string sender = "Sonar", string rank = "A", string world = "银泪湖",
        HuntInstanceLayout? instances = null, bool expectInstanced = false)
    {
        using var dir = new TemporaryDirectory(); var host = new Host();
        using var a = new TrainManager(host, host, Path.Combine(dir.Path, "a.json"), () => new HuntTrainWorld(101, "银泪湖", "", 0));
        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "s.json"), () => new HuntTrainWorld(101, "银泪湖", "", 0));
        a.AddMob(new("女王蜂", 1, 134, 30, 0, "地图", new(20, 20), DateTime.UtcNow.AddMinutes(-1), worldId: 101, worldName: "银泪湖"));
        var config = new Configuration { SonarSyncAKills = enabled };
        var hunts = new HuntManager();
        instances ??= new HuntInstanceLayout();
        using var recorder = new SonarChatRecorder(host, new Client(), new Data(), hunts, a, s, config,
            (w, t) => instances.Instances(w, t, a.GetTrainRecords(w).Concat(s.GetTrainRecords(w))));
        var message = new SeString(); message.Payloads.Add(new TextPayload($"Rank {rank}: 女王蜂 "));
        message.Payloads.Add(new MapLinkPayload(134, 30, 20, 20));
        message.Payloads.Add(new TextPayload($" <{world}> was just killed"));
        host.Raise(new RelayMessage(new SeString { TextValue = sender }, message));
        var expected = !expectInstanced && enabled && sender == "Sonar" && rank == "A" && world == "银泪湖";
        if (a.HuntTrain.Single().Dead != expected || s.GetAllTrainRecords().Count != 0 || a.RecordTrain)
            throw new Exception("Sonar chat event routing failed");
        if (expectInstanced && !recorder.AStatus.Contains("未指定分线")) throw new Exception("Missing numbered-area protection");
        if (expected && !recorder.AStatus.Contains("已标记死亡")) throw new Exception("Missing kill sync status");
    }

    private static void TestRankRecordingGate()
    {
        using var dir = new TemporaryDirectory(); var host = new Host();
        using var a = new TrainManager(host, host, Path.Combine(dir.Path, "a.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0));
        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "s.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0), m => m.MobID == 2);
        var config = new Configuration();
        using var recorder = new SonarChatRecorder(host, new Client(), new Data(), new HuntManager(), a, s, config, (_, _) => [0]);
        var message = new SeString();
        message.Payloads.Add(new TextPayload("Rank S: 测试S "));
        message.Payloads.Add(new MapLinkPayload(134, 30, 18.5f, 12.5f));
        message.Payloads.Add(new TextPayload(" <\uE05D银泪湖>\n乌尔达哈现世回廊 \uE06F 银泪湖 \uE06F \uE0BB烈士庵 [\uE0BBLifestream]"));
        var sonar = new SeString { TextValue = "Sonar" };
        a.RecordTrain = true;
        host.Raise(new RelayMessage(sonar, message));
        if (s.GetAllTrainRecords().Count != 0 || a.GetAllTrainRecords().Count != 0)
            throw new Exception("A recording must not capture S reports");
        a.RecordTrain = false;
        s.RecordTrain = true;
        var aMessage = new SeString();
        aMessage.Payloads.Add(new TextPayload("女王蜂 "));
        aMessage.Payloads.Add(new MapLinkPayload(134, 30, 20, 20));
        aMessage.Payloads.Add(new TextPayload(" <银泪湖>"));
        host.Raise(new RelayMessage(sonar, aMessage));
        host.Raise(new RelayMessage(sonar, message));
        var rows = s.GetTrainRecords(101);
        if (rows.Count != 1 || rows[0].MobID != 2 || rows[0].Dead || rows[0].Source != HuntRecordSource.Sonar ||
            a.GetAllTrainRecords().Count != 0 || !recorder.SStatus.Contains("已录入"))
            throw new Exception($"S recording must only capture S reports: count={rows.Count}, status={recorder.SStatus}");
        if (rows[0].SonarUpdatedUtc.HasValue || !rows[0].SonarReceivedUtc.HasValue)
            throw new Exception("Chat receipt alone is not a Sonar tracker update");
        a.RecordTrain = true;
        host.Raise(new RelayMessage(sonar, aMessage));
        if (a.GetTrainRecords(101).Single().MobID != 1)
            throw new Exception("A recording must capture the same unprefixed Sonar report");
    }

    private static void TestSRankCaptureDisabled()
    {
        using var dir = new TemporaryDirectory(); var host = new Host();
        using var a = new TrainManager(host, host, Path.Combine(dir.Path, "a.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0));
        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "s.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0), m => m.MobID == 2);
        var config = new Configuration();
        config.SRankTrain.HuntTrainCaptureSonar = false;
        s.RecordTrain = true;
        using var recorder = new SonarChatRecorder(host, new Client(), new Data(), new HuntManager(), a, s, config, (_, _) => [0]);
        var message = new SeString();
        message.Payloads.Add(new TextPayload("Rank S: 测试S "));
        message.Payloads.Add(new MapLinkPayload(134, 30, 18.5f, 12.5f));
        message.Payloads.Add(new TextPayload(" <\uE05D银泪湖>\n乌尔达哈现世回廊 \uE06F 银泪湖 \uE06F \uE0BB烈士庵 [\uE0BBLifestream]"));
        host.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, message));
        if (s.GetAllTrainRecords().Count != 0 || !recorder.SStatus.Contains("设置已关闭"))
            throw new Exception($"Disabled S-rank Sonar capture should ignore message: status={recorder.SStatus}");
    }

    private static void TestSRankKillSyncWithLifestream()
    {
        using var dir = new TemporaryDirectory(); var host = new Host();
        using var a = new TrainManager(host, host, Path.Combine(dir.Path, "a.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0));
        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "s.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0), m => m.MobID == 2);
        a.AddMob(new("女王蜂", 1, 134, 30, 0, "地图", new(20, 20), DateTime.UtcNow.AddMinutes(-2), worldId: 101, worldName: "银泪湖"));
        var config = new Configuration();
        using var recorder = new SonarChatRecorder(host, new Client(), new Data(), new HuntManager(), a, s, config, (_, _) => [0]);

        // First: killed message when S record does not exist must NOT record a dead mob as alive
        var killMsg = new SeString();
        killMsg.Payloads.Add(new TextPayload("Rank S: 测试S "));
        killMsg.Payloads.Add(new MapLinkPayload(134, 30, 18.5f, 12.5f));
        killMsg.Payloads.Add(new TextPayload(" <\uE05D银泪湖> was just killed\n乌尔达哈现世回廊 \uE06F 银泪湖 \uE06F \uE0BB烈士庵 [\uE0BBLifestream]"));
        host.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, killMsg));
        if (s.GetAllTrainRecords().Count != 0 || a.HuntTrain.Single().Dead)
            throw new Exception("Lifestream-suffixed S kill message must not create a living record or affect A");

        // Second: record a living S-rank, then mark it dead via Lifestream-suffixed kill announcement
        s.AddMob(new("测试S", 2, 134, 30, 0, "地图", new(18.5f, 12.5f), DateTime.UtcNow.AddMinutes(-1), worldId: 101, worldName: "银泪湖"));
        host.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, killMsg));
        var sRow = s.GetTrainRecords(101).Single();
        if (!sRow.Dead || !sRow.SonarKilledUtc.HasValue || a.HuntTrain.Single().Dead || !recorder.SStatus.Contains("已标记死亡"))
            throw new Exception($"S-rank kill sync with Lifestream failed: dead={sRow.Dead}, status={recorder.SStatus}");
    }

    private static void TestARankKillSyncWithLifestream()
    {
        using var dir = new TemporaryDirectory(); var host = new Host();
        using var a = new TrainManager(host, host, Path.Combine(dir.Path, "a.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0));
        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "s.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0));
        a.AddMob(new("女王蜂", 1, 134, 30, 0, "地图", new(20, 20), DateTime.UtcNow.AddMinutes(-1), worldId: 101, worldName: "银泪湖"));
        var config = new Configuration { SonarSyncAKills = true };
        using var recorder = new SonarChatRecorder(host, new Client(), new Data(), new HuntManager(), a, s, config, (_, _) => [0]);
        var message = new SeString();
        message.Payloads.Add(new TextPayload("Rank A: 女王蜂 "));
        message.Payloads.Add(new MapLinkPayload(134, 30, 20, 20));
        message.Payloads.Add(new TextPayload(" <\uE05D银泪湖> was just killed\n乌尔达哈现世回廊 \uE06F 银泪湖 \uE06F \uE0BB玛穆克 [\uE0BBLifestream]"));
        host.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, message));
        if (!a.HuntTrain.Single().Dead || !recorder.AStatus.Contains("已标记死亡"))
            throw new Exception($"A-rank kill sync with Lifestream failed: status={recorder.AStatus}");
    }

    private static void TestSRankStaleDeadRevival()
    {
        using var dir = new TemporaryDirectory(); var host = new Host();
        using var a = new TrainManager(host, host, Path.Combine(dir.Path, "a.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0));
        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "s.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0), m => m.MobID == 2);
        s.AddMob(new("测试S", 2, 134, 30, 0, "地图", new(10, 10), DateTime.UtcNow.AddHours(-2), dead: true, worldId: 101, worldName: "银泪湖"));
        var config = new Configuration();
        using var recorder = new SonarChatRecorder(host, new Client(), new Data(), new HuntManager(), a, s, config, (_, _) => [0]);
        var message = new SeString();
        message.Payloads.Add(new TextPayload("Rank S: 测试S "));
        message.Payloads.Add(new MapLinkPayload(134, 30, 26.4f, 19.2f));
        message.Payloads.Add(new TextPayload(" <\uE05D银泪湖>\n乌尔达哈现世回廊 \uE06F 银泪湖 \uE06F \uE0BB烈士庵 [\uE0BBLifestream]"));
        host.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, message));
        var row = s.GetTrainRecords(101).Single();
        if (!row.Dead || row.Position != new System.Numerics.Vector2(10, 10) || row.SonarReceivedUtc.HasValue)
            throw new Exception("A living Sonar report must not change an existing record when S recording is off");
        s.RecordTrain = true;
        host.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, message));
        if (row.Dead || row.SonarKilledUtc.HasValue || row.Position != new System.Numerics.Vector2(26.4f, 19.2f))
            throw new Exception("Stale dead S-rank record must revive and update coordinates on fresh Sonar spawn");
    }
}

namespace Dalamud.Plugin.Services
{
    public interface IClientState { bool IsLoggedIn { get; } }
    public interface IDataManager { TestSheet<T> GetExcelSheet<T>() where T : struct; }
    public sealed class TestSheet<T> where T : struct
    {
        public T? GetRowOrDefault(uint id) => typeof(T) == typeof(Lumina.Excel.Sheets.Map)
            ? (T)(object)new Lumina.Excel.Sheets.Map(id switch { 695 => 956u, 700 => 961u, _ => 134u })
            : null;
    }
}
namespace Lumina.Excel.Sheets
{
    public struct Map(uint territory = 134) { public TestRow TerritoryType => new(territory); public uint SizeFactor => 100; }
}
namespace HuntHelper.Managers.Hunts
{
    public sealed class HuntManager
    {
        public IReadOnlyList<HuntHelper.Utilities.HuntRelaySpecies> RelaySpecies { get; } =
        [
            new("A", 1, "女王蜂", "Queen Hawk", 134, 7),
            new("S", 2, "测试S", "TestS", 134, 7),
            new("A", 3, "测试六", "Test A6", 135, 6),
            new("SS", 10615, "克尔", "Ker", 0, 6),
        ];
    }
}
