using Dalamud.Bindings.ImGui;
using System;
using System.Numerics;

namespace HuntHelper.Gui;

internal sealed class TrainToolWindow(string title, float widthInEm)
{
    internal TrainToolWindow(string rank, string label, string id, float widthInEm)
        : this($"{(rank == "S" ? "S 怪记录" : "狩猎车")} · {label}###{id}{rank}", widthInEm) { }
    private bool _open;
    private bool _focus;
    private bool _centerAfterLayout;
    private Vector2 _lastPosition;
    private Vector2 _lastSize;

    internal static TrainToolWindow Backups(string rank) => new(rank, "备份与撤销", "HHTTrainBackups", 31);
    internal bool IsOpen => _open;
    internal void Toggle()
    {
        _open = !_open;
        _focus = _open;
        _centerAfterLayout = false;
    }

    internal void Draw(Action drawContents, float? bgOpacity = null)
    {
        if (!_open) return;
        var viewport = ImGui.GetMainViewport();
        var style = ImGui.GetStyle();
        var font = ImGui.GetFontSize();
        var scale = font / 14f;
        using var surface = TrainTheme.NativeSurface(scale);
        using var polish = TrainTheme.Polish(scale);
        var frame = ImGui.GetFrameHeight();
        var margin = new Vector2(MathF.Ceiling(font * .5f));
        var available = viewport.WorkSize - 2 * margin;
        // The game can briefly report an empty work area when minimized or switching display modes.
        if ((viewport.Flags & ImGuiViewportFlags.Minimized) != 0 ||
            available.X < font * 8 || available.Y < frame * 2 + style.WindowPadding.Y * 2)
        {
            _lastSize = default;
            return;
        }

        var width = MathF.Min(available.X, MathF.Ceiling(font * widthInEm + style.WindowPadding.X * 2));
        var minHeight = MathF.Min(available.Y, MathF.Ceiling(frame * 4 + style.WindowPadding.Y * 2 + style.ItemSpacing.Y * 2));
        ImGui.SetNextWindowSizeConstraints(new(width, minHeight), new(width, available.Y));
        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.SetNextWindowCollapsed(false, ImGuiCond.Always);
        bool restore = _focus || _lastSize == Vector2.Zero;
        if (restore || _centerAfterLayout)
        {
            ImGui.SetNextWindowDockID(0, ImGuiCond.Always);
            ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * .5f, ImGuiCond.Always, new Vector2(.5f));
            if (_focus) ImGui.SetNextWindowFocus();
            // Auto-fit measures the contents in Begin and uses that height on the following frame.
            _centerAfterLayout = restore;
            _focus = false;
        }
        else if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            var size = new Vector2(width, Math.Clamp(_lastSize.Y, minHeight, available.Y));
            var origin = viewport.WorkPos + margin;
            var position = Vector2.Clamp(_lastPosition, origin, origin + (available - size));
            if (position != _lastPosition) ImGui.SetNextWindowPos(position, ImGuiCond.Always);
        }

        const ImGuiWindowFlags flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking;
        using var bgAlpha = TrainTheme.WindowBgAlpha(bgOpacity);
        if (ImGui.Begin(title, ref _open, flags)) drawContents();
        _lastPosition = ImGui.GetWindowPos();
        _lastSize = ImGui.GetWindowSize();
        ImGui.End();
    }
}
