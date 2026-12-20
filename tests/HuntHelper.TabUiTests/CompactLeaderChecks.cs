using System.Numerics;
using Dalamud.Bindings.ImGui;
using HuntHelper.Gui;
using HuntHelper.Gui.Native;
using static HuntHelper.Gui.Native.NativeTrainAction;

internal static class CompactLeaderChecks
{
    public static void Run()
    {
        var sample = new TrainLeaderView(true, "1", "银泪湖 · 狭缝 · 天外天垓", "水晶塔 · 伊努索奇 · 克扎玛乌卡湿地",
            "ET 18:00 → 本地 20:42", "01:24", "已击杀 1 · 剩余 4", false, "", true,
            CanNext: true, CurrentTrigger: "晚风拂月@水晶塔", NextTrigger: "小麦@银泪湖", CanThank: true,
            RoutePreview: "【银泪湖】天外天垓→【水晶塔】克扎玛乌卡湿地",
            ReportPreview: "/sh 狭缝 100% ET 18:00\n/y ET 18:00",
            NextPreview: "/sh 下一站【水晶塔】伊努索奇<flag>", ThanksPreview: "/sh 感谢本S的触发【晚风拂月@水晶塔】",
            CurrentCoordsPreview: "/sh 请有小异亚的玩家携带小异亚前往银泪湖<flag>触发");
        var view = sample with { Enabled = false };
        var bounds = new Dictionary<NativeTrainAction, (Vector2 Min, Vector2 Max)>();
        var fired = new List<NativeTrainAction>();
        float width = 590, scale = 1, panelBottom = 0;
        var io = ImGui.GetIO();
        var original = io.DisplaySize;
        io.DisplaySize = new(900, 860);
        io.AddMousePosEvent(-100, -100);

        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("S leader: " + message);
        }

        void Frame()
        {
            bounds.Clear();
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(new(12, 12));
            ImGui.SetNextWindowSize(new(width, 800));
            ImGui.Begin("TestLeader", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings);
            float left = ImGui.GetCursorScreenPos().X, right = left + ImGui.GetContentRegionAvail().X;
            if (CompactTrainLeader.Toggle(view.Enabled, scale, new(CompactTrainLeader.ToggleWidth(scale), 28 * scale)))
                fired.Add(LeaderToggle);
            bounds[LeaderToggle] = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            var clicked = CompactTrainLeader.Draw(view, scale, (id, min, max) => bounds[id] = (min, max));
            if (clicked is { } action) fired.Add(action);
            panelBottom = ImGui.GetCursorScreenPos().Y;
            ImGui.End();
            ImGui.Render();
            foreach (var (id, box) in bounds)
            {
                Check(box.Min.X >= left - 1 && box.Max.X <= right + 1 && box.Max.Y <= panelBottom + 1,
                    $"{id} escaped the panel at width {width} from {left} to {right} (box {box})");
                foreach (var (other, b) in bounds)
                    Check(other == id || box.Min.X >= b.Max.X || b.Min.X >= box.Max.X || box.Min.Y >= b.Max.Y || b.Min.Y >= box.Max.Y,
                        $"{id} overlaps {other}");
            }
        }

        void CheckSingleRow()
        {
            var time = bounds[LeaderTime];
            var edge = time.Max.X;
            foreach (var id in new[] { LeaderReport, LeaderCoords, LeaderCopy, LeaderNext, LeaderAdvance })
            {
                var box = bounds[id];
                Check(box.Min.Y == time.Min.Y && box.Max.Y == time.Max.Y && box.Min.X > edge && box.Max.X > box.Min.X,
                    $"button {id} wrapped, overlapped or collapsed at {width}px, scale {scale}, {view.Clock}");
                edge = box.Max.X;
            }
        }

        void Click(NativeTrainAction id, bool enabled = true)
        {
            var box = bounds[id];
            var center = (box.Min + box.Max) / 2;
            fired.Clear();
            io.AddMousePosEvent(center.X, center.Y); Frame();
            io.AddMouseButtonEvent(0, true); Frame();
            io.AddMouseButtonEvent(0, false); Frame();
            Check(enabled ? fired.Count == 1 && fired[0] == id : fired.Count == 0, $"incorrect action {id}");
        }

        void HoverPreview(NativeTrainAction id, string expected)
        {
            Check(CompactTrainLeader.Preview(view, id, "fallback") == expected, $"{id} has a stale or incorrect preview");
            var center = (bounds[id].Min + bounds[id].Max) / 2;
            var bottom = panelBottom;
            fired.Clear();
            io.AddMousePosEvent(center.X, center.Y); Frame(); Frame(); Frame();
            var tooltip = ImGuiP.FindWindowByName("##Tooltip_00");
            Check(!tooltip.IsNull && tooltip.Active && !tooltip.Hidden && tooltip.Size.X > 0 &&
                tooltip.Size.X <= io.DisplaySize.X, $"missing or oversized tooltip for {id}");
            if (expected.Length > 200)
                Check(tooltip.Size.Y > 3 * ImGui.GetFontSize(), "long route tooltip did not wrap");
            Check(fired.Count == 0 && bottom == panelBottom, $"hovering {id} activated an action or resized the panel");
        }

        Frame(); Frame();
        Check(bounds.Count == 1, "closed mode still draws actions");
        var initial = new Vector2(520, 300);
        var nearBottom = new Vector2(200, 530);
        var expanded = CompactTrainLeader.ExpandedBounds(initial, nearBottom, 1);
        Check(expanded is { } target && target.Size.X == initial.X && target.Size.Y > initial.Y &&
            target.Position.Y + target.Size.Y <= io.DisplaySize.Y - 8, "expanded window exceeds the game viewport");
        Check(CompactTrainLeader.ExpandedBounds(new(520, 375), nearBottom, 1) == null &&
            CompactTrainLeader.ExpandedBounds(new(440, 300), nearBottom, 1) == null, "a user-sized S window should never auto-resize");
        Console.WriteLine("PASS S leader expands only the default window and keeps its bottom edge inside the game viewport");
        Click(LeaderToggle);
        view = sample; Frame(); Frame();
        Check(bounds[LeaderTime].Min.Y == bounds[LeaderAdvance].Min.Y, "wide mode should use one button row");
        Check(bounds[LeaderReport].Min.X - bounds[LeaderTime].Max.X < 10 &&
            bounds[LeaderCoords].Min.X - bounds[LeaderReport].Max.X < 10 &&
            bounds[LeaderCopy].Min.X - bounds[LeaderCoords].Max.X > 10 &&
            bounds[LeaderNext].Min.X - bounds[LeaderCopy].Max.X < 10 && bounds[LeaderNext].Max.X < bounds[LeaderAdvance].Min.X,
            "time/report/coords should be on the left and copy/next/advance on the right");
        HoverPreview(LeaderCopy, view.RoutePreview);
        HoverPreview(LeaderCall, TrainLeaderView.CurrentCall);
        HoverPreview(LeaderReport, view.ReportPreview);
        HoverPreview(LeaderCoords, view.CurrentCoordsPreview);
        HoverPreview(LeaderNext, view.NextPreview);
        HoverPreview(LeaderThank, view.ThanksPreview);
        foreach (var id in new[] { LeaderTime, LeaderReport, LeaderCoords, LeaderCopy, LeaderNext, LeaderAdvance, LeaderThank, LeaderCall }) Click(id);
        Console.WriteLine("PASS Closed S leader hides the panel and wide mode dispatches each action exactly once");

        var thank = bounds[LeaderThank];
        var thankCenter = (thank.Min + thank.Max) / 2;
        io.AddMousePosEvent(thankCenter.X, thankCenter.Y); Frame();
        fired.Clear();
        io.AddMouseButtonEvent(0, true); Frame();
        view = sample with { CurrentTrigger = "另一玩家@水晶塔" };
        io.AddMouseButtonEvent(0, false); Frame();
        Check(bounds[LeaderThank] == thank && fired.Count == 0, "a held click thanked a reassigned trigger");
        view = sample with { CanThank = false };
        Frame(); Click(LeaderThank, false);
        view = sample;
        Frame(); Click(LeaderThank); Click(LeaderThank);
        view = sample with { CurrentTrigger = "" };
        Frame(); Check(!bounds.ContainsKey(LeaderThank), "next trigger should not have its own thanks action");
        view = sample; Frame(); Frame();
        Console.WriteLine("PASS The current trigger can be thanked repeatedly after sending, while a reassignment or busy state blocks stale sends");

        var advance = bounds[LeaderAdvance];
        var center = (advance.Min + advance.Max) / 2;
        fired.Clear();
        io.AddMousePosEvent(center.X, center.Y); Frame();
        io.AddMouseButtonEvent(0, true); Frame();
        view = sample with { CurrentKey = "2", Current = sample.Next, Next = "—" };
        io.AddMouseButtonEvent(0, false); Frame();
        Check(bounds[LeaderAdvance] == advance, "regression fixture must release over the same button");
        Check(fired.Count == 0, "a Sonar kill during the click advanced the next stop");
        Click(LeaderAdvance);
        Console.WriteLine("PASS S leader cancels a held advance when Sonar changes the stop before mouse release");

        Check(CompactTrainLeader.ShortClock("ET 12:30 → 本地 06:00") == "ET 12:30" &&
            CompactTrainLeader.ShortClock("LT 12-14 00:03") == "LT 00:03" &&
            CompactTrainLeader.ShortClock("设置开怪时间") == "开怪时间", "compact clock lost the chosen time");
        var originalScale = io.FontGlobalScale;
        foreach (var (w, s) in new[] { (280, 1f), (320, 1f), (360, 1.5f), (360, 2f), (400, 1.2f), (427, 1.2f), (590, 1f) })
        {
            width = w;
            scale = s;
            // Default ImGui's CJK fallback glyphs are narrower than the game's Chinese font.
            io.FontGlobalScale = originalScale * 1.65f * s;
            foreach (var clock in new[] { "设置开怪时间", "LT 05:35", "LT 12-14 00:03", "ET 18:00 → 本地 12-14 00:30" })
            {
                view = sample with { Clock = clock, CurrentTrigger = "", NextTrigger = "" };
                Frame(); Frame();
                CheckSingleRow();
            }
            if (w == 360 && s == 2)
                foreach (var id in new[] { LeaderTime, LeaderReport, LeaderCopy, LeaderNext, LeaderAdvance }) Click(id);
        }
        io.FontGlobalScale = originalScale;
        Console.WriteLine("PASS All five S leader controls stay on one row from minimum width to wide, including large fonts and midnight");
        width = 280; scale = 1.25f;
        view = sample with { Clock = "LT 明日 23:59:59 开始倒计时", Countdown = "23:59:59", StartsCountdown = true };
        Frame(); Frame();
        Click(LeaderTime); Click(LeaderReport);
        Console.WriteLine("PASS A full LT countdown keeps the time and report buttons usable in a narrow S train");
        view = sample with { CanReport = false, CanNext = false, Feedback = "已切换到下一站", CanUndo = true,
            RoutePreview = string.Concat(Enumerable.Repeat("【银泪湖】天外天垓→【水晶塔】克扎玛乌卡湿地→", 25)) };
        Frame(); Frame();
        CheckSingleRow();
        HoverPreview(LeaderCopy, view.RoutePreview);
        Click(LeaderCall, false); Click(LeaderReport, false); Click(LeaderCoords, false); Click(LeaderNext, false); Click(LeaderAdvance); Click(LeaderUndo); Click(LeaderCopy);
        var withRoute = panelBottom;
        view = view with { RoutePreview = "" };
        Frame(); Frame();
        Check(panelBottom == withRoute && bounds.Count == 10, "copying a route must not open a preview panel or add a close action");
        view = sample with { CurrentKey = "", Current = "本轮已结束" };
        Frame(); Frame();
        Check(bounds.Count == 1, "finished route must hide live actions");
        // Verify station progress dots and relaxed spacing never overflow from narrow to wide.
        foreach (var compact in new[] { true, false })
        foreach (var w in new[] { 280f, 420f, 590f })
        {
            width = w; scale = 1f;
            view = sample with { CurrentStation = 3, TotalStations = 8, CompletedStations = 2 };
            bounds.Clear();
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(new(12, 12));
            ImGui.SetNextWindowSize(new(width, 800));
            ImGui.Begin("TestLeader", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings);
            float left = ImGui.GetCursorScreenPos().X, right = left + ImGui.GetContentRegionAvail().X;
            CompactTrainLeader.Draw(view, scale, (id, min, max) => bounds[id] = (min, max), compact: compact);
            var bottom = ImGui.GetCursorScreenPos().Y;
            ImGui.End();
            ImGui.Render();
            foreach (var (id, box) in bounds)
                Check(box.Min.X >= left - 1 && box.Max.X <= right + 1 && box.Max.Y <= bottom + 1,
                    $"station progress compact={compact} width={w} {id} escaped panel");
        }
        Console.WriteLine("PASS S leader station progress bar fits both compact and relaxed modes without clipping");
        CheckTimeModes();
        io.DisplaySize = original;
        io.AddMousePosEvent(-100, -100);
        Console.WriteLine("PASS Narrow S leader wraps real macro and route tooltips without changing the panel or firing actions");
    }

    private static void CheckTimeModes()
    {
        var targets = new Dictionary<string, Vector2>();
        var io = ImGui.GetIO();
        bool local = false, countdown = false;
        void Frame()
        {
            targets.Clear();
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(new(24, 24));
            ImGui.SetNextWindowSize(new(330, 120));
            ImGui.Begin("TestClock", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings);
            CompactTrainLeader.DrawTimeMode(ref local, ref countdown, (id, center) => targets[id] = center);
            ImGui.End();
            ImGui.Render();
        }

        void Click(string id)
        {
            var center = targets[id];
            io.AddMousePosEvent(center.X, center.Y); Frame();
            io.AddMouseButtonEvent(0, true); Frame();
            io.AddMouseButtonEvent(0, false); Frame();
        }

        Frame(); Frame();
        if (targets.ContainsKey("倒计时") || local) throw new Exception("ET must hide the LT-only option");
        Click("LT");
        if (!local || countdown) throw new Exception("LT must start unchecked");
        Click("倒计时");
        if (!countdown) throw new Exception("LT countdown was not enabled");
        Click("ET");
        if (local || countdown || targets.ContainsKey("倒计时")) throw new Exception("ET retained an LT suffix");
        Click("LT");
        if (!local || countdown) throw new Exception("switching back to LT kept a stale countdown");
        Console.WriteLine("PASS S clock toggles ET / LT by mouse and resets the LT-only countdown on ET");
    }
}
