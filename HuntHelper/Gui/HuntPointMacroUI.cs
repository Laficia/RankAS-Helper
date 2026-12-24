using Dalamud.Bindings.ImGui;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace HuntHelper.Gui;

public sealed partial class HuntPointMacroUI
{
    internal bool NativePresentation { get; set; }
    internal Action? OpenNativeUi { get; set; }
    internal Func<bool>? GetClickCoordOpensMap { get; set; }
    internal Action<bool>? SetClickCoordOpensMap { get; set; }
    internal Func<string, bool>? GetShowQuickBar { get; set; }
    internal Action<string, bool>? SetShowQuickBar { get; set; }
    internal Func<string, float>? GetQuickBarOpacity { get; set; }
    internal Action<string, float>? SetQuickBarOpacity { get; set; }
    internal Func<bool>? GetEnableTrafficMacro { get; set; }
    internal Action<bool>? SetEnableTrafficMacro { get; set; }
    internal Action<HuntMacroEntry, string>? SendSavedEntry { get; set; }
    internal HuntMacroLibrary Library => _library;
    private readonly HuntMacroLibrary _library;
    private readonly Action _save, _cancel;
    private readonly Func<bool> _busy;
    private readonly Func<string> _sendStatus;
    private readonly Action<string, string>? _send;
    private readonly Func<string, bool> _copy;
    private readonly Func<HuntTrainMob?>? _selectedSMob;
    private readonly Func<uint>? _currentWorld;
    private readonly MacroCollectionDrag _drag = new();
    private readonly Dictionary<string, (string Name, string Text)> _drafts = new();
    private bool _open;
    private bool _expandOnOpen;
    private const string VariableHelpText = "HHT 变量：<服务器>/<sever>  <名字>/<name>  <地图>/<map>  <等级>/<lv>  <分线>/<ins>  <flag>  <水晶坐标>  <wait.数字>";
    private const string GameCommandHelpText = "游戏实时替换：<t> 目标  <targethpp> 目标血量  <pos> 位置  <hpp> 自身血量  <me> ｜命令：/ac /target /mount /mk /wait 2";
    private const string GameCommandHelpTooltip = "普通游戏命令与 <t>、<targethpp>、<pos>、<hpp>、<me>、<se.1> 等由游戏在发送时实时替换，HHT 保持原样。\n注意：<t>、<targethpp> 取当前选中目标，<pos> 取玩家当前位置；怪物记录点位请用 <flag>。\n/micon、/merror、/mlock 等宏栏专用命令会在发送前提示，请通过游戏宏栏执行。";
    private static readonly (string Token, string Tip)[] CustomQuickTokens =
    [
        ("<名字>", "插入记录怪物名（HHT 替换）"),
        ("<flag>", "插入记录点位链接（HHT 替换）"),
        ("<水晶坐标>", "最近大水晶附近点位（略微错开不挡点击）"),
        ("<t>", "当前选中目标（发送时由游戏替换）"),
        ("<targethpp>", "当前目标血量%（发送时由游戏替换）"),
        ("<pos>", "玩家当前位置（发送时由游戏替换）"),
        ("<hpp>", "玩家自身血量%（发送时由游戏替换）"),
    ];
    private const string TemplateLabel = "开发中";
    private readonly TrainToolWindow _templateWindow = new(TemplateLabel + "###HHTSTrainTemplates", 46);
    private string? _templateId;
    private string _templateStatus = "";
    private readonly TrainToolWindow _etWindow = new("ET 换算###HHTEtConverter", 22);
    private string _etInput = "", _etResult = "";
    private bool _focusEtInput;
    internal const string WindowTitle = "功能窗口###HuntPointMacros";
    private string _selected = "", _sourceRank = "A", _openedFromRank = "A", _status = "";
    private string? _delete;
    internal Dictionary<string, (Vector2 Min, Vector2 Max)> ItemBounds { get; } = new();

    public HuntPointMacroUI(HuntPointMacroSettings settings, Action save, Func<bool> busy, Func<string> status,
        Action cancel, Action<string, string>? send = null, Func<string, bool>? copy = null,
        Func<HuntTrainMob?>? selectedSMob = null, Func<uint>? currentWorld = null)
    {
        _library = new(settings); _settings = settings; _save = save; _busy = busy; _sendStatus = status; _cancel = cancel;
        _send = send; _copy = copy ?? WriteClipboard; _selectedSMob = selectedSMob;
        _currentWorld = currentWorld;
        if (_library.Repair()) _save();
    }
    public void Open(string rank = "A")
    {
        _openedFromRank = _sourceRank = rank == "S" ? "S" : "A";
        _delete = null;
        _hasThanksCatalog = false;
        _status = ""; _open = true; _expandOnOpen = true; _drag.Cancel();
    }

    internal void ToggleWindow(string rank)
    {
        if (_open && _openedFromRank == rank)
        {
            _open = false;
            _drag.Cancel();
            return;
        }
        Open(rank);
    }
    public void Draw()
    {
        DrawMacroWindow();
        DrawThanksWindow();
        DrawTriggerPresetsWindow();
        DrawThanksChoices();
        if (_shoutWindow.IsOpen) _shoutWindow.Draw(DrawShoutTemplates);
        if (_etWindow.IsOpen) _etWindow.Draw(DrawEtContents);
        if (_templateWindow.IsOpen)
        {
            _templateWindow.Draw(DrawTemplateContents);
            if (!_templateWindow.IsOpen) FinishTemplateLabelEdits();
        }
    }

    private void DrawMacroWindow()
    {
        if (!_open) { _drag.Cancel(); return; }
        if (NativePresentation) { _drag.Cancel(); return; }
        var scale = ImGui.GetFontSize() / 14f;
        using var polish = TrainTheme.Polish(scale);
        // The reference layout measures 507 × 612 pixels at a 20 px font.
        var maximum = HuntTrainWindowLayout.MaximumSize(scale);
        var minimum = Vector2.Min(new(300, 330), maximum);
        ImGui.SetNextWindowSize(Vector2.Clamp(new Vector2(355, 428) * scale, minimum, maximum), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(minimum, maximum);
        if (_expandOnOpen)
        {
            ImGui.SetNextWindowCollapsed(false);
            _expandOnOpen = false;
        }
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, minimum);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6, 4.5f) * scale);
        using var bgAlpha = TrainTheme.WindowBgAlpha(GetQuickBarOpacity?.Invoke(_openedFromRank) ?? 1f);
        if (ImGui.Begin(WindowTitle, ref _open))
        {
            var actionTone = new TrainTheme(TrainButtonTone.Action);
            var accentTone = new TrainTheme(TrainButtonTone.Accent);
            var headerCount = (OpenNativeUi == null ? 4 : 5) + (_busy() ? 1 : 0);
            var headerArea = ImGui.GetContentRegionAvail().X;
            var gap = ImGui.GetStyle().ItemSpacing.X;
            var minimumButton = ImGui.CalcTextSize("喊话模板").X + 2 * ImGui.GetStyle().FramePadding.X;
            var columns = Math.Clamp((int)((headerArea + gap) / (minimumButton + gap)), 1, headerCount);
            var headerWidth = MathF.Floor((headerArea - (columns - 1) * gap) / columns);
            var headerIndex = 0;
            if (OpenNativeUi != null && HeaderButton("原生窗口", false)) OpenNativeUi();
            if (HeaderButton("ET 换算", _etWindow.IsOpen)) ToggleEtWindow();
            var etButtonBounds = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            if (HeaderButton(TemplateLabel, _templateWindow.IsOpen)) ToggleTemplates();
            var templateButtonBounds = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            if (ImGui.IsItemHovered() && CurrentTemplate(_library.STrainTemplates) is { } current) ShowTemplateTooltip(current);
            if (HeaderButton("喊话模板", _shoutWindow.IsOpen)) ToggleShouts();
            var shoutBounds = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            if (HeaderButton("预填触发", _presetWindow.IsOpen)) ToggleTriggerPresetsWindow();
            var presetBounds = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            if (_busy() && HeaderButton("取消发送", true)) _cancel();
            if (GetShowQuickBar != null || (_openedFromRank == "A" && (GetClickCoordOpensMap != null || GetEnableTrafficMacro != null)))
            {
                if (GetShowQuickBar != null)
                {
                    var showBar = GetShowQuickBar(_openedFromRank);
                    if (ImGui.Checkbox($"{_openedFromRank}车悬浮条", ref showBar))
                        SetShowQuickBar?.Invoke(_openedFromRank, showBar);
                    if (ImGui.IsItemHovered())
                        TextTooltip($"开关 {_openedFromRank} 车快捷悬浮条（主界面 A/S 车按钮旁也可快捷切换，命令 /hhbar）");
                }
                if (_openedFromRank == "A" && GetClickCoordOpensMap != null)
                {
                    if (GetShowQuickBar != null) ImGui.SameLine(0, 10f * scale);
                    var openMapOnCoord = GetClickCoordOpensMap();
                    if (ImGui.Checkbox("点坐标开图", ref openMapOnCoord))
                        SetClickCoordOpensMap?.Invoke(openMapOnCoord);
                    if (ImGui.IsItemHovered())
                        TextTooltip("点击 A 怪行的「坐标」按钮时，与点击怪名一样弹出地图定位（默认开启）");
                }
                if (_openedFromRank == "A" && GetEnableTrafficMacro != null)
                {
                    ImGui.SameLine(0, 10f * scale);
                    var traffic = GetEnableTrafficMacro();
                    if (ImGui.Checkbox("堵车模式", ref traffic))
                        SetEnableTrafficMacro?.Invoke(traffic);
                    if (ImGui.IsItemHovered())
                        TextTooltip("默认关闭。开启后在 A 车悬浮条显示「堵车」按钮，自动发下一只怪最近大水晶等待（有分线则直接发 A 怪点位）。模板可在「喊话模板 → 堵车宏」修改。");
                }
                if (GetQuickBarOpacity != null)
                {
                    var bgPct = Math.Clamp((int)MathF.Round(GetQuickBarOpacity(_openedFromRank) * 100f), 15, 100);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted("窗口底色透明度");
                    ImGui.SameLine(0, 6f * scale);
                    ImGui.SetNextItemWidth(Math.Max(90f * scale, ImGui.GetContentRegionAvail().X - 4f * scale));
                    if (ImGui.SliderInt("##MacroWinBgOpacity", ref bgPct, 15, 100, "%d%%"))
                        SetQuickBarOpacity?.Invoke(_openedFromRank, bgPct / 100f);
                    if (ImGui.IsItemHovered())
                        TextTooltip("仅调整窗口底色透明度，外框、文字与按钮保持清晰不透明（A车 / S车 / 悬浮条 / 功能窗 / 工具窗 / 点位中心统一共用）。");
                }
            }
            ImGui.Separator();
            ItemBounds.Clear();
            ItemBounds["et-button"] = etButtonBounds;
            ItemBounds["templates-button"] = templateButtonBounds;
            ItemBounds["shouts-button"] = shoutBounds;
            ItemBounds["presets-button"] = presetBounds;

            bool HeaderButton(string label, bool active)
            {
                if (headerIndex++ % columns != 0) ImGui.SameLine();
                return (active ? accentTone : actionTone).Button(label, new Vector2(headerWidth, 28 * scale));
            }
            var entries = _library.Entries;
            SelectedCustom(entries);
            _drag.Begin(_sourceRank + ":" + string.Join(",", entries.Select(e => e.Id)) + ":" + string.Join(",", _library.Collection));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4 * scale);
            DrawCollection(entries, scale);
            ImGui.Separator();
            DrawTabs(entries, scale);
            if (_library.Find(_selected) is { BuiltIn: false } custom)
            {
                ImGui.Separator();
                DrawEditor(custom, scale);
            }
            if (_status.Length > 0) ImGui.TextWrapped(_status);
            var sendStatus = _sendStatus(); if (sendStatus.Length > 0) ImGui.TextWrapped(sendStatus);
            DrawDeleteModal();
            if (_drag.ActiveSource is { } draggingId && _library.Find(draggingId) is { } draggingEntry)
            {
                var winMin = ImGui.GetWindowPos();
                var winMax = winMin + ImGui.GetWindowSize();
                if (!ImGui.IsMouseHoveringRect(winMin, winMax, false))
                {
                    HuntQuickBarDrag.Set(draggingId, draggingEntry.Name);
                    var tip = $"拖动到悬浮条：{draggingEntry.Name}";
                    var mp = ImGui.GetMousePos() + new Vector2(14f, 10f) * scale;
                    var ts = ImGui.CalcTextSize(tip);
                    var fg = ImGui.GetForegroundDrawList();
                    fg.AddRectFilled(mp, mp + ts + new Vector2(14f, 8f) * scale, ImGui.GetColorU32(new Vector4(0.10f, 0.14f, 0.22f, 0.92f)), 5f * scale);
                    fg.AddRect(mp, mp + ts + new Vector2(14f, 8f) * scale, ImGui.GetColorU32(new Vector4(0.32f, 0.62f, 0.98f, 0.90f)), 5f * scale);
                    fg.AddText(mp + new Vector2(7f, 4f) * scale, ImGui.GetColorU32(Vector4.One), tip);
                }
                else HuntQuickBarDrag.Clear();
            }
            else if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && !ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                HuntQuickBarDrag.Clear();
            }
            if (_drag.Finish(scale) is { } drop && _library.Pin(drop.Id, drop.Target, drop.After))
            { _save(); _status = "宏集合顺序已保存。"; }
            ImGui.PopStyleVar();
        }
        else { _drag.Cancel(); if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && !ImGui.IsMouseReleased(ImGuiMouseButton.Left)) HuntQuickBarDrag.Clear(); }
        ImGui.End();
        ImGui.PopStyleVar(3);
    }

    private void ToggleEtWindow()
    {
        _etWindow.Toggle();
        if (!_etWindow.IsOpen) return;
        _focusEtInput = true;
        UpdateEtResult();
    }

    private void DrawEtContents()
    {
        ImGui.TextUnformatted("艾欧泽亚时间");
        ImGui.SetNextItemWidth(-1);
        if (_focusEtInput) { ImGui.SetKeyboardFocusHere(); _focusEtInput = false; }
        if (ImGui.InputTextWithHint("##EtInput", "例如 12:00、1200", ref _etInput, 48)) UpdateEtResult();
        Remember("et-input");
        if (_etResult.Length > 0) ImGui.TextWrapped(_etResult);
    }

    private void UpdateEtResult() => _etResult = EorzeaChatTime.FormatInput(_etInput, DateTimeOffset.UtcNow, TimeZoneInfo.Local);

    private string CopyText(string text) => _copy(text) ? "已复制到剪贴板" : "未能写入剪贴板，请重试。";

    private static bool WriteClipboard(string text)
    {
        try
        {
            ImGui.SetClipboardText(text);
            return string.Equals(ImGui.GetClipboardText()?.ReplaceLineEndings("\n"), text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        }
        catch (Exception) { return false; }
    }

    private void UseSavedMacro(HuntMacroEntry entry)
    {
        if (entry.CopyOnly) _status = CopyPageText(entry, entry.Text);
        else if (entry.NeedsTime) _status = "请先把【时间】改为计划时间并保存。";
        else if (_busy()) _status = "坐标宏正在发送，请稍候或取消剩余发送。";
        else if (SendSavedEntry != null) { SendSavedEntry(entry, entry.SendRank(_sourceRank)); _status = ""; }
        else if (_send != null) { _send(entry.SendText, entry.SendRank(_sourceRank)); _status = ""; }
        else _status = "发送接口尚未就绪";
    }

    private static HuntMacroEntry? FindEntry(IReadOnlyList<HuntMacroEntry> entries, string id)
    {
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].Id == id) return entries[i];
        return null;
    }

    private HuntMacroEntry? SelectedCustom(IReadOnlyList<HuntMacroEntry> entries)
    {
        var entry = FindEntry(entries, _selected);
        if (entry is { BuiltIn: false }) return entry;
        entry = entries.FirstOrDefault(e => !e.BuiltIn);
        _selected = entry?.Id ?? "";
        return entry;
    }

    private void EditMacro(string id)
    {
        if (id is "a" or "s") OpenShoutEditor(id);
        else if (_library.Find(id) is { BuiltIn: false }) _selected = id;
    }

    private void AddCustom()
    {
        _selected = _library.Add().Id;
        _save();
        _drag.Cancel();
        _status = "已新增自定义宏";
    }

    private void DeleteCustom()
    {
        if (_delete != null && _library.Delete(_delete))
        {
            _drafts.Remove(_delete);
            if (_selected == _delete) _selected = _settings.Custom.FirstOrDefault()?.Id ?? "";
            _status = "";
            _save();
        }
        _delete = null;
        _drag.Cancel();
    }

    private void DrawCollection(IReadOnlyList<HuntMacroEntry> entries, float scale)
    {
        TrainTheme.DrawSectionHeader("宏集合", scale, "点击使用 · 按住拖动排序");
        var available = ImGui.GetContentRegionAvail().X;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var columns = Math.Max(1, (int)((available + spacing) / (145 * scale + spacing)));
        var width = Math.Min(175 * scale, (available - spacing * (columns - 1)) / columns);
        var shortcutTheme = new TrainTheme(TrainButtonTone.Action);
        var borderCol = ImGui.GetColorU32(TrainTheme.Color(ImGuiCol.Border) with { W = .45f });
        var accentBar = ImGui.GetColorU32(TrainTheme.Color(ImGuiCol.Button) with { W = .75f });
        var n = 0;
        foreach (var id in _library.Collection.ToArray())
        {
            var entry = FindEntry(entries, id); if (entry == null) continue;
            if (n++ % columns != 0) ImGui.SameLine();
            var clicked = shortcutTheme.Button($"##MacroCollection-{id}", new Vector2(width, 28 * scale));
            Remember("collection:" + id); _drag.Register(id, true);
            var min = ImGui.GetItemRectMin(); var max = ImGui.GetItemRectMax();
            var draw = ImGui.GetWindowDrawList();
            draw.AddRect(min, max, borderCol, 4 * scale);
            draw.AddRectFilled(min + new Vector2(1, 5 * scale), new(min.X + 3 * scale, max.Y - 5 * scale), accentBar, 1.5f * scale);
            draw.AddText(min + new Vector2(9, 6) * scale, ImGui.GetColorU32(ImGuiCol.TextDisabled), "::");
            draw.AddText(min + new Vector2(24, 6) * scale, shortcutTheme.LabelColor, Fit(entry.Name, width - 46 * scale));
            draw.AddText(new(max.X - 17 * scale, min.Y + 6 * scale), ImGui.GetColorU32(ImGuiCol.TextDisabled), ">");
            if (clicked && !_drag.SuppressClick) UseSavedMacro(entry);
            if (ImGui.IsItemHovered() && !_drag.Dragging)
                TextTooltip($"{entry.Name}\n{EntryPreview(entry, entry.STrainTemplateId == null ? null : _selectedSMob?.Invoke(), _currentWorld?.Invoke() ?? 0)}\n{(entry.CopyOnly ? "点击复制" : "点击发送")}；右键编辑或移出集合");
            if (ImGui.BeginPopupContextItem("MacroCollectionMenu-" + id))
            {
                if (ImGui.MenuItem("编辑")) EditMacro(id);
                Remember("edit:" + id);
                if (ImGui.MenuItem("从集合移除") && _library.Unpin(id)) { _save(); _drag.Cancel(); }
                ImGui.EndPopup();
            }
        }
        ImGui.Dummy(new Vector2(available, 22 * scale));
        Remember("drop");
        var lo = ImGui.GetItemRectMin(); var hi = ImGui.GetItemRectMax();
        _drag.AppendZone(lo, hi);
        var list = ImGui.GetWindowDrawList();
        list.AddRectFilled(lo, hi, ImGui.GetColorU32(TrainTheme.Color(ImGuiCol.FrameBg) with { W = .22f }), 4 * scale);
        list.AddRect(lo, hi, borderCol, 4 * scale);
        var label = _settings.Custom.Count > 0 ? "+ 拖入下方宏标签" : "新增自定义宏后可拖入集合";
        list.AddText((lo + hi - ImGui.CalcTextSize(label)) / 2, ImGui.GetColorU32(ImGuiCol.TextDisabled), label);
        ImGui.Spacing();
    }

    private void DrawTabs(IReadOnlyList<HuntMacroEntry> entries, float scale)
    {
        var startX = ImGui.GetCursorPosX();
        var right = ImGui.GetWindowContentRegionMax().X;
        var accent = new TrainTheme(TrainButtonTone.Accent);
        var ghost = new TrainTheme(TrainButtonTone.Ghost);
        var first = true;
        foreach (var entry in entries)
        {
            if (entry.BuiltIn) continue;
            var tabWidth = ImGui.CalcTextSize(entry.Tab).X;
            var width = Math.Min(190 * scale, tabWidth + ImGui.GetStyle().FramePadding.X * 2);
            if (!first && ImGui.GetCursorPosX() + ImGui.GetItemRectSize().X + width + ImGui.GetStyle().ItemSpacing.X <= right)
                ImGui.SameLine();
            else if (!first) ImGui.SetCursorPosX(startX);
            var selected = entry.Id == _selected;
            var theme = selected ? accent : ghost;
            var clicked = theme.Button(Fit(entry.Tab, width - ImGui.GetStyle().FramePadding.X * 2, tabWidth) + "###MacroPage-" + entry.Id,
                new Vector2(width, 28 * scale));
            Remember("tab:" + entry.Id); _drag.Register(entry.Id, false);
            if (selected)
            {
                var min = ImGui.GetItemRectMin(); var max = ImGui.GetItemRectMax();
                ImGui.GetWindowDrawList().AddRectFilled(
                    new(min.X + 4 * scale, max.Y - 2.5f * scale),
                    new(max.X - 4 * scale, max.Y),
                    ImGui.GetColorU32(TrainTheme.Color(ImGuiCol.ButtonHovered) with { W = 1f }), 1 * scale);
            }
            if (ImGui.IsItemHovered() && !_drag.Dragging)
                TextTooltip(PageTooltip(entry, entry.STrainTemplateId == null ? null : _selectedSMob?.Invoke(), _currentWorld?.Invoke() ?? 0));
            if (clicked && !_drag.SuppressClick) _selected = entry.Id;
            if (ImGui.BeginPopupContextItem("MacroPageMenu-" + entry.Id))
            {
                if (ImGui.MenuItem("加入宏集合", enabled: !_library.Collection.Contains(entry.Id)) && _library.Pin(entry.Id)) _save();
                if (ImGui.MenuItem("从集合移除", enabled: _library.Collection.Contains(entry.Id)) && _library.Unpin(entry.Id)) _save();
                if (ImGui.MenuItem("删除自定义宏")) _delete = entry.Id;
                Remember("delete:" + entry.Id);
                ImGui.EndPopup();
            }
            first = false;
        }
        var addWidth = first ? 0 : 28 * scale;
        if (!first && ImGui.GetItemRectMax().X + addWidth + ImGui.GetStyle().ItemSpacing.X <= ImGui.GetWindowPos().X + right)
            ImGui.SameLine();
        if (ghost.Button(first ? "+ 新增自定义宏###AddMacroPage" : "+###AddMacroPage", new(addWidth, 28 * scale))) AddCustom();
        Remember("add");
    }

    private void DrawEditor(HuntMacroEntry entry, float scale)
    {
        var draft = _drafts.GetValueOrDefault(entry.Id, (entry.Name, entry.Text));
        ImGui.TextUnformatted("缩略名称");
        var available = ImGui.GetContentRegionAvail().X;
        ImGui.SameLine(); ImGui.SetNextItemWidth(Math.Min(180 * scale, Math.Max(80 * scale, available - 95 * scale)));
        var name = draft.Item1;
        ImGui.InputText("##MacroShortName", ref name, 180); Remember("name");
        var binding = entry.CopyOnly ? "文本页 · 快捷按钮复制正文" : entry.STrainTemplateId is not null ? "暂存宏 · 来源 S车" : "自定义宏";
        if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + ImGui.CalcTextSize(binding).X <
            ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X) ImGui.SameLine();
        MutedWrapped(binding);
        var text = draft.Item2;
        var style = ImGui.GetStyle();
        var showQuickTokens = !entry.CopyOnly;
        var chipRowHeight = showQuickTokens ? MathF.Ceiling(ImGui.GetFontSize() + 4 * scale) + style.ItemSpacing.Y : 0f;
        var helpHeight = chipRowHeight
            + ImGui.CalcTextSize(VariableHelpText, wrapWidth: available).Y
            + ImGui.CalcTextSize(GameCommandHelpText, wrapWidth: available).Y;
        var saveHeight = 28 * scale;
        var remaining = ImGui.GetWindowSize().Y - style.WindowPadding.Y - ImGui.GetCursorPosY();
        var fullEditorHeight = 112 * scale;
        var minimumEditorHeight = MathF.Min(fullEditorHeight, ImGui.GetFontSize() * 3 + 2 * style.FramePadding.Y);
        var editorHeight = Math.Clamp(remaining - helpHeight - saveHeight - 3 * style.ItemSpacing.Y,
            minimumEditorHeight, fullEditorHeight);
        ImGui.InputTextMultiline("##MacroTemplate", ref text, 6000, new Vector2(-1, editorHeight)); Remember("text");
        if (showQuickTokens && DrawTokenChips("insert:", CustomQuickTokens, scale, ref text, singleRow: true))
            _status = "";
        _drafts[entry.Id] = (name, text);
        ImGui.TextWrapped(VariableHelpText);
        Remember("variables");
        MutedWrapped(GameCommandHelpText);
        Remember("game-commands");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(GameCommandHelpTooltip);
        var accent = new TrainTheme(TrainButtonTone.Accent);
        if (accent.Button(entry.CopyOnly ? "保存文本" : "保存宏", new Vector2(88, 28) * scale))
        {
            if (_library.Save(entry.Id, name, text)) _save();
            _drafts.Remove(entry.Id); _status = "已保存「" + _library.Find(entry.Id)!.Name + "」";
        }
        Remember("save");
        if (entry.CopyOnly)
        {
            ImGui.SameLine();
            if (new TrainTheme(TrainButtonTone.Neutral).Button("复制正文", new Vector2(88, 28) * scale))
                _status = CopyPageText(entry, text);
            Remember("copy-text");
        }
        else
        {
            if (ImGui.GetContentRegionAvail().X > 260 * scale) ImGui.SameLine();
            MutedWrapped("快捷按钮发送已保存内容");
        }
    }

    private void DrawDeleteModal()
    {
        if (_delete == null) return;
        ImGui.OpenPopup("删除自定义宏##ConfirmMacroDelete");
        if (ImGui.BeginPopupModal("删除自定义宏##ConfirmMacroDelete", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted("删除「" + _library.Find(_delete)?.Name + "」及其集合按钮？");
            if (new TrainTheme(TrainButtonTone.Accent).Button("删除"))
            {
                DeleteCustom();
                ImGui.CloseCurrentPopup();
            }
            Remember("confirm-delete");
            ImGui.SameLine();
            if (new TrainTheme(TrainButtonTone.Neutral).Button("取消")) { _delete = null; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
    }
    private bool DrawTokenChips(string boundPrefix, (string Token, string Tip)[] tokens, float scale, ref string text, bool singleRow)
    {
        var inserted = false;
        var gap = 4 * scale;
        var padX = 5 * scale;
        var height = MathF.Ceiling(ImGui.GetFontSize() + 4 * scale);
        var theme = new TrainTheme(TrainButtonTone.Ghost);
        var right = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(padX, 2 * scale));
        var first = true;
        foreach (var (token, tip) in tokens)
        {
            var label = "+" + token;
            var width = MathF.Ceiling(ImGui.CalcTextSize(label).X + 2 * padX);
            if (!first)
            {
                var fitsSameLine = ImGui.GetItemRectMax().X + gap + width <= right + .5f;
                if (fitsSameLine) ImGui.SameLine(0, gap);
                else if (singleRow) break;
            }
            if (theme.Button($"{label}###Chip{boundPrefix}{token}", new Vector2(width, height)))
            {
                text += token;
                inserted = true;
            }
            Remember(boundPrefix + token);
            if (ImGui.IsItemHovered()) TextTooltip($"点击插入 {token}\n{tip}");
            first = false;
        }
        ImGui.PopStyleVar();
        return inserted;
    }

    private void Remember(string key) => ItemBounds[key] = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
    private static void MutedWrapped(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled));
        ImGui.TextWrapped(text); ImGui.PopStyleColor();
    }
    private static string Fit(string text, float width, float? measuredWidth = null)
    {
        if ((measuredWidth ?? ImGui.CalcTextSize(text).X) <= width) return text;
        var length = text.Length;
        while (length > 0 && ImGui.CalcTextSize(text[..length] + "…").X > width)
        { length--; if (length > 0 && char.IsHighSurrogate(text[length - 1])) length--; }
        return text[..length] + "…";
    }
}
