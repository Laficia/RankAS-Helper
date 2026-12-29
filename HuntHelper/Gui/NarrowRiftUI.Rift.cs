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
    private enum RiftSortMode { ProgressDesc, ProgressAsc, WorldAsc, WorldDesc, Custom }

    private HuntFinderWorldCatalog catalog = HuntFinderWorldCatalog.Empty;
    private string group = "";
    private bool resetRouteScroll;
    private bool _riftMapMode;
    private RiftSortMode _riftSortMode = RiftSortMode.ProgressDesc;
    private bool _riftCoolingExpanded = true;
    private NarrowRiftBucketSnapshot? _riftSnapshot;
    private NarrowRiftBucketSnapshot? _riftPendingSnapshot;
    private long _riftReqGen;
    private Task<NarrowRiftBucketSnapshot>? _riftTask;
    private Task<(bool Ok, string Message)>? _riftSingleTask;
    private CancellationTokenSource? _riftCts;
    private string _riftError = "";

    private readonly HuntRowDragGesture<RiftBucketStopRow> routeDrag = new();
    private readonly List<string> _riftCustomOrder = new();
    private readonly HashSet<string> _riftHiddenKeys = new(StringComparer.Ordinal);
    private readonly List<RiftBucketStopRow> _riftVisible = new();
    private bool _riftVisibleDirty = true;
    private NarrowRiftBucketSnapshot? _riftVisibleSnap;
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
        if (_riftSnapshot == null)
            RequestRiftFetch(forceRefresh: false, cacheOnly: true);
    }

    private void RequestRiftFetch(bool forceRefresh = false, bool cacheOnly = false)
    {
        CancelRiftRequest();
        _riftCts = new CancellationTokenSource();
        _riftError = "";
        var token = _riftCts.Token;
        var dc = group;
        var gen = Interlocked.Increment(ref _riftReqGen);
        PrepareLocalSonarSnapshot?.Invoke();
        _riftTask = Task.Run(() => cacheOnly
            ? riftBucket.FetchCachedOnlyAsync(dc, token)
            : riftBucket.FetchProgressiveAsync(dc, forceRefresh, snap =>
            {
                if (Volatile.Read(ref _riftReqGen) == gen && !token.IsCancellationRequested)
                    Interlocked.Exchange(ref _riftPendingSnapshot, snap);
            }, token), token);
    }

    private void CancelRiftRequest()
    {
        Interlocked.Increment(ref _riftReqGen);
        Interlocked.Exchange(ref _riftPendingSnapshot, null);
        if (_riftCts == null) return;
        try { _riftCts.Cancel(); } catch { }
        _riftCts.Dispose();
        _riftCts = null;
        _riftTask = null;
    }

    private void PollRiftTask()
    {
        if (_riftSingleTask is { IsCompleted: true } singleTask)
        {
            _riftSingleTask = null;
            try
            {
                var (ok, msg) = singleTask.GetAwaiter().GetResult();
                status = msg;
                if (ok && _riftTask == null)
                    RequestRiftFetch(forceRefresh: false, cacheOnly: true);
            }
            catch (Exception ex) { status = $"拉取失败：{ex.Message}"; }
        }

        var partial = Interlocked.Exchange(ref _riftPendingSnapshot, null);
        if (partial != null)
        {
            _riftSnapshot = partial;
            _riftError = "";
            RebuildRiftOrderFromSnapshot();
        }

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

        if (_riftSortMode != RiftSortMode.Custom)
        {
            _riftCustomOrder.Clear();
            var sorted = SortStops(_riftSnapshot.OpenStops, _riftSortMode);
            foreach (var s in sorted) _riftCustomOrder.Add(s.RowKey);
            _riftVisibleDirty = true;
            return;
        }

        // Preserve user's dragged order; append any newly opened stops sorted by Bear world order then progress
        _riftCustomOrder.RemoveAll(k => !allKeys.Contains(k));
        var present = _riftCustomOrder.ToHashSet(StringComparer.Ordinal);
        foreach (var s in SortStops(_riftSnapshot.OpenStops, RiftSortMode.ProgressDesc))
            if (present.Add(s.RowKey)) _riftCustomOrder.Add(s.RowKey);
        _riftVisibleDirty = true;
    }

    private static List<RiftBucketStopRow> SortStops(IReadOnlyList<RiftBucketStopRow> source, RiftSortMode mode)
    {
        var list = source.ToList();
        list.Sort((a, b) =>
        {
            int c = mode switch
            {
                RiftSortMode.ProgressAsc => a.ProgressScore.CompareTo(b.ProgressScore),
                RiftSortMode.WorldAsc => CnWorldCatalog.CompareBearWorldOrder(a.WorldName, b.WorldName),
                RiftSortMode.WorldDesc => CnWorldCatalog.CompareBearWorldOrder(b.WorldName, a.WorldName),
                _ => b.ProgressScore.CompareTo(a.ProgressScore),
            };
            if (c != 0) return c;
            if (mode is RiftSortMode.WorldAsc or RiftSortMode.WorldDesc)
            {
                c = a.Instance.CompareTo(b.Instance);
                if (c != 0) return c;
                c = b.ProgressScore.CompareTo(a.ProgressScore);
                if (c != 0) return c;
                return a.PointId.CompareTo(b.PointId);
            }
            c = CnWorldCatalog.CompareBearWorldOrder(a.WorldName, b.WorldName);
            if (c != 0) return c;
            c = a.Instance.CompareTo(b.Instance);
            return c != 0 ? c : a.PointId.CompareTo(b.PointId);
        });
        return list;
    }

    private void RefreshVisibleRiftStops()
    {
        if (!_riftVisibleDirty && ReferenceEquals(_riftVisibleSnap, _riftSnapshot)) return;
        _riftVisibleDirty = false;
        _riftVisibleSnap = _riftSnapshot;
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
        var mapLbl = "按点位";
        var listBtnW = ImGui.CalcTextSize(listLbl).X + pad2 + 4f * scale;
        var mapBtnW = ImGui.CalcTextSize(mapLbl).X + pad2 + 4f * scale;
        var dcComboW = 86f * scale;
        var cooldown = loading ? 0 : riftBucket.GetRefreshCooldownSeconds();
        var refLbl = loading ? "刷新中…" : cooldown > 0 ? $"刷新 ({FormatCooldownShort(cooldown)})" : "刷新";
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
            _riftMapMode = true;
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
                ? $"刚刚已同步，{FormatCooldownLong(cooldown)}后可再次手动刷新（不点不抓；25 分钟缓存、单点锁定 2 小时缓存）"
                : "手动点击才抓取（先熊站、失败再雀巢；计时共用 1 次请求，排点只查当前页当前大区；25 分钟缓存、单点 2 小时缓存）");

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
                var msg = loading ? "正在拉取狭缝计时列表（25 分钟缓存 · 抓到死亡才清除）…" : "点击右上角「刷新」加载狭缝点位";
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

    private static string FormatCooldownShort(int seconds) =>
        seconds >= 60 ? $"{seconds / 60}:{seconds % 60:00}" : $"{seconds}s";

    private static string FormatCooldownLong(int seconds) =>
        seconds >= 60 ? $"{seconds / 60} 分 {seconds % 60:00} 秒" : $"{seconds} 秒";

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
        var lbl = !string.IsNullOrEmpty(snap?.SourceSummary)
            ? snap.SourceSummary
            : (loading ? "正在同步计时" : "熊站优先");
        draw.AddText(new Vector2(x, cy), ImGui.GetColorU32(accent), lbl);
        x += ImGui.CalcTextSize(lbl).X + 10f * scale;

        var pendingNote = snap != null && snap.PendingPointList.Count > 0 ? $" · 待排 {snap.PendingPointList.Count} 服" : "";
        var mainText = snap == null
            ? "等待加载狭缝实时排点…"
            : $"{snap.DcScope} {snap.TotalWorlds} 服 · {snap.TotalForced + snap.TotalOpen} 服已进闸 · {snap.OpenStops.Count} 个可踩候选点{pendingNote}（{snap.CoolingWorlds.Count} 服冷却中）";
        var mainCol = IsLightTheme ? new Vector4(0.14f, 0.14f, 0.16f, 1f) : Vector4.One;
        draw.AddText(new Vector2(x, cy), ImGui.GetColorU32(mainCol), mainText);

        const string cacheHint = "25分钟缓存 · 死亡自动失效";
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
        routeDrag.Cancel();
        status = "";
        RequestRiftFetch(forceRefresh: false, cacheOnly: true);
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

        var pendingList = snap.PendingPointList;
        var totalShown = _riftVisible.Count + pendingList.Count;
        var headerSuffix = pendingList.Count > 0
            ? $"后台正在温和补齐 {pendingList.Count} 服排点…"
            : (_riftVisible.Count > 0 ? "长按行拖动 · 点「服务器」按熊站排 · 点「触发进度」按概率排" : "");
        TrainTheme.DrawSectionHeader($"可踩车序 ({totalShown})", scale, headerSuffix);

        var footerBarH = ImGui.GetFrameHeight() + 6f * scale;
        var tableHeight = MathF.Max(76f * scale, mainBudget - ImGui.GetTextLineHeightWithSpacing() - footerBarH);

        if (totalShown == 0)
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
                DrawRiftSortHeader("服务器", isWorldHeader: true);
                ImGui.TableSetColumnIndex(1);
                ImGui.TableHeader("坐标");
                ImGui.TableSetColumnIndex(2);
                DrawRiftSortHeader("触发进度", isWorldHeader: false);
                ImGui.TableSetColumnIndex(3);
                ImGui.TableHeader("操作");

                for (int i = 0; i < _riftVisible.Count; i++)
                {
                    var stop = _riftVisible[i];
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
                    ImGui.TableSetColumnIndex(0);
                    if (!ImGui.IsRectVisible(new Vector2(1, rowHeight))) continue;

                    ImGui.PushID(stop.RowKey);

                    // Column 0: 3px semantic stripe + DC badge + World (no "无分线"; show 1/2/3 only when multi-instance)
                    var rowStripe = ProgressColor(stop.Percent, stop.Stage == RiftBucketStage.Forced);
                    var cellPos = ImGui.GetCursorScreenPos();
                    ImGui.GetWindowDrawList().AddRectFilled(
                        new Vector2(cellPos.X - ImGui.GetStyle().CellPadding.X + 1f, cellPos.Y + 3f * scale),
                        new Vector2(cellPos.X - ImGui.GetStyle().CellPadding.X + 4f * scale, cellPos.Y + rowHeight - 3f * scale),
                        ImGui.GetColorU32(rowStripe), 1.5f * scale);
                    DrawBadge(AfkSpotClient.DcShortBadge(stop.DataCenter), DcBadgeColor(stop.DataCenter), Vector4.One, scale);
                    ImGui.SameLine(0, 5f * scale);
                    ImGui.AlignTextToFramePadding();
                    var isSelected = _riftSelectedKey == stop.RowKey;
                    var rowLabel = $"{i + 1}. {FormatWorldLine(stop.WorldName, stop.Instance)}" +
                                   (stop.GreenCount >= 2 ? $" [{stop.GreenCount}点]" : "");
                    if (routeDrag.Selectable(stop, rowLabel, isSelected))
                    {
                        _riftSelectedKey = stop.RowKey;
                        status = ssMinion.SetMapFlag(NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, new Vector2(stop.X, stop.Y))
                            ? $"已弹出地图并标记狭缝：{FormatWorldLine(stop.WorldName, stop.Instance)} 天外天垓 ({stop.X:0.00}, {stop.Y:0.00})"
                            : "地图标点失败，请稍后重试。";
                    }
                    if (!routeDrag.Dragging && ImGui.IsItemHovered())
                        DrawRiftStopTooltip(stop, now);
                    if (ImGui.BeginPopupContextItem("##RiftRowCtx"))
                    {
                        if (ImGui.MenuItem("弹出地图标点"))
                            status = ssMinion.SetMapFlag(NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, new Vector2(stop.X, stop.Y))
                                ? $"已弹出地图并标记狭缝：{FormatWorldLine(stop.WorldName, stop.Instance)} 天外天垓 ({stop.X:0.00}, {stop.Y:0.00})"
                                : "地图标点失败，请稍后重试。";
                        if (ImGui.MenuItem("前往")) GoToRiftStop(stop);
                        if (ImGui.MenuItem("复制此服绿点") && _riftSnapshot != null)
                        {
                            var copyText = FormatRiftCopyText(stop, _riftSnapshot.AllValidPoints);
                            ImGui.SetClipboardText(copyText);
                            status = $"已复制：{copyText}";
                        }
                        if (ImGui.MenuItem("仅拉取此服排点"))
                            RequestSingleRiftWorld(stop.DataCenter, stop.WorldName, stop.Instance);
                        ImGui.Separator();
                        if (ImGui.MenuItem("移出列表"))
                        {
                            _riftHiddenKeys.Add(stop.RowKey);
                            _riftVisibleDirty = true;
                            if (_riftSelectedKey == stop.RowKey) _riftSelectedKey = null;
                        }
                        ImGui.EndPopup();
                    }

                    // Column 1: Clickable Refined Coordinates (pop open game map with flag)
                    ImGui.TableSetColumnIndex(1);
                    ImGui.AlignTextToFramePadding();
                    if (ImGui.Selectable($"({stop.X:0.00}, {stop.Y:0.00})##rc{i}"))
                    {
                        _riftSelectedKey = stop.RowKey;
                        status = ssMinion.SetMapFlag(NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, new Vector2(stop.X, stop.Y))
                            ? $"已弹出地图并标记狭缝：{FormatWorldLine(stop.WorldName, stop.Instance)} 天外天垓 ({stop.X:0.00}, {stop.Y:0.00})"
                            : "地图标点失败，请稍后重试。";
                    }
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

                for (int i = 0; i < pendingList.Count; i++)
                {
                    var pw = pendingList[i];
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
                    ImGui.TableSetColumnIndex(0);
                    if (!ImGui.IsRectVisible(new Vector2(1, rowHeight))) continue;

                    ImGui.PushID($"RiftPend_{pw.WorldName}_{pw.Instance}");
                    var forced = pw.Stage == RiftBucketStage.Forced;
                    var rowStripe = ProgressColor(pw.Percent, forced);
                    var cellPos = ImGui.GetCursorScreenPos();
                    ImGui.GetWindowDrawList().AddRectFilled(
                        new Vector2(cellPos.X - ImGui.GetStyle().CellPadding.X + 1f, cellPos.Y + 3f * scale),
                        new Vector2(cellPos.X - ImGui.GetStyle().CellPadding.X + 4f * scale, cellPos.Y + rowHeight - 3f * scale),
                        ImGui.GetColorU32(rowStripe), 1.5f * scale);
                    DrawBadge(AfkSpotClient.DcShortBadge(pw.DataCenter), DcBadgeColor(pw.DataCenter), Vector4.One, scale);
                    ImGui.SameLine(0, 5f * scale);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted($"{_riftVisible.Count + i + 1}. {FormatWorldLine(pw.WorldName, pw.Instance)}");
                    if (ImGui.BeginPopupContextItem($"##RiftPendCtx_{i}"))
                    {
                        if (ImGui.MenuItem("仅拉取此服排点"))
                            RequestSingleRiftWorld(pw.DataCenter, pw.WorldName, pw.Instance);
                        ImGui.EndPopup();
                    }

                    ImGui.TableSetColumnIndex(1);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextDisabled("排点中…");

                    ImGui.TableSetColumnIndex(2);
                    DrawProgressPill(pw.Tag, pw.Percent / 100f, rowStripe, progColW - 6f * scale, scale);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"{pw.DataCenter} · {FormatWorldLine(pw.WorldName, pw.Instance)}\n{pw.Tag} · {pw.Detail}\n正在后台低频补齐绿点…");

                    ImGui.TableSetColumnIndex(3);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextDisabled("等待排点");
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
                            _riftSortMode = RiftSortMode.Custom;
                            _riftVisibleDirty = true;
                        }
                    }
                }
                ImGui.EndTable();
            }

            // Bottom row actions
            if (_riftHiddenKeys.Count > 0)
            {
                if (ImGui.SmallButton($"恢复已移除 ({_riftHiddenKeys.Count})"))
                {
                    _riftHiddenKeys.Clear();
                    _riftVisibleDirty = true;
                }
                ImGui.SameLine(0, 8f * scale);
            }
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("左键名字/坐标弹地图标点 · 右键行可移出列表");
        }

        if (hasCooling)
        {
            ImGui.Spacing();
            DrawRiftCoolingCollapsible(snap, now, MathF.Max(74f * scale, coolingReserve - 26f * scale), scale);
        }
    }

    private static string FormatRiftCopyText(RiftBucketStopRow stop, IReadOnlyList<AfkSpotPointCoord> sPts)
    {
        var world = FormatWorldLine(stop.WorldName, stop.Instance);
        var pts = new List<string>(stop.GreenPointIds.Length);
        foreach (var pid in stop.GreenPointIds)
        {
            var coord = sPts.FirstOrDefault(p => p.Id == pid);
            if (coord != null) pts.Add($"#{pid} ({coord.X:0.0}, {coord.Y:0.0})");
        }
        if (pts.Count == 0) pts.Add($"#{stop.PointId} ({stop.X:0.0}, {stop.Y:0.0})");
        return $"{world} · 狭缝（{stop.Tag}）剩余{pts.Count}点：{string.Join(" / ", pts)}";
    }

    private void RequestSingleRiftWorld(string dc, string worldName, uint instance)
    {
        if (_riftTask != null || _riftSingleTask != null) { status = "当前正在刷新，请稍候…"; return; }
        var label = FormatWorldLine(worldName, instance);
        status = $"正在拉取 {label} 排点…";
        _riftSingleTask = Task.Run(async () =>
        {
            var ok = await riftBucket.FetchSingleWorldAsync(dc, worldName, instance, CancellationToken.None).ConfigureAwait(false);
            return ok
                ? (true, $"已更新 {label} 排点")
                : (false, $"{label} 暂未拿到有效排点（可能受限流或无数据）");
        });
    }

    private void DrawRiftSortHeader(string title, bool isWorldHeader)
    {
        var active = isWorldHeader
            ? _riftSortMode is RiftSortMode.WorldAsc or RiftSortMode.WorldDesc
            : _riftSortMode is RiftSortMode.ProgressDesc or RiftSortMode.ProgressAsc;
        var arrow = isWorldHeader
            ? (_riftSortMode == RiftSortMode.WorldAsc ? " ↑" : _riftSortMode == RiftSortMode.WorldDesc ? " ↓" : " ⇅")
            : (_riftSortMode == RiftSortMode.ProgressDesc ? " ↓" : _riftSortMode == RiftSortMode.ProgressAsc ? " ↑" : " ⇅");
        var label = $"{title}{arrow}";
        var cellAvail = ImGui.GetContentRegionAvail().X;
        ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, TrainTheme.Color(ImGuiCol.HeaderHovered) with { W = 0.45f });
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, TrainTheme.Color(ImGuiCol.HeaderActive) with { W = 0.65f });
        if (active) ImGui.PushStyleColor(ImGuiCol.Text, TrainTheme.Color(ImGuiCol.ButtonHovered));

        var clicked = ImGui.Selectable($"{label}##RiftSortHdr_{(isWorldHeader ? "W" : "P")}", false, ImGuiSelectableFlags.None, new Vector2(cellAvail, 0));

        if (active) ImGui.PopStyleColor();
        ImGui.PopStyleColor(3);

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(isWorldHeader
                ? "点击按熊站服务器顺序排列（鸟 → 猫 → 猪 → 狗）"
                : "点击按触发概率排序（强制 100% 置顶）");

        if (clicked && _riftSnapshot != null && _riftVisible.Count > 1)
        {
            _riftSortMode = isWorldHeader
                ? (_riftSortMode == RiftSortMode.WorldAsc ? RiftSortMode.WorldDesc : RiftSortMode.WorldAsc)
                : (_riftSortMode == RiftSortMode.ProgressDesc ? RiftSortMode.ProgressAsc : RiftSortMode.ProgressDesc);
            _riftCustomOrder.Clear();
            foreach (var s in SortStops(_riftSnapshot.OpenStops, _riftSortMode))
                _riftCustomOrder.Add(s.RowKey);
            _riftVisibleDirty = true;
            resetRouteScroll = true;
        }
    }

    // ── View 2: Minimal-linear merged point cards (no embedded map texture load) ──
    private void DrawRiftMapWorkspace(NarrowRiftBucketSnapshot snap, DateTimeOffset now, float bodyHeight, float scale)
    {
        if (ImGui.BeginChild("##RiftMapListCol", new Vector2(-1, bodyHeight), false))
        {
            if (snap.PendingPointList.Count > 0)
            {
                var pItems = string.Join(" · ", snap.PendingPointList.Select(p => FormatWorldLine(p.WorldName, p.Instance)));
                DrawMultiPointStrip($"后台温和排点中（剩余 {snap.PendingPointList.Count} 服）：{pItems}",
                    "计时列表已秒出，正在按低频礼貌限制逐服补齐绿点（关窗即停）", scale);
                ImGui.Spacing();
            }

            if (snap.MultiPointWorlds.Count > 0)
            {
                var items = string.Join(" · ", snap.MultiPointWorlds.Select(m => $"{FormatWorldLine(m.WorldName, m.Instance)}({m.GreenPoints.Count}点)"));
                var tip = "以下服务器狭缝仍有多个未排除绿点：\n" +
                    string.Join("\n", snap.MultiPointWorlds.Select(m =>
                        $"[{AfkSpotClient.DcShortBadge(m.DataCenter)}] {FormatWorldLine(m.WorldName, m.Instance)} ({m.Tag})：#{string.Join(", #", m.GreenPoints.Select(g => g.Id))}"));
                DrawMultiPointStrip($"多点未锁（橙底）：{items}", tip, scale);
                ImGui.Spacing();
            }

            if (snap.ActivePoints.Count > 0)
            {
                DrawRiftMergedPointCards(snap, now, scale);
            }
            else if (snap.PendingPointList.Count == 0)
            {
                if (BeginAutoHeightCard("##RiftMapEmpty", scale, topAccent: CoolingAccentColor))
                {
                    ImGui.TextUnformatted("当前所选范围暂无已锁定绿点的进闸狭缝服。");
                    ImGui.TextDisabled("下方已列出暂缺排点与未进闸冷却中的服务器状态。");
                }
                EndAutoHeightCard();
                ImGui.Spacing();
            }

            DrawRiftSupplementalCards(snap, now, scale);
        }
        ImGui.EndChild();
    }

    private void DrawRiftMergedPointCards(NarrowRiftBucketSnapshot snap, DateTimeOffset now, float scale)
    {
        var availW = ImGui.GetContentRegionAvail().X;
        var gap = 8f * scale;
        var twoCol = ShouldUseTwoColumns(availW, snap.ActivePoints.Count, scale);
        var cardW = twoCol ? MathF.Floor((availW - gap) * 0.5f) : -1f;

        if (twoCol)
        {
            for (int i = 0; i < snap.ActivePoints.Count; i += 2)
            {
                DrawRiftPointCard(snap.ActivePoints[i], now, cardW, scale);
                if (i + 1 < snap.ActivePoints.Count)
                {
                    ImGui.SameLine(0, gap);
                    DrawRiftPointCard(snap.ActivePoints[i + 1], now, cardW, scale);
                }
                ImGui.Spacing();
            }
        }
        else
        {
            for (int i = 0; i < snap.ActivePoints.Count; i++)
            {
                DrawRiftPointCard(snap.ActivePoints[i], now, -1f, scale);
                ImGui.Spacing();
            }
        }
    }

    private void DrawRiftPointCard(RiftBucketActivePoint pt, DateTimeOffset now, float width, float scale)
    {
        var hasForced = pt.Stops.Any(s => s.Stage == RiftBucketStage.Forced);
        var multiWorld = pt.Stops.Count >= 2;
        var topAccent = hasForced
            ? new Vector4(0.86f, 0.28f, 0.28f, 0.96f)
            : new Vector4(0.12f, 0.68f, 0.40f, 0.96f);
        var pad2 = ImGui.GetStyle().FramePadding.X * 2f;

        ImGui.PushID($"RiftMapPt_{pt.Id}");
        if (BeginAutoHeightCard("##RiftPtCard", scale, bgColor: multiWorld ? PointHeaderTint(true) with { W = CardBgColor.W } : null,
                borderColor: hasForced ? new Vector4(0.86f, 0.34f, 0.32f, 0.68f) : CardBorderColor,
                topAccent: topAccent, width: width))
        {
            var rightBtnsW = ImGui.CalcTextSize("复制").X + pad2 + 2f * scale;
            var leftMaxW = ImGui.GetContentRegionAvail().X - rightBtnsW - 8f * scale;
            if (DrawPointHeaderLeft("##RiftHdr", pt.Id, pt.X, pt.Y, pt.Stops.Count, leftMaxW, topAccent, scale))
            {
                status = ssMinion.SetMapFlag(NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, new Vector2(pt.X, pt.Y))
                    ? $"已弹出地图并标记：天外天垓 #{pt.Id} ({pt.X:0.00}, {pt.Y:0.00})"
                    : "地图标点失败，请稍后重试。";
            }

            RightAlignSameLine(rightBtnsW, 6f * scale);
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

                var rowAvail = ImGui.GetContentRegionAvail().X;
                var rowH = MathF.Max(24f * scale, ImGui.GetFrameHeight() + 2f * scale);
                var stripeCol = ProgressColor(stop.Percent, stop.Stage == RiftBucketStage.Forced);
                var label = FormatWorldLine(stop.WorldName, stop.Instance);
                var wid = TryResolveWorldId(stop.WorldName);
                var alreadyInS = IsSpotInSRank(wid, NarrowRiftBucketClient.MobId, stop.Instance, NarrowRiftBucketClient.TerritoryId);
                var pillW = MathF.Max(66f * scale, ImGui.CalcTextSize(stop.Tag).X + 12f * scale);
                var goW = ImGui.CalcTextSize("前往").X + pad2;
                var ptW = ImGui.CalcTextSize("点位").X + pad2;
                var addSW = MathF.Max(ImGui.CalcTextSize("+S车").X, ImGui.CalcTextSize("已入S").X) + pad2;
                var rightGroupW = pillW + goW + ptW + addSW + 14f * scale;

                if (DrawLinearRowBackdrop("##RiftRowHit", si, MathF.Max(60f * scale, rowAvail - rightGroupW - 6f * scale),
                        rowH, stripeCol, scale, warnHighlight: stop.GreenCount >= 2, clickable: true,
                        tooltip: $"{stop.DataCenter} · {label} — 天外天垓 #{stop.PointId} ({stop.X:0.00}, {stop.Y:0.00})\n{stop.Tag} · {stop.Detail}\n点击弹出游戏地图并插红旗"))
                {
                    status = ssMinion.SetMapFlag(NarrowRiftBucketClient.TerritoryId, NarrowRiftBucketClient.MapId, new Vector2(stop.X, stop.Y))
                        ? $"已弹出地图并标记狭缝：{label} 天外天垓 ({stop.X:0.00}, {stop.Y:0.00})"
                        : "地图标点失败，请稍后重试。";
                }

                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6f * scale);
                ImGui.AlignTextToFramePadding();
                DrawBadge(AfkSpotClient.DcShortBadge(stop.DataCenter), DcBadgeColor(stop.DataCenter), Vector4.One, scale);
                ImGui.SameLine(0, 6f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(label);
                if (stop.GreenCount >= 2)
                {
                    ImGui.SameLine(0, 4f * scale);
                    ImGui.TextColored(IsLightTheme ? new Vector4(0.68f, 0.32f, 0.04f, 1f) : TrainTheme.Warning,
                        $"[{stop.GreenCount}点]");
                }

                RightAlignSameLine(rightGroupW, 4f * scale);
                DrawProgressPill(stop.Tag, stop.Percent / 100f, stripeCol, pillW, scale);
                if (ImGui.IsItemHovered()) DrawRiftStopTooltip(stop, now);

                ImGui.SameLine(0, 4f * scale);
                if (ImGui.SmallButton("前往"))
                    GoToRiftStop(stop);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"跨服/传送至 {label} · 天外天垓最近水晶并自动飞抵 ({stop.X:0.00}, {stop.Y:0.00}) 落地");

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
            if (BeginAutoHeightCard("##RiftUnmappedCard", scale, topAccent: new Vector4(0.16f, 0.62f, 0.40f, 0.92f)))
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
            if (BeginAutoHeightCard("##RiftCoolingCard", scale, borderColor: CoolingAccentColor with { W = 0.55f }, topAccent: CoolingAccentColor))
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
            var col = ProgressColor(w.Percent, w.Stage == RiftBucketStage.Forced);
            ImGui.PushID($"RiftUnmap_{i}");
            DrawLinearRowBackdrop("##RU", i, ImGui.GetContentRegionAvail().X, MathF.Max(22f * scale, ImGui.GetFrameHeight()), col, scale);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6f * scale);
            DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{FormatWorldLine(w.WorldName, w.Instance)}（暂缺排点）");

            var pillW = MathF.Max(78f * scale, ImGui.CalcTextSize(w.Tag).X + 12f * scale);
            RightAlignSameLine(pillW, 6f * scale);
            DrawProgressPill(w.Tag, w.Percent / 100f, col, pillW, scale);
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
            DrawLinearRowBackdrop("##RC", i, ImGui.GetContentRegionAvail().X, MathF.Max(22f * scale, ImGui.GetFrameHeight()), CoolingAccentColor, scale);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6f * scale);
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
        var w = ImGui.CalcTextSize("前往").X + pad +
                ImGui.CalcTextSize("点位").X + pad +
                MathF.Max(ImGui.CalcTextSize("+S车").X, ImGui.CalcTextSize("已入S").X) + pad +
                14f * scale;
        return MathF.Ceiling(w);
    }
}
