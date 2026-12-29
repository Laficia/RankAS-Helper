using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace HuntHelper.Gui;

/// <summary>
/// Dual-wing console quick-action bar (Scheme 1) matching RankA/S Helper's TrainTheme / Point Center look.
/// Left wing: tall clickable A/S badge (= resend coords) + two-line live info.
/// Center wing: enlarged primary lead buttons for low-misclick muscle memory.
/// Right wing: secondary utility controls + optional bottom macro dock for dragged presets.
/// Only WindowBg follows the unified opacity slider; borders, text and buttons stay crisp.
/// </summary>
internal static class HuntQuickBarUI
{
    private enum QuickBtnTone { Neutral, AccentA, AccentS, Success, Warning, Danger }

    private static readonly Vector4 AAccent = new(0.24f, 0.56f, 0.96f, 1.0f);
    private static readonly Vector4 SAccent = new(0.58f, 0.36f, 0.88f, 1.0f);
    private static readonly Vector4 CancelAccent = new(0.84f, 0.28f, 0.28f, 1.0f);
    private static bool _resetASize;
    private static bool _resetSSize;

    public static void DrawA(
        HuntTrainSettings settings,
        float windowBgOpacity,
        Action<float> setWindowBgOpacity,
        Action saveConfig,
        HuntTrainMob? current,
        HuntTrainMob? next,
        HuntTrainMob? transferTarget,
        int livingIndex,
        int totalLiving,
        double? currentHpPercent,
        bool canTeleport,
        string teleportHint,
        bool canCopyRoute,
        bool canUndo,
        bool macroBusy,
        HuntMacroLibrary? macroLibrary,
        Action<HuntMacroEntry> onUseMacro,
        Action onResendCoord,
        Action onTeleport,
        Action onNext,
        Action onTraffic,
        Action onTransfer,
        Action onCopyRoute,
        Action onUndo,
        Action onOpenMain,
        Action onCancelMacro,
        string? nextPreviewText = null)
    {
        if (!settings.ShowQuickBar) return;
        var scale = ImGuiHelpers.GlobalScale;
        EnsureDefaultMacrosSeeded(settings, macroLibrary, isS: false, scale, saveConfig);
        var opacity = Math.Clamp(windowBgOpacity, 0.15f, 1.0f);
        using var surface = TrainTheme.NativeSurface(scale);
        using var polish = TrainTheme.Polish(scale);

        var (bg, border, textCol, mutedCol, chipBg, sepCol) = Palette(opacity);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar |
                    ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking;
        if (settings.QuickBarPos.X >= 0 && settings.QuickBarPos.Y >= 0)
            ImGui.SetNextWindowPos(settings.QuickBarPos, ImGuiCond.FirstUseEver);
        var defaultSize = new Vector2(settings.EnableTrafficMacro ? 840f : 760f, 116f) * scale;
        var initSize = settings.QuickBarSize.X >= 100f && settings.QuickBarSize.Y >= 40f ? settings.QuickBarSize : defaultSize;
        if (_resetASize)
        {
            ImGui.SetNextWindowSize(defaultSize, ImGuiCond.Always);
            _resetASize = false;
        }
        else ImGui.SetNextWindowSize(initSize, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(360f, 68f) * scale, new Vector2(1600f, 480f) * scale);

        ImGui.PushStyleColor(ImGuiCol.WindowBg, bg);
        ImGui.PushStyleColor(ImGuiCol.Border, border);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(11f, 9f) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6f, 4f) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f * scale);

        if (ImGui.Begin("A车快捷悬浮条###HHTQuickBarA", flags))
        {
            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            SaveBoundsIfChanged(settings, winPos, winSize, saveConfig);
            DrawTopAccentStrip(winPos, winSize, AAccent, scale);

            var availW = ImGui.GetContentRegionAvail().X;
            var badgeW = 54f * scale;
            var badgeH = 48f * scale;
            var mainH = 31f * scale;
            var smallH = 24f * scale;
            var iconSide = 22f * scale;
            var utilIconsW = iconSide * 2f + 4f * scale;

            var targetForTraffic = next ?? current;
            var trafficTip = targetForTraffic == null
                ? "暂无目标"
                : targetForTraffic.Instance > 0
                    ? $"堵车宏（{targetForTraffic.Instance}线 · 直接发 A 怪点位）"
                    : "堵车宏（无分线 · 发最近大水晶等待）";

            var primaryW = MeasureBtn("传送", mainH, scale, extraPad: 5f)
                + 5f * scale + MeasureBtn("下一站", mainH, scale, extraPad: 6f)
                + (settings.EnableTrafficMacro ? 5f * scale + MeasureBtn("堵车", mainH, scale, extraPad: 5f) : 0f);
            var toolsW = MeasureBtn("转站", smallH, scale)
                + 4f * scale + MeasureBtn("车序", smallH, scale);
            var rightBlockW = primaryW + 14f * scale + toolsW + 10f * scale + utilIconsW;
            var wide = availW >= badgeW + 250f * scale + rightBlockW;

            var topY = ImGui.GetCursorPosY();
            if (macroBusy)
            {
                if (BigBadgeButton("取消", "发送中", CancelAccent, true,
                    "宏正在发送中，点击取消剩余待发送宏", new Vector2(badgeW, badgeH), scale, "QBBadgeA"))
                    onCancelMacro();
            }
            else if (BigBadgeButton("A车", "发坐标", AAccent, current != null,
                "点击再发一次当前 A 怪坐标宏", new Vector2(badgeW, badgeH), scale, "QBBadgeA"))
                onResendCoord();

            // Two-line info block next to the big badge
            ImGui.SameLine(0, 10f * scale);
            var infoStartX = ImGui.GetCursorPosX();
            var infoMaxW = wide
                ? MathF.Max(180f * scale, availW - (badgeW + 10f * scale) - rightBlockW - 14f * scale)
                : MathF.Max(120f * scale, availW - (badgeW + 10f * scale) - utilIconsW - 8f * scale);

            ImGui.BeginGroup();
            // Line 1: Progress + World · Name + Coords + HP pill
            var line1Start = ImGui.GetCursorScreenPos();
            var line1Right = line1Start.X + infoMaxW;
            if (totalLiving > 0)
            {
                Pill($"{Math.Max(1, livingIndex)}/{totalLiving}", chipBg, textCol, scale);
                ImGui.SameLine(0, 5f * scale);
            }
            if (current != null)
            {
                var inst = current.Instance.GetInstanceGlyph();
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(textCol, $"{current.WorldName} · {current.Name}{inst}");
                var coords = $"{current.MapName} ({current.Position.X:0.0}, {current.Position.Y:0.0})";
                var hpW = currentHpPercent.HasValue ? 74f * scale : 0f;
                if (ImGui.GetItemRectMax().X + 6f * scale + ImGui.CalcTextSize(coords).X + hpW <= line1Right + 10f * scale)
                {
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.TextColored(mutedCol, coords);
                }
                if (currentHpPercent is { } hp)
                {
                    ImGui.SameLine(0, 6f * scale);
                    HpPill(hp, scale);
                }
            }
            else
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(mutedCol, "暂无存活 A 怪");
            }
            var nextIsNewMap = next != null && (current == null
                || current.WorldID != next.WorldID
                || current.TerritoryID != next.TerritoryID);
            var showTrafficWait = settings.EnableTrafficMacro && nextIsNewMap;

            // Line 2: Next stop + traffic wait tag + auto-advance hint
            var nextText = next != null
                ? $"下站：{next.Name}{next.Instance.GetInstanceGlyph()} · {next.MapName}"
                : "下站：无";
            ImGui.TextColored(mutedCol, nextText);
            if (showTrafficWait)
            {
                ImGui.SameLine(0, 6f * scale);
                Pill("等待", new Vector4(0.88f, 0.50f, 0.14f, 0.92f), Vector4.One, scale);
            }
            if (infoMaxW >= (showTrafficWait ? 350f : 320f) * scale)
            {
                ImGui.SameLine(0, 8f * scale);
                ImGui.TextColored(mutedCol with { W = mutedCol.W * 0.65f }, "|  击杀后自动切下只");
            }
            ImGui.EndGroup();

            void DrawAWings(float startX, float y, bool showSeparators)
            {
                if (showSeparators) DrawVerticalDivider(winPos + new Vector2(startX - 7f * scale, y + 3f * scale), badgeH - 6f * scale, sepCol);
                // Primary wing: 高频主操作
                ImGui.SetCursorPos(new Vector2(startX, y));
                ImGui.BeginGroup();
                DrawGroupCaption("高频主操作", primaryW, mutedCol, scale);
                if (ActionBtn(FontAwesomeIcon.Gem, "传送", "QBATp", current != null && canTeleport, teleportHint, QuickBtnTone.Neutral, mainH, scale, extraPad: 5f))
                    onTeleport();
                ImGui.SameLine(0, 5f * scale);
                var nextHeader = showTrafficWait
                    ? "换图首只（堵车模式）：发送等待宏"
                    : "发送下一只 A 怪报点宏";
                var nextTip = !string.IsNullOrWhiteSpace(nextPreviewText)
                    ? $"{nextHeader}\n\n发送预览：\n{nextPreviewText}"
                    : nextHeader;
                if (ActionBtn(FontAwesomeIcon.Bullhorn, "下一站", "QBANext", next != null && !macroBusy, nextTip, QuickBtnTone.AccentA, mainH, scale, extraPad: 6f))
                    onNext();
                if (settings.EnableTrafficMacro)
                {
                    ImGui.SameLine(0, 5f * scale);
                    if (ActionBtn(FontAwesomeIcon.TrafficLight, "堵车", "QBATraffic", targetForTraffic != null && !macroBusy, trafficTip, QuickBtnTone.Warning, mainH, scale, extraPad: 5f))
                        onTraffic();
                }
                ImGui.EndGroup();

                var toolX = startX + primaryW + 14f * scale;
                if (showSeparators) DrawVerticalDivider(winPos + new Vector2(toolX - 7f * scale, y + 3f * scale), badgeH - 6f * scale, sepCol);
                // Secondary wing: 工具
                ImGui.SetCursorPos(new Vector2(toolX, y));
                ImGui.BeginGroup();
                DrawGroupCaption("工具", toolsW, mutedCol, scale);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (mainH - smallH) * 0.5f);
                var transferTip = transferTarget != null
                    ? $"发送转站宏 → {transferTarget.WorldName} · {transferTarget.Name}\n（可在「功能 → 喊话模板 → 转站宏」修改）"
                    : "暂无下一个有存活 A 怪的服务器";
                if (ActionBtn(FontAwesomeIcon.Route, "转站", "QBATransfer", transferTarget != null && !macroBusy, transferTip, QuickBtnTone.Neutral, smallH, scale))
                    onTransfer();
                ImGui.SameLine(0, 4f * scale);
                if (ActionBtn(FontAwesomeIcon.Copy, "车序", "QBACopy", canCopyRoute, "复制当前 A 车存活车序分享码", QuickBtnTone.Neutral, smallH, scale))
                    onCopyRoute();
                ImGui.EndGroup();
            }

            // Utility icons anchored top-right of row 1
            var iconsX = ImGui.GetWindowContentRegionMax().X - utilIconsW;
            ImGui.SetCursorPos(new Vector2(iconsX, topY + (wide ? (badgeH - iconSide) * 0.5f : 2f * scale)));
            if (SmallIconBtn(FontAwesomeIcon.ExternalLinkAlt, "打开 A 车主窗口", iconSide, scale, "QBAOpen"))
                onOpenMain();
            ImGui.SameLine(0, 4f * scale);
            if (SmallIconBtn(FontAwesomeIcon.Times, "关闭快捷悬浮条（/hhbar a）", iconSide, scale, "QBAClose"))
            { settings.ShowQuickBar = false; saveConfig(); }

            if (wide)
            {
                var wingX = MathF.Max(infoStartX + infoMaxW + 14f * scale, iconsX - 10f * scale - toolsW - 14f * scale - primaryW);
                DrawAWings(wingX, topY, showSeparators: true);
                ImGui.SetCursorPos(new Vector2(ImGui.GetStyle().WindowPadding.X, topY + badgeH + 4f * scale));
            }
            else
            {
                ImGui.SetCursorPos(new Vector2(ImGui.GetStyle().WindowPadding.X, topY + badgeH + 6f * scale));
                DrawAWings(ImGui.GetStyle().WindowPadding.X, ImGui.GetCursorPosY(), showSeparators: false);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4f * scale);
            }

            var dockRightClick = DrawMacroDock(settings, saveConfig, macroLibrary, onUseMacro, winPos, winSize, AAccent, scale, "A");
            DrawContextMenu(settings, saveConfig, canUndo, onUndo, null, !dockRightClick, "##QBACtx");
        }
        ImGui.End();
        ImGui.PopStyleVar(5);
        ImGui.PopStyleColor(2);
    }

    public static void DrawS(
        HuntTrainSettings settings,
        float windowBgOpacity,
        Action<float> setWindowBgOpacity,
        Action saveConfig,
        HuntTrainMob? current,
        HuntTrainMob? next,
        int currentStation,
        int totalStations,
        string countdown,
        string triggerText,
        bool canReport,
        bool canEditTime,
        bool canNext,
        bool canThank,
        bool canUndo,
        bool canCopyRoute,
        WorldTravelQueueEstimate queueEst,
        bool macroBusy,
        HuntMacroLibrary? macroLibrary,
        Action<HuntMacroEntry> onUseMacro,
        Action onCurrentCoords,
        Action onReport,
        Action onEditTime,
        Action onNext,
        Action onThank,
        Action onAdvance,
        Action onUndo,
        Action onCopyRoute,
        Action onSplit,
        Action onQueueShout,
        Action onOpenPoints,
        Action onOpenMain,
        Action onCancelMacro,
        Action onEditTrigger,
        string? nextPreviewText = null)
    {
        if (!settings.ShowQuickBar) return;
        var scale = ImGuiHelpers.GlobalScale;
        EnsureDefaultMacrosSeeded(settings, macroLibrary, isS: true, scale, saveConfig);
        var opacity = Math.Clamp(windowBgOpacity, 0.15f, 1.0f);
        using var surface = TrainTheme.NativeSurface(scale);
        using var polish = TrainTheme.Polish(scale);

        var (bg, border, textCol, mutedCol, chipBg, sepCol) = Palette(opacity);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar |
                    ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking;
        if (settings.QuickBarPos.X >= 0 && settings.QuickBarPos.Y >= 0)
            ImGui.SetNextWindowPos(settings.QuickBarPos, ImGuiCond.FirstUseEver);
        var defaultSize = new Vector2(940f, 116f) * scale;
        var initSize = settings.QuickBarSize.X >= 100f && settings.QuickBarSize.Y >= 40f ? settings.QuickBarSize : defaultSize;
        if (_resetSSize)
        {
            ImGui.SetNextWindowSize(defaultSize, ImGuiCond.Always);
            _resetSSize = false;
        }
        else ImGui.SetNextWindowSize(initSize, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(380f, 68f) * scale, new Vector2(1600f, 480f) * scale);

        ImGui.PushStyleColor(ImGuiCol.WindowBg, bg);
        ImGui.PushStyleColor(ImGuiCol.Border, border);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(11f, 9f) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6f, 4f) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f * scale);

        if (ImGui.Begin("S车快捷悬浮条###HHSQuickBarS", flags))
        {
            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            SaveBoundsIfChanged(settings, winPos, winSize, saveConfig);
            DrawTopAccentStrip(winPos, winSize, SAccent, scale);

            var availW = ImGui.GetContentRegionAvail().X;
            var badgeW = 54f * scale;
            var badgeH = 48f * scale;
            var mainH = 31f * scale;
            var smallH = 24f * scale;
            var iconSide = 22f * scale;
            var utilIconsW = iconSide * 3f + 8f * scale;
            var hasQueue = queueEst.QueuePosition > 0 || queueEst.EstimatedSeconds > 0;

            var primaryW = MeasureBtn("报时", mainH, scale, extraPad: 5f)
                + 5f * scale + MeasureBtn("下一站", mainH, scale, extraPad: 5f)
                + 5f * scale + MeasureBtn("推进", mainH, scale, extraPad: 6f);
            var toolsW = (canThank ? MeasureBtn("感谢", smallH, scale) + 4f * scale : 0f)
                + MeasureBtn("车序", smallH, scale)
                + 4f * scale + MeasureBtn("分流", smallH, scale)
                + (hasQueue ? 4f * scale + MeasureBtn(queueEst.ChipText, smallH, scale) : 0f);
            var rightBlockW = primaryW + 14f * scale + toolsW + 10f * scale + utilIconsW;
            var wide = availW >= badgeW + 270f * scale + rightBlockW;

            var topY = ImGui.GetCursorPosY();
            if (macroBusy)
            {
                if (BigBadgeButton("取消", "发送中", CancelAccent, true,
                    "宏正在发送中，点击取消剩余待发送宏", new Vector2(badgeW, badgeH), scale, "QBBadgeS"))
                    onCancelMacro();
            }
            else if (BigBadgeButton("S车", "发坐标", SAccent, current != null,
                "点击发送当前站坐标宏", new Vector2(badgeW, badgeH), scale, "QBBadgeS"))
                onCurrentCoords();

            ImGui.SameLine(0, 10f * scale);
            var infoStartX = ImGui.GetCursorPosX();
            var infoMaxW = wide
                ? MathF.Max(200f * scale, availW - (badgeW + 10f * scale) - rightBlockW - 14f * scale)
                : MathF.Max(140f * scale, availW - (badgeW + 10f * scale) - utilIconsW - 8f * scale);

            ImGui.BeginGroup();
            // Line 1: Station pill + World · Name + Map + Countdown + Trigger
            if (totalStations > 0)
            {
                Pill($"第{Math.Max(1, currentStation)}/{totalStations}站", chipBg, textCol, scale);
                ImGui.SameLine(0, 5f * scale);
            }
            if (current != null)
            {
                var preTag = current.IsEffectivelyPreRecordedPoint ? " [预录]" : "";
                var isSS = HuntMobMarkerPalette.IsSSMain(current.MobID) ? "[SS] " : "";
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(textCol, $"{current.WorldName} · {isSS}{current.Name}{preTag}");
                ImGui.SameLine(0, 5f * scale);
                ImGui.TextColored(mutedCol, current.MapName);
                if (!string.IsNullOrWhiteSpace(countdown))
                {
                    ImGui.SameLine(0, 6f * scale);
                    var unset = countdown == "未定";
                    Pill(countdown,
                        unset ? chipBg : new Vector4(0.14f, 0.58f, 0.40f, 0.90f),
                        unset ? mutedCol : Vector4.One, scale);
                }
            }
            else
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(mutedCol, "暂无存活 S 怪");
            }
            // Line 2: Next stop + fixed trigger readout + right-click hints
            var nextText = next != null
                ? $"下站：{next.WorldName} · {(next.IsEffectivelyPreRecordedPoint ? "[预]" : "")}{next.Name}"
                : "下站：无";
            ImGui.TextColored(mutedCol, nextText);
            if (!string.IsNullOrWhiteSpace(triggerText))
            {
                ImGui.SameLine(0, 8f * scale);
                ImGui.TextColored(textCol with { W = 0.88f }, $"|  触发：{triggerText}");
            }
            else if (infoMaxW >= 320f * scale)
            {
                ImGui.SameLine(0, 8f * scale);
                ImGui.TextColored(mutedCol with { W = mutedCol.W * 0.65f }, "|  报时右键设时间 · 推进右键撤回");
            }
            ImGui.EndGroup();

            var ownRightClick = false;
            void DrawSWings(float startX, float y, bool showSeparators)
            {
                if (showSeparators) DrawVerticalDivider(winPos + new Vector2(startX - 7f * scale, y + 3f * scale), badgeH - 6f * scale, sepCol);
                // Primary wing: 带车核心
                ImGui.SetCursorPos(new Vector2(startX, y));
                ImGui.BeginGroup();
                DrawGroupCaption("带车核心", primaryW, mutedCol, scale);
                if (ActionBtn(FontAwesomeIcon.Clock, "报时", "QBSRep", canReport && !macroBusy,
                    canEditTime ? "左键：发送开怪时间报时\n右键：设置开怪时间" : "需开启 S 车带车模式后设置开怪时间",
                    QuickBtnTone.Neutral, mainH, scale, out var repHovered, extraPad: 5f))
                    onReport();
                if (repHovered) ownRightClick = true;
                if (repHovered && canEditTime && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                    onEditTime();
                ImGui.SameLine(0, 5f * scale);
                var sNextTip = !string.IsNullOrWhiteSpace(nextPreviewText)
                    ? $"发送下一站坐标宏\n\n发送预览：\n{nextPreviewText}"
                    : "发送下一站坐标宏";
                if (ActionBtn(FontAwesomeIcon.Bullhorn, "下一站", "QBSNext", canNext && !macroBusy, sNextTip, QuickBtnTone.Neutral, mainH, scale, extraPad: 5f))
                    onNext();
                ImGui.SameLine(0, 5f * scale);
                if (ActionBtn(FontAwesomeIcon.FastForward, "推进", "QBSAdv", current != null,
                    canUndo ? "左键：击杀并推进到下一站\n右键：撤回上次推进" : "击杀并推进到下一站",
                    QuickBtnTone.AccentS, mainH, scale, out var advHovered, extraPad: 6f))
                    onAdvance();
                if (advHovered) ownRightClick = true;
                if (advHovered && canUndo && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                    onUndo();
                ImGui.EndGroup();

                var toolX = startX + primaryW + 14f * scale;
                if (showSeparators) DrawVerticalDivider(winPos + new Vector2(toolX - 7f * scale, y + 3f * scale), badgeH - 6f * scale, sepCol);
                // Secondary wing: 辅助
                ImGui.SetCursorPos(new Vector2(toolX, y));
                ImGui.BeginGroup();
                DrawGroupCaption("辅助", toolsW, mutedCol, scale);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (mainH - smallH) * 0.5f);
                var first = true;
                if (canThank)
                {
                    if (ActionBtn(FontAwesomeIcon.Heart, "感谢", "QBSThank", !macroBusy, "感谢当前站触发人", QuickBtnTone.Success, smallH, scale))
                        onThank();
                    first = false;
                }
                if (!first) ImGui.SameLine(0, 4f * scale);
                if (ActionBtn(FontAwesomeIcon.Copy, "车序", "QBSCopy", canCopyRoute, "复制车序", QuickBtnTone.Neutral, smallH, scale))
                    onCopyRoute();
                ImGui.SameLine(0, 4f * scale);
                if (ActionBtn(FontAwesomeIcon.Random, "分流", "QBSSplit", !macroBusy, "发送分流宏", QuickBtnTone.Neutral, smallH, scale))
                    onSplit();
                if (hasQueue)
                {
                    ImGui.SameLine(0, 4f * scale);
                    if (ActionBtn(FontAwesomeIcon.Users, queueEst.ChipText, "QBSQueue", !macroBusy,
                        "左键发送排队宏（超过50人喊话显示50以上）", QuickBtnTone.Warning, smallH, scale))
                        onQueueShout();
                }
                ImGui.EndGroup();
            }

            // Utility icons anchored right
            var iconsX = ImGui.GetWindowContentRegionMax().X - utilIconsW;
            ImGui.SetCursorPos(new Vector2(iconsX, topY + (wide ? (badgeH - iconSide) * 0.5f : 2f * scale)));
            if (SmallIconBtn(FontAwesomeIcon.Compass, "打开点位中心", iconSide, scale, "QBSPoints"))
                onOpenPoints();
            ImGui.SameLine(0, 4f * scale);
            if (SmallIconBtn(FontAwesomeIcon.ExternalLinkAlt, "打开 S 车主窗口", iconSide, scale, "QBSOpen"))
                onOpenMain();
            ImGui.SameLine(0, 4f * scale);
            if (SmallIconBtn(FontAwesomeIcon.Times, "关闭快捷悬浮条（/hhbar s）", iconSide, scale, "QBSClose"))
            { settings.ShowQuickBar = false; saveConfig(); }

            if (wide)
            {
                var wingX = MathF.Max(infoStartX + infoMaxW + 14f * scale, iconsX - 10f * scale - toolsW - 14f * scale - primaryW);
                DrawSWings(wingX, topY, showSeparators: true);
                ImGui.SetCursorPos(new Vector2(ImGui.GetStyle().WindowPadding.X, topY + badgeH + 4f * scale));
            }
            else
            {
                ImGui.SetCursorPos(new Vector2(ImGui.GetStyle().WindowPadding.X, topY + badgeH + 6f * scale));
                DrawSWings(ImGui.GetStyle().WindowPadding.X, ImGui.GetCursorPosY(), showSeparators: false);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4f * scale);
            }

            var dockRightClick = DrawMacroDock(settings, saveConfig, macroLibrary, onUseMacro, winPos, winSize, SAccent, scale, "S");
            var editTriggerItem = (current != null && !current.Dead, triggerText.Length > 0 ? "修改触发人" : "添加触发人", onEditTrigger);
            DrawContextMenu(settings, saveConfig, canUndo, onUndo, editTriggerItem, !ownRightClick && !dockRightClick, "##QBSCtx");
        }
        ImGui.End();
        ImGui.PopStyleVar(5);
        ImGui.PopStyleColor(2);
    }

    private static (Vector4 Bg, Vector4 Border, Vector4 Text, Vector4 Muted, Vector4 ChipBg, uint Sep) Palette(float opacity)
    {
        var light = TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface;
        // Adjust only background alpha; border stays crisp regardless of opacity slider.
        if (light)
            return (
                new Vector4(0.95f, 0.96f, 0.98f, opacity),
                new Vector4(0.55f, 0.60f, 0.70f, 0.78f),
                new Vector4(0.11f, 0.13f, 0.18f, 1.0f),
                new Vector4(0.38f, 0.42f, 0.50f, 1.0f),
                new Vector4(0.84f, 0.87f, 0.92f, 0.90f),
                ImGui.GetColorU32(new Vector4(0.55f, 0.60f, 0.72f, 0.45f)));
        return (
            new Vector4(0.080f, 0.094f, 0.125f, opacity),
            new Vector4(0.30f, 0.37f, 0.49f, 0.82f),
            new Vector4(0.93f, 0.95f, 0.98f, 1.0f),
            new Vector4(0.59f, 0.66f, 0.76f, 1.0f),
            new Vector4(0.17f, 0.21f, 0.28f, 0.90f),
            ImGui.GetColorU32(new Vector4(0.38f, 0.47f, 0.63f, 0.45f)));
    }

    private static void DrawTopAccentStrip(Vector2 winPos, Vector2 winSize, Vector4 accent, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        var inset = 10f * scale;
        var h = MathF.Max(2f, 2f * scale);
        draw.AddRectFilled(
            new Vector2(winPos.X + inset, winPos.Y + 1f),
            new Vector2(winPos.X + winSize.X - inset, winPos.Y + 1f + h),
            ImGui.GetColorU32(accent with { W = 0.90f }), h * 0.5f);
    }

    private static void DrawVerticalDivider(Vector2 topLeft, float height, uint color)
    {
        ImGui.GetWindowDrawList().AddLine(topLeft, new Vector2(topLeft.X, topLeft.Y + height), color, 1f);
    }

    private static void DrawGroupCaption(string text, float groupWidth, Vector4 muted, float scale)
    {
        var fontSize = MathF.Max(9f, ImGui.GetFontSize() * 0.78f);
        var ts = ImGui.CalcTextSize(text) * (fontSize / MathF.Max(1f, ImGui.GetFontSize()));
        var pos = ImGui.GetCursorScreenPos();
        var x = pos.X + MathF.Max(0f, (groupWidth - ts.X) * 0.5f);
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), fontSize, new Vector2(x, pos.Y), ImGui.GetColorU32(muted with { W = 0.75f }), text);
        ImGui.Dummy(new Vector2(groupWidth, ts.Y + 2f * scale));
    }

    private static void SaveBoundsIfChanged(HuntTrainSettings settings, Vector2 pos, Vector2 size, Action saveConfig)
    {
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
        var moved = Vector2.DistanceSquared(pos, settings.QuickBarPos) > 4f;
        var resized = size.X >= 100f && size.Y >= 40f && Vector2.DistanceSquared(size, settings.QuickBarSize) > 4f;
        if (!moved && !resized) return;
        if (moved) settings.QuickBarPos = pos;
        if (resized) settings.QuickBarSize = size;
        saveConfig();
    }

    private static float MeasureBtn(string label, float height, float scale, float extraPad = 0f)
    {
        var padX = (7f + extraPad) * scale;
        var gap = 4f * scale;
        var iconW = MathF.Ceiling(ImGui.GetFontSize() * 0.78f);
        _ = height;
        return MathF.Ceiling(padX * 2f + iconW + gap + ImGui.CalcTextSize(label).X);
    }

    private static void FlowSameLine(float rowRight, float itemWidth, float spacing)
    {
        if (ImGui.GetItemRectMax().X + spacing + itemWidth <= rowRight + 1f)
            ImGui.SameLine(0, spacing);
    }

    private static bool BigBadgeButton(string title, string sub, Vector4 accent, bool enabled, string tooltip,
        Vector2 size, float scale, string id)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##" + id, size);
        var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        var active = ImGui.IsItemActive();

        var topCol = Vector4.Lerp(accent, Vector4.One, hovered && enabled ? 0.22f : 0.12f);
        var botCol = Vector4.Lerp(accent, Vector4.Zero, active && enabled ? 0.30f : 0.20f);
        if (!enabled)
        {
            topCol = topCol with { W = 0.42f };
            botCol = botCol with { W = 0.42f };
        }
        var draw = ImGui.GetWindowDrawList();
        var rounding = 7f * scale;
        draw.AddRectFilledMultiColor(pos, pos + size,
            ImGui.GetColorU32(topCol), ImGui.GetColorU32(topCol),
            ImGui.GetColorU32(botCol), ImGui.GetColorU32(botCol));
        var edge = hovered && enabled ? Vector4.One with { W = 0.72f } : Vector4.Lerp(accent, Vector4.One, 0.35f) with { W = 0.85f };
        draw.AddRect(pos, pos + size, ImGui.GetColorU32(edge), rounding, ImDrawFlags.None, 1f * scale);

        var tSize = ImGui.CalcTextSize(title);
        var subFontSize = MathF.Max(9f, ImGui.GetFontSize() * 0.74f);
        var sSize = ImGui.CalcTextSize(sub) * (subFontSize / MathF.Max(1f, ImGui.GetFontSize()));
        var blockH = tSize.Y + sSize.Y + 1f * scale;
        var y0 = pos.Y + (size.Y - blockH) * 0.5f;
        var fg = ImGui.GetColorU32(enabled ? Vector4.One : Vector4.One with { W = 0.65f });
        draw.AddText(new Vector2(pos.X + (size.X - tSize.X) * 0.5f, y0), fg, title);
        draw.AddText(ImGui.GetFont(), subFontSize, new Vector2(pos.X + (size.X - sSize.X) * 0.5f, y0 + tSize.Y + 1f * scale),
            ImGui.GetColorU32(Vector4.One with { W = enabled ? 0.88f : 0.5f }), sub);

        if (hovered && tooltip.Length > 0) ImGui.SetTooltip(tooltip);
        return enabled && clicked;
    }

    private static void Pill(string text, Vector4 bg, Vector4 fg, float scale)
    {
        var pad = new Vector2(6f, 2f) * scale;
        var ts = ImGui.CalcTextSize(text);
        var height = MathF.Min(ImGui.GetFrameHeight(), ts.Y + pad.Y * 2f);
        var size = new Vector2(ts.X + pad.X * 2f, height);
        var pos = ImGui.GetCursorScreenPos() + new Vector2(0, MathF.Max(0, (ImGui.GetFrameHeight() - size.Y) * 0.5f));
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + size, ImGui.GetColorU32(bg), height * 0.5f);
        draw.AddText(new Vector2(pos.X + pad.X, pos.Y + (size.Y - ts.Y) * 0.5f), ImGui.GetColorU32(fg), text);
        ImGui.Dummy(new Vector2(size.X, ImGui.GetFrameHeight()));
    }

    private static void HpPill(double hp, float scale)
    {
        var clamped = Math.Clamp(hp, 0, 100);
        var hue = clamped <= 30 ? TrainTheme.Danger : clamped <= 80 ? TrainTheme.Warning : TrainTheme.Success;
        var label = $"{clamped:0}%";
        var padX = 6f * scale;
        var ts = ImGui.CalcTextSize(label);
        var barW = 36f * scale;
        var height = MathF.Min(ImGui.GetFrameHeight(), ts.Y + 4f * scale);
        var size = new Vector2(padX * 2f + barW + 5f * scale + ts.X, height);
        var pos = ImGui.GetCursorScreenPos() + new Vector2(0, MathF.Max(0, (ImGui.GetFrameHeight() - size.Y) * 0.5f));
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + size, ImGui.GetColorU32(hue with { W = 0.20f }), height * 0.5f);
        var barH = MathF.Max(4f, 4.5f * scale);
        var barPos = new Vector2(pos.X + padX, pos.Y + (size.Y - barH) * 0.5f);
        draw.AddRectFilled(barPos, barPos + new Vector2(barW, barH), ImGui.GetColorU32(new Vector4(0, 0, 0, 0.35f)), barH * 0.5f);
        draw.AddRectFilled(barPos, barPos + new Vector2(barW * (float)(clamped / 100.0), barH), ImGui.GetColorU32(hue), barH * 0.5f);
        draw.AddText(new Vector2(barPos.X + barW + 5f * scale, pos.Y + (size.Y - ts.Y) * 0.5f), ImGui.GetColorU32(hue), label);
        ImGui.Dummy(new Vector2(size.X, ImGui.GetFrameHeight()));
    }

    private static bool ActionBtn(FontAwesomeIcon icon, string label, string id, bool enabled, string tooltip,
        QuickBtnTone tone, float height, float scale, float extraPad = 0f) =>
        ActionBtn(icon, label, id, enabled, tooltip, tone, height, scale, out _, extraPad);

    private static bool ActionBtn(FontAwesomeIcon icon, string label, string id, bool enabled, string tooltip,
        QuickBtnTone tone, float height, float scale, out bool hovered, float extraPad = 0f)
    {
        var padX = (7f + extraPad) * scale;
        var gap = 4f * scale;
        var glyph = icon.ToIconString();
        var iconSize = ImGui.GetFontSize() * 0.78f;
        ImGui.PushFont(UiBuilder.IconFont);
        var glyphSize = ImGui.CalcTextSize(glyph) * (iconSize / MathF.Max(1f, ImGui.GetFontSize()));
        ImGui.PopFont();
        var textSize = ImGui.CalcTextSize(label);
        var size = new Vector2(MathF.Ceiling(padX * 2f + glyphSize.X + gap + textSize.X), height);
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##" + id, size);
        hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        var active = ImGui.IsItemActive();

        var (baseBg, hoverBg, activeBg, fg, borderCol) = tone switch
        {
            QuickBtnTone.AccentA => (AAccent with { W = 0.88f }, Vector4.Lerp(AAccent, Vector4.One, 0.14f), Vector4.Lerp(AAccent, Vector4.Zero, 0.15f), Vector4.One, Vector4.Lerp(AAccent, Vector4.One, 0.25f)),
            QuickBtnTone.AccentS => (SAccent with { W = 0.88f }, Vector4.Lerp(SAccent, Vector4.One, 0.14f), Vector4.Lerp(SAccent, Vector4.Zero, 0.15f), Vector4.One, Vector4.Lerp(SAccent, Vector4.One, 0.25f)),
            QuickBtnTone.Success => (TrainTheme.Success with { W = 0.26f }, TrainTheme.Success with { W = 0.44f }, TrainTheme.Success with { W = 0.56f }, Vector4.Lerp(Vector4.One, TrainTheme.Success, 0.30f), TrainTheme.Success with { W = 0.52f }),
            QuickBtnTone.Warning => (TrainTheme.Warning with { W = 0.24f }, TrainTheme.Warning with { W = 0.42f }, TrainTheme.Warning with { W = 0.54f }, Vector4.Lerp(Vector4.One, TrainTheme.Warning, 0.35f), TrainTheme.Warning with { W = 0.55f }),
            QuickBtnTone.Danger => (TrainTheme.Danger with { W = 0.40f }, TrainTheme.Danger with { W = 0.60f }, TrainTheme.Danger with { W = 0.72f }, Vector4.One, TrainTheme.Danger with { W = 0.65f }),
            _ => (new Vector4(0.22f, 0.27f, 0.36f, 0.72f), new Vector4(0.30f, 0.37f, 0.49f, 0.86f), new Vector4(0.18f, 0.23f, 0.31f, 0.94f), new Vector4(0.92f, 0.94f, 0.98f, 1.0f), new Vector4(0.42f, 0.50f, 0.64f, 0.42f)),
        };

        if (TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface && tone == QuickBtnTone.Neutral)
        {
            baseBg = new(0.86f, 0.89f, 0.94f, 0.85f);
            hoverBg = new(0.79f, 0.83f, 0.91f, 0.95f);
            activeBg = new(0.72f, 0.77f, 0.86f, 0.98f);
            fg = new(0.12f, 0.15f, 0.22f, 1.0f);
            borderCol = new(0.55f, 0.60f, 0.72f, 0.45f);
        }

        var bg = !enabled ? baseBg with { W = baseBg.W * 0.38f }
            : active ? activeBg
            : hovered ? hoverBg
            : baseBg;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + size, ImGui.GetColorU32(bg), 6f * scale);
        draw.AddRect(pos, pos + size, ImGui.GetColorU32(!enabled ? borderCol with { W = borderCol.W * 0.35f } : borderCol), 6f * scale);
        var fgCol = ImGui.GetColorU32(enabled ? fg : fg with { W = 0.42f });
        draw.AddText(UiBuilder.IconFont, iconSize, new Vector2(pos.X + padX, pos.Y + (size.Y - glyphSize.Y) * 0.5f), fgCol, glyph, 0);
        draw.AddText(new Vector2(pos.X + padX + glyphSize.X + gap, pos.Y + (size.Y - textSize.Y) * 0.5f), fgCol, label);

        if (hovered && tooltip.Length > 0) ImGui.SetTooltip(tooltip);
        return enabled && clicked;
    }

    private static bool SmallIconBtn(FontAwesomeIcon icon, string tip, float side, float scale, string id)
    {
        var size = new Vector2(side, side);
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##" + id, size);
        var hovered = ImGui.IsItemHovered();
        var glyph = icon.ToIconString();
        var iconSize = ImGui.GetFontSize() * 0.78f;
        ImGui.PushFont(UiBuilder.IconFont);
        var gs = ImGui.CalcTextSize(glyph) * (iconSize / MathF.Max(1f, ImGui.GetFontSize()));
        ImGui.PopFont();
        var draw = ImGui.GetWindowDrawList();
        if (hovered) draw.AddRectFilled(pos, pos + size, ImGui.GetColorU32(new Vector4(1, 1, 1, 0.14f)), 5f * scale);
        draw.AddText(UiBuilder.IconFont, iconSize, pos + (size - gs) * 0.5f,
            ImGui.GetColorU32(hovered ? Vector4.One : new Vector4(0.75f, 0.80f, 0.88f, 0.85f)), glyph, 0);
        if (hovered) ImGui.SetTooltip(tip);
        return clicked;
    }

    internal static List<string> PickDefaultMacroIds(HuntMacroLibrary library, bool isS, int maxCount = 2)
    {
        var picked = new List<string>(maxCount);
        void TryAdd(string? id)
        {
            if (picked.Count >= maxCount || string.IsNullOrEmpty(id) || picked.Contains(id)) return;
            if (id == HuntPointMacroSettings.DefaultTransferMacroId) return;
            var entry = library.Find(id);
            if (entry == null || entry.BuiltIn || string.IsNullOrWhiteSpace(entry.Text)) return;
            picked.Add(id);
        }

        if (!isS)
        {
            // Prefer A-train staples when present in the user's configured macro library.
            TryAdd(HuntPointMacroSettings.DefaultStartMacroId);
            TryAdd(HuntPointMacroSettings.DefaultSlowMacroId);
        }

        // Next prefer the user's own pinned collection order.
        foreach (var id in library.Collection)
        {
            if (isS && id is HuntPointMacroSettings.DefaultStartMacroId or HuntPointMacroSettings.DefaultSlowMacroId) continue;
            TryAdd(id);
        }
        // Finally fall back to any remaining custom entries so there are 1-2 examples whenever available.
        foreach (var entry in library.Entries)
        {
            if (entry.BuiltIn) continue;
            if (isS && entry.Id is HuntPointMacroSettings.DefaultStartMacroId or HuntPointMacroSettings.DefaultSlowMacroId) continue;
            TryAdd(entry.Id);
        }
        if (isS && picked.Count == 0)
        {
            foreach (var id in library.Collection) TryAdd(id);
            foreach (var entry in library.Entries)
                if (!entry.BuiltIn) TryAdd(entry.Id);
        }
        return picked;
    }

    private static void EnsureDefaultMacrosSeeded(HuntTrainSettings settings, HuntMacroLibrary? library, bool isS, float scale, Action saveConfig)
    {
        if (settings.QuickBarMacrosSeeded || library == null) return;
        settings.QuickBarMacroIds ??= new();
        if (settings.QuickBarMacroIds.Count > 0)
        {
            settings.QuickBarMacrosSeeded = true;
            saveConfig();
            return;
        }
        var defaults = PickDefaultMacroIds(library, isS, 2);
        settings.QuickBarMacrosSeeded = true;
        if (defaults.Count > 0)
        {
            settings.QuickBarMacroIds.AddRange(defaults);
            if (settings.QuickBarSize.Y > 0 && settings.QuickBarSize.Y < 108f * scale)
            {
                settings.QuickBarSize = Vector2.Zero;
                if (isS) _resetSSize = true;
                else _resetASize = true;
            }
        }
        saveConfig();
    }

    private static bool DrawMacroDock(
        HuntTrainSettings settings,
        Action saveConfig,
        HuntMacroLibrary? library,
        Action<HuntMacroEntry> onUseMacro,
        Vector2 winPos,
        Vector2 winSize,
        Vector4 accent,
        float scale,
        string tag)
    {
        settings.QuickBarMacroIds ??= new();
        var dragging = HuntQuickBarDrag.Active;
        var hasIds = settings.QuickBarMacroIds.Count > 0;
        var hoveredChip = false;

        var draw = ImGui.GetWindowDrawList();
        var sepPos = ImGui.GetCursorScreenPos();
        var sepW = ImGui.GetContentRegionAvail().X;
        draw.AddLine(new Vector2(sepPos.X, sepPos.Y), new Vector2(sepPos.X + sepW, sepPos.Y),
            ImGui.GetColorU32(new Vector4(0.38f, 0.47f, 0.63f, 0.45f)), 1f);
        ImGui.Dummy(new Vector2(0f, 5f * scale));

        var smallH = 23f * scale;
        var dockRight = winPos.X + ImGui.GetWindowContentRegionMax().X;
        if (hasIds && library != null)
        {
            var removedIdx = -1;
            var moveFrom = -1;
            var moveTo = -1;
            for (int i = 0; i < settings.QuickBarMacroIds.Count; i++)
            {
                var id = settings.QuickBarMacroIds[i];
                var entry = library.Find(id);
                if (entry == null) { removedIdx = i; continue; }
                var label = entry.Name.Length > 10 ? entry.Name[..10] + "…" : entry.Name;
                if (i > 0) FlowSameLine(dockRight, MeasureBtn(label, smallH, scale), 4f * scale);
                if (ActionBtn(entry.CopyOnly ? FontAwesomeIcon.Clipboard : FontAwesomeIcon.Bolt, label,
                    $"QBM_{tag}_{id}_{i}", true,
                    $"{entry.Name}\n{(entry.CopyOnly ? "左键复制正文" : "左键发送该预存宏")}\n右键调整顺序或移出",
                    QuickBtnTone.Neutral, smallH, scale, out var chipHovered))
                {
                    onUseMacro(entry);
                }
                if (chipHovered) hoveredChip = true;
                if (ImGui.BeginPopupContextItem($"##QBMM_{tag}_{id}_{i}"))
                {
                    if (ImGui.MenuItem("左移", enabled: i > 0)) { moveFrom = i; moveTo = i - 1; }
                    if (ImGui.MenuItem("右移", enabled: i + 1 < settings.QuickBarMacroIds.Count)) { moveFrom = i; moveTo = i + 1; }
                    if (ImGui.MenuItem("移出悬浮条")) removedIdx = i;
                    ImGui.EndPopup();
                }
            }
            if (removedIdx >= 0) { settings.QuickBarMacroIds.RemoveAt(removedIdx); saveConfig(); }
            else if (moveFrom >= 0 && moveTo >= 0 && moveTo < settings.QuickBarMacroIds.Count)
            {
                (settings.QuickBarMacroIds[moveFrom], settings.QuickBarMacroIds[moveTo]) =
                    (settings.QuickBarMacroIds[moveTo], settings.QuickBarMacroIds[moveFrom]);
                saveConfig();
            }
        }

        if (!dragging)
        {
            var hintText = hasIds ? "＋ 从「功能」拖宏拼接" : "可从「功能」拖拽自定义宏到此处拼接";
            var hintSize = ImGui.CalcTextSize(hintText);
            var hintCol = new Vector4(0.64f, 0.72f, 0.84f, hasIds ? 0.58f : 0.72f);
            var drewHint = false;
            if (hasIds)
            {
                var curRight = ImGui.GetItemRectMax().X;
                if (curRight + 8f * scale + hintSize.X <= dockRight)
                {
                    ImGui.SameLine(0, 8f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(hintCol, hintText);
                    drewHint = true;
                }
            }
            else
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(hintCol, hintText);
                drewHint = true;
            }
            if (drewHint && ImGui.IsItemHovered())
                ImGui.SetTooltip("打开「功能」窗口，把任意自定义宏拖拽到悬浮窗即可拼接；\n右键已有宏芯片可调整顺序或移出。");
        }
        else if (HuntQuickBarDrag.MacroId is { } dragId)
        {
            var label = $"+ 松开添加「{HuntQuickBarDrag.MacroName}」";
            var ts = ImGui.CalcTextSize(label);
            var dropSize = new Vector2(ts.X + 16f * scale, smallH);
            if (hasIds) FlowSameLine(dockRight, dropSize.X, 6f * scale);
            var dropPos = ImGui.GetCursorScreenPos();
            ImGui.Dummy(dropSize);
            var overWin = ImGui.IsMouseHoveringRect(winPos, winPos + winSize, false);
            draw.AddRectFilled(dropPos, dropPos + dropSize, ImGui.GetColorU32(accent with { W = overWin ? 0.34f : 0.16f }), 5f * scale);
            draw.AddRect(dropPos, dropPos + dropSize, ImGui.GetColorU32(accent with { W = overWin ? 0.95f : 0.55f }), 5f * scale);
            draw.AddText(new Vector2(dropPos.X + 8f * scale, dropPos.Y + (dropSize.Y - ts.Y) * 0.5f), ImGui.GetColorU32(Vector4.One), label);
            if (overWin)
            {
                draw.AddRect(winPos, winPos + winSize, ImGui.GetColorU32(accent with { W = 0.90f }), 10f * scale, ImDrawFlags.None, 2f * scale);
                if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
                {
                    if (!settings.QuickBarMacroIds.Contains(dragId))
                    {
                        settings.QuickBarMacroIds.Add(dragId);
                        saveConfig();
                    }
                    HuntQuickBarDrag.Clear();
                }
            }
        }
        return hoveredChip;
    }

    private static void DrawContextMenu(HuntTrainSettings settings, Action saveConfig,
        bool canUndo, Action onUndo,
        (bool Enabled, string Label, Action Action)? triggerItem,
        bool allowOpenPopup,
        string popupId)
    {
        if (allowOpenPopup && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)
            && !ImGui.IsPopupOpen(string.Empty, ImGuiPopupFlags.AnyPopupId)
            && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            ImGui.OpenPopup(popupId);
        }
        if (!ImGui.BeginPopup(popupId)) return;
        if (ImGui.MenuItem("撤回", enabled: canUndo)) onUndo();
        if (triggerItem is { } trigger && ImGui.MenuItem(trigger.Label, enabled: trigger.Enabled)) trigger.Action();
        if (ImGui.MenuItem("恢复默认大小"))
        {
            settings.QuickBarSize = Vector2.Zero;
            saveConfig();
            if (popupId.Contains("QBA", StringComparison.Ordinal)) _resetASize = true;
            else _resetSSize = true;
        }
        ImGui.EndPopup();
    }
}
