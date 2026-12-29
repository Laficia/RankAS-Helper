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
    private readonly TrainToolWindow _thanksWindow = new("填写触发人###HHSTriggerThanks", 35);
    private readonly HuntPointMacroSettings _settings;
    private HuntFinderWorldCatalog _thanksCatalog = HuntFinderWorldCatalog.Empty;
    private string _thanksStatus = "";
    internal Func<HuntFinderWorldCatalog>? ThanksWorlds { get; set; }

    internal Func<HuntTrainMob, IReadOnlyList<HuntTrigger>, bool>? SaveTrigger { get; set; }
    internal Func<(string Name, uint WorldId, string WorldName)?>? TargetPlayer { get; set; }
    internal Func<string, Func<bool>, string>? SendBoundThanks { get; set; }

    private sealed record LeaderThanksPreview(HuntTrainMob Mob, IReadOnlyList<HuntTrigger> People,
        string SingleTemplate, string JointTemplate, bool AutoSplit, string Command, string Error)
    {
        internal bool Matches(HuntTrainMob? selected, string singleTpl, string jointTpl, bool autoSplit) =>
            ReferenceEquals(Mob, selected) && Mob.MatchesTriggers(People) &&
            SingleTemplate == singleTpl && JointTemplate == jointTpl && AutoSplit == autoSplit;
    }

    private LeaderThanksPreview? _leaderPreview;
    private HuntTrainMob? _editingTrigger;
    private IReadOnlyList<HuntTrigger> _beforeEdit = [];
    private readonly List<HuntTrigger> _triggerDrafts = [];
    private string _triggerInput = "";
    private uint _triggerInputWorldId;
    private string _triggerInputWorldName = "";
    private bool _focusTriggerInput;
    private bool _clearedRoster;
    private string _draftError = "";
    private int _editSession;
    private bool _hasThanksCatalog;
    private readonly Dictionary<string, float> _thanksCardHeights = new(StringComparer.Ordinal);

    private static readonly Vector4 AccentPurple = new(0.55f, 0.36f, 0.96f, 1f);
    private static readonly Vector4 AccentGreen = new(0.13f, 0.77f, 0.37f, 1f);
    private static readonly Vector4 AccentAmber = new(0.96f, 0.62f, 0.04f, 1f);
    private static readonly Vector4 AccentRed = new(0.94f, 0.27f, 0.27f, 1f);

    private void RefreshThanksCatalog()
    {
        _thanksCatalog = ThanksWorlds?.Invoke() ?? HuntFinderWorldCatalog.Empty;
        _hasThanksCatalog = true;
        _leaderPreview = null;
    }

    internal void OpenTriggerEditor(HuntTrainMob mob)
    {
        if (SaveTrigger == null || !ReferenceEquals(_selectedSMob?.Invoke(), mob)) return;
        CloseThanksChoices();
        if (_thanksWindow.IsOpen) CloseThanks();
        RefreshThanksCatalog();
        _editingTrigger = mob;
        _beforeEdit = mob.GetTriggers();
        _triggerDrafts.Clear();
        _thanksStatus = "";
        _clearedRoster = false;
        _triggerInput = "";
        var defaultWorld = WithCheckedWorld(new("", mob.WorldID, mob.WorldName));
        _triggerInputWorldId = defaultWorld.WorldId;
        _triggerInputWorldName = defaultWorld.WorldName;
        foreach (var person in _beforeEdit)
        {
            var checkedPerson = WithCheckedWorld(person);
            if (checkedPerson.WorldId != 0 && !string.IsNullOrWhiteSpace(checkedPerson.Name))
                _triggerDrafts.Add(checkedPerson);
        }
        if (_triggerDrafts.Count == 0)
            TryAddTriggerFromTarget(silent: true);
        _focusTriggerInput = true;
        _draftError = ValidateTriggerDrafts();
        _editSession++;
        _thanksWindow.Toggle();
    }

    private void CloseThanks()
    {
        if (_thanksWindow.IsOpen) _thanksWindow.Toggle();
        _editingTrigger = null;
        _beforeEdit = [];
        _triggerDrafts.Clear();
        _triggerInput = "";
        _focusTriggerInput = false;
        _clearedRoster = false;
    }

    private bool EditingCurrentTrigger(HuntTrainMob mob) =>
        SaveTrigger != null && ReferenceEquals(mob, _selectedSMob?.Invoke()) && mob.MatchesTriggers(_beforeEdit);

    private void DrawThanksWindow()
    {
        if (!_thanksWindow.IsOpen) return;
        if (_editingTrigger is not { } mob || !EditingCurrentTrigger(mob))
        {
            CloseThanks();
            return;
        }
        _thanksWindow.Draw(DrawThanksContents);
        if (!_thanksWindow.IsOpen) CloseThanks();
    }

    private static string Station(HuntTrainMob mob) =>
        $"{mob.WorldName} · {mob.Name}" + (string.IsNullOrWhiteSpace(mob.MapName) ? "" : $" · {mob.MapName}") +
        (mob.Instance == 0 ? "" : $" {mob.Instance}线");

    private LeaderThanksPreview BuildLeaderPreview(HuntTrainMob mob)
    {
        if (!_hasThanksCatalog) RefreshThanksCatalog();
        var singleTpl = _settings.TriggerThanksTemplate;
        var jointTpl = _settings.JointThanksTemplate;
        var autoSplit = _settings.AutoSplitThanksOverLimit;
        var people = mob.GetTriggers();
        string command = "", error = "";
        if (people.Count == 0)
            error = "该记录尚未填写触发人";
        else
            HuntTriggerThanks.TryBuildAutoCommands(singleTpl, jointTpl, people, _thanksCatalog, autoSplit, out command, out error, out _, out _);
        return new(mob, people, singleTpl, jointTpl, autoSplit, command, error);
    }

    // Never use the function window's selection or draft as the current station.
    internal (bool CanThank, string Preview) LeaderThanksState(HuntTrainMob mob)
    {
        if (ReferenceEquals(mob, _editingTrigger)) return (false, "请先保存或取消触发人编辑。");
        if (_leaderPreview?.Matches(mob, _settings.TriggerThanksTemplate, _settings.JointThanksTemplate, _settings.AutoSplitThanksOverLimit) != true)
            _leaderPreview = BuildLeaderPreview(mob);
        if (_leaderPreview.Command.Length == 0) return (false, _leaderPreview.Error);
        if (SendBoundThanks == null) return (false, "发送接口尚未就绪。");
        return (!_busy(), _leaderPreview.Command);
    }

    internal string ThankLeader(HuntTrainMob mob, Func<bool> stillCurrent)
    {
        if (!stillCurrent()) return "当前站已变更，已取消感谢。";
        var state = LeaderThanksState(mob);
        if (!state.CanThank) return _busy() ? "请等待当前宏结束。" : state.Preview;
        return SubmitThanks(_leaderPreview!, () => stillCurrent() && !ReferenceEquals(mob, _editingTrigger));
    }

    private string SubmitThanks(LeaderThanksPreview panel, Func<bool> stillCurrent)
    {
        // One-click auto dispatch: never force the user to choose single vs joint!
        bool Current() => stillCurrent() && panel.Matches(panel.Mob,
            _settings.TriggerThanksTemplate, _settings.JointThanksTemplate, _settings.AutoSplitThanksOverLimit);
        return SendBoundThanks!(panel.Command, Current);
    }

    private bool TryAddTriggerPerson(HuntTrigger person, bool silent = false)
    {
        var checkedPerson = WithCheckedWorld(person);
        if (checkedPerson.WorldId == 0 || string.IsNullOrWhiteSpace(checkedPerson.Name))
        {
            if (!silent) _thanksStatus = "请填写有效的角色名并确认原属服务器。";
            return false;
        }
        if (!HuntTriggerThanks.TryValidateRecipient(checkedPerson.Name, _thanksCatalog, checkedPerson.WorldId,
                out var verifiedWorld, out var err) || verifiedWorld != checkedPerson.WorldName)
        {
            if (!silent) _thanksStatus = err.Length > 0 ? err : "请重新选择原属服务器。";
            return false;
        }
        var clean = new HuntTrigger(checkedPerson.Name.Trim(), checkedPerson.WorldId, verifiedWorld);
        if (_triggerDrafts.Any(d => HuntPointMacroSettings.SameTrigger(d, clean)))
        {
            if (!silent) _thanksStatus = $"「{clean.Label}」已在名单中。";
            return false;
        }
        _triggerDrafts.Add(clean);
        _clearedRoster = false;
        _thanksStatus = "";
        _draftError = ValidateTriggerDrafts();
        return true;
    }

    private void TryAddTriggerFromTarget(bool silent = false)
    {
        try
        {
            if (TargetPlayer?.Invoke() is not { } player)
            {
                if (!silent) _thanksStatus = "请先在游戏中选中一名玩家。";
                return;
            }
            if (!HuntTriggerThanks.TryValidateRecipient(player.Name, _thanksCatalog, player.WorldId,
                    out var worldName, out _) || worldName != player.WorldName)
            {
                if (!silent) _thanksStatus = "无法确认目标的角色名或原属服务器，请手动输入。";
                return;
            }
            TryAddTriggerPerson(new(player.Name.Trim(), player.WorldId, worldName), silent);
        }
        catch (Exception) { if (!silent) _thanksStatus = "目标已失效，请重新选择玩家。"; }
    }

    private void TryCommitInputLine()
    {
        var raw = _triggerInput.Trim();
        if (raw.Length == 0) return;
        if (HuntTriggerThanks.TryParseNameAndWorld(raw, _thanksCatalog, out var parsedName, out var parsedWid, out var parsedWorld))
        {
            if (TryAddTriggerPerson(new(parsedName, parsedWid, parsedWorld)))
            {
                _triggerInput = "";
                _focusTriggerInput = true;
            }
            return;
        }
        if (_triggerInputWorldId != 0 && !string.IsNullOrEmpty(_triggerInputWorldName))
        {
            if (TryAddTriggerPerson(new(raw, _triggerInputWorldId, _triggerInputWorldName)))
            {
                _triggerInput = "";
                _focusTriggerInput = true;
            }
            return;
        }
        _thanksStatus = "未识别服务器，请输入「角色名@服务器」或在右侧选择服务器后点击 +";
    }

    // A reassigned world ID must not silently switch a saved player's home world.
    private HuntTrigger WithCheckedWorld(HuntTrigger person) =>
        _thanksCatalog.Find(person.WorldId)?.WorldName == person.WorldName
            ? person : new(person.Name, 0, "");

    private HuntTrigger EmptyTrigger(HuntTrainMob mob) => WithCheckedWorld(new("", mob.WorldID, mob.WorldName));

    private void ClearTriggerDrafts(HuntTrainMob mob)
    {
        _triggerDrafts.Clear();
        _triggerInput = "";
        _clearedRoster = _beforeEdit.Count > 0;
        _thanksStatus = _clearedRoster ? "已清空，保存后生效。" : "";
        _draftError = "";
        _editSession++;
    }

    private string ValidateTriggerDrafts()
    {
        for (int i = 0; i < _triggerDrafts.Count; i++)
        {
            var person = _triggerDrafts[i];
            if (!HuntTriggerThanks.TryValidateRecipient(person.Name, _thanksCatalog, person.WorldId,
                    out var world, out var error) || world != person.WorldName)
            {
                if (error.Length == 0) error = "请重新选择原属服务器。";
                return _triggerDrafts.Count == 1 ? error : $"第 {i + 1} 位：{error}";
            }
            for (int j = 0; j < i; j++)
                if (_triggerDrafts[j].WorldId == person.WorldId &&
                    string.Equals(_triggerDrafts[j].Name.Trim(), person.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                    return $"第 {i + 1} 位与第 {j + 1} 位触发人重复。";
        }
        return "";
    }

    private void DrawThanksContents()
    {
        if (_editingTrigger is not { } mob) return;
        ImGui.PushID(_editSession);

        var font = ImGui.GetFontSize();
        var scale = MathF.Max(0.85f, font / 14f);
        var style = ImGui.GetStyle();
        var gap = style.ItemSpacing.X;
        var pad = style.FramePadding.X * 2f;
        var avail = ImGui.GetContentRegionAvail().X;
        var cardBg = TrainTheme.Color(ImGuiCol.FrameBg) with { W = 0.36f };
        var cardBorder = TrainTheme.Color(ImGuiCol.Border) with { W = 0.55f };

        // ── Header: Station subtitle + auto mode badge + 预填管理 ──
        var modeCount = _triggerDrafts.Count;
        var modeLabel = modeCount >= 2 ? $"共同 · {modeCount}人" : modeCount == 1 ? "单人 · 1人" : "未选";
        var modeCol = modeCount >= 2 ? AccentPurple : modeCount == 1 ? AccentGreen : new Vector4(0.38f, 0.42f, 0.50f, 0.90f);
        const string managePresets = "预填管理";
        var badgeW = ImGui.CalcTextSize(modeLabel).X + 14f * scale;
        var manageW = ImGui.CalcTextSize(managePresets).X + pad + 4f * scale;
        var rightHeaderW = badgeW + manageW + gap;

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TrainTheme.Color(ImGuiCol.TextDisabled), Station(mob));
        if (avail > rightHeaderW + font * 6)
            ImGui.SameLine(ImGui.GetCursorPosX() + avail - rightHeaderW);
        else
            ImGui.Spacing();
        DrawThanksPillBadge(modeLabel, modeCol, scale);
        ImGui.SameLine(0, gap);
        if (new TrainTheme(TrainButtonTone.Ghost).Button(managePresets, new Vector2(manageW, 0)))
            ToggleTriggerPresetsWindow();
        if (ImGui.IsItemHovered()) TextTooltip("打开预填触发管理：自定义常用触发顺序与管理历史记录。");

        ImGui.Spacing();

        // ── Card 1: 已选触发人 (Plan A chips + quick input) ──
        DrawThanksCardFrame("##ThanksSelectedCard", cardBg, cardBorder, scale, () =>
        {
            ImGui.TextUnformatted("已选触发人");
            ImGui.Spacing();

            // Purple removable chips + [+ 当前目标]
            var innerW = ImGui.GetContentRegionAvail().X;
            var cursorX = 0f;
            int removeIdx = -1, moveFrom = -1, moveTo = -1;
            for (int i = 0; i < _triggerDrafts.Count; i++)
            {
                var p = _triggerDrafts[i];
                var chipText = $"{p.Label}  ×";
                var chipW = ImGui.CalcTextSize(chipText).X + 14f * scale;
                if (cursorX > 0 && cursorX + chipW > innerW) cursorX = 0f;
                else if (cursorX > 0) ImGui.SameLine(0, 5f * scale);

                ImGui.PushID($"Chip_{i}");
                ImGui.PushStyleColor(ImGuiCol.Button, AccentPurple with { W = 0.28f });
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, AccentPurple with { W = 0.46f });
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, AccentPurple with { W = 0.62f });
                ImGui.PushStyleColor(ImGuiCol.Border, AccentPurple with { W = 0.72f });
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 10f * scale);
                ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
                if (ImGui.SmallButton(chipText)) removeIdx = i;
                ImGui.PopStyleVar(2);
                ImGui.PopStyleColor(4);

                if (ImGui.IsItemHovered())
                    TextTooltip("左键移除 · 右键调整先后顺序");
                if (ImGui.BeginPopupContextItem($"##ChipCtx_{i}"))
                {
                    if (ImGui.MenuItem("前移", "", false, i > 0)) { moveFrom = i; moveTo = i - 1; }
                    if (ImGui.MenuItem("后移", "", false, i < _triggerDrafts.Count - 1)) { moveFrom = i; moveTo = i + 1; }
                    ImGui.Separator();
                    if (ImGui.MenuItem("移除")) removeIdx = i;
                    ImGui.EndPopup();
                }
                ImGui.PopID();
                cursorX += chipW + 5f * scale;
            }

            const string targetBtnLbl = "+ 当前目标";
            var targetBtnW = ImGui.CalcTextSize(targetBtnLbl).X + 14f * scale;
            if (cursorX > 0 && cursorX + targetBtnW <= innerW)
                ImGui.SameLine(0, 5f * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 10f * scale);
            if (ImGui.SmallButton(targetBtnLbl)) TryAddTriggerFromTarget();
            ImGui.PopStyleVar();
            Remember("trigger-target:0");
            if (ImGui.IsItemHovered()) TextTooltip("将游戏中当前选中的玩家加入触发名单。");

            if (removeIdx >= 0)
            {
                _triggerDrafts.RemoveAt(removeIdx);
                _clearedRoster = _triggerDrafts.Count == 0 && _beforeEdit.Count > 0;
                _draftError = ValidateTriggerDrafts();
                _thanksStatus = "";
            }
            else if (moveFrom >= 0 && moveTo >= 0)
            {
                var moved = _triggerDrafts[moveFrom];
                _triggerDrafts.RemoveAt(moveFrom);
                _triggerDrafts.Insert(moveTo, moved);
                _thanksStatus = "";
            }

            ImGui.Spacing();

            // Input line: "输入角色名@服务器 按回车" + optional world picker fallback when no separator is typed
            var needsWorldFallback = _triggerInput.Trim().Length > 0 &&
                !HuntTriggerThanks.TryParseNameAndWorld(_triggerInput, _thanksCatalog, out _, out _, out _);
            var addW = needsWorldFallback ? ImGui.CalcTextSize("+").X + pad + 6f * scale : 0f;
            var worldW = needsWorldFallback ? MathF.Ceiling(font * 5.2f + pad + ImGui.GetFrameHeight()) : 0f;
            var inputW = MathF.Max(100f, ImGui.GetContentRegionAvail().X - (needsWorldFallback ? worldW + addW + gap * 2f : 0f));

            ImGui.SetNextItemWidth(inputW);
            if (_focusTriggerInput)
            {
                ImGui.SetKeyboardFocusHere();
                _focusTriggerInput = false;
            }
            var enterAdd = ImGui.InputTextWithHint("##TriggerQuickInput", "输入角色名@服务器 按回车（支持 ID 服 / 服 ID）", ref _triggerInput, 128, ImGuiInputTextFlags.EnterReturnsTrue);
            Remember("trigger-name:0");
            if (enterAdd) TryCommitInputLine();

            if (needsWorldFallback)
            {
                ImGui.SameLine(0, gap);
                DrawInputWorldCombo(worldW);
                ImGui.SameLine(0, gap);
                if (new TrainTheme(TrainButtonTone.Row).Button("+##AddInputTrig", new Vector2(addW, 0)))
                    TryCommitInputLine();
            }
        });

        ImGui.Spacing();

        // ── Card 2: 快捷添加 (Plan A 常用 / 最近 chips) ──
        var hasQuick = (_settings.TriggerPresets?.Count ?? 0) > 0 || (_settings.TriggerHistory?.Count ?? 0) > 0;
        if (hasQuick)
        {
            DrawThanksCardFrame("##ThanksQuickCard", cardBg, cardBorder, scale, () =>
            {
                ImGui.TextUnformatted("快捷添加");
                DrawQuickPickStripInThanks(scale);
            });
            ImGui.Spacing();
        }

        // ── Card 3: 拟真喊话预览 + UTF-8 字节进度条 (Plan E!) ──
        var autoSplit = _settings.AutoSplitThanksOverLimit;
        string previewCmd = "";
        string previewErr = "";
        int msgCount = 0;
        int maxLineBytes = 0;
        if (_triggerDrafts.Count > 0)
        {
            HuntTriggerThanks.TryBuildAutoCommands(
                _settings.TriggerThanksTemplate, _settings.JointThanksTemplate,
                _triggerDrafts, _thanksCatalog, autoSplit,
                out previewCmd, out previewErr, out msgCount, out maxLineBytes);
        }

        var isOverSafe = maxLineBytes > HuntTriggerThanks.SafeLineBytes;
        var isSplit = msgCount > 1;
        var barColor = previewErr.Length > 0 ? AccentRed
            : (isSplit || isOverSafe) ? AccentAmber
            : (_triggerDrafts.Count > 0 ? AccentGreen : new Vector4(0.40f, 0.44f, 0.52f, 0.70f));

        DrawThanksCardFrame("##ThanksPreviewCard", cardBg, cardBorder, scale, () =>
        {
            ImGui.TextUnformatted("发送预览");
            ImGui.Spacing();

            // Chat-box styled dark preview box with colored left accent bar
            var pPad = new Vector2(10f, 7f) * scale;
            ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.07f, 0.08f, 0.11f, 0.86f));
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.22f, 0.26f, 0.34f, 0.70f));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, pPad);
            var previewText = _triggerDrafts.Count == 0
                ? "请先添加至少 1 位触发人"
                : (previewErr.Length > 0 ? previewErr : previewCmd);
            var textLines = previewText.Count(c => c == '\n') + 1;
            var boxH = MathF.Max(font * 2.2f + pPad.Y * 2f, MathF.Min(font * 5.2f, font * (textLines * 1.4f + 0.8f) + pPad.Y * 2f));
            if (ImGui.BeginChild("##ThanksChatBox", new Vector2(-1, boxH), true))
            {
                var start = ImGui.GetWindowPos();
                ImGui.GetWindowDrawList().AddRectFilled(
                    start + new Vector2(2f, 4f * scale),
                    start + new Vector2(5f * scale, ImGui.GetWindowHeight() - 4f * scale),
                    ImGui.GetColorU32(barColor), 2f * scale);
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 4f * scale);
                ImGui.PushTextWrapPos(0);
                if (_triggerDrafts.Count > 0 && previewErr.Length == 0)
                {
                    var parts = previewCmd.Split('\n');
                    for (int li = 0; li < parts.Length; li++)
                    {
                        var line = parts[li];
                        var sp = line.IndexOf(' ');
                        if (sp > 0 && line.StartsWith('/'))
                        {
                            ImGui.TextColored(new Vector4(0.98f, 0.62f, 0.24f, 1f), "[喊话]");
                            ImGui.SameLine(0, 4f * scale);
                            ImGui.TextUnformatted(line[(sp + 1)..]);
                        }
                        else
                        {
                            ImGui.TextUnformatted(line);
                        }
                    }
                }
                else
                {
                    ImGui.TextColored(previewErr.Length > 0 ? AccentRed : TrainTheme.Color(ImGuiCol.TextDisabled), previewText);
                }
                ImGui.PopTextWrapPos();
            }
            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(2);

            ImGui.Spacing();

            // UTF-8 byte progress bar
            var frac = Math.Clamp(maxLineBytes / (float)HuntTriggerThanks.HardLineBytes, 0f, 1f);
            var barH = 5f * scale;
            var barW = ImGui.GetContentRegionAvail().X;
            var bPos = ImGui.GetCursorScreenPos();
            var bDraw = ImGui.GetWindowDrawList();
            bDraw.AddRectFilled(bPos, bPos + new Vector2(barW, barH), ImGui.GetColorU32(new Vector4(0.18f, 0.21f, 0.28f, 0.90f)), barH * 0.5f);
            if (frac > 0.002f)
                bDraw.AddRectFilled(bPos, bPos + new Vector2(barW * frac, barH), ImGui.GetColorU32(barColor), barH * 0.5f);
            ImGui.Dummy(new Vector2(barW, barH));

            var byteNote = _triggerDrafts.Count == 0
                ? $"长度：0 / {HuntTriggerThanks.HardLineBytes} 字节"
                : isSplit
                    ? $"单行最长：{maxLineBytes} / {HuntTriggerThanks.HardLineBytes} 字节（已自动拆成 {msgCount} 条发送）"
                    : $"长度：{maxLineBytes} / {HuntTriggerThanks.HardLineBytes} 字节（1条可发完）";
            ImGui.TextDisabled(byteNote);
            ImGui.SameLine(0, 12f * scale);
            var splitPref = _settings.AutoSplitThanksOverLimit;
            if (ImGui.Checkbox("超长自动拆分", ref splitPref))
            {
                _settings.AutoSplitThanksOverLimit = splitPref;
                _save();
            }
            if (ImGui.IsItemHovered())
                TextTooltip("超过 FF14 单条 500 字节上限时，自动按触发名单拆成多条 /sh 依次发出。");

            ImGui.TextDisabled("1人自动切单人，2人以上自动切共同触发 · 一条宏发出");
        });

        ImGui.Spacing();

        // ── Bottom Actions: [清空名单]     [取消] [保存] [保存并感谢] ──
        var validSave = _clearedRoster || _draftError.Length == 0;
        var canSendNow = validSave && _triggerDrafts.Count > 0 && previewErr.Length == 0 && SendBoundThanks != null && !_busy();

        ImGui.BeginDisabled(_clearedRoster || (_triggerDrafts.Count == 0 && _beforeEdit.Count == 0));
        var clearClicked = ImGui.Button("清空名单");
        Remember("trigger-clear");
        ImGui.EndDisabled();

        var cancelW = MathF.Max(ImGui.CalcTextSize("取消").X + pad, font * 3.8f);
        var saveW = MathF.Max(ImGui.CalcTextSize("保存").X + pad, font * 3.8f);
        var saveSendW = MathF.Max(ImGui.CalcTextSize("保存并感谢").X + pad, font * 6.0f);
        var rightBtnsW = cancelW + saveW + saveSendW + gap * 2f;
        var rightStart = ImGui.GetWindowContentRegionMax().X - rightBtnsW;
        if (rightStart >= ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + gap)
            ImGui.SameLine(rightStart);

        var cancelClicked = new TrainTheme(TrainButtonTone.Neutral).Button("取消", new Vector2(cancelW, 0));
        Remember("trigger-cancel");
        ImGui.SameLine(0, gap);
        ImGui.BeginDisabled(!validSave);
        var saveClicked = new TrainTheme(TrainButtonTone.Accent).Button("保存", new Vector2(saveW, 0));
        Remember("trigger-save");
        ImGui.EndDisabled();
        ImGui.SameLine(0, gap);
        ImGui.BeginDisabled(!canSendNow);
        ImGui.PushStyleColor(ImGuiCol.Button, AccentGreen with { W = 0.88f });
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, AccentGreen);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.09f, 0.60f, 0.28f, 1f));
        var saveAndThankClicked = ImGui.Button("保存并感谢", new Vector2(saveSendW, 0));
        ImGui.PopStyleColor(3);
        ImGui.EndDisabled();

        if (cancelClicked || ImGui.IsKeyPressed(ImGuiKey.Escape)) CloseThanks();
        else if (clearClicked) ClearTriggerDrafts(mob);
        else if (saveAndThankClicked && canSendNow)
        {
            var recipients = _triggerDrafts.ToArray();
            if (CommitTriggerCore(mob, recipients, closeWindow: true))
            {
                _thanksStatus = SendBoundThanks!(previewCmd, () => ReferenceEquals(_selectedSMob?.Invoke(), mob) || true);
            }
        }
        else if (saveClicked && validSave)
        {
            CommitTrigger(mob, _clearedRoster ? [] : _triggerDrafts.ToArray());
        }

        if (_thanksStatus.Length > 0 && _thanksWindow.IsOpen) MutedWrapped(_thanksStatus);
        else if (_draftError.Length > 0 && _thanksWindow.IsOpen && !_clearedRoster) MutedWrapped(_draftError);

        ImGui.PopID();
    }

    private void DrawInputWorldCombo(float width)
    {
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##TriggerInputWorld", _triggerInputWorldId == 0 ? "选择服务器" : _triggerInputWorldName, ImGuiComboFlags.HeightLarge))
        {
            foreach (var group in _thanksCatalog.DataCenters)
            {
                var choices = _thanksCatalog.VisibleWorlds(group);
                if (choices.Count == 0) continue;
                ImGui.Separator();
                ImGui.TextDisabled(group);
                foreach (var choice in choices)
                {
                    bool selected = _triggerInputWorldId == choice.WorldID;
                    if (ImGui.Selectable(choice.WorldName, selected))
                    {
                        _triggerInputWorldId = choice.WorldID;
                        _triggerInputWorldName = choice.WorldName;
                    }
                    Remember("thanks-world:" + choice.WorldID);
                    if (selected) ImGui.SetItemDefaultFocus();
                }
            }
            ImGui.EndCombo();
        }
        Remember("trigger-world:0");
    }

    private static void DrawThanksPillBadge(string text, Vector4 bg, float scale)
    {
        var pad = new Vector2(8f, 3f) * scale;
        var sz = ImGui.CalcTextSize(text) + pad * 2f;
        var pos = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + sz, ImGui.GetColorU32(bg), sz.Y * 0.5f);
        draw.AddText(pos + pad, ImGui.GetColorU32(Vector4.One), text);
        ImGui.Dummy(sz);
    }

    private void DrawThanksCardFrame(string id, Vector4 bg, Vector4 border, float scale, Action drawBody)
    {
        var padY = 8f * scale;
        var h = _thanksCardHeights.TryGetValue(id, out var measured) && measured > 20f ? measured : 84f * scale;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, bg);
        ImGui.PushStyleColor(ImGuiCol.Border, border);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f * scale, padY));
        if (ImGui.BeginChild(id, new Vector2(-1, h), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            drawBody();
            var contentEnd = ImGui.GetCursorPosY() + padY;
            if (MathF.Abs(contentEnd - h) > 1f)
                _thanksCardHeights[id] = MathF.Max(36f * scale, contentEnd);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
    }

    private void CommitTrigger(HuntTrainMob mob, HuntTrigger[] recipients) =>
        CommitTriggerCore(mob, recipients, closeWindow: true);

    private bool CommitTriggerCore(HuntTrainMob mob, HuntTrigger[] recipients, bool closeWindow)
    {
        if (!EditingCurrentTrigger(mob)) { CloseThanks(); return false; }
        int session = _editSession;
        try
        {
            if (!SaveTrigger!(mob, recipients) || !mob.MatchesTriggers(recipients))
            {
                _thanksStatus = "触发人未保存，请核对记录后重试。";
                return false;
            }
        }
        catch (Exception ex) { _thanksStatus = $"保存失败：{ex.Message}"; return false; }
        if (recipients.Length > 0 && _settings.RecordTriggerHistory(recipients))
        {
            try { _save(); } catch (Exception ex) { PluginLog.Warning(ex, "Could not save trigger history"); }
        }
        _leaderPreview = null;
        if (closeWindow && session == _editSession) CloseThanks();
        return true;
    }
}
