using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.BaseTypes;
using KamiToolKit.Classes;
using KamiToolKit.Enums;
using KamiToolKit.Nodes;

namespace HuntHelper.Gui.Native;

/// <summary>
/// FFXIV native A/S train window styled after Teleport / Duty Finder (Scheme 1):
/// TabButtonA world tabs, ListB framed roster table with header bar, subtle alternating
/// rows and golden selection shimmer, compact ButtonB row actions with clear disabled alpha,
/// title-bar gear button for pure native settings, and floating ListB More/Context menus.
/// </summary>
internal sealed partial class NativeTrainWindow : NativePersistentAddon
{
    private sealed class Item
    {
        internal required ColorImageNode RowBg;
        internal required ColorImageNode RowAccent;
        internal required ColorImageNode RowRule;
        internal required NativeTrainText Name;
        internal required NativeTrainText Map;
        internal NativeTrainText? Trigger;
        private ColorImageNode[]? triggerIcon;

        // Use the same native tinted shapes as the title lock, so the person
        // marker is available even with fonts that have no matching glyph.
        private static readonly (int Width, int Top, int Height)[] IconParts =
            [(4, 0, 1), (6, 1, 4), (4, 5, 1), (8, 8, 1), (12, 9, 1), (14, 10, 4)];
        internal void ShowTriggerIcon(Vector4 color)
        {
            if (Trigger == null) return;
            if (triggerIcon == null)
            {
                triggerIcon = new ColorImageNode[IconParts.Length];
                for (var i = 0; i < triggerIcon.Length; i++)
                {
                    var part = IconParts[i];
                    var node = new ColorImageNode { Size = new(part.Width, part.Height) };
                    node.AttachNode(Trigger);
                    triggerIcon[i] = node;
                }
            }
            var top = MathF.Floor((Trigger.Height - 14) / 2);
            for (var i = 0; i < triggerIcon.Length; i++)
            {
                var part = IconParts[i];
                triggerIcon[i].Position = new((Trigger.Width - part.Width) / 2, top + part.Top);
                triggerIcon[i].Color = color;
            }
        }

        internal TextNode? World;
        internal required TextButtonNode Teleport;
        internal required TextButtonNode Move;
        internal required TextButtonNode Coordinates;
        internal required CheckboxNode Dead;
        internal NativeTrainRow? Row;
        internal string? GroupKey;
        internal bool Header;
        internal bool Binding;
        internal void Hide()
        {
            RowBg.IsVisible = RowAccent.IsVisible = RowRule.IsVisible = false;
            Name.IsVisible = Map.IsVisible = Teleport.IsVisible = Move.IsVisible = Coordinates.IsVisible = Dead.IsVisible = false;
            if (Trigger != null) Trigger.IsVisible = false;
            if (World != null) World.IsVisible = false;
            Row = null; GroupKey = null;
        }
    }

    private sealed class RosterHeader
    {
        private readonly ResNode root = new();
        private readonly ColorImageNode bg = new();
        private readonly TextNode name, world, map, actions, dead;

        internal RosterHeader(NodeBase parent)
        {
            root.AttachNode(parent);
            bg.AttachNode(root);
            name = NativeUiStyle.Label(root, "怪物", 11);
            world = NativeUiStyle.Label(root, "区服", 11);
            map = NativeUiStyle.Label(root, "地点", 11);
            actions = NativeUiStyle.Label(root, "操作", 11);
            dead = NativeUiStyle.Label(root, "亡", 11, AlignmentType.Center);
        }

        internal float Arrange(NativeTrainRowLayout row, float x, float y, float width, bool visible)
        {
            root.IsVisible = visible;
            if (!visible) return 0;
            const float height = 22f;
            NativeUiStyle.Place(root, x, y, width, height);
            bg.Position = Vector2.Zero;
            bg.Size = new(width, height);
            bg.Color = NativeUiStyle.TableHeaderBackdrop();
            var fg = NativeUiStyle.TableHeaderText();
            name.TextColor = world.TextColor = map.TextColor = actions.TextColor = dead.TextColor = fg;
            world.IsVisible = row.ShowWorld;
            map.IsVisible = !row.Stacked;
            NativeUiStyle.Place(name, 8, 2, MathF.Max(32, row.NameWidth - 4), 18);
            if (row.ShowWorld) NativeUiStyle.Place(world, row.WorldX + 2, 2, row.WorldWidth, 18);
            if (!row.Stacked) NativeUiStyle.Place(map, row.MapX + 6, 2, row.MapWidth, 18);
            NativeUiStyle.Place(actions, row.ActionX + 2, 2, MathF.Max(46, row.ActionStep * 3 - 4), 18);
            NativeUiStyle.Place(dead, row.Width - 28, 2, 24, 18);
            return height;
        }
    }

    private readonly Action<NativeTrainRequest> dispatch;
    private readonly Action<Vector2> saveSize;
    private readonly List<TabBarRadioButtonNode> worldTabs = new();
    private readonly List<TextButtonNode> versionButtons = new();
    private readonly List<Item> items = new();
    private readonly HashSet<string> collapsed = new();
    private readonly Dictionary<NodeBase, string> tabKeys = new();
    private NativeTrainSnapshot? snapshot, lastLaidOutSnapshot;
    // Only the immutable row crosses into DrawUI. Native node pointers stay on the framework tick.
    internal volatile NativeTrainRow? HoveredRecord;
    private ResNode? body;
    private NativeUiStyle.NativeListFrame? listFrame;
    private RosterHeader? rosterHeader;
    private ScrollingNode<ResNode>? scroll;
    private HorizontalLineNode? toolbarRule, worldTabRule, footerRule;
    private TabBarRadioButtonNode? allWorldsTab;
    private TextNode? footer, footerRight, emptyTitle, emptyHint;
    private TextButtonNode? finder, huntMap, recording, functions, more;
    private TextureButtonNode? resize;
    private bool setup, dragDone;
    private int layoutThemeGen = -1;
    private readonly NativePressGesture press = new();
    private NodeBase? pressNode;
    private Item? pressedRow;
    private static readonly string BuildVersion = typeof(NativeTrainWindow).Assembly.GetName().Version?.ToString() ?? "";
    private ViewportEventListener? pointer;
    private Vector2 startMouse, startSize, lastSize;
    private string dragKind = "", dragKey = "";
    private uint dragWorld;
    private long suppressClickUntil;
    private ResNode? contextPanel;
    private NativeUiStyle.NativeListFrame? contextFrame;
    private ColorImageNode? dropCue, currentStation;
    private readonly List<TextButtonNode> contextButtons = new();
    private ViewportEventListener? contextPointer;
    private bool contextClosePending;
    private long contextOpenedAt;
    private Vector2 pointerPosition;
    private long lastAutoScroll;
    private float autoScrollRemainder;

    internal NativeTrainWindow(Action<NativeTrainRequest> dispatch, Action<Vector2> saveSize, Func<uint> interactiveWorld)
        : base(() => dispatch(new(NativeTrainAction.Close)), interactiveWorld)
    { this.dispatch = dispatch; this.saveSize = saveSize; }

    internal void Apply(NativeTrainSnapshot value, int themeGen = 0)
    {
        if (pointer != null && dragKind == "row" && snapshot != null && !snapshot.SameRowOrder(value)) EndPointer();
        var prev = snapshot;
        snapshot = value;
        if (!setup) return;
        if (pointer != null)
        {
            if (prev?.NearbyPlayersText != value.NearbyPlayersText || prev?.QueueEstimateText != value.QueueEstimateText) UpdateSubtitle(value);
            return;
        }
        if (lastLaidOutSnapshot != null && lastLaidOutSnapshot.ContentEquals(value) && Size == lastSize && layoutThemeGen == themeGen) return;
        layoutThemeGen = themeGen;
        Layout();
    }

    private void Send(NativeTrainAction action, string key = "", bool value = false)
    {
        if (snapshot != null && Environment.TickCount64 >= suppressClickUntil)
            dispatch(new(action, snapshot.World, key, Value: value));
    }

    private void UpdateSubtitle(NativeTrainSnapshot snap)
    {
        var count = snap.Rows.Count(r => !r.Missing);
        var parts = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(snap.CurrentWorld)) parts.Add(snap.CurrentWorld);
        if (!string.IsNullOrWhiteSpace(snap.NearbyPlayersText)) parts.Add(snap.NearbyPlayersText);
        if (snap.Rank == "S" && !string.IsNullOrWhiteSpace(snap.QueueEstimateText)) parts.Add(snap.QueueEstimateText);
        parts.Add($"已录入 {count}");
        SetWindowSubtitle(string.Join(" · ", parts));
    }

    protected override unsafe void OnSetup(AtkUnitBase* addon, Span<AtkValue> values)
    {
        base.OnSetup(addon, values);
        worldTabs.Clear(); versionButtons.Clear(); items.Clear(); tabKeys.Clear();
        body = new ResNode(); body.AttachNode(this);

        finder = NativeUiStyle.Button(body, "找怪", () =>
        {
            if (snapshot?.Rank == "S")
                Send(snapshot.Moving && !snapshot.Patrol ? NativeTrainAction.StopMovement : NativeTrainAction.NarrowRift);
            else Send(NativeTrainAction.Finder);
        });
        huntMap = NativeUiStyle.Button(body, "地图", () => Send(NativeTrainAction.ToggleHuntMap));
        huntMap.TextTooltip = "单击打开或关闭狩猎地图（/hh）";
        recording = NativeUiStyle.Button(body, "开始录制", () => Send(NativeTrainAction.Recording));
        recording.AddEvent(AtkEventType.MouseDown, (_, _, _, _, data) =>
        {
            if (data != null && data->MouseData.ButtonId == 1 &&
                (snapshot is { Rank: "A", Patrol: false, Verifying: false } || snapshot is { Rank: "S", Recording: true }))
                Send(NativeTrainAction.Recording, value: true);
        });
        functions = NativeUiStyle.Button(body, "功能", () => Send(NativeTrainAction.Macros));
        more = NativeUiStyle.Button(body, "更多", OpenMoreMenu);
        more.TextTooltip = "打开导入、导出、备份撤销、清理与工具菜单";

        var sRank = snapshot?.Rank == "S";
        if (sRank)
        {
            leaderToggle = NativeUiStyle.Button(body, "带车", () => Send(NativeTrainAction.LeaderToggle));
            leaderToggle.TextTooltip = "展开或收起 S 车带车模式";
            sHeader = new NativeScrollViewport { AutoHideScrollBar = true, ScrollSpeed = 32 };
            sHeader.AttachNode(body);
        }

        toolbarRule = NativeUiStyle.Divider(body);
        var header = sHeader?.ContentNode ?? body;

        allWorldsTab = NativeUiStyle.Tab(header, "全部", () => Send(NativeTrainAction.AllWorlds));
        allWorldsTab.TextTooltip = sRank
            ? "查看全部 S 怪，长按怪名可跨服调整车序；右键筛选 7S / 6S / 5S / 65S / 432S / 狭缝 / 奥山 / 预录点位S"
            : "按服务器标签顺序查看全部已录入的 A 怪；右键筛选 7A / 6A / 5A / 4A / 65A / 其他";
        unsafe
        {
            allWorldsTab.AddEvent(AtkEventType.MouseDown, (_, _, _, _, data) =>
            {
                if (data != null && data->MouseData.ButtonId == 1 && snapshot?.SAllFilters is { Count: > 0 } filters)
                    ShowContext(new(data->MouseData.PosX, data->MouseData.PosY), NativeTrainMenus.SAllFilter(snapshot.World, filters));
            });
        }
        worldTabRule = NativeUiStyle.Divider(header);

        if (sHeader != null)
            allWorldsTab.AddLinkedEvent(sHeader.ScrollBarNode, 5, AtkEventType.MouseWheel);

        listFrame = new NativeUiStyle.NativeListFrame(body);
        rosterHeader = new RosterHeader(body);
        scroll = new ScrollingNode<ResNode> { AutoHideScrollBar = true, ScrollSpeed = 34 };
        scroll.AttachNode(body);

        if (sHeader != null)
        {
            currentStation = new ColorImageNode { IsVisible = false };
            currentStation.AttachNode(scroll.ContentNode);
        }

        emptyTitle = NativeUiStyle.Label(scroll.ContentNode, sRank ? "暂无 S 怪记录" : "暂无记录", 13, AlignmentType.Center, ellipsis: false);
        emptyHint = NativeUiStyle.Label(scroll.ContentNode, sRank ? "点击「开始录制」记录 S 怪或 Sonar 定位" : "点击「开始录制」或「找怪」自动巡逻", 12, AlignmentType.Center, ellipsis: false);

        footerRule = NativeUiStyle.Divider(body);
        footer = NativeUiStyle.Label(body, "", 12);
        footer.AddTextFlags(TextFlags.MultiLine);
        footerRight = NativeUiStyle.Label(body, "", 12, AlignmentType.Right);

        resize = new TextureButtonNode
        {
            Size = new(18, 18), TexturePath = "ui/uld/ChatLog.tex",
            TextureCoordinates = new(32, 34), TextureSize = new(18, 18), TextTooltip = "拖动调整窗口大小"
        };
        resize.ImageNode.ImageNodeFlags = ImageNodeFlags.FlipV;
        resize.AddEvent(AtkEventType.MouseDown, (_, _, _, evt, data) => BeginPointer("resize", "", resize, evt, data));
        resize.AttachNode(this);

        dropCue = new ColorImageNode { IsVisible = false };
        dropCue.AttachNode(this);

        AddCloseLockButton();
        AddTitleConfigButton("打开狩猎车设置", () => Send(NativeTrainAction.Settings));
        AddTitleSmallButton(sRank ? "A车" : "S车", sRank ? "打开或切换至 A 车窗口" : "打开或切换至 S 车窗口", () => Send(NativeTrainAction.OtherRank));
        AddTitleSmallButton2("原版", "切回原版 ImGui 界面", () => Send(NativeTrainAction.SwitchLegacy));
        setup = true; Layout();
    }

    private unsafe void OpenMoreMenu()
    {
        if (snapshot == null || more == null) return;
        if (contextPanel is { IsVisible: true } && Environment.TickCount64 - contextOpenedAt >= 120)
        {
            HideContext();
            return;
        }
        var sRank = snapshot.Rank == "S";
        var choices = new List<NativeMenuChoice>
        {
            new("导入分享码", new(NativeTrainAction.Import, snapshot.World)),
            new("导出分享码", new(NativeTrainAction.Export, snapshot.World)),
            new("备份与撤销", new(NativeTrainAction.Backups, snapshot.World)),
            new("狩猎车设置", new(NativeTrainAction.Settings, snapshot.World)),
            new("清理死亡记录", new(NativeTrainAction.ClearDead, snapshot.World)),
            new("恢复当前存活", new(NativeTrainAction.Revive, snapshot.World)),
            new("清空当前标签", new(NativeTrainAction.Clear, snapshot.World)),
            new("清除全部记录", new(NativeTrainAction.ClearAll, snapshot.World)),
        };
        if (sRank)
        {
            choices.Insert(3, new("点位中心", new(NativeTrainAction.NarrowRift, snapshot.World)));
            choices.Insert(6, new("仅核对击杀（不删除）", new(NativeTrainAction.ClearDead, snapshot.World, Value: true)));
        }
        choices.Add(new("快捷悬浮条（/hhbar）", new(NativeTrainAction.ToggleQuickBar, snapshot.World)));
        choices.Add(new(sRank ? "切换到 A 车" : "切换到 S 车", new(NativeTrainAction.OtherRank, snapshot.World)));
        choices.Add(new("切回原版窗口", new(NativeTrainAction.SwitchLegacy, snapshot.World)));
        var scale = InternalAddon == null ? 1 : MathF.Max(.1f, InternalAddon->Scale);
        var anchor = more.ScreenPosition + new Vector2(0, (more.Height + 3) * scale);
        ShowContext(anchor, choices);
        NativeUiStyle.StyleButton(more, enabled: true, active: contextPanel is { IsVisible: true });
    }

    private static TextNode Label(NodeBase parent, string text, uint fontSize = 14) =>
        NativeUiStyle.Label(parent, text, fontSize);

    private static TextButtonNode Button(NodeBase parent, string text, Action click, ButtonTextureType type = ButtonTextureType.ButtonA) =>
        NativeUiStyle.Button(parent, text, click, type);

    private static void Place(NodeBase node, float x, float y, float width, float height = 26) =>
        NativeUiStyle.Place(node, x, y, width, height);

    private float LayoutWorldTabs(IReadOnlyList<NativeTrainTab> tabs, float y, float width)
    {
        var parent = sHeader?.ContentNode ?? body!;
        while (worldTabs.Count < tabs.Count)
        {
            var tab = NativeUiStyle.Tab(parent, "", () => { });
            if (sHeader != null)
                unsafe { tab.AddLinkedEvent(sHeader.ScrollBarNode, 5, AtkEventType.MouseWheel); }
            worldTabs.Add(tab);
            unsafe
            {
                tab.AddEvent(AtkEventType.MouseDown, (_, _, _, evt, data) =>
                {
                    if (data == null || snapshot == null || !tabKeys.TryGetValue(tab, out var id)) return;
                    if (data->MouseData.ButtonId == 1 && uint.TryParse(id, out var tabId))
                        ShowContext(new(data->MouseData.PosX, data->MouseData.PosY), NativeTrainMenus.Tab(snapshot.World, tabId, true));
                    else BeginPointer("world", id, tab, evt, data);
                });
            }
        }

        const float tabHeight = 24f;
        var allText = snapshot!.AllFilterLabel;
        var allW = Math.Clamp(MeasureCompactWidth(allText, 24), 60, width);
        allWorldsTab!.String = allText;
        allWorldsTab.TextTooltip = snapshot.Rank == "S"
            ? $"当前筛选：{allText}\n左键查看全部 S 怪（长按怪名可跨服调整车序）；右键筛选 7S / 6S / 5S / 65S / 432S / 狭缝 / 奥山 / 预录点位S"
            : $"当前筛选：{allText}\n左键查看全部 A 怪；右键筛选 7A / 6A / 5A / 4A / 65A / 其他";
        Place(allWorldsTab, 0, y, allW, tabHeight);
        NativeUiStyle.StyleTab(allWorldsTab, snapshot.AllWorlds);

        float x = allW + 3;
        for (int i = 0; i < worldTabs.Count; i++)
        {
            var tabNode = worldTabs[i];
            tabNode.IsVisible = i < tabs.Count;
            if (i >= tabs.Count) continue;
            var tab = tabs[i];
            var w = Math.Clamp(MeasureCompactWidth(tab.Text, 38), 78, width);
            if (x > 0 && x + w > width) { x = 0; y += tabHeight + 2; }
            Place(tabNode, x, y, w, tabHeight);
            tabNode.String = tab.Text;
            NativeUiStyle.StyleTab(tabNode, !snapshot.AllWorlds && tab.Selected);
            tabKeys[tabNode] = tab.Id.ToString();
            tabNode.TextTooltip = "单击选择；长按 0.35 秒左右拖拽排序；右键调整或删除";
            tabNode.OnClick = () => { };
            x += w + 3;
        }
        var ruleY = y + tabHeight - 1;
        Place(worldTabRule!, 0, ruleY, width, 4);
        return ruleY + 6;
    }

    private float LayoutVersionButtons(IReadOnlyList<NativeTrainTab> tabs, float y, float width)
    {
        var parent = sHeader?.ContentNode ?? body!;
        while (versionButtons.Count < tabs.Count)
        {
            var button = NativeUiStyle.Button(parent, "", () => { }, ButtonTextureType.ButtonB, fontSize: 11, height: 22);
            if (sHeader != null)
                unsafe { button.AddLinkedEvent(sHeader.ScrollBarNode, 5, AtkEventType.MouseWheel); }
            versionButtons.Add(button);
            unsafe
            {
                button.AddEvent(AtkEventType.MouseDown, (_, _, _, evt, data) =>
                {
                    if (data == null || snapshot == null || !tabKeys.TryGetValue(button, out var id)) return;
                    if (data->MouseData.ButtonId == 1 && uint.TryParse(id, out var tabId))
                        ShowContext(new(data->MouseData.PosX, data->MouseData.PosY), NativeTrainMenus.Tab(snapshot.World, tabId, false));
                    else BeginPointer("version", id, button, evt, data);
                });
            }
        }

        if (tabs.Count == 0)
        {
            for (int i = 0; i < versionButtons.Count; i++) versionButtons[i].IsVisible = false;
            return y;
        }
        const float h = 22f;
        float x = 0;
        var startY = y;
        for (int i = 0; i < versionButtons.Count; i++)
        {
            var button = versionButtons[i];
            button.IsVisible = i < tabs.Count;
            if (i >= tabs.Count) continue;
            var tab = tabs[i];
            var w = Math.Clamp(MeasureCompactWidth(tab.Text, 28), 64, width);
            if (x > 0 && x + w > width) { x = 0; y += h + 3; }
            Place(button, x, y, w, h);
            button.String = tab.Text;
            NativeUiStyle.StyleButton(button, enabled: true, active: tab.Selected);
            tabKeys[button] = tab.Id.ToString();
            button.TextTooltip = "单击筛选版本；长按 0.35 秒拖拽排序；右键清空此标签";
            button.OnClick = () => { };
            x += w + 4;
        }
        return MathF.Max(y, startY) + h + 6;
    }

    private static float MeasureCompactWidth(string text, float padding)
    {
        var w = padding;
        foreach (var rune in text.EnumerateRunes()) w += rune.Value < 128 ? 7.5f : 13.5f;
        return MathF.Ceiling(w);
    }

    private Item CreateItem()
    {
        var root = scroll!.ContentNode;
        var rowBg = new ColorImageNode { IsVisible = false }; rowBg.AttachNode(root);
        var rowAccent = new ColorImageNode { IsVisible = false }; rowAccent.AttachNode(root);
        var rowRule = new ColorImageNode { IsVisible = false }; rowRule.AttachNode(root);
        var item = new Item
        {
            RowBg = rowBg,
            RowAccent = rowAccent,
            RowRule = rowRule,
            Name = new NativeTrainText(),
            Map = new NativeTrainText(),
            Teleport = NativeUiStyle.Button(root, "传送", () => { }, ButtonTextureType.ButtonB, fontSize: 11, height: 22),
            Move = NativeUiStyle.Button(root, "移动", () => { }, ButtonTextureType.ButtonB, fontSize: 11, height: 22),
            Coordinates = NativeUiStyle.Button(root, "坐标", () => { }, ButtonTextureType.ButtonB, fontSize: 11, height: 22),
            Dead = new CheckboxNode { Size = new(20, 20) }
        };
        item.Dead.AttachNode(root);
        item.Name.AttachNode(root); item.Map.AttachNode(root);
        item.Name.LabelNode.FontSize = 13;
        item.Map.LabelNode.FontSize = 12;
        if (sHeader != null)
        {
            item.World = NativeUiStyle.Label(root, "", 12);
            item.Trigger = new NativeTrainText();
            item.Trigger.AttachNode(root);
            item.Trigger.OnClick = () =>
            {
                if (item.Row is { Trigger.Length: > 0 } row) Send(NativeTrainAction.ThankTrigger, row.Key);
            };
            unsafe { item.Trigger.Hitbox.AddLinkedEvent(scroll.ScrollBarNode, 5, AtkEventType.MouseWheel); }
        }
        item.Map.OnClick = () => { if (item.Row is { Missing: false } row) Send(NativeTrainAction.Map, row.Key); };
        item.Name.OnClick = () =>
        {
            if (Environment.TickCount64 < suppressClickUntil) return;
            if (item.Header && item.GroupKey != null) { if (!collapsed.Add(item.GroupKey)) collapsed.Remove(item.GroupKey); Layout(); }
        };
        item.Teleport.OnClick = () => { if (item.Row != null) Send(NativeTrainAction.Teleport, item.Row.Key); };
        item.Move.OnClick = () => { if (item.Row != null) Send(NativeTrainAction.Move, item.Row.Key); };
        item.Coordinates.OnClick = () => { if (item.Row != null) Send(NativeTrainAction.Coordinates, item.Row.Key); };
        item.Dead.OnClick = value => { if (!item.Binding && item.Row != null) Send(NativeTrainAction.Dead, item.Row.Key, value); };
        unsafe
        {
            item.Name.Hitbox.AddEvent(AtkEventType.MouseDown, (_, _, _, evt, data) =>
            {
                if (data == null || snapshot == null || item.Header || item.Row is not { Missing: false } row) return;
                if (data->MouseData.ButtonId == 1)
                    ShowContext(new(data->MouseData.PosX, data->MouseData.PosY), NativeTrainMenus.Row(
                        snapshot.World, row.Key, snapshot.Rank == "S", row.Trigger.Length != 0));
                else if (data->MouseData.ButtonId == 0)
                {
                    BeginPointer("row", row.Key, item.Name.Hitbox, evt, data);
                    pressedRow = item;
                }
            });
            item.Map.Hitbox.AddEvent(AtkEventType.MouseDown, (_, _, _, _, data) =>
            {
                if (data != null && data->MouseData.ButtonId == 1 && snapshot != null && item.Row is { Missing: false } row)
                    ShowContext(new(data->MouseData.PosX, data->MouseData.PosY), NativeTrainMenus.Map(snapshot.World, row.Key));
            });
            item.Name.Hitbox.AddLinkedEvent(scroll.ScrollBarNode, 5, AtkEventType.MouseWheel);
            item.Map.Hitbox.AddLinkedEvent(scroll.ScrollBarNode, 5, AtkEventType.MouseWheel);
            item.Teleport.AddLinkedEvent(scroll.ScrollBarNode, 5, AtkEventType.MouseWheel);
            item.Move.AddLinkedEvent(scroll.ScrollBarNode, 5, AtkEventType.MouseWheel);
            item.Coordinates.AddLinkedEvent(scroll.ScrollBarNode, 5, AtkEventType.MouseWheel);
            item.Dead.AddLinkedEvent(scroll.ScrollBarNode, 5, AtkEventType.MouseWheel);
        }
        items.Add(item); return item;
    }

    private void Layout()
    {
        UpdateCloseLockButton();
        if (!setup || snapshot == null || body == null || scroll == null || listFrame == null || rosterHeader == null) return;
        UpdateSubtitle(snapshot);

        body.Position = ContentStartPosition;
        var width = MathF.Max(310, Size.X - ContentStartPosition.X * 2);
        var bodyHeight = MathF.Max(180, Size.Y - ContentStartPosition.Y - 14);
        body.Size = new(width, bodyHeight);

        // Top toolbar
        var sStopping = snapshot.Rank == "S" && snapshot.Moving && !snapshot.Patrol;
        finder!.String = snapshot.Rank == "A" ? "找怪" : sStopping ? "停止移动" : "点位中心";
        finder.TextTooltip = snapshot.Rank == "A" ? "打开或关闭 A 怪找怪窗口" : sStopping ? "停止当前自动移动" : "打开或关闭点位中心窗口";
        finder.IsVisible = true;
        NativeUiStyle.StyleButton(finder, enabled: true, active: snapshot.Patrol || sStopping);
        NativeUiStyle.StyleButton(huntMap!, enabled: true);

        recording!.String = snapshot.Verifying ? "暂停录制" : snapshot.Recording ? "停止录制" : "开始录制";
        NativeUiStyle.StyleButton(recording, enabled: !snapshot.Verifying, active: snapshot.Recording);
        if (snapshot.Rank == "A")
            recording.TextTooltip = snapshot.Patrol ? "按找怪任务的服务器和地图录制" :
                snapshot.Recording ? "左键停止录制，右键重选服务器和版本" : "左键选择服务器和版本，确认后开始录制";
        else
            recording.TextTooltip = snapshot.Recording
                ? "左键停止录制；右键立即重新请求 Sonar 中继数据并刷新雀巢"
                : "左键开录：自动请求 Sonar 中继数据并拉取雀巢存活 S 怪，同时收录聊天播报与现场扫描";
        NativeUiStyle.StyleButton(functions!, enabled: true);
        NativeUiStyle.StyleButton(more!, enabled: true, active: contextPanel is { IsVisible: true });

        var leader = snapshot.Leader;
        var expanded = leader is { Enabled: true };
        if (leaderToggle != null)
            NativeUiStyle.StyleButton(leaderToggle, enabled: true, active: expanded);

        var toolbar = NativeTrainToolbar.Arrange(width, finder.IsVisible, leaderToggle != null);
        foreach (var slot in toolbar)
        {
            var node = slot.Key switch
            {
                "finder" => finder,
                "huntMap" => huntMap,
                "recording" => recording,
                "functions" => functions,
                "more" => more,
                "leader" => leaderToggle,
                _ => throw new ArgumentOutOfRangeException(nameof(slot))
            };
            Place(node!, slot.Position.X, slot.Position.Y, slot.Width, 26);
        }
        var toolbarEnd = toolbar.Max(slot => slot.Position.Y) + 30;
        Place(toolbarRule!, 0, toolbarEnd, width, 4);
        toolbarEnd += 7;

        var headerWidth = sHeader == null ? width : width - 14;
        var y = sHeader == null ? toolbarEnd : 0;
        var resetHeader = leaderToggle != null && expanded != (leaderPanel?.Visible == true);
        if (sHeader != null && leader is { Enabled: true })
        {
            leaderPanel ??= new LeaderPanel(this, sHeader);
            y = leaderPanel.Arrange(leader, y, headerWidth);
        }
        else leaderPanel?.Hide();

        y = LayoutWorldTabs(snapshot.Worlds, y, headerWidth);
        y = LayoutVersionButtons(snapshot.Versions, y, headerWidth);

        if (sHeader != null)
        {
            var viewport = NativeLeaderLayout.Viewport(y, Size.Y - ContentStartPosition.Y - toolbarEnd);
            Place(sHeader, 0, toolbarEnd, width, viewport);
            sHeader.ContentNode.Size = new(headerWidth, y);
            sHeader.RecalculateSizes();
            if (resetHeader) sHeader.ScrollBarNode.ScrollPosition = 0;
            y = toolbarEnd + viewport + 2;
        }

        // Framed ListB roster area
        const float footerReserve = 36f;
        var frameHeight = MathF.Max(68, bodyHeight - y - footerReserve);
        listFrame.Arrange(0, y, width, frameHeight);

        var innerWidth = width - 16;
        var rowLayout = new NativeTrainRowLayout(innerWidth, expanded, snapshot.InlineWorlds);
        var hasRows = snapshot.Rows.Count > 0;
        var headerH = rosterHeader.Arrange(rowLayout, 1, y + 1, width - 2, hasRows);

        var scrollY = y + 1 + headerH;
        var scrollH = MathF.Max(40, frameHeight - headerH - 2);
        scroll.Position = new(1, scrollY);
        scroll.Size = new(width - 2, scrollH);

        var content = scroll.ContentNode;
        var actionX = rowLayout.ActionX;
        var coordinateHint = $"发送 {snapshot.Rank} 类预设宏";
        var grouped = snapshot.DisplayGroups;
        if (currentStation != null) currentStation.IsVisible = false;

        int used = 0;
        int visualIndex = 0;
        float rowY = 0;
        foreach (var group in grouped)
        {
            Item item;
            if (snapshot.AllWorlds && !snapshot.InlineWorlds)
            {
                var key = $"server/{group.WorldId}";
                item = used < items.Count ? items[used] : CreateItem(); used++;
                item.Hide(); item.Header = true; item.GroupKey = key;
                Place(item.RowBg, 0, rowY, innerWidth, 25);
                item.RowBg.Color = NativeUiStyle.StripeBackdrop();
                Place(item.Name, 4, rowY + 1, innerWidth - 8, 23);
                item.Name.String = $"{(collapsed.Contains(key) ? "▸" : "▾")}  {group.Title}   ({group.Rows.Count(r => !r.Missing)})";
                item.Name.LabelNode.AlignmentType = AlignmentType.Left;
                item.Name.Paint(Accent(), Accent());
                item.Name.IsEnabled = true;
                item.Name.IsChecked = false;
                item.Name.TextTooltip = "点击折叠或展开此服务器";
                rowY += 27;
                if (collapsed.Contains(key)) continue;
            }
            foreach (var row in group.Rows)
            {
                item = used < items.Count ? items[used] : CreateItem(); used++;
                item.Hide(); item.Header = false; item.Row = row;
                var rowH = rowLayout.Stacked ? 44f : 29f;
                var current = expanded && row.IsLeaderCurrent;
                var highlighted = current || row.Selected;

                // Row background: golden shimmer on selected/current, subtle alternating stripe otherwise.
                if (highlighted)
                {
                    Place(item.RowBg, 0, rowY, innerWidth, rowH - 1);
                    item.RowBg.Color = NativeUiStyle.SelectionTint();
                    Place(item.RowAccent, 0, rowY, 3, rowH - 1);
                    item.RowAccent.Color = NativeUiStyle.SelectionBar();
                }
                else if (visualIndex % 2 == 1)
                {
                    Place(item.RowBg, 0, rowY, innerWidth, rowH - 1);
                    item.RowBg.Color = NativeUiStyle.StripeBackdrop();
                }
                Place(item.RowRule, 4, rowY + rowH - 1, innerWidth - 8, 1);
                item.RowRule.Color = NativeUiStyle.RowSeparator();

                var showTrigger = item.Trigger != null && row.Trigger.Length != 0;
                var textH = rowLayout.Stacked ? 20f : rowH - 2;
                Place(item.Name, 4, rowY + 1, rowLayout.NameWidth - (showTrigger ? 26 : 0), textH);
                var marker = current ? "▶ " : snapshot.InlineWorlds ? "∷ " : "";
                item.Name.String = marker + row.Name + (row.Missing ? " · 未发现" : row.Dead ? " · 已死亡" : "");
                item.Name.TextTooltip = row.Missing ? row.Tooltip : "";
                if (showTrigger)
                {
                    var markerX = MathF.Min(rowLayout.NameWidth - 22, item.Name.LabelNode.GetTextDrawSize(considerScale: false).X + 12);
                    Place(item.Trigger!, markerX, rowY + 1, 24, textH);
                    item.Trigger!.TextTooltip = $"触发人：{row.Trigger}\n点击选择感谢方式";
                    item.ShowTriggerIcon(row.Dead ? Muted() : Accent());
                    item.Trigger.Paint(row.Dead ? Muted() : Accent(), Accent());
                }
                if (rowLayout.ShowWorld && item.World != null)
                {
                    Place(item.World, rowLayout.WorldX, rowY + 1, rowLayout.WorldWidth, textH);
                    item.World.String = item.World.TextTooltip = row.WorldName;
                    item.World.TextColor = row.Dead ? Muted() : NativeUiStyle.TextColor();
                }
                // Row background handles full-width selection highlight; avoid double-tinting the left name cell.
                item.Name.IsChecked = false; item.Name.IsEnabled = !row.Missing;
                item.Name.LabelNode.AlignmentType = AlignmentType.Left;
                item.Name.Paint(row.Missing ? Semantic(false) : row.Dead ? Muted() : highlighted ? Accent() : NativeUiStyle.TextColor(), Accent());

                Place(item.Map, rowLayout.MapX, rowY + (rowLayout.Stacked ? 21f : 1f), rowLayout.MapWidth, textH);
                item.Map.String = (snapshot.InlineWorlds && rowLayout.Stacked ? row.WorldName + " · " : "") + row.Map + (row.Instance == 0 ? "" : $" · {row.Instance}线");
                item.Map.IsChecked = false; item.Map.IsEnabled = !row.Missing;
                item.Map.TextTooltip = row.Missing ? (snapshot.InlineWorlds ? row.WorldName + " · " : "") + row.Map : "";
                item.Map.Paint(Muted(), Accent());

                if (!row.Missing)
                {
                    const float btnH = 22f;
                    var actionY = rowY + MathF.Floor((rowH - btnH) * 0.5f);
                    Place(item.Teleport, actionX, actionY, rowLayout.ActionWidth, btnH);
                    item.Teleport.String = row.TravelTarget ? "取消" : "传送";
                    item.Teleport.TextTooltip = row.TeleportTooltip;
                    NativeUiStyle.StyleButton(item.Teleport, enabled: row.CanTeleport, active: row.TravelTarget);

                    Place(item.Move, actionX + rowLayout.ActionStep, actionY, rowLayout.ActionWidth, btnH);
                    item.Move.TextTooltip = row.MoveReason.Length == 0 ? "通过 vnavmesh 前往该点位" : row.MoveReason;
                    NativeUiStyle.StyleButton(item.Move, enabled: row.CanMove);

                    Place(item.Coordinates, actionX + 2 * rowLayout.ActionStep, actionY, rowLayout.ActionWidth, btnH);
                    item.Coordinates.TextTooltip = row.UseRiftMacro ? "发送狭缝点位宏（预录点位）" : coordinateHint;
                    NativeUiStyle.StyleButton(item.Coordinates, enabled: true);

                    Place(item.Dead, innerWidth - 26, rowY + MathF.Floor((rowH - 22f) * 0.5f), 22, 22);
                    item.Binding = true; item.Dead.IsChecked = row.Dead; item.Binding = false;
                    item.Dead.TextTooltip = "标记已死亡";
                }
                rowY += rowH;
                visualIndex++;
            }
            if (snapshot.AllWorlds && !snapshot.InlineWorlds) rowY += 4;
        }
        for (int i = used; i < items.Count; i++) items[i].Hide();

        emptyTitle!.IsVisible = emptyHint!.IsVisible = used == 0;
        if (used == 0)
        {
            var centerY = MathF.Max(14, scrollH * 0.34f);
            Place(emptyTitle, 12, centerY, innerWidth - 24, 22);
            emptyTitle.TextColor = NativeUiStyle.TextColor();
            Place(emptyHint, 12, centerY + 24, innerWidth - 24, 38);
            emptyHint.TextColor = Muted();
        }
        content.Size = new(innerWidth, MathF.Max(rowY, scrollH));
        scroll.RecalculateSizes();

        // Bottom rule + two-sided status footer
        var footRuleY = y + frameHeight + 4;
        Place(footerRule!, 0, footRuleY, width, 4);
        var footY = footRuleY + 6;
        var aliveCount = snapshot.Rows.Count(r => !r.Missing);
        var deadCount = snapshot.Rows.Count(r => !r.Missing && r.Dead);
        var state = snapshot.Verifying ? "巡逻中" : snapshot.Patrol ? "找怪中" : snapshot.Recording ? "● 录制中" : "录制关闭";
        if (snapshot.Recording && snapshot.RecordingSummary.Length > 0)
            state += " · " + snapshot.RecordingSummary;
        var showError = snapshot.Status.Contains("无法") || snapshot.Status.Contains("失败") || snapshot.Status.Contains("错误") ||
            snapshot.Status.Contains("未到达") || snapshot.Status.Contains("超时") || snapshot.Status.StartsWith("已预存");
        var leftSummary = showError ? $"{state} · {snapshot.Status}" : $"{state} · v{BuildVersion}";
        var rightSummary = expanded && leader is { Enabled: true } && leader.Progress.Length > 0
            ? leader.Progress
            : $"已击杀 {deadCount} / {aliveCount}";
        const float rightW = 108f;
        Place(footer!, 2, footY, MathF.Max(80, width - rightW - 26), 22);
        footer!.String = leftSummary;
        footer.TextColor = showError ? Semantic(false) : snapshot.Recording ? Semantic(true) : Muted();
        footer.TextTooltip = snapshot.Status.Length == 0 ? "扫描和 Sonar 录制保存到记录对应的服务器" : snapshot.Status;

        Place(footerRight!, width - rightW - 20, footY, rightW, 20);
        footerRight!.String = footerRight.TextTooltip = rightSummary;
        footerRight.TextColor = expanded ? Accent() : Muted();

        resize!.Position = Size - new Vector2(22, 22);
        lastSize = Size;
        lastLaidOutSnapshot = snapshot;
        contextFrame?.RefreshTheme();
    }

    private unsafe void ShowContext(Vector2 screen, IReadOnlyList<NativeMenuChoice> choices)
    {
        if (!setup || snapshot == null) return;
        if (contextPanel == null)
        {
            contextPanel = new ResNode(); contextPanel.AttachNode(this);
            contextFrame = new NativeUiStyle.NativeListFrame(contextPanel, popup: true);
        }
        while (contextButtons.Count < choices.Count)
            contextButtons.Add(NativeUiStyle.Button(contextPanel, "", () => { }, ButtonTextureType.ButtonB, fontSize: 12, height: 24));
        contextPanel.IsVisible = true; contextClosePending = false; contextOpenedAt = Environment.TickCount64;
        const float itemH = 26f;
        contextPanel.Size = new(164, choices.Count * itemH + 10);
        var scale = InternalAddon == null ? 1 : MathF.Max(.1f, InternalAddon->Scale);
        contextPanel.Position = Vector2.Clamp((screen - RootNode.ScreenPosition) / scale,
            new(8, ContentStartPosition.Y), Vector2.Max(new(8, ContentStartPosition.Y), Size - contextPanel.Size - new Vector2(8)));
        contextFrame!.Arrange(0, 0, contextPanel.Size.X, contextPanel.Size.Y);
        for (int i = 0; i < contextButtons.Count; i++)
        {
            var button = contextButtons[i]; button.IsVisible = i < choices.Count;
            if (i >= choices.Count) continue;
            var choice = choices[i];
            Place(button, 5, 5 + i * itemH, contextPanel.Size.X - 10, 24);
            button.String = choice.Label;
            NativeUiStyle.StyleButton(button, enabled: true);
            button.OnClick = () => { HideContext(); dispatch(choice.Request); };
        }
        if (contextPointer != null) return;
        contextPointer = new ViewportEventListener((_, _, _, _, data) =>
        {
            if (data == null || contextPanel == null || !contextPanel.IsVisible || Environment.TickCount64 - contextOpenedAt < 150) return;
            var mouse = new Vector2(data->MouseData.PosX, data->MouseData.PosY);
            var currentScale = InternalAddon == null ? 1 : MathF.Max(.1f, InternalAddon->Scale);
            if (!NativeDragGeometry.Contains(mouse, contextPanel.ScreenPosition, contextPanel.Size, currentScale)) contextClosePending = true;
        });
        contextPointer.AddEvent(AtkEventType.MouseDown, contextPanel);
    }

    private void HideContext()
    {
        if (contextPanel != null) contextPanel.IsVisible = false;
        contextClosePending = true;
        if (more != null) NativeUiStyle.StyleButton(more, enabled: true, active: false);
    }

    private static bool DarkText(bool button = false) => NativeUiStyle.DarkText(button);
    private static Vector4 Accent(bool button = false) => NativeUiStyle.Accent(button);
    private static Vector4 Muted(bool button = false) => NativeUiStyle.Muted(button);
    private static Vector4 Semantic(bool alive, bool button = false) => NativeUiStyle.Semantic(alive, button);

    private unsafe void BeginPointer(string kind, string key, NodeBase source, AtkEvent* evt, AtkEventData* data)
    {
        if (data == null || data->MouseData.ButtonId != 0 || snapshot == null) return;
        HideContext();
        EndPointer();
        dragKind = kind; dragKey = kind != "row" && tabKeys.TryGetValue(source, out var tabId) ? tabId : key;
        dragWorld = snapshot.World; startMouse = new(data->MouseData.PosX, data->MouseData.PosY); startSize = Size;
        pressNode = source; press.Begin(startMouse, kind == "resize" ? 0 : 350);
        pointerPosition = startMouse; lastAutoScroll = Environment.TickCount64; autoScrollRemainder = 0;
        pointer = new ViewportEventListener(OnPointer);
        pointer.AddEvent(AtkEventType.MouseMove, source); pointer.AddEvent(AtkEventType.MouseUp, source);
        if (kind == "resize" && evt != null) evt->SetEventIsHandled();
    }

    private unsafe void OnPointer(AtkEventListener* listener, AtkEventType type, int param, AtkEvent* evt, AtkEventData* data)
    {
        if (data == null || dragDone || snapshot == null) return;
        if (type == AtkEventType.MouseUp && data->MouseData.ButtonId != 0) return;
        var mouse = new Vector2(data->MouseData.PosX, data->MouseData.PosY);
        pointerPosition = mouse;
        var delta = mouse - startMouse;
        press.Move(mouse);
        if (press.Dragging) suppressClickUntil = Environment.TickCount64 + 250;
        if (dragKind == "resize" && type == AtkEventType.MouseMove)
        {
            var scale = InternalAddon == null ? 1 : MathF.Max(.1f, InternalAddon->Scale);
            Size = Vector2.Clamp(startSize + delta / scale, new(350, 300), new(1500, 1400));
            Layout();
        }
        if (type == AtkEventType.MouseUp) dragDone = true;
        if (dragKind == "resize") { if (type == AtkEventType.MouseUp) saveSize(Size); return; }
        if (type != AtkEventType.MouseMove && type != AtkEventType.MouseUp) return;
        if (dragWorld != snapshot.World) { press.Cancel(); return; }
        var nativeScale = InternalAddon == null ? 1 : MathF.Max(.1f, InternalAddon->Scale);
        if (type == AtkEventType.MouseUp && press.Release(mouse, pressNode != null &&
            NativeDragGeometry.Contains(mouse, pressNode.ScreenPosition, pressNode.Size, nativeScale), clickAfterHold: dragKind != "row"))
        {
            if (dragKind == "world" && uint.TryParse(dragKey, out var world)) dispatch(new(NativeTrainAction.World, world));
            else dispatch(new(dragKind == "row" ? NativeTrainAction.Select : NativeTrainAction.Version, dragWorld, dragKey));
            return;
        }
        if (!press.Dragging) return;
        suppressClickUntil = Environment.TickCount64 + 250;
        if (dropCue != null) dropCue.IsVisible = false;
        if (dragKind == "row" && scroll != null && !NativeDragGeometry.Contains(mouse, scroll.ScreenPosition, scroll.Size, nativeScale)) return;
        if (dragKind is "world" or "version" && sHeader != null &&
            !NativeDragGeometry.Contains(mouse, sHeader.ScreenPosition, sHeader.Size, nativeScale)) return;
        IEnumerable<(NodeBase Node, string Key)> targets = dragKind == "row"
            ? items.Where(i => !i.Header && i.Row != null && pressedRow?.Row is { } source &&
                snapshot.CanDrop(source, i.Row) && i.Name.IsVisible).Select(i => ((NodeBase)i.Name, i.Row!.Key))
            : dragKind == "world"
                ? worldTabs.Where(n => n.IsVisible).Select(n => ((NodeBase)n, tabKeys[n]))
                : versionButtons.Where(n => n.IsVisible).Select(n => ((NodeBase)n, tabKeys[n]));
        foreach (var (node, key) in targets)
        {
            var rowLayout = new NativeTrainRowLayout(scroll?.ContentNode.Width ?? 300, snapshot.Leader?.Enabled == true, snapshot.InlineWorlds);
            var targetSize = dragKind == "row" && scroll != null
                ? new Vector2(scroll.ContentNode.Width - 4, rowLayout.Stacked ? 44 : 29)
                : node.Size;
            if (!NativeDragGeometry.Contains(mouse, node.ScreenPosition, targetSize, nativeScale)) continue;
            var after = NativeDragGeometry.After(mouse, node.ScreenPosition, targetSize, nativeScale, dragKind == "row");
            if (key == dragKey) break;
            if (type == AtkEventType.MouseMove && dropCue != null)
            {
                dropCue.Position = (node.ScreenPosition - RootNode.ScreenPosition) / nativeScale +
                    (dragKind == "row" ? new Vector2(0, after ? targetSize.Y : 0) : new Vector2(after ? targetSize.X : 0, 0));
                dropCue.Size = dragKind == "row" ? new(targetSize.X, 2) : new(2, targetSize.Y);
                dropCue.Color = NativeUiStyle.DropCueColor();
                dropCue.IsVisible = true; break;
            }
            if (type != AtkEventType.MouseUp) break;
            dispatch(new(dragKind == "row" ? NativeTrainAction.ReorderRow : dragKind == "world" ? NativeTrainAction.ReorderWorld : NativeTrainAction.ReorderVersion,
                dragWorld, dragKey, key, after, snapshot.SelectedVersion)); break;
        }
    }

    private void EndPointer()
    {
        pointer?.Dispose(); pointer = null; pressNode = null; press.Cancel(); dragDone = false;
        if (pressedRow != null) pressedRow.Name.IsChecked = false;
        pressedRow = null;
        if (dropCue != null) dropCue.IsVisible = false;
        if (setup && snapshot != null && (lastLaidOutSnapshot == null || !lastLaidOutSnapshot.ContentEquals(snapshot)))
            Layout();
    }

    protected override unsafe void OnUpdate(AtkUnitBase* addon)
    {
        base.OnUpdate(addon); if (dragDone) EndPointer(); if (setup && Size != lastSize) Layout();
        if (pointer != null) press.Move(pointerPosition);
        if (pressedRow != null && press.Held) pressedRow.Name.IsChecked = true;
        if (contextClosePending)
        {
            if (contextPanel != null) contextPanel.IsVisible = false;
            contextPointer?.Dispose(); contextPointer = null; contextClosePending = false;
            if (more != null) NativeUiStyle.StyleButton(more, enabled: true, active: false);
        }
        var stage = AtkStage.Instance();
        var collision = stage == null ? null : stage->AtkCollisionManager;
        var hit = collision != null && collision->IntersectingAddon == addon && pointer == null &&
            contextPanel is not { IsVisible: true } && snapshot is { Visible: true } && IsOpen
            ? (AtkResNode*)collision->IntersectingCollisionNode : null;
        NativeTrainRow? hovered = null;
        if (setup) foreach (var item in items)
        {
            item.Name.Animate(); item.Map.Animate();
            if (item.Trigger is { IsVisible: true }) item.Trigger.Animate();
            if (hit != null && item.Row is { Missing: false } row &&
                (hit == item.Name.Hitbox.ResNode || hit == item.Map.Hitbox.ResNode))
                hovered = row;
        }
        HoveredRecord = hovered;
        if (pointer != null && press.Dragging && InternalAddon != null)
        {
            NodeBase? viewport = dragKind switch { "row" => scroll, "world" or "version" => sHeader, _ => null };
            if (viewport == null) return;
            var bar = dragKind == "row" ? scroll!.ScrollBarNode : sHeader!.ScrollBarNode;
            var now = Environment.TickCount64;
            var direction = NativeDragGeometry.ScrollDirection(pointerPosition, viewport.ScreenPosition, viewport.Size, MathF.Max(.1f, InternalAddon->Scale));
            autoScrollRemainder += direction * Math.Clamp(now - lastAutoScroll, 0, 50) * .3f;
            lastAutoScroll = now;
            var step = (int)autoScrollRemainder;
            if (step != 0) { bar.ScrollPosition = Math.Clamp(bar.ScrollPosition + step, 0, bar.ScrollMaxPosition); autoScrollRemainder -= step; }
        }
    }

    protected override unsafe void OnHide(AtkUnitBase* addon)
    {
        HoveredRecord = null;
        leaderPanel?.CancelPress();
        EndPointer(); contextPointer?.Dispose(); contextPointer = null; saveSize(Size); base.OnHide(addon);
    }

    protected override unsafe void OnFinalize(AtkUnitBase* addon)
    {
        HoveredRecord = null;
        setup = false; lastLaidOutSnapshot = null; EndPointer(); worldTabs.Clear(); versionButtons.Clear(); items.Clear(); tabKeys.Clear();
        contextPointer?.Dispose(); contextPointer = null; contextButtons.Clear(); contextPanel = null; contextFrame = null; dropCue = null;
        listFrame = null; rosterHeader = null; toolbarRule = null; worldTabRule = null; footerRule = null;
        allWorldsTab = null; footerRight = null;
        sHeader = null; leaderToggle = null; leaderPanel = null; currentStation = null;
        body = null; scroll = null; resize = null; emptyTitle = null; emptyHint = null; base.OnFinalize(addon);
    }
}
