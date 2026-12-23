using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using HuntHelper;
using HuntHelper.Gui.Native;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;

internal static class STrainPreRecordAndFilterChecks
{
    public static readonly (string Name, Action Run)[] Tests =
    [
        ("Pre-recorded S points sort descending by trigger probability when no same-world stop exists", PreRecordedSortsByProbability),
        ("Pre-recorded S points follow an existing same-world stop instead of jumping by probability", PreRecordedFollowsSameWorld),
        ("Adding pre-recorded S preserves existing All-tab world order and manually placed head stops", PreRecordedPreservesExistingAllOrder),
        ("Live Sonar/Nest confirmation clears pre-recorded metadata and ForSharing drops it", LiveConfirmationAndSharing),
        ("S all-world filter matches 7S, 6S, 5S, 65S, 432S, Narrow-rift, Kirlirger and pre-recorded stops", AllFilterMatchesAndMenu),
        ("Pre-recorded Narrow-rift uses RiftMacro for coordinate send, next preview and next send", PreRecordedRiftUsesPointMacro),
        ("Triggering a queued pre-recorded S via live scan or Sonar promotes it even while recording is off", PromotePreRecordedWhenRecordingOff),
        ("Split shout template defaults cleanly and sends without requiring a selected hunt", SplitShoutMacroDefaultsAndSend),
        ("Queue shout template formats position, rounded minutes/seconds and destination world", QueueShoutMacroFormatting),
        ("Trigger paste parser extracts player ID and unique CN server match from shorthand input", TriggerPasteParsing),
    ];

    private sealed class StubHost : IChatGui, IGameGui
    {
        public static readonly StubHost Instance = new();
        public void Print(SeString _) { }
        public void OpenMapWithMapLink(MapLinkPayload _) { }
    }

    private static HuntTrainMob MakeS(
        uint worldId, string worldName, uint mobId, string name, uint territoryId, uint mapId = 1,
        bool preRecorded = false, int? prob = null, uint instance = 0) =>
        new(name, mobId, territoryId, mapId, instance, "TestZone", new Vector2(10, 10), DateTime.UtcNow,
            worldId: worldId, worldName: worldName, dataCenterName: "测试")
        {
            IsPreRecordedPoint = preRecorded,
            PointTriggerPercent = preRecorded ? prob : null,
        };

    private static TrainManager NewSManager(TemporaryDirectory dir)
    {
        var path = Path.Combine(dir.Path, "SRankTrain.json");
        return new TrainManager(StubHost.Instance, StubHost.Instance, path,
            () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0), _ => true, defaultARankMapOrder: false);
    }

    private static void PreRecordedSortsByProbability()
    {
        using var dir = new TemporaryDirectory();
        using var mgr = NewSManager(dir);

        Check(mgr.AddManualLiveMob(MakeS(101, "银泪湖", 10622, "狭缝", 960, preRecorded: true, prob: 9)) == RelayRecordResult.Added);
        Check(mgr.AddManualLiveMob(MakeS(102, "水晶塔", 8653, "阿格拉俄珀", 816, preRecorded: true, prob: 58)) == RelayRecordResult.Added);
        Check(mgr.AddManualLiveMob(MakeS(103, "红茶川", 13360, "奇里格", 1187, preRecorded: true, prob: 25)) == RelayRecordResult.Added);
        Check(mgr.AddManualLiveMob(MakeS(104, "伊修加德", 10617, "布弗鲁", 956, preRecorded: true, prob: 100)) == RelayRecordResult.Added);

        var ordered = mgr.GetAllTrainRecords();
        Check(ordered.Count == 4);
        Check(ordered.Select(m => m.WorldID).SequenceEqual([104u, 102u, 103u, 101u]));
        Check(ordered.Select(m => m.PointTriggerPercent).SequenceEqual([100, 58, 25, 9]));
    }

    private static void PreRecordedFollowsSameWorld()
    {
        using var dir = new TemporaryDirectory();
        using var mgr = NewSManager(dir);

        // Live stop in Crystal Tower (102), plus unanchored pre-recorded stops at 20% and 70%.
        Check(mgr.AddManualLiveMob(MakeS(102, "水晶塔", 13444, "伊努索奇", 1188, preRecorded: false)) == RelayRecordResult.Added);
        Check(mgr.AddManualLiveMob(MakeS(101, "银泪湖", 10622, "狭缝", 960, preRecorded: true, prob: 20)) == RelayRecordResult.Added);
        Check(mgr.AddManualLiveMob(MakeS(103, "红茶川", 13360, "奇里格", 1187, preRecorded: true, prob: 70)) == RelayRecordResult.Added);
        // Same-world pre-recorded stop in Crystal Tower (102) with low 10% must stay right after Crystal Tower's live stop.
        Check(mgr.AddManualLiveMob(MakeS(102, "水晶塔", 8653, "阿格拉俄珀", 816, preRecorded: true, prob: 10)) == RelayRecordResult.Added);
        // New unanchored pre-recorded stop at 50% must sit between 70% and 20% without displacing Crystal Tower's anchored 10%.
        Check(mgr.AddManualLiveMob(MakeS(104, "伊修加德", 10617, "布弗鲁", 956, preRecorded: true, prob: 50)) == RelayRecordResult.Added);

        var ordered = mgr.GetAllTrainRecords();
        Check(ordered.Select(m => (m.WorldID, m.MobID)).SequenceEqual([
            (102u, 13444u),
            (102u, 8653u),
            (103u, 13360u),
            (104u, 10617u),
            (101u, 10622u),
        ]));
    }

    private static void PreRecordedPreservesExistingAllOrder()
    {
        using var dir = new TemporaryDirectory();
        using var mgr = NewSManager(dir);
        // Simulate user's custom server tab order opposite to ascending WorldID (e.g. 1169 -> 1042 -> 1047 -> 1045)
        var tabOrder = new List<uint> { 1169u, 1042u, 1047u, 1045u };
        mgr.WorldTabOrder = () => tabOrder;

        Check(mgr.AddManualLiveMob(MakeS(1169, "龙巢神殿", 10622, "狭缝", 960)) == RelayRecordResult.Added);
        Check(mgr.AddManualLiveMob(MakeS(1042, "紫水栈桥", 10622, "狭缝", 960)) == RelayRecordResult.Added);
        Check(mgr.AddManualLiveMob(MakeS(1047, "旅人栈桥", 13406, "水晶化身之王", 1188)) == RelayRecordResult.Added);
        Check(mgr.AddManualLiveMob(MakeS(1045, "摩杜纳", 10617, "布弗鲁", 956)) == RelayRecordResult.Added);

        // No manual row drag has happened yet (STrainOrder is all null), so All order follows WorldTabOrder.
        Check(mgr.GetAllTrainRecords(tabOrder).Select(m => m.WorldID).SequenceEqual([1169u, 1042u, 1047u, 1045u]));

        // Adding a pre-recorded S must freeze the existing tabOrder instead of resorting by numeric WorldID!
        Check(mgr.AddManualLiveMob(MakeS(1048, "静语庄园", 10622, "狭缝", 960, preRecorded: true, prob: 45)) == RelayRecordResult.Added);
        var afterFirst = mgr.GetAllTrainRecords(tabOrder);
        Check(afterFirst.Select(m => m.WorldID).SequenceEqual([1169u, 1042u, 1047u, 1045u, 1048u]));

        // Adding a higher-prob pre-recorded S appends before the lower-prob trailing pre-recorded stop without disturbing existing live stops.
        Check(mgr.AddManualLiveMob(MakeS(1183, "银泪湖", 10622, "狭缝", 960, preRecorded: true, prob: 80)) == RelayRecordResult.Added);
        var afterSecond = mgr.GetAllTrainRecords(tabOrder);
        Check(afterSecond.Select(m => m.WorldID).SequenceEqual([1169u, 1042u, 1047u, 1045u, 1183u, 1048u]));

        // Suppose the user manually drags the 45% pre-recorded stop (1048) to the very front ahead of live stops.
        var reordered = new List<HuntTrainMob>
        {
            afterSecond.Single(m => m.WorldID == 1048u),
            afterSecond.Single(m => m.WorldID == 1169u),
            afterSecond.Single(m => m.WorldID == 1042u),
            afterSecond.Single(m => m.WorldID == 1047u),
            afterSecond.Single(m => m.WorldID == 1045u),
            afterSecond.Single(m => m.WorldID == 1183u),
        };
        Check(mgr.ReorderSAll(tabOrder, afterSecond, reordered));

        // Adding a 95% pre-recorded S must NOT jump ahead of the manually placed front stop (1048).
        Check(mgr.AddManualLiveMob(MakeS(1180, "太阳海岸", 10622, "狭缝", 960, preRecorded: true, prob: 95)) == RelayRecordResult.Added);
        var finalOrder = mgr.GetAllTrainRecords(tabOrder);
        Check(finalOrder.Select(m => m.WorldID).SequenceEqual([1048u, 1169u, 1042u, 1047u, 1045u, 1180u, 1183u]));

        // Adding a Sonar/unranked live stop (STrainOrder = null) followed by another pre-recorded S must also preserve tabOrder.
        mgr.RecordTrain = true;
        var unrankedWorld = 1179u;
        tabOrder.Add(unrankedWorld);
        var unranked = MakeS(unrankedWorld, "海猫茶屋", 13360, "奇里格", 1187);
        unranked.Source = HuntRecordSource.Sonar;
        Check(mgr.RecordRelay(unranked) == RelayRecordResult.Added);
        var unranked2 = 1043u;
        tabOrder.Add(unranked2);
        var unranked2Mob = MakeS(unranked2, "琥珀原", 13360, "奇里格", 1187);
        unranked2Mob.Source = HuntRecordSource.Sonar;
        Check(mgr.RecordRelay(unranked2Mob) == RelayRecordResult.Added);
        // Now adding another pre-recorded S must keep 1179 before 1043 (matching tabOrder, NOT numeric 1043 < 1179).
        Check(mgr.AddManualLiveMob(MakeS(1192, "水晶塔", 10622, "狭缝", 960, preRecorded: true, prob: 60)) == RelayRecordResult.Added);
        var tailIds = mgr.GetAllTrainRecords(tabOrder).Select(m => m.WorldID).ToArray();
        Check(Array.IndexOf(tailIds, 1179u) < Array.IndexOf(tailIds, 1043u));
    }

    private static void LiveConfirmationAndSharing()
    {
        var pre = MakeS(101, "银泪湖", 10622, "狭缝", 960, preRecorded: true, prob: 42);
        var info = HuntRecordInfo.Describe(pre);
        Check(info.Contains("预录点位（概率 42%）"));

        var shared = pre.ForSharing();
        Check(!shared.IsPreRecordedPoint && !shared.PointTriggerPercent.HasValue);

        var liveReport = new HuntTrainMob("狭缝", 10622, 960, 1, 0, "天外天垓", new Vector2(12, 12), DateTime.UtcNow,
            worldId: 101, worldName: "银泪湖", source: HuntRecordSource.Nest)
        {
            NestUpdatedUtc = DateTime.UtcNow,
        };
        Check(pre.RefreshReportTime(liveReport));
        Check(!pre.IsPreRecordedPoint && !pre.PointTriggerPercent.HasValue);
    }

    private static void AllFilterMatchesAndMenu()
    {
        var m7 = MakeS(101, "银泪湖", 13444, "伊努索奇", 1188, preRecorded: true, prob: 50);
        var mKirl = MakeS(102, "水晶塔", KirlirgerClient.MobId, "奇里格", KirlirgerClient.TerritoryId);
        var m6 = MakeS(103, "红茶川", 10617, "布弗鲁", 956);
        var mRift = MakeS(104, "伊修加德", NarrowRiftBucketClient.MobId, "狭缝", NarrowRiftBucketClient.TerritoryId, preRecorded: true, prob: 30);
        var m5 = MakeS(105, "太阳海岸", 8653, "阿格拉俄珀", 816);
        var m4 = MakeS(106, "海猫茶屋", 5984, "4S怪", 612);
        var m2 = MakeS(107, "紫水栈桥", 2960, "2S怪", 134);
        var all = new List<HuntTrainMob> { m7, mKirl, m6, mRift, m5, m4, m2 };

        int? VersionOf(HuntTrainMob m) => m.MobID switch
        {
            13444 or 13360 => 7,
            10617 or 10622 => 6,
            8653 => 5,
            5984 => 4,
            2960 => 2,
            _ => null,
        };

        Check(STrainAllFilterHelper.CountMatches(all, VersionOf, STrainAllFilter.All) == 7);
        Check(STrainAllFilterHelper.CountMatches(all, VersionOf, STrainAllFilter.V7S) == 2);
        Check(STrainAllFilterHelper.CountMatches(all, VersionOf, STrainAllFilter.V6S) == 2);
        Check(STrainAllFilterHelper.CountMatches(all, VersionOf, STrainAllFilter.V5S) == 1);
        Check(STrainAllFilterHelper.CountMatches(all, VersionOf, STrainAllFilter.V65S) == 3);
        Check(STrainAllFilterHelper.CountMatches(all, VersionOf, STrainAllFilter.V432S) == 2);
        Check(STrainAllFilterHelper.CountMatches(all, VersionOf, STrainAllFilter.NarrowRift) == 1);
        Check(STrainAllFilterHelper.CountMatches(all, VersionOf, STrainAllFilter.Kirlirger) == 1);
        Check(STrainAllFilterHelper.CountMatches(all, VersionOf, STrainAllFilter.PreRecorded) == 2);
        Check(STrainAllFilterHelper.ChipLabel(STrainAllFilter.PreRecorded) == "全部·预录S");
        Check(STrainAllFilterHelper.ChipLabel(STrainAllFilter.V65S) == "全部·65S");

        var tabs = STrainAllFilterHelper.AllValues
            .Select(f => new NativeTrainTab((uint)f, $"{STrainAllFilterHelper.Label(f)} ({STrainAllFilterHelper.CountMatches(all, VersionOf, f)})", f == STrainAllFilter.V65S))
            .ToArray();
        var menu = NativeTrainMenus.SAllFilter(uint.MaxValue, tabs);
        Check(menu.Count == 9);
        Check(menu.Single(c => c.Label.StartsWith("✓ ")).Label == "✓ 65S (3)");
    }

    private static void PreRecordedRiftUsesPointMacro()
    {
        var config = new Configuration();
        config.PointMacros.S = "/sh 普通S宏 【<记录服务器>】 <名字><flag>";
        var player = new PointCenterChecks.StubPlayerState(1183, "银泪湖");
        var client = new PointCenterChecks.StubClientState();
        var framework = new PointCenterChecks.StubFramework();
        var host = new PointCenterChecks.RecordingChatHost();
        long now = 0;
        using var macros = new HuntPointMacroManager(config, player, client, framework, host, () => now);
        using var dir = new TemporaryDirectory();
        using var mgr = NewSManager(dir);

        var preRift = MakeS(1180, "柔风海湾", NarrowRiftBucketClient.MobId, "狭缝", NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, preRecorded: true, prob: 60);
        var liveRift = MakeS(1181, "拉诺西亚", NarrowRiftBucketClient.MobId, "狭缝", NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, preRecorded: false);
        liveRift.NestUpdatedUtc = DateTime.UtcNow;
        var preKirl = MakeS(1182, "水晶塔", KirlirgerClient.MobId, "奇里格", KirlirgerClient.TerritoryId, KirlirgerClient.MapId, preRecorded: true, prob: 70);

        Check(HuntPointMacroManager.UsesRiftPointMacro(preRift, "S"));
        Check(!HuntPointMacroManager.UsesRiftPointMacro(liveRift, "S"));
        Check(!HuntPointMacroManager.UsesRiftPointMacro(preKirl, "S"));

        var preview = macros.PreviewNextS(preRift);
        Check(preview.Contains("请有小异亚的玩家携带小异亚前往") && preview.Contains("柔风海湾") && preview.Contains("<flag>"));
        Check(macros.PreviewNextS(liveRift).Contains("普通S宏"));
        Check(macros.PreviewNextS(preKirl).Contains("普通S宏"));

        // Blank RiftMacro falls back to default mango point macro for pre-recorded rift stops.
        config.RiftMacro = "   ";
        macros.Send(preRift, "S");
        framework.Step();
        now += 1500;
        Check(host.Sent.Count == 1 && host.Sent[0].Text.Contains("请有小异亚的玩家携带小异亚前往") && host.Sent[0].Text.Contains("柔风海湾"));

        // Leader current & next send use RiftMacro when stop is pre-recorded Narrow-rift.
        config.RiftMacro = HuntPointMacroSettings.DefaultRiftMacro;
        Check(mgr.AddManualLiveMob(liveRift) == RelayRecordResult.Added);
        Check(mgr.AddManualLiveMob(preRift) == RelayRecordResult.Added);
        var settings = new HuntTrainSettings { STrainLeaderEnabled = true };
        var leader = new STrainLeader(mgr, settings, macros);
        var view = leader.View(DateTimeOffset.UtcNow, canSend: true);
        Check(view.CurrentCoordsPreview.Contains("普通S宏"));
        Check(view.NextPreview.Contains("请有小异亚的玩家携带小异亚前往") && view.NextPreview.Contains("柔风海湾"));
        macros.SendCurrentS(leader, view.CurrentKey, leader.Current!);
        framework.Step();
        now += 1500;
        Check(host.Sent.Count == 2 && host.Sent[1].Text.Contains("普通S宏"));
        macros.SendNextS(leader, view.CurrentKey, leader.Next!);
        framework.Step();
        Check(host.Sent.Count == 3 && host.Sent[2].Text.Contains("请有小异亚的玩家携带小异亚前往") && host.Sent[2].Text.Contains("柔风海湾"));

        // Advance so preRift becomes Current; current-coords preview and send must now use RiftMacro.
        Check(leader.Advance(view.CurrentKey, DateTimeOffset.UtcNow));
        var curView = leader.View(DateTimeOffset.UtcNow, canSend: true);
        Check(curView.CurrentCoordsPreview.Contains("请有小异亚的玩家携带小异亚前往") && curView.CurrentCoordsPreview.Contains("柔风海湾"));
        now += 1500;
        macros.SendCurrentS(leader, curView.CurrentKey, leader.Current!);
        framework.Step();
        Check(host.Sent.Count == 4 && host.Sent[3].Text.Contains("请有小异亚的玩家携带小异亚前往") && host.Sent[3].Text.Contains("柔风海湾"));

        // Once confirmed live, preview switches immediately back to the normal S macro.
        preRift = leader.Current!;
        preRift.IsPreRecordedPoint = false;
        preRift.PointTriggerPercent = null;
        preRift.NestUpdatedUtc = DateTime.UtcNow;
        var liveView = leader.View(DateTimeOffset.UtcNow, canSend: true);
        Check(liveView.CurrentCoordsPreview.Contains("普通S宏"));

        // Legacy 1.0.0.90 point-center rift rows (Scan + null WorldPosition + no relay/nest/import timestamps)
        // must also be recognized as pre-recorded rift stops, while 3D live scans must not.
        var legacyPreRift = new HuntTrainMob("狭缝", NarrowRiftBucketClient.MobId, NarrowRiftBucketClient.TerritoryId,
            NarrowRiftBucketClient.MapId, 0, "天外天垓", new Vector2(17.61f, 30.31f), DateTime.UtcNow,
            worldId: 1178, worldName: "柔风海湾", worldPosition: null, source: HuntRecordSource.Scan);
        var real3dRift = new HuntTrainMob("狭缝", NarrowRiftBucketClient.MobId, NarrowRiftBucketClient.TerritoryId,
            NarrowRiftBucketClient.MapId, 0, "天外天垓", new Vector2(17.61f, 30.31f), DateTime.UtcNow,
            worldId: 1178, worldName: "柔风海湾", worldPosition: new Vector3(1, 2, 3), source: HuntRecordSource.Scan);
        Check(legacyPreRift.IsEffectivelyPreRecordedPoint);
        Check(HuntPointMacroManager.UsesRiftPointMacro(legacyPreRift, "S"));
        Check(!real3dRift.IsEffectivelyPreRecordedPoint);
        Check(!HuntPointMacroManager.UsesRiftPointMacro(real3dRift, "S"));
    }

    private sealed record TestBattleNpc(uint NameId, Vector3 Position) : Dalamud.Game.ClientState.Objects.Types.IBattleNpc
    {
        public SeString Name => new() { TextValue = "狭缝" };
    }

    private static void PromotePreRecordedWhenRecordingOff()
    {
        using var dir = new TemporaryDirectory();
        using var mgr = NewSManager(dir);
        mgr.RecordTrain = false;

        var preA = MakeS(101, "银泪湖", NarrowRiftBucketClient.MobId, "狭缝", NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, preRecorded: true, prob: 60);
        var preB = MakeS(102, "水晶塔", NarrowRiftBucketClient.MobId, "狭缝", NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, preRecorded: true, prob: 50);
        Check(mgr.AddManualLiveMob(preA) == RelayRecordResult.Added);
        Check(mgr.AddManualLiveMob(preB) == RelayRecordResult.Added);
        Check(mgr.HasPreRecordedLiving);

        // Live scan of queued preA (current world is 101) promotes it even while RecordTrain is false.
        var beforeRev = mgr.RecordsRevision;
        Check(mgr.PromoteExistingPreRecordedScan(new TestBattleNpc(NarrowRiftBucketClient.MobId, new Vector3(10, 0, 20)),
            NarrowRiftBucketClient.TerritoryId, 0, 100f));
        Check(mgr.RecordsRevision > beforeRev);
        var promotedA = mgr.GetTrainRecords(101).Single();
        Check(!promotedA.IsEffectivelyPreRecordedPoint && promotedA.WorldPosition.HasValue);

        // Unqueued world 999 must not be added when recording is off.
        var unknown = new HuntTrainMob("狭缝", NarrowRiftBucketClient.MobId, NarrowRiftBucketClient.TerritoryId,
            NarrowRiftBucketClient.MapId, 0, "天外天垓", new Vector2(15, 15), DateTime.UtcNow,
            worldId: 999, worldName: "未知服", source: HuntRecordSource.Sonar);
        Check(!mgr.PromoteExistingPreRecordedRelay(unknown));
        Check(mgr.GetTrainRecords(999).Count == 0);

        // Sonar announcement for queued preB promotes it to a live S.
        var relayB = new HuntTrainMob("狭缝", NarrowRiftBucketClient.MobId, NarrowRiftBucketClient.TerritoryId,
            NarrowRiftBucketClient.MapId, 0, "天外天垓", new Vector2(17.7f, 29.9f), DateTime.UtcNow,
            worldId: 102, worldName: "水晶塔", source: HuntRecordSource.Sonar, sonarReceivedUtc: DateTime.UtcNow);
        Check(mgr.PromoteExistingPreRecordedRelay(relayB));
        var promotedB = mgr.GetTrainRecords(102).Single();
        Check(!promotedB.IsEffectivelyPreRecordedPoint && promotedB.Source == HuntRecordSource.Sonar && promotedB.SonarReceivedUtc.HasValue);
        Check(!mgr.HasPreRecordedLiving);
    }

    private static void SplitShoutMacroDefaultsAndSend()
    {
        var config = new Configuration();
        Check(config.PointMacros.SplitShoutTemplate == HuntPointMacroSettings.DefaultSplitMacro);
        Check(HuntPointMacroSettings.DefaultSplitMacro.StartsWith("/sh 目前S正在井喷"));

        var player = new PointCenterChecks.StubPlayerState(1183, "银泪湖");
        var client = new PointCenterChecks.StubClientState();
        var framework = new PointCenterChecks.StubFramework();
        var host = new PointCenterChecks.RecordingChatHost();
        using var macros = new HuntPointMacroManager(config, player, client, framework, host, () => 0);

        macros.SendTemplate(config.PointMacros.SplitShoutTemplate, null, "S");
        framework.Step();
        Check(host.Sent.Count == 1 && host.Sent[0].Text == HuntPointMacroSettings.DefaultSplitMacro);
    }

    private static void QueueShoutMacroFormatting()
    {
        var est90 = new WorldTravelQueueEstimate(true, WorldTravelQueueLevel.Moderate, "队尾 35 · ~1m30s", "尾35 ~1m30s", "", 90, 70, 115, 0.2f, 0, 35, "红茶川");
        Check(WorldTravelQueueModel.RenderQueueShout(HuntPointMacroSettings.DefaultQueueShoutMacro, est90) == "/sh 队尾35 预计2分钟，大家请耐心等待");
        var est45 = new WorldTravelQueueEstimate(true, WorldTravelQueueLevel.Queuing, "排队 #12 · ~45s", "#12 ~45s", "", 45, 35, 60, 0.4f, 0, 12, "银泪湖");
        Check(WorldTravelQueueModel.RenderQueueShout("/sh <目标服>队尾<人数> 预计<时间>", est45) == "/sh 银泪湖队尾12 预计45秒");
        Check(WorldTravelQueueModel.RenderQueueShout("   ", est90) == "/sh 队尾35 预计2分钟，大家请耐心等待");
        var est60 = new WorldTravelQueueEstimate(true, WorldTravelQueueLevel.Moderate, "队尾 60 · ~3m", "尾60 ~3m", "", 180, 145, 225, 0.1f, 0, 60, "红茶川");
        Check(WorldTravelQueueModel.RenderQueueShout(HuntPointMacroSettings.DefaultQueueShoutMacro, est60) == "/sh 队尾50以上 预计3分钟，大家请耐心等待");
        var est50 = new WorldTravelQueueEstimate(true, WorldTravelQueueLevel.Moderate, "队尾 50 · ~2m30s", "尾50 ~2m30s", "", 150, 120, 190, 0.1f, 0, 50, "红茶川");
        Check(WorldTravelQueueModel.RenderQueueShout(HuntPointMacroSettings.DefaultQueueShoutMacro, est50) == "/sh 队尾50 预计3分钟，大家请耐心等待");
    }

    private static void TriggerPasteParsing()
    {
        var catalog = HuntFinderWorldCatalog.ForTriggerThanks([
            new HuntTrainWorld(1167, "沃仙曦染", "陆行鸟", 0),
            new HuntTrainWorld(1201, "红茶川", "豆豆柴", 0),
            new HuntTrainWorld(1183, "银泪湖", "豆豆柴", 0),
            new HuntTrainWorld(1076, "白金幻象", "莫古力", 0),
            new HuntTrainWorld(1172, "白银乡", "莫古力", 0),
            new HuntTrainWorld(1171, "梦羽宝境", "莫古力", 0),
        ], chineseRegion: true);

        Check(HuntTriggerThanks.TryParseNameAndWorld("欢年眷 沃仙", catalog, out var name, out var wid, out var wname) &&
              name == "欢年眷" && wid == 1167 && wname == "沃仙曦染");
        Check(HuntTriggerThanks.TryParseNameAndWorld("欢年眷　红茶", catalog, out name, out wid, out wname) &&
              name == "欢年眷" && wid == 1201 && wname == "红茶川");
        Check(HuntTriggerThanks.TryParseNameAndWorld("欢年眷@白金", catalog, out name, out wid, out wname) &&
              name == "欢年眷" && wid == 1076 && wname == "白金幻象");
        Check(HuntTriggerThanks.TryParseNameAndWorld("欢年眷@沃仙曦染", catalog, out name, out wid, out wname) &&
              name == "欢年眷" && wid == 1167 && wname == "沃仙曦染");
        // Reversed "Server ID" order.
        Check(HuntTriggerThanks.TryParseNameAndWorld("梦羽 传承录", catalog, out name, out wid, out wname) &&
              name == "传承录" && wid == 1171 && wname == "梦羽宝境");
        Check(HuntTriggerThanks.TryParseNameAndWorld("梦羽宝境　传承录", catalog, out name, out wid, out wname) &&
              name == "传承录" && wid == 1171 && wname == "梦羽宝境");
        Check(HuntTriggerThanks.TryParseNameAndWorld("沃仙@欢年眷", catalog, out name, out wid, out wname) &&
              name == "欢年眷" && wid == 1167 && wname == "沃仙曦染");
        // Plain names or ambiguous single-character suffixes must not be split.
        Check(!HuntTriggerThanks.TryParseNameAndWorld("欢年眷", catalog, out _, out _, out _));
        Check(!HuntTriggerThanks.TryParseNameAndWorld("欢年眷 白", catalog, out _, out _, out _));
        Check(!HuntTriggerThanks.TryParseNameAndWorld("Foo Bar", catalog, out _, out _, out _));
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("STrainPreRecordAndFilterChecks assertion failed.");
    }
}
