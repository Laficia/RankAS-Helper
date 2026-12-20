using Dalamud.Bindings.ImGui;
using HuntHelper.Gui.Native;
using System;
using System.Numerics;

namespace HuntHelper.Gui;

/// <summary>Compact S train controls. The caller dispatches actions after the table has finished drawing.</summary>
internal static class CompactTrainLeader
{
    internal static (Vector2 Size, Vector2 Position)? ExpandedBounds(Vector2 size, Vector2 position, float scale)
    {
        static Vector2 Floor(Vector2 v) => new(MathF.Floor(v.X), MathF.Floor(v.Y));
        var initial = new Vector2(520, 300);
        if (size != initial && size != Floor(initial * scale)) return null;
        var target = Floor(HuntTrainWindowLayout.ClampSize(new(size.X, 560 * scale), scale));
        if (target.Y <= size.Y || target.X != size.X) return null;
        var viewport = ImGui.GetMainViewport();
        var margin = new Vector2(8 * scale);
        var minimum = viewport.WorkPos + margin;
        var maximum = Vector2.Max(minimum, viewport.WorkPos + viewport.WorkSize - target - margin);
        return (target, Floor(Vector2.Clamp(position, minimum, maximum)));
    }

    internal static float ToggleWidth(float scale) =>
        MathF.Ceiling(ImGui.CalcTextSize("带车模式").X + 46 * scale);

    internal static bool Toggle(bool enabled, float scale, Vector2 size)
    {
        var theme = new TrainTheme(TrainButtonTone.Neutral);
        ImGui.PushStyleVar(ImGuiStyleVar.ButtonTextAlign, new Vector2(1, .5f));
        var clicked = theme.Button("带车模式###STrainLeader", size);
        ImGui.PopStyleVar();
        // A small switch at the left edge shows the state without changing the label.
        var track = new Vector2(24, 13) * scale;
        var start = ImGui.GetItemRectMin() + new Vector2(8 * scale, MathF.Floor((size.Y - track.Y) / 2));
        var draw = ImGui.GetWindowDrawList();
        var fill = enabled ? ImGui.GetColorU32(ImGuiCol.ButtonHovered) : ImGui.GetColorU32(ImGuiCol.TextDisabled, .45f);
        draw.AddRectFilled(start, start + track, fill, track.Y / 2);
        var radius = track.Y / 2 - 2 * scale;
        var knob = new Vector2(enabled ? start.X + track.X - track.Y / 2 : start.X + track.Y / 2, start.Y + track.Y / 2);
        draw.AddCircleFilled(knob, radius, ImGui.GetColorU32(ImGuiCol.Text));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(enabled ? "关闭带车模式" : "按 S 怪车序带车");
        return clicked;
    }

    // The clock editor is shared by the compact and native train windows.
    internal static void DrawTimeMode(ref bool local, ref bool countdown, Action<string, Vector2>? observe = null)
    {
        if (ImGui.RadioButton("ET", !local)) local = false;
        Observe("ET");
        ImGui.SameLine();
        if (ImGui.RadioButton("LT", local)) local = true;
        Observe("LT");
        if (!local)
        {
            countdown = false;
            return;
        }
        ImGui.SameLine();
        ImGui.Checkbox("倒计时", ref countdown);
        Observe("倒计时");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("报时附加「开始倒计时」，不会启动游戏倒计时");

        void Observe(string id) => observe?.Invoke(id, (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2);
    }

    internal static NativeTrainAction? Draw(TrainLeaderView view, float scale,
        Action<NativeTrainAction, Vector2, Vector2>? observe = null, Func<IDisposable>? copyFont = null, bool compact = true)
    {
        if (!view.Enabled) return null;
        // If Sonar advances the train while the mouse is held, the release belongs to the old stop.
        ImGui.PushID(view.CurrentKey);
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, (compact ? new Vector2(8, 6) : new Vector2(12, 10)) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, (compact ? new Vector2(6, 4) : new Vector2(8, 7)) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, (compact ? new Vector2(6, 4) : new Vector2(8, 5)) * scale);
        NativeTrainAction? action = null;
        if (ImGui.BeginTable("##STrainLeaderPanel", 1, ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings))
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ImGuiCol.FrameBg, .52f));
            if (view.CurrentKey.Length > 0)
            {
                if (view.TotalStations > 0 && view.CurrentStation > 0)
                    DrawStationProgress(view, scale);
                action = DrawStops(view, scale, observe, compact);
                ImGui.Separator();
                DrawActions();
            }
            else ImGui.TextUnformatted(view.Current);
            if (view.Feedback.Length > 0)
            {
                ImGui.PushTextWrapPos(0);
                ImGui.TextUnformatted(view.Feedback);
                ImGui.PopTextWrapPos();
            }
            if (view.CanUndo)
            {
                var gap = ImGui.GetStyle().ItemSpacing.X;
                if (view.Feedback.Length > 0 && ImGui.GetItemRectSize().X + gap + Width("撤回") <= ImGui.GetContentRegionAvail().X)
                    ImGui.SameLine();
                Button(NativeTrainAction.LeaderUndo, "撤回", "撤回上次推进");
            }
            ImGui.EndTable();
        }
        ImGui.PopStyleVar(3);
        ImGui.PopID();
        return action;

        static float Width(string text) => MathF.Ceiling(ImGui.CalcTextSize(text).X + 2 * ImGui.GetStyle().FramePadding.X);

        void Button(NativeTrainAction id, string label, string hint, float width = 0, bool accent = false,
            bool enabled = true, float textScale = 1)
        {
            var theme = new TrainTheme(accent ? TrainButtonTone.Accent : TrainButtonTone.Ghost);
            if (!enabled) ImGui.BeginDisabled();
            var size = new Vector2(width, MathF.Max((compact ? 24 : 28) * scale, ImGui.GetFrameHeight()));
            if (textScale >= 1 && id != NativeTrainAction.LeaderCopy)
            {
                if (theme.Button(label, size)) action = id;
            }
            else
            {
                // Do not use Button's inner text clip for 复制车序. At fractional font sizes
                // Chinese strokes may extend beyond the nominal advance of the first glyph.
                ImGui.PushID((int)id);
                if (theme.Button("##Action", size)) action = id;
                var box = ImGui.GetItemRectSize();
                using var glyphs = id == NativeTrainAction.LeaderCopy ? copyFont?.Invoke() : null;
                var measured = ImGui.CalcTextSize(label);
                var fit = MathF.Min(textScale, MathF.Max(1, box.X - 4) / MathF.Max(1, measured.X));
                fit = MathF.Min(fit, MathF.Max(1, box.Y - 4) / MathF.Max(1, measured.Y));
                var origin = ImGui.GetItemRectMin() + (box - measured * fit) * .5f;
                var pos = new Vector2(MathF.Round(origin.X), MathF.Round(origin.Y));
                ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize() * fit,
                    pos, theme.LabelColor, label, 0);
                ImGui.PopID();
            }
            if (!enabled) ImGui.EndDisabled();
            if (id == NativeTrainAction.LeaderAdvance && view.CanUndo && ImGui.IsItemClicked(ImGuiMouseButton.Right))
                action = NativeTrainAction.LeaderUndo;
            observe?.Invoke(id, ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(Preview(view, id, hint));
        }

        void DrawActions()
        {
            var width = MathF.Floor(ImGui.GetContentRegionAvail().X);
            var right = ImGui.GetCursorPosX() + width;
            var clock = view.Clock;
            var coords = "当前坐标";
            const string copy = "复制车序";
            var next = "下一站";
            var advance = "击杀并推进";
            static float Measure(string label) => MathF.Ceiling(ImGui.CalcTextSize(label).X);
            var clockWidth = Measure(clock);
            var reportWidth = Measure("报时");
            var coordsWidth = Measure(coords);
            var copyWidth = Measure(copy) + 2;
            var nextWidth = Measure(next);
            var advanceWidth = Measure(advance);
            float Total() => clockWidth + reportWidth + coordsWidth + copyWidth + nextWidth + advanceWidth;

            // Five pairs of horizontal insets and four gaps. Keep the full labels whenever
            // tighter spacing is sufficient. Leave any extra space between the groups.
            var minimum = Math.Clamp(MathF.Floor(3 * scale), 2, 4);
            float budget = width - 17 * minimum;
            if (Total() > budget)
            {
                clock = ShortClock(clock);
                clockWidth = Measure(clock);
            }
            if (Total() > budget) coordsWidth = Measure(coords = "坐标");
            if (Total() > budget) advanceWidth = Measure(advance = "击杀推进");
            if (Total() > budget) clockWidth = Measure(clock = "时间");
            if (Total() > budget) advanceWidth = Measure(advance = "推进");
            if (Total() > budget) nextWidth = Measure(next = "下站");

            var spacing = Math.Clamp(MathF.Floor((width - Total()) / 17), minimum,
                MathF.Max(minimum, MathF.Floor(ImGui.GetStyle().ItemSpacing.X)));
            var factor = Math.Clamp((width - 17 * spacing) / Total(), 0, 1);
            float Fit(float textWidth) => MathF.Floor(textWidth * factor) + 2 * spacing;
            var groupWidth = Fit(copyWidth) + Fit(nextWidth) + Fit(advanceWidth) + 2 * spacing;
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(spacing, ImGui.GetStyle().FramePadding.Y));
            Button(NativeTrainAction.LeaderTime, clock, view.Clock + "\n设置 ET 或 LT 开怪时间，可附 LT 倒计时",
                Fit(clockWidth), textScale: factor);
            ImGui.SameLine(0, spacing);
            Button(NativeTrainAction.LeaderReport, "报时", view.CanReport ? "发送本站报时" : "暂时无法报时",
                Fit(reportWidth), enabled: view.CanReport, textScale: factor);
            ImGui.SameLine(0, spacing);
            Button(NativeTrainAction.LeaderCoords, coords, view.CanReport ? "发送当前站的坐标宏（预录狭缝自动用芒果点位宏）" : "暂时无法发送坐标",
                Fit(coordsWidth), enabled: view.CanReport, textScale: factor);
            ImGui.SameLine(0, spacing);
            ImGui.SetCursorPosX(right - groupWidth);
            Button(NativeTrainAction.LeaderCopy, copy, "复制剩余车序", Fit(copyWidth), textScale: factor);
            ImGui.SameLine(0, spacing);
            Button(NativeTrainAction.LeaderNext, next, view.CanNext ? "发送下一站的 S 预设宏，保留当前站" : "暂时无法发送下一站",
                Fit(nextWidth), enabled: view.CanNext, textScale: factor);
            ImGui.SameLine(0, spacing);
            Button(NativeTrainAction.LeaderAdvance, advance,
                view.CanUndo ? "左键：标记当前站死亡并切换到下一站\n右键：撤回上次推进" : "标记当前站死亡并切换到下一站（推进后可右键撤回）",
                Fit(advanceWidth), accent: true, textScale: factor);
            ImGui.PopStyleVar();
        }
    }

    internal static string ShortClock(string clock)
    {
        // Even when the date / converted time no longer fits, keep the chosen time zone.
        var colon = clock.IndexOf(':');
        if (colon < 5 || colon + 2 >= clock.Length) return "开怪时间";
        return string.Concat(clock.AsSpan(0, 3), clock.AsSpan(colon - 2, 5));
    }

    internal static string Preview(TrainLeaderView view, NativeTrainAction action, string hint) => action switch
    {
        NativeTrainAction.LeaderCall => view.CurrentCallPreview.Length > 0 ? view.CurrentCallPreview : TrainLeaderView.CurrentCall,
        NativeTrainAction.LeaderCopy when view.RoutePreview.Length > 0 => view.RoutePreview,
        NativeTrainAction.LeaderReport when view.ReportPreview.Length > 0 => view.ReportPreview,
        NativeTrainAction.LeaderCoords when view.CurrentCoordsPreview.Length > 0 => view.CurrentCoordsPreview,
        NativeTrainAction.LeaderNext when view.NextPreview.Length > 0 => view.NextPreview,
        NativeTrainAction.LeaderThank when view.ThanksPreview.Length > 0 => view.ThanksPreview,
        _ => hint,
    };

    private static void ShowTooltip(string text)
    {
        ImGui.BeginTooltip();
        var viewport = ImGui.GetMainViewport().WorkSize - 2 * ImGui.GetStyle().WindowPadding - new Vector2(16);
        var width = Math.Max(1, Math.Min(ImGui.GetFontSize() * 34, viewport.X));
        if (width < viewport.X && ImGui.CalcTextSize(text, wrapWidth: width).Y > viewport.Y)
            width = viewport.X;
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    private static void DrawStationProgress(TrainLeaderView view, float scale)
    {
        var total = view.TotalStations;
        var current = Math.Clamp(view.CurrentStation, 1, total);
        var text = TrainTheme.Color(ImGuiCol.Text);
        var muted = Vector4.Lerp(text, TrainTheme.Color(ImGuiCol.TextDisabled), .45f);
        var caption = $"第 {current} / {total} 站";
        var start = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail().X;
        var line = ImGui.GetTextLineHeight();
        var captionW = ImGui.CalcTextSize(caption).X;
        ImGui.TextColored(muted, caption);

        // Draw compact capsule progress dots on the right if there is room.
        var slots = Math.Min(total, 12);
        var activeSlot = total <= 12
            ? current - 1
            : Math.Clamp((int)MathF.Floor((current - 1) * (float)slots / total), 0, slots - 1);
        var doneSlots = total <= 12
            ? Math.Clamp(view.CompletedStations, 0, total)
            : Math.Clamp((int)MathF.Floor(view.CompletedStations * (float)slots / total), 0, slots);
        var dotW = 7f * scale;
        var activeW = 15f * scale;
        var dotH = MathF.Max(4f, MathF.Round(5f * scale));
        var dotGap = 4f * scale;
        var dotsW = (slots - 1) * dotW + activeW + (slots - 1) * dotGap;
        if (avail < captionW + dotsW + 10 * scale) return;

        var draw = ImGui.GetWindowDrawList();
        var x = start.X + avail - dotsW;
        var y = start.Y + MathF.Floor((line - dotH) / 2);
        var activeCol = ImGui.GetColorU32(ImGuiCol.ButtonHovered);
        var doneCol = ImGui.GetColorU32(Vector4.Lerp(TrainTheme.Color(ImGuiCol.TextDisabled), TrainTheme.Color(ImGuiCol.FrameBg), .25f));
        var pendingCol = ImGui.GetColorU32(TrainTheme.Color(ImGuiCol.TextDisabled) with { W = .32f });
        for (int i = 0; i < slots; i++)
        {
            var w = i == activeSlot ? activeW : dotW;
            var col = i == activeSlot ? activeCol : i < doneSlots ? doneCol : pendingCol;
            draw.AddRectFilled(new(x, y), new(x + w, y + dotH), col, dotH / 2);
            x += w + dotGap;
        }
    }

    private static NativeTrainAction? DrawStops(TrainLeaderView view, float scale, Action<NativeTrainAction, Vector2, Vector2>? observe, bool compact)
    {
        NativeTrainAction? clicked = null;
        var text = TrainTheme.Color(ImGuiCol.Text);
        var secondary = Vector4.Lerp(text, TrainTheme.Color(ImGuiCol.TextDisabled), .36f);
        var accent = Vector4.Lerp(text, TrainTheme.Color(ImGuiCol.CheckMark), .5f);
        var gap = ImGui.GetStyle().ItemSpacing;
        var line = ImGui.GetTextLineHeight();
        var countdownScale = compact ? 1.36f : 1.45f;
        var timerLabel = view.StartsCountdown ? "距倒计时" : "距开怪";
        var timerWidth = MathF.Max(ImGui.CalcTextSize(timerLabel).X, ImGui.CalcTextSize(view.Countdown).X * countdownScale) + 15 * scale;
        var width = ImGui.GetContentRegionAvail().X;
        var side = width >= timerWidth + 11 * ImGui.GetFontSize();
        var end = ImGui.GetCursorPosX() + width;
        var stopEnd = side ? end - timerWidth - gap.X : end;
        ImGui.BeginGroup();
        Station("当前站", view.Current, view.CurrentTrigger, accent, text, true);
        Station("下一站", view.Next, view.NextTrigger, secondary, secondary);
        ImGui.EndGroup();
        if (side)
        {
            ImGui.SameLine();
            ImGui.SetCursorPosX(end - timerWidth);
        }
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        if (side) draw.AddLine(origin, origin + new Vector2(0, line * 2 + gap.Y), ImGui.GetColorU32(ImGuiCol.Separator));
        var center = origin.X + timerWidth / 2 + (side ? 3 * scale : 0);
        draw.AddText(new(center - ImGui.CalcTextSize(timerLabel).X / 2, origin.Y), ImGui.GetColorU32(secondary), timerLabel);
        var countdownColor = Vector4.Lerp(text, TrainTheme.Color(ImGuiCol.PlotHistogram), .65f);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize() * countdownScale,
            new(center - ImGui.CalcTextSize(view.Countdown).X * (countdownScale * .5f), origin.Y + line + scale),
            ImGui.GetColorU32(countdownColor), view.Countdown, 0);
        ImGui.Dummy(new(timerWidth, (1 + countdownScale) * line + scale));
        return clicked;

        void Station(string label, string value, string trigger, Vector4 labelColor, Vector4 valueColor, bool current = false)
        {
            var left = ImGui.GetCursorPosX();
            if (current)
            {
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(4, 1) * scale);
                ImGui.BeginDisabled(!view.CanReport);
                if (new TrainTheme(TrainButtonTone.Row).Button(label, new(0, line + 2 * scale)))
                    clicked = NativeTrainAction.LeaderCall;
                ImGui.EndDisabled();
                ImGui.PopStyleVar();
                observe?.Invoke(NativeTrainAction.LeaderCall, ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(Preview(view, NativeTrainAction.LeaderCall, TrainLeaderView.CurrentCall));
            }
            else
            {
                ImGui.SetCursorPosX(left + 4 * scale);
                ImGui.TextColored(labelColor, label);
            }
            ImGui.SameLine(0, gap.X + (current ? 0 : 4 * scale));
            var start = ImGui.GetCursorPosX();
            ImGui.PushStyleColor(ImGuiCol.Text, valueColor);
            ImGui.PushTextWrapPos(stopEnd);
            ImGui.TextUnformatted(value);
            ImGui.PopStyleColor();
            ImGui.PopTextWrapPos();
            if (trigger.Length == 0) return;

            var iconSpace = line + 3 * scale;
            var thankWidth = MathF.Ceiling(ImGui.CalcTextSize("感谢触发").X + 10 * scale);
            var required = iconSpace + ImGui.CalcTextSize(trigger).X + (current ? gap.X + thankWidth : 0);
            if (start + ImGui.GetItemRectSize().X + gap.X + required <= stopEnd) ImGui.SameLine();
            else ImGui.SetCursorPosX(start + required <= stopEnd ? start : left);
            var triggerX = ImGui.GetCursorPosX();
            CompactTrainTable.TriggerIcon(ImGui.GetCursorScreenPos(), line, ImGui.GetColorU32(accent));
            ImGui.SetCursorPosX(triggerX + iconSpace);
            ImGui.PushStyleColor(ImGuiCol.Text, accent);
            ImGui.PushTextWrapPos(stopEnd);
            ImGui.TextUnformatted(trigger);
            ImGui.PopTextWrapPos();
            ImGui.PopStyleColor();
            if (!current) return;

            if (triggerX + required <= stopEnd) ImGui.SameLine();
            else ImGui.SetCursorPosX(triggerX);
            var theme = new TrainTheme(view.CanThank ? TrainButtonTone.Row : TrainButtonTone.Neutral);
            // A trigger can be edited while a click is held without changing the station.
            ImGui.PushID(trigger);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(5, 1) * scale);
            ImGui.BeginDisabled(!view.CanThank);
            if (theme.Button("感谢触发", new(thankWidth, line + 2 * scale))) clicked = NativeTrainAction.LeaderThank;
            ImGui.EndDisabled();
            ImGui.PopStyleVar();
            ImGui.PopID();
            observe?.Invoke(NativeTrainAction.LeaderThank, ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ShowTooltip(Preview(view, NativeTrainAction.LeaderThank, "感谢当前站触发人"));
        }
    }
}
