using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using HuntHelper.Managers;
using HuntHelper.Managers.Automation;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace HuntHelper.Gui;

internal enum PointCenterTab { Rift, Afk, Kirlirger, SSMinion }

internal sealed partial class NarrowRiftUI : IDisposable
{
    private const string WindowTitle = "S 怪记录 · 点位中心###HHSTrainRift";

    private readonly HuntRiftStore store;
    private readonly NarrowRiftBucketClient riftBucket;
    private readonly AfkSpotClient afkClient;
    private readonly KirlirgerClient kirlirgerClient;
    private readonly SSMinionBroadcastManager ssMinion;
    private readonly HuntAutomationManager automation;
    private readonly TrainManager sRankManager;
    private readonly Configuration config;
    private readonly Func<bool> macroBusy;
    private readonly Action cancelMacro;
    private readonly Func<HuntRiftStop, bool, string> sendMacro;
    private readonly Func<string> getMacro;
    private readonly Action<string> saveMacro;
    private readonly Func<uint> currentWorld;
    private readonly Func<uint> currentTerritory;

    private static readonly uint[] DefaultTabOrder =
    [
        (uint)PointCenterTab.Rift,
        (uint)PointCenterTab.Afk,
        (uint)PointCenterTab.SSMinion,
    ];

    private bool _open;
    private bool _focus;
    private bool _openedBySSAlert;
    private PointCenterTab _activeTab = PointCenterTab.Rift;
    private PointCenterTab? _resizeForTab;
    private Vector2 _lastSize;
    private readonly TabDragGesture _tabDrag = new(grabOnHold: true);
    private readonly List<(uint Id, Vector2 Min, Vector2 Max)> _tabBounds = new(4);
    private readonly List<uint> _tabOrder = new(4);

    private readonly Dictionary<string, uint> _worldNameToId = new(StringComparer.Ordinal);
    private int _riftKillDirty;
    private int _afkKillDirty;
    private int _kirlKillDirty;
    internal Func<uint, uint, uint, uint, bool>? FocusSTrainRecord { get; set; }
    internal Action? PrepareLocalSonarSnapshot { get; set; }

    /// <summary>
    /// Marks a point-center mob stale after a local kill evicted its cache entry.
    /// Does NOT issue any network request while the window is closed.
    /// </summary>
    internal void NotifyMobKilled(uint mobId)
    {
        if (mobId == NarrowRiftBucketClient.MobId)
            System.Threading.Interlocked.Exchange(ref _riftKillDirty, 1);
        else if (mobId == KirlirgerClient.MobId)
            System.Threading.Interlocked.Exchange(ref _kirlKillDirty, 1);
        else
            System.Threading.Interlocked.Exchange(ref _afkKillDirty, 1);
    }

    internal NarrowRiftUI(
        HuntRiftStore store,
        NarrowRiftBucketClient riftBucket,
        AfkSpotClient afkClient,
        KirlirgerClient kirlirgerClient,
        SSMinionBroadcastManager ssMinion,
        HuntAutomationManager automation,
        TrainManager sRankManager,
        Configuration config,
        Func<bool> macroBusy,
        Action cancelMacro,
        Func<HuntRiftStop, bool, string> sendMacro,
        Func<string> getMacro,
        Action<string> saveMacro,
        Func<uint> currentWorld,
        Func<uint> currentTerritory)
    {
        this.store = store;
        this.riftBucket = riftBucket;
        this.afkClient = afkClient;
        this.kirlirgerClient = kirlirgerClient;
        this.ssMinion = ssMinion;
        this.automation = automation;
        this.sRankManager = sRankManager;
        this.config = config;
        this.macroBusy = macroBusy;
        this.cancelMacro = cancelMacro;
        this.sendMacro = sendMacro;
        this.getMacro = getMacro;
        this.saveMacro = saveMacro;
        this.currentWorld = currentWorld;
        this.currentTerritory = currentTerritory;

        group = config.RiftDcFilter ?? string.Empty;
        _afkDcFilter = config.AfkSpotDcFilter ?? string.Empty;
        _afkIncludeSoon = config.AfkSpotIncludeSoon;
        _kirlDcFilter = config.KirlirgerDcFilter ?? string.Empty;
        SyncTabOrderFromConfig();
    }

    private void EnsureDefaultDcInitialized(uint worldId)
    {
        if (config.PointCenterDcInitialized || worldId == 0) return;
        var dc = catalog.CurrentGroup(worldId);
        if (string.IsNullOrWhiteSpace(dc) || !AfkSpotClient.DcWorlds.ContainsKey(dc))
        {
            var curWorld = catalog.Find(worldId);
            if (curWorld != null) dc = AfkSpotClient.ResolveDataCenter(curWorld.WorldName);
        }
        if (string.IsNullOrWhiteSpace(dc) || !AfkSpotClient.DcWorlds.ContainsKey(dc)) return;

        if (string.IsNullOrEmpty(group)) { group = dc; config.RiftDcFilter = dc; }
        if (string.IsNullOrEmpty(_afkDcFilter)) { _afkDcFilter = dc; config.AfkSpotDcFilter = dc; }
        if (string.IsNullOrEmpty(_kirlDcFilter)) { _kirlDcFilter = dc; config.KirlirgerDcFilter = dc; }
        config.PointCenterDcInitialized = true;
        config.Save();
    }

    private void SyncTabOrderFromConfig()
    {
        _tabOrder.Clear();
        if (config.PointCenterTabOrder != null)
        {
            foreach (var id in config.PointCenterTabOrder)
            {
                if (id == (uint)PointCenterTab.Kirlirger) continue;
                _tabOrder.Add(id);
            }
        }
        WorldTabOrder.SynchronizeUnique(_tabOrder, DefaultTabOrder);
    }

    private void SaveTabOrderToConfig()
    {
        config.PointCenterTabOrder = new List<uint>(_tabOrder);
        config.Save();
    }

    internal bool IsOpen => _open;

    internal void Toggle(uint worldId)
    {
        if (_open)
        {
            CloseWindow();
            return;
        }
        SyncTabOrderFromConfig();
        var firstTab = _tabOrder.Count > 0 ? (PointCenterTab)_tabOrder[0] : PointCenterTab.Rift;
        OpenTab(firstTab, worldId, toggleIfSameOpen: false);
    }

    internal void OpenTab(PointCenterTab tab, uint worldId, bool toggleIfSameOpen = false)
    {
        var selectKirl = tab == PointCenterTab.Kirlirger;
        if (selectKirl) tab = PointCenterTab.Afk;

        if (_open && toggleIfSameOpen && _activeTab == tab && (!selectKirl || _afkSelectedHuntKey == KirlirgerHuntKey))
        {
            CloseWindow();
            return;
        }
        var wasOpen = _open;
        _open = true;
        _focus = true;
        _openedBySSAlert = false;
        var tabChanged = !wasOpen || _activeTab != tab;
        _activeTab = tab;
        if (selectKirl)
        {
            _afkSelectedHuntKey = KirlirgerHuntKey;
            _afkAutoPickedZone = true;
            _afkSelectedKey = null;
            _afkResetScroll = true;
        }
        if (tabChanged) _resizeForTab = tab;

        if (!wasOpen) OnWindowOpened(worldId);
        OnTabActivated(tab, worldId);
    }

    internal void OpenFromSSAlert(uint territoryId, uint worldId)
    {
        var wasOpen = _open;
        _open = true;
        _focus = true;
        _openedBySSAlert = !wasOpen;
        _activeTab = PointCenterTab.SSMinion;
        _ssSelectedTerritory = territoryId;
        _ssFollowCurrentZone = false;
        _resizeForTab = PointCenterTab.SSMinion;
        if (!wasOpen) OnWindowOpened(worldId);
        OnTabActivated(PointCenterTab.SSMinion, worldId);
    }

    internal void OnZoneChanged()
    {
        if (_openedBySSAlert)
        {
            CloseWindow();
            return;
        }
        // Always re-sync SS tab to the newly entered zone (shows "无" when outside 5.0-7.0 SS zones).
        _ssFollowCurrentZone = true;
        var cur = currentTerritory();
        _ssSelectedTerritory = SSMinionCatalog.TryGetZone(cur, out _) ? cur : 0u;
    }

    private void CloseWindow()
    {
        _open = false;
        _openedBySSAlert = false;
        _tabDrag.Cancel();
        _tabDrag.EndFrame();
        CancelRiftRequest();
        CancelAfkRequest();
        CancelKirlirgerRequest();
    }

    private void OnWindowOpened(uint worldId)
    {
        RefreshWorldCatalog(worldId);
        EnsureDefaultDcInitialized(worldId);
        routeDrag.Cancel();
        _tabDrag.Cancel();
        _tabDrag.EndFrame();
    }

    private void OnTabActivated(PointCenterTab tab, uint worldId)
    {
        if (catalog.Worlds.Count == 0) RefreshWorldCatalog(worldId);
        EnsureDefaultDcInitialized(worldId);
        if (tab == PointCenterTab.Rift)
        {
            EnsureRiftFresh();
        }
        else if (tab == PointCenterTab.Afk)
        {
            if (_afkSelectedHuntKey == KirlirgerHuntKey) EnsureKirlirgerFresh();
            else EnsureAfkFresh();
        }
        else if (tab == PointCenterTab.SSMinion)
        {
            _ssFollowCurrentZone = true;
            var cur = currentTerritory();
            _ssSelectedTerritory = SSMinionCatalog.TryGetZone(cur, out _) ? cur : 0u;
        }
    }

    private void ConsumeKillInvalidations()
    {
        if (System.Threading.Interlocked.Exchange(ref _riftKillDirty, 0) != 0)
        {
            _riftSnapshot = null;
            if (_activeTab == PointCenterTab.Rift)
                RequestRiftFetch(forceRefresh: false, cacheOnly: true);
        }
        if (System.Threading.Interlocked.Exchange(ref _afkKillDirty, 0) != 0)
        {
            _afkSnapshot = null;
            _afkPointsFetchedKeys.Clear();
            if (_activeTab == PointCenterTab.Afk && _afkSelectedHuntKey != KirlirgerHuntKey)
                RequestAfkFetch(forceRefresh: false, activeHuntKey: _afkSelectedHuntKey, cacheOnly: true);
        }
        if (System.Threading.Interlocked.Exchange(ref _kirlKillDirty, 0) != 0)
        {
            _kirlSnapshot = null;
            if (_activeTab == PointCenterTab.Afk && _afkSelectedHuntKey == KirlirgerHuntKey)
                RequestKirlirgerFetch(forceRefresh: false, cacheOnly: true);
        }
    }

    private void RefreshWorldCatalog(uint worldId)
    {
        var loaded = MapHelpers.GetImportableWorlds(worldId, out var chineseRegion);
        catalog = HuntFinderWorldCatalog.ForNarrowRift(loaded, chineseRegion);
        _worldNameToId.Clear();
        foreach (var w in loaded)
        {
            if (w.WorldID != 0 && !string.IsNullOrWhiteSpace(w.WorldName))
                _worldNameToId[w.WorldName] = w.WorldID;
        }
        status = catalog.Worlds.Count == 0
            ? (MapHelpers.WorldCatalogError.Length > 0 ? MapHelpers.WorldCatalogError : "等待国服服务器名单。")
            : "";
    }

    internal void Draw()
    {
        if (!_open) return;

        ConsumeKillInvalidations();
        PollRiftTask();
        PollAfkTask();
        PollKirlirgerTask();

        var viewport = ImGui.GetMainViewport();
        var scale = ImGuiHelpers.GlobalScale;
        if ((viewport.Flags & ImGuiViewportFlags.Minimized) != 0 || viewport.WorkSize.X < 200 || viewport.WorkSize.Y < 200)
            return;

        using var surface = TrainTheme.NativeSurface(scale);
        using var polish = TrainTheme.Polish(scale);

        var minSize = new Vector2(560f * scale, 440f * scale);
        var maxSize = Vector2.Max(minSize, viewport.WorkSize - new Vector2(36f * scale));
        ImGui.SetNextWindowSizeConstraints(minSize, maxSize);

        var desiredSize = new Vector2(760f * scale, 580f * scale);
        desiredSize = Vector2.Clamp(desiredSize, minSize, maxSize);

        if (_lastSize == Vector2.Zero)
        {
            ImGui.SetNextWindowSize(desiredSize, ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * 0.5f, ImGuiCond.FirstUseEver, new Vector2(0.5f));
        }
        else if (_resizeForTab is not null)
        {
            var clamped = Vector2.Clamp(Vector2.Max(_lastSize, minSize), minSize, maxSize);
            if (MathF.Abs(clamped.X - _lastSize.X) > 4f || MathF.Abs(clamped.Y - _lastSize.Y) > 4f)
                ImGui.SetNextWindowSize(clamped, ImGuiCond.Always);
            _resizeForTab = null;
        }

        if (_focus)
        {
            ImGui.SetNextWindowCollapsed(false, ImGuiCond.Always);
            ImGui.SetNextWindowFocus();
            _focus = false;
        }

        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDocking;
        using var bgAlpha = TrainTheme.WindowBgAlpha(config.WindowBgOpacity);
        if (ImGui.Begin(WindowTitle, ref _open, flags))
        {
            _lastSize = ImGui.GetWindowSize();
            DrawTopTabs(scale);
            DrawSpotTravelBanner(scale);
            ImGui.Spacing();
            switch (_activeTab)
            {
                case PointCenterTab.Rift:
                    DrawRiftTab(scale);
                    break;
                case PointCenterTab.Afk:
                    DrawAfkTab(scale);
                    break;
                case PointCenterTab.SSMinion:
                    DrawSSMinionTab(scale);
                    break;
            }
        }
        ImGui.End();

        if (!_open) CloseWindow();
    }

    private void DrawTopTabs(float scale)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) _tabDrag.Cancel();
        WorldTabOrder.SynchronizeUnique(_tabOrder, DefaultTabOrder);

        var ssBossAlert = ssMinion.ActiveBossTerritory.HasValue;
        var ssAlert = ssMinion.ActiveAlertTerritory.HasValue;
        var ssLabel = ssBossAlert ? "SS 前置 · SS现身!" : ssAlert ? "SS 前置 · 侦察中!" : "SS 前置";

        _tabBounds.Clear();
        PointCenterTab? clickedTab = null;
        var draw = ImGui.GetWindowDrawList();

        for (int i = 0; i < _tabOrder.Count; i++)
        {
            if (i > 0) ImGui.SameLine(0, 8f * scale);
            var id = _tabOrder[i];
            var tab = (PointCenterTab)id;
            var label = tab switch
            {
                PointCenterTab.Rift => "狭缝点位###PCTab0",
                PointCenterTab.Afk => "挂机点位###PCTab1",
                _ => $"{ssLabel}###PCTab3",
            };

            var pushColor = tab == PointCenterTab.SSMinion && (ssBossAlert || ssAlert);
            if (pushColor)
                ImGui.PushStyleColor(ImGuiCol.Text, ssBossAlert ? new Vector4(0.84f, 0.58f, 1f, 1f) : TrainTheme.Warning);
            var clicked = TrainTheme.UnderlineTab(label, _activeTab == tab, scale);
            if (pushColor) ImGui.PopStyleColor();

            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            _tabDrag.RegisterItem(id);
            _tabBounds.Add((id, min, max));

            var activeDragId = _tabDrag.ActiveSource;
            if (activeDragId == id)
            {
                draw.AddRectFilled(min, max, ImGui.GetColorU32(TrainTheme.Color(ImGuiCol.ButtonHovered) with { W = 0.22f }), 4f * scale);
                draw.AddRect(min, max, TrainTheme.DragColor(0.90f), 4f * scale, ImDrawFlags.None, 1.5f * scale);
            }
            else if (activeDragId.HasValue && ImGui.IsMouseHoveringRect(min, max))
            {
                var after = ImGui.GetMousePos().X >= (min.X + max.X) * 0.5f;
                var lineX = after ? max.X + 3f * scale : min.X - 3f * scale;
                draw.AddLine(new Vector2(lineX, min.Y + 2f * scale), new Vector2(lineX, max.Y - 2f * scale),
                    TrainTheme.DragColor(0.95f), 2.5f * scale);
            }

            if (clicked && !_tabDrag.SuppressClick)
                clickedTab = tab;

            if (ImGui.IsItemHovered() && !_tabDrag.Dragging)
                ImGui.SetTooltip("点击切换 · 长按拖动可调整标签页顺序");
        }

        if (_tabDrag.Finish(_tabOrder, _tabBounds, scale))
            SaveTabOrderToConfig();

        if (clickedTab is { } nextTab)
        {
            _openedBySSAlert = false;
            SwitchTab(nextTab);
        }

        // Right-aligned live macro cancel indicator
        if (macroBusy())
        {
            var label = "取消发宏";
            var btnW = ImGui.CalcTextSize(label).X + 16f * scale;
            if (TryRightAlignSameLine(btnW, 8f * scale))
            {
                if (TrainTheme.Tinted(TrainTheme.Danger, 0.35f).Button(label, new Vector2(btnW, 0)))
                    cancelMacro();
            }
        }

        ImGui.Separator();
        DrawSharedCacheBar(scale);
    }

    private void DrawSharedCacheBar(float scale)
    {
        var summary = riftBucket.GetCacheSummary();
        var timerText = summary.HasTimers
            ? (summary.TimerWorldCount > 0 ? $"熊站计时 {summary.TimerWorldCount} 服" : "共享计时已缓存")
            : "尚未拉取计时";
        var ptText = summary.BearPointCount > 0
            ? $" · 熊站排点 {summary.BearPointCount}（单点 {summary.SingleLockedCount}）"
            : "";
        var nestText = summary.NestObsGroupCount > 0
            ? $" · 雀巢互补 {summary.NestObsGroupCount} 组"
            : "";
        var cdText = summary.CooldownSeconds > 0
            ? $" · 冷却 {FormatCooldownShort(summary.CooldownSeconds)}"
            : "";
        var pauseText = (summary.BearPaused, summary.NestPaused) switch
        {
            (true, true) => " · 熊站/雀巢限流退避中",
            (true, false) => " · 熊站限流退避中",
            (false, true) => " · 雀巢限流退避中",
            _ => ""
        };
        ImGui.TextDisabled($"共享缓存：{timerText}{ptText}{nestText}{cdText}{pauseText}");
    }

    private void DrawSpotTravelBanner(float scale)
    {
        if (!automation.SpotTravelActive) return;
        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.ChildBg, IsLightTheme
            ? new Vector4(0.89f, 0.96f, 0.92f, 0.96f)
            : new Vector4(0.10f, 0.26f, 0.19f, 0.88f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.22f, 0.74f, 0.46f, 0.90f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 6f) * scale);
        var h = MathF.Max(34f * scale, ImGui.GetFrameHeight() + 12f * scale);
        if (ImGui.BeginChild("##SpotTravelBanner", new Vector2(-1, h), true, ImGuiWindowFlags.NoScrollbar))
        {
            ImGui.AlignTextToFramePadding();
            var text = string.IsNullOrWhiteSpace(automation.SpotTravelStatus) ? "正在前往目标点位…" : automation.SpotTravelStatus;
            ImGui.TextColored(IsLightTheme ? new Vector4(0.08f, 0.46f, 0.26f, 1f) : new Vector4(0.54f, 0.95f, 0.68f, 1f), text);

            var stopText = "停止前往";
            var sw = ImGui.CalcTextSize(stopText).X + 16f * scale;
            RightAlignSameLine(sw, 8f * scale);
            if (TrainTheme.Tinted(TrainTheme.Danger, 0.40f).Button(stopText, new Vector2(sw, 0)))
                automation.CancelSpotTravel("已手动停止前往点位");
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
    }

    private void SwitchTab(PointCenterTab next)
    {
        if (_activeTab == next) return;
        _activeTab = next;
        _resizeForTab = next;
        OnTabActivated(next, currentWorld());
    }

    // ── Shared UI Primitives ───────────────────────────────────────────────

    /// <summary>Moves to the right edge of the current row after calling SameLine() first so avail is exact.</summary>
    private static void RightAlignSameLine(float itemWidth, float fallbackGap = 6f)
    {
        ImGui.SameLine(0, fallbackGap);
        var avail = ImGui.GetContentRegionAvail().X;
        if (avail > itemWidth)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - itemWidth);
    }

    /// <summary>Right-aligns on the current row only if there is enough remaining horizontal room.</summary>
    private static bool TryRightAlignSameLine(float itemWidth, float minGap = 8f)
    {
        var saved = ImGui.GetCursorPos();
        ImGui.SameLine(0, minGap);
        var avail = ImGui.GetContentRegionAvail().X;
        if (avail >= itemWidth)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - itemWidth);
            return true;
        }
        ImGui.SetCursorPos(saved);
        return false;
    }

    private static bool IsLightTheme => TrainTheme.NativeSurfaceActive && TrainTheme.NativeLightSurface;

    private static Vector4 CardBgColor => IsLightTheme
        ? new Vector4(0.95f, 0.96f, 0.98f, 0.92f)
        : TrainTheme.Color(ImGuiCol.ChildBg) with { W = MathF.Max(TrainTheme.Color(ImGuiCol.ChildBg).W, 0.52f) };

    private static Vector4 CardBorderColor => IsLightTheme
        ? new Vector4(0.62f, 0.64f, 0.68f, 0.65f)
        : TrainTheme.Color(ImGuiCol.Border) with { W = MathF.Max(TrainTheme.Color(ImGuiCol.Border).W, 0.38f) };

    private static Vector4 RowAltBgColor => IsLightTheme
        ? new Vector4(0.91f, 0.93f, 0.96f, 0.72f)
        : new Vector4(1f, 1f, 1f, 0.032f);

    private static Vector4 RowHoverBgColor => IsLightTheme
        ? new Vector4(0.84f, 0.90f, 0.98f, 0.85f)
        : TrainTheme.Color(ImGuiCol.HeaderHovered) with { W = 0.28f };

    private static Vector4 RowHairlineColor => IsLightTheme
        ? new Vector4(0.78f, 0.81f, 0.86f, 0.65f)
        : new Vector4(1f, 1f, 1f, 0.075f);

    private static Vector4 PointHeaderTint(bool multiWorld) => multiWorld
        ? (IsLightTheme ? new Vector4(0.90f, 0.97f, 0.93f, 0.96f) : new Vector4(0.10f, 0.24f, 0.17f, 0.72f))
        : (IsLightTheme ? new Vector4(0.93f, 0.95f, 0.98f, 0.96f) : new Vector4(0.14f, 0.17f, 0.22f, 0.62f));

    private static Vector4 MultiPointRowBg => IsLightTheme
        ? new Vector4(1.00f, 0.94f, 0.82f, 0.92f)
        : new Vector4(0.36f, 0.22f, 0.07f, 0.48f);

    private readonly Dictionary<uint, float> _autoCardHeights = new();
    private uint _activeAutoCardKey;
    private float _activeAutoCardScale = 1f;

    /// <summary>
    /// Bordered card child window that measures its exact rendered content height each frame
    /// keyed by ImGui.GetID(id) so every card fits snugly with zero clipping and zero excess padding.
    /// Supports an optional top semantic accent bar matching the MagicBucket minimal-linear template.
    /// </summary>
    private bool BeginAutoHeightCard(string id, float scale, Vector4? bgColor = null, Vector4? borderColor = null,
        Vector4? topAccent = null, float width = -1f)
    {
        var padY = 6f * scale;
        var style = ImGui.GetStyle();
        var fallbackH = padY * 2f + ImGui.GetFrameHeight() * 2.4f + style.ItemSpacing.Y * 3f + 8f * scale;
        var key = ImGui.GetID(id);
        var h = _autoCardHeights.TryGetValue(key, out var measured) && measured > 20f ? measured : fallbackH;

        _activeAutoCardKey = key;
        _activeAutoCardScale = scale;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, bgColor ?? CardBgColor);
        ImGui.PushStyleColor(ImGuiCol.Border, borderColor ?? CardBorderColor);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(9f * scale, padY));
        var visible = ImGui.BeginChild(id, new Vector2(width, h), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (visible && topAccent is { } accent)
        {
            var winPos = ImGui.GetWindowPos();
            var winW = ImGui.GetWindowSize().X;
            ImGui.GetWindowDrawList().AddRectFilled(
                new Vector2(winPos.X + 1f, winPos.Y),
                new Vector2(winPos.X + winW - 1f, winPos.Y + 2.5f * scale),
                ImGui.GetColorU32(accent), 2f * scale, ImDrawFlags.RoundCornersTop);
        }
        return visible;
    }

    private void EndAutoHeightCard()
    {
        if (_activeAutoCardKey != 0)
        {
            var padY = 6f * _activeAutoCardScale;
            var style = ImGui.GetStyle();
            var needed = ImGui.GetCursorPosY() - style.ItemSpacing.Y + padY + 4f * _activeAutoCardScale;
            if (needed > 24f && float.IsFinite(needed))
                _autoCardHeights[_activeAutoCardKey] = MathF.Ceiling(needed);
            _activeAutoCardKey = 0;
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
    }

    /// <summary>
    /// Draws a MagicBucket-style minimal-linear row backdrop (alternating tint, 3px left semantic stripe,
    /// bottom 1px hairline) and optional full-width hover/click target for popping open the game map.
    /// </summary>
    private static bool DrawLinearRowBackdrop(string id, int rowIndex, float width, float height, Vector4 stripeColor,
        float scale, bool warnHighlight = false, bool clickable = false, string? tooltip = null)
    {
        var pos = ImGui.GetCursorScreenPos();
        var max = pos + new Vector2(width, height);
        var draw = ImGui.GetWindowDrawList();

        var clicked = false;
        var hovered = false;
        if (clickable)
        {
            clicked = ImGui.InvisibleButton(id, new Vector2(width, height));
            hovered = ImGui.IsItemHovered();
            if (hovered && !string.IsNullOrEmpty(tooltip)) ImGui.SetTooltip(tooltip);
        }

        if (warnHighlight)
            draw.AddRectFilled(pos, max, ImGui.GetColorU32(MultiPointRowBg), 3f * scale);
        else if (hovered)
            draw.AddRectFilled(pos, max, ImGui.GetColorU32(RowHoverBgColor), 3f * scale);
        else if (rowIndex % 2 == 1)
            draw.AddRectFilled(pos, max, ImGui.GetColorU32(RowAltBgColor), 3f * scale);

        draw.AddRectFilled(
            new Vector2(pos.X, pos.Y + 3f * scale),
            new Vector2(pos.X + 3f * scale, max.Y - 3f * scale),
            ImGui.GetColorU32(stripeColor), 1.5f * scale);

        if (rowIndex >= 0)
            draw.AddLine(new Vector2(pos.X + 6f * scale, max.Y), new Vector2(max.X - 4f * scale, max.Y),
                ImGui.GetColorU32(RowHairlineColor), 1f);

        ImGui.SetCursorScreenPos(pos);
        return clicked;
    }

    /// <summary>
    /// Draws a clickable point-card header strip: green circular #ID dot, bold (X, Y) coords,
    /// optional "×N服共用" pill, and clicking anywhere on the left label pops open the game map with a flag.
    /// </summary>
    private static bool DrawPointHeaderLeft(string id, int pointId, float x, float y, int worldCount,
        float maxLeftWidth, Vector4 dotColor, float scale, string? subtitle = null)
    {
        var pos = ImGui.GetCursorScreenPos();
        var lineH = MathF.Max(ImGui.GetFrameHeight(), 22f * scale);
        var draw = ImGui.GetWindowDrawList();

        var clicked = ImGui.InvisibleButton(id, new Vector2(MathF.Max(40f * scale, maxLeftWidth), lineH));
        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            draw.AddRectFilled(pos, pos + new Vector2(MathF.Max(40f * scale, maxLeftWidth), lineH),
                ImGui.GetColorU32(RowHoverBgColor), 4f * scale);
            ImGui.SetTooltip($"点击弹出游戏地图并在 #{pointId} ({x:0.00}, {y:0.00}) 插红旗");
        }

        var r = 8.4f * scale;
        var cy = pos.Y + lineH * 0.5f;
        var cx = pos.X + r + 2f * scale;
        draw.AddCircleFilled(new Vector2(cx, cy), r, ImGui.GetColorU32(dotColor));
        draw.AddCircle(new Vector2(cx, cy), r, ImGui.GetColorU32(Vector4.One), 0, 1.2f * scale);
        var idStr = pointId.ToString();
        var idSz = ImGui.CalcTextSize(idStr);
        draw.AddText(new Vector2(cx - idSz.X * 0.5f, cy - idSz.Y * 0.5f), ImGui.GetColorU32(Vector4.One), idStr);

        var tx = cx + r + 6f * scale;
        var coordText = string.IsNullOrEmpty(subtitle) ? $"({x:0.00}, {y:0.00})" : $"{subtitle} ({x:0.00}, {y:0.00})";
        var coordSz = ImGui.CalcTextSize(coordText);
        var coordCol = IsLightTheme ? new Vector4(0.10f, 0.14f, 0.20f, 1f) : Vector4.One;
        draw.AddText(new Vector2(tx, cy - coordSz.Y * 0.5f), ImGui.GetColorU32(coordCol), coordText);
        tx += coordSz.X + 6f * scale;

        if (worldCount >= 2 && tx + 54f * scale < pos.X + maxLeftWidth)
        {
            var tag = $"×{worldCount}服共用";
            var tagSz = ImGui.CalcTextSize(tag);
            var pad = new Vector2(5f, 1.5f) * scale;
            var box = tagSz + pad * 2f;
            var bMin = new Vector2(tx, cy - box.Y * 0.5f);
            var bBg = IsLightTheme ? new Vector4(0.86f, 0.99f, 0.91f, 1f) : new Vector4(0.10f, 0.36f, 0.22f, 0.90f);
            var bFg = IsLightTheme ? new Vector4(0.08f, 0.50f, 0.24f, 1f) : new Vector4(0.56f, 0.96f, 0.72f, 1f);
            draw.AddRectFilled(bMin, bMin + box, ImGui.GetColorU32(bBg), 3.5f * scale);
            draw.AddText(bMin + pad, ImGui.GetColorU32(bFg), tag);
        }

        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(MathF.Max(40f * scale, maxLeftWidth), lineH));
        return clicked;
    }

    /// <summary>
    /// Draws a crisp thin progress bar + percentage label inspired by the MagicBucket triggerable card.
    /// </summary>
    private static void DrawThinSlotBar(float fraction, string label, Vector4 accent, float barW, float totalW, float scale)
    {
        var pos = ImGui.GetCursorScreenPos();
        var h = MathF.Max(ImGui.GetTextLineHeight() + 2f * scale, 18f * scale);
        var draw = ImGui.GetWindowDrawList();
        var cy = pos.Y + h * 0.5f;

        var trackBg = IsLightTheme ? new Vector4(0.86f, 0.89f, 0.93f, 0.95f) : new Vector4(0.16f, 0.19f, 0.24f, 0.90f);
        var barH = 5.5f * scale;
        var bMin = new Vector2(pos.X, cy - barH * 0.5f);
        var bMax = new Vector2(pos.X + barW, cy + barH * 0.5f);
        draw.AddRectFilled(bMin, bMax, ImGui.GetColorU32(trackBg), barH * 0.5f);

        var f = Math.Clamp(fraction, 0f, 1f);
        if (f > 0.005f)
            draw.AddRectFilled(bMin, new Vector2(bMin.X + MathF.Max(barH, barW * f), bMax.Y), ImGui.GetColorU32(accent), barH * 0.5f);

        var txtSz = ImGui.CalcTextSize(label);
        draw.AddText(new Vector2(pos.X + barW + 6f * scale, cy - txtSz.Y * 0.5f), ImGui.GetColorU32(accent), label);
        ImGui.Dummy(new Vector2(MathF.Max(totalW, barW + 6f * scale + txtSz.X), h));
    }

    private static void DrawMultiPointStrip(string summary, string tooltip, float scale)
    {
        var pos = ImGui.GetCursorScreenPos();
        var availW = ImGui.GetContentRegionAvail().X;
        var h = 28f * scale;
        var max = pos + new Vector2(availW, h);
        var draw = ImGui.GetWindowDrawList();
        var bg = IsLightTheme ? new Vector4(1.00f, 0.95f, 0.84f, 0.96f) : new Vector4(0.32f, 0.21f, 0.08f, 0.72f);
        var border = new Vector4(0.88f, 0.56f, 0.16f, 0.82f);
        var ink = IsLightTheme ? new Vector4(0.62f, 0.30f, 0.04f, 1f) : new Vector4(1.00f, 0.82f, 0.42f, 1f);

        draw.AddRectFilled(pos, max, ImGui.GetColorU32(bg), 5f * scale);
        draw.AddRect(pos, max, ImGui.GetColorU32(border), 5f * scale, ImDrawFlags.None, 1f);
        draw.AddRectFilled(new Vector2(pos.X + 1.5f, pos.Y + 5f * scale), new Vector2(pos.X + 4.5f * scale, max.Y - 5f * scale),
            ImGui.GetColorU32(border), 2f * scale);

        var textY = pos.Y + (h - ImGui.GetTextLineHeight()) * 0.5f;
        draw.AddText(new Vector2(pos.X + 12f * scale, textY), ImGui.GetColorU32(ink), summary);
        ImGui.InvisibleButton("##MultiPtStrip", new Vector2(availW, h));
        if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(tooltip)) ImGui.SetTooltip(tooltip);
    }

    private static bool ShouldUseTwoColumns(float availW, int count, float scale) =>
        count >= 2 && availW >= 700f * scale;

    private static readonly Vector4 CoolingAccentColor = new(0.36f, 0.58f, 0.84f, 1f);
    private static readonly Vector4 CoolingBadgeBgColor = new(0.28f, 0.44f, 0.66f, 0.88f);

    private static Vector4 ProgressColor(int percent, bool forced)
    {
        if (forced || percent >= 100) return new Vector4(0.90f, 0.34f, 0.32f, 1f);
        if (percent >= 80) return new Vector4(0.94f, 0.56f, 0.24f, 1f);
        if (percent >= 50) return new Vector4(0.90f, 0.72f, 0.26f, 1f);
        return new Vector4(0.24f, 0.76f, 0.48f, 1f);
    }

    private string ResolveDcForWorld(string worldName, uint worldId = 0)
    {
        var dc = AfkSpotClient.ResolveDataCenter(worldName);
        if (dc.Length > 0) return dc;
        return worldId != 0 ? catalog.CurrentGroup(worldId) : "";
    }

    private static string FormatOpenClockShort(DateTimeOffset opensAt, DateTimeOffset now)
    {
        var day = KirlirgerClient.FormatDayTag(opensAt, now);
        return $"{day} {opensAt.ToLocalTime():HH:mm}";
    }

    private bool IsSpotInSRank(uint worldId, uint mobId, uint instance, uint territoryId)
    {
        if (worldId == 0 || mobId == 0) return false;
        var list = sRankManager.GetTrainRecords(worldId);
        for (int i = 0; i < list.Count; i++)
        {
            var m = list[i];
            if (!m.Dead && m.MobID == mobId && m.Instance == instance && m.TerritoryID == territoryId)
                return true;
        }
        return false;
    }

    private string AddSpotToSRank(
        uint worldId, string worldName, uint instance,
        uint mobId, string fallbackName, uint territoryId, uint mapId, string mapName,
        float x, float y, bool isPreRecorded = false, int? triggerPercent = null)
    {
        var wid = worldId != 0 ? worldId : TryResolveWorldId(worldName);
        if (wid == 0)
            return $"未找到服务器「{worldName}」的 ID，无法加入 S 车。";
        var dc = ResolveDcForWorld(worldName, wid);
        var mob = new HuntTrainMob(fallbackName, mobId, territoryId, mapId, instance, mapName,
            new Vector2(x, y), DateTime.UtcNow, worldId: wid, worldName: worldName, dataCenterName: dc)
        {
            IsPreRecordedPoint = isPreRecorded,
            PointTriggerPercent = isPreRecorded ? triggerPercent : null,
        };
        var res = sRankManager.AddManualLiveMob(mob);
        var label = FormatWorldLine(worldName, instance);
        return res switch
        {
            RelayRecordResult.Added => isPreRecorded
                ? $"已预录加入 S 车：{label} · {mob.Name} ({x:0.0}, {y:0.0})"
                : $"已加入 S 车：{label} · {mob.Name} ({x:0.0}, {y:0.0})",
            RelayRecordResult.Updated => $"已更新 S 车记录：{label} · {mob.Name} ({x:0.0}, {y:0.0})",
            _ => string.IsNullOrWhiteSpace(sRankManager.ActionError) ? "加入 S 车失败，请稍后重试。" : $"加入 S 车失败：{sRankManager.ActionError}"
        };
    }

    private string FocusSpotInSRank(uint worldId, string worldName, uint instance, uint mobId, string fallbackName, uint territoryId)
    {
        if (FocusSTrainRecord != null && FocusSTrainRecord(worldId, mobId, instance, territoryId))
            return $"已在 S 车定位：{FormatWorldLine(worldName, instance)} · {fallbackName}";
        return "未能定位到该 S 车记录，可能已被清理或标死。";
    }

    private bool DrawAddToSTrainSmallButton(string idSuffix, bool alreadyInS)
    {
        if (alreadyInS)
        {
            var btn = new Vector4(0.16f, 0.56f, 0.36f, 0.90f);
            ImGui.PushStyleColor(ImGuiCol.Button, btn);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, btn with { W = 1f });
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.12f, 0.46f, 0.30f, 1f));
        }
        var clicked = ImGui.SmallButton($"{(alreadyInS ? "已入S" : "+S车")}##{idSuffix}");
        if (alreadyInS) ImGui.PopStyleColor(3);
        return clicked;
    }

    private static Vector4 DcBadgeColor(string dc) => dc switch
    {
        "豆豆柴" => new Vector4(0.06f, 0.54f, 0.80f, 1f),
        "猫小胖" => new Vector4(0.36f, 0.34f, 0.86f, 1f),
        "陆行鸟" => new Vector4(0.84f, 0.50f, 0.08f, 1f),
        "莫古力" => new Vector4(0.82f, 0.20f, 0.48f, 1f),
        _ => new Vector4(0.45f, 0.48f, 0.54f, 1f),
    };

    private static void DrawBadge(string text, Vector4 bgColor, Vector4? textColor, float scale)
    {
        var pad = new Vector2(6f, 2f) * scale;
        var textSize = ImGui.CalcTextSize(text);
        var size = textSize + pad * 2f;
        var pos = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + size, ImGui.GetColorU32(bgColor), 4f * scale);
        var fg = textColor ?? Vector4.One;
        draw.AddText(pos + pad, ImGui.GetColorU32(fg), text);
        ImGui.Dummy(size);
    }

    private static void DrawProgressPill(string label, float fraction, Vector4 accent, float width, float scale)
    {
        var textSize = ImGui.CalcTextSize(label);
        var h = MathF.Max(textSize.Y + 4f * scale, 18f * scale);
        var w = MathF.Max(width, textSize.X + 12f * scale);
        var pos = ImGui.GetCursorScreenPos();
        var max = pos + new Vector2(w, h);
        var draw = ImGui.GetWindowDrawList();

        var trackBg = IsLightTheme
            ? new Vector4(0.82f, 0.84f, 0.88f, 0.90f)
            : new Vector4(0.14f, 0.16f, 0.20f, 0.88f);
        draw.AddRectFilled(pos, max, ImGui.GetColorU32(trackBg), 4f * scale);

        var clamped = Math.Clamp(fraction, 0f, 1f);
        if (clamped > 0.001f)
        {
            var fillColor = accent with { W = IsLightTheme ? 0.36f : 0.42f };
            draw.AddRectFilled(pos, new Vector2(pos.X + w * clamped, max.Y), ImGui.GetColorU32(fillColor), 4f * scale);
            // Crisp bottom bar
            draw.AddRectFilled(new Vector2(pos.X, max.Y - 2f * scale), new Vector2(pos.X + w * clamped, max.Y),
                ImGui.GetColorU32(accent), 1f * scale);
        }

        draw.AddRect(pos, max, ImGui.GetColorU32(accent with { W = 0.55f }), 4f * scale, ImDrawFlags.None, 1f);
        var txtColor = IsLightTheme ? new Vector4(0.16f, 0.14f, 0.12f, 1f) : Vector4.One;
        var tx = pos.X + (w - textSize.X) * 0.5f;
        var ty = pos.Y + (h - textSize.Y) * 0.5f;
        draw.AddText(new Vector2(tx, ty), ImGui.GetColorU32(txtColor), label);
        ImGui.Dummy(new Vector2(w, h));
    }

    private static void DrawThinProgressBar(float fraction, Vector4 accent, float height, float scale)
    {
        var avail = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();
        var max = pos + new Vector2(avail, height);
        var draw = ImGui.GetWindowDrawList();
        var track = IsLightTheme
            ? new Vector4(0.80f, 0.82f, 0.86f, 0.85f)
            : new Vector4(0.16f, 0.19f, 0.25f, 0.85f);
        draw.AddRectFilled(pos, max, ImGui.GetColorU32(track), height * 0.5f);
        var f = Math.Clamp(fraction, 0f, 1f);
        if (f > 0.001f)
            draw.AddRectFilled(pos, new Vector2(pos.X + avail * f, max.Y), ImGui.GetColorU32(accent), height * 0.5f);
        ImGui.Dummy(new Vector2(avail, height));
    }

    private uint TryResolveWorldId(string worldName)
    {
        if (_worldNameToId.TryGetValue(worldName, out var id)) return id;
        foreach (var w in catalog.Worlds)
        {
            if (string.Equals(w.WorldName, worldName, StringComparison.Ordinal))
            {
                _worldNameToId[worldName] = w.WorldID;
                return w.WorldID;
            }
        }
        return 0;
    }

    public void Dispose()
    {
        CancelRiftRequest();
        CancelAfkRequest();
        CancelKirlirgerRequest();
    }
}
