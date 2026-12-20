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
    private string _afkDcFilter;
    private bool _afkIncludeSoon;
    private int _afkSelectedZoneIndex;
    private int? _afkSelectedPointId;
    private AfkSpotSnapshot? _afkSnapshot;
    private Task<AfkSpotSnapshot>? _afkTask;
    private CancellationTokenSource? _afkCts;
    private string _afkError = "";
    private string _afkActionStatus = "";
    private bool _afkAutoPickedZone;

    private static readonly TimeSpan AfkAutoRefreshInterval = BucketFeedCache.DefaultTtl;

    private void EnsureAfkFresh()
    {
        if (_afkTask != null) return;
        if (_afkSnapshot == null || DateTimeOffset.UtcNow - _afkSnapshot.FetchedAt >= AfkAutoRefreshInterval)
            RequestAfkFetch(forceRefresh: false);
    }

    private void RequestAfkFetch(bool forceRefresh = false)
    {
        CancelAfkRequest();
        _afkCts = new CancellationTokenSource();
        _afkError = "";
        var token = _afkCts.Token;
        var dc = _afkDcFilter;
        var soon = _afkIncludeSoon;
        _afkTask = Task.Run(() => afkClient.FetchAsync(dc, soon, forceRefresh, token), token);
    }

    private void CancelAfkRequest()
    {
        if (_afkCts == null) return;
        try { _afkCts.Cancel(); } catch { }
        _afkCts.Dispose();
        _afkCts = null;
        _afkTask = null;
    }

    private void PollAfkTask()
    {
        if (_afkTask is not { IsCompleted: true } task) return;
        _afkTask = null;
        try
        {
            var snap = task.GetAwaiter().GetResult();
            _afkSnapshot = snap;
            _afkError = "";
            if (!_afkAutoPickedZone && snap.Blocks.Count > 0)
            {
                var bestIdx = 0;
                var bestScore = -1;
                for (int i = 0; i < snap.Blocks.Count; i++)
                {
                    var b = snap.Blocks[i];
                    var score = b.ForcedWorldCount * 100 + b.OpenWorldCount * 10 + b.SoonWorldCount;
                    if (score > bestScore) { bestScore = score; bestIdx = i; }
                }
                _afkSelectedZoneIndex = bestIdx;
                _afkAutoPickedZone = true;
            }
            if (_afkSelectedZoneIndex >= snap.Blocks.Count) _afkSelectedZoneIndex = 0;
            _afkSelectedPointId = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _afkError = ex.Message;
        }
    }

    private void DrawAfkTab(float scale)
    {
        var now = DateTimeOffset.UtcNow;

        // ── Row 1: Unified Header (matching Kirlirger & Rift visual style) ──
        ImGui.AlignTextToFramePadding();
        DrawBadge("5–7.0", TrainTheme.Color(ImGuiCol.Button), Vector4.One, scale);
        ImGui.SameLine(0, 6f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("国服挂机 S 怪");

        if (_afkSnapshot != null)
        {
            int totForced = 0, totOpen = 0, totCooling = 0;
            foreach (var b in _afkSnapshot.Blocks)
            {
                totForced += b.ForcedWorldCount;
                totOpen += b.OpenWorldCount;
                totCooling += b.CoolingList.Count;
            }
            ImGui.SameLine(0, 8f * scale);
            DrawBadge($"强制 {totForced}",
                totForced > 0 ? new Vector4(0.84f, 0.28f, 0.28f, 0.92f) : new Vector4(0.38f, 0.41f, 0.46f, 0.72f),
                Vector4.One, scale);
            ImGui.SameLine(0, 5f * scale);
            DrawBadge($"进闸 {totOpen}", new Vector4(0.16f, 0.58f, 0.38f, 0.90f), Vector4.One, scale);
            if (totCooling > 0)
            {
                ImGui.SameLine(0, 5f * scale);
                DrawBadge($"未进闸 {totCooling}", CoolingBadgeBgColor, Vector4.One, scale);
            }
        }

        // Right controls: includeSoon + DC combo + Refresh + stamp
        var loading = _afkTask != null;
        var cooldown = loading ? 0 : afkClient.GetRefreshCooldownSeconds();
        var soonLbl = "含3h内";
        var soonW = ImGui.GetFrameHeight() + ImGui.CalcTextSize(soonLbl).X + 8f * scale;
        var dcComboW = 86f * scale;
        var refLbl = loading ? "拉取中…" : cooldown > 0 ? $"刷新 ({cooldown}s)" : "刷新";
        var refBtnW = ImGui.CalcTextSize(refLbl).X + 16f * scale;
        var stamp = _afkSnapshot != null ? $"{_afkSnapshot.FetchedAt.ToLocalTime():HH:mm}" : "";
        var stampW = stamp.Length > 0 ? ImGui.CalcTextSize(stamp).X + 6f * scale : 0f;
        var controlsW = soonW + dcComboW + refBtnW + stampW + 16f * scale;
        if (!TryRightAlignSameLine(controlsW, 8f * scale))
            ImGui.Spacing();

        var includeSoon = _afkIncludeSoon;
        if (ImGui.Checkbox(soonLbl, ref includeSoon))
        {
            _afkIncludeSoon = includeSoon;
            config.AfkSpotIncludeSoon = includeSoon;
            config.Save();
            RequestAfkFetch();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("勾选后，3 小时内即将进闸且已排点的服也显示在上方绿点卡中");

        ImGui.SameLine(0, 6f * scale);
        ImGui.SetNextItemWidth(dcComboW);
        var dcLabel = string.IsNullOrEmpty(_afkDcFilter) ? "四大区" : _afkDcFilter;
        if (ImGui.BeginCombo("##AfkDcCombo", dcLabel))
        {
            DrawAfkDcOption("", "四大区");
            foreach (var dc in AfkSpotClient.DataCenters)
                DrawAfkDcOption(dc, dc);
            ImGui.EndCombo();
        }

        ImGui.SameLine(0, 6f * scale);
        ImGui.BeginDisabled(loading || cooldown > 0);
        if (new TrainTheme(TrainButtonTone.Accent).Button(refLbl, new Vector2(refBtnW, 0)))
            RequestAfkFetch(forceRefresh: true);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(cooldown > 0
                ? $"刚刚已同步，{cooldown} 秒后可再次手动刷新（5 分钟共享缓存）"
                : $"熊站优先，单点不再查雀巢；超限或仍剩多点时自动结合雀巢取交集{(_afkSnapshot?.SourceSummary is { Length: > 0 } src ? $"\n本次来源：{src}" : "")}");

        if (stamp.Length > 0)
        {
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(stamp);
        }

        if (_afkError.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(TrainTheme.Danger, $"拉取失败：{_afkError}");
        }
        else if (!string.IsNullOrEmpty(_afkSnapshot?.WarningNote))
        {
            ImGui.TextColored(TrainTheme.Warning, _afkSnapshot.WarningNote);
        }

        if (_afkSnapshot == null)
        {
            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
            ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
            if (ImGui.BeginChild("##AfkLoadingBox", new Vector2(-1, -1), true))
            {
                var msg = loading ? "正在拉取国服挂机 S 怪排点（熊站优先 · 多点合验雀巢 · 5 分钟共享缓存）…" : "点击右上角「刷新」加载国服挂机点位";
                var avail = ImGui.GetContentRegionAvail();
                ImGui.SetCursorPos(new Vector2(MathF.Max(12f, (avail.X - ImGui.CalcTextSize(msg).X) * 0.5f), avail.Y * 0.44f));
                ImGui.TextUnformatted(msg);
            }
            ImGui.EndChild();
            ImGui.PopStyleColor(2);
            return;
        }

        ImGui.Spacing();

        // ── Row 2: 3 Zone summary selector cards (湿地 / 迷津 / 伊尔美格) ──
        var blocks = _afkSnapshot.Blocks;
        if (blocks.Count > 0)
            DrawAfkZoneCards(blocks, scale);

        ImGui.Spacing();

        // ── Main body: Always show selected zone map + active point cards + full cooling list ──
        var statusReserve = _afkActionStatus.Length > 0 ? 22f * scale : 0f;
        var bodyHeight = MathF.Max(220f * scale, ImGui.GetContentRegionAvail().Y - statusReserve);

        if (blocks.Count == 0)
        {
            DrawAfkAllCooldownView(_afkSnapshot, bodyHeight, scale);
        }
        else
        {
            var block = blocks[Math.Clamp(_afkSelectedZoneIndex, 0, blocks.Count - 1)];
            DrawAfkZoneWorkspace(block, _afkSnapshot, now, bodyHeight, scale);
        }

        if (_afkActionStatus.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(TrainTheme.Success, _afkActionStatus);
        }
    }

    private void DrawAfkDcOption(string dc, string label)
    {
        if (!ImGui.Selectable(label, _afkDcFilter == dc) || _afkDcFilter == dc) return;
        _afkDcFilter = dc;
        config.AfkSpotDcFilter = dc;
        config.PointCenterDcInitialized = true;
        config.Save();
        _afkAutoPickedZone = false;
        RequestAfkFetch();
    }

    private void DrawAfkZoneCards(IReadOnlyList<AfkSpotZoneBlock> blocks, float scale)
    {
        var gap = 8f * scale;
        var totalW = ImGui.GetContentRegionAvail().X;
        var cardW = MathF.Floor((totalW - gap * (blocks.Count - 1)) / blocks.Count);
        var cardH = 56f * scale;

        for (int i = 0; i < blocks.Count; i++)
        {
            if (i > 0) ImGui.SameLine(0, gap);
            var b = blocks[i];
            var selected = i == _afkSelectedZoneIndex;

            var pos = ImGui.GetCursorScreenPos();
            var max = pos + new Vector2(cardW, cardH);
            var draw = ImGui.GetWindowDrawList();

            var bg = selected
                ? (IsLightTheme ? new Vector4(0.98f, 0.96f, 0.89f, 0.98f) : Vector4.Lerp(CardBgColor, TrainTheme.Color(ImGuiCol.Button), 0.24f))
                : CardBgColor;
            var border = selected
                ? (IsLightTheme ? new Vector4(0.78f, 0.56f, 0.14f, 0.95f) : TrainTheme.Color(ImGuiCol.ButtonHovered))
                : CardBorderColor;

            draw.AddRectFilled(pos, max, ImGui.GetColorU32(bg), 6f * scale);
            draw.AddRect(pos, max, ImGui.GetColorU32(border), 6f * scale, ImDrawFlags.None, selected ? 1.8f : 1f);

            ImGui.PushID($"AfkZoneCard_{i}");
            if (ImGui.InvisibleButton("##card", new Vector2(cardW, cardH)))
            {
                _afkSelectedZoneIndex = i;
                _afkSelectedPointId = null;
            }
            if (ImGui.IsItemHovered())
                draw.AddRectFilled(pos, max, ImGui.GetColorU32(new Vector4(1, 1, 1, IsLightTheme ? 0.12f : 0.06f)), 6f * scale);
            ImGui.PopID();

            var pad = new Vector2(9f, 6f) * scale;
            var cur = pos + pad;
            var accentText = IsLightTheme ? new Vector4(0.20f, 0.16f, 0.12f, 1f) : TrainTheme.Color(ImGuiCol.Text);
            var subText = TrainTheme.Color(ImGuiCol.TextDisabled);

            var expText = b.Hunt.Expansion;
            var expSize = ImGui.CalcTextSize(expText);
            var expPad = new Vector2(4f, 1f) * scale;
            var expBg = selected ? TrainTheme.Color(ImGuiCol.Button) : new Vector4(0.32f, 0.36f, 0.44f, 0.78f);
            draw.AddRectFilled(cur, cur + expSize + expPad * 2f, ImGui.GetColorU32(expBg), 3f * scale);
            draw.AddText(cur + expPad, ImGui.GetColorU32(Vector4.One), expText);

            var titleX = cur.X + expSize.X + expPad.X * 2f + 6f * scale;
            draw.AddText(new Vector2(titleX, cur.Y + expPad.Y), ImGui.GetColorU32(accentText), $"{b.Hunt.ZoneCn} · {b.Hunt.NameCn}");

            var y2 = pos.Y + cardH - ImGui.GetTextLineHeight() - 8f * scale;
            var x2 = pos.X + pad.X;
            if (b.ForcedWorldCount > 0)
                x2 = DrawInlineMiniTag(draw, new Vector2(x2, y2), $"强制 {b.ForcedWorldCount}", new Vector4(0.84f, 0.28f, 0.28f, 0.90f), scale);
            if (b.OpenWorldCount > 0)
                x2 = DrawInlineMiniTag(draw, new Vector2(x2, y2), $"进闸 {b.OpenWorldCount}", new Vector4(0.18f, 0.62f, 0.40f, 0.90f), scale);
            if (b.SoonWorldCount > 0)
                x2 = DrawInlineMiniTag(draw, new Vector2(x2, y2), $"3h内 {b.SoonWorldCount}", new Vector4(0.24f, 0.50f, 0.78f, 0.88f), scale);
            if (b.CoolingList.Count > 0 && x2 + 64f * scale < max.X)
                x2 = DrawInlineMiniTag(draw, new Vector2(x2, y2), $"未进闸 {b.CoolingList.Count}", CoolingBadgeBgColor, scale);
            if (b.ActivePoints.Count > 0 && x2 + 28f * scale < max.X)
                draw.AddText(new Vector2(x2 + 2f * scale, y2 + 1f * scale), ImGui.GetColorU32(subText), $"· {b.ActivePoints.Count}点");
        }
    }

    private static float DrawInlineMiniTag(ImDrawListPtr draw, Vector2 pos, string text, Vector4 bg, float scale)
    {
        var pad = new Vector2(5f, 1f) * scale;
        var sz = ImGui.CalcTextSize(text);
        var box = sz + pad * 2f;
        draw.AddRectFilled(pos, pos + box, ImGui.GetColorU32(bg), 3f * scale);
        draw.AddText(pos + pad, ImGui.GetColorU32(Vector4.One), text);
        return pos.X + box.X + 4f * scale;
    }

    private void DrawAfkZoneWorkspace(AfkSpotZoneBlock block, AfkSpotSnapshot snap, DateTimeOffset now, float bodyHeight, float scale)
    {
        var availW = ImGui.GetContentRegionAvail().X;
        var multiBarH = block.MultiPointWorlds.Count > 0 ? 40f * scale : 0f;
        var mapBudgetH = MathF.Max(200f * scale, bodyHeight - multiBarH - 22f * scale);
        var mapSide = MathF.Floor(Math.Clamp(MathF.Min(mapBudgetH, availW * 0.46f), 220f * scale, 400f * scale));
        var leftColW = mapSide + 6f * scale;

        // ── Left column: Game HD interactive map + multi-point warning strip ──
        if (ImGui.BeginChild("##AfkMapCol", new Vector2(leftColW, bodyHeight), false, ImGuiWindowFlags.NoScrollbar))
        {
            DrawAfkInteractiveMap(block, mapSide, scale);

            ImGui.TextDisabled("左键筛选 · 右键/双击地图标点 · 悬停看服列表");

            if (block.MultiPointWorlds.Count > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, IsLightTheme
                    ? new Vector4(1.00f, 0.94f, 0.82f, 0.96f)
                    : new Vector4(0.32f, 0.21f, 0.08f, 0.72f));
                ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.88f, 0.56f, 0.16f, 0.85f));
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(7f, 4f) * scale);
                if (ImGui.BeginChild("##AfkMultiBar", new Vector2(mapSide, multiBarH - 4f * scale), true))
                {
                    var items = string.Join(" · ", block.MultiPointWorlds.Select(m => $"{m.WorldName}({m.GreenCount}点)"));
                    ImGui.TextColored(IsLightTheme ? new Vector4(0.62f, 0.30f, 0.04f, 1f) : TrainTheme.Warning,
                        $"多点未锁：{items}");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("以下服务器仍有多个未排除绿点，实际刷点可能是其中任一点：\n" +
                            string.Join("\n", block.MultiPointWorlds.Select(m =>
                                $"[{AfkSpotClient.DcShortBadge(m.DataCenter)}] {m.WorldName} ({m.ShortTag})：#{string.Join(", #", m.PointIds)}")));
                }
                ImGui.EndChild();
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(2);
            }
        }
        ImGui.EndChild();

        ImGui.SameLine(0, 8f * scale);

        // ── Right column: Merged point cards + unmapped open + full cooling servers list ──
        if (ImGui.BeginChild("##AfkListCol", new Vector2(-1, bodyHeight), false))
        {
            if (block.ActivePoints.Count > 0)
            {
                DrawAfkActivePointList(block, scale);
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
                ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 9f) * scale);
                if (ImGui.BeginChild("##AfkZoneNoActive", new Vector2(-1, 62f * scale), true, ImGuiWindowFlags.NoScrollbar))
                {
                    ImGui.TextUnformatted($"{block.Hunt.ZoneCn} · {block.Hunt.NameCn} 当前暂无已锁定绿点的进闸服。");
                    ImGui.TextDisabled("下方已列出该地图全部未进闸服务器的预计进闸时间与倒计时。");
                }
                ImGui.EndChild();
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(2);
                ImGui.Spacing();
            }

            DrawAfkSupplementalSections(block, now, scale);
        }
        ImGui.EndChild();
    }

    private void DrawAfkInteractiveMap(AfkSpotZoneBlock block, float side, float scale)
    {
        var (origin, draw, canvasHovered, mouse) = BeginSpotMapCanvas("##AfkMapCanvas", block.Hunt.TerritoryId, side, block.GridDimension, scale);
        Vector2 ToScreen(float x, float y) => SpotToScreen(origin, side, block.GridDimension, x, y);

        _activePointIds.Clear();
        for (int i = 0; i < block.ActivePoints.Count; i++) _activePointIds.Add(block.ActivePoints[i].Id);
        DrawInactiveCandidateDots(draw, origin, side, block.GridDimension, block.AllValidPoints, scale);

        AfkSpotActivePoint? hoveredPoint = null;
        float bestDistSq = MathF.Pow(18f * scale, 2f);

        foreach (var pt in block.ActivePoints)
        {
            var c = ToScreen(pt.X, pt.Y);
            var isSelected = _afkSelectedPointId == pt.Id;
            var hasForced = pt.Worlds.Any(w => w.Stage == AfkSpotStage.Forced);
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

            var dotCol = hasForced ? new Vector4(0.10f, 0.74f, 0.40f, 0.98f) : new Vector4(0.12f, 0.70f, 0.42f, 0.95f);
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
                SetAfkFlag(block.Hunt, hoveredPoint);
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                _afkSelectedPointId = _afkSelectedPointId == hoveredPoint.Id ? null : hoveredPoint.Id;

            ImGui.BeginTooltip();
            ImGui.TextUnformatted($"{block.Hunt.ZoneCn} · #{hoveredPoint.Id} 点位  ({hoveredPoint.X:0.00}, {hoveredPoint.Y:0.00})");
            ImGui.TextDisabled($"共 {hoveredPoint.Worlds.Count} 服 · 右键/双击插游戏地图旗标");
            ImGui.Separator();
            foreach (var w in hoveredPoint.Worlds)
            {
                DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
                ImGui.SameLine(0, 5f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(w.WorldName);
                if (w.GreenCount >= 2)
                {
                    ImGui.SameLine(0, 4f * scale);
                    ImGui.TextColored(TrainTheme.Warning, $"[{w.GreenCount}点]");
                }
                ImGui.SameLine(0, 8f * scale);
                var pCol = w.Stage == AfkSpotStage.Soon
                    ? CoolingAccentColor
                    : ProgressColor(w.Percent, w.Stage == AfkSpotStage.Forced);
                ImGui.TextColored(pCol, $"{w.Tag} · {w.SubText}");
            }
            ImGui.EndTooltip();
        }
        else if (canvasHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _afkSelectedPointId = null;
        }
    }

    private void DrawAfkActivePointList(AfkSpotZoneBlock block, float scale)
    {
        if (_afkSelectedPointId is { } selId)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(TrainTheme.Warning, $"已筛选：#{selId} 号点位");
            ImGui.SameLine(0, 8f * scale);
            if (ImGui.SmallButton("显示全部点位")) _afkSelectedPointId = null;
            ImGui.Spacing();
        }

        var pad2 = ImGui.GetStyle().FramePadding.X * 2f;
        foreach (var pt in block.ActivePoints)
        {
            if (_afkSelectedPointId.HasValue && _afkSelectedPointId.Value != pt.Id) continue;

            var isFocused = _afkSelectedPointId == pt.Id;
            ImGui.PushID($"AfkPt_{pt.Id}");
            if (BeginAutoHeightCard("##PtCard", scale, borderColor: isFocused ? TrainTheme.Warning : CardBorderColor))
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

                var rightBtnsW = ImGui.CalcTextSize("标点").X + ImGui.CalcTextSize("复制").X + pad2 * 2f + 6f * scale;
                RightAlignSameLine(rightBtnsW, 6f * scale);
                if (ImGui.SmallButton("标点")) SetAfkFlag(block.Hunt, pt);
                ImGui.SameLine(0, 4f * scale);
                if (ImGui.SmallButton("复制"))
                {
                    var text = $"{block.Hunt.ZoneCn} ({pt.X:0.00}, {pt.Y:0.00})";
                    ImGui.SetClipboardText(text);
                    _afkActionStatus = $"已复制坐标：{text}";
                }

                ImGui.Separator();

                for (int wi = 0; wi < pt.Worlds.Count; wi++)
                {
                    var w = pt.Worlds[wi];
                    ImGui.PushID(wi);

                    var rowStart = ImGui.GetCursorScreenPos();
                    var rowAvail = ImGui.GetContentRegionAvail().X;
                    var rowH = MathF.Max(22f * scale, ImGui.GetFrameHeight());
                    if (w.GreenCount >= 2)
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
                    if (w.GreenCount >= 2)
                    {
                        ImGui.SameLine(0, 4f * scale);
                        ImGui.TextColored(IsLightTheme ? new Vector4(0.68f, 0.32f, 0.04f, 1f) : TrainTheme.Warning,
                            $"[{w.GreenCount}点]");
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip($"多点未锁：候选 #{string.Join(", #", w.GreenPointIds)}");
                    }

                    var wid = TryResolveWorldId(w.WorldName);
                    var alreadyInS = IsSpotInSRank(wid, block.Hunt.MobId, 0, block.Hunt.TerritoryId);
                    var tpW = ImGui.CalcTextSize("前往").X + pad2;
                    var addSW = ImGui.CalcTextSize(alreadyInS ? "已入S" : "+S车").X + pad2;
                    var pillW = MathF.Max(74f * scale, ImGui.CalcTextSize(w.Tag).X + 12f * scale);
                    RightAlignSameLine(pillW + tpW + addSW + 12f * scale, 6f * scale);

                    var pillCol = w.Stage == AfkSpotStage.Soon
                        ? CoolingAccentColor
                        : ProgressColor(w.Percent, w.Stage == AfkSpotStage.Forced);
                    var frac = w.Stage == AfkSpotStage.Soon ? 0.15f : w.Percent / 100f;
                    DrawProgressPill(w.Tag, frac, pillCol, pillW, scale);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"{w.DataCenter} · {w.WorldName}\n{w.Tag} · {w.SubText}");

                    ImGui.SameLine(0, 4f * scale);
                    if (ImGui.SmallButton("前往"))
                    {
                        if (wid == 0)
                        {
                            _afkActionStatus = $"未找到服务器「{w.WorldName}」的 ID，请确认当前在国服区。";
                        }
                        else if (automation.TryGoToSpotAndLand(wid, block.Hunt.TerritoryId, block.Hunt.MapId,
                            new Vector2(pt.X, pt.Y), $"{w.WorldName} {block.Hunt.ZoneCn} #{pt.Id}", out var err))
                        {
                            _afkActionStatus = automation.SpotTravelStatus;
                        }
                        else
                        {
                            _afkActionStatus = string.IsNullOrWhiteSpace(err) ? "前往未能发起" : err;
                        }
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"跨服/传送至 {w.WorldName} · {block.Hunt.ZoneCn} 最近水晶，并自动飞抵 #{pt.Id} ({pt.X:0.00}, {pt.Y:0.00}) 点位落地");

                    ImGui.SameLine(0, 4f * scale);
                    if (DrawAddToSTrainSmallButton("AddSAfk", alreadyInS))
                        _afkActionStatus = alreadyInS
                            ? FocusSpotInSRank(wid, w.WorldName, 0, block.Hunt.MobId, block.Hunt.NameCn, block.Hunt.TerritoryId)
                            : AddSpotToSRank(wid, w.WorldName, 0, block.Hunt.MobId,
                                block.Hunt.NameCn, block.Hunt.TerritoryId, block.Hunt.MapId, block.Hunt.ZoneCn, pt.X, pt.Y,
                                isPreRecorded: true,
                                triggerPercent: w.Stage == AfkSpotStage.Forced ? Math.Max(100, w.Percent) : w.Stage == AfkSpotStage.Open ? w.Percent : 0);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(alreadyInS
                            ? $"S 车已收录该服 {block.Hunt.NameCn}；点击直接打开 S 车并定位该条记录"
                            : "将该挂机点位预录加入 S 车（同服跟随已有顺序，否则按触发概率降序排列）");

                    ImGui.PopID();
                }
            }
            EndAutoHeightCard();
            ImGui.PopID();
            ImGui.Spacing();
        }
    }

    private void DrawAfkSupplementalSections(AfkSpotZoneBlock block, DateTimeOffset now, float scale)
    {
        var unmapped = block.UnmappedOpenList;
        if (unmapped.Count > 0)
        {
            if (BeginAutoHeightCard("##AfkUnmappedCard", scale))
            {
                DrawBadge("已进闸", new Vector4(0.16f, 0.58f, 0.38f, 0.90f), Vector4.One, scale);
                ImGui.SameLine(0, 6f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"暂缺排点（{unmapped.Count} 服）");
                ImGui.Separator();

                for (int i = 0; i < unmapped.Count; i++)
                {
                    var w = unmapped[i];
                    ImGui.PushID($"AfkUnmap_{i}");
                    DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(w.WorldName);

                    var pillW = MathF.Max(78f * scale, ImGui.CalcTextSize(w.Tag).X + 12f * scale);
                    RightAlignSameLine(pillW, 6f * scale);
                    var col = ProgressColor(w.Percent, w.Stage == AfkSpotStage.Forced);
                    DrawProgressPill(w.Tag, w.Percent / 100f, col, pillW, scale);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"{w.DataCenter} · {w.WorldName}\n{w.Tag} · {w.SubText}");
                    ImGui.PopID();
                }
            }
            EndAutoHeightCard();
            ImGui.Spacing();
        }

        var cooling = block.CoolingList;
        if (cooling.Count > 0)
        {
            if (BeginAutoHeightCard("##AfkCoolingCard", scale, borderColor: CoolingAccentColor with { W = 0.55f }))
            {
                DrawBadge("未进闸", CoolingBadgeBgColor, Vector4.One, scale);
                ImGui.SameLine(0, 6f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"{block.Hunt.ZoneCn} 冷却中（{cooling.Count} 服）");
                ImGui.Separator();

                for (int i = 0; i < cooling.Count; i++)
                {
                    var item = cooling[i];
                    ImGui.PushID($"AfkCool_{i}");
                    DrawBadge(AfkSpotClient.DcShortBadge(item.DataCenter), DcBadgeColor(item.DataCenter), Vector4.One, scale);
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(item.WorldName);

                    var clockTxt = $"{FormatOpenClockShort(item.OpensAt, now)} 进闸";
                    var durTxt = $"{AfkSpotClient.FormatDur(item.RemainingSec)}后进闸";
                    var clockW = ImGui.CalcTextSize(clockTxt).X;
                    var pillW = MathF.Max(82f * scale, ImGui.CalcTextSize(durTxt).X + 12f * scale);
                    RightAlignSameLine(clockW + pillW + 10f * scale, 6f * scale);

                    ImGui.AlignTextToFramePadding();
                    ImGui.TextDisabled(clockTxt);
                    ImGui.SameLine(0, 6f * scale);
                    DrawProgressPill(durTxt, 0.12f, CoolingAccentColor, pillW, scale);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"{item.DataCenter} · {item.WorldName}\n{item.ZoneCn} · {item.NameCn}\n预计进闸：{item.OpensAt.ToLocalTime():MM-dd HH:mm}（{AfkSpotClient.FormatDur(item.RemainingSec)}后）");

                    ImGui.PopID();
                }
            }
            EndAutoHeightCard();
            ImGui.Spacing();
        }
        else if (block.ActivePoints.Count > 0)
        {
            ImGui.TextDisabled($"{block.Hunt.ZoneCn} 当前所选范围全部服务器均已进闸（0 服冷却中）。");
        }
    }

    private void DrawAfkAllCooldownView(AfkSpotSnapshot snap, float height, float scale)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
        ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14f, 12f) * scale);
        if (ImGui.BeginChild("##AfkAllCooling", new Vector2(-1, height), true))
        {
            ImGui.TextUnformatted($"{snap.DcScope}暂未拉取到挂机点位数据，请点击右上角「刷新」重试。");
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
    }

    private void SetAfkFlag(AfkHuntDefinition hunt, AfkSpotActivePoint pt)
    {
        _afkActionStatus = ssMinion.SetMapFlag(hunt.TerritoryId, hunt.MapId, new Vector2(pt.X, pt.Y))
            ? $"已插旗标记：{hunt.ZoneCn} #{pt.Id} ({pt.X:0.00}, {pt.Y:0.00})"
            : "地图标点失败，请稍后重试。";
    }
}
