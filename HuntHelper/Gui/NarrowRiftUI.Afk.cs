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
    private enum AfkSortMode { ProgressDesc, ProgressAsc, WorldAsc, WorldDesc, Custom }

    private sealed record AfkRouteRow(
        string RowKey,
        string HuntKey,
        uint MobId,
        string HuntNameCn,
        uint TerritoryId,
        uint MapId,
        string ZoneCn,
        string DataCenter,
        string WorldName,
        int PointId,
        float X,
        float Y,
        int SortScore,
        int Percent,
        float Fraction,
        string Tag,
        string SubText,
        bool IsForced,
        bool IsSoon,
        bool IsCooling,
        int GreenCount,
        int[] GreenPointIds,
        KirlirgerWorldStatus? KirlSource = null,
        bool IsPointPending = false);

    private sealed record AfkCardSpec(
        string HuntKey,
        string Expansion,
        string ShortTitle,
        string FullTitle,
        int ForcedCount,
        int OpenCount,
        int SoonCount,
        int CoolingCount,
        int PointCount,
        bool Loaded);

    private string _afkDcFilter;
    private bool _afkIncludeSoon;
    private string _afkSelectedHuntKey = "Ihnuxokiy";
    private bool _afkPointViewMode;
    private bool _afkCoolingExpanded = true;
    private bool _afkResetScroll;
    private bool _afkAutoPickedZone;
    private AfkSortMode _afkSortMode = AfkSortMode.ProgressDesc;

    private AfkSpotSnapshot? _afkSnapshot;
    private AfkSpotSnapshot? _afkPendingSnapshot;
    private long _afkReqGen;
    private string _afkReqHuntKey = "";
    private readonly HashSet<string> _afkPointsFetchedKeys = new(StringComparer.Ordinal);
    private Task<AfkSpotSnapshot>? _afkTask;
    private Task<(bool Ok, bool IsKirl, string HuntKey, string Message)>? _afkSingleTask;
    private CancellationTokenSource? _afkCts;
    private string _afkError = "";
    private string _afkActionStatus = "";

    private readonly HuntRowDragGesture<AfkRouteRow> _afkRowDrag = new();
    private readonly Dictionary<string, List<string>> _afkCustomOrders = new(StringComparer.Ordinal);
    private readonly HashSet<string> _afkHiddenKeys = new(StringComparer.Ordinal);
    private readonly List<AfkRouteRow> _afkVisibleRows = new();
    private bool _afkVisibleDirty = true;
    private string _afkVisibleHuntKey = "";
    private long _afkVisibleMinuteBucket = long.MinValue;
    private AfkSpotSnapshot? _afkVisibleAfkSnap;
    private KirlirgerSnapshot? _afkVisibleKirlSnap;
    private string? _afkSelectedKey;

    private static readonly TimeSpan AfkAutoRefreshInterval = BucketFeedCache.DefaultTtl;

    private void EnsureAfkFresh()
    {
        if (_afkTask != null) return;
        var activeHunt = !_afkAutoPickedZone && _afkSelectedHuntKey != KirlirgerHuntKey
            ? NestDirectSpotService.AutoBestHuntKey
            : (_afkSelectedHuntKey == KirlirgerHuntKey ? "Ihnuxokiy" : _afkSelectedHuntKey);
        if (_afkSnapshot == null)
            RequestAfkFetch(forceRefresh: false, activeHuntKey: activeHunt, cacheOnly: true);
    }

    private void RequestAfkFetch(bool forceRefresh = false, string? activeHuntKey = null, bool cacheOnly = false)
    {
        CancelAfkRequest();
        _afkCts = new CancellationTokenSource();
        _afkError = "";
        var token = _afkCts.Token;
        var dc = _afkDcFilter;
        var soon = _afkIncludeSoon;
        var targetHunt = activeHuntKey ?? (_afkSelectedHuntKey == KirlirgerHuntKey ? "Ihnuxokiy" : _afkSelectedHuntKey);
        if (forceRefresh)
            _afkPointsFetchedKeys.Clear();
        _afkReqHuntKey = targetHunt;
        var gen = Interlocked.Increment(ref _afkReqGen);
        PrepareLocalSonarSnapshot?.Invoke();
        _afkTask = Task.Run(() => cacheOnly
            ? afkClient.FetchCachedOnlyAsync(dc, soon, targetHunt, token)
            : afkClient.FetchProgressiveAsync(dc, soon, forceRefresh, targetHunt, snap =>
            {
                if (Volatile.Read(ref _afkReqGen) == gen && !token.IsCancellationRequested)
                    Interlocked.Exchange(ref _afkPendingSnapshot, snap);
            }, token), token);
    }

    private void CancelAfkRequest()
    {
        Interlocked.Increment(ref _afkReqGen);
        Interlocked.Exchange(ref _afkPendingSnapshot, null);
        if (_afkCts == null) return;
        try { _afkCts.Cancel(); } catch { }
        _afkCts.Dispose();
        _afkCts = null;
        _afkTask = null;
    }

    private void PollAfkTask()
    {
        if (_afkSingleTask is { IsCompleted: true } singleTask)
        {
            _afkSingleTask = null;
            try
            {
                var (ok, isKirl, hk, msg) = singleTask.GetAwaiter().GetResult();
                _afkActionStatus = msg;
                if (ok)
                {
                    if (isKirl && _kirlTask == null) RequestKirlirgerFetch(forceRefresh: false, cacheOnly: true);
                    else if (!isKirl && _afkTask == null) RequestAfkFetch(forceRefresh: false, activeHuntKey: hk, cacheOnly: true);
                }
            }
            catch (Exception ex) { _afkActionStatus = $"拉取失败：{ex.Message}"; }
        }

        var partial = Interlocked.Exchange(ref _afkPendingSnapshot, null);
        if (partial != null)
            ApplyAfkSnapshot(partial, isFinal: false);

        if (_afkTask is not { IsCompleted: true } task) return;
        _afkTask = null;
        try
        {
            var snap = task.GetAwaiter().GetResult();
            ApplyAfkSnapshot(snap, isFinal: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _afkError = ex.Message;
        }
    }

    private void ApplyAfkSnapshot(AfkSpotSnapshot snap, bool isFinal)
    {
        var prev = _afkSnapshot;
        if (prev != null && prev.DcScope == snap.DcScope && prev.IncludeSoon == snap.IncludeSoon)
        {
            var mergedBlocks = new List<AfkSpotZoneBlock>(snap.Blocks.Count);
            foreach (var b in snap.Blocks)
            {
                if (b.Hunt.HuntKey != _afkReqHuntKey && _afkPointsFetchedKeys.Contains(b.Hunt.HuntKey))
                {
                    var oldBlk = prev.Blocks.FirstOrDefault(x => x.Hunt.HuntKey == b.Hunt.HuntKey);
                    if (oldBlk != null && oldBlk.ActivePoints.Count > b.ActivePoints.Count)
                    {
                        mergedBlocks.Add(oldBlk);
                        continue;
                    }
                }
                mergedBlocks.Add(b);
            }
            snap = snap with { Blocks = mergedBlocks };
        }

        _afkSnapshot = snap;
        _afkError = "";
        if (isFinal && !string.IsNullOrEmpty(_afkReqHuntKey) && _afkReqHuntKey != NestDirectSpotService.AutoBestHuntKey)
            _afkPointsFetchedKeys.Add(_afkReqHuntKey);

        if (!_afkAutoPickedZone && snap.Blocks.Count > 0)
        {
            var bestKey = _afkSelectedHuntKey;
            var bestScore = -1;
            for (int i = 0; i < snap.Blocks.Count; i++)
            {
                var b = snap.Blocks[i];
                var score = b.ForcedWorldCount * 100 + b.OpenWorldCount * 10 + b.SoonWorldCount;
                if (score > bestScore) { bestScore = score; bestKey = b.Hunt.HuntKey; }
            }
            _afkSelectedHuntKey = bestKey;
            _afkAutoPickedZone = true;
            // When fetched via AutoBestHuntKey, the backend already loaded green points for bestKey (no second request).
            if (isFinal && _afkReqHuntKey == NestDirectSpotService.AutoBestHuntKey && bestKey != KirlirgerHuntKey)
                _afkPointsFetchedKeys.Add(bestKey);
            else if (isFinal && bestKey != KirlirgerHuntKey && !_afkPointsFetchedKeys.Contains(bestKey) && _afkTask == null)
                RequestAfkFetch(forceRefresh: false, activeHuntKey: bestKey, cacheOnly: true);
        }
        foreach (var b in snap.Blocks)
            SyncAfkOrderForHunt(b.Hunt.HuntKey);
    }

    private void SyncAfkOrderForHunt(string huntKey)
    {
        var all = BuildAfkRouteRowsForHunt(huntKey, DateTimeOffset.UtcNow);
        var allKeys = all.Select(r => r.RowKey).ToHashSet(StringComparer.Ordinal);
        _afkHiddenKeys.RemoveWhere(k => k.StartsWith(huntKey + "|", StringComparison.Ordinal) && !allKeys.Contains(k));

        if (!_afkCustomOrders.TryGetValue(huntKey, out var order))
        {
            order = new List<string>();
            _afkCustomOrders[huntKey] = order;
        }

        if (_afkSortMode != AfkSortMode.Custom)
        {
            order.Clear();
            foreach (var r in SortAfkRows(all, _afkSortMode))
                order.Add(r.RowKey);
            _afkVisibleDirty = true;
            return;
        }

        order.RemoveAll(k => !allKeys.Contains(k));
        var seen = order.ToHashSet(StringComparer.Ordinal);
        foreach (var r in SortAfkRows(all, AfkSortMode.ProgressDesc))
        {
            if (seen.Add(r.RowKey))
                order.Add(r.RowKey);
        }
        _afkVisibleDirty = true;
    }

    private static List<AfkRouteRow> SortAfkRows(List<AfkRouteRow> source, AfkSortMode mode)
    {
        var list = source.ToList();
        list.Sort((a, b) =>
        {
            int c = mode switch
            {
                AfkSortMode.ProgressAsc => a.SortScore.CompareTo(b.SortScore),
                AfkSortMode.WorldAsc => CnWorldCatalog.CompareBearWorldOrder(a.WorldName, b.WorldName),
                AfkSortMode.WorldDesc => CnWorldCatalog.CompareBearWorldOrder(b.WorldName, a.WorldName),
                _ => b.SortScore.CompareTo(a.SortScore),
            };
            if (c != 0) return c;
            if (mode is AfkSortMode.WorldAsc or AfkSortMode.WorldDesc)
            {
                c = b.SortScore.CompareTo(a.SortScore);
                if (c != 0) return c;
            }
            c = CnWorldCatalog.CompareBearWorldOrder(a.WorldName, b.WorldName);
            if (c != 0) return c;
            return a.PointId.CompareTo(b.PointId);
        });
        return list;
    }

    private AfkSpotZoneBlock? FindAfkBlock(string huntKey)
    {
        if (_afkSnapshot == null) return null;
        for (int i = 0; i < _afkSnapshot.Blocks.Count; i++)
        {
            if (_afkSnapshot.Blocks[i].Hunt.HuntKey == huntKey)
                return _afkSnapshot.Blocks[i];
        }
        return null;
    }

    private List<AfkRouteRow> BuildAfkRouteRowsForHunt(string huntKey, DateTimeOffset now)
    {
        var rows = new List<AfkRouteRow>();
        var seenWorlds = new HashSet<string>(StringComparer.Ordinal);

        if (huntKey == KirlirgerHuntKey)
        {
            if (_kirlSnapshot == null) return rows;
            foreach (var pt in _kirlSnapshot.ActivePoints)
            {
                foreach (var w in pt.Worlds)
                {
                    if (!seenWorlds.Add($"{w.DataCenter}|{w.WorldName}")) continue;
                    var isForced = w.Stage == KirlirgerWorldStage.Forced;
                    var isCooling = w.Stage == KirlirgerWorldStage.Cooling;
                    var score = isForced ? 100000 + w.WindowPercent : isCooling ? -10000 + w.WindowPercent : w.WindowPercent;
                    var frac = isCooling ? 0.12f : w.WindowPercent / 100f;
                    var tag = FormatKirlStageShort(w, now);
                    var sub = isForced
                        ? (w.ForceAt is { } fa ? $"已超强制 {KirlirgerClient.FormatCompactDuration(now - fa)}" : "已强制")
                        : $"当前 {w.CurrentPercent}% → 薄雾窗口 {w.WindowPercent}%";
                    rows.Add(new AfkRouteRow(
                        $"{huntKey}|{w.DataCenter}|{w.WorldName}",
                        huntKey,
                        KirlirgerClient.MobId,
                        KirlirgerClient.HuntNameCn,
                        KirlirgerClient.TerritoryId,
                        KirlirgerClient.MapId,
                        KirlirgerClient.ZoneNameCn,
                        w.DataCenter,
                        w.WorldName,
                        pt.Id,
                        pt.X,
                        pt.Y,
                        score,
                        isForced ? Math.Max(100, w.WindowPercent) : w.WindowPercent,
                        frac,
                        tag,
                        sub,
                        isForced,
                        IsSoon: false,
                        IsCooling: isCooling,
                        w.GreenPoints.Count,
                        w.GreenPoints.Select(g => g.Id).ToArray(),
                        w));
                }
            }
            foreach (var w in _kirlSnapshot.PendingPointList)
            {
                if (!seenWorlds.Add($"{w.DataCenter}|{w.WorldName}")) continue;
                var isForced = w.Stage == KirlirgerWorldStage.Forced;
                var isCooling = w.Stage == KirlirgerWorldStage.Cooling;
                var score = isForced ? 100000 + w.WindowPercent : isCooling ? -10000 + w.WindowPercent : w.WindowPercent;
                var frac = isCooling ? 0.12f : w.WindowPercent / 100f;
                rows.Add(new AfkRouteRow(
                    $"{huntKey}|{w.DataCenter}|{w.WorldName}|pending",
                    huntKey, KirlirgerClient.MobId, KirlirgerClient.HuntNameCn,
                    KirlirgerClient.TerritoryId, KirlirgerClient.MapId, KirlirgerClient.ZoneNameCn,
                    w.DataCenter, w.WorldName, 0, 0f, 0f, score,
                    isForced ? Math.Max(100, w.WindowPercent) : w.WindowPercent, frac,
                    FormatKirlStageShort(w, now), "后台温和排点中…",
                    isForced, false, isCooling, 0, [], w, IsPointPending: true));
            }
            return rows;
        }

        var block = FindAfkBlock(huntKey);
        if (block == null) return rows;
        foreach (var pt in block.ActivePoints)
        {
            foreach (var w in pt.Worlds)
            {
                if (!seenWorlds.Add($"{w.DataCenter}|{w.WorldName}")) continue;
                var isForced = w.Stage == AfkSpotStage.Forced;
                var isSoon = w.Stage == AfkSpotStage.Soon;
                var score = isForced ? 100000 + w.Percent : isSoon ? -10000 - (int)Math.Clamp(w.RemainingToOpenSec, 0, 999999) : w.Percent;
                rows.Add(new AfkRouteRow(
                    $"{huntKey}|{w.DataCenter}|{w.WorldName}",
                    huntKey,
                    block.Hunt.MobId,
                    block.Hunt.NameCn,
                    block.Hunt.TerritoryId,
                    block.Hunt.MapId,
                    block.Hunt.ZoneCn,
                    w.DataCenter,
                    w.WorldName,
                    pt.Id,
                    pt.X,
                    pt.Y,
                    score,
                    isForced ? Math.Max(100, w.Percent) : w.Percent,
                    isSoon ? 0.15f : w.Percent / 100f,
                    w.Tag,
                    w.SubText,
                    isForced,
                    isSoon,
                    IsCooling: false,
                    w.GreenCount,
                    w.GreenPointIds));
            }
        }
        foreach (var w in block.PendingPointList)
        {
            if (!seenWorlds.Add($"{w.DataCenter}|{w.WorldName}")) continue;
            var isForced = w.Stage == AfkSpotStage.Forced;
            var isSoon = w.Stage == AfkSpotStage.Soon;
            var score = isForced ? 100000 + w.Percent : isSoon ? -10000 - (int)Math.Clamp(w.RemainingToOpenSec, 0, 999999) : w.Percent;
            rows.Add(new AfkRouteRow(
                $"{huntKey}|{w.DataCenter}|{w.WorldName}|pending",
                huntKey, block.Hunt.MobId, block.Hunt.NameCn,
                block.Hunt.TerritoryId, block.Hunt.MapId, block.Hunt.ZoneCn,
                w.DataCenter, w.WorldName, 0, 0f, 0f, score,
                isForced ? Math.Max(100, w.Percent) : w.Percent,
                isSoon ? 0.15f : w.Percent / 100f,
                w.Tag, w.SubText, isForced, isSoon, false, 0, [], null, IsPointPending: true));
        }
        return rows;
    }

    private void RefreshVisibleAfkRows(string huntKey, DateTimeOffset now)
    {
        var bucket = now.ToUnixTimeSeconds() / 15;
        if (!_afkVisibleDirty &&
            string.Equals(_afkVisibleHuntKey, huntKey, StringComparison.Ordinal) &&
            _afkVisibleMinuteBucket == bucket &&
            ReferenceEquals(_afkVisibleAfkSnap, _afkSnapshot) &&
            ReferenceEquals(_afkVisibleKirlSnap, _kirlSnapshot))
            return;
        _afkVisibleDirty = false;
        _afkVisibleHuntKey = huntKey;
        _afkVisibleMinuteBucket = bucket;
        _afkVisibleAfkSnap = _afkSnapshot;
        _afkVisibleKirlSnap = _kirlSnapshot;

        _afkVisibleRows.Clear();
        var all = BuildAfkRouteRowsForHunt(huntKey, now);
        if (all.Count == 0) return;

        var byKey = all.ToDictionary(r => r.RowKey, StringComparer.Ordinal);
        if (!_afkCustomOrders.TryGetValue(huntKey, out var order))
        {
            order = new List<string>();
            _afkCustomOrders[huntKey] = order;
        }
        if (_afkSortMode != AfkSortMode.Custom)
        {
            order.Clear();
            foreach (var r in SortAfkRows(all, _afkSortMode))
                order.Add(r.RowKey);
        }

        foreach (var key in order)
        {
            if (_afkHiddenKeys.Contains(key)) continue;
            if (byKey.TryGetValue(key, out var row))
                _afkVisibleRows.Add(row);
        }

        var seen = _afkVisibleRows.Select(r => r.RowKey).ToHashSet(StringComparer.Ordinal);
        foreach (var row in all)
        {
            if (_afkHiddenKeys.Contains(row.RowKey) || !seen.Add(row.RowKey)) continue;
            _afkVisibleRows.Add(row);
            order.Add(row.RowKey);
        }
    }

    private List<AfkCardSpec> BuildAfkCardSpecs()
    {
        var specs = new List<AfkCardSpec>(4);
        var afkLoaded = _afkSnapshot != null;
        var kirlLoaded = _kirlSnapshot != null;

        // 7.0 湿地 · 伊努索奇
        AddHuntSpec("Ihnuxokiy", "7.0", "湿地 · 伊努索奇", "克扎玛乌卡湿地 · 伊努索奇");
        // 7.0 奥山 · 奇里格（已合并进挂机点位）
        specs.Add(new AfkCardSpec(
            KirlirgerHuntKey,
            "7.0",
            "奥山 · 奇里格",
            $"{KirlirgerClient.ZoneNameCn} · {KirlirgerClient.HuntNameCn}",
            _kirlSnapshot?.TotalForced ?? 0,
            _kirlSnapshot?.TotalOpenOrForced ?? 0,
            0,
            _kirlSnapshot?.CoolingList.Count ?? 0,
            _kirlSnapshot?.ActivePoints.Count ?? 0,
            kirlLoaded));
        // 6.0 迷津 · 布弗鲁
        AddHuntSpec("Burfurlur the Canny", "6.0", "迷津 · 布弗鲁", "迷津 · 布弗鲁");
        // 5.0 伊尔美格 · 阿格拉俄珀
        AddHuntSpec("Aglaope", "5.0", "伊尔美格 · 阿格拉", "伊尔美格 · 阿格拉俄珀");

        return specs;

        void AddHuntSpec(string huntKey, string exp, string shortTitle, string fullTitle)
        {
            var b = FindAfkBlock(huntKey);
            specs.Add(new AfkCardSpec(
                huntKey,
                exp,
                shortTitle,
                fullTitle,
                b?.ForcedWorldCount ?? 0,
                b?.OpenWorldCount ?? 0,
                b?.SoonWorldCount ?? 0,
                b?.CoolingList.Count ?? 0,
                b?.ActivePoints.Count ?? 0,
                afkLoaded));
        }
    }

    private void DrawAfkTab(float scale)
    {
        var now = DateTimeOffset.UtcNow;
        var isKirl = _afkSelectedHuntKey == KirlirgerHuntKey;
        var specs = BuildAfkCardSpecs();

        // ── Row 1: Unified Header (matching Rift tab rhythm) ──
        ImGui.AlignTextToFramePadding();
        DrawBadge("5–7.0", TrainTheme.Color(ImGuiCol.Button), Vector4.One, scale);
        ImGui.SameLine(0, 6f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("挂机点位");

        int totForced = 0, totOpen = 0, totCooling = 0;
        var anyLoaded = _afkSnapshot != null || _kirlSnapshot != null;
        if (anyLoaded)
        {
            foreach (var sp in specs)
            {
                totForced += sp.ForcedCount;
                totOpen += sp.OpenCount;
                totCooling += sp.CoolingCount;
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
                DrawBadge($"冷却 {totCooling}", CoolingBadgeBgColor, Vector4.One, scale);
            }
        }

        // Right controls: [车序列表] [按点位] + 含3h内 + DC combo + Refresh + stamp
        var loading = isKirl ? _kirlTask != null : _afkTask != null;
        var cooldown = loading ? 0 : (isKirl ? kirlirgerClient.GetRefreshCooldownSeconds() : afkClient.GetRefreshCooldownSeconds());
        var pad2 = ImGui.GetStyle().FramePadding.X * 2f;
        var listLbl = "车序列表";
        var pointLbl = "按点位";
        var listBtnW = ImGui.CalcTextSize(listLbl).X + pad2 + 4f * scale;
        var pointBtnW = ImGui.CalcTextSize(pointLbl).X + pad2 + 4f * scale;
        var soonLbl = "含3h内";
        var soonW = !isKirl ? (ImGui.GetFrameHeight() + ImGui.CalcTextSize(soonLbl).X + 10f * scale) : 0f;
        var dcComboW = 84f * scale;
        var refLbl = loading ? "拉取中…" : cooldown > 0 ? $"刷新 ({FormatCooldownShort(cooldown)})" : "刷新";
        var refBtnW = ImGui.CalcTextSize(refLbl).X + pad2 + 4f * scale;
        var activeStamp = isKirl ? _kirlSnapshot?.FetchedAt : _afkSnapshot?.FetchedAt;
        var stamp = activeStamp.HasValue ? $"{activeStamp.Value.ToLocalTime():HH:mm}" : "";
        var stampW = stamp.Length > 0 ? ImGui.CalcTextSize(stamp).X + 6f * scale : 0f;
        var controlsW = listBtnW + pointBtnW + soonW + dcComboW + refBtnW + stampW + 24f * scale;
        if (!TryRightAlignSameLine(controlsW, 8f * scale))
            ImGui.Spacing();

        if (new TrainTheme(!_afkPointViewMode ? TrainButtonTone.Accent : TrainButtonTone.Neutral).Button(listLbl, new Vector2(listBtnW, 0)))
            _afkPointViewMode = false;
        ImGui.SameLine(0, 4f * scale);
        if (new TrainTheme(_afkPointViewMode ? TrainButtonTone.Accent : TrainButtonTone.Neutral).Button(pointLbl, new Vector2(pointBtnW, 0)))
            _afkPointViewMode = true;
        ImGui.SameLine(0, 6f * scale);

        if (!isKirl)
        {
            var includeSoon = _afkIncludeSoon;
            if (ImGui.Checkbox(soonLbl, ref includeSoon))
            {
                _afkIncludeSoon = includeSoon;
                config.AfkSpotIncludeSoon = includeSoon;
                config.Save();
                _afkPointsFetchedKeys.Clear();
                RequestAfkFetch(forceRefresh: false, activeHuntKey: _afkSelectedHuntKey, cacheOnly: true);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("勾选后，3 小时内即将进闸且已排点的服也加入列表");
            ImGui.SameLine(0, 6f * scale);
        }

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
        {
            if (isKirl) RequestKirlirgerFetch(forceRefresh: true);
            else RequestAfkFetch(forceRefresh: true, activeHuntKey: _afkSelectedHuntKey);
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            var src = isKirl ? _kirlSnapshot?.SourceSummary : _afkSnapshot?.SourceSummary;
            ImGui.SetTooltip(cooldown > 0
                ? $"刚刚已同步，{FormatCooldownLong(cooldown)}后可再次手动刷新（不点不抓；25 分钟缓存、单点锁定 2 小时缓存）"
                : $"手动点击才抓取（先熊站、失败再雀巢；计时共用 1 次请求，排点只查当前页当前大区；25 分钟缓存、单点 2 小时缓存）{(!string.IsNullOrEmpty(src) ? $"\n本次来源：{src}" : "")}");
        }

        if (stamp.Length > 0)
        {
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(stamp);
        }

        ImGui.Spacing();

        // ── Row 2: 4 Zone selector cards (湿地 / 奥山 / 迷津 / 伊尔美格) ──
        DrawAfkZoneCards(specs, scale);

        if (isKirl)
        {
            ImGui.Spacing();
            var windows = _kirlSnapshot?.NextWindows ?? KirlirgerClient.ScanFogWindows(now, 5);
            DrawKirlirgerWeatherBanner(windows, now, scale);
        }

        var activeErr = isKirl ? _kirlError : _afkError;
        var activeWarn = isKirl ? _kirlSnapshot?.WarningNote : _afkSnapshot?.WarningNote;
        if (activeErr.Length > 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(TrainTheme.Danger, $"拉取失败：{activeErr}");
        }
        else if (!string.IsNullOrEmpty(activeWarn))
        {
            ImGui.TextColored(TrainTheme.Warning, activeWarn);
        }

        ImGui.Spacing();

        // ── Row 3: Unified Rift-style route table OR point-grouped cards ──
        var statusReserve = _afkActionStatus.Length > 0 ? 22f * scale : 0f;
        var bodyHeight = MathF.Max(200f * scale, ImGui.GetContentRegionAvail().Y - statusReserve);

        var selectedLoaded = isKirl ? _kirlSnapshot != null : _afkSnapshot != null;
        if (!selectedLoaded)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
            ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
            if (ImGui.BeginChild("##AfkLoadingBox", new Vector2(-1, bodyHeight), true))
            {
                var msg = loading
                    ? (isKirl ? "正在拉取奥山奇里格计时列表（25 分钟缓存 · 抓到死亡才清除）…" : "正在拉取国服挂机 S 怪计时列表（25 分钟缓存 · 抓到死亡才清除）…")
                    : "点击右上角「刷新」加载点位";
                var avail = ImGui.GetContentRegionAvail();
                ImGui.SetCursorPos(new Vector2(MathF.Max(12f, (avail.X - ImGui.CalcTextSize(msg).X) * 0.5f), avail.Y * 0.44f));
                ImGui.TextUnformatted(msg);
            }
            ImGui.EndChild();
            ImGui.PopStyleColor(2);
        }
        else if (_afkPointViewMode)
        {
            DrawAfkPointCardsWorkspace(_afkSelectedHuntKey, now, bodyHeight, scale);
        }
        else
        {
            DrawAfkRouteSection(_afkSelectedHuntKey, now, bodyHeight, scale);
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
        _kirlDcFilter = dc;
        config.AfkSpotDcFilter = dc;
        config.KirlirgerDcFilter = dc;
        config.PointCenterDcInitialized = true;
        config.Save();
        _afkAutoPickedZone = false;
        _afkSelectedKey = null;
        _afkResetScroll = true;
        _afkPointsFetchedKeys.Clear();
        if (_afkSelectedHuntKey == KirlirgerHuntKey)
        {
            _afkSnapshot = null;
            RequestKirlirgerFetch(forceRefresh: false, cacheOnly: true);
        }
        else
        {
            _kirlSnapshot = null;
            RequestAfkFetch(forceRefresh: false, activeHuntKey: _afkSelectedHuntKey, cacheOnly: true);
        }
    }

    private void DrawAfkZoneCards(IReadOnlyList<AfkCardSpec> specs, float scale)
    {
        var gap = 6f * scale;
        var totalW = ImGui.GetContentRegionAvail().X;
        var cardW = MathF.Floor((totalW - gap * (specs.Count - 1)) / specs.Count);
        var cardH = 54f * scale;

        for (int i = 0; i < specs.Count; i++)
        {
            if (i > 0) ImGui.SameLine(0, gap);
            var sp = specs[i];
            var selected = _afkSelectedHuntKey == sp.HuntKey;

            var pos = ImGui.GetCursorScreenPos();
            var max = pos + new Vector2(cardW, cardH);
            var draw = ImGui.GetWindowDrawList();

            var bg = selected
                ? (IsLightTheme ? new Vector4(0.98f, 0.96f, 0.89f, 0.98f) : Vector4.Lerp(CardBgColor, TrainTheme.Color(ImGuiCol.Button), 0.24f))
                : CardBgColor;
            var border = selected
                ? (IsLightTheme ? new Vector4(0.78f, 0.56f, 0.14f, 0.95f) : TrainTheme.Color(ImGuiCol.ButtonHovered))
                : CardBorderColor;
            var accentBar = sp.ForcedCount > 0
                ? new Vector4(0.86f, 0.28f, 0.28f, 0.96f)
                : sp.OpenCount > 0
                    ? new Vector4(0.14f, 0.66f, 0.40f, 0.96f)
                    : CoolingAccentColor;

            draw.AddRectFilled(pos, max, ImGui.GetColorU32(bg), 6f * scale);
            draw.AddRectFilled(new Vector2(pos.X + 1f, pos.Y), new Vector2(max.X - 1f, pos.Y + 2.5f * scale),
                ImGui.GetColorU32(accentBar), 2f * scale, ImDrawFlags.RoundCornersTop);
            draw.AddRect(pos, max, ImGui.GetColorU32(border), 6f * scale, ImDrawFlags.None, selected ? 1.6f : 1f);

            ImGui.PushID($"AfkZoneCard_{sp.HuntKey}");
            if (ImGui.InvisibleButton("##card", new Vector2(cardW, cardH)))
            {
                _afkSelectedHuntKey = sp.HuntKey;
                _afkSelectedKey = null;
                _afkResetScroll = true;
                _afkRowDrag.Cancel();
                if (sp.HuntKey == KirlirgerHuntKey)
                {
                    EnsureKirlirgerFresh();
                }
                else if (!_afkPointsFetchedKeys.Contains(sp.HuntKey) && (_afkTask == null || _afkReqHuntKey != sp.HuntKey))
                {
                    RequestAfkFetch(forceRefresh: false, activeHuntKey: sp.HuntKey, cacheOnly: true);
                }
            }
            if (ImGui.IsItemHovered())
            {
                draw.AddRectFilled(pos, max, ImGui.GetColorU32(new Vector4(1, 1, 1, IsLightTheme ? 0.12f : 0.06f)), 6f * scale);
                ImGui.SetTooltip($"{sp.Expansion} · {sp.FullTitle}\n强制 {sp.ForcedCount} · 进闸 {sp.OpenCount} · 冷却 {sp.CoolingCount}");
            }
            ImGui.PopID();

            var pad = new Vector2(8f, 6f) * scale;
            var cur = pos + pad;
            var accentText = IsLightTheme ? new Vector4(0.20f, 0.16f, 0.12f, 1f) : TrainTheme.Color(ImGuiCol.Text);
            var subText = TrainTheme.Color(ImGuiCol.TextDisabled);

            var expSize = ImGui.CalcTextSize(sp.Expansion);
            var expPad = new Vector2(4f, 1f) * scale;
            var expBg = selected ? TrainTheme.Color(ImGuiCol.Button) : new Vector4(0.32f, 0.36f, 0.44f, 0.78f);
            draw.AddRectFilled(cur, cur + expSize + expPad * 2f, ImGui.GetColorU32(expBg), 3f * scale);
            draw.AddText(cur + expPad, ImGui.GetColorU32(Vector4.One), sp.Expansion);

            var titleX = cur.X + expSize.X + expPad.X * 2f + 5f * scale;
            draw.AddText(new Vector2(titleX, cur.Y + expPad.Y), ImGui.GetColorU32(accentText), sp.ShortTitle);

            var y2 = pos.Y + cardH - ImGui.GetTextLineHeight() - 7f * scale;
            var x2 = pos.X + pad.X;
            if (!sp.Loaded)
            {
                draw.AddText(new Vector2(x2, y2), ImGui.GetColorU32(subText), "同步中…");
            }
            else
            {
                if (sp.ForcedCount > 0)
                    x2 = DrawInlineMiniTag(draw, new Vector2(x2, y2), $"强{sp.ForcedCount}", new Vector4(0.84f, 0.28f, 0.28f, 0.90f), scale);
                if (sp.OpenCount > 0)
                    x2 = DrawInlineMiniTag(draw, new Vector2(x2, y2), $"闸{sp.OpenCount}", new Vector4(0.18f, 0.62f, 0.40f, 0.90f), scale);
                if (sp.SoonCount > 0 && x2 + 40f * scale < max.X)
                    x2 = DrawInlineMiniTag(draw, new Vector2(x2, y2), $"近{sp.SoonCount}", new Vector4(0.24f, 0.50f, 0.78f, 0.88f), scale);
                if (sp.CoolingCount > 0 && x2 + 40f * scale < max.X)
                    x2 = DrawInlineMiniTag(draw, new Vector2(x2, y2), $"冷{sp.CoolingCount}", CoolingBadgeBgColor, scale);
            }
        }
    }

    private static float DrawInlineMiniTag(ImDrawListPtr draw, Vector2 pos, string text, Vector4 bg, float scale)
    {
        var pad = new Vector2(4.5f, 1f) * scale;
        var sz = ImGui.CalcTextSize(text);
        var box = sz + pad * 2f;
        draw.AddRectFilled(pos, pos + box, ImGui.GetColorU32(bg), 3f * scale);
        draw.AddText(pos + pad, ImGui.GetColorU32(Vector4.One), text);
        return pos.X + box.X + 3.5f * scale;
    }

    // ── View 1 (Default): Rift-identical route table sorted by progress or server ──
    private void DrawAfkRouteSection(string huntKey, DateTimeOffset now, float sectionHeight, float scale)
    {
        RefreshVisibleAfkRows(huntKey, now);
        _afkRowDrag.Begin(huntKey, _afkVisibleRows);

        var isKirl = huntKey == KirlirgerHuntKey;
        var hasCooling = isKirl
            ? (_kirlSnapshot != null && (_kirlSnapshot.CoolingList.Count > 0 || _kirlSnapshot.UnmappedOpenList.Count > 0))
            : (FindAfkBlock(huntKey) is { } blk && (blk.CoolingList.Count > 0 || blk.UnmappedOpenList.Count > 0));
        var coolingReserve = hasCooling
            ? (_afkCoolingExpanded ? MathF.Min(120f * scale, sectionHeight * 0.34f) : 28f * scale)
            : 0f;
        var mainBudget = MathF.Max(110f * scale, sectionHeight - coolingReserve - (hasCooling ? 6f * scale : 0f));

        var pendingCount = isKirl ? (_kirlSnapshot?.PendingPointList.Count ?? 0) : (FindAfkBlock(huntKey)?.PendingPointList.Count ?? 0);
        var headerSuffix = pendingCount > 0
            ? $"后台正在温和补齐 {pendingCount} 服排点…"
            : (_afkVisibleRows.Count > 0 ? "长按行拖动 · 点「服务器」按熊站排 · 点「触发进度」按概率排" : "");
        TrainTheme.DrawSectionHeader($"可蹲车序 ({_afkVisibleRows.Count})", scale, headerSuffix);

        var footerBarH = ImGui.GetFrameHeight() + 6f * scale;
        var tableHeight = MathF.Max(76f * scale, mainBudget - ImGui.GetTextLineHeightWithSpacing() - footerBarH);

        if (_afkVisibleRows.Count == 0)
        {
            if (BeginAutoHeightCard("##AfkEmpty", scale, topAccent: CoolingAccentColor))
            {
                ImGui.TextUnformatted("所选范围当前暂无已锁定绿点的候选点位。");
                ImGui.TextDisabled("可查看下方冷却中服务器预计进闸时间，或切换其他大区/地区查看。");
            }
            EndAutoHeightCard();
        }
        else
        {
            var rowHeight = MathF.Max(ImGui.GetFrameHeight() + 4f * scale, 26f * scale);
            var opColW = AfkOpsColumnWidth(scale);
            var progColW = MathF.Max(116f * scale, ImGui.CalcTextSize("触发进度 ↓").X + 26f * scale);
            var coordColW = MathF.Max(104f * scale, ImGui.CalcTextSize("(39.99, 39.99)").X + 12f * scale);

            const ImGuiTableFlags tableFlags = ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg |
                ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.SizingFixedFit;

            if (ImGui.BeginTable("AfkRoute", 4, tableFlags, new Vector2(-1, tableHeight)))
            {
                if (_afkResetScroll)
                {
                    ImGui.SetScrollY(0);
                    _afkResetScroll = false;
                }
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("服务器", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("坐标", ImGuiTableColumnFlags.WidthFixed, coordColW);
                ImGui.TableSetupColumn("触发进度", ImGuiTableColumnFlags.WidthFixed, progColW);
                ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, opColW);

                ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
                ImGui.TableSetColumnIndex(0);
                DrawAfkSortHeader("服务器", isWorldHeader: true);
                ImGui.TableSetColumnIndex(1);
                ImGui.TableHeader("坐标");
                ImGui.TableSetColumnIndex(2);
                DrawAfkSortHeader("触发进度", isWorldHeader: false);
                ImGui.TableSetColumnIndex(3);
                ImGui.TableHeader("操作");

                for (int i = 0; i < _afkVisibleRows.Count; i++)
                {
                    var row = _afkVisibleRows[i];
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowHeight);
                    ImGui.TableSetColumnIndex(0);
                    if (!ImGui.IsRectVisible(new Vector2(1, rowHeight))) continue;

                    ImGui.PushID(row.RowKey);

                    var stripeCol = (row.IsSoon || row.IsCooling)
                        ? CoolingAccentColor
                        : ProgressColor(row.Percent, row.IsForced);
                    var cellPos = ImGui.GetCursorScreenPos();
                    ImGui.GetWindowDrawList().AddRectFilled(
                        new Vector2(cellPos.X - ImGui.GetStyle().CellPadding.X + 1f, cellPos.Y + 3f * scale),
                        new Vector2(cellPos.X - ImGui.GetStyle().CellPadding.X + 4f * scale, cellPos.Y + rowHeight - 3f * scale),
                        ImGui.GetColorU32(stripeCol), 1.5f * scale);

                    DrawBadge(AfkSpotClient.DcShortBadge(row.DataCenter), DcBadgeColor(row.DataCenter), Vector4.One, scale);
                    ImGui.SameLine(0, 5f * scale);
                    ImGui.AlignTextToFramePadding();
                    var isSelected = _afkSelectedKey == row.RowKey;
                    var rowLabel = $"{i + 1}. {row.WorldName}" + (row.GreenCount >= 2 ? $" [{row.GreenCount}点]" : "");
                    if (row.IsPointPending)
                    {
                        ImGui.TextUnformatted(rowLabel);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip($"{row.DataCenter} · {row.WorldName}\n{row.Tag} · {row.SubText}\n正在后台低频补齐绿点…");
                        if (ImGui.BeginPopupContextItem("##AfkPendCtx"))
                        {
                            if (ImGui.MenuItem("仅拉取此服排点")) RequestSingleAfkWorld(row);
                            ImGui.EndPopup();
                        }
                    }
                    else
                    {
                        if (_afkRowDrag.Selectable(row, rowLabel, isSelected))
                        {
                            _afkSelectedKey = row.RowKey;
                            OpenAfkRowMap(row);
                        }
                        if (!_afkRowDrag.Dragging && ImGui.IsItemHovered())
                            DrawAfkRowTooltip(row, stripeCol, now);
                        if (ImGui.BeginPopupContextItem("##AfkRowCtx"))
                        {
                            if (ImGui.MenuItem("弹出地图标点")) OpenAfkRowMap(row);
                            if (ImGui.MenuItem("前往"))
                            {
                                var wid = TryResolveWorldId(row.WorldName);
                                if (wid == 0)
                                    _afkActionStatus = $"未找到服务器「{row.WorldName}」的 ID，请确认当前在国服区。";
                                else if (automation.TryGoToSpotAndLand(wid, row.TerritoryId, row.MapId,
                                    new Vector2(row.X, row.Y), $"{row.WorldName} {row.ZoneCn} #{row.PointId}", out var err))
                                    _afkActionStatus = automation.SpotTravelStatus;
                                else
                                    _afkActionStatus = string.IsNullOrWhiteSpace(err) ? "前往未能发起" : err;
                            }
                            if (ImGui.MenuItem("仅拉取此服排点")) RequestSingleAfkWorld(row);
                            ImGui.Separator();
                            if (ImGui.MenuItem("移出列表"))
                            {
                                _afkHiddenKeys.Add(row.RowKey);
                                _afkVisibleDirty = true;
                                if (_afkSelectedKey == row.RowKey) _afkSelectedKey = null;
                            }
                            ImGui.EndPopup();
                        }
                    }

                    ImGui.TableSetColumnIndex(1);
                    ImGui.AlignTextToFramePadding();
                    if (row.IsPointPending)
                    {
                        ImGui.TextDisabled("排点中…");
                    }
                    else
                    {
                        if (ImGui.Selectable($"({row.X:0.00}, {row.Y:0.00})##ac{i}"))
                        {
                            _afkSelectedKey = row.RowKey;
                            OpenAfkRowMap(row);
                        }
                        if (!_afkRowDrag.Dragging && ImGui.IsItemHovered())
                            DrawAfkRowTooltip(row, stripeCol, now);
                    }

                    ImGui.TableSetColumnIndex(2);
                    DrawProgressPill(row.Tag, row.Fraction, stripeCol, progColW - 6f * scale, scale);
                    if (ImGui.IsItemHovered())
                        DrawAfkRowTooltip(row, stripeCol, now);

                    ImGui.TableSetColumnIndex(3);
                    if (row.IsPointPending)
                    {
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextDisabled("等待排点");
                    }
                    else
                    {
                        DrawAfkRowActionButtons(row, scale);
                    }

                    ImGui.PopID();
                }

                if (_afkRowDrag.FinishDrop(ImGui.GetFontSize() / 16f) is { } drop)
                {
                    if (_afkCustomOrders.TryGetValue(huntKey, out var order))
                    {
                        var fromIdx = order.IndexOf(drop.Source.RowKey);
                        var toIdx = order.IndexOf(drop.Target.RowKey);
                        if (fromIdx >= 0 && toIdx >= 0)
                        {
                            if (drop.After) toIdx++;
                            if (fromIdx < toIdx) toIdx--;
                            if (fromIdx != toIdx && toIdx >= 0 && toIdx < order.Count)
                            {
                                var moving = order[fromIdx];
                                order.RemoveAt(fromIdx);
                                order.Insert(toIdx, moving);
                                _afkSortMode = AfkSortMode.Custom;
                                _afkVisibleDirty = true;
                            }
                        }
                    }
                }
                ImGui.EndTable();
            }

            var hiddenCount = _afkHiddenKeys.Count(k => k.StartsWith(huntKey + "|", StringComparison.Ordinal));
            if (hiddenCount > 0)
            {
                if (ImGui.SmallButton($"恢复已移除 ({hiddenCount})"))
                {
                    _afkHiddenKeys.RemoveWhere(k => k.StartsWith(huntKey + "|", StringComparison.Ordinal));
                    _afkVisibleDirty = true;
                }
                ImGui.SameLine(0, 8f * scale);
            }
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("左键名字/坐标弹地图标点 · 右键行可移出列表");
        }

        if (hasCooling)
        {
            ImGui.Spacing();
            DrawAfkCoolingCollapsible(huntKey, now, MathF.Max(74f * scale, coolingReserve - 26f * scale), scale);
        }
    }

    private void RequestSingleAfkWorld(AfkRouteRow row)
    {
        var isKirl = row.HuntKey == KirlirgerHuntKey;
        if (_afkSingleTask != null || (isKirl ? _kirlTask != null : _afkTask != null))
        {
            _afkActionStatus = "当前正在刷新，请稍候…";
            return;
        }
        var world = row.WorldName;
        var hk = row.HuntKey;
        var dc = row.DataCenter;
        var mobId = row.MobId;
        var terr = row.TerritoryId;
        _afkActionStatus = $"正在拉取 {world} 排点…";
        _afkSingleTask = Task.Run(async () =>
        {
            var ok = isKirl
                ? await kirlirgerClient.FetchSingleWorldAsync(dc, world, CancellationToken.None).ConfigureAwait(false)
                : await afkClient.FetchSingleWorldAsync(mobId, hk, terr, dc, world, CancellationToken.None).ConfigureAwait(false);
            return ok
                ? (true, isKirl, hk, $"已更新 {world} 排点")
                : (false, isKirl, hk, $"{world} 暂未拿到有效排点（可能受限流或无数据）");
        });
    }

    private void DrawAfkSortHeader(string title, bool isWorldHeader)
    {
        var active = isWorldHeader
            ? _afkSortMode is AfkSortMode.WorldAsc or AfkSortMode.WorldDesc
            : _afkSortMode is AfkSortMode.ProgressDesc or AfkSortMode.ProgressAsc;
        var arrow = isWorldHeader
            ? (_afkSortMode == AfkSortMode.WorldAsc ? " ↑" : _afkSortMode == AfkSortMode.WorldDesc ? " ↓" : " ⇅")
            : (_afkSortMode == AfkSortMode.ProgressDesc ? " ↓" : _afkSortMode == AfkSortMode.ProgressAsc ? " ↑" : " ⇅");

        var cellAvail = ImGui.GetContentRegionAvail().X;
        ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, TrainTheme.Color(ImGuiCol.HeaderHovered) with { W = 0.45f });
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, TrainTheme.Color(ImGuiCol.HeaderActive) with { W = 0.65f });
        if (active) ImGui.PushStyleColor(ImGuiCol.Text, TrainTheme.Color(ImGuiCol.ButtonHovered));

        var clicked = ImGui.Selectable($"{title}{arrow}##AfkSort_{(isWorldHeader ? "W" : "P")}", false, ImGuiSelectableFlags.None, new Vector2(cellAvail, 0));

        if (active) ImGui.PopStyleColor();
        ImGui.PopStyleColor(3);

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(isWorldHeader ? "点击按熊站服务器顺序排列（鸟 → 猫 → 猪 → 狗）" : "点击按触发进度排序（强制 100% 置顶）");

        if (clicked)
        {
            _afkSortMode = isWorldHeader
                ? (_afkSortMode == AfkSortMode.WorldAsc ? AfkSortMode.WorldDesc : AfkSortMode.WorldAsc)
                : (_afkSortMode == AfkSortMode.ProgressDesc ? AfkSortMode.ProgressAsc : AfkSortMode.ProgressDesc);
            SyncAfkOrderForHunt(_afkSelectedHuntKey);
            _afkResetScroll = true;
        }
    }

    private void DrawAfkRowTooltip(AfkRouteRow row, Vector4 col, DateTimeOffset now)
    {
        if (row.KirlSource != null)
        {
            DrawKirlWorldTooltip(row.KirlSource, col, now);
            return;
        }
        ImGui.BeginTooltip();
        ImGui.TextUnformatted($"{row.DataCenter} · {row.WorldName} — {row.ZoneCn} #{row.PointId} ({row.X:0.00}, {row.Y:0.00})");
        ImGui.TextColored(col, $"{row.Tag} · {row.SubText}");
        if (row.GreenCount >= 2)
            ImGui.TextColored(TrainTheme.Warning, $"多点未锁：候选 #{string.Join(", #", row.GreenPointIds)}");
        ImGui.TextDisabled("点击弹出游戏地图并插红旗");
        ImGui.EndTooltip();
    }

    private void OpenAfkRowMap(AfkRouteRow row)
    {
        _afkActionStatus = ssMinion.SetMapFlag(row.TerritoryId, row.MapId, new Vector2(row.X, row.Y))
            ? $"已弹出地图并标记：{row.ZoneCn} #{row.PointId} ({row.X:0.00}, {row.Y:0.00})"
            : "地图标点失败，请稍后重试。";
    }

    private void DrawAfkRowActionButtons(AfkRouteRow row, float scale)
    {
        var wid = TryResolveWorldId(row.WorldName);
        if (ImGui.SmallButton("前往"))
        {
            if (wid == 0)
                _afkActionStatus = $"未找到服务器「{row.WorldName}」的 ID，请确认当前在国服区。";
            else if (automation.TryGoToSpotAndLand(wid, row.TerritoryId, row.MapId,
                new Vector2(row.X, row.Y), $"{row.WorldName} {row.ZoneCn} #{row.PointId}", out var err))
                _afkActionStatus = automation.SpotTravelStatus;
            else
                _afkActionStatus = string.IsNullOrWhiteSpace(err) ? "前往未能发起" : err;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"跨服/传送至 {row.WorldName} · {row.ZoneCn} 最近水晶，并自动飞抵 #{row.PointId} ({row.X:0.00}, {row.Y:0.00}) 落地");

        ImGui.SameLine(0, 4f * scale);
        var alreadyInS = IsSpotInSRank(wid, row.MobId, 0, row.TerritoryId);
        if (DrawAddToSTrainSmallButton("AddSAfkRow", alreadyInS))
            _afkActionStatus = alreadyInS
                ? FocusSpotInSRank(wid, row.WorldName, 0, row.MobId, row.HuntNameCn, row.TerritoryId)
                : AddSpotToSRank(wid, row.WorldName, 0, row.MobId,
                    row.HuntNameCn, row.TerritoryId, row.MapId, row.ZoneCn, row.X, row.Y,
                    isPreRecorded: true,
                    triggerPercent: row.IsForced ? Math.Max(100, row.Percent) : (row.IsSoon || row.IsCooling) ? 0 : row.Percent);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(alreadyInS
                ? $"S 车已收录该服 {row.HuntNameCn}；点击直接打开 S 车并定位该条记录"
                : "将该点位预录加入 S 车（同服跟随已有顺序，否则按触发概率降序排列）");
    }

    private void DrawAfkCoolingCollapsible(string huntKey, DateTimeOffset now, float listHeight, float scale)
    {
        if (huntKey == KirlirgerHuntKey && _kirlSnapshot != null)
        {
            var title = _kirlSnapshot.UnmappedOpenList.Count > 0
                ? $"未进闸 / 冷却中（{_kirlSnapshot.CoolingList.Count} 服） · 暂缺排点（{_kirlSnapshot.UnmappedOpenList.Count} 服）##AfkCoolHdr"
                : $"未进闸 / 冷却中（{_kirlSnapshot.CoolingList.Count} 服）##AfkCoolHdr";
            _afkCoolingExpanded = ImGui.CollapsingHeader(title, ImGuiTreeNodeFlags.DefaultOpen);
            if (!_afkCoolingExpanded) return;

            ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
            ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 5f) * scale);
            if (ImGui.BeginChild("##AfkCoolList", new Vector2(-1, listHeight), true))
                DrawKirlSupplementalRows(_kirlSnapshot, now, scale);
            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(2);
            return;
        }

        var block = FindAfkBlock(huntKey);
        if (block == null) return;
        var title2 = block.UnmappedOpenList.Count > 0
            ? $"未进闸 / 冷却中（{block.CoolingList.Count} 服） · 暂缺排点（{block.UnmappedOpenList.Count} 服）##AfkCoolHdr"
            : $"未进闸 / 冷却中（{block.CoolingList.Count} 服）##AfkCoolHdr";
        _afkCoolingExpanded = ImGui.CollapsingHeader(title2, ImGuiTreeNodeFlags.DefaultOpen);
        if (!_afkCoolingExpanded) return;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, CardBgColor);
        ImGui.PushStyleColor(ImGuiCol.Border, CardBorderColor);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 5f) * scale);
        if (ImGui.BeginChild("##AfkCoolList", new Vector2(-1, listHeight), true))
            DrawAfkSupplementalRows(block, now, scale);
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
    }

    // ── View 2: Point-grouped minimal-linear cards (shared by AFK & Kirlirger, no map texture) ──
    private void DrawAfkPointCardsWorkspace(string huntKey, DateTimeOffset now, float bodyHeight, float scale)
    {
        if (ImGui.BeginChild("##AfkPtListCol", new Vector2(-1, bodyHeight), false))
        {
            if (huntKey == KirlirgerHuntKey && _kirlSnapshot != null)
            {
                DrawKirlPointCardsInner(_kirlSnapshot, now, scale);
            }
            else if (FindAfkBlock(huntKey) is { } block)
            {
                DrawAfkBlockPointCardsInner(block, now, scale);
            }
        }
        ImGui.EndChild();
    }

    private void DrawAfkBlockPointCardsInner(AfkSpotZoneBlock block, DateTimeOffset now, float scale)
    {
        if (block.PendingPointList.Count > 0)
        {
            var pItems = string.Join(" · ", block.PendingPointList.Select(p => p.WorldName));
            DrawMultiPointStrip($"后台温和排点中（剩余 {block.PendingPointList.Count} 服）：{pItems}",
                "计时列表已秒出，正在按低频礼貌限制逐服补齐绿点（关窗即停）", scale);
            ImGui.Spacing();
        }
        if (block.MultiPointWorlds.Count > 0)
        {
            var items = string.Join(" · ", block.MultiPointWorlds.Select(m => $"{m.WorldName}({m.GreenCount}点)"));
            var tip = "以下服务器仍有多个未排除绿点，实际刷点可能是其中任一点：\n" +
                string.Join("\n", block.MultiPointWorlds.Select(m =>
                    $"[{AfkSpotClient.DcShortBadge(m.DataCenter)}] {m.WorldName} ({m.ShortTag})：#{string.Join(", #", m.PointIds)}"));
            DrawMultiPointStrip($"多点未锁（橙底）：{items}", tip, scale);
            ImGui.Spacing();
        }

        if (block.ActivePoints.Count > 0)
        {
            var availW = ImGui.GetContentRegionAvail().X;
            var gap = 8f * scale;
            var twoCol = ShouldUseTwoColumns(availW, block.ActivePoints.Count, scale);
            var cardW = twoCol ? MathF.Floor((availW - gap) * 0.5f) : -1f;
            if (twoCol)
            {
                for (int i = 0; i < block.ActivePoints.Count; i += 2)
                {
                    DrawAfkPointCard(block, block.ActivePoints[i], cardW, scale);
                    if (i + 1 < block.ActivePoints.Count)
                    {
                        ImGui.SameLine(0, gap);
                        DrawAfkPointCard(block, block.ActivePoints[i + 1], cardW, scale);
                    }
                    ImGui.Spacing();
                }
            }
            else
            {
                for (int i = 0; i < block.ActivePoints.Count; i++)
                {
                    DrawAfkPointCard(block, block.ActivePoints[i], -1f, scale);
                    ImGui.Spacing();
                }
            }
        }

        if (block.UnmappedOpenList.Count > 0 || block.CoolingList.Count > 0)
        {
            if (BeginAutoHeightCard("##AfkPtSupp", scale, topAccent: CoolingAccentColor))
                DrawAfkSupplementalRows(block, now, scale);
            EndAutoHeightCard();
        }
    }

    private void DrawKirlPointCardsInner(KirlirgerSnapshot snap, DateTimeOffset now, float scale)
    {
        if (snap.PendingPointList.Count > 0)
        {
            var pItems = string.Join(" · ", snap.PendingPointList.Select(p => p.WorldName));
            DrawMultiPointStrip($"后台温和排点中（剩余 {snap.PendingPointList.Count} 服）：{pItems}",
                "计时列表已秒出，正在按低频礼貌限制逐服补齐绿点（关窗即停）", scale);
            ImGui.Spacing();
        }
        if (snap.MultiPointWorlds.Count > 0)
        {
            var items = string.Join(" · ", snap.MultiPointWorlds.Select(m => $"{m.WorldName}({m.GreenPoints.Count}点)"));
            var tip = "以下服务器奥山仍有多个未排除绿点：\n" +
                string.Join("\n", snap.MultiPointWorlds.Select(m =>
                    $"[{AfkSpotClient.DcShortBadge(m.DataCenter)}] {m.WorldName} ({FormatKirlStageShort(m, now)})：#{string.Join(", #", m.GreenPoints.Select(g => g.Id))}"));
            DrawMultiPointStrip($"多点未锁（橙底）：{items}", tip, scale);
            ImGui.Spacing();
        }

        if (snap.ActivePoints.Count > 0)
        {
            var availW = ImGui.GetContentRegionAvail().X;
            var gap = 8f * scale;
            var twoCol = ShouldUseTwoColumns(availW, snap.ActivePoints.Count, scale);
            var cardW = twoCol ? MathF.Floor((availW - gap) * 0.5f) : -1f;
            if (twoCol)
            {
                for (int i = 0; i < snap.ActivePoints.Count; i += 2)
                {
                    DrawKirlPointCard(snap.ActivePoints[i], now, cardW, scale);
                    if (i + 1 < snap.ActivePoints.Count)
                    {
                        ImGui.SameLine(0, gap);
                        DrawKirlPointCard(snap.ActivePoints[i + 1], now, cardW, scale);
                    }
                    ImGui.Spacing();
                }
            }
            else
            {
                for (int i = 0; i < snap.ActivePoints.Count; i++)
                {
                    DrawKirlPointCard(snap.ActivePoints[i], now, -1f, scale);
                    ImGui.Spacing();
                }
            }
        }

        if (snap.UnmappedOpenList.Count > 0 || snap.CoolingList.Count > 0)
        {
            if (BeginAutoHeightCard("##KirlPtSupp", scale, topAccent: CoolingAccentColor))
                DrawKirlSupplementalRows(snap, now, scale);
            EndAutoHeightCard();
        }
    }

    private void DrawAfkPointCard(AfkSpotZoneBlock block, AfkSpotActivePoint pt, float width, float scale)
    {
        var hasForced = pt.Worlds.Any(w => w.Stage == AfkSpotStage.Forced);
        var multiWorld = pt.Worlds.Count >= 2;
        var topAccent = hasForced ? new Vector4(0.86f, 0.28f, 0.28f, 0.96f) : new Vector4(0.12f, 0.68f, 0.40f, 0.96f);
        var pad2 = ImGui.GetStyle().FramePadding.X * 2f;

        ImGui.PushID($"AfkPt_{pt.Id}");
        if (BeginAutoHeightCard("##PtCard", scale, bgColor: multiWorld ? PointHeaderTint(true) with { W = CardBgColor.W } : null,
                borderColor: hasForced ? new Vector4(0.86f, 0.34f, 0.32f, 0.68f) : CardBorderColor,
                topAccent: topAccent, width: width))
        {
            var rightBtnsW = ImGui.CalcTextSize("复制").X + pad2 + 2f * scale;
            var leftMaxW = ImGui.GetContentRegionAvail().X - rightBtnsW - 8f * scale;
            if (DrawPointHeaderLeft("##AfkHdr", pt.Id, pt.X, pt.Y, pt.Worlds.Count, leftMaxW, topAccent, scale))
                SetAfkFlag(block.Hunt, pt);

            RightAlignSameLine(rightBtnsW, 6f * scale);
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
                var isForced = w.Stage == AfkSpotStage.Forced;
                var isSoon = w.Stage == AfkSpotStage.Soon;
                var row = new AfkRouteRow(
                    $"{block.Hunt.HuntKey}|{w.DataCenter}|{w.WorldName}",
                    block.Hunt.HuntKey, block.Hunt.MobId, block.Hunt.NameCn,
                    block.Hunt.TerritoryId, block.Hunt.MapId, block.Hunt.ZoneCn,
                    w.DataCenter, w.WorldName, pt.Id, pt.X, pt.Y,
                    0, isForced ? Math.Max(100, w.Percent) : w.Percent,
                    isSoon ? 0.15f : w.Percent / 100f, w.Tag, w.SubText,
                    isForced, isSoon, false, w.GreenCount, w.GreenPointIds);
                DrawCompactPointWorldRow(row, wi, DateTimeOffset.UtcNow, scale);
            }
        }
        EndAutoHeightCard();
        ImGui.PopID();
    }

    private void DrawKirlPointCard(KirlirgerActivePoint pt, DateTimeOffset now, float width, float scale)
    {
        var hasForced = pt.Worlds.Any(w => w.Stage == KirlirgerWorldStage.Forced);
        var hasOpen = pt.Worlds.Any(w => w.Stage is KirlirgerWorldStage.Forced or KirlirgerWorldStage.Open);
        var multiWorld = pt.Worlds.Count >= 2;
        var topAccent = !hasOpen ? CoolingAccentColor : hasForced ? new Vector4(0.86f, 0.28f, 0.28f, 0.96f) : new Vector4(0.12f, 0.68f, 0.40f, 0.96f);
        var pad2 = ImGui.GetStyle().FramePadding.X * 2f;

        ImGui.PushID($"KirlPt_{pt.Id}");
        if (BeginAutoHeightCard("##KirlPtCard", scale, bgColor: multiWorld ? PointHeaderTint(true) with { W = CardBgColor.W } : null,
                borderColor: hasForced ? new Vector4(0.86f, 0.34f, 0.32f, 0.68f) : CardBorderColor,
                topAccent: topAccent, width: width))
        {
            var rightBtnsW = ImGui.CalcTextSize("复制").X + pad2 + 2f * scale;
            var leftMaxW = ImGui.GetContentRegionAvail().X - rightBtnsW - 8f * scale;
            if (DrawPointHeaderLeft("##KirlHdr", pt.Id, pt.X, pt.Y, pt.Worlds.Count, leftMaxW, topAccent, scale))
                SetKirlFlag(pt.Id, pt.X, pt.Y);

            RightAlignSameLine(rightBtnsW, 6f * scale);
            if (ImGui.SmallButton("复制"))
            {
                var text = $"{KirlirgerClient.ZoneNameCn} ({pt.X:0.00}, {pt.Y:0.00})";
                ImGui.SetClipboardText(text);
                _afkActionStatus = $"已复制坐标：{text}";
            }

            ImGui.Separator();

            for (int wi = 0; wi < pt.Worlds.Count; wi++)
            {
                var w = pt.Worlds[wi];
                var isForced = w.Stage == KirlirgerWorldStage.Forced;
                var isCooling = w.Stage == KirlirgerWorldStage.Cooling;
                var row = new AfkRouteRow(
                    $"{KirlirgerHuntKey}|{w.DataCenter}|{w.WorldName}",
                    KirlirgerHuntKey, KirlirgerClient.MobId, KirlirgerClient.HuntNameCn,
                    KirlirgerClient.TerritoryId, KirlirgerClient.MapId, KirlirgerClient.ZoneNameCn,
                    w.DataCenter, w.WorldName, pt.Id, pt.X, pt.Y,
                    0, isForced ? Math.Max(100, w.WindowPercent) : w.WindowPercent,
                    isCooling ? 0.12f : w.WindowPercent / 100f, FormatKirlStageShort(w, now), "",
                    isForced, false, isCooling, w.GreenPoints.Count, w.GreenPoints.Select(g => g.Id).ToArray(), w);
                DrawCompactPointWorldRow(row, wi, now, scale);
            }
        }
        EndAutoHeightCard();
        ImGui.PopID();
    }

    private void DrawCompactPointWorldRow(AfkRouteRow row, int idx, DateTimeOffset now, float scale)
    {
        var pad2 = ImGui.GetStyle().FramePadding.X * 2f;
        var rowAvail = ImGui.GetContentRegionAvail().X;
        var rowH = MathF.Max(24f * scale, ImGui.GetFrameHeight() + 2f * scale);
        var stripeCol = (row.IsSoon || row.IsCooling) ? CoolingAccentColor : ProgressColor(row.Percent, row.IsForced);
        var pillW = MathF.Max(68f * scale, ImGui.CalcTextSize(row.Tag).X + 12f * scale);
        var tpW = ImGui.CalcTextSize("前往").X + pad2;
        var addSW = MathF.Max(ImGui.CalcTextSize("+S车").X, ImGui.CalcTextSize("已入S").X) + pad2;
        var rightW = pillW + tpW + addSW + 10f * scale;

        ImGui.PushID(idx);
        if (DrawLinearRowBackdrop("##PtWRow", idx, MathF.Max(60f * scale, rowAvail - rightW - 6f * scale),
                rowH, stripeCol, scale, warnHighlight: row.GreenCount >= 2, clickable: true,
                tooltip: $"{row.DataCenter} · {row.WorldName} — {row.ZoneCn} #{row.PointId} ({row.X:0.00}, {row.Y:0.00})\n点击弹出游戏地图并插红旗"))
            OpenAfkRowMap(row);

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6f * scale);
        ImGui.AlignTextToFramePadding();
        DrawBadge(AfkSpotClient.DcShortBadge(row.DataCenter), DcBadgeColor(row.DataCenter), Vector4.One, scale);
        ImGui.SameLine(0, 6f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(row.WorldName);
        if (row.GreenCount >= 2)
        {
            ImGui.SameLine(0, 4f * scale);
            ImGui.TextColored(IsLightTheme ? new Vector4(0.68f, 0.32f, 0.04f, 1f) : TrainTheme.Warning, $"[{row.GreenCount}点]");
        }

        RightAlignSameLine(rightW, 4f * scale);
        DrawProgressPill(row.Tag, row.Fraction, stripeCol, pillW, scale);
        if (ImGui.IsItemHovered()) DrawAfkRowTooltip(row, stripeCol, now);

        ImGui.SameLine(0, 4f * scale);
        DrawAfkRowActionButtons(row, scale);
        ImGui.PopID();
    }

    private void DrawAfkSupplementalRows(AfkSpotZoneBlock block, DateTimeOffset now, float scale)
    {
        for (int i = 0; i < block.UnmappedOpenList.Count; i++)
        {
            var w = block.UnmappedOpenList[i];
            var col = ProgressColor(w.Percent, w.Stage == AfkSpotStage.Forced);
            ImGui.PushID($"AfkUnmap_{i}");
            DrawLinearRowBackdrop("##AU", i, ImGui.GetContentRegionAvail().X, MathF.Max(22f * scale, ImGui.GetFrameHeight()), col, scale);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6f * scale);
            DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{w.WorldName}（暂缺排点）");

            var pillW = MathF.Max(78f * scale, ImGui.CalcTextSize(w.Tag).X + 12f * scale);
            RightAlignSameLine(pillW, 6f * scale);
            DrawProgressPill(w.Tag, w.Percent / 100f, col, pillW, scale);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{w.DataCenter} · {w.WorldName}\n{w.Tag} · {w.SubText}");
            ImGui.PopID();
        }
        if (block.UnmappedOpenList.Count > 0 && block.CoolingList.Count > 0) ImGui.Separator();
        for (int i = 0; i < block.CoolingList.Count; i++)
        {
            var item = block.CoolingList[i];
            ImGui.PushID($"AfkCool_{i}");
            DrawLinearRowBackdrop("##AC", i, ImGui.GetContentRegionAvail().X, MathF.Max(22f * scale, ImGui.GetFrameHeight()), CoolingAccentColor, scale);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6f * scale);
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

    private void DrawKirlSupplementalRows(KirlirgerSnapshot snap, DateTimeOffset now, float scale)
    {
        for (int i = 0; i < snap.UnmappedOpenList.Count; i++)
        {
            var w = snap.UnmappedOpenList[i];
            var col = ProgressColor(w.WindowPercent, w.Stage == KirlirgerWorldStage.Forced);
            ImGui.PushID($"KirlUnmap_{i}");
            DrawLinearRowBackdrop("##KU", i, ImGui.GetContentRegionAvail().X, MathF.Max(22f * scale, ImGui.GetFrameHeight()), col, scale);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6f * scale);
            DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{w.WorldName}（暂缺排点）");

            var tagLabel = FormatKirlStageShort(w, now);
            var pillW = MathF.Max(82f * scale, ImGui.CalcTextSize(tagLabel).X + 12f * scale);
            RightAlignSameLine(pillW, 6f * scale);
            DrawProgressPill(tagLabel, w.WindowPercent / 100f, col, pillW, scale);
            if (ImGui.IsItemHovered()) DrawKirlWorldTooltip(w, col, now);
            ImGui.PopID();
        }
        if (snap.UnmappedOpenList.Count > 0 && snap.CoolingList.Count > 0) ImGui.Separator();
        var pad2 = ImGui.GetStyle().FramePadding.X * 2f;
        for (int i = 0; i < snap.CoolingList.Count; i++)
        {
            var w = snap.CoolingList[i];
            var hasSinglePt = w.GreenPoints.Count == 1;
            var remTxt = w.OpenAt is { } oa && oa > now
                ? $"{KirlirgerClient.FormatCompactDuration(oa - now)}后进闸"
                : "未进闸";
            var clockTxt = w.OpenAt is { } oa2 ? $"{FormatOpenClockShort(oa2, now)} 进闸" : "";
            var clockW = clockTxt.Length > 0 ? ImGui.CalcTextSize(clockTxt).X + 8f * scale : 0f;
            var pillW = MathF.Max(82f * scale, ImGui.CalcTextSize(remTxt).X + 12f * scale);
            var goW = hasSinglePt ? ImGui.CalcTextSize("前往").X + pad2 + 6f * scale : 0f;
            var rightW = clockW + pillW + goW;

            ImGui.PushID($"KirlCool_{i}");
            if (DrawLinearRowBackdrop("##KC", i,
                    MathF.Max(60f * scale, ImGui.GetContentRegionAvail().X - (hasSinglePt ? rightW + 6f * scale : 0f)),
                    MathF.Max(22f * scale, ImGui.GetFrameHeight()), CoolingAccentColor, scale,
                    clickable: hasSinglePt,
                    tooltip: hasSinglePt ? $"点击弹出游戏地图并标记奥阔帕恰山 #{w.GreenPoints[0].Id} ({w.GreenPoints[0].X:0.00}, {w.GreenPoints[0].Y:0.00})" : null))
                SetKirlFlag(w.GreenPoints[0].Id, w.GreenPoints[0].X, w.GreenPoints[0].Y);

            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 6f * scale);
            DrawBadge(AfkSpotClient.DcShortBadge(w.DataCenter), DcBadgeColor(w.DataCenter), Vector4.One, scale);
            ImGui.SameLine(0, 6f * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(w.WorldName);

            if (hasSinglePt)
            {
                ImGui.SameLine(0, 5f * scale);
                DrawBadge($"#{w.GreenPoints[0].Id}", new Vector4(0.14f, 0.58f, 0.36f, 0.85f), Vector4.One, scale);
            }
            else if (w.GreenPoints.Count >= 2)
            {
                ImGui.SameLine(0, 5f * scale);
                ImGui.TextColored(TrainTheme.Warning, $"[{w.GreenPoints.Count}点]");
            }

            RightAlignSameLine(rightW, 6f * scale);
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
        if (snap.UnknownList.Count > 0)
        {
            ImGui.Spacing();
            ImGui.TextDisabled($"暂无计时记录（{snap.UnknownList.Count} 服）：{string.Join(" · ", snap.UnknownList.Select(w => w.WorldName))}");
        }
    }

    private static float AfkOpsColumnWidth(float scale)
    {
        var pad = ImGui.GetStyle().FramePadding.X * 2f;
        var w = ImGui.CalcTextSize("前往").X + pad +
                MathF.Max(ImGui.CalcTextSize("+S车").X, ImGui.CalcTextSize("已入S").X) + pad +
                12f * scale;
        return MathF.Ceiling(w);
    }

    private void SetAfkFlag(AfkHuntDefinition hunt, AfkSpotActivePoint pt)
    {
        _afkActionStatus = ssMinion.SetMapFlag(hunt.TerritoryId, hunt.MapId, new Vector2(pt.X, pt.Y))
            ? $"已弹出地图并标记：{hunt.ZoneCn} #{pt.Id} ({pt.X:0.00}, {pt.Y:0.00})"
            : "地图标点失败，请稍后重试。";
    }
}
