using HuntHelper.Gui.Native;
using HuntHelper;
using Newtonsoft.Json;
using System.Numerics;

internal static class NativeTrainChecks
{
    internal static readonly (string Name, Action Run)[] Tests = [
        ("native compact rows retain player order across maps", CompactOrder),
        ("native compact rows keep their own map and instance", InstanceIsolation),
        ("retired crystal teleport and map grouping settings migrate safely", OldTrainSettings),
        ("native aggregate rows preserve server and train order with duplicate hunts", AllServers),
        ("native placeholders remain distinguishable from real dead records", Placeholders),
        ("native drag targets use screen origin and active window scale", ScreenDrag),
        ("native horizontal and vertical insertions use scaled target centers", DragDirection),
        ("native row drag scrolls at viewport edges and stops outside", EdgeScroll),
        ("native S all-world rows keep mixed server order and cross-world drag eligibility", STrainOrder),
        ("native S trigger menus target the exact record without changing A actions", TriggerMenu),
        ("native S world, trigger and map columns fit all widths", WorldColumns),
        ("native leader includes the LT countdown and independent next/thanks controls", LeaderView),
        ("native row menus retain exact world and record identity", RowMenu),
        ("native server deletion targets the right-clicked server", WorldMenu),
        ("native version clear retains the clicked version and server", VersionMenu),
        ("native toolbar has one function entry and wraps without overlap", ToolbarFunctions),
        ("native S leader toggle stays on the right without displacing A actions", LeaderToolbar),
        ("native S leader controls and footer fit narrow, short and full windows", LeaderBounds),
        ("native S leader keeps the repeatable thanks action beside the current contributor", TriggerBounds),
        ("native S route tooltip wraps long multi-world text without losing a single stop", RouteHints),
        ("native S leader fits five ordered actions on one line without losing the selected time", LeaderButtons),
        ("native S leader rows preserve distinct hit areas when text stacks", LeaderRows),
        ("native leader clicks never act on a replacement station after a Sonar kill", LeaderPress),
        ("native left press selects exactly once on inside release", PressClick),
        ("native held movement becomes a drag and never clicks on release", PressDrag),
        ("native outside releases and cancelled gestures cannot select", PressCancel),
        ("native tabs require a long press before held movement can reorder", LongPress),
    ];
    private static NativeTrainRow Row(string key, uint map, uint instance = 0, bool missing = false, bool dead = false) =>
        new(key, map, instance, $"地图{map}", key, missing, dead, false, !missing, !missing, "", "");
    private static NativeTrainSnapshot Snapshot(params NativeTrainRow[] rows) =>
        new(true, "A", 101, "测试服", "附近人数：0", false, false, false, "", [], [], rows);
    private static void Require(bool condition) { if (!condition) throw new Exception("Native train presentation contract failed"); }
    private static void ToolbarFunctions()
    {
        foreach (var finder in new[] { false, true }) foreach (var width in new[] { 310f, 350f, 420f, 560f, 900f })
        {
            var slots = NativeTrainToolbar.Arrange(width, finder);
            var expected = new[] { "huntMap", "recording", "functions", "more" };
            Require(slots.Select(s => s.Key).SequenceEqual(finder ? expected.Prepend("finder") : expected));
            Require(slots.All(s => s.Position.X >= 0 && s.Position.X + s.Width <= width));
            for (int i = 0; i < slots.Count; i++) for (int j = i + 1; j < slots.Count; j++)
                Require(slots[i].Position.Y != slots[j].Position.Y || slots[i].Position.X + slots[i].Width <= slots[j].Position.X);
        }
    }
    private static void LeaderToolbar()
    {
        foreach (var moving in new[] { false, true })
        for (int width = 310; width <= 900; width++)
        {
            var original = NativeTrainToolbar.Arrange(width, moving);
            var s = NativeTrainToolbar.Arrange(width, moving, true);
            Require(s.Count == original.Count + 1 && s.Take(original.Count).SequenceEqual(original));
            var toggle = s[^1];
            Require(toggle.Key == "leader" && toggle.Position.X + toggle.Width == width);
            Require(original.All(slot => slot.Position.Y + 28 <= toggle.Position.Y ||
                slot.Position.X + slot.Width + 4 <= toggle.Position.X));
        }
    }

    private static void LeaderBounds()
    {
        for (int width = 294; width <= 734; width++)
        foreach (var current in new[] { false, true })
        foreach (var feedback in new[] { false, true })
        {
            var panel = new NativeLeaderLayout(width, current, feedback, width < 430 ? 156 : 48);
            Require(panel.ActionY >= panel.StopsHeight);
            Require(panel.NoticeY == panel.ActionY + (current ? 32 : 0));
            Require(panel.NoticeY + (feedback ? 28 : 0) <= panel.Height);
            // 300 px window, 48 px native frame, two toolbar rows and a long multi-world header.
            const int available = 300 - 48 - 68;
            var height = NativeLeaderLayout.Viewport(panel.Height + 480, available);
            Require(height >= 32 && height + 74 + 52 <= available);
            Require(NativeLeaderLayout.Viewport(panel.Height + 94, 600) == panel.Height + 94);
        }
    }

    private static void LeaderButtons()
    {
        foreach (var (clock, compact) in new[] { ("设置开怪时间", "开怪时间"), ("ET 00:00 → 本地 12-14 00:03", "ET 00:00"),
            ("ET 23:59 → 本地 20:36", "ET 23:59"), ("LT 12-14 00:03", "LT 00:03"), ("LT 16:03", "LT 16:03") })
        {
            for (float width = 220; width <= 1500; width += .5f)
            {
                var buttons = NativeLeaderButtons.Arrange(width, clock);
                Require(buttons.Padding >= 2 && buttons.Gap >= 2 && buttons.Inset >= (width >= 260 ? 14 : 8));
                Require(buttons.Padding + buttons.ClockWidth + buttons.Gap <= buttons.ReportX);
                Require(buttons.ReportX + buttons.ReportWidth + buttons.Gap <= buttons.CoordsX);
                Require(buttons.CoordsX + buttons.CoordsWidth + buttons.Gap <= buttons.CopyX);
                Require(buttons.CopyX + buttons.CopyWidth + buttons.Gap <= buttons.NextX);
                Require(buttons.NextX + buttons.NextWidth + buttons.Gap <= buttons.AdvanceX);
                Require(buttons.AdvanceX + buttons.AdvanceWidth <= width - buttons.Padding);
                if (width >= 294) Require(buttons.Clock == compact || buttons.Clock == clock);
            }
            var small = NativeLeaderButtons.Arrange(294, clock);
            Require(small.Clock == compact && small.Coords == "坐标" && small.Copy == "车序" && small.Next == "下站" && small.Advance == "推进");
            var large = NativeLeaderButtons.Arrange(600, clock);
            Require(large.Clock == clock && large.Coords == "当前坐标" && large.Copy == "复制车序" && large.Next == "下一站" && large.Advance == "击杀并推进");
        }
    }

    private static void TriggerBounds()
    {
        for (int width = 150; width <= 900; width++)
        foreach (var showThanks in new[] { false, true })
        foreach (var stop in new[] { 100, 288 })
        foreach (var name in new[] { 66, 135, 289 })
        {
            var space = NativeLeaderTriggerLayout.Available(width, showThanks);
            Require(space >= 68);
            var stationHeight = stop > width ? 44 : 24;
            var shape = new NativeLeaderTriggerLayout(width, Math.Min(width, stop), stationHeight,
                Math.Min(space, name), name > space ? 60 : 22, showThanks);
            Require(shape.X + shape.TextWidth <= space);
            Require(shape.Inline ? stop + 4 <= shape.X : shape.Y >= stationHeight);
            Require(shape.Height >= stationHeight && shape.Y + shape.LineHeight <= shape.Height);
            if (showThanks)
            {
                Require(shape.ButtonX > shape.X + shape.TextWidth);
                Require(shape.ButtonX + NativeLeaderTriggerLayout.ButtonWidth <= width);
                Require(shape.ButtonY >= shape.Y && shape.ButtonY + 28 <= shape.Height);
            }
        }
        var press = new NativeLeaderPress();
        for (int i = 0; i < 2; i++)
        {
            press.Begin(NativeTrainAction.LeaderThank, "同一站");
            Require(press.Take(NativeTrainAction.LeaderThank, "同一站") == "同一站");
        }
    }

    private static void RouteHints()
    {
        var route = string.Join('→', Enumerable.Range(1, 28).Select(i => $"【服务器{i}】奥阔帕恰山"));
        var hint = NativeLeaderHints.Route(route);
        Require(hint.Contains("→\n") && hint.Replace("\n", "") == route);
        Require(hint.Split('\n').All(line => line.Length <= 31));
        Require(NativeLeaderHints.Route("【银泪湖】天外天垓") == "【银泪湖】天外天垓");
        Require(NativeLeaderHints.Route("").Length > 0);
        var longStation = new string('甲', 60);
        Require(NativeLeaderHints.Route(longStation) == longStation);
        Require(NativeLeaderHints.Route(longStation + "→乙").Replace("\n", "") == longStation + "→乙");
    }

    private static void LeaderRows()
    {
        for (int width = 294; width <= 900; width++)
        {
            var row = new NativeTrainRowLayout(width, true);
            Require(row.MapOffset >= row.TextHeight || 4 + row.NameWidth <= row.MapX);
            Require(row.MapOffset + row.TextHeight <= row.Height && row.MapX + row.MapWidth <= row.ActionX);
            Require(row.ActionOffset + 28 <= row.Height && row.ActionWidth >= 50 && row.ActionWidth < row.ActionStep);
            Require(row.ActionX + 2 * row.ActionStep + row.ActionWidth <= width - 28);
            var regular = new NativeTrainRowLayout(width, false);
            Require(!regular.Stacked && regular.Height == 34 && regular.ActionX == width - 212);
        }
    }

    private static void LeaderPress()
    {
        var press = new NativeLeaderPress();
        const NativeTrainAction advance = NativeTrainAction.LeaderAdvance;
        press.Begin(advance, "world1/mob1");
        Require(press.Take(advance, "world1/mob2") == null);
        Require(press.Take(advance, "world1/mob1") == null);
        press.Begin(advance, "world1/mob2");
        Require(press.Take(advance, "world1/mob2") == "world1/mob2");
        Require(press.Take(advance, "world1/mob2") == null);
        press.Begin(advance, "world1/mob2");
        Require(press.Take(NativeTrainAction.LeaderNext, "world1/mob2") == null);
        press.Begin(advance, "world1/mob2");
        press.Cancel();
        Require(press.Take(advance, "world1/mob2") == null);
        press.Begin(NativeTrainAction.LeaderUndo, "");
        Require(press.Take(NativeTrainAction.LeaderUndo, "") == "");
    }

    private static void LeaderView()
    {
        var view = new TrainLeaderView(true, "101/a", "甲服 · A", "乙服 · B", "LT 12-14 00:03",
            "23:59:59", "已击杀 0 · 剩余 2", false, "", true);
        Require(!view.CanNext && !view.StartsCountdown && view.RoutePreview == "");
        var timed = view with { StartsCountdown = true, CanNext = true, CurrentTrigger = "甲@乙服",
            NextTrigger = "乙@甲服", RoutePreview = "【甲服】地图A → 【乙服】地图B" };
        Require(timed.CurrentTrigger != timed.NextTrigger && timed.CanNext && timed.StartsCountdown);
        Require(timed.Clock == view.Clock && timed.Countdown == view.Countdown && timed.CurrentKey == view.CurrentKey);
        Require(NativeLeaderHints.CurrentCall(view) == TrainLeaderView.CurrentCall);
        const string custom = "/sh 现在是【<t>】开怪时间";
        Require(NativeLeaderHints.CurrentCall(view with { CurrentCallPreview = custom }) == custom);
        Require(NativeLeaderLayout.CallX + NativeLeaderLayout.CallWidth < NativeLeaderLayout.StationX);
        Require(NativeLeaderLayout.CallHeight <= 24);
        Require(NativeTrainAction.EditTrigger > NativeTrainAction.LeaderUndo);
        var press = new NativeLeaderPress();
        foreach (var button in new[] { NativeTrainAction.LeaderCall, NativeTrainAction.LeaderNext, NativeTrainAction.LeaderThank })
        {
            Require(button is >= NativeTrainAction.LeaderToggle and <= NativeTrainAction.LeaderUndo);
            press.Begin(button, "甲");
            Require(press.Take(button, "乙") == null);
            press.Begin(button, "乙");
            Require(press.Take(button, "乙") == "乙");
        }
    }

    private static void WorldColumns()
    {
        for (int width = 294; width <= 1200; width++)
        foreach (bool expanded in new[] { false, true })
        {
            var row = new NativeTrainRowLayout(width, expanded, true);
            Require(row.ShowWorld != row.Stacked);
            Require(row.NameWidth - 26 >= 70);
            Require(row.MapX + row.MapWidth <= row.ActionX);
            Require(row.ActionX + 2 * row.ActionStep + row.ActionWidth <= width - 28);
            if (row.Stacked)
            {
                Require(row.TextHeight <= row.MapOffset && row.MapOffset + row.TextHeight <= row.Height);
                Require(row.MapWidth == row.NameWidth);
            }
            else
            {
                Require(row.WorldX >= row.NameWidth + 4 && row.WorldWidth >= 70);
                Require(row.MapX >= row.WorldX + row.WorldWidth);
            }
        }
    }

    private static void STrainOrder()
    {
        var a = Row("101/S1", 7) with { WorldId = 101, WorldName = "甲服", Trigger = "旅行者@乙服" };
        var b = a with { Key = "202/S1", WorldId = 202, WorldName = "乙服", Trigger = "" };
        var c = a with { Key = "101/S2", Name = "S2" };
        var train = Snapshot(a, b, c) with { Rank = "S", World = uint.MaxValue, AllWorlds = true };
        var rows = train.DisplayGroups.Single().Rows;
        Require(rows.SequenceEqual(new[] { a, b, c }) && rows[0].Trigger != rows[1].Trigger);
        Require(train.CanDrop(a, b) && train.CanDrop(b, c));
        Require(!train.CanDrop(a, b with { Missing = true }));
        Require(!train.SameRowOrder(train with { Rows = [b, a, c] }));
        Require(!(train with { AllWorlds = false }).CanDrop(a, b));
        Require(!(train with { Rank = "A" }).CanDrop(a, b));
        Require((train with { Rank = "A" }).CanDrop(a, c));
    }

    private static void TriggerMenu()
    {
        foreach (bool recorded in new[] { true, false })
        {
            var menu = NativeTrainMenus.Row(uint.MaxValue, "202/S1", true, recorded);
            Require(menu[0].Request.Action == NativeTrainAction.EditTrigger);
            Require(menu[0].Label == (recorded ? "修改触发人" : "填写触发人"));
            Require(menu.All(entry => entry.Request.Key == "202/S1" && entry.Request.World == uint.MaxValue));
            Require(!menu.Any(entry => entry.Request.Action == NativeTrainAction.SelectOnly));
            Require(menu.Skip(1).SequenceEqual(NativeTrainMenus.Row(uint.MaxValue, "202/S1").Skip(1)));
        }
    }

    private static void PressClick()
    {
        var gesture = new NativePressGesture(); gesture.Begin(new(100, 100));
        gesture.Move(new(102, 101)); Require(!gesture.Dragging);
        Require(gesture.Release(new(102, 101), true));
        Require(!gesture.Release(new(102, 101), true));
    }
    private static void LongPress()
    {
        long now = 0; var gesture = new NativePressGesture(() => now);
        gesture.Begin(new(100, 100), 350); gesture.Move(new(120, 100));
        Require(!gesture.Dragging); now = 349; gesture.Move(new(120, 100)); Require(!gesture.Dragging);
        now = 350; gesture.Move(new(120, 100)); Require(gesture.Dragging);
        Require(!gesture.Release(new(120, 100), true));
        gesture.Begin(new(100, 100), 350); now += 400; Require(gesture.Release(new(100, 100), true));
        gesture.Begin(new(100, 100), 350); now += 400; Require(gesture.Held && !gesture.Release(new(100, 100), true, clickAfterHold: false));
        gesture.Begin(new(100, 100), 350); now += 100; Require(!gesture.Release(new(120, 100), false) && !gesture.Dragging);
    }
    private static void PressDrag()
    {
        var gesture = new NativePressGesture(); gesture.Begin(new(100, 100));
        gesture.Move(new(110, 100)); Require(gesture.Dragging);
        gesture.Move(new(100, 100)); Require(gesture.Dragging);
        Require(!gesture.Release(new(100, 100), true));
    }
    private static void PressCancel()
    {
        var gesture = new NativePressGesture(); gesture.Begin(new(100, 100));
        Require(!gesture.Release(new(101, 100), false));
        gesture.Begin(new(100, 100)); gesture.Move(new(110, 100)); gesture.Cancel();
        Require(!gesture.Dragging && !gesture.Release(new(100, 100), true));
        gesture.Begin(new(200, 200)); Require(gesture.Release(new(200, 200), true));
    }
    private static void CompactOrder()
    {
        var train = Snapshot(Row("B1", 2), Row("A1", 1), Row("B2", 2), Row("B3", 2));
        var compact = train.DisplayGroups.Single();
        Require(compact.Rows.SequenceEqual(train.Rows) && compact.Title.Length == 0);
        Require(train.SameRowOrder(train with { Status = "updated" }));
        Require(!train.SameRowOrder(train with { Versions = [new(6, "6A", true)] }));
        Require(!train.SameRowOrder(train with { Rows = train.Rows.Reverse().ToArray() }));
    }
    private static void InstanceIsolation()
    {
        var rows = Snapshot(Row("1", 7, 1), Row("2", 7, 2), Row("3", 7, 1)).DisplayGroups.Single().Rows;
        Require(rows.Select(r => r.Instance).SequenceEqual(new uint[] { 1, 2, 1 }));
        Require(rows.All(r => r.Territory == 7 && r.Map == "地图7"));
    }

    private sealed class Profile : HuntTrainSettings { }

    private static void OldTrainSettings()
    {
        const string advance = "\"HuntTrainNextTeleportMeOnCommand\":true";
        const string crystal = "\"HuntTrainTeleportToAetheryte\":true";
        foreach (var values in new[] { advance + "," + crystal, crystal + "," + advance })
        {
            var settings = JsonConvert.DeserializeObject<Profile>($"{{{values},\"NativeTrainGroupByMap\":true}}")!;
            Require(!settings.HuntTrainNextTeleportMeOnCommand);
            settings.HuntTrainNextTeleportMeOnCommand = true;
            var saved = JsonConvert.SerializeObject(settings);
            Require(!saved.Contains("HuntTrainTeleportToAetheryte") && !saved.Contains("NativeTrainGroupByMap"));
            Require(JsonConvert.DeserializeObject<Profile>(saved)!.HuntTrainNextTeleportMeOnCommand);
        }
        Require(JsonConvert.DeserializeObject<HuntTrainSettings>($"{{{advance},\"HuntTrainTeleportToAetheryte\":false}}")!.HuntTrainNextTeleportMeOnCommand);
    }
    private static void AllServers()
    {
        var b = Row("202/7/777/1", 7, 1) with { WorldId = 202, WorldName = "乙服" };
        var a = b with { Key = "101/7/777/1", WorldId = 101, WorldName = "甲服" };
        var next = a with { Key = "101/7/888/1", Dead = true };
        foreach (var rank in new[] { "A", "S" })
        {
            var combined = Snapshot(b, a, next) with { Rank = rank, World = uint.MaxValue, AllWorlds = true };
            var compact = combined.DisplayGroups;
            if (rank == "S")
            {
                Require(combined.InlineWorlds && compact.Single().Title == "");
                Require(compact.Single().Rows.SequenceEqual(combined.Rows));
                continue;
            }
            Require(compact.Select(g => g.Title).SequenceEqual(new[] { "乙服", "甲服" }));
            Require(compact.SelectMany(g => g.Rows).SequenceEqual(combined.Rows));
            Require(compact[0].WorldId == b.WorldId && compact[0].Rows.SequenceEqual(new[] { b }));
            Require(compact[1].WorldId == a.WorldId && compact[1].Rows.SequenceEqual(new[] { a, next }));
            Require(NativeTrainMenus.Row(combined.World, a.Key).All(choice => choice.Request.Key == a.Key && choice.Request.World == combined.World));
        }
    }
    private static void Placeholders()
    {
        var snapshot = Snapshot(Row("alive", 1), Row("dead", 1, dead: true), Row("", 1, missing: true));
        Require(snapshot.Rows.Count(r => !r.Missing) == 2 && snapshot.DisplayGroups.Single().Rows.Count == 3);
        Require(!snapshot.Rows[2].CanMove && !snapshot.Rows[2].CanTeleport && !snapshot.Rows[2].Dead);
        var mixed = Snapshot(Row("a", 1), Row("b", 2), Row("c", 1), Row("", 2, missing: true), Row("", 1, missing: true), Row("", 3, missing: true));
        Require(mixed.DisplayGroups.Single().Rows.SequenceEqual(mixed.Rows));
    }
    private static void ScreenDrag()
    {
        foreach (var scale in new[] { .8f, 1f, 1.2f, 1.6f })
        {
            var origin = new Vector2(1280, 480); var size = new Vector2(150, 28);
            Require(NativeDragGeometry.Contains(origin + size * scale * .9f, origin, size, scale));
            Require(!NativeDragGeometry.Contains(new(20, 12), origin, size, scale));
            Require(!NativeDragGeometry.Contains(origin + new Vector2(size.X * scale + 1, 5), origin, size, scale));
        }
    }
    private static void DragDirection()
    {
        var origin = new Vector2(1400, 700); var size = new Vector2(150, 28);
        Require(!NativeDragGeometry.After(new(1450, 705), origin, size, 1.2f, false));
        Require(NativeDragGeometry.After(new(1560, 705), origin, size, 1.2f, false));
        Require(!NativeDragGeometry.After(new(1450, 710), origin, size, 1.2f, true));
        Require(NativeDragGeometry.After(new(1450, 730), origin, size, 1.2f, true));
    }
    private static void EdgeScroll()
    {
        var origin = new Vector2(1200, 500); var size = new Vector2(500, 300);
        Require(NativeDragGeometry.ScrollDirection(new(1300, 510), origin, size, 1.2f) == -1);
        Require(NativeDragGeometry.ScrollDirection(new(1300, 850), origin, size, 1.2f) == 1);
        Require(NativeDragGeometry.ScrollDirection(new(1300, 700), origin, size, 1.2f) == 0);
        Require(NativeDragGeometry.ScrollDirection(new(1300, 900), origin, size, 1.2f) == 0);
    }
    private static void RowMenu()
    {
        var menu = NativeTrainMenus.Row(101, "777/2");
        Require(menu.Select(x => x.Request.Action).SequenceEqual(new[] { NativeTrainAction.SelectOnly, NativeTrainAction.RowUp, NativeTrainAction.RowDown, NativeTrainAction.RemoveRow }));
        Require(menu.All(x => x.Request.World == 101 && x.Request.Key == "777/2"));
    }
    private static void WorldMenu()
    {
        var menu = NativeTrainMenus.Tab(101, 202, true);
        Require(menu[0].Request.Action == NativeTrainAction.World && menu[0].Request.World == 202);
        Require(menu[3].Request.Action == NativeTrainAction.DeleteWorld && menu[3].Request.Key == "202" && menu[3].Request.World == 101);
    }
    private static void VersionMenu()
    {
        var menu = NativeTrainMenus.Tab(101, 7, false);
        Require(menu[3].Request.Action == NativeTrainAction.ClearVersion && menu[3].Request.Key == "7" && menu[3].Request.World == 101);
        Require(!menu[1].Request.Value && menu[2].Request.Value);
    }
}
