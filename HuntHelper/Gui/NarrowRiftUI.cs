using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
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
        (uint)PointCenterTab.Kirlirger,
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

    private readonly Dictionary<string, ISharedImmediateTexture?> _gameMapTextures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, uint> _worldNameToId = new(StringComparer.Ordinal);
    private readonly HashSet<int> _activePointIds = new();
    internal Func<uint, uint, uint, uint, bool>? FocusSTrainRecord { get; set; }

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
            _tabOrder.AddRange(config.PointCenterTabOrder);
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
        if (_open && toggleIfSameOpen && _activeTab == tab)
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
            EnsureAfkFresh();
        }
        else if (tab == PointCenterTab.Kirlirger)
        {
            EnsureKirlirgerFresh();
        }
        else if (tab == PointCenterTab.SSMinion)
        {
            _ssFollowCurrentZone = true;
            var cur = currentTerritory();
            _ssSelectedTerritory = SSMinionCatalog.TryGetZone(cur, out _) ? cur : 0u;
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

        PollRiftTask();
        PollAfkTask();
        PollKirlirgerTask();

        var viewport = ImGui.GetMainViewport();
        var scale = ImGuiHelpers.GlobalScale;
        if ((viewport.Flags & ImGuiViewportFlags.Minimized) != 0 || viewport.WorkSize.X < 200 || viewport.WorkSize.Y < 200)
            return;

        using var surface = TrainTheme.NativeSurface(scale);
        using var polish = TrainTheme.Polish(scale);

        var minSize = new Vector2(680f * scale, 520f * scale);
        var maxSize = Vector2.Max(minSize, viewport.WorkSize - new Vector2(36f * scale));
        ImGui.SetNextWindowSizeConstraints(minSize, maxSize);

        var desiredSize = new Vector2(860f * scale, 640f * scale);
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
                case PointCenterTab.Kirlirger:
                    DrawKirlirgerTab(scale);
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
                PointCenterTab.Kirlirger => "奥山奇里格###PCTab2",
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

        // Right-aligned live macro/travel indicator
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
        else
        {
            var hint = _activeTab switch
            {
                PointCenterTab.Rift => "天外天垓 · 熊站优先 / 雀巢合验",
                PointCenterTab.Afk => "国服挂机 S 怪 · 熊站优先 / 雀巢合验",
                PointCenterTab.Kirlirger => "奥阔帕恰山 · 新月薄雾窗口",
                _ => "5.0 ~ 7.0 SS 前置与本体位置播报",
            };
            var hintW = ImGui.CalcTextSize(hint).X;
            if (TryRightAlignSameLine(hintW, 12f * scale))
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled(hint);
            }
        }

        ImGui.Separator();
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

    private readonly Dictionary<uint, float> _autoCardHeights = new();
    private uint _activeAutoCardKey;
    private float _activeAutoCardScale = 1f;

    /// <summary>
    /// Bordered card child window that measures its exact rendered content height each frame
    /// keyed by ImGui.GetID(id) (which includes the active PushID scope) so every card fits
    /// snugly with zero clipping and zero excess padding at any font size or DPI scale.
    /// Pair with <see cref="EndAutoHeightCard"/>.
    /// </summary>
    private bool BeginAutoHeightCard(string id, float scale, Vector4? bgColor = null, Vector4? borderColor = null)
    {
        var padY = 7f * scale;
        var style = ImGui.GetStyle();
        var fallbackH = padY * 2f + ImGui.GetFrameHeight() * 2.4f + style.ItemSpacing.Y * 3f + 8f * scale;
        var key = ImGui.GetID(id);
        var h = _autoCardHeights.TryGetValue(key, out var measured) && measured > 20f ? measured : fallbackH;

        _activeAutoCardKey = key;
        _activeAutoCardScale = scale;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, bgColor ?? CardBgColor);
        ImGui.PushStyleColor(ImGuiCol.Border, borderColor ?? CardBorderColor);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(9f * scale, padY));
        return ImGui.BeginChild(id, new Vector2(-1, h), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
    }

    private void EndAutoHeightCard()
    {
        if (_activeAutoCardKey != 0)
        {
            var padY = 7f * _activeAutoCardScale;
            var style = ImGui.GetStyle();
            // ImGui.GetCursorPosY() includes top WindowPadding and trailing ItemSpacing.Y after the last item.
            var needed = ImGui.GetCursorPosY() - style.ItemSpacing.Y + padY + 4f * _activeAutoCardScale;
            if (needed > 24f && float.IsFinite(needed))
                _autoCardHeights[_activeAutoCardKey] = MathF.Ceiling(needed);
            _activeAutoCardKey = 0;
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
    }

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

    private static Vector2 SpotToScreen(Vector2 origin, float side, float gridDim, float x, float y) =>
        origin + new Vector2((x - 1f) / gridDim * side, (y - 1f) / gridDim * side);

    private (Vector2 Origin, ImDrawListPtr Draw, bool Hovered, Vector2 Mouse) BeginSpotMapCanvas(
        string canvasId, uint territoryId, float side, float gridDim, float scale)
    {
        var origin = ImGui.GetCursorScreenPos();
        var size = new Vector2(side, side);
        var draw = ImGui.GetWindowDrawList();
        var wrap = TryGetMapTexture(territoryId);
        if (wrap != null)
            draw.AddImageRounded(wrap.Handle, origin, origin + size, Vector2.Zero, Vector2.One, 0xFFFFFFFF, 6f * scale);
        else
            DrawFallbackMapGrid(draw, origin, size, gridDim, scale);
        draw.AddRect(origin, origin + size, ImGui.GetColorU32(CardBorderColor), 6f * scale, ImDrawFlags.None, 1.2f);
        ImGui.InvisibleButton(canvasId, size);
        return (origin, draw, ImGui.IsItemHovered(), ImGui.GetMousePos());
    }

    private void DrawInactiveCandidateDots(
        ImDrawListPtr draw, Vector2 origin, float side, float gridDim,
        IReadOnlyList<AfkSpotPointCoord> allPoints, float scale)
    {
        var inactiveFill = ImGui.GetColorU32(new Vector4(0.18f, 0.22f, 0.28f, 0.42f));
        var inactiveRing = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.35f));
        for (int i = 0; i < allPoints.Count; i++)
        {
            var pt = allPoints[i];
            if (_activePointIds.Contains(pt.Id)) continue;
            var c = SpotToScreen(origin, side, gridDim, pt.X, pt.Y);
            draw.AddCircleFilled(c, 3.2f * scale, inactiveFill);
            draw.AddCircle(c, 3.2f * scale, inactiveRing, 0, 1f);
        }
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

    private IDalamudTextureWrap? TryGetMapTexture(uint territoryId)
    {
        var (_, _, texPath) = ssMinion.GetZoneMeta(territoryId);
        if (!string.IsNullOrWhiteSpace(texPath))
        {
            if (!_gameMapTextures.TryGetValue(texPath, out var shared))
            {
                try { shared = Plugin.TextureProvider.GetFromGame(texPath); }
                catch { shared = null; }
                _gameMapTextures[texPath] = shared;
            }
            var wrap = shared?.GetWrapOrDefault();
            if (wrap != null) return wrap;
        }
        return automation.GetPreviewMapImage(territoryId);
    }

    private static void DrawFallbackMapGrid(ImDrawListPtr draw, Vector2 min, Vector2 size, float gridDim, float scale)
    {
        var bg = IsLightTheme ? new Vector4(0.92f, 0.90f, 0.84f, 1f) : new Vector4(0.12f, 0.14f, 0.18f, 1f);
        var line = IsLightTheme ? new Vector4(0.74f, 0.71f, 0.64f, 0.55f) : new Vector4(0.28f, 0.32f, 0.40f, 0.45f);
        var textCol = IsLightTheme ? new Vector4(0.45f, 0.42f, 0.36f, 0.85f) : new Vector4(0.55f, 0.60f, 0.70f, 0.75f);
        draw.AddRectFilled(min, min + size, ImGui.GetColorU32(bg), 6f * scale);
        for (int g = 5; g < gridDim; g += 5)
        {
            var t = (g - 1f) / gridDim;
            var x = min.X + t * size.X;
            var y = min.Y + t * size.Y;
            draw.AddLine(new Vector2(x, min.Y), new Vector2(x, min.Y + size.Y), ImGui.GetColorU32(line), 1f);
            draw.AddLine(new Vector2(min.X, y), new Vector2(min.X + size.X, y), ImGui.GetColorU32(line), 1f);
            draw.AddText(new Vector2(x + 2f, min.Y + 2f), ImGui.GetColorU32(textCol), g.ToString());
            draw.AddText(new Vector2(min.X + 2f, y + 2f), ImGui.GetColorU32(textCol), g.ToString());
        }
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
