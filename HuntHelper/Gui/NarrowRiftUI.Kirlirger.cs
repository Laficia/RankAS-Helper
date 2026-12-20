using Dalamud.Bindings.ImGui;
using HuntHelper.Managers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Gui;

internal sealed partial class NarrowRiftUI
{
    private string _kirlDcFilter = "";
    private int? _kirlSelectedPointId;
    private KirlirgerSnapshot? _kirlSnapshot;
    private Task<KirlirgerSnapshot>? _kirlTask;
    private CancellationTokenSource? _kirlCts;
    private string _kirlError = "";
    private string _kirlActionStatus = "";

    private static readonly TimeSpan KirlAutoRefreshInterval = BucketFeedCache.DefaultTtl;

    private void EnsureKirlirgerFresh()
    {
        if (_kirlTask != null) return;
        if (_kirlSnapshot == null || DateTimeOffset.UtcNow - _kirlSnapshot.FetchedAt >= KirlAutoRefreshInterval)
            RequestKirlirgerFetch(forceRefresh: false);
    }

    private void RequestKirlirgerFetch(bool forceRefresh = false)
    {
        CancelKirlirgerRequest();
        _kirlCts = new CancellationTokenSource();
        _kirlError = "";
        var token = _kirlCts.Token;
        var dc = _kirlDcFilter;
        _kirlTask = Task.Run(() => kirlirgerClient.FetchAsync(dc, forceRefresh, token), token);
    }

    private void CancelKirlirgerRequest()
    {
        if (_kirlCts == null) return;
        try { _kirlCts.Cancel(); } catch { }
        _kirlCts.Dispose();
        _kirlCts = null;
        _kirlTask = null;
    }

    private void PollKirlirgerTask()
    {
        if (_kirlTask is not { IsCompleted: true } task) return;
        _kirlTask = null;
        try
        {
            _kirlSnapshot = task.GetAwaiter().GetResult();
            _kirlError = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _kirlError = ex.Message;
        }
    }

    private void DrawKirlirgerTab(float scale)
    {
        var now = DateTimeOffset.UtcNow;

        // ── Row 1: Unified Header (Title + Summary Badges + DC Filter + Refresh) ──
        ImGui.AlignTextToFramePadding();
        DrawBadge("7.0", TrainTheme.Color(ImGuiCol.Button), Vector4.One, scale);
        ImGui.SameLine(0, 6f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{KirlirgerClient.HuntNameCn} · {KirlirgerClient.ZoneNameCn}");

        if (_kirlSnapshot != null)
        {
            ImGui.SameLine(0, 8f * scale);
            DrawBadge($"强制 {_kirlSnapshot.TotalForced}",
                _kirlSnapshot.TotalForced > 0 ? new Vector4(0.84f, 0.28f, 0.28f, 0.92f) : new Vector4(0.38f, 0.41f, 0.46f, 0.72f),
                Vector4.One, scale);
            ImGui.SameLine(0, 5f * scale);
            DrawBadge($"可触 {_kirlSnapshot.TotalOpenOrForced}/{_kirlSnapshot.TotalWorlds}",
                new Vector4(0.16f, 0.58f, 0.38f, 0.90f), Vector4.One, scale);
            if (_kirlSnapshot.CoolingList.Count > 0)
            {
                ImGui.SameLine(0, 5f * scale);
                DrawBadge($"未进闸 {_kirlSnapshot.CoolingList.Count}", CoolingBadgeBgColor, Vector4.One, scale);
            }
            if (_kirlSnapshot.ActivePoints.Count > 0)
            {
                ImGui.SameLine(0, 5f * scale);
                DrawBadge($"{_kirlSnapshot.ActivePoints.Count}点",
                    new Vector4(0.24f, 0.50f, 0.78f, 0.88f), Vector4.One, scale);
            }
        }

        // Right controls: DC combo + Refresh + stamp
        var loading = _kirlTask != null;
        var cooldown = loading ? 0 : kirlirgerClient.GetRefreshCooldownSeconds();
        var dcComboW = 86f * scale;
        var refLbl = loading ? "刷新中…" : cooldown > 0 ? $"刷新 ({cooldown}s)" : "刷新";
        var refBtnW = ImGui.CalcTextSize(refLbl).X + 16f * scale;
        var stamp = _kirlSnapshot != null ? $"{_kirlSnapshot.FetchedAt.ToLocalTime():HH:mm}" : "";
        var stampW = stamp.Length > 0 ? ImGui.CalcTextSize(stamp).X + 6f * scale : 0f;
        var controlsW = dcComboW + refBtnW + stampW + 10f * scale;
        if (!TryRightAlignSameLine(controlsW, 8f * scale))
            ImGui.Spacing();

        ImGui.SetNextItemWidth(dcComboW);
        if (ImGui.BeginCombo("##KirlDcCombo", string.IsNullOrEmpty(_kirlDcFilter) ? "四大区" : _kirlDcFilter))
        {
            DrawKirlDcOption("", "四大区");
            foreach (var dc in AfkSpotClient.DataCenters)
                DrawKirlDcOption(dc, dc);
            ImGui.EndCombo();
        }
        ImGui.SameLine(0, 6f * scale);
        ImGui.BeginDisabled(loading || cooldown > 0);
        if (new TrainTheme(TrainButtonTone.Accent).Button(refLbl, new Vector2(refBtnW, 0)))
            RequestKirlirgerFetch(forceRefresh: true);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(cooldown > 0
                ? $"刚刚已同步，{cooldown} 秒后可再次手动刷新（5 分钟共享缓存）"
                : $"熊站优先，单点不再查雀巢；超限或仍剩多点时自动结合雀巢取交集{(_kirlSnapshot?.SourceSummary is { Length: > 0 } src ? $"\n本次来源：{src}" : "")}");

        if (stamp.Length > 0)
        {
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(stamp);
        }

        ImGui.Spacing();

        // ── Row 2: Shared Weather Window Banner ──
        var windows = _kirlSnapshot?.NextWindows ?? KirlirgerClient.ScanFogWindows(now, 5);
        DrawKirlirgerWeatherBanner(windows, now, scale);

        if (_kirlError.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(TrainTheme.Danger, $"拉取失败：{_kirlError}");
        }
        else if (!string.IsNullOrEmpty(_kirlSnapshot?.WarningNote))
        {
            ImGui.TextColored(TrainTheme.Warning, _kirlSnapshot.WarningNote);
        }

        ImGui.Spacing();

        // ── Row 3: Interactive Spawn Point Map + Merged Point Cards + Cooling Servers ──
        var statusReserve = _kirlActionStatus.Length > 0 ? 22f * scale : 0f;
        var bodyHeight = MathF.Max(220f * scale, ImGui.GetContentRegionAvail().Y - statusReserve);

        if (_kirlSnapshot == null)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
            ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
            if (ImGui.BeginChild("##KirlLoadingBox", new Vector2(-1, bodyHeight), true))
            {
                var msg = loading ? "正在拉取奥阔帕恰山奇里格实时排点（熊站优先 · 多点合验雀巢 · 5 分钟共享缓存）…" : "点击右上角「刷新」加载奥山奇里格点位地图";
                var a = ImGui.GetContentRegionAvail();
                ImGui.SetCursorPos(new Vector2(MathF.Max(12f, (a.X - ImGui.CalcTextSize(msg).X) * 0.5f), a.Y * 0.44f));
                ImGui.TextUnformatted(msg);
            }
            ImGui.EndChild();
            ImGui.PopStyleColor(2);
        }
        else
        {
            DrawKirlPointMapWorkspace(_kirlSnapshot, bodyHeight, now, scale);
        }

        if (_kirlActionStatus.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(TrainTheme.Success, _kirlActionStatus);
        }
    }

    private void DrawKirlDcOption(string dc, string label)
    {
        if (!ImGui.Selectable(label, _kirlDcFilter == dc) || _kirlDcFilter == dc) return;
        _kirlDcFilter = dc;
        config.KirlirgerDcFilter = dc;
        config.PointCenterDcInitialized = true;
        config.Save();
        _kirlSelectedPointId = null;
        RequestKirlirgerFetch();
    }

    private void DrawKirlPointMapWorkspace(KirlirgerSnapshot snap, float bodyHeight, DateTimeOffset now, float scale)
    {
        var availW = ImGui.GetContentRegionAvail().X;
        var multiBarH = snap.MultiPointWorlds.Count > 0 ? 38f * scale : 0f;
        var mapBudgetH = MathF.Max(200f * scale, bodyHeight - multiBarH - 22f * scale);
        var mapSide = MathF.Floor(Math.Clamp(MathF.Min(mapBudgetH, availW * 0.46f), 220f * scale, 400f * scale));
        var leftColW = mapSide + 6f * scale;

        // Left: HD Urqopacha interactive map
        if (ImGui.BeginChild("##KirlMapCol", new Vector2(leftColW, bodyHeight), false, ImGuiWindowFlags.NoScrollbar))
        {
            DrawKirlInteractiveMap(snap, mapSide, now, scale);
            ImGui.TextDisabled("左键筛选 · 右键/双击地图标点 · 悬停看服列表");

            if (snap.MultiPointWorlds.Count > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, IsLightTheme
                    ? new Vector4(1.00f, 0.94f, 0.82f, 0.96f)
                    : new Vector4(0.32f, 0.21f, 0.08f, 0.72f));
                ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.88f, 0.56f, 0.16f, 0.85f));
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(7f, 4f) * scale);
                if (ImGui.BeginChild("##KirlMultiBar", new Vector2(mapSide, multiBarH - 4f * scale), true))
                {
                    var items = string.Join(" · ", snap.MultiPointWorlds.Select(m => $"{m.WorldName}({m.GreenPoints.Count}点)"));
                    ImGui.TextColored(IsLightTheme ? new Vector4(0.62f, 0.30f, 0.04f, 1f) : TrainTheme.Warning,
                        $"多点未锁：{items}");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("以下服务器奥山仍有多个未排除绿点：\n" +
                            string.Join("\n", snap.MultiPointWorlds.Select(m =>
                                $"[{AfkSpotClient.DcShortBadge(m.DataCenter)}] {m.WorldName} ({FormatKirlStageShort(m, now)})：#{string.Join(", #", m.GreenPoints.Select(g => g.Id))}")));
                }
                ImGui.EndChild();
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(2);
            }
        }
        ImGui.EndChild();

        ImGui.SameLine(0, 8f * scale);

        // Right: Merged point cards + unmapped open + cooling servers
        if (ImGui.BeginChild("##KirlPtListCol", new Vector2(-1, bodyHeight), false))
        {
            if (snap.ActivePoints.Count > 0)
            {
                DrawKirlActivePointList(snap, now, scale);
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
                ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 10f) * scale);
                if (ImGui.BeginChild("##KirlNoPts", new Vector2(-1, 68f * scale), true, ImGuiWindowFlags.NoScrollbar))
                {
                    ImGui.TextUnformatted("当前所选范围内暂无已定位的奥山绿点。");
                    ImGui.TextDisabled("可点击右上角「刷新」重新同步熊站/雀巢排点，或查看下方各服进闸状态。");
                }
                ImGui.EndChild();
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(2);
                ImGui.Spacing();
            }

            DrawKirlSupplementalSections(snap, now, scale);
        }
        ImGui.EndChild();
    }

    private void DrawKirlInteractiveMap(KirlirgerSnapshot snap, float side, DateTimeOffset now, float scale)
    {
        var (origin, draw, canvasHovered, mouse) = BeginSpotMapCanvas("##KirlMapCanvas", KirlirgerClient.TerritoryId, side, snap.GridDimension, scale);
        Vector2 ToScreen(float x, float y) => SpotToScreen(origin, side, snap.GridDimension, x, y);

        _activePointIds.Clear();
        for (int i = 0; i < snap.ActivePoints.Count; i++) _activePointIds.Add(snap.ActivePoints[i].Id);
        DrawInactiveCandidateDots(draw, origin, side, snap.GridDimension, snap.AllValidPoints, scale);

        KirlirgerActivePoint? hoveredPoint = null;
        float bestDistSq = MathF.Pow(18f * scale, 2f);

        foreach (var pt in snap.ActivePoints)
        {
            var c = ToScreen(pt.X, pt.Y);
            var isSelected = _kirlSelectedPointId == pt.Id;
            var hasForced = pt.Worlds.Any(w => w.Stage == KirlirgerWorldStage.Forced);
            var hasOpen = pt.Worlds.Any(w => w.Stage is KirlirgerWorldStage.Forced or KirlirgerWorldStage.Open);
            var multiWorld = pt.Worlds.Count >= 2;
            var radius = (multiWorld ? 10.5f : 8.8f) * scale;

            if (canvasHovered)
            {
                var dSq = Vector2.DistanceSquared(mouse, c);
                if (dSq < bestDistSq) { bestDistSq = dSq; hoveredPoint = pt; }
            }

            if (isSelected)
                draw.AddCircle(c, radius + 5f * scale, ImGui.GetColorU32(new Vector4(1f, 0.84f, 0.22f, 0.96f)), 0, 2.5f * scale);
            else if (hasForced)
                draw.AddCircle(c, radius + 3.5f * scale, ImGui.GetColorU32(new Vector4(0.95f, 0.32f, 0.30f, 0.88f)), 0, 2f * scale);
            else if (multiWorld)
                draw.AddCircle(c, radius + 3f * scale, ImGui.GetColorU32(new Vector4(1f, 0.78f, 0.24f, 0.72f)), 0, 1.6f * scale);

            var dotCol = !hasOpen
                ? new Vector4(0.28f, 0.50f, 0.76f, 0.94f)
                : hasForced ? new Vector4(0.10f, 0.74f, 0.40f, 0.98f) : new Vector4(0.12f, 0.70f, 0.42f, 0.95f);
            draw.AddCircleFilled(c, radius, ImGui.GetColorU32(dotCol));
            draw.AddCircle(c, radius, ImGui.GetColorU32(Vector4.One), 0, 1.8f * scale);

            var idStr = pt.Id.ToString();
            var idSz = ImGui.CalcTextSize(idStr);
            draw.AddText(c - idSz * 0.5f, ImGui.GetColorU32(Vector4.One), idStr);

            if (multiWorld)
            {
                var bCenter = c + new Vector2(radius * 0.78f, -radius * 0.78f);
                var bR = 6.2f * scale;
                draw.AddCircleFilled(bCenter, bR, ImGui.GetColorU32(new Vector4(0.92f, 0.42f, 0.14f, 0.98f)));
                draw.AddCircle(bCenter, bR, ImGui.GetColorU32(Vector4.One), 0, 1.2f);
                var cntStr = pt.Worlds.Count.ToString();
                var cntSz = ImGui.CalcTextSize(cntStr);
                draw.AddText(bCenter - cntSz * 0.5f, ImGui.GetColorU32(Vector4.One), cntStr);
            }
        }

        if (hoveredPoint != null)
        {
            if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                SetKirlFlag(hoveredPoint.Id, hoveredPoint.X, hoveredPoint.Y);
            }
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                _kirlSelectedPointId = _kirlSelectedPointId == hoveredPoint.Id ? null : hoveredPoint.Id;
            }

            ImGui.BeginTooltip();
            ImGui.TextUnformatted($"{KirlirgerClient.ZoneNameCn} · #{hoveredPoint.Id} 点位  ({hoveredPoint.X:0.00}, {hoveredPoint.Y:0.00})");
            ImGui.TextDisabled($"共 {hoveredPoint.Worlds.Count} 服 · 右键/双击插游戏地图旗标");
            ImGui.Separator();
            foreach (var w in hoveredPoint.Worlds)
            {
                DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
                ImGui.SameLine(0, 5f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(w.WorldName);
                if (w.GreenPoints.Count >= 2)
                {
                    ImGui.SameLine(0, 4f * scale);
                    ImGui.TextColored(TrainTheme.Warning, $"[{w.GreenPoints.Count}点]");
                }
                ImGui.SameLine(0, 8f * scale);
                var pCol = w.Stage == KirlirgerWorldStage.Cooling
                    ? CoolingAccentColor
                    : ProgressColor(w.WindowPercent, w.Stage == KirlirgerWorldStage.Forced);
                ImGui.TextColored(pCol, FormatKirlStageShort(w, now));
            }
            ImGui.EndTooltip();
        }
        else if (canvasHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _kirlSelectedPointId = null;
        }
    }

    private void DrawKirlActivePointList(KirlirgerSnapshot snap, DateTimeOffset now, float scale)
    {
        if (_kirlSelectedPointId is { } pid)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(TrainTheme.Warning, $"已筛选：#{pid} 号点位");
            ImGui.SameLine(0, 8f * scale);
            if (ImGui.SmallButton("显示全部点位##KirlClearFilter"))
                _kirlSelectedPointId = null;
            ImGui.Spacing();
        }

        foreach (var pt in snap.ActivePoints)
        {
            if (_kirlSelectedPointId.HasValue && _kirlSelectedPointId.Value != pt.Id) continue;

            var isFocused = _kirlSelectedPointId == pt.Id;
            ImGui.PushID($"KirlPt_{pt.Id}");
            if (BeginAutoHeightCard("##KirlPtCard", scale, borderColor: isFocused ? TrainTheme.Warning : CardBorderColor))
            {
                DrawBadge($"#{pt.Id}", new Vector4(0.14f, 0.64f, 0.38f, 0.95f), Vector4.One, scale);
                ImGui.SameLine(0, 6f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"({pt.X:0.00}, {pt.Y:0.00})");
                if (pt.Worlds.Count >= 2)
                {
                    ImGui.SameLine(0, 6f * scale);
                    DrawBadge($"{pt.Worlds.Count}服共用", new Vector4(0.84f, 0.44f, 0.14f, 0.90f), Vector4.One, scale);
                }

                var pad2 = ImGui.GetStyle().FramePadding.X * 2f;
                var rightBtnsW = ImGui.CalcTextSize("标点").X + ImGui.CalcTextSize("复制").X + pad2 * 2f + 6f * scale;
                RightAlignSameLine(rightBtnsW, 6f * scale);
                if (ImGui.SmallButton("标点")) SetKirlFlag(pt.Id, pt.X, pt.Y);
                ImGui.SameLine(0, 4f * scale);
                if (ImGui.SmallButton("复制"))
                {
                    var text = $"{KirlirgerClient.ZoneNameCn} ({pt.X:0.00}, {pt.Y:0.00})";
                    ImGui.SetClipboardText(text);
                    _kirlActionStatus = $"已复制坐标：{text}";
                }

                ImGui.Separator();

                for (int wi = 0; wi < pt.Worlds.Count; wi++)
                {
                    var w = pt.Worlds[wi];
                    ImGui.PushID(wi);

                    var rowStart = ImGui.GetCursorScreenPos();
                    var rowAvail = ImGui.GetContentRegionAvail().X;
                    var rowH = MathF.Max(22f * scale, ImGui.GetFrameHeight());
                    if (w.GreenPoints.Count >= 2)
                    {
                        var warnBg = IsLightTheme
                            ? new Vector4(1.00f, 0.93f, 0.80f, 0.85f)
                            : new Vector4(0.36f, 0.22f, 0.07f, 0.48f);
                        ImGui.GetWindowDrawList().AddRectFilled(rowStart, rowStart + new Vector2(rowAvail, rowH),
                            ImGui.GetColorU32(warnBg), 3f * scale);
                    }

                    DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(w.WorldName);
                    if (w.GreenPoints.Count >= 2)
                    {
                        ImGui.SameLine(0, 4f * scale);
                        ImGui.TextColored(IsLightTheme ? new Vector4(0.68f, 0.32f, 0.04f, 1f) : TrainTheme.Warning,
                            $"[{w.GreenPoints.Count}点]");
                    }

                    var tagLabel = FormatKirlStageShort(w, now);
                    var wid = TryResolveWorldId(w.WorldName);
                    var alreadyInS = IsSpotInSRank(wid, KirlirgerClient.MobId, 0, KirlirgerClient.TerritoryId);
                    var tpW = ImGui.CalcTextSize("前往").X + pad2;
                    var addSW = ImGui.CalcTextSize(alreadyInS ? "已入S" : "+S车").X + pad2;
                    var pillW = MathF.Max(82f * scale, ImGui.CalcTextSize(tagLabel).X + 12f * scale);
                    RightAlignSameLine(pillW + tpW + addSW + 12f * scale, 6f * scale);

                    var isCooling = w.Stage == KirlirgerWorldStage.Cooling;
                    var pillCol = isCooling ? CoolingAccentColor : ProgressColor(w.WindowPercent, w.Stage == KirlirgerWorldStage.Forced);
                    var pillFrac = isCooling ? 0.12f : w.WindowPercent / 100f;
                    DrawProgressPill(tagLabel, pillFrac, pillCol, pillW, scale);
                    if (ImGui.IsItemHovered())
                        DrawKirlWorldTooltip(w, pillCol, now);

                    ImGui.SameLine(0, 4f * scale);
                    if (ImGui.SmallButton("前往"))
                        GoToKirlSpot(w.WorldName, pt.Id, pt.X, pt.Y);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"跨服/传送至 {w.WorldName} · 奥阔帕恰山最近水晶，并自动飞抵 #{pt.Id} ({pt.X:0.00}, {pt.Y:0.00}) 落地");

                    ImGui.SameLine(0, 4f * scale);
                    if (DrawAddToSTrainSmallButton("AddSKirl", alreadyInS))
                        _kirlActionStatus = alreadyInS
                            ? FocusSpotInSRank(wid, w.WorldName, 0, KirlirgerClient.MobId, KirlirgerClient.HuntNameCn, KirlirgerClient.TerritoryId)
                            : AddSpotToSRank(wid, w.WorldName, 0, KirlirgerClient.MobId,
                                KirlirgerClient.HuntNameCn, KirlirgerClient.TerritoryId, KirlirgerClient.MapId,
                                KirlirgerClient.ZoneNameCn, pt.X, pt.Y,
                                isPreRecorded: true,
                                triggerPercent: w.Stage == KirlirgerWorldStage.Forced ? Math.Max(100, w.WindowPercent) : w.Stage == KirlirgerWorldStage.Open ? w.WindowPercent : 0);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(alreadyInS
                            ? "S 车已收录该服奇里格；点击直接打开 S 车并定位该条记录"
                            : "将该奥山点位预录加入 S 车（同服跟随已有顺序，否则按触发概率降序排列）");

                    ImGui.PopID();
                }
            }
            EndAutoHeightCard();
            ImGui.PopID();
            ImGui.Spacing();
        }
    }

    private void DrawKirlSupplementalSections(KirlirgerSnapshot snap, DateTimeOffset now, float scale)
    {
        var unmapped = snap.UnmappedOpenList;
        if (unmapped.Count > 0)
        {
            if (BeginAutoHeightCard("##KirlUnmappedCard", scale))
            {
                DrawBadge("已进闸", new Vector4(0.16f, 0.58f, 0.38f, 0.90f), Vector4.One, scale);
                ImGui.SameLine(0, 6f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"暂缺排点（{unmapped.Count} 服）");
                ImGui.Separator();

                for (int i = 0; i < unmapped.Count; i++)
                {
                    var w = unmapped[i];
                    ImGui.PushID($"KirlUnmap_{i}");
                    DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(w.WorldName);

                    var tagLabel = FormatKirlStageShort(w, now);
                    var pillW = MathF.Max(82f * scale, ImGui.CalcTextSize(tagLabel).X + 12f * scale);
                    RightAlignSameLine(pillW, 6f * scale);
                    var col = ProgressColor(w.WindowPercent, w.Stage == KirlirgerWorldStage.Forced);
                    DrawProgressPill(tagLabel, w.WindowPercent / 100f, col, pillW, scale);
                    if (ImGui.IsItemHovered()) DrawKirlWorldTooltip(w, col, now);
                    ImGui.PopID();
                }
            }
            EndAutoHeightCard();
            ImGui.Spacing();
        }

        var cooling = snap.CoolingList;
        if (cooling.Count > 0)
        {
            if (BeginAutoHeightCard("##KirlCoolingCard", scale, borderColor: CoolingAccentColor with { W = 0.55f }))
            {
                DrawBadge("未进闸", CoolingBadgeBgColor, Vector4.One, scale);
                ImGui.SameLine(0, 6f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"冷却中（{cooling.Count} 服）");
                ImGui.Separator();

                var pad2 = ImGui.GetStyle().FramePadding.X * 2f;
                for (int i = 0; i < cooling.Count; i++)
                {
                    var w = cooling[i];
                    ImGui.PushID($"KirlCool_{i}");
                    DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(w.WorldName);

                    if (w.GreenPoints.Count == 1)
                    {
                        ImGui.SameLine(0, 5f * scale);
                        DrawBadge($"#{w.GreenPoints[0].Id}", new Vector4(0.14f, 0.58f, 0.36f, 0.85f), Vector4.One, scale);
                    }
                    else if (w.GreenPoints.Count >= 2)
                    {
                        ImGui.SameLine(0, 5f * scale);
                        ImGui.TextColored(TrainTheme.Warning, $"[{w.GreenPoints.Count}点]");
                    }

                    var remTxt = w.OpenAt is { } oa && oa > now
                        ? $"{KirlirgerClient.FormatCompactDuration(oa - now)}后进闸"
                        : "未进闸";
                    var clockTxt = w.OpenAt is { } oa2 ? $"{FormatOpenClockShort(oa2, now)} 进闸" : "";
                    var clockW = clockTxt.Length > 0 ? ImGui.CalcTextSize(clockTxt).X + 8f * scale : 0f;
                    var pillW = MathF.Max(82f * scale, ImGui.CalcTextSize(remTxt).X + 12f * scale);
                    var hasSinglePt = w.GreenPoints.Count == 1;
                    var goW = hasSinglePt ? ImGui.CalcTextSize("前往").X + pad2 + 6f * scale : 0f;
                    RightAlignSameLine(clockW + pillW + goW, 6f * scale);

                    if (clockTxt.Length > 0)
                    {
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextDisabled(clockTxt);
                        ImGui.SameLine(0, 6f * scale);
                    }
                    DrawProgressPill(remTxt, 0.12f, CoolingAccentColor, pillW, scale);
                    if (ImGui.IsItemHovered()) DrawKirlWorldTooltip(w, CoolingAccentColor, now);

                    if (hasSinglePt)
                    {
                        var gp = w.GreenPoints[0];
                        ImGui.SameLine(0, 4f * scale);
                        if (ImGui.SmallButton("前往"))
                            GoToKirlSpot(w.WorldName, gp.Id, gp.X, gp.Y);
                    }
                    ImGui.PopID();
                }
            }
            EndAutoHeightCard();
            ImGui.Spacing();
        }
        else if (snap.UnknownList.Count == 0)
        {
            ImGui.TextDisabled("当前所选范围全部服务器均已进闸（0 服冷却中）。");
        }

        if (snap.UnknownList.Count > 0)
        {
            var names = string.Join(" · ", snap.UnknownList.Select(w => w.WorldName));
            ImGui.TextDisabled($"暂无计时记录（{snap.UnknownList.Count} 服）：{names}");
        }
    }

    private static string FormatKirlStageShort(KirlirgerWorldStatus w, DateTimeOffset now)
    {
        if (w.Stage == KirlirgerWorldStage.Forced) return "强制 100%";
        if (w.Stage == KirlirgerWorldStage.Cooling)
        {
            if (w.OpenAt is { } oa && oa > now)
                return $"未进闸 · {KirlirgerClient.FormatCompactDuration(oa - now)}后";
            return "未进闸";
        }
        return $"{w.Tag} {w.WindowPercent}%";
    }

    private static void DrawKirlWorldTooltip(KirlirgerWorldStatus w, Vector4 pillCol, DateTimeOffset now)
    {
        ImGui.BeginTooltip();
        ImGui.TextUnformatted($"{w.DataCenter} · {w.WorldName} — {KirlirgerClient.HuntNameCn}");
        if (w.MaintenanceCycle) ImGui.TextColored(TrainTheme.Warning, "当前为维护后 60% 缩短周期");
        ImGui.TextColored(pillCol, $"当前进度：{w.CurrentPercent}%  →  下次薄雾窗口预计：{w.WindowPercent}%");
        if (w.Stage == KirlirgerWorldStage.Cooling && w.OpenAt is { } oa)
            ImGui.TextUnformatted($"预计进闸：{KirlirgerClient.FormatDayTag(oa, now)} {oa.ToLocalTime():MM-dd HH:mm}（{KirlirgerClient.FormatCompactDuration(oa - now)}后）");
        if (w.Stage == KirlirgerWorldStage.Forced && w.ForceAt is { } fa)
            ImGui.TextUnformatted($"已超强制：{KirlirgerClient.FormatCompactDuration(now - fa)}");
        else if (w.ForceAt is { } fa2)
            ImGui.TextUnformatted($"强制时间：{KirlirgerClient.FormatDayTag(fa2, now)} {fa2.ToLocalTime():MM-dd HH:mm}");
        ImGui.EndTooltip();
    }

    private static void DrawKirlirgerWeatherBanner(IReadOnlyList<KirlirgerWeatherWindow> windows, DateTimeOffset now, float scale)
    {
        var first = windows.Count > 0 ? windows[0] : null;
        var active = first != null && first.IsActiveAt(now);

        var bg = active
            ? (IsLightTheme ? new Vector4(0.88f, 0.97f, 0.91f, 0.98f) : new Vector4(0.09f, 0.26f, 0.17f, 0.85f))
            : (IsLightTheme ? new Vector4(0.91f, 0.96f, 1.00f, 0.98f) : new Vector4(0.10f, 0.19f, 0.30f, 0.85f));
        var border = active
            ? new Vector4(0.20f, 0.72f, 0.44f, 0.88f)
            : new Vector4(0.32f, 0.62f, 0.94f, 0.78f);
        var accent = active
            ? (IsLightTheme ? new Vector4(0.08f, 0.50f, 0.28f, 1f) : new Vector4(0.42f, 0.90f, 0.60f, 1f))
            : (IsLightTheme ? new Vector4(0.12f, 0.42f, 0.76f, 1f) : new Vector4(0.56f, 0.80f, 1.00f, 1f));

        var pos = ImGui.GetCursorScreenPos();
        var availW = ImGui.GetContentRegionAvail().X;
        var bh = 34f * scale;
        var max = pos + new Vector2(availW, bh);
        var draw = ImGui.GetWindowDrawList();

        draw.AddRectFilled(pos, max, ImGui.GetColorU32(bg), 6f * scale);
        draw.AddRect(pos, max, ImGui.GetColorU32(border), 6f * scale, ImDrawFlags.None, 1f);
        draw.AddRectFilled(new Vector2(pos.X + 1.5f, pos.Y + 6f * scale), new Vector2(pos.X + 5f * scale, max.Y - 6f * scale),
            ImGui.GetColorU32(accent), 2f * scale);

        var lbl = active ? "当前天气窗口" : "下次共享天气窗口";
        string spanTxt;
        if (first == null)
        {
            spanTxt = "近期未找到薄雾窗口";
        }
        else if (active)
        {
            var rem = KirlirgerClient.FormatCompactDuration(first.End - now);
            spanTxt = $"进行中 · 截止 {first.End.ToLocalTime():HH:mm}（剩余 {rem}）";
        }
        else
        {
            var dayTag = KirlirgerClient.FormatDayTag(first.Begin, now);
            var waitStr = KirlirgerClient.FormatCompactDuration(first.Begin - now);
            spanTxt = $"{dayTag} {first.Begin.ToLocalTime():HH:mm}–{first.End.ToLocalTime():HH:mm}（持续 {first.DurationMinutes} 分钟 · {waitStr}后）";
        }

        var cy = pos.Y + (bh - ImGui.GetTextLineHeight()) * 0.5f;
        var x = pos.X + 14f * scale;
        draw.AddText(new Vector2(x, cy), ImGui.GetColorU32(accent), lbl);
        x += ImGui.CalcTextSize(lbl).X + 10f * scale;
        var mainTextCol = IsLightTheme ? new Vector4(0.14f, 0.14f, 0.16f, 1f) : Vector4.One;
        draw.AddText(new Vector2(x, cy), ImGui.GetColorU32(mainTextCol), spanTxt);

        var condText = $"条件：{KirlirgerClient.ConditionText}";
        var condW = ImGui.CalcTextSize(condText).X;
        var spanEnd = x + ImGui.CalcTextSize(spanTxt).X + 16f * scale;
        if (pos.X + availW - condW - 12f * scale > spanEnd)
        {
            draw.AddText(new Vector2(pos.X + availW - condW - 12f * scale, cy),
                ImGui.GetColorU32(TrainTheme.Color(ImGuiCol.TextDisabled)), condText);
        }

        ImGui.InvisibleButton("##KirlWeatherBanner", new Vector2(availW, bh));
        if (ImGui.IsItemHovered() && windows.Count > 0)
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted($"奥阔帕恰山 · 未来 {windows.Count} 次共享天气窗口");
            ImGui.TextDisabled($"条件：{KirlirgerClient.ConditionText}");
            ImGui.Separator();
            for (int i = 0; i < windows.Count; i++)
            {
                var w = windows[i];
                var dtag = KirlirgerClient.FormatDayTag(w.Begin, now);
                var isCur = w.IsActiveAt(now);
                var tail = isCur
                    ? $"进行中（剩余 {KirlirgerClient.FormatCompactDuration(w.End - now)}）"
                    : $"{KirlirgerClient.FormatCompactDuration(w.Begin - now)}后";
                var line = $"{i + 1}. {dtag} {w.Begin.ToLocalTime():MM-dd HH:mm}–{w.End.ToLocalTime():HH:mm}  ·  {tail}";
                if (isCur) ImGui.TextColored(TrainTheme.Success, line);
                else ImGui.TextUnformatted(line);
            }
            ImGui.EndTooltip();
        }
    }

    private void SetKirlFlag(int pointId, float x, float y)
    {
        _kirlActionStatus = ssMinion.SetMapFlag(KirlirgerClient.TerritoryId, KirlirgerClient.MapId, new Vector2(x, y))
            ? $"已插旗标记：奥阔帕恰山 #{pointId} ({x:0.00}, {y:0.00})"
            : "地图标点失败，请稍后重试。";
    }

    private void GoToKirlSpot(string worldName, int pointId, float x, float y)
    {
        var wid = TryResolveWorldId(worldName);
        if (wid == 0)
        {
            _kirlActionStatus = $"未找到服务器「{worldName}」的 ID，请确认当前在国服。";
            return;
        }
        if (automation.TryGoToSpotAndLand(wid, KirlirgerClient.TerritoryId, KirlirgerClient.MapId,
                new Vector2(x, y), $"{worldName} 奥阔帕恰山 #{pointId}", out var err))
            _kirlActionStatus = automation.SpotTravelStatus;
        else
            _kirlActionStatus = string.IsNullOrWhiteSpace(err) ? "前往未能发起" : err;
    }
}
