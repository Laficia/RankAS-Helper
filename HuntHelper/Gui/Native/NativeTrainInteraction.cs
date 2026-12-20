using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace HuntHelper.Gui.Native;

internal readonly record struct NativeToolbarSlot(string Key, Vector2 Position, float Width);

internal static class NativeTrainToolbar
{
    internal static IReadOnlyList<NativeToolbarSlot> Arrange(float width, bool finder, bool sRank = false)
    {
        var result = new List<NativeToolbarSlot>();
        float x = 0, y = 0;
        foreach (var (key, size) in new[] { ("finder", 72f), ("huntMap", 56f), ("recording", 88f), ("functions", 56f), ("more", 56f) })
        {
            if (key == "finder" && !finder) continue;
            if (x > 0 && x + size > width) { x = 0; y += 30; }
            result.Add(new(key, new(x, y), size)); x += size + 4;
        }
        if (sRank)
        {
            const float toggleWidth = 66;
            if (x + toggleWidth > width) y += 30;
            result.Add(new("leader", new(width - toggleWidth, y), toggleWidth));
        }
        return result;
    }
}

// A Sonar update can replace the active station between mouse down and click.
// Empty is a valid end-of-route key for undo. Null means no pending press.
internal sealed class NativeLeaderPress
{
    private NativeTrainAction action;
    private string? key;

    internal void Begin(NativeTrainAction button, string currentKey)
    {
        action = button;
        key = currentKey;
    }

    internal void Cancel() => key = null;

    internal string? Take(NativeTrainAction button, string? currentKey)
    {
        var pressed = key;
        Cancel();
        return action == button && pressed == currentKey ? pressed : null;
    }
}

// Keep both action groups on one row. Native fonts use 13 px Chinese glyphs.
// Tighten button insets and gutters before shortening any labels.
internal readonly record struct NativeLeaderButtons(float Width, string Clock, string Coords, string Copy, string Next,
    string Advance, float Padding, float Gap, float Inset, float ClockTextWidth)
{
    internal float ClockWidth => ClockTextWidth + Inset;
    internal float ReportWidth => 26 + Inset;
    internal float CoordsWidth => Coords.Length * 13 + Inset;
    internal float CopyWidth => Copy.Length * 13 + Inset;
    internal float NextWidth => Next.Length * 13 + Inset;
    internal float AdvanceWidth => Advance.Length * 13 + Inset;
    internal float ReportX => Padding + ClockWidth + Gap;
    internal float CoordsX => ReportX + ReportWidth + Gap;
    internal float AdvanceX => Width - Padding - AdvanceWidth;
    internal float NextX => AdvanceX - Gap - NextWidth;
    internal float CopyX => NextX - Gap - CopyWidth;

    internal static NativeLeaderButtons Arrange(float width, string clock)
    {
        var coords = "当前坐标";
        var copy = "复制车序";
        var next = "下一站";
        var advance = "击杀并推进";
        static int MeasureClock(string value)
        {
            int pixels = 0;
            foreach (var c in value) pixels += c is ' ' or ':' ? 4 : c < 128 ? 9 : 13;
            return pixels;
        }
        int time = MeasureClock(clock);
        int TextWidth() => time + (2 + coords.Length + copy.Length + next.Length + advance.Length) * 13;
        // Six button insets (min 14px), two outer margins and five gaps.
        var budget = width - 6 * 14 - 5 * 2 - 4;
        if (TextWidth() > budget)
        {
            var colon = clock.IndexOf(':');
            clock = colon >= 5 && colon + 2 < clock.Length
                ? string.Concat(clock.AsSpan(0, 3), clock.AsSpan(colon - 2, 5))
                : "开怪时间";
            time = MeasureClock(clock);
        }
        if (TextWidth() > budget) coords = "坐标";
        if (TextWidth() > budget) copy = "车序";
        if (TextWidth() > budget) next = "下站";
        if (TextWidth() > budget) advance = "推进";
        if (TextWidth() > budget) time = MeasureClock(clock = "时间");
        var space = width - TextWidth();
        var minInset = width >= 260 ? 14f : 8f;
        var gap = Math.Clamp(MathF.Floor((space - 6 * minInset) / 7), 2, 4);
        var padding = Math.Clamp(MathF.Floor((space - 6 * minInset - gap * 5) / 2), 2, 6);
        var inset = MathF.Min(22, MathF.Floor((space - padding * 2 - gap * 5) / 6));
        return new(width, clock, coords, copy, next, advance, padding, gap, inset, time);
    }
}

internal readonly record struct NativeLeaderLayout(float Width, bool HasCurrent, bool HasNotice, float StopsHeight)
{
    internal const float CallX = 2, CallWidth = 54, CallHeight = 24, StationX = 58;
    internal float ActionY => StopsHeight + 10;
    internal float NoticeY => ActionY + (HasCurrent ? 32 : 0);
    internal float Height => NoticeY + (HasNotice ? 32 : 0) + 2;

    // Reserve the column headers, a stacked row and the footer even with the tools open.
    internal static float Viewport(float content, float available) =>
        MathF.Min(content, MathF.Max(32, available - 74 - 52));
}

// Measure the name at its available width first, leaving a full click target
// beside it even when the trigger takes more than one line.
internal readonly record struct NativeLeaderTriggerLayout(float Width, float StationWidth, float StationHeight,
    float PersonWidth, float PersonHeight, bool ShowThanks)
{
    internal const float ButtonWidth = 76;
    private const float Gap = 6;
    internal static float Available(float width, bool showThanks) => width - (showThanks ? ButtonWidth + Gap : 0);
    private float AvailableWidth => Available(Width, ShowThanks);
    internal bool Inline => StationHeight <= 26 && PersonHeight <= 26 &&
        StationWidth + 8 + PersonWidth + 4 <= AvailableWidth;
    internal float X => Inline ? StationWidth + 8 : 0;
    internal float Y => Inline ? 0 : StationHeight;
    internal float TextWidth => MathF.Min(AvailableWidth - X, MathF.Max(16, PersonWidth + 4));
    internal float ButtonX => X + TextWidth + Gap;
    internal float LineHeight => MathF.Max(Inline ? StationHeight : 0, MathF.Max(PersonHeight, ShowThanks ? 28 : 22));
    internal float ButtonY => Y + (LineHeight - 28) / 2;
    internal float Height => Y + LineHeight;
}

internal static class NativeLeaderHints
{
    internal static string CurrentCall(TrainLeaderView view) =>
        string.IsNullOrWhiteSpace(view.CurrentCallPreview) ? TrainLeaderView.CurrentCall : view.CurrentCallPreview;

    // The game tooltip can run off-screen with a full multi-world train.
    // Wrap only at station boundaries and never alter the copied string.
    internal static string Route(string text)
    {
        if (text.Length == 0) return "暂无可复制的车序";
        const int limit = 31;
        if (text.Length <= limit) return text;
        var result = new System.Text.StringBuilder(text.Length);
        int start = 0;
        while (start + limit < text.Length)
        {
            int end = text.LastIndexOf('→', start + limit - 1, limit);
            if (end < start) end = text.IndexOf('→', start + limit);
            if (end < 0) break;
            result.Append(text, start, end + 1 - start).Append('\n');
            start = end + 1;
        }
        return result.Append(text, start, text.Length - start).ToString();
    }
}

// Use two separate text lines in narrow leader windows. The name remains the
// drag handle and the map keeps its independent click target.
internal readonly record struct NativeTrainRowLayout(float Width, bool Leader, bool InlineWorlds = false)
{
    internal bool Stacked => InlineWorlds ? Width < 500 : Leader && Width < 400;
    internal float Height => Stacked ? 46 : 34;
    internal float TextHeight => Stacked ? 21 : 28;
    internal float ActionWidth => InlineWorlds ? 46 : Stacked ? 52 : 58;
    internal float ActionStep => ActionWidth + (ShowWorld ? 6 : 2);
    internal float ActionX => Width - 3 * ActionStep - 32;
    internal float ActionOffset => Stacked ? 7 : 0;
    private float TextWidth => MathF.Max(72, ActionX - 8);
    internal bool ShowWorld => InlineWorlds && !Stacked;
    internal float WorldWidth => ShowWorld ? Math.Clamp(TextWidth * .23f, 70, 98) : 0;
    internal float WorldX => NameWidth + 12;
    internal float MapWidth => Stacked ? TextWidth : Math.Clamp(TextWidth * (ShowWorld ? .36f : .44f), 42, 148);
    internal float NameWidth => Stacked ? TextWidth : MathF.Max(32, TextWidth - MapWidth - 8 - (ShowWorld ? WorldWidth + 8 : 0));
    internal float MapX => Stacked ? 4 : WorldX + (ShowWorld ? WorldWidth + 8 : 0);
    internal float MapOffset => Stacked ? TextHeight : 0;
}

/// <summary>One left press becomes either a release click or a drag, never both.</summary>
internal sealed class NativePressGesture(Func<long>? clock = null)
{
    private readonly Func<long> now = clock ?? (() => Environment.TickCount64);
    private Vector2 origin;
    private bool pressed;
    private bool moved;
    private long started;
    private int holdMilliseconds;
    internal bool Held => pressed && now() - started >= holdMilliseconds;
    internal bool Dragging { get; private set; }
    internal void Begin(Vector2 pointer, int hold = 0)
    { origin = pointer; pressed = true; moved = Dragging = false; started = now(); holdMilliseconds = hold; }
    internal void Move(Vector2 pointer)
    {
        if (!pressed) return;
        moved |= Vector2.DistanceSquared(pointer, origin) >= 36;
        Dragging |= moved && Held;
    }
    internal bool Release(Vector2 pointer, bool inside, bool clickAfterHold = true)
    {
        if (!pressed) return false;
        Move(pointer);
        var click = inside && !moved && !Dragging && (clickAfterHold || !Held);
        pressed = false;
        return click;
    }
    internal void Cancel() { pressed = moved = Dragging = false; }
}

internal readonly record struct NativeMenuChoice(string Label, NativeTrainRequest Request);

internal static class NativeTrainMenus
{
    internal static IReadOnlyList<NativeMenuChoice> Row(uint world, string key, bool sRank = false, bool hasTrigger = false)
    {
        var items = new List<NativeMenuChoice>(4);
        if (sRank) items.Add(new(hasTrigger ? "修改触发人" : "填写触发人", new(NativeTrainAction.EditTrigger, world, key)));
        else items.Add(new("选择", new(NativeTrainAction.SelectOnly, world, key)));
        items.Add(new("上移", new(NativeTrainAction.RowUp, world, key)));
        items.Add(new("下移", new(NativeTrainAction.RowDown, world, key)));
        items.Add(new("删除记录", new(NativeTrainAction.RemoveRow, world, key)));
        return items;
    }
    internal static IReadOnlyList<NativeMenuChoice> SAllFilter(uint world, IReadOnlyList<NativeTrainTab> filters) =>
        filters.Select(f => new NativeMenuChoice((f.Selected ? "✓ " : "") + f.Text, new(NativeTrainAction.AllFilter, world, f.Id.ToString()))).ToArray();
    internal static IReadOnlyList<NativeMenuChoice> Map(uint world, string key) => [
        new("打开地图", new(NativeTrainAction.Map, world, key)),
        new("发送坐标", new(NativeTrainAction.Coordinates, world, key)),
    ];
    internal static IReadOnlyList<NativeMenuChoice> Tab(uint world, uint id, bool server) => server ? [
        new("选择", new(NativeTrainAction.World, id)),
        new("向左移动", new(NativeTrainAction.ShiftWorld, world, id.ToString())),
        new("向右移动", new(NativeTrainAction.ShiftWorld, world, id.ToString(), Value: true)),
        new("删除区服记录", new(NativeTrainAction.DeleteWorld, world, id.ToString())),
    ] : [
        new("选择", new(NativeTrainAction.Version, world, id.ToString())),
        new("向左移动", new(NativeTrainAction.ShiftVersion, world, id.ToString())),
        new("向右移动", new(NativeTrainAction.ShiftVersion, world, id.ToString(), Value: true)),
        new("清空此标签", new(NativeTrainAction.ClearVersion, world, id.ToString())),
    ];
}

internal static class NativeDragGeometry
{
    // KamiToolKit NodeBase.Bounds is local. Native mouse events are in screen pixels.
    internal static bool Contains(Vector2 pointer, Vector2 screenPosition, Vector2 localSize, float scale) =>
        pointer.X >= screenPosition.X && pointer.Y >= screenPosition.Y &&
        pointer.X <= screenPosition.X + localSize.X * scale && pointer.Y <= screenPosition.Y + localSize.Y * scale;
    internal static bool After(Vector2 pointer, Vector2 screenPosition, Vector2 localSize, float scale, bool vertical) =>
        vertical ? pointer.Y > screenPosition.Y + localSize.Y * scale / 2 : pointer.X > screenPosition.X + localSize.X * scale / 2;
    internal static int ScrollDirection(Vector2 pointer, Vector2 screenPosition, Vector2 localSize, float scale)
    {
        if (!Contains(pointer, screenPosition, localSize, scale)) return 0;
        if (pointer.Y < screenPosition.Y + 20 * scale) return -1;
        if (pointer.Y > screenPosition.Y + (localSize.Y - 20) * scale) return 1;
        return 0;
    }
}
