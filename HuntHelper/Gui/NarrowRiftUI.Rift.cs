using Dalamud.Bindings.ImGui;
using HuntHelper.Managers;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Gui;

internal sealed partial class NarrowRiftUI
{
    private HuntFinderWorldCatalog catalog = HuntFinderWorldCatalog.Empty;
    private string group = "";
    private bool resetRouteScroll;
    private bool _riftMapMode;
    private int? _riftSelectedPointId;
    private bool? _riftSortDescending = true;
    private bool _riftCoolingExpanded = true;
    private NarrowRiftBucketSnapshot? _riftSnapshot;
    private Task<NarrowRiftBucketSnapshot>? _riftTask;
    private CancellationTokenSource? _riftCts;
    private string _riftError = "";

    private readonly HuntRowDragGesture<RiftBucketStopRow> routeDrag = new();
    private readonly List<string> _riftCustomOrder = new();
    private readonly HashSet<string> _riftHiddenKeys = new(StringComparer.Ordinal);
    private readonly List<RiftBucketStopRow> _riftVisible = new();
    private string? _riftSelectedKey;
    private string status = "";
    private string? macroDraft;
    private bool macroExpanded;

    private static readonly TimeSpan RiftAutoRefreshInterval = BucketFeedCache.DefaultTtl;

    internal static string FormatWorldLine(string worldName, uint instance) =>
        instance == 0 ? worldName : $"{worldName} {instance}";

    private void EnsureRiftFresh()
    {
        if (_riftTask != null) return;
        if (_riftSnapshot == null || DateTimeOffset.UtcNow - _riftSnapshot.FetchedAt >= RiftAutoRefreshInterval)
            RequestRiftFetch(forceRefresh: false);
    }

    private void RequestRiftFetch(bool forceRefresh = false)
    {
        CancelRiftRequest();
        _riftCts = new CancellationTokenSource();
        _riftError = "";
        var token = _riftCts.Token;
        var dc = group;
        _riftTask = Task.Run(() => riftBucket.FetchAsync(dc, forceRefresh, token), token);
    }

    private void CancelRiftRequest()
    {
        if (_riftCts == null) return;
        try { _riftCts.Cancel(); } catch { }
        _riftCts.Dispose();
        _riftCts = null;
        _riftTask = null;
    }

    private void PollRiftTask()
    {
        if (_riftTask is not { IsCompleted: true } task) return;
        _riftTask = null;
        try
        {
            _riftSnapshot = task.GetAwaiter().GetResult();
            _riftError = "";
            RebuildRiftOrderFromSnapshot();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _riftError = ex.Message;
        }
    }

    private void RebuildRiftOrderFromSnapshot()
    {
        if (_riftSnapshot == null) return;
        var allKeys = _riftSnapshot.OpenStops.Select(s => s.RowKey).ToHashSet(StringComparer.Ordinal);
        _riftHiddenKeys.RemoveWhere(k => !allKeys.Contains(k));

        if (_riftSortDescending.HasValue)
        {
            _riftCustomOrder.Clear();
            var sorted = SortStops(_riftSnapshot.OpenStops, _riftSortDescending.Value);
            foreach (var s in sorted) _riftCustomOrder.Add(s.RowKey);
            return;
        }

        // Preserve user's dragged order; append any newly opened stops sorted by progress descending
        _riftCustomOrder.RemoveAll(k => !allKeys.Contains(k));
        var present = _riftCustomOrder.ToHashSet(StringComparer.Ordinal);
        foreach (var s in _riftSnapshot.OpenStops)
            if (present.Add(s.RowKey)) _riftCustomOrder.Add(s.RowKey);
    }

    private static List<RiftBucketStopRow> SortStops(IReadOnlyList<RiftBucketStopRow> source, bool descending)
    {
        var list = source.ToList();
        list.Sort((a, b) =>
        {
            var c = descending ? b.ProgressScore.CompareTo(a.ProgressScore) : a.ProgressScore.CompareTo(b.ProgressScore);
            if (c != 0) return c;
            c = string.Compare(a.WorldName, b.WorldName, StringComparison.Ordinal);
            if (c != 0) return c;
            c = a.Instance.CompareTo(b.Instance);
            return c != 0 ? c : a.PointId.CompareTo(b.PointId);
        });
        return list;
    }

    private void RefreshVisibleRiftStops()
    {
        _riftVisible.Clear();
        if (_riftSnapshot == null) return;
        var byKey = _riftSnapshot.OpenStops.ToDictionary(s => s.RowKey, StringComparer.Ordinal);
        foreach (var key in _riftCustomOrder)
        {
            if (_riftHiddenKeys.Contains(key)) continue;
            if (byKey.TryGetValue(key, out var row))
                _riftVisible.Add(row);
        }
        // Append any stop not yet in custom order
        var seen = _riftVisible.Select(r => r.RowKey).ToHashSet(StringComparer.Ordinal);
        foreach (var row in _riftSnapshot.OpenStops)
        {
            if (_riftHiddenKeys.Contains(row.RowKey) || !seen.Add(row.RowKey)) continue;
            _riftVisible.Add(row);
            _riftCustomOrder.Add(row.RowKey);
        }
    }

    private void DrawRiftTab(float scale)
    {
        var now = DateTimeOffset.UtcNow;
        var snap = _riftSnapshot;
        var loading = _riftTask != null;
        RefreshVisibleRiftStops();

        // ── Row 1: Unified Header (identical rhythm to Kirlirger & AFK) ──
        ImGui.AlignTextToFramePadding();
        DrawBadge("6.0", TrainTheme.Color(ImGuiCol.Button), Vector4.One, scale);
        ImGui.SameLine(0, 6f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{NarrowRiftBucketClient.HuntNameCn} · {NarrowRiftBucketClient.ZoneNameCn}");

        if (snap != null)
        {
            ImGui.SameLine(0, 8f * scale);
            DrawBadge($"强制 {snap.TotalForced}",
                snap.TotalForced > 0 ? new Vector4(0.84f, 0.28f, 0.28f, 0.92f) : new Vector4(0.38f, 0.41f, 0.46f, 0.72f),
                Vector4.One, scale);
            ImGui.SameLine(0, 5f * scale);
            DrawBadge($"进闸 {snap.TotalOpen}", new Vector4(0.16f, 0.58f, 0.38f, 0.90f), Vector4.One, scale);
            if (snap.CoolingWorlds.Count > 0)
            {
                ImGui.SameLine(0, 5f * scale);
                DrawBadge($"未进闸 {snap.CoolingWorlds.Count}", CoolingBadgeBgColor, Vector4.One, scale);
            }
            if (snap.ActivePoints.Count > 0)
            {
                ImGui.SameLine(0, 5f * scale);
                DrawBadge($"{snap.ActivePoints.Count}点", new Vector4(0.24f, 0.50f, 0.78f, 0.88f), Vector4.One, scale);
            }
        }

        // Right controls: [车序列表] [点位地图] + DC Combo + Refresh + stamp
        var pad2 = ImGui.GetStyle().FramePadding.X * 2f;
        var listLbl = "车序列表";
        var mapLbl = "点位地图";
        var listBtnW = ImGui.CalcTextSize(listLbl).X + pad2 + 4f * scale;
        var mapBtnW = ImGui.CalcTextSize(mapLbl).X + pad2 + 4f * scale;
        var dcComboW = 86f * scale;
        var cooldown = loading ? 0 : riftBucket.GetRefreshCooldownSeconds();
        var refLbl = loading ? "刷新中…" : cooldown > 0 ? $"刷新 ({cooldown}s)" : "刷新";
        var refBtnW = ImGui.CalcTextSize(refLbl).X + pad2 + 4f * scale;
        var stamp = snap != null ? $"{snap.FetchedAt.ToLocalTime():HH:mm}" : "";
        var stampW = stamp.Length > 0 ? ImGui.CalcTextSize(stamp).X + 6f * scale : 0f;
        var rightW = listBtnW + mapBtnW + dcComboW + refBtnW + stampW + 20f * scale;

        if (!TryRightAlignSameLine(rightW, 8f * scale))
            ImGui.Spacing();

        if (new TrainTheme(!_riftMapMode ? TrainButtonTone.Accent : TrainButtonTone.Neutral).Button(listLbl, new Vector2(listBtnW, 0)))
            _riftMapMode = false;
        ImGui.SameLine(0, 4f * scale);
        if (new TrainTheme(_riftMapMode ? TrainButtonTone.Accent : TrainButtonTone.Neutral).Button(mapLbl, new Vector2(mapBtnW, 0)))
        {
            _riftMapMode = true;
            _riftSelectedPointId = null;
        }
        ImGui.SameLine(0, 6f * scale);

        ImGui.SetNextItemWidth(dcComboW);
        if (ImGui.BeginCombo("##RiftGroup", group.Length == 0 ? "四大区" : group))
        {
            DrawGroupOption("", "四大区");
            foreach (var dc in AfkSpotClient.DataCenters)
                DrawGroupOption(dc, dc);
            ImGui.EndCombo();
        }
        ImGui.SameLine(0, 6f * scale);

        ImGui.BeginDisabled(loading || cooldown > 0);
        if (new TrainTheme(TrainButtonTone.Accent).Button(refLbl, new Vector2(refBtnW, 0)))
            RequestRiftFetch(forceRefresh: true);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(cooldown > 0
                ? $"刚刚已同步，{cooldown} 秒后可再次手动刷新（5 分钟内自动复用熊站/雀巢共享缓存）"
                : "熊站优先查询，超限或无数据时自动由雀巢补全；三模块共享 5 分钟缓存，对两边服务器均实施温和限流");

        if (stamp.Length > 0)
        {
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(stamp);
        }

        if (_riftError.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(TrainTheme.Danger, $"拉取失败：{_riftError}");
        }
        else if (!string.IsNullOrEmpty(snap?.WarningNote))
        {
            ImGui.TextColored(TrainTheme.Warning, snap.WarningNote);
        }

        ImGui.Spacing();

        // ── Row 2: Unified Info Strip ──
        DrawRiftStatusBanner(snap, loading, scale);

        ImGui.Spacing();

        var bottomReserve = (macroExpanded ? 148f : 32f) * scale + (status.Length > 0 ? 22f * scale : 0f);
        var bodyHeight = MathF.Max(180f * scale, ImGui.GetContentRegionAvail().Y - bottomReserve - 6f * scale);

        if (snap == null)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
            ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
            if (ImGui.BeginChild("##RiftLoadingBox", new Vector2(-1, bodyHeight), true))
            {
                var msg = loading ? "正在拉取狭缝排点（熊站优先 · 雀巢自动补全 · 5 分钟共享缓存）…" : "点击右上角「刷新」加载狭缝点位";
                var a = ImGui.GetContentRegionAvail();
                ImGui.SetCursorPos(new Vector2(MathF.Max(12f, (a.X - ImGui.CalcTextSize(msg).X) * 0.5f), a.Y * 0.44f));
                ImGui.TextUnformatted(msg);
            }
            ImGui.EndChild();
            ImGui.PopStyleColor(2);
        }
        else if (_riftMapMode)
        {
            DrawRiftMapWorkspace(snap, now, bodyHeight, scale);
        }
        else
        {
            DrawRiftRouteSection(snap, now, bodyHeight, scale);
        }

        ImGui.Spacing();
        DrawRiftMacroSection(scale);

        if (status.Length != 0)
        {
            ImGui.Spacing();
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(TrainTheme.Success, status);
            ImGui.PopTextWrapPos();
        }
    }

    private static void DrawRiftStatusBanner(NarrowRiftBucketSnapshot? snap, bool loading, float scale)
    {
        var bg = IsLightTheme
            ? new Vector4(0.91f, 0.96f, 1.00f, 0.98f)
            : new Vector4(0.10f, 0.19f, 0.30f, 0.85f);
        var border = new Vector4(0.32f, 0.62f, 0.94f, 0.72f);
        var accent = IsLightTheme ? new Vector4(0.12f, 0.42f, 0.76f, 1f) : new Vector4(0.56f, 0.80f, 1.00f, 1f);

        var bh = 32f * scale;
        var pos = ImGui.GetCursorScreenPos();
        var availW = ImGui.GetContentRegionAvail().X;
        var max = pos + new Vector2(availW, bh);
        var draw = ImGui.GetWindowDrawList();

        draw.AddRectFilled(pos, max, ImGui.GetColorU32(bg), 6f * scale);
        draw.AddRect(pos, max, ImGui.GetColorU32(border), 6f * scale, ImDrawFlags.None, 1f);
        draw.AddRectFilled(new Vector2(pos.X + 1.5f, pos.Y + 6f * scale), new Vector2(pos.X + 5f * scale, max.Y - 6f * scale),
            ImGui.GetColorU32(accent), 2f * scale);

        var cy = pos.Y + (bh - ImGui.GetTextLineHeight()) * 0.5f;
        var x = pos.X + 14f * scale;
        var lbl = loading ? "正在同步" : (string.IsNullOrEmpty(snap?.SourceSummary) ? "熊站优先" : snap.SourceSummary);
        draw.AddText(new Vector2(x, cy), ImGui.GetColorU32(accent), lbl);
        x += ImGui.CalcTextSize(lbl).X + 10f * scale;

        var mainText = snap == null
            ? "等待加载狭缝实时排点…"
            : $"{snap.DcScope} {snap.TotalWorlds} 服 · {snap.TotalForced + snap.TotalOpen} 服已进闸 · {snap.OpenStops.Count} 个可踩候选点（{snap.CoolingWorlds.Count} 服冷却中）";
        var mainCol = IsLightTheme ? new Vector4(0.14f, 0.14f, 0.16f, 1f) : Vector4.One;
        draw.AddText(new Vector2(x, cy), ImGui.GetColorU32(mainCol), mainText);

        const string cacheHint = "5分钟缓存 · 双边限流保护";
        var hintW = ImGui.CalcTextSize(cacheHint).X;
        if (pos.X + availW - hintW - 12f * scale > x + ImGui.CalcTextSize(mainText).X + 14f * scale)
        {
            draw.AddText(new Vector2(pos.X + availW - hintW - 12f * scale, cy),
                ImGui.GetColorU32(TrainTheme.Color(ImGuiCol.TextDisabled)), cacheHint);
        }
        ImGui.Dummy(new Vector2(availW, bh));
    }

    private void DrawGroupOption(string value, string label)
    {
        if (!ImGui.Selectable(label, group == value) || group == value) return;
        group = value;
        config.RiftDcFilter = value;
        config.PointCenterDcInitialized = true;
        config.Save();
        resetRouteScroll = true;
        _riftSelectedPointId = null;
        routeDrag.Cancel();
        status = "";
        RequestRiftFetch(forceRefresh: false);
    }

    // ── View 1: Intuitive Route Table ──
    private void DrawRiftRouteSection(NarrowRiftBucketSnapshot snap, DateTimeOffset now, float sectionHeight, float scale)
    {
        routeDrag.Begin(group, _riftVisible);

        var hasCooling = snap.CoolingWorlds.Count > 0 || snap.UnmappedOpenWorlds.Count > 0;
        var coolingReserve = hasCooling
            ? (_riftCoolingExpanded ? MathF.Min(116f * scale, sectionHeight * 0.34f) : 28f * scale)
            : 0f;
        var mainBudget = MathF.Max(110f * scale, sectionHeight - coolingReserve - (hasCooling ? 6f * scale : 0f));

        TrainTheme.DrawSectionHeader($"可踩车序 ({_riftVisible.Count})", scale,
            _riftVisible.Count > 0 ? "长按行拖动 · 点击「触发进度」按概率排序" : "");

        var footerBarH = ImGui.GetFrameHeight() + 6f * scale;
        var tableHeight = MathF.Max(76f * scale, mainBudget - ImGui.GetTextLineHeightWithSpacing() - footerBarH);

        if (_riftVisible.Count == 0)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
            ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
            if (ImGui.BeginChild("##RiftEmpty", new Vector2(-1, tableHeight), true))
            {
                var msg = "所选范围当前暂无已锁定绿点的狭缝候选点位";
                var hint = "可查看下方冷却中服务器预计进闸时间，或切换其他大区查看。";
                var avail = ImGui.GetContentRegionAvail();
                var y = MathF.Max(12f * scale, (avail.Y - ImGui.GetTextLineHeightWithSpacing() * 2.4f) * 0.45f);
                ImGui.SetCursorPosY(y);
                var mw = ImGui.CalcTextSize(msg).X;
                ImGui.SetCursorPosX(MathF.Max(8f * scale, (avail.X - mw) * 0.5f));
                ImGui.TextUnformatted(msg);
                var hw = ImGui.CalcTextSize(hint).X;
                ImGui.SetCursorPosX(MathF.Max(8f * scale, (avail.X - hw) * 0.5f));
                ImGui.TextDisabled(hint);
            }
            ImGui.EndChild();
            ImGui.PopStyleColor(2);
        }
        else
        {
            var rowHeight = MathF.Max(ImGui.GetFrameHeight() + 4f * scale, 26f * scale);
            var opColW = RiftOpsColumnWidth(scale);
            var progColW = MathF.Max(110f * scale, ImGui.CalcTextSize("触发进度 ↓").X + 22f * scale);
            var coordColW = MathF.Max(104f * scale, ImGui.CalcTextSize("(39.99, 39.99)").X + 12f * scale);

            const ImGuiTableFlags tableFlags = ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg |
                ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.SizingFixedFit;

            if (ImGui.BeginTable("RiftRoute", 4, tableFlags, new Vector2(-1, tableHeight)))
            {
                if (resetRouteScroll)
                {
                    ImGui.SetScrollY(0);
                    resetRouteScroll = false;
                }
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("服务器", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("坐标", ImGuiTableColumnFlags.WidthFixed, coordColW);
                ImGui.TableSetupColumn("触发进度", ImGuiTableColumnFlags.WidthFixed, progColW);
                ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, opColW);

                ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
                ImGui.TableSetColumnIndex(0);
                ImGui.TableHeader("服务器");
                ImGui.TableSetColumnIndex(1);
                ImGui.TableHeader("坐标");
                ImGui.TableSetColumnIndex(2);
                DrawSortableProgressHeader(scale);
                ImGui.TableSetColumnIndex(3);
                ImGui.TableHeader("操作");

                for (int i = 0; i < _riftVisible.Count; i++)
                {
                    var stop = _riftVisible[i];
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
                    ImGui.TableSetColumnIndex(0);
                    if (!ImGui.IsRectVisible(new Vector2(1, rowHeight))) continue;

                    ImGui.PushID(stop.RowKey);

                    // Column 0: DC badge + World (no "无分线"; show 1/2/3 only when multi-instance)
                    DrawBadge(AfkSpotClient.DcShortBadge(stop.DataCenter), DcBadgeColor(stop.DataCenter), Vector4.One, scale);
                    ImGui.SameLine(0, 5f * scale);
                    ImGui.AlignTextToFramePadding();
                    var isSelected = _riftSelectedKey == stop.RowKey;
                    var rowLabel = $"{i + 1}. {FormatWorldLine(stop.WorldName, stop.Instance)}" +
                                   (stop.GreenCount >= 2 ? $" [{stop.GreenCount}点]" : "");
                    if (routeDrag.Selectable(stop, rowLabel, isSelected))
                        _riftSelectedKey = stop.RowKey;
                    if (!routeDrag.Dragging && ImGui.IsItemHovered())
                        DrawRiftStopTooltip(stop, now);

                    // Column 1: Refined Coordinates
                    ImGui.TableSetColumnIndex(1);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted($"({stop.X:0.00}, {stop.Y:0.00})");
                    if (!routeDrag.Dragging && ImGui.IsItemHovered())
                        DrawRiftStopTooltip(stop, now);

                    // Column 2: Trigger Progress pill
                    ImGui.TableSetColumnIndex(2);
                    var forced = stop.Stage == RiftBucketStage.Forced;
                    DrawProgressPill(stop.Tag, stop.Percent / 100f, ProgressColor(stop.Percent, forced), progColW - 6f * scale, scale);
                    if (ImGui.IsItemHovered())
                        DrawRiftStopTooltip(stop, now);

                    // Column 3: Flag + Go + Point macro + Add to S-train
                    ImGui.TableSetColumnIndex(3);
                    DrawRiftActionButtons(stop, scale);

                    ImGui.PopID();
                }

                if (routeDrag.FinishDrop(ImGui.GetFontSize() / 16f) is { } drop)
                {
                    var fromIdx = _riftCustomOrder.IndexOf(drop.Source.RowKey);
                    var toIdx = _riftCustomOrder.IndexOf(drop.Target.RowKey);
                    if (fromIdx >= 0 && toIdx >= 0)
                    {
                        if (drop.After) toIdx++;
                        if (fromIdx < toIdx) toIdx--;
                        if (fromIdx != toIdx && toIdx >= 0 && toIdx < _riftCustomOrder.Count)
                        {
                            var moving = _riftCustomOrder[fromIdx];
                            _riftCustomOrder.RemoveAt(fromIdx);
                            _riftCustomOrder.Insert(toIdx, moving);
                            _riftSortDescending = null;
                        }
                    }
                }
                ImGui.EndTable();
            }

            // Bottom row actions
            var hasSelected = _riftSelectedKey != null && _riftVisible.Any(s => s.RowKey == _riftSelectedKey);
            ImGui.BeginDisabled(!hasSelected);
            if (new TrainTheme(TrainButtonTone.Ghost).WithHover(TrainTheme.Danger).Button("移除选中") && _riftSelectedKey != null)
            {
                _riftHiddenKeys.Add(_riftSelectedKey);
                _riftSelectedKey = null;
            }
            ImGui.EndDisabled();
            if (_riftHiddenKeys.Count > 0)
            {
                ImGui.SameLine(0, 6f * scale);
                if (ImGui.SmallButton($"恢复已移除 ({_riftHiddenKeys.Count})"))
                    _riftHiddenKeys.Clear();
            }
            ImGui.SameLine(0, 8f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("悬停进度看距强制倒计时 · 点「+S车」直接录入 S 车");
        }

        if (hasCooling)
        {
            ImGui.Spacing();
            DrawRiftCoolingCollapsible(snap, now, MathF.Max(74f * scale, coolingReserve - 26f * scale), scale);
        }
    }

    private void DrawSortableProgressHeader(float scale)
    {
        var arrow = _riftSortDescending switch
        {
            true => " ↓",
            false => " ↑",
            _ => " ⇅"
        };
        var label = $"触发进度{arrow}";
        var cellAvail = ImGui.GetContentRegionAvail().X;
        ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, TrainTheme.Color(ImGuiCol.HeaderHovered) with { W = 0.45f });
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, TrainTheme.Color(ImGuiCol.HeaderActive) with { W = 0.65f });
        if (_riftSortDescending.HasValue)
            ImGui.PushStyleColor(ImGuiCol.Text, TrainTheme.Color(ImGuiCol.ButtonHovered));

        var clicked = ImGui.Selectable($"{label}##RiftProgSortHdr", false, ImGuiSelectableFlags.None, new Vector2(cellAvail, 0));

        if (_riftSortDescending.HasValue)
            ImGui.PopStyleColor();
        ImGui.PopStyleColor(3);

        if (ImGui.IsItemHovered())
        {
            var nextDesc = _riftSortDescending != true;
            ImGui.SetTooltip(nextDesc
                ? "点击按触发概率从高到低排列（强制 100% 置顶）"
                : "点击按触发概率从低到高排列");
        }

        if (clicked && _riftSnapshot != null && _riftVisible.Count > 1)
        {
            var nextDesc = _riftSortDescending != true;
            _riftSortDescending = nextDesc;
            _riftCustomOrder.Clear();
            foreach (var s in SortStops(_riftSnapshot.OpenStops, nextDesc))
                _riftCustomOrder.Add(s.RowKey);
            resetRouteScroll = true;
        }
    }

    // ── View 2: HD Interactive Map + Merged Point Cards (matching Kirlirger & AFK style) ──
    private void DrawRiftMapWorkspace(NarrowRiftBucketSnapshot snap, DateTimeOffset now, float bodyHeight, float scale)
    {
        var availW = ImGui.GetContentRegionAvail().X;
        var multiBarH = snap.MultiPointWorlds.Count > 0 ? 38f * scale : 0f;
        var mapBudgetH = MathF.Max(200f * scale, bodyHeight - multiBarH - 22f * scale);
        var mapSide = MathF.Floor(Math.Clamp(MathF.Min(mapBudgetH, availW * 0.46f), 220f * scale, 400f * scale));
        var leftColW = mapSide + 6f * scale;

        if (ImGui.BeginChild("##RiftMapCol", new Vector2(leftColW, bodyHeight), false, ImGuiWindowFlags.NoScrollbar))
        {
            DrawRiftInteractiveMap(snap, mapSide, now, scale);
            ImGui.TextDisabled("左键筛选 · 右键/双击地图标点 · 悬停看服列表");

            if (snap.MultiPointWorlds.Count > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, IsLightTheme
                    ? new Vector4(1.00f, 0.94f, 0.82f, 0.96f)
                    : new Vector4(0.32f, 0.21f, 0.08f, 0.72f));
                ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.88f, 0.56f, 0.16f, 0.85f));
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(7f, 4f) * scale);
                if (ImGui.BeginChild("##RiftMultiBar", new Vector2(mapSide, multiBarH - 4f * scale), true))
                {
                    var items = string.Join(" · ", snap.MultiPointWorlds.Select(m => $"{FormatWorldLine(m.WorldName, m.Instance)}({m.GreenPoints.Count}点)"));
                    ImGui.TextColored(IsLightTheme ? new Vector4(0.62f, 0.30f, 0.04f, 1f) : TrainTheme.Warning,
                        $"多点未锁：{items}");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("以下服务器狭缝仍有多个未排除绿点：\n" +
                            string.Join("\n", snap.MultiPointWorlds.Select(m =>
                                $"[{AfkSpotClient.DcShortBadge(m.DataCenter)}] {FormatWorldLine(m.WorldName, m.Instance)} ({m.Tag})：#{string.Join(", #", m.GreenPoints.Select(g => g.Id))}")));
                }
                ImGui.EndChild();
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(2);
            }
        }
        ImGui.EndChild();

        ImGui.SameLine(0, 8f * scale);

        if (ImGui.BeginChild("##RiftMapListCol", new Vector2(-1, bodyHeight), false))
        {
            if (snap.ActivePoints.Count > 0)
            {
                DrawRiftMergedPointCards(snap, now, scale);
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
                ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 10f) * scale);
                if (ImGui.BeginChild("##RiftMapEmpty", new Vector2(-1, 68f * scale), true, ImGuiWindowFlags.NoScrollbar))
                {
                    ImGui.TextUnformatted("当前所选范围暂无已锁定绿点的进闸狭缝服。");
                    ImGui.TextDisabled("下方已列出暂缺排点与未进闸冷却中的服务器状态。");
                }
                ImGui.EndChild();
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(2);
                ImGui.Spacing();
            }

            DrawRiftSupplementalCards(snap, now, scale);
        }
        ImGui.EndChild();
    }

    private void DrawRiftInteractiveMap(NarrowRiftBucketSnapshot snap, float side, DateTimeOffset now, float scale)
    {
        var (origin, draw, canvasHovered, mouse) = BeginSpotMapCanvas("##RiftMapCanvas", NarrowRiftBucketClient.TerritoryId, side, snap.GridDimension, scale);
        Vector2 ToScreen(float x, float y) => SpotToScreen(origin, side, snap.GridDimension, x, y);

        _activePointIds.Clear();
        for (int i = 0; i < snap.ActivePoints.Count; i++) _activePointIds.Add(snap.ActivePoints[i].Id);
        DrawInactiveCandidateDots(draw, origin, side, snap.GridDimension, snap.AllValidPoints, scale);

        RiftBucketActivePoint? hoveredPoint = null;
        float bestDistSq = MathF.Pow(18f * scale, 2f);

        foreach (var pt in snap.ActivePoints)
        {
            var c = ToScreen(pt.X, pt.Y);
            var isSelected = _riftSelectedPointId == pt.Id;
            var hasForced = pt.Stops.Any(s => s.Stage == RiftBucketStage.Forced);
            var multiWorld = pt.Stops.Count >= 2;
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
                var cntStr = pt.Stops.Count.ToString();
                var cntSz = ImGui.CalcTextSize(cntStr);
                draw.AddText(bCenter - cntSz * 0.5f, ImGui.GetColorU32(Vector4.One), cntStr);
            }
        }

        if (hoveredPoint != null)
        {
            if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                status = ssMinion.SetMapFlag(NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, new Vector2(hoveredPoint.X, hoveredPoint.Y))
                    ? $"已弹出地图并标记：天外天垓 #{hoveredPoint.Id} ({hoveredPoint.X:0.00}, {hoveredPoint.Y:0.00})"
                    : "地图标点失败，请稍后重试。";
            }
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                _riftSelectedPointId = _riftSelectedPointId == hoveredPoint.Id ? null : hoveredPoint.Id;
            }

            ImGui.BeginTooltip();
            ImGui.TextUnformatted($"天外天垓 · #{hoveredPoint.Id} 狭缝候选 ({hoveredPoint.X:0.00}, {hoveredPoint.Y:0.00})");
            ImGui.TextDisabled($"共 {hoveredPoint.Stops.Count} 服 · 右键/双击弹地图插红旗");
            ImGui.Separator();
            foreach (var s in hoveredPoint.Stops)
            {
                DrawBadge(AfkSpotClient.DcShortBadge(s.DataCenter), DcBadgeColor(s.DataCenter), Vector4.One, scale);
                ImGui.SameLine(0, 5f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(FormatWorldLine(s.WorldName, s.Instance));
                if (s.GreenCount >= 2)
                {
                    ImGui.SameLine(0, 4f * scale);
                    ImGui.TextColored(TrainTheme.Warning, $"[{s.GreenCount}点]");
                }
                ImGui.SameLine(0, 8f * scale);
                ImGui.TextColored(ProgressColor(s.Percent, s.Stage == RiftBucketStage.Forced), $"{s.Tag} · {s.Detail}");
            }
            ImGui.EndTooltip();
        }
        else if (canvasHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _riftSelectedPointId = null;
        }
    }

    private void DrawRiftMergedPointCards(NarrowRiftBucketSnapshot snap, DateTimeOffset now, float scale)
    {
        if (_riftSelectedPointId is { } pid)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(TrainTheme.Warning, $"已筛选：#{pid} 号点位");
            ImGui.SameLine(0, 8f * scale);
            if (ImGui.SmallButton("显示全部点位##RiftClearFilter"))
                _riftSelectedPointId = null;
            ImGui.Spacing();
        }

        var pad2 = ImGui.GetStyle().FramePadding.X * 2f;
        foreach (var pt in snap.ActivePoints)
        {
            if (_riftSelectedPointId.HasValue && _riftSelectedPointId.Value != pt.Id) continue;

            var isFocused = _riftSelectedPointId == pt.Id;
            ImGui.PushID($"RiftMapPt_{pt.Id}");
            if (BeginAutoHeightCard("##RiftPtCard", scale, borderColor: isFocused ? TrainTheme.Warning : CardBorderColor))
            {
                DrawBadge($"#{pt.Id}", new Vector4(0.14f, 0.64f, 0.38f, 0.95f), Vector4.One, scale);
                ImGui.SameLine(0, 6f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"({pt.X:0.00}, {pt.Y:0.00})");
                if (pt.Stops.Count >= 2)
                {
                    ImGui.SameLine(0, 6f * scale);
                    DrawBadge($"{pt.Stops.Count}服共用", new Vector4(0.84f, 0.44f, 0.14f, 0.90f), Vector4.One, scale);
                }

                var rightBtnsW = ImGui.CalcTextSize("标点").X + ImGui.CalcTextSize("复制").X + pad2 * 2f + 6f * scale;
                RightAlignSameLine(rightBtnsW, 6f * scale);
                if (ImGui.SmallButton("标点"))
                {
                    status = ssMinion.SetMapFlag(NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, new Vector2(pt.X, pt.Y))
                        ? $"已弹出地图并标记：天外天垓 #{pt.Id} ({pt.X:0.00}, {pt.Y:0.00})"
                        : "地图标点失败，请稍后重试。";
                }
                ImGui.SameLine(0, 4f * scale);
                if (ImGui.SmallButton("复制"))
                {
                    var text = $"天外天垓 ({pt.X:0.00}, {pt.Y:0.00})";
                    ImGui.SetClipboardText(text);
                    status = $"已复制坐标：{text}";
                }

                ImGui.Separator();

                for (int si = 0; si < pt.Stops.Count; si++)
                {
                    var stop = pt.Stops[si];
                    ImGui.PushID(si);

                    var rowStart = ImGui.GetCursorScreenPos();
                    var rowAvail = ImGui.GetContentRegionAvail().X;
                    var rowH = MathF.Max(22f * scale, ImGui.GetFrameHeight());
                    if (stop.GreenCount >= 2)
                    {
                        var warnBg = IsLightTheme
                            ? new Vector4(1.00f, 0.93f, 0.80f, 0.85f)
                            : new Vector4(0.36f, 0.22f, 0.07f, 0.48f);
                        ImGui.GetWindowDrawList().AddRectFilled(rowStart, rowStart + new Vector2(rowAvail, rowH),
                            ImGui.GetColorU32(warnBg), 3f * scale);
                    }

                    DrawBadge(AfkSpotClient.DcShortBadge(stop.DataCenter), DcBadgeColor(stop.DataCenter), Vector4.One, scale);
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(FormatWorldLine(stop.WorldName, stop.Instance));
                    if (stop.GreenCount >= 2)
                    {
                        ImGui.SameLine(0, 4f * scale);
                        ImGui.TextColored(IsLightTheme ? new Vector4(0.68f, 0.32f, 0.04f, 1f) : TrainTheme.Warning,
                            $"[{stop.GreenCount}点]");
                    }

                    var wid = TryResolveWorldId(stop.WorldName);
                    var alreadyInS = IsSpotInSRank(wid, NarrowRiftBucketClient.MobId, stop.Instance, NarrowRiftBucketClient.TerritoryId);
                    var pillW = MathF.Max(74f * scale, ImGui.CalcTextSize(stop.Tag).X + 12f * scale);
                    var goW = ImGui.CalcTextSize("前往").X + pad2;
                    var ptW = ImGui.CalcTextSize("点位").X + pad2;
                    var addSW = ImGui.CalcTextSize(alreadyInS ? "已入S" : "+S车").X + pad2;
                    RightAlignSameLine(pillW + goW + ptW + addSW + 14f * scale, 6f * scale);

                    DrawProgressPill(stop.Tag, stop.Percent / 100f, ProgressColor(stop.Percent, stop.Stage == RiftBucketStage.Forced), pillW, scale);
                    if (ImGui.IsItemHovered()) DrawRiftStopTooltip(stop, now);

                    ImGui.SameLine(0, 4f * scale);
                    if (ImGui.SmallButton("前往"))
                        GoToRiftStop(stop);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"跨服/传送至 {FormatWorldLine(stop.WorldName, stop.Instance)} · 天外天垓最近水晶并自动飞抵 ({stop.X:0.00}, {stop.Y:0.00}) 落地");

                    ImGui.SameLine(0, 4f * scale);
                    DrawRiftPointMacroButton(stop);

                    ImGui.SameLine(0, 4f * scale);
                    if (DrawAddToSTrainSmallButton("AddSRiftMap", alreadyInS))
                        status = alreadyInS
                            ? FocusSpotInSRank(wid, stop.WorldName, stop.Instance, NarrowRiftBucketClient.MobId, NarrowRiftBucketClient.HuntNameCn, NarrowRiftBucketClient.TerritoryId)
                            : AddSpotToSRank(wid, stop.WorldName, stop.Instance, NarrowRiftBucketClient.MobId,
                                NarrowRiftBucketClient.HuntNameCn, NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId,
                                NarrowRiftBucketClient.ZoneNameCn, stop.X, stop.Y,
                                isPreRecorded: true,
                                triggerPercent: stop.Stage == RiftBucketStage.Forced ? Math.Max(100, stop.Percent) : stop.Stage == RiftBucketStage.Open ? stop.Percent : 0);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(alreadyInS
                            ? "S 车已收录该服狭缝；点击直接打开 S 车并定位该条记录"
                            : "将该狭缝点位预录加入 S 车（同服跟随已有顺序，否则按触发概率降序排列）");

                    ImGui.PopID();
                }
            }
            EndAutoHeightCard();
            ImGui.PopID();
            ImGui.Spacing();
        }
    }

    private void DrawRiftCoolingCollapsible(NarrowRiftBucketSnapshot snap, DateTimeOffset now, float listHeight, float scale)
    {
        var totalSub = snap.CoolingWorlds.Count + snap.UnmappedOpenWorlds.Count;
        var title = snap.UnmappedOpenWorlds.Count > 0
            ? $"未进闸 / 冷却中（{snap.CoolingWorlds.Count} 服） · 暂缺排点（{snap.UnmappedOpenWorlds.Count} 服）##RiftCoolingHdr"
            : $"未进闸 / 冷却中（{snap.CoolingWorlds.Count} 服）##RiftCoolingHdr";
        _riftCoolingExpanded = ImGui.CollapsingHeader(title, ImGuiTreeNodeFlags.DefaultOpen);
        if (!_riftCoolingExpanded || totalSub == 0) return;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
        ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 5f) * scale);
        if (ImGui.BeginChild("##RiftCoolingList", new Vector2(-1, listHeight), true))
        {
            DrawRiftUnmappedRows(snap.UnmappedOpenWorlds, now, scale);
            if (snap.UnmappedOpenWorlds.Count > 0 && snap.CoolingWorlds.Count > 0) ImGui.Separator();
            DrawRiftCoolingRows(snap.CoolingWorlds, now, scale);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
    }

    private void DrawRiftSupplementalCards(NarrowRiftBucketSnapshot snap, DateTimeOffset now, float scale)
    {
        if (snap.UnmappedOpenWorlds.Count > 0)
        {
            if (BeginAutoHeightCard("##RiftUnmappedCard", scale))
            {
                DrawBadge("已进闸", new Vector4(0.16f, 0.58f, 0.38f, 0.90f), Vector4.One, scale);
                ImGui.SameLine(0, 6f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"暂缺排点（{snap.UnmappedOpenWorlds.Count} 服）");
                ImGui.Separator();
                DrawRiftUnmappedRows(snap.UnmappedOpenWorlds, now, scale);
            }
            EndAutoHeightCard();
            ImGui.Spacing();
        }

        if (snap.CoolingWorlds.Count > 0)
        {
            if (BeginAutoHeightCard("##RiftCoolingCard", scale, borderColor: CoolingAccentColor with { W = 0.55f }))
            {
                DrawBadge("未进闸", CoolingBadgeBgColor, Vector4.One, scale);
                ImGui.SameLine(0, 6f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"冷却中（{snap.CoolingWorlds.Count} 服）");
                ImGui.Separator();
                DrawRiftCoolingRows(snap.CoolingWorlds, now, scale);
            }
            EndAutoHeightCard();
            ImGui.Spacing();
        }
        else if (snap.UnknownWorlds.Count == 0)
        {
            ImGui.TextDisabled("当前所选范围全部狭缝服均已进闸（0 服冷却中）。");
        }
    }

    private void DrawRiftUnmappedRows(IReadOnlyList<RiftBucketWorldStatus> unmapped, DateTimeOffset now, float scale)
    {
        for (int i = 0; i < unmapped.Count; i++)
        {
            var w = unmapped[i];
            ImGui.PushID($"RiftUnmap_{i}");
            DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{FormatWorldLine(w.WorldName, w.Instance)}（暂缺排点）");

            var pillW = MathF.Max(78f * scale, ImGui.CalcTextSize(w.Tag).X + 12f * scale);
            RightAlignSameLine(pillW, 6f * scale);
            DrawProgressPill(w.Tag, w.Percent / 100f, ProgressColor(w.Percent, w.Stage == RiftBucketStage.Forced), pillW, scale);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{w.DataCenter} · {FormatWorldLine(w.WorldName, w.Instance)}\n{w.Tag} · {w.Detail}");
            ImGui.PopID();
        }
    }

    private void DrawRiftCoolingRows(IReadOnlyList<RiftBucketWorldStatus> cooling, DateTimeOffset now, float scale)
    {
        for (int i = 0; i < cooling.Count; i++)
        {
            var w = cooling[i];
            ImGui.PushID($"RiftCool_{i}");
            DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(FormatWorldLine(w.WorldName, w.Instance));

            var rem = w.OpensAt.HasValue ? w.OpensAt.Value - now : TimeSpan.Zero;
            var durText = rem.TotalSeconds > 0 ? $"{BearRiftWindow.FormatDuration(rem)}后进闸" : "即将进闸";
            var clockText = w.OpensAt is { } oa ? $"{FormatOpenClockShort(oa, now)} 进闸" : "";
            var clockW = clockText.Length > 0 ? ImGui.CalcTextSize(clockText).X + 8f * scale : 0f;
            var pillW = MathF.Max(82f * scale, ImGui.CalcTextSize(durText).X + 12f * scale);
            RightAlignSameLine(clockW + pillW, 6f * scale);

            if (clockText.Length > 0)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled(clockText);
                ImGui.SameLine(0, 6f * scale);
            }
            DrawProgressPill(durText, 0.12f, CoolingAccentColor, pillW, scale);
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted($"{w.DataCenter} · {FormatWorldLine(w.WorldName, w.Instance)} · 狭缝");
                ImGui.TextColored(CoolingAccentColor, w.Detail);
                if (w.OpensAt is { } o) ImGui.TextUnformatted($"预计进闸：{o.ToLocalTime():MM-dd HH:mm}");
                if (w.ForcedAt is { } f) ImGui.TextUnformatted($"预计强制：{f.ToLocalTime():MM-dd HH:mm}");
                ImGui.EndTooltip();
            }
            ImGui.PopID();
        }
    }

    private void DrawRiftStopTooltip(RiftBucketStopRow stop, DateTimeOffset now)
    {
        ImGui.BeginTooltip();
        ImGui.TextUnformatted($"{stop.DataCenter} · {FormatWorldLine(stop.WorldName, stop.Instance)}   天外天垓 #{stop.PointId} ({stop.X:0.00}, {stop.Y:0.00})");
        var col = ProgressColor(stop.Percent, stop.Stage == RiftBucketStage.Forced);
        ImGui.TextColored(col, $"{stop.Tag} · {stop.Detail}");
        if (stop.GreenCount >= 2)
            ImGui.TextColored(TrainTheme.Warning, $"多点未锁：候选 #{string.Join(", #", stop.GreenPointIds)}");
        if (stop.ForcedAt is { } fa)
            ImGui.TextDisabled($"强制时间：{FormatOpenClockShort(fa, now)}");
        ImGui.EndTooltip();
    }

    private void DrawRiftActionButtons(RiftBucketStopRow stop, float scale)
    {
        var label = FormatWorldLine(stop.WorldName, stop.Instance);
        if (ImGui.SmallButton("标点"))
        {
            status = ssMinion.SetMapFlag(NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, new Vector2(stop.X, stop.Y))
                ? $"已弹出地图并标记狭缝：{label} 天外天垓 ({stop.X:0.00}, {stop.Y:0.00})"
                : "地图标点失败，请稍后重试。";
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("弹出游戏大地图并在该天外天垓坐标处插红旗");

        ImGui.SameLine(0, 4f * scale);
        if (ImGui.SmallButton("前往"))
            GoToRiftStop(stop);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"跨服/传送至 {label} · 天外天垓最近水晶并自动飞抵 ({stop.X:0.00}, {stop.Y:0.00}) 落地");

        ImGui.SameLine(0, 4f * scale);
        DrawRiftPointMacroButton(stop);

        ImGui.SameLine(0, 4f * scale);
        var wid = TryResolveWorldId(stop.WorldName);
        var alreadyInS = IsSpotInSRank(wid, NarrowRiftBucketClient.MobId, stop.Instance, NarrowRiftBucketClient.TerritoryId);
        if (DrawAddToSTrainSmallButton("AddSRift", alreadyInS))
            status = alreadyInS
                ? FocusSpotInSRank(wid, stop.WorldName, stop.Instance, NarrowRiftBucketClient.MobId, NarrowRiftBucketClient.HuntNameCn, NarrowRiftBucketClient.TerritoryId)
                : AddSpotToSRank(wid, stop.WorldName, stop.Instance, NarrowRiftBucketClient.MobId,
                    NarrowRiftBucketClient.HuntNameCn, NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId,
                    NarrowRiftBucketClient.ZoneNameCn, stop.X, stop.Y,
                    isPreRecorded: true,
                    triggerPercent: stop.Stage == RiftBucketStage.Forced ? Math.Max(100, stop.Percent) : stop.Stage == RiftBucketStage.Open ? stop.Percent : 0);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(alreadyInS
                ? "S 车已收录该服狭缝；点击直接打开 S 车并定位该条记录"
                : "将该狭缝点位预录加入 S 车（同服跟随已有顺序，否则按触发概率降序排列）");
    }

    private void GoToRiftStop(RiftBucketStopRow stop)
    {
        var wid = TryResolveWorldId(stop.WorldName);
        if (wid == 0)
        {
            status = $"未找到服务器「{stop.WorldName}」的 ID，请确认当前在国服。";
            return;
        }
        var label = FormatWorldLine(stop.WorldName, stop.Instance);
        if (automation.TryGoToSpotAndLand(wid, NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId,
                new Vector2(stop.X, stop.Y), $"{label} 狭缝", out var err))
            status = automation.SpotTravelStatus;
        else
            status = string.IsNullOrWhiteSpace(err) ? "前往未能发起" : err;
    }

    private HuntRiftStop? ToMacroRiftStop(RiftBucketStopRow stop)
    {
        var wid = TryResolveWorldId(stop.WorldName);
        if (wid == 0) return null;
        return new HuntRiftStop(wid, stop.WorldName, stop.Instance, stop.X, stop.Y, _riftSnapshot?.FetchedAt ?? DateTimeOffset.UtcNow);
    }

    private void DrawRiftPointMacroButton(RiftBucketStopRow stop)
    {
        var macroStop = ToMacroRiftStop(stop);
        ImGui.BeginDisabled(macroBusy() || macroStop == null);
        if (ImGui.SmallButton("点位") && macroStop != null)
            status = sendMacro(macroStop, false);
        ImGui.EndDisabled();
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 30 * ImGui.GetFontSize());
        ImGui.TextUnformatted($"{FormatWorldLine(stop.WorldName, stop.Instance)} · 天外天垓 ({stop.X:0.00}, {stop.Y:0.00})");
        var macro = getMacro();
        ImGui.TextUnformatted(macroStop != null && HuntPointMacro.TryRenderNativeText(macro, macroStop.AsMacroTarget(), "S", currentWorld(), out var text)
            ? text : macro);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    private void DrawRiftMacroSection(float scale)
    {
        macroExpanded = ImGui.CollapsingHeader("踩点宏");
        if (!macroExpanded) return;

        var draft = macroDraft ?? getMacro();
        if (ImGui.InputTextMultiline("##RiftMacro", ref draft, 6000, new Vector2(-1, MathF.Max(82f * scale, ImGui.GetTextLineHeight() * 4.5f))))
            macroDraft = draft;

        ImGui.BeginDisabled(macroDraft == null || string.IsNullOrWhiteSpace(macroDraft));
        if (new TrainTheme(TrainButtonTone.Accent).Button("保存踩点宏") && macroDraft is { } text)
        {
            try { saveMacro(text); macroDraft = null; status = "已保存踩点宏。"; }
            catch (Exception ex) { status = $"宏保存失败：{ex.Message}"; }
        }
        ImGui.EndDisabled();
        ImGui.SameLine(0, 8f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("支持 <服务器> <分线> <flag> <wait.N>");
    }

    private static float RiftOpsColumnWidth(float scale)
    {
        var pad = ImGui.GetStyle().FramePadding.X * 2f;
        var w = ImGui.CalcTextSize("标点").X + pad +
                ImGui.CalcTextSize("前往").X + pad +
                ImGui.CalcTextSize("点位").X + pad +
                MathF.Max(ImGui.CalcTextSize("+S车").X, ImGui.CalcTextSize("已入S").X) + pad +
                18f * scale;
        return MathF.Ceiling(w);
    }
}
