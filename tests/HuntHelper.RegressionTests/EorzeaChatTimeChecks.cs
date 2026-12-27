using HuntHelper.Utilities;
using HuntHelper.Managers;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;

internal static class EorzeaChatTimeChecks
{
    internal static (string Name, Action Run)[] Tests =>
    [
        ("ET chat accepts full-width and ASCII times and deduplicates in message order", Parse),
        ("ET chat skips unrelated numbers, invalid clock values and embedded English words", Reject),
        ("ET schedules the current minute now and passed minutes on the next 70-minute cycle", Schedule),
        ("Manual ET converter accepts marked and unmarked clocks and returns the next local time across midnight", ManualInput),
        ("Manual ET converter rejects incomplete, invalid or multiple times and clears an empty result", InvalidInput),
        ("ET formats the target in local time and marks the new date at midnight", LocalDate),
        ("Reported ET12：00 and spaced chat forms produce one compact local time annotation", ReportedLinkshellMessage),
        ("ET1200 and localized ET glyphs accept compact, colon and full-width clock times", CompactAndIcons),
        ("A standalone ET glyph reports the current ET and local clock at the message timestamp", StandaloneIcon),
        ("ET annotates the original CWLS row locally with its map payload and supports a private Echo test", SameChatLine),
        ("ET1200 and boxed clock messages annotate the original row exactly once", AnnotateGameClocks),
        ("Public ET accepts one definite time including marked, full-width and default S shout clocks", DefiniteAnnouncements),
        ("Public ET rejects uncertain, negated, local, incomplete and multiple time proposals", UncertainAnnouncements),
        ("Only original player Say, Shout, and Yell rows including self raise one public ET event", PublicChannelAndSender),
        ("ET local time annotation defaults off and toggles live without blocking public ET announcements", LocalAnnotationToggle),
    ];

    private static void ManualInput()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(15).AddMinutes(50);
        var zone = TimeZoneInfo.CreateCustomTimeZone("CN", TimeSpan.FromHours(8), "CN", "CN");
        foreach (var text in new[] { "  ET 07:00 ", "７：００", "７００", "07：00", "ＥＴ０７００", "\uE0DB0700" })
            if (EorzeaChatTime.FormatInput(text, now, zone) != "ET 07:00 → 本地 01-02 00:40")
                throw new Exception($"Incorrect local date or time for {text}");
        if (EorzeaChatTime.FormatInput("0000", DateTimeOffset.UnixEpoch, zone) != "ET 00:00 → 本地 08:00")
            throw new Exception("Current ET minute should use the current local time");
    }

    private static void InvalidInput()
    {
        var now = DateTimeOffset.UnixEpoch;
        foreach (var text in new[] { "24:00", "1260", "ET", "12:", "ET12:00 ET13:00", "12345", "test 1200", "12:00am", "12:00," })
            if (EorzeaChatTime.FormatInput(text, now, TimeZoneInfo.Utc) != "请输入有效时间（00:00～23:59）。")
                throw new Exception($"Invalid ET input was accepted: {text}");
        if (EorzeaChatTime.FormatInput("  ", now, TimeZoneInfo.Utc) != "")
            throw new Exception("Empty input retained a calculated time");
    }

    private static void Parse()
    {
        var minutes = EorzeaChatTime.ParseMinutes("集合ＥＴ　１０：００，et: 0:05、再报ET10:00和Et 23:59");
        if (!minutes.SequenceEqual(new[] { 600, 5, 1439 })) throw new Exception("Wrong ET mentions or order");
    }

    private static void Reject()
    {
        if (EorzeaChatTime.ParseMinutes("12:55 NET10:00 set 10:05 ET24:00 ET10:60 ET-2:40 ET1:705 ET10:00:45 ET9:00pm").Count != 0)
            throw new Exception("An invalid or unrelated time was converted");
    }

    private static void Schedule()
    {
        var start = DateTimeOffset.UnixEpoch.AddSeconds(4200 * 321L);
        if (EorzeaChatTime.NextOccurrence(600, start) != start.AddSeconds(1750) ||
            EorzeaChatTime.NextOccurrence(600, start.AddSeconds(1751)) != start.AddSeconds(1751) ||
            EorzeaChatTime.NextOccurrence(600, start.AddSeconds(1753)) != start.AddSeconds(5950) ||
            EorzeaChatTime.NextOccurrence(0, start.AddSeconds(4199)) != start.AddSeconds(4200))
            throw new Exception("Wrong occurrence within an ET day or at its boundary");
    }

    private static void LocalDate()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("CN", TimeSpan.FromHours(8), "CN", "CN");
        var now = DateTimeOffset.UnixEpoch.AddHours(15).AddMinutes(50);
        var text = EorzeaChatTime.Format(new[] { 0, 420 }, now, zone);
        if (text != "ET 00:00 → 本地 01-02 00:20，ET 07:00 → 本地 01-02 00:40")
            throw new Exception($"Unexpected local date or time: {text}");
    }

    private static void ReportedLinkshellMessage()
    {
        var received = DateTimeOffset.UnixEpoch.AddSeconds(4200 * 321L);
        foreach (var text in new[] { "ET12：00", "ET 12 : 00", "ET\u202f12:\u00a000" })
        {
            var times = EorzeaChatTime.ParseMinutes(text);
            if (!times.SequenceEqual(new[] { 720 }) ||
                EorzeaChatTime.Format(times, received, TimeZoneInfo.Utc) != "本地 15:05")
                throw new Exception($"Unexpected linkshell conversion for {text}");
        }
    }

    private static void CompactAndIcons()
    {
        foreach (var marker in new[] { "ET", "\uE0D2", "\uE0D5", "\uE0D8", "\uE0DB" })
        {
            string msg = $"{marker}1200、{marker} 930、{marker}２３５９、{marker} ００：００、{marker}12:00";
            if (!EorzeaChatTime.ParseMinutes(msg).SequenceEqual(new[] { 720, 570, 1439, 0 }))
                throw new Exception($"Invalid times for marker {marker}");
        }

        if (!EorzeaChatTime.ParseMinutes("集合ＥＴ１２００").SequenceEqual(new[] { 720 }))
            throw new Exception("Full-width ET1200 not recognized");
        foreach (var text in new[] {
            "NET1200", "ET12000", "ET1260", "ET 2400", "ET99", "ET12 00", "ET12:00 : 05",
            "ET1200pm", "\uE0DB2460", "\uE0DB00000", "\uE0D01200", "\uE0D11200",
            "\uE0D912:00", "\uE0DA12:00", "艾1200", "单纯数字1200" })
        {
            if (EorzeaChatTime.ParseMinutes(text).Count != 0)
                throw new Exception($"Unexpected ET time in {text}");
        }
    }

    private static void StandaloneIcon()
    {
        foreach (var text in new[] { "\uE0D2", " \uE0DB　", "\uE0D5", "\uE0D8" })
            if (!EorzeaChatTime.IsStandaloneEtIcon(text) || EorzeaChatTime.ParseMinutes(text).Count != 0)
                throw new Exception($"Not recognized as a standalone ET glyph: {text}");

        foreach (var other in new[] { "ET", "艾", "\uE0DB1200", "\uE0DB2460", "看\uE0D2", "\uE0D2\uE0D2", "\uE0D1", "\uE0D9", "\uE0DA", "" })
            if (EorzeaChatTime.IsStandaloneEtIcon(other))
                throw new Exception($"Invalid standalone ET glyph: {other}");

        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        var start = DateTimeOffset.UnixEpoch;
        if (EorzeaChatTime.FormatCurrent(start.AddSeconds(2100), zone) != "当前 ET 12:00 · 本地 08:35" ||
            EorzeaChatTime.FormatCurrent(start.AddSeconds(4200).AddTicks(-1), zone) != "当前 ET 23:59 · 本地 09:09" ||
            EorzeaChatTime.FormatCurrent(start.AddSeconds(4200), zone) != "当前 ET 00:00 · 本地 09:10")
            throw new Exception("Wrong clocks for a standalone ET glyph");
    }

    internal sealed class ChatHost : IChatGui
    {
        public event Action<IHandleableChatMessage>? CheckMessageHandled;
        public void Show(IHandleableChatMessage message) => CheckMessageHandled?.Invoke(message);
        public void Print(SeString _) => throw new Exception("ET output must stay on the original chat line");
    }

    internal sealed class ChatLine(XivChatType kind, SeString body) : IHandleableChatMessage
    {
        public XivChatType LogKind => kind;
        public XivChatRelationKind SourceKind { get; init; }
        public bool IsHandled { get; init; }
        public SeString Sender { get; } = new();
        public SeString OriginalMessage => body;
        public SeString Message { get; set; } = body;
    }

    private static void SameChatLine()
    {
        var host = new ChatHost();
        var body = new SeString();
        var link = new MapLinkPayload(134, 30, 8, 12);
        body.Payloads.Add(new TextPayload("ET12：00"));
        body.Payloads.Add(link);
        var suffix = " 〔" + EorzeaChatTime.Format([720], DateTimeOffset.FromUnixTimeSeconds(4200 * 321), TimeZoneInfo.Local) + "〕";
        using (var clock = new EorzeaChatClock(host))
        {
            foreach (var channel in new[] { XivChatType.CrossLinkShell1, XivChatType.Echo })
            {
                var line = new ChatLine(channel, body);
                host.Show(line);
                host.Show(line);
                if (line.Message.TextValue != "ET12：00" + suffix || line.Message.Payloads.Count != 3 ||
                    !ReferenceEquals(line.Message.Payloads[1], link) || line.OriginalMessage.TextValue != "ET12：00")
                    throw new Exception("Original channel text/link or a single ET suffix was lost");
            }
            var unrelated = new ChatLine(XivChatType.ErrorMessage, body);
            host.Show(unrelated);
            if (!ReferenceEquals(body, unrelated.Message)) throw new Exception("Unexpected system message annotation");
        }
        var afterDispose = new ChatLine(XivChatType.CrossLinkShell1, body);
        host.Show(afterDispose);
        if (!ReferenceEquals(body, afterDispose.Message)) throw new Exception("ET hook survived unload");
    }

    private static void AnnotateGameClocks()
    {
        var host = new ChatHost();
        var time = DateTimeOffset.FromUnixTimeSeconds(4200 * 321);
        string current = EorzeaChatTime.FormatCurrent(time, TimeZoneInfo.Local);
        string noon = EorzeaChatTime.Format([720], time, TimeZoneInfo.Local);
        using var clock = new EorzeaChatClock(host);
        foreach (var (input, annotation) in new[] {
            ("ET1200", noon), ("\uE0D2 1200", noon), ("\uE0DB１２：００", noon),
            ("\uE0D2", current), (" \uE0DB ", current),
            ("\uE0DA", ""), ("\uE0D11200", ""), ("\uE0DB2460", "") })
        {
            var body = new SeString();
            body.Payloads.Add(new TextPayload(input));
            var line = new ChatLine(XivChatType.CrossLinkShell1, body);
            host.Show(line);
            host.Show(line);
            var expected = annotation.Length == 0 ? input : input + $" 〔{annotation}〕";
            if (line.Message.TextValue != expected || line.OriginalMessage.TextValue != input)
                throw new Exception($"Wrong chat annotation for {input}");
        }
    }

    private static void DefiniteAnnouncements()
    {
        var host = new ChatHost();
        using var clock = new EorzeaChatClock(host);
        var received = new List<int>();
        clock.PublicEtAnnounced += received.Add;
        foreach (var (text, minute) in new[] {
            ("ET 12:34", 754), ("ET1234", 754), ("ET 9 ： 08 开怪", 548), ("ＥＴ：２３：５９", 1439),
            ("开怪 \uE0DB 0000", 0), ("\uE0D5【0:05】", 5), ("\uE0D8【 23：59 】", 1439),
            ("ET【１２３４】", 754), ("\uE0D2【12:34】", 754), ("ET 12:34 不要抢开！", 754),
            (HuntSTrainTemplates.PullShout("12:34"), 754),
            ("\uE0C0 》迷津 (15.1, 22.8) 恶名精英》\uE083级【 测试 】，当前HP》100%《， \uE0D2【12:34】", 754)
        })
        {
            var body = new SeStringBuilder().AddText(text).BuiltString;
            var row = new ChatLine(XivChatType.Shout, body) { SourceKind = XivChatRelationKind.LocalPlayer };
            var before = received.Count;
            host.Show(row); host.Show(row);
            if (received.Count != before + 1 || received[^1] != minute)
                throw new Exception($"Missing or repeated public ET for {text}");
            var mapped = EorzeaChatTime.ParseMinutes(text);
            var annotation = mapped.Count == 0 ? "" : $" 〔{EorzeaChatTime.Format(mapped, DateTimeOffset.FromUnixTimeSeconds(4200 * 321), TimeZoneInfo.Local)}〕";
            if (row.Message.TextValue != text + annotation || row.OriginalMessage.TextValue != text)
                throw new Exception($"Changed annotation grammar on {text}");
        }
    }

    private static void UncertainAnnouncements()
    {
        foreach (var text in new[] {
            "ET12:34?", "请问 ET1234 开吗", "ET12:34？", "ET12:34 还是 13:00", "ET12:34 或 ET13:00",
            "ET12:34 / 13:00", "ET12:34、1330", "ET12:34 ～ \uE0DB【12:36】", "12:36 改成 ET12:34",
            "ET12:34 未定", "不是 ET1234", "ET1234 不开", "暂定 ET12:34", "ET12:34 取消", "ET12:34 待定",
            "LT12:34", "LT【12:34】ET12:35", "\uE0D0【12:34】", "ET12:34 本地15:05", "ET12:34 LT 13:00",
            "ET", "12:34", "ET24:01", "ET12:60", "NET12:34", "ET12:34:30", "ET12:34pm", "\uE0DB", "ET【12:34",
            "ET12:34\nET13:00", "ET 12345", HuntSTrainTemplates.PullShout(null), HuntSTrainTemplates.PullShout("12:34", true)
        })
            if (EorzeaChatTime.TryReadPublicAnnouncement(text, out _))
                throw new Exception($"Ambiguous or invalid public ET accepted for {text}");
    }

    private static void PublicChannelAndSender()
    {
        var host = new ChatHost();
        var received = new List<int>();
        static ChatLine Line(XivChatType type, XivChatRelationKind source = XivChatRelationKind.OtherPlayer,
            bool handled = false) => new(type, new SeStringBuilder().AddText("ET12:34").BuiltString)
            { SourceKind = source, IsHandled = handled };
        using (var clock = new EorzeaChatClock(host))
        {
            clock.PublicEtAnnounced += received.Add;
            host.Show(Line(XivChatType.Say, XivChatRelationKind.LocalPlayer));
            host.Show(Line(XivChatType.Shout));
            host.Show(Line(XivChatType.Yell, XivChatRelationKind.PartyMember));
            var linked = Line(XivChatType.Shout, XivChatRelationKind.None);
            linked.Sender.Payloads.Add(new PlayerPayload("Player"));
            host.Show(linked);
            if (!received.SequenceEqual(new[] {754, 754, 754, 754})) throw new Exception("Real public sender was ignored");
            foreach (var channel in new[] { XivChatType.Echo, XivChatType.TellIncoming, XivChatType.TellOutgoing,
                XivChatType.Party, XivChatType.Alliance, XivChatType.CrossParty, XivChatType.CrossLinkShell1,
                XivChatType.Ls1, XivChatType.FreeCompany, XivChatType.ErrorMessage })
                host.Show(Line(channel, XivChatRelationKind.LocalPlayer));
            host.Show(Line(XivChatType.Say, handled: true));
            host.Show(Line(XivChatType.Shout, XivChatRelationKind.FriendlyNpc));
            host.Show(Line(XivChatType.Yell, XivChatRelationKind.None));
            var plugin = Line(XivChatType.Shout, XivChatRelationKind.None);
            plugin.Sender.Payloads.Add(new TextPayload("Plugin"));
            host.Show(plugin);
            foreach (var label in new[] { "[Sonar]", "Sonar", "[插件]", "目标:银河", "  " })
            {
                var synthetic = Line(XivChatType.Shout, XivChatRelationKind.None);
                synthetic.Sender.Payloads.Add(new TextPayload(label));
                host.Show(synthetic);
            }
            var linkedPlugin = Line(XivChatType.Yell, XivChatRelationKind.None);
            linkedPlugin.Sender.Payloads.Add(new TextPayload("银河"));
            linkedPlugin.Sender.Payloads.Add(new DalamudLinkPayload("Plugin"));
            host.Show(linkedPlugin);
            var modified = new ChatLine(XivChatType.Say, new SeStringBuilder().AddText("ordinary").BuiltString)
            {
                SourceKind = XivChatRelationKind.OtherPlayer,
                Message = new SeStringBuilder().AddText("ET1234").BuiltString
            };
            host.Show(modified);
        }
        host.Show(Line(XivChatType.Shout));
        if (received.Count != 4) throw new Exception("Non-public, modified, synthetic, handled, or disposed message was scheduled");
    }

    private static void LocalAnnotationToggle()
    {
        var config = new HuntHelper.Configuration();
        if (config.ConvertEtToLocalTime) throw new Exception("ConvertEtToLocalTime must default to false");
        var host = new ChatHost();
        var received = new List<int>();
        using var clock = new EorzeaChatClock(host, () => config.ConvertEtToLocalTime);
        clock.PublicEtAnnounced += received.Add;

        var bodyOff = new SeStringBuilder().AddText("ET12:34").BuiltString;
        var offLine = new ChatLine(XivChatType.Shout, bodyOff) { SourceKind = XivChatRelationKind.OtherPlayer };
        host.Show(offLine);
        if (!ReferenceEquals(bodyOff, offLine.Message) || offLine.Message.TextValue != "ET12:34")
            throw new Exception("ET local time annotation ran while disabled");
        if (received.Count != 1 || received[0] != 754)
            throw new Exception("Public ET announcement was blocked while local annotation was disabled");

        config.ConvertEtToLocalTime = true;
        var bodyOn = new SeStringBuilder().AddText("ET12:34").BuiltString;
        var onLine = new ChatLine(XivChatType.Shout, bodyOn) { SourceKind = XivChatRelationKind.OtherPlayer };
        host.Show(onLine);
        var suffix = " 〔" + EorzeaChatTime.Format([754], DateTimeOffset.FromUnixTimeSeconds(4200 * 321), TimeZoneInfo.Local) + "〕";
        if (onLine.Message.TextValue != "ET12:34" + suffix)
            throw new Exception("ET local time annotation did not activate when enabled");
    }
}
