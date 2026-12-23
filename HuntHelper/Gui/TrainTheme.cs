using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace HuntHelper.Gui;

internal enum TrainButtonTone { Accent, Neutral, Row, Ghost, Action }

internal readonly struct TrainTheme
{
    private readonly Vector4 normal;
    private readonly Vector4 hovered;
    private readonly Vector4 active;
    private readonly Vector4 text;

    internal TrainTheme(TrainButtonTone tone)
    {
        normal = ButtonColor(tone, ImGuiCol.FrameBg, ImGuiCol.Button);
        hovered = ButtonColor(tone, ImGuiCol.FrameBgHovered, ImGuiCol.ButtonHovered);
        active = ButtonColor(tone, ImGuiCol.FrameBgActive, ImGuiCol.ButtonActive);
        text = LegibleText(normal);
        if (tone == TrainButtonTone.Ghost)
        {
            // Quiet secondary controls: a subtle frame that lights up with the theme accent on hover.
            hovered = Color(ImGuiCol.ButtonHovered);
            active = Color(ImGuiCol.ButtonActive);
            text = Vector4.Lerp(text, Color(ImGuiCol.TextDisabled), .15f);
        }
        else if (tone == TrainButtonTone.Action)
        {
            // Row action buttons: solid enough to clearly stand apart from disabled buttons, lighting up on hover.
            hovered = Color(ImGuiCol.ButtonHovered);
            active = Color(ImGuiCol.ButtonActive);
        }
    }

    private TrainTheme(Vector4 normal, Vector4 hovered, Vector4 active, Vector4? label = null)
    {
        this.normal = normal;
        this.hovered = hovered;
        this.active = active;
        text = label ?? LegibleText(normal);
    }

    // Fixed status hues. They are only used for state (killed / recording / waiting), never for chrome.
    internal static readonly Vector4 Danger = new(.89f, .40f, .37f, 1);
    internal static readonly Vector4 Success = new(.38f, .77f, .51f, 1);
    internal static readonly Vector4 Warning = new(.90f, .68f, .32f, 1);

    /// <summary>A frame-colored control tinted toward a status hue, e.g. the live recording button.</summary>
    internal static TrainTheme Tinted(Vector4 tint, float amount)
    {
        var frame = Color(ImGuiCol.FrameBg);
        frame.W = 1;
        return new(Vector4.Lerp(frame, tint, amount), Vector4.Lerp(frame, tint, Math.Min(1, amount + .15f)),
            Vector4.Lerp(frame, tint, Math.Min(1, amount + .3f)));
    }

    /// <summary>The same control with a different hover color, e.g. a destructive action.</summary>
    internal TrainTheme WithHover(Vector4 color) => new(normal, color, Vector4.Lerp(color, active, .35f), text);

    /// <summary>A borderless text tab; the selected tab is drawn with full-strength text.</summary>
    internal static TrainTheme Tab(bool selected)
    {
        var frame = Color(ImGuiCol.FrameBg);
        var label = Color(ImGuiCol.Text);
        return new(frame with { W = 0 }, frame with { W = frame.W * .6f }, frame,
            selected ? label : Vector4.Lerp(label, Color(ImGuiCol.TextDisabled), .55f));
    }

    internal static uint Muted(float amount = .33f) =>
        ImGui.GetColorU32(Vector4.Lerp(Color(ImGuiCol.Text), Color(ImGuiCol.TextDisabled), amount));

    internal static unsafe Vector4 Color(ImGuiCol color) => *ImGui.GetStyleColorVec4(color);
    internal uint LabelColor => ImGui.GetColorU32(text);

    internal static bool NativeSurfaceActive { get; private set; }
    internal static int NativeGameTheme { get; private set; } = -1;
    internal static bool NativeLightSurface { get; private set; }

    internal static void SetNativeSurface(bool active, int gameThemeType, bool lightGameTheme)
    {
        NativeSurfaceActive = active;
        NativeGameTheme = gameThemeType;
        NativeLightSurface = lightGameTheme;
    }

    internal static void DrawSectionHeader(string title, float scale, string rightHint = "")
    {
        var draw = ImGui.GetWindowDrawList();
        var accent = NativeSurfaceActive && NativeLightSurface
            ? new Vector4(.46f, .31f, .07f, 1f)
            : Vector4.Lerp(Color(ImGuiCol.Text), Color(ImGuiCol.ButtonHovered), .55f);
        var pos = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail().X;
        var textSize = ImGui.CalcTextSize(title);
        var hintWidth = rightHint.Length > 0 ? ImGui.CalcTextSize(rightHint).X : 0f;
        var lineY = MathF.Floor(pos.Y + textSize.Y * .55f);

        ImGui.PushStyleColor(ImGuiCol.Text, accent);
        ImGui.TextUnformatted(title);
        ImGui.PopStyleColor();

        var lineStart = pos.X + textSize.X + 8f * scale;
        var lineEnd = rightHint.Length > 0 ? pos.X + avail - hintWidth - 8f * scale : pos.X + avail;
        if (lineEnd > lineStart + 12f * scale)
        {
            var lineColor = Color(ImGuiCol.Separator) with { W = MathF.Max(Color(ImGuiCol.Separator).W * .55f, .22f) };
            draw.AddLine(new(lineStart, lineY), new(lineEnd, lineY), ImGui.GetColorU32(lineColor), 1f);
        }
        if (rightHint.Length > 0 && avail > textSize.X + hintWidth + 16f * scale)
        {
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - hintWidth));
            ImGui.TextDisabled(rightHint);
        }
    }

    internal static bool UnderlineTab(string label, bool selected, float scale)
    {
        var tone = Tab(selected);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f, 4f) * scale);
        var clicked = tone.Button(label);
        ImGui.PopStyleVar();
        if (selected)
        {
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var bar = NativeSurfaceActive && NativeLightSurface
                ? new Vector4(.78f, .57f, .16f, 1f)
                : Color(ImGuiCol.ButtonHovered) with { W = 1f };
            ImGui.GetWindowDrawList().AddRectFilled(
                new(min.X + 2f * scale, max.Y - 2f * scale),
                new(max.X - 2f * scale, max.Y),
                ImGui.GetColorU32(bar), 1f * scale);
        }
        return clicked;
    }

    internal static NativeSurfaceStyle NativeSurface(float scale) => new(scale);

    internal readonly ref struct NativeSurfaceStyle
    {
        private readonly int colorsPushed;

        internal NativeSurfaceStyle(float scale)
        {
            var count = 0;
            void Push(ImGuiCol col, Vector4 color)
            {
                ImGui.PushStyleColor(col, color);
                count++;
            }
            if (!NativeSurfaceActive) { colorsPushed = 0; return; }

            // Match the active FFXIV native UI theme so shared ImGui tools & MapUI blend seamlessly.
            if (NativeLightSurface)
            {
                // Clear White / Classic Light
                Push(ImGuiCol.WindowBg, new(.87f, .88f, .90f, .95f));
                Push(ImGuiCol.ChildBg, new(.94f, .95f, .97f, .78f));
                Push(ImGuiCol.PopupBg, new(.92f, .93f, .95f, .98f));
                Push(ImGuiCol.Border, new(.48f, .50f, .54f, .72f));
                Push(ImGuiCol.TitleBg, new(.82f, .83f, .86f, .96f));
                Push(ImGuiCol.TitleBgActive, new(.91f, .92f, .94f, .98f));
                Push(ImGuiCol.Text, new(.24f, .19f, .15f, 1f));
                Push(ImGuiCol.TextDisabled, new(.45f, .41f, .38f, 1f));
                Push(ImGuiCol.FrameBg, new(.78f, .79f, .82f, .86f));
                Push(ImGuiCol.FrameBgHovered, new(.70f, .72f, .76f, .92f));
                Push(ImGuiCol.FrameBgActive, new(.64f, .66f, .71f, .96f));
                Push(ImGuiCol.Button, new(.54f, .46f, .28f, .92f));
                Push(ImGuiCol.ButtonHovered, new(.64f, .54f, .32f, .96f));
                Push(ImGuiCol.ButtonActive, new(.48f, .39f, .22f, 1f));
                Push(ImGuiCol.CheckMark, new(.88f, .66f, .16f, 1f));
                Push(ImGuiCol.SliderGrab, new(.76f, .56f, .16f, 1f));
                Push(ImGuiCol.SliderGrabActive, new(.86f, .65f, .20f, 1f));
                Push(ImGuiCol.Header, new(.86f, .72f, .34f, .38f));
                Push(ImGuiCol.HeaderHovered, new(.86f, .72f, .34f, .52f));
                Push(ImGuiCol.HeaderActive, new(.82f, .65f, .25f, .65f));
                Push(ImGuiCol.Separator, new(.50f, .48f, .45f, .55f));
                Push(ImGuiCol.Tab, new(.56f, .57f, .61f, .90f));
                Push(ImGuiCol.TabHovered, new(.66f, .67f, .71f, .95f));
                Push(ImGuiCol.TabActive, new(.92f, .93f, .95f, .98f));
                Push(ImGuiCol.TableHeaderBg, new(.46f, .48f, .52f, .82f));
            }
            else if (NativeGameTheme == 2)
            {
                // Clear Blue
                Push(ImGuiCol.WindowBg, new(.10f, .18f, .31f, .94f));
                Push(ImGuiCol.ChildBg, new(.06f, .12f, .22f, .72f));
                Push(ImGuiCol.PopupBg, new(.09f, .16f, .28f, .97f));
                Push(ImGuiCol.Border, new(.42f, .62f, .86f, .62f));
                Push(ImGuiCol.TitleBg, new(.12f, .21f, .36f, .96f));
                Push(ImGuiCol.TitleBgActive, new(.18f, .31f, .50f, .98f));
                Push(ImGuiCol.Text, new(.94f, .97f, 1f, 1f));
                Push(ImGuiCol.TextDisabled, new(.64f, .76f, .90f, 1f));
                Push(ImGuiCol.FrameBg, new(.15f, .26f, .42f, .86f));
                Push(ImGuiCol.FrameBgHovered, new(.22f, .36f, .56f, .92f));
                Push(ImGuiCol.FrameBgActive, new(.26f, .42f, .64f, .96f));
                Push(ImGuiCol.Button, new(.24f, .40f, .64f, .94f));
                Push(ImGuiCol.ButtonHovered, new(.32f, .50f, .76f, .98f));
                Push(ImGuiCol.ButtonActive, new(.20f, .35f, .56f, 1f));
                Push(ImGuiCol.CheckMark, new(.95f, .80f, .38f, 1f));
                Push(ImGuiCol.Separator, new(.46f, .68f, .92f, .45f));
            }
            else
            {
                // Classic Dark / Clear Green dark family
                Push(ImGuiCol.WindowBg, new(.15f, .15f, .16f, .95f));
                Push(ImGuiCol.ChildBg, new(.09f, .09f, .10f, .75f));
                Push(ImGuiCol.PopupBg, new(.14f, .14f, .15f, .98f));
                Push(ImGuiCol.Border, new(.46f, .42f, .34f, .72f));
                Push(ImGuiCol.TitleBg, new(.19f, .19f, .20f, .96f));
                Push(ImGuiCol.TitleBgActive, new(.25f, .24f, .22f, .98f));
                Push(ImGuiCol.Text, new(.93f, .90f, .84f, 1f));
                Push(ImGuiCol.TextDisabled, new(.66f, .63f, .58f, 1f));
                Push(ImGuiCol.FrameBg, new(.24f, .24f, .26f, .88f));
                Push(ImGuiCol.FrameBgHovered, new(.31f, .30f, .32f, .94f));
                Push(ImGuiCol.FrameBgActive, new(.36f, .34f, .30f, .98f));
                Push(ImGuiCol.Button, new(.42f, .36f, .24f, .92f));
                Push(ImGuiCol.ButtonHovered, new(.54f, .46f, .30f, .96f));
                Push(ImGuiCol.ButtonActive, new(.38f, .31f, .19f, 1f));
                Push(ImGuiCol.CheckMark, new(.92f, .76f, .36f, 1f));
                Push(ImGuiCol.Separator, new(.66f, .58f, .42f, .42f));
            }
            colorsPushed = count;
        }

        public void Dispose()
        {
            if (colorsPushed > 0) ImGui.PopStyleColor(colorsPushed);
        }
    }

    // A train window and the small tools it opens use the same geometry. Resolve every
    // color from the active Dalamud theme and leave other plugins' style stacks intact.
    internal static WindowStyle Polish(float scale) => new(scale);

    /// <summary>Shared window background alpha (0.15..1.0) applied across all A/S/tool/floating windows without affecting borders.</summary>
    internal static float SharedWindowBgOpacity { get; set; } = 1.0f;

    /// <summary>Adjusts only WindowBg alpha while keeping borders, text and buttons crisp and opaque.</summary>
    internal static BgAlphaScope WindowBgAlpha(float? opacity = null) => new(opacity ?? SharedWindowBgOpacity);

    internal readonly ref struct BgAlphaScope
    {
        private readonly bool _pushed;
        internal BgAlphaScope(float opacity)
        {
            var clamped = Math.Clamp(opacity, 0.15f, 1.0f);
            if (clamped >= 0.999f) { _pushed = false; return; }
            ImGui.PushStyleColor(ImGuiCol.WindowBg, Color(ImGuiCol.WindowBg) with { W = clamped });
            _pushed = true;
        }

        public void Dispose()
        {
            if (_pushed) ImGui.PopStyleColor();
        }
    }

    internal readonly ref struct WindowStyle
    {
        internal WindowStyle(float scale)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6 * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 4 * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4 * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 5 * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 5 * scale);
            var separator = Color(ImGuiCol.Separator);
            separator.W *= .72f;
            ImGui.PushStyleColor(ImGuiCol.Separator, separator);
            var header = Color(ImGuiCol.TableHeaderBg);
            ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, Vector4.Lerp(header, Color(ImGuiCol.FrameBg), .36f));
        }

        public void Dispose()
        {
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(5);
        }
    }

    internal static uint DragColor(float alpha)
    {
        var accent = Color(ImGuiCol.Button);
        accent.W = alpha;
        return ImGui.GetColorU32(accent);
    }

    public bool Button(string label, Vector2 size = default)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, normal);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hovered);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, active);
        ImGui.PushStyleColor(ImGuiCol.Text, text);
        var clicked = ImGui.Button(label, size);
        ImGui.PopStyleColor(4);
        return clicked;
    }

    private static Vector4 ButtonColor(TrainButtonTone kind, ImGuiCol frame, ImGuiCol button) => kind switch
    {
        TrainButtonTone.Accent => Color(button),
        TrainButtonTone.Neutral => Color(frame),
        TrainButtonTone.Ghost => Color(frame) with { W = Math.Clamp(Color(frame).W * .65f, .35f, 1f) },
        TrainButtonTone.Action => Color(frame) with { W = Math.Clamp(Math.Max(Color(frame).W, .88f), .85f, 1f) },
        _ => Vector4.Lerp(Color(frame), Color(button), .25f),
    };

    private static Vector4 LegibleText(Vector4 fill)
    {
        var window = Color(ImGuiCol.WindowBg);
        var background = Vector4.Lerp(window, fill, fill.W);
        var text = Color(ImGuiCol.Text);
        var ratio = Contrast(text, background);
        if (ratio >= 4.5f) return text;

        // A bright user accent can need the theme's dark window tone for its label.
        window.W = 1;
        return Contrast(window, background) > ratio ? window : text;
    }

    private static float Contrast(Vector4 a, Vector4 b)
    {
        static float Linear(float c) => c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f);
        static float Luminance(Vector4 c) => .2126f * Linear(c.X) + .7152f * Linear(c.Y) + .0722f * Linear(c.Z);
        float first = Luminance(a), second = Luminance(b);
        return (Math.Max(first, second) + .05f) / (Math.Min(first, second) + .05f);
    }
}
