using Dalamud.Plugin.Services;
using HuntHelper;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;

internal static class MacroQueueChecks
{
    public static readonly (string Name, Action Run)[] Tests =
    [
        ("Actual S macro manager submits shout input and the foreign record flag through the native boundary", Shout),
        ("Saved shout formats preserve timed modes, world-bound names and exact chat text", CustomShouts),
        ("Trigger thanks uses the public 28-world roster in bird, moogle, dog, cat order", ThanksCatalog),
        ("Trigger thanks sends its preview to game chat without a record or flag", ThanksSubmission),
        ("Trigger thanks rejects invalid sender data or non-chat templates before submission", ThanksValidation),
        ("Bound thanks rejects stale clicks and can send again once the queue drains", BoundThanks),
        ("A coordinate submission uses its independent saved template", ARank),
        ("Queued lines retain their record and template snapshots with paced submission", Snapshots),
        ("rift eligibility is checked before queueing and again after a macro wait", RiftEligibility),
        ("rift point shouts use the clicked local or foreign world's name, game glyph and coordinates", RiftRowShouts),
        ("Missing rift macros use the current default and saved text stays exact across upgrades", RiftMacroMigration),
        ("An unavailable map flag cancels outgoing chat rather than emitting a local substitute", FailedFlag),
        ("Plain custom reminders send with no selected record while variable macros refuse", Plain),
        ("Busy repeated clicks do not create a second outgoing batch", Busy),
        ("Logout world transfer cancellation and disposal discard remaining messages", Cancellation),
        ("Only explicitly selected echo channels are reported as local output", Echo),
        ("native inline wait markers execute locally after submitting the current chat line", InlineWait),
        ("one second macro waits retain the existing minimum chat submission interval", WaitMinimumInterval),
        ("standalone and consecutive waits accumulate seconds without being sent or adding chat intervals", StandaloneWait),
        ("a wait embedded inside chat text delays after the complete marker-free line", EmbeddedWait),
        ("native positive integer waits clamp values above sixty without overflow", NativeWaitLimits),
        ("invalid waits anywhere reject the whole macro before any line can be submitted", InvalidWaits),
        ("wait lines retain the fifteen-line cap and marker-free chat retains its UTF8 limit", WaitValidationLimits),
        ("delayed coordinate lines keep the clicked record and flag snapshot", WaitSnapshots),
        ("logout world changes cancellation and disposal abort a waiting macro immediately", WaitCancellation),
        ("a trailing or wait-only macro remains busy until its local delay completes", TrailingWait),
        ("record values and direct submissions cannot inject wait markers into outgoing chat", WaitInjection),
        ("Cross-world S templates bind the actual selected world even when local and keep its flag for both channels", STrainWorldSnapshot),
        ("S train templates retain native glyphs and placeholders on paced shout and yell submission", STrainNativeChannels),
        ("native action target mount marker countdown and hotbar commands reach the game parser unchanged", NativeCommands),
        ("game player target position and sound placeholders remain native without a hunt record", NativeTokens),
        ("slash waits run locally and preserve mixed native command order", SlashWait),
        ("invalid slash waits and macro-only context commands reject the whole batch", NativeValidation),
        ("native commands advance on separate frames without imposing a chat delay", NativePacing),
    ];
    private static void BoundThanks()
    {
        using var f = new Fixture();
        var bound = true;
        const string text = "/sh 感谢本S的触发【银河@水晶塔】";
        void Queue() => f.Sender.SendTemplate(text, null, "S", () => bound);
        Queue();
        bound = false;
        f.Framework.Tick();
        Check(!f.Sender.Busy && f.Host.Submitted.Count == 0);
        bound = true;
        Queue();
        f.Sender.Cancel();
        f.Framework.Tick();
        Check(f.Host.Submitted.Count == 0);
        Queue();
        f.Framework.Tick();
        f.Now += 1500;
        Queue();
        f.Framework.Tick();
        Check(f.Host.Submitted.Count == 2 && f.Host.Submitted.All(m => m.Text == text));
    }

    private static void RiftEligibility()
    {
        using var f = new Fixture();
        bool open = false;
        f.Sender.SendTemplate("/sh <flag>", Mob(), "S", () => open);
        Check(!f.Sender.Busy && f.Host.Submitted.Count == 0);
        open = true;
        f.Sender.SendTemplate("/sh <flag><wait.2>\n/y <flag>", Mob(), "S", () => open);
        f.Framework.Tick();
        Check(f.Host.Submitted.Count == 1 && f.Sender.Busy);
        open = false;
        f.Now = 2000;
        f.Framework.Tick();
        Check(f.Host.Submitted.Count == 1 && !f.Sender.Busy && f.Sender.Status.Contains("触发期"));
    }

    private static void RiftRowShouts()
    {
        using var f = new Fixture();
        var now = DateTimeOffset.UtcNow;
        var cycle = now.AddHours(-100).ToUnixTimeMilliseconds();
        var local = new HuntRiftStop(1183, "银泪湖", 0, 14.25f, 24.5f, now, cycle);
        var remote = new HuntRiftStop(1192, "水晶塔", 2, 30.5f, 15.75f, now, cycle);
        var store = new HuntRiftStore([], () => {}, () => now);
        foreach (var stop in new[] { local, remote })
        {
            var timer = new BearRiftWindow(stop.WorldName, stop.Instance, cycle, false, now);
            store.ApplyVerification(stop.WorldId, stop.WorldName, stop.Instance, timer, [stop]);
        }
        Check(!store.Contains(local) && store.TryAdd(remote));
        f.Player.CurrentWorld = new(local.WorldId, null);
        f.Host.Flag = new(134, 30, 8, 9);
        f.Sender.SendRiftPoint(store, remote, requireSaved: true);
        f.Framework.Tick();
        f.Sender.SendRiftPoint(store, local, requireSaved: false);
        f.Framework.Tick();
        Check(f.Host.Submitted.Count == 2);
        Check(f.Host.Submitted[0] == ("/sh 请有小异亚的玩家携带小异亚前往\uE0DA水晶塔<flag>触发", new HuntPointChatFlag(960, 699, 30.5f, 15.75f)));
        Check(f.Host.Submitted[1] == ("/sh 请有小异亚的玩家携带小异亚前往\uE0DA银泪湖<flag>触发", new HuntPointChatFlag(960, 699, 14.25f, 24.5f)));
        Check(f.Host.Flag == new HuntPointChatFlag(134, 30, 8, 9) && !store.Contains(local));

        f.Sender.SendRiftPoint(store, remote, requireSaved: true);
        Check(store.Remove(remote) && store.IsEligible(remote));
        f.Framework.Tick();
        Check(!f.Sender.Busy && f.Host.Submitted.Count == 2);
        f.Sender.SendRiftPoint(store, local, requireSaved: false);
        store.Invalidate(local.WorldId, local.WorldName, local.Instance);
        f.Framework.Tick();
        Check(!f.Sender.Busy && f.Host.Submitted.Count == 2);
    }

    private static void RiftMacroMigration()
    {
        const string old = "/sh 下一站【<记录服务器>】<名字>踩点 <flag><分线>，请带上小异亚。";
        const string expected = "/sh 请有小异亚的玩家携带小异亚前往\uE0DA<记录服务器><flag>触发";
        const string personal = "/p 下一站【<记录服务器>】<flag><分线>，跟队。";
        Check(new Configuration().RiftMacro == expected);
        var missing = Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>("{}")!;
        Check(missing.UpgradeRiftMacroDefault() && missing.RiftMacro == expected);
        foreach (var text in new[] { old, expected, personal, "", " \t ", personal + "\r\n/y \uE0DA<flag>" })
        foreach (var migrated in new[] { false, true })
        {
            var config = new Configuration { RiftMacro = text, RiftMacroDefaultMigrated = migrated };
            Check(config.UpgradeRiftMacroDefault() == !migrated && config.RiftMacro == text);
            var json = Newtonsoft.Json.JsonConvert.SerializeObject(config);
            var reopened = Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>(json)!;
            Check(!reopened.UpgradeRiftMacroDefault() && reopened.RiftMacro == text);
        }
    }

    private static void STrainNativeChannels()
    {
        foreach (var template in HuntSTrainTemplates.All.Where(t => !t.CopyOnly))
        {
            using var f = new Fixture();
            bool needsFlag = template.Text.Contains("<flag>", StringComparison.Ordinal);
            f.Sender.SendTemplate(template.Text, needsFlag ? Mob() : null, "S");
            f.Framework.Tick();
            f.Now = 1199; f.Framework.Tick();
            Check(f.Host.Submitted.Count == 1 && f.Sender.Busy);
            f.Now = 1200; f.Framework.Tick();

            var expected = template.Text.Replace("<记录服务器>", "水晶塔", StringComparison.Ordinal).Split('\n');
            Check(f.Host.Submitted.Select(s => s.Text).SequenceEqual(expected) && !f.Sender.Busy);
            Check(expected[0].StartsWith("/sh ") && expected[1].StartsWith("/y "));
            Check(f.Host.Submitted.All(s => needsFlag
                ? s.Flag is { TerritoryId: 134, MapId: 30, X: 18, Z: 12 } : s.Flag == null));
        }
    }

    private static void STrainWorldSnapshot()
    {
        using var f = new Fixture();
        var template = MacroLibraryChecks.LegacyNextWorld;
        var record = Mob();
        f.Player.CurrentWorld = new(record.WorldID, null);
        Check(template.TryRenderNativeText(record, f.Player.CurrentWorld.RowId, out var first));
        f.Sender.SendTemplate(template.Text, record, "S");
        record = record.WithWorld(new(103, "伊修加德", "", 0));
        record.Position = new(26, 31);
        f.Framework.Tick();
        f.Now = 1200; f.Framework.Tick();
        Check(f.Host.Submitted.Select(s => s.Text).SequenceEqual(first.Split('\n')));
        Check(f.Host.Submitted.All(s => s.Text.Contains("【水晶塔】") && s.Flag is { X: 18, Z: 12 }));
        f.Sender.SendTemplate(template.Text, record, "S");
        f.Framework.Tick();
        f.Now = 2400; f.Framework.Tick();
        Check(template.TryRenderNativeText(record, f.Player.CurrentWorld.RowId, out var second));
        Check(f.Host.Submitted.Skip(2).Select(s => s.Text).SequenceEqual(second.Split('\n')));
        Check(f.Host.Submitted.Skip(2).All(s => s.Text.Contains("【伊修加德】") && s.Flag is { X: 26, Z: 31 }));
    }

    private static void NativeCommands()
    {
        foreach (var command in new[] { "/ac \"冲刺\" <me>", "/target <t>", "/mount \"陆行鸟\"", "/mk attack1 <t>", "/countdown 10", "/readycheck", "/hotbar display 1 on", "/gearset change 1" })
        {
            using var f = new Fixture(); f.Sender.SendTemplate(command, null, "A"); f.Framework.Tick();
            Check(f.Host.Submitted.Single().Text == command && !f.Sender.Busy && f.Sender.Status.Contains("游戏命令"));
        }
    }
    private static void NativeTokens()
    {
        using var f = new Fixture();
        const string text = "/p <me> <t> <tt> <f> <1> <hp> <pos> <where> <se.1>";
        f.Sender.SendTemplate(text, null, "A"); f.Framework.Tick();
        Check(f.Host.Submitted.Single().Text == text && f.Host.Submitted.Single().Flag == null);
        Check(f.Sender.Status.Contains("频道"));
    }
    private static void SlashWait()
    {
        using var f = new Fixture();
        f.Sender.SendTemplate("/ac 冲刺 <me>\r/wait 2\r/readycheck", null, "A"); f.Framework.Tick();
        Check(f.Host.Submitted.Single().Text == "/ac 冲刺 <me>" && f.Sender.Busy);
        f.Now = 1999; f.Framework.Tick(); Check(f.Host.Submitted.Count == 1);
        f.Now = 2000; f.Framework.Tick(); Check(f.Host.Submitted.Last().Text == "/readycheck" && !f.Sender.Busy);
        f.Sender.SendTemplate("/wait 99999999999999999999\n/echo done", null, "A"); f.Framework.Tick();
        f.Now = 61999; f.Framework.Tick(); Check(f.Host.Submitted.Count == 2);
        f.Now = 62000; f.Framework.Tick(); Check(f.Host.Submitted.Last().Text == "/echo done");
    }
    private static void NativeValidation()
    {
        foreach (var line in new[] { "/wait", "/wait 0", "/wait -1", "/wait 1.5", "/wait 2 extra", "/wait 2 <wait.1>", "/micon 冲刺", "/merror off", "/mlock", "/macrocancel" })
        {
            using var f = new Fixture(); f.Sender.SendTemplate("/echo first\n" + line, null, "A"); f.Framework.Tick();
            Check(!f.Sender.Busy && f.Host.Submitted.Count == 0 && f.Sender.Status.Contains("未发送"));
        }
    }
    private static void NativePacing()
    {
        using var f = new Fixture();
        f.Sender.SendTemplate("/target <t>\n/ac 冲刺 <me>\n/p 完成", null, "A");
        f.Framework.Tick(); Check(f.Host.Submitted.Count == 1 && f.Sender.Busy);
        f.Framework.Tick(); Check(f.Host.Submitted.Count == 2 && f.Sender.Busy);
        f.Framework.Tick(); Check(f.Host.Submitted.Count == 3 && !f.Sender.Busy);
    }
    internal sealed class Framework : IFramework
    { public event Action<IFramework>? Update; public void Tick() => Update?.Invoke(this); }
    internal sealed class Client : IClientState { public bool IsLoggedIn { get; set; } = true; }
    internal sealed class Player : IPlayerState
    { public bool IsLoaded { get; set; } = true; public TestWorldReference CurrentWorld { get; set; } = new(101, null); }
    internal sealed class Host : IHuntPointChatHost
    {
        public readonly List<(string Text, HuntPointChatFlag? Flag)> Submitted = new();
        public HuntPointChatFlag? Flag; public bool FailFlag;
        public IDisposable UseFlag(HuntPointChatFlag flag)
        { if (FailFlag) throw new InvalidOperationException("No native map agent"); var previous = Flag; Flag = flag; return new Restore(() => Flag = previous); }
        public void SendText(string text) => Submitted.Add((text, Flag));
        private sealed class Restore(Action restore) : IDisposable { public void Dispose() => restore(); }
    }
    internal sealed class Fixture : IDisposable
    {
        public readonly Configuration Config = new(); public readonly Framework Framework = new();
        public readonly Client Client = new(); public readonly Player Player = new(); public readonly Host Host = new();
        public long Now; public readonly HuntPointMacroManager Sender;
        public Fixture() => Sender = new(Config, Player, Client, Framework, Host, () => Now);
        public void Dispose() => Sender.Dispose();
    }
    private static HuntTrainMob Mob() => new("测试S怪", 1, 134, 30, 2, "地图", new(18, 12), DateTime.UtcNow, worldId: 102, worldName: "水晶塔");
    private static void Check(bool ok) { if (!ok) throw new Exception("Macro native submission assertion failed"); }
    private static void Shout()
    {
        using var f = new Fixture(); f.Sender.Send(Mob(), "S"); Check(f.Host.Submitted.Count == 0); f.Framework.Tick();
        var sent = f.Host.Submitted.Single();
        Check(sent.Text == "/sh 无下一站【水晶塔】测试S怪<flag>，请等待触发倒计时/定，不要抢开！" &&
            sent.Flag is { TerritoryId: 134, MapId: 30, X: 18, Z: 12 });
        Check(f.Host.Flag == null && !f.Sender.Busy && !f.Sender.Status.Contains("本地回显"));
    }

    private static void ThanksCatalog()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "CnWorldCatalog.json");
        var sheet = System.Text.Json.JsonSerializer.Deserialize<List<HuntWorldCatalogEntry>>(File.ReadAllText(file))!;
        var worlds = HuntWorldCatalog.Select(sheet, 1183, true);
        var catalog = HuntFinderWorldCatalog.ForTriggerThanks(worlds, true);
        Check(catalog.DataCenters.SequenceEqual(["陆行鸟", "猫小胖", "莫古力", "豆豆柴"]));
        Check(catalog.DataCenters.Select(dc => catalog.VisibleWorlds(dc).Count).SequenceEqual([8, 7, 8, 5]));
        Check(catalog.Worlds.Count == 28 && catalog.Worlds.All(w => ReferenceEquals(worlds.Single(s => s.WorldID == w.WorldID), w)));
        Check(HuntFinderWorldCatalog.ForTriggerThanks(worlds, false).Worlds.Count == 0);
        Check(HuntFinderWorldCatalog.ForNarrowRift(worlds, true).DataCenters.SequenceEqual(["陆行鸟", "猫小胖", "莫古力", "豆豆柴"]));
    }

    private static void CustomShouts()
    {
        var settings = new HuntPointMacroSettings
        {
            CurrentCallTemplate = "/sh 当前 <t> <pos> <targethpp>",
            TriggerThanksTemplate = "/sh 感谢【<名单>】",
            JointThanksTemplate = "/sh 携手触发【<名单>】",
            ReportTemplates = new()
            {
                ["unset"] = "/sh 未定 <t>",
                ["et"] = "/sh 【<时间>】",
                ["lt"] = "/sh LT <时间>",
                ["countdown"] = "/sh LT <时间> 读秒",
            },
        };
        settings = Newtonsoft.Json.JsonConvert.DeserializeObject<HuntPointMacroSettings>(
            Newtonsoft.Json.JsonConvert.SerializeObject(settings))!;
        Check(HuntSTrainTemplates.RenderReport(settings, null) == "/sh 未定 <t>");
        Check(HuntSTrainTemplates.RenderReport(settings, "00:09") == "/sh 【00:09】");
        Check(HuntSTrainTemplates.RenderReport(settings, "12:35", true) == "/sh LT 12:35");
        Check(HuntSTrainTemplates.RenderReport(settings, "23:58", true, true) == "/sh LT 23:58 读秒");
        var catalog = HuntFinderWorldCatalog.ForTriggerThanks([new(101, "银泪湖", "", 0), new(102, "水晶塔", "", 0)], true);
        HuntTrigger[] players = [new("甲", 101, "银泪湖"), new("乙", 102, "水晶塔")];
        foreach (var (template, expected) in new[]
        {
            (settings.TriggerThanksTemplate, "/sh 感谢【甲@银泪湖、乙@水晶塔】"),
            (settings.JointThanksTemplate, "/sh 携手触发【甲@银泪湖、乙@水晶塔】"),
            ("/y 谢谢 <id>（<服务器>）", "/y 谢谢 甲（银泪湖）、乙（水晶塔）"),
        })
        {
            Check(HuntTriggerThanks.TryRenderStandard(template, players, catalog, out var text, out _) && text == expected);
            using var chat = new Fixture();
            chat.Sender.SendTemplate(text, null, "S");
            chat.Framework.Tick();
            Check(chat.Host.Submitted.Single().Text == expected);
        }
    }

    private static void ThanksSubmission()
    {
        var catalog = HuntFinderWorldCatalog.ForTriggerThanks([new(101, "银泪湖", "", 0), new(202, "水晶塔", "", 0)], true);
        foreach (var sample in new[]
                 {
                     (Template: new HuntPointMacroSettings().TriggerThanksTemplate, Id: " 测试·触发者 ", World: 101u, Expected: "/sh 感谢本S的触发【测试·触发者@银泪湖】"),
                     (Template: HuntTriggerThanks.DefaultTemplate, Id: "O'Neil Mei-Lin", World: 202u, Expected: "/sh 感谢本S的触发【O'Neil Mei-Lin@水晶塔】"),
                     (Template: "/y 谢谢 <id>（<服务器>）", Id: "青空", World: 202u, Expected: "/y 谢谢 青空（水晶塔）")
                 })
        {
            Check(HuntTriggerThanks.TryRender(sample.Template, sample.Id, catalog, sample.World, out var command, out _));
            Check(command == sample.Expected);
            using var f = new Fixture();
            f.Sender.SendTemplate(command, null, "S");
            f.Framework.Tick();
            var submitted = f.Host.Submitted.Single();
            Check(submitted.Text == command && submitted.Flag == null && !f.Sender.Busy);
        }
    }

    private static void ThanksValidation()
    {
        var catalog = HuntFinderWorldCatalog.ForTriggerThanks([new(101, "银泪湖", "", 0)], true);
        foreach (var name in new[] { "", "   ", "A\r\n/sh extra", "A@银泪湖", "<wait.2>", "A\u2028B", "\u0002x", new string('狩', 200) })
            Check(!HuntTriggerThanks.TryRender(HuntTriggerThanks.DefaultTemplate, name, catalog, 101, out var command, out var error)
                && command.Length == 0 && error.Length > 0);
        Check(!HuntTriggerThanks.TryRender(HuntTriggerThanks.DefaultTemplate, "Name", catalog, 999, out _, out _));
        foreach (var bad in new[] { "/sh <服务器>", "/sh <ID>", "/target <ID>@<服务器>", "/sh <ID>@<服务器>\n/echo extra",
                     "/sh <ID>@<服务器><wait.1>", "/p <ID>@<服务器><flag>" })
            Check(!HuntTriggerThanks.TryValidateTemplate(bad, out _));
        const string custom = "/sh 谢谢 <ID>@<服务器>";
        Check(HuntTriggerThanks.TryValidateTemplate(custom, out _));
        var settings = Newtonsoft.Json.JsonConvert.DeserializeObject<HuntPointMacroSettings>("{}")!;
        Check(settings.TriggerThanksTemplate == HuntTriggerThanks.DefaultTemplate);
        settings.TriggerThanksTemplate = custom;
        var copy = Newtonsoft.Json.JsonConvert.DeserializeObject<HuntPointMacroSettings>(Newtonsoft.Json.JsonConvert.SerializeObject(settings));
        Check(copy?.TriggerThanksTemplate == custom);
    }
    private static void ARank()
    {
        using var f = new Fixture(); f.Config.PointMacros.A = "/sh A <name><flag>"; f.Sender.Send(Mob(), "A"); f.Framework.Tick();
        Check(f.Host.Submitted.Single().Text == "/sh A 测试S怪<flag>");
    }
    private static void Snapshots()
    {
        using var f = new Fixture(); var mob = Mob(); f.Config.PointMacros.S = "/sh <name><flag>\n/sh <sever><flag>";
        f.Sender.Send(mob, "S"); mob.Name = "changed"; mob.Position = new(99, 99); f.Config.PointMacros.S = "/echo changed";
        f.Framework.Tick(); f.Now = 1199; f.Framework.Tick(); Check(f.Host.Submitted.Count == 1 && f.Sender.Busy);
        f.Now = 1200; f.Framework.Tick(); Check(f.Host.Submitted.Count == 2 && !f.Sender.Busy);
        Check(f.Host.Submitted[0].Text == "/sh 测试S怪<flag>" && f.Host.Submitted[1].Text == "/sh 水晶塔<flag>" && f.Host.Submitted.All(s => s.Flag?.X == 18));
    }
    private static void FailedFlag()
    {
        using var f = new Fixture(); f.Host.FailFlag = true; f.Sender.Send(Mob(), "A"); f.Framework.Tick();
        Check(f.Host.Submitted.Count == 0 && !f.Sender.Busy && f.Sender.Status.Contains("发送失败"));
    }
    private static void Plain()
    {
        using var f = new Fixture(); f.Sender.SendTemplate("/sh 请等待倒计时", null, "A"); f.Framework.Tick();
        Check(f.Host.Submitted.Single().Text == "/sh 请等待倒计时" && f.Host.Submitted.Single().Flag == null);
        f.Sender.SendTemplate("/sh <flag>", null, "A"); Check(!f.Sender.Busy && f.Sender.Status.Contains("选中怪物"));
    }
    private static void Busy()
    { using var f = new Fixture(); f.Sender.Send(Mob(), "A"); f.Sender.Send(Mob(), "S"); f.Framework.Tick(); Check(f.Host.Submitted.Count == 1); }
    private static void Cancellation()
    {
        foreach (var action in new[] { "logout", "world", "cancel", "dispose" })
        {
            using var f = new Fixture(); f.Sender.SendTemplate("/sh first\n/sh second", null, "A"); f.Framework.Tick();
            if (action == "logout") f.Client.IsLoggedIn = false;
            else if (action == "world") f.Player.CurrentWorld = new(102, null);
            else if (action == "cancel") f.Sender.Cancel(); else f.Sender.Dispose();
            f.Now = 5000; f.Framework.Tick(); Check(f.Host.Submitted.Count == 1 && !f.Sender.Busy);
        }
    }
    private static void Echo()
    {
        using var f = new Fixture(); f.Sender.SendTemplate("/echo preview", null, "A"); f.Framework.Tick();
        Check(f.Sender.Status.Contains("仅自己可见") && f.Host.Submitted.Single().Text == "/echo preview");
    }

    private static void InlineWait()
    {
        using var f = new Fixture();
        f.Sender.SendTemplate("/sh first <wait.2>\n/sh second", null, "A");
        f.Framework.Tick();
        Check(f.Host.Submitted.Single().Text == "/sh first" && f.Sender.Busy && f.Sender.Status.Contains("等待"));
        f.Now = 1999; f.Framework.Tick(); Check(f.Host.Submitted.Count == 1);
        f.Now = 2000; f.Framework.Tick();
        Check(f.Host.Submitted.Select(s => s.Text).SequenceEqual(new[] { "/sh first", "/sh second" }) && !f.Sender.Busy);
    }

    private static void WaitMinimumInterval()
    {
        using var f = new Fixture();
        f.Sender.SendTemplate("/sh first<wait.1>\n/sh second", null, "A"); f.Framework.Tick();
        f.Now = 1000; f.Framework.Tick(); Check(f.Host.Submitted.Count == 1 && f.Sender.Busy);
        f.Now = 1199; f.Framework.Tick(); Check(f.Host.Submitted.Count == 1);
        f.Now = 1200; f.Framework.Tick(); Check(f.Host.Submitted.Count == 2 && !f.Sender.Busy);
    }

    private static void StandaloneWait()
    {
        using (var f = new Fixture())
        {
            f.Sender.SendTemplate("<wait.1>\r\n\r\n<wait.2>\n/sh ready", null, "A"); f.Framework.Tick();
            Check(f.Host.Submitted.Count == 0 && f.Sender.Busy);
            f.Now = 999; f.Framework.Tick(); Check(f.Host.Submitted.Count == 0);
            f.Now = 1000; f.Framework.Tick(); Check(f.Host.Submitted.Count == 0 && f.Sender.Busy);
            f.Now = 2999; f.Framework.Tick(); Check(f.Host.Submitted.Count == 0);
            f.Now = 3000; f.Framework.Tick(); Check(f.Host.Submitted.Single().Text == "/sh ready" && !f.Sender.Busy);
        }
        using (var f = new Fixture())
        {
            f.Sender.SendTemplate("/sh first\n<wait.2>\n/sh second", null, "A"); f.Framework.Tick();
            f.Now = 1999; f.Framework.Tick(); Check(f.Host.Submitted.Count == 1);
            f.Now = 2000; f.Framework.Tick(); Check(f.Host.Submitted.Count == 2);
        }
    }

    private static void EmbeddedWait()
    {
        using var f = new Fixture();
        f.Sender.SendTemplate("/sh 开始<wait.2>结束\n/sh next", null, "A"); f.Framework.Tick();
        Check(f.Host.Submitted.Single().Text == "/sh 开始结束");
        f.Now = 1999; f.Framework.Tick(); Check(f.Host.Submitted.Count == 1);
        f.Now = 2000; f.Framework.Tick(); Check(f.Host.Submitted.Count == 2);
    }

    private static void NativeWaitLimits()
    {
        foreach (var (marker, seconds) in new[] { ("<wait.60>", 60), ("<wait.61>", 60),
            ("<wait.999999999999999999999999>", 60), ("<WAIT.2>", 2), ("<wait.0001>", 1) })
        {
            using var f = new Fixture();
            f.Sender.SendTemplate(marker + "\n/sh ready", null, "A"); f.Framework.Tick();
            Check(f.Sender.Busy && f.Host.Submitted.Count == 0);
            f.Now = seconds * 1000L - 1; f.Framework.Tick(); Check(f.Host.Submitted.Count == 0);
            f.Now++; f.Framework.Tick(); Check(f.Host.Submitted.Single().Text == "/sh ready" && !f.Sender.Busy);
        }
    }

    private static void InvalidWaits()
    {
        foreach (var invalid in new[] { "<wait.0>", "<wait.000>", "<wait.-1>", "<wait.1.5>", "<wait.x>",
            "<wait>", "<wait.>", "<wait.1", "<wait .1>", "<wait.1><wait.2>", "/sh <wait.1>" })
        {
            using var f = new Fixture();
            f.Sender.SendTemplate("/sh must not send\n" + invalid, null, "A");
            Check(!f.Sender.Busy && f.Sender.Status.Contains("未发送"));
            f.Now = 100000; f.Framework.Tick(); Check(f.Host.Submitted.Count == 0);
        }
    }

    private static void WaitValidationLimits()
    {
        using var f = new Fixture();
        f.Sender.SendTemplate(string.Join('\n', Enumerable.Repeat("<wait.1>", 16)), null, "A");
        Check(!f.Sender.Busy && f.Sender.Status.Contains("15"));
        f.Sender.SendTemplate(string.Join('\n', Enumerable.Repeat("<wait.1>", 15)), null, "A");
        Check(f.Sender.Busy); f.Sender.Cancel();
        f.Sender.SendTemplate("/sh first<wait.1>\n/sh " + new string('中', 170), null, "A");
        f.Framework.Tick(); Check(!f.Sender.Busy && f.Host.Submitted.Count == 0 && f.Sender.Status.Contains("500"));
        f.Sender.SendTemplate("/sh " + new string('a', 496) + "<wait.1>", null, "A");
        f.Framework.Tick(); Check(f.Host.Submitted.Single().Text.Length == 500 && f.Sender.Busy);
    }

    private static void WaitSnapshots()
    {
        using var f = new Fixture(); var mob = Mob();
        f.Sender.SendTemplate("/sh <name><flag><wait.2>\n/sh <sever><flag>", mob, "S");
        f.Framework.Tick(); mob.Name = "changed"; mob.Position = new(99, 99);
        f.Config.PointMacros.S = "/echo changed";
        f.Now = 2000; f.Framework.Tick();
        Check(f.Host.Submitted.Select(s => s.Text).SequenceEqual(new[] { "/sh 测试S怪<flag>", "/sh 水晶塔<flag>" }));
        Check(f.Host.Submitted.All(s => s.Flag is { TerritoryId: 134, MapId: 30, X: 18, Z: 12 }) && f.Host.Flag == null);
    }

    private static void WaitCancellation()
    {
        foreach (var action in new[] { "logout", "world", "loading", "cancel", "dispose" })
        {
            using var f = new Fixture();
            f.Sender.SendTemplate("/sh first<wait.5>\n/sh second", null, "A"); f.Framework.Tick(); f.Now = 100;
            if (action == "logout") f.Client.IsLoggedIn = false;
            else if (action == "world") f.Player.CurrentWorld = new(102, null);
            else if (action == "loading") f.Player.IsLoaded = false;
            else if (action == "cancel") f.Sender.Cancel(); else f.Sender.Dispose();
            f.Framework.Tick(); Check(!f.Sender.Busy);
            f.Now = 100000; f.Framework.Tick(); Check(f.Host.Submitted.Count == 1);
        }
    }

    private static void TrailingWait()
    {
        using (var f = new Fixture())
        {
            f.Sender.SendTemplate("/sh first<wait.2>", null, "A"); f.Framework.Tick();
            Check(f.Sender.Busy && f.Host.Submitted.Count == 1);
            f.Sender.SendTemplate("/sh must not append", null, "A");
            f.Now = 1999; f.Framework.Tick(); Check(f.Sender.Busy && f.Host.Submitted.Count == 1);
            f.Now = 2000; f.Framework.Tick(); Check(!f.Sender.Busy && f.Host.Submitted.Count == 1);
        }
        using (var f = new Fixture())
        {
            f.Sender.SendTemplate("<wait.1>", null, "A"); f.Framework.Tick();
            Check(f.Sender.Busy && f.Host.Submitted.Count == 0);
            f.Now = 1000; f.Framework.Tick(); Check(!f.Sender.Busy && f.Host.Submitted.Count == 0 && f.Sender.Status.Contains("等待已完成"));
        }
    }

    private static void WaitInjection()
    {
        foreach (var (name, template) in new[] { ("<wait.2>", "/sh <name>"), ("<wa", "/sh <name>it.2>") })
        {
            using var f = new Fixture(); var mob = Mob(); mob.Name = name;
            f.Sender.SendTemplate(template, mob, "S"); f.Framework.Tick();
            Check(!f.Sender.Busy && f.Host.Submitted.Count == 0 && f.Sender.Status.Contains("等待标记"));
        }
        var host = new Host(); var rejected = false;
        try { HuntPointChatDelivery.Send(new("/sh unsafe<wait.2>", false, "/sh", false), default, host); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected && host.Submitted.Count == 0);
    }
}

namespace Dalamud.Plugin.Services
{
    public interface IFramework { event Action<IFramework> Update; }
}
namespace HuntHelper.Managers
{
    // No game functions are loaded or called by this runner; explicit host injection is mandatory.
    public sealed class GameHuntPointChatHost : IHuntPointChatHost
    {
        public IDisposable UseFlag(HuntPointChatFlag _) => throw new Exception("Unexpected game access");
        public void SendText(string _) => throw new Exception("Unexpected game access");
    }
}
