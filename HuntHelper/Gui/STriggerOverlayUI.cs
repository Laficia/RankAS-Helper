using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using HuntHelper.Managers;
using HuntHelper.Utilities;

namespace HuntHelper.Gui;

/// <summary>
/// Compact Plan-C floating HUD ("精致数字微卡 · 紧凑版") for 2.0-7.0 S-rank spawning counters,
/// FATE chains, Nunyunuwi no-fail countdown, Wee Ea headcounts and ET/moon windows.
/// Opt-in (defaults off) and visible ONLY when the player is on a matching S-rank map.
/// </summary>
internal sealed class STriggerOverlayUI
{
    private static readonly Vector4 AccentS = new(0.60f, 0.39f, 0.92f, 1.0f);
    private static readonly Vector4 SuccessCol = new(0.20f, 0.78f, 0.49f, 1.0f);
    private static readonly Vector4 CyanCol = new(0.24f, 0.69f, 0.98f, 1.0f);
    private static readonly Vector4 WarnCol = new(0.92f, 0.64f, 0.18f, 1.0f);
    private static readonly Vector4 DangerCol = new(0.88f, 0.32f, 0.32f, 1.0f);

    private readonly STriggerOverlayService _service;
    private readonly Configuration _config;
    private bool _resetSize;

    public STriggerOverlayUI(STriggerOverlayService service, Configuration config)
    {
        _service = service;
        _config = config;
    }

    public void Draw()
    {
        if (!_config.ShowSTriggerOverlay) return;
        if (_service.CurrentScope is not { Valid: true } scope || _service.CurrentZone is not { } zone) return;
        if (_config.STriggerOverlayActionMapsOnly && !zone.HasActionableTracker) return;

        var scale = ImGuiHelpers.GlobalScale;
        var opacity = Math.Clamp(_config.WindowBgOpacity, 0.15f, 1.0f);
        using var surface = TrainTheme.NativeSurface(scale);
        using var polish = TrainTheme.Polish(scale);

        var isLight = TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface;
        var bg = isLight
            ? new Vector4(0.95f, 0.96f, 0.99f, opacity)
            : new Vector4(0.09f, 0.11f, 0.16f, opacity);
        var border = isLight
            ? new Vector4(0.60f, 0.64f, 0.72f, 0.72f)
            : new Vector4(0.38f, 0.42f, 0.54f, 0.52f);
        var textCol = isLight ? new Vector4(0.11f, 0.13f, 0.17f, 1f) : new Vector4(0.96f, 0.97f, 1f, 1f);
        var mutedCol = isLight ? new Vector4(0.42f, 0.46f, 0.54f, 1f) : new Vector4(0.60f, 0.65f, 0.74f, 1f);
        var trackBg = isLight ? new Vector4(0.82f, 0.85f, 0.91f, 0.92f) : new Vector4(1f, 1f, 1f, 0.12f);

        var isCompactCenter = zone.Special == STriggerSpecialKind.WeeEaCensus;
        var defaultW = (isCompactCenter ? 196f : 226f) * scale;
        var minW = 186f * scale;
        var maxW = 320f * scale;

        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.AlwaysAutoResize;

        if (_config.STriggerOverlayPos.X >= 0 && _config.STriggerOverlayPos.Y >= 0)
            ImGui.SetNextWindowPos(_config.STriggerOverlayPos, ImGuiCond.FirstUseEver);

        if (_resetSize)
        {
            ImGui.SetNextWindowSize(new Vector2(defaultW, 0f), ImGuiCond.Always);
            _resetSize = false;
        }
        else if (_config.STriggerOverlaySize.X >= minW && _config.STriggerOverlaySize.X <= maxW)
        {
            ImGui.SetNextWindowSize(new Vector2(_config.STriggerOverlaySize.X, 0f), ImGuiCond.FirstUseEver);
        }
        else
        {
            ImGui.SetNextWindowSize(new Vector2(defaultW, 0f), ImGuiCond.Always);
        }
        ImGui.SetNextWindowSizeConstraints(new Vector2(minW, 48f * scale), new Vector2(maxW, 440f * scale));

        ImGui.PushStyleColor(ImGuiCol.WindowBg, bg);
        ImGui.PushStyleColor(ImGuiCol.Border, border);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(11f, 8f) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(4f, 4f) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f * scale);

        if (ImGui.Begin("S怪触发悬浮窗###HHTSTriggerOverlay", flags))
        {
            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            SaveBoundsIfChanged(winPos, winSize);

            var stripeCol = ResolveLeftStripeColor(scope, zone);
            ImGui.GetWindowDrawList().AddRectFilled(
                new Vector2(winPos.X, winPos.Y + 4f * scale),
                new Vector2(winPos.X + 3f * scale, winPos.Y + winSize.Y - 4f * scale),
                ImGui.GetColorU32(stripeCol), 1.5f * scale);

            DrawHeader(scope, zone, textCol, mutedCol, scale);

            var winState = STriggerCatalog.EvaluateWindow(zone.TerritoryId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            if (zone.Special == STriggerSpecialKind.WeeEaCensus)
            {
                DrawWeeEaCard(textCol, mutedCol, trackBg, isLight, scale);
            }
            else if (zone.Special == STriggerSpecialKind.NoFailFateHour)
            {
                DrawNoFailCard(scope, textCol, mutedCol, trackBg, scale);
            }
            else if (zone.FateWatch != null)
            {
                DrawFateCard(scope, zone, textCol, mutedCol, trackBg, isLight, scale);
            }
            else if (zone.RuleList.Count > 0)
            {
                DrawMetricRows(scope, zone, textCol, mutedCol, trackBg, scale);
            }
            else if (winState != null)
            {
                ImGui.Dummy(new Vector2(0, 1f * scale));
                DrawStatusPill(winState.Text, winState.IsOpen ? SuccessCol : WarnCol, isLight, scale);
            }

            if (!string.IsNullOrEmpty(_service.LastNotice))
            {
                ImGui.PushTextWrapPos(0);
                ImGui.TextColored(SuccessCol, _service.LastNotice);
                ImGui.PopTextWrapPos();
            }

            DrawFooterHint(zone, winState, mutedCol, scale);
            DrawContextMenu(scope, zone);
        }
        ImGui.End();

        ImGui.PopStyleVar(5);
        ImGui.PopStyleColor(2);
    }

    private Vector4 ResolveLeftStripeColor(STriggerScope scope, STriggerZoneDef zone)
    {
        if (zone.Special == STriggerSpecialKind.WeeEaCensus)
            return (_service.LastWeeEa?.NearbyCount ?? 0) >= STriggerCatalog.WeeEaGoal ? SuccessCol : AccentS;

        if (zone.Special == STriggerSpecialKind.NoFailFateHour && _service.CurrentNoFailSummary is { } nf)
            return nf.Remaining <= TimeSpan.Zero ? SuccessCol : AccentS;

        if (zone.FateWatch != null && _service.CurrentFateSummary?.TargetActive == true)
            return SuccessCol;

        if (zone.RuleList.Count > 0)
        {
            var allDone = true;
            var hasTarget = false;
            foreach (var r in zone.RuleList)
            {
                if (r.IsProbabilistic) continue;
                hasTarget = true;
                if (_service.GetCount(scope, r.Key) < r.Goal) { allDone = false; break; }
            }
            if (hasTarget && allDone) return SuccessCol;
        }
        return AccentS;
    }

    private void DrawHeader(STriggerScope scope, STriggerZoneDef zone, Vector4 textCol, Vector4 mutedCol, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        var font = ImGui.GetFont();
        var titleSize = ImGui.GetFontSize() * 1.06f;
        var pos = ImGui.GetCursorScreenPos();
        var title = $"{zone.HuntNameCn} · {zone.Expansion}";
        var closeW = 18f * scale;
        var maxTitleW = MathF.Max(80f * scale, ImGui.GetContentRegionAvail().X - closeW);
        draw.AddText(font, titleSize, new Vector2(pos.X + 2f * scale, pos.Y), ImGui.GetColorU32(textCol), title);
        ImGui.Dummy(new Vector2(maxTitleW, MathF.Max(ImGui.GetTextLineHeight(), titleSize)));

        ImGui.SameLine(0, 2f * scale);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.Text, mutedCol);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(3f, 0f) * scale);
        if (ImGui.SmallButton("×##CloseSTrigger"))
        {
            _config.ShowSTriggerOverlay = false;
            _config.Save();
        }
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("关闭触发悬浮窗（右键、S车设置或 /hhsc 可重新打开）");

        var sub = scope.Instance > 0 ? $"{zone.ZoneCn} · {scope.Instance}线" : zone.ZoneCn;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 2f * scale);
        ImGui.TextColored(mutedCol, sub);
    }

    private void DrawMetricRows(STriggerScope scope, STriggerZoneDef zone, Vector4 textCol, Vector4 mutedCol, Vector4 trackBg, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        var font = ImGui.GetFont();
        var bigFontSize = ImGui.GetFontSize() * 1.18f;
        var smallFontSize = ImGui.GetFontSize() * 0.90f;

        ImGui.Dummy(new Vector2(0, 1f * scale));
        foreach (var rule in zone.RuleList)
        {
            var count = _service.GetCount(scope, rule.Key);
            var done = !rule.IsProbabilistic && count >= rule.Goal;
            var frac = rule.IsProbabilistic
                ? (count > 0 ? 1f : 0f)
                : Math.Clamp(count / (float)Math.Max(1, rule.Goal), 0f, 1f);
            var barCol = done ? SuccessCol : rule.IsProbabilistic ? CyanCol : AccentS;
            var numCol = done ? SuccessCol : textCol;

            ImGui.PushID(rule.Key);
            var rowPos = ImGui.GetCursorScreenPos();
            var rowW = ImGui.GetContentRegionAvail().X;
            var rowH = MathF.Max(22f * scale, bigFontSize + 2f * scale);

            var mainStr = count.ToString();
            var suffixStr = rule.IsProbabilistic ? " 次" : $"/{rule.Goal}";
            var mainW = MeasureFontText(mainStr, bigFontSize).X;
            var sufW = MeasureFontText(suffixStr, smallFontSize).X;
            var numBlockW = mainW + sufW;

            // Left label
            var labelY = rowPos.Y + (rowH - ImGui.GetTextLineHeight()) * 0.5f;
            var labelTxt = ShortRuleLabel(rule.Label);
            draw.AddText(new Vector2(rowPos.X + 2f * scale, labelY), ImGui.GetColorU32(textCol), labelTxt);

            // Subtle compact - / + circular buttons next to the label
            var btnSz = 16f * scale;
            var labelW = ImGui.CalcTextSize(labelTxt).X;
            var btnStartX = rowPos.X + 2f * scale + labelW + 6f * scale;
            var maxBtnX = rowPos.X + rowW - numBlockW - btnSz * 2f - 8f * scale;
            if (btnStartX <= maxBtnX)
            {
                var btnY = rowPos.Y + (rowH - btnSz) * 0.5f;
                ImGui.SetCursorScreenPos(new Vector2(btnStartX, btnY));
                if (DrawTinyCircleButton("−", btnSz, mutedCol, scale))
                    _service.AdjustCount(scope, rule.Key, -1);
                ImGui.SetCursorScreenPos(new Vector2(btnStartX + btnSz + 4f * scale, btnY));
                if (DrawTinyCircleButton("+", btnSz, mutedCol, scale))
                    _service.AdjustCount(scope, rule.Key, 1);
            }

            // Right big tabular count + muted denominator
            var numX = rowPos.X + rowW - numBlockW;
            draw.AddText(font, bigFontSize, new Vector2(numX, rowPos.Y + (rowH - bigFontSize) * 0.5f),
                ImGui.GetColorU32(numCol), mainStr);
            draw.AddText(font, smallFontSize, new Vector2(numX + mainW, rowPos.Y + (rowH - smallFontSize) * 0.55f),
                ImGui.GetColorU32(mutedCol), suffixStr);

            // Thin 3px rounded glowing progress underline
            var lineY = rowPos.Y + rowH + 2f * scale;
            var lineH = 3f * scale;
            draw.AddRectFilled(
                new Vector2(rowPos.X + 2f * scale, lineY),
                new Vector2(rowPos.X + rowW, lineY + lineH),
                ImGui.GetColorU32(trackBg), lineH * 0.5f);
            if (frac > 0f)
            {
                var fillW = MathF.Max(lineH * 1.4f, (rowW - 2f * scale) * frac);
                draw.AddRectFilled(
                    new Vector2(rowPos.X + 2f * scale, lineY),
                    new Vector2(rowPos.X + 2f * scale + fillW, lineY + lineH),
                    ImGui.GetColorU32(barCol), lineH * 0.5f);
            }

            ImGui.SetCursorScreenPos(new Vector2(rowPos.X, lineY + lineH + 4f * scale));
            ImGui.Dummy(new Vector2(rowW, 0));
            ImGui.PopID();
        }
    }

    private void DrawFateCard(STriggerScope scope, STriggerZoneDef zone, Vector4 textCol, Vector4 mutedCol, Vector4 trackBg, bool isLight, float scale)
    {
        var watch = zone.FateWatch!;
        var sum = _service.CurrentFateSummary;
        var active = sum?.TargetActive == true;
        var pillCol = active ? SuccessCol : mutedCol;
        var statusTxt = active
            ? $"● {ShortFateName(watch.FateName)} {sum!.TargetStatus}"
            : $"○ {ShortFateName(watch.FateName)} {(string.IsNullOrEmpty(sum?.TargetStatus) ? "未刷新" : sum.TargetStatus)}";

        ImGui.Dummy(new Vector2(0, 1f * scale));
        DrawStatusPill(statusTxt, pillCol, isLight, scale);

        var chainRule = zone.RuleList.Count > 0 ? zone.RuleList[0] : null;
        if (chainRule != null && watch.ChainGoal > 0)
        {
            var count = _service.GetCount(scope, chainRule.Key);
            var frac = Math.Clamp(count / (float)watch.ChainGoal, 0f, 1f);
            var ringCol = count >= watch.ChainGoal ? SuccessCol : active ? SuccessCol : AccentS;

            ImGui.Dummy(new Vector2(0, 2f * scale));
            var startPos = ImGui.GetCursorScreenPos();
            var radius = 21f * scale;
            var center = startPos + new Vector2(radius + 4f * scale, radius + 2f * scale);
            DrawRingGauge(center, radius, 3.8f * scale, frac, trackBg, ringCol,
                count.ToString(), $"/{watch.ChainGoal}", textCol, mutedCol, scale);

            var rightX = startPos.X + radius * 2f + 16f * scale;
            var textBaseY = startPos.Y + 4f * scale;
            ImGui.SetCursorScreenPos(new Vector2(rightX, textBaseY));
            ImGui.TextColored(textCol, "连续完成");

            var secondLine = watch.PlaceholderLevel > 0
                ? $"{watch.PlaceholderLevel}级占位 {sum?.PlaceholderLevelCount ?? 0}/2"
                : (sum?.ActiveMutexNames.Count > 0 ? $"互斥：{string.Join("、", sum.ActiveMutexNames)}" : "无互斥危命");
            ImGui.SetCursorScreenPos(new Vector2(rightX, textBaseY + ImGui.GetTextLineHeight() + 2f * scale));
            ImGui.TextColored(sum?.ActiveMutexNames.Count > 0 ? WarnCol : mutedCol, secondLine);

            var btnY = textBaseY + ImGui.GetTextLineHeight() * 2f + 5f * scale;
            var btnSz = 16f * scale;
            ImGui.SetCursorScreenPos(new Vector2(rightX, btnY));
            if (DrawTinyCircleButton("−", btnSz, mutedCol, scale))
                _service.AdjustCount(scope, chainRule.Key, -1);
            ImGui.SetCursorScreenPos(new Vector2(rightX + btnSz + 5f * scale, btnY));
            if (DrawTinyCircleButton("+", btnSz, mutedCol, scale))
                _service.AdjustCount(scope, chainRule.Key, 1);

            var rowBottom = MathF.Max(center.Y + radius + 3f * scale, btnY + btnSz + 2f * scale);
            ImGui.SetCursorScreenPos(new Vector2(startPos.X, rowBottom));
            ImGui.Dummy(new Vector2(ImGui.GetContentRegionAvail().X, 0));
        }
        else
        {
            if (sum?.ActiveMutexNames.Count > 0)
                ImGui.TextColored(WarnCol, $"互斥：{string.Join("、", sum.ActiveMutexNames)}");
        }

        if (!string.IsNullOrEmpty(sum?.LastOutcome))
            ImGui.TextColored(sum.LastSuccess == false ? DangerCol : SuccessCol, sum.LastOutcome);
    }

    private void DrawNoFailCard(STriggerScope scope, Vector4 textCol, Vector4 mutedCol, Vector4 trackBg, float scale)
    {
        var sum = _service.CurrentNoFailSummary;
        ImGui.Dummy(new Vector2(0, 2f * scale));
        var startPos = ImGui.GetCursorScreenPos();
        var radius = 23f * scale;
        var center = startPos + new Vector2(radius + 4f * scale, radius + 2f * scale);

        var done = sum != null && sum.Remaining <= TimeSpan.Zero;
        var frac = sum == null ? 0f : (float)Math.Clamp(sum.Elapsed.TotalMinutes / 60.0, 0.0, 1.0);
        var mainTxt = sum == null ? "--:--" : done ? "已满" : $"{(int)sum.Remaining.TotalMinutes:00}:{sum.Remaining.Seconds:00}";
        DrawRingGauge(center, radius, 3.8f * scale, frac, trackBg, done ? SuccessCol : AccentS,
            mainTxt, "", done ? SuccessCol : textCol, mutedCol, scale);

        var rightX = startPos.X + radius * 2f + 16f * scale;
        var baseY = startPos.Y + 6f * scale;
        ImGui.SetCursorScreenPos(new Vector2(rightX, baseY));
        ImGui.TextColored(textCol, "无失败计时");
        ImGui.SetCursorScreenPos(new Vector2(rightX, baseY + ImGui.GetTextLineHeight() + 2f * scale));
        ImGui.TextColored(mutedCol, $"进行中 {sum?.ActiveFateCount ?? 0} 个");
        ImGui.SetCursorScreenPos(new Vector2(rightX, baseY + ImGui.GetTextLineHeight() * 2f + 5f * scale));
        if (ImGui.SmallButton("重置"))
            _service.ResetNoFail(scope);

        var bottom = center.Y + radius + 3f * scale;
        ImGui.SetCursorScreenPos(new Vector2(startPos.X, bottom));
        ImGui.Dummy(new Vector2(ImGui.GetContentRegionAvail().X, 0));

        if (!string.IsNullOrEmpty(sum?.LastFailedText))
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(DangerCol, sum.LastFailedText);
            ImGui.PopTextWrapPos();
        }
    }

    private void DrawWeeEaCard(Vector4 textCol, Vector4 mutedCol, Vector4 trackBg, bool isLight, float scale)
    {
        var census = _service.LastWeeEa;
        var nearby = census?.NearbyCount ?? 0;
        var unique = census?.UniqueNearbyOwners ?? 0;
        var totalVis = census?.TotalVisibleCount ?? 0;
        var ready = nearby >= STriggerCatalog.WeeEaGoal;
        var frac = Math.Clamp(nearby / (float)STriggerCatalog.WeeEaGoal, 0f, 1f);
        var ringCol = ready ? SuccessCol : CyanCol;

        ImGui.Dummy(new Vector2(0, 2f * scale));
        var availW = ImGui.GetContentRegionAvail().X;
        var radius = 25f * scale;
        var startPos = ImGui.GetCursorScreenPos();
        var center = new Vector2(startPos.X + availW * 0.5f, startPos.Y + radius + 2f * scale);
        DrawRingGauge(center, radius, 4.2f * scale, frac, trackBg, ringCol,
            nearby.ToString(), $"/{STriggerCatalog.WeeEaGoal}", ready ? SuccessCol : textCol, mutedCol, scale);

        ImGui.SetCursorScreenPos(new Vector2(startPos.X, center.Y + radius + 6f * scale));
        var statText = $"去重主人 {unique} 人 · 视野 {totalVis} 只";
        var statW = ImGui.CalcTextSize(statText).X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (availW - statW) * 0.5f));
        ImGui.TextColored(mutedCol, statText);

        var btnLbl = "复制人数";
        var btnW = ImGui.CalcTextSize(btnLbl).X + 20f * scale;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (availW - btnW) * 0.5f));
        var btnBg = isLight ? new Vector4(0.86f, 0.89f, 0.94f, 0.95f) : new Vector4(1f, 1f, 1f, 0.08f);
        var btnHover = isLight ? new Vector4(0.79f, 0.84f, 0.92f, 0.98f) : new Vector4(1f, 1f, 1f, 0.16f);
        ImGui.PushStyleColor(ImGuiCol.Button, btnBg);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, btnHover);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 12f * scale);
        if (ImGui.Button(btnLbl, new Vector2(btnW, 22f * scale)))
            ImGui.SetClipboardText($"天外天垓小异亚：附近 {nearby}/{STriggerCatalog.WeeEaGoal}（去重 {unique} 人）");
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("复制当前 10m 内小异亚统计到剪贴板");
    }

    private static void DrawFooterHint(STriggerZoneDef zone, STriggerWindowState? winState, Vector4 mutedCol, float scale)
    {
        ImGui.Dummy(new Vector2(0, 1f * scale));
        var hasRule = zone.RuleList.Count > 0 || zone.FateWatch != null || zone.Special != STriggerSpecialKind.None;
        var hintText = winState != null && hasRule
            ? $"{(winState.IsOpen ? "✓ 窗口中" : "○ 未到窗口")} · 条件悬停查看"
            : zone.Special == STriggerSpecialKind.WeeEaCensus
                ? "10m内自动清点 · 右键设置"
                : zone.FateWatch is { ChainGoal: > 0 }
                    ? "失败自动归零 · 条件悬停查看"
                    : "触发条件 · 悬停查看";

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 2f * scale);
        ImGui.TextColored(mutedCol, hintText);
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted($"{zone.HuntNameCn}（{zone.ZoneCn}）");
            ImGui.TextDisabled(zone.Method);
            if (!string.IsNullOrEmpty(zone.ShortHint))
                ImGui.TextDisabled(zone.ShortHint);
            if (winState != null)
                ImGui.TextColored(winState.IsOpen ? SuccessCol : WarnCol, winState.Text);
            if (zone.FateWatch != null && !string.IsNullOrEmpty(zone.FateWatch.MutexHint))
                ImGui.TextDisabled(zone.FateWatch.MutexHint);
            ImGui.EndTooltip();
        }
    }

    private static void DrawStatusPill(string text, Vector4 accent, bool isLight, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var pad = new Vector2(7f, 2f) * scale;
        var sz = ImGui.CalcTextSize(text);
        var box = sz + pad * 2f;
        var bg = isLight ? accent with { W = 0.14f } : accent with { W = 0.22f };
        var border = accent with { W = 0.45f };
        draw.AddRectFilled(pos, pos + box, ImGui.GetColorU32(bg), box.Y * 0.5f);
        draw.AddRect(pos, pos + box, ImGui.GetColorU32(border), box.Y * 0.5f, ImDrawFlags.None, 1f);
        draw.AddText(pos + pad, ImGui.GetColorU32(accent), text);
        ImGui.Dummy(box);
    }

    private static void DrawRingGauge(
        Vector2 center, float radius, float thickness, float fraction,
        Vector4 trackColor, Vector4 arcColor,
        string mainText, string suffixText,
        Vector4 textCol, Vector4 mutedCol, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        var font = ImGui.GetFont();
        draw.AddCircle(center, radius, ImGui.GetColorU32(trackColor), 40, thickness);

        var clamped = Math.Clamp(fraction, 0f, 1f);
        if (clamped > 0.001f)
        {
            const float startAngle = -MathF.PI * 0.5f;
            var endAngle = startAngle + clamped * MathF.PI * 2f;
            draw.PathArcTo(center, radius, startAngle, endAngle, 40);
            draw.PathStroke(ImGui.GetColorU32(arcColor), ImDrawFlags.None, thickness);
        }

        var mainSize = ImGui.GetFontSize() * (string.IsNullOrEmpty(suffixText) ? 0.92f : 1.18f);
        var sufSize = ImGui.GetFontSize() * 0.80f;
        var mainW = MeasureFontText(mainText, mainSize).X;
        var sufW = string.IsNullOrEmpty(suffixText) ? 0f : MeasureFontText(suffixText, sufSize).X;
        var x = center.X - (mainW + sufW) * 0.5f;
        draw.AddText(font, mainSize, new Vector2(x, center.Y - mainSize * 0.5f), ImGui.GetColorU32(textCol), mainText);
        if (!string.IsNullOrEmpty(suffixText))
            draw.AddText(font, sufSize, new Vector2(x + mainW, center.Y - sufSize * 0.42f), ImGui.GetColorU32(mutedCol), suffixText);
    }

    private static bool DrawTinyCircleButton(string symbol, float size, Vector4 fg, float scale)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##tc_{symbol}_{pos.X:0}_{pos.Y:0}", new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();
        var draw = ImGui.GetWindowDrawList();
        var center = pos + new Vector2(size * 0.5f);
        var bgCol = active
            ? new Vector4(1f, 1f, 1f, 0.24f)
            : hovered
                ? new Vector4(1f, 1f, 1f, 0.14f)
                : new Vector4(1f, 1f, 1f, 0.05f);
        draw.AddCircleFilled(center, size * 0.5f, ImGui.GetColorU32(bgCol), 16);
        draw.AddCircle(center, size * 0.5f, ImGui.GetColorU32(fg with { W = hovered ? 0.85f : 0.48f }), 16, 1f);
        var tsz = ImGui.CalcTextSize(symbol);
        draw.AddText(center - tsz * 0.5f - new Vector2(0, 0.5f * scale), ImGui.GetColorU32(hovered ? Vector4.One : fg), symbol);
        return clicked;
    }

    private static Vector2 MeasureFontText(string text, float fontSize)
    {
        var baseSize = MathF.Max(1f, ImGui.GetFontSize());
        return ImGui.CalcTextSize(text) * (fontSize / baseSize);
    }

    private static string ShortRuleLabel(string label) => label switch
    {
        "亚拉戈奇美拉" => "奇美拉",
        "美拉西迪亚薇薇尔飞龙" => "飞龙",
        "破裂的隆卡人偶" => "隆卡人偶",
        "破裂的隆卡石蒺藜" => "石蒺藜",
        "破裂的隆卡器皿" => "隆卡器皿",
        "3级拉诺西亚土壤" => "3级土壤",
        "拉诺西亚韭葱" => "韭葱",
        "厄尔庇斯之鸟蛋(×5)" => "鸟蛋(×5)",
        "舍弃秧鸡胸脯肉" => "秧鸡肉",
        "舍弃任意物品" => "舍弃次数",
        _ => label,
    };

    private static string ShortFateName(string name) => name switch
    {
        "恶魔的火种——饮火魔" => "饮火魔",
        "龙卵引起的战争" => "龙卵战争",
        "石人英雄——格尔该朝鲁" => "石人英雄",
        _ => name,
    };

    private void DrawContextMenu(STriggerScope scope, STriggerZoneDef zone)
    {
        if (!ImGui.BeginPopupContextWindow("##STriggerCtx", ImGuiPopupFlags.MouseButtonRight | ImGuiPopupFlags.NoOpenOverItems))
            return;

        if (zone.HasActionableTracker && ImGui.MenuItem("重置本图计数"))
            _service.ResetZone(scope);

        var autoCount = _config.STriggerOverlayAutoCount;
        if (ImGui.MenuItem("自动计数", "", ref autoCount))
        {
            _config.STriggerOverlayAutoCount = autoCount;
            _config.Save();
        }

        var actionOnly = _config.STriggerOverlayActionMapsOnly;
        if (ImGui.MenuItem("仅在计数/FATE/小异亚地图显示", "", ref actionOnly))
        {
            _config.STriggerOverlayActionMapsOnly = actionOnly;
            _config.Save();
        }

        if (ImGui.MenuItem("恢复默认大小"))
            _resetSize = true;

        ImGui.Separator();
        if (ImGui.MenuItem("关闭触发悬浮窗"))
        {
            _config.ShowSTriggerOverlay = false;
            _config.Save();
        }
        ImGui.EndPopup();
    }

    private void SaveBoundsIfChanged(Vector2 pos, Vector2 size)
    {
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
        if (Vector2.DistanceSquared(_config.STriggerOverlayPos, pos) > 4f ||
            MathF.Abs(_config.STriggerOverlaySize.X - size.X) > 4f)
        {
            _config.STriggerOverlayPos = pos;
            _config.STriggerOverlaySize = size;
            _config.Save();
        }
    }
}
