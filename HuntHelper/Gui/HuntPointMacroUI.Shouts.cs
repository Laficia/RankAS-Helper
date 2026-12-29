using Dalamud.Bindings.ImGui;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace HuntHelper.Gui;

public sealed partial class HuntPointMacroUI
{
    private readonly TrainToolWindow _shoutWindow = new("喊话模板###HHTShoutTemplates", 33);
    internal Func<string>? ReadRiftMacro { get; set; }
    internal Action<string>? WriteRiftMacro { get; set; }
    private static readonly (string Label, (string Key, string Label)[] Items)[] ShoutGroups =
    [
        ("报点", [("a", "A 报点"), ("a80", "A 80%播报"), ("traffic", "堵车宏"), ("transfer", "转站宏"), ("s", "S 报点"), ("current", "当前站"), ("rift", "狭缝点位"), ("split", "分流宏"), ("queue", "排队宏")]),
        ("报时", [("unset", "未定"), ("et", "ET"), ("lt", "LT"), ("countdown", "LT 倒计时")]),
        ("感谢", [("thanks", "感谢触发"), ("joint", "共同触发")])
    ];
    private readonly string[] _lastShout = ["a", "unset", "thanks"];
    private readonly Dictionary<string, string> _shoutNames = new();
    private int _shoutGroup;
    private string _shoutKey = "a", _shoutStatus = "", _shoutPreview = "", _shoutError = "";
    private (string Key, string Draft)? _previewedShout;
    private readonly Dictionary<string, string> _shoutDrafts = new();

    private void ToggleShouts()
    {
        _shoutWindow.Toggle();
        if (!_shoutWindow.IsOpen) return;
        OpenShoutEditor(_openedFromRank == "S" ? "s" : "a");
    }

    private void OpenShoutEditor(string rank)
    {
        if (!_shoutWindow.IsOpen) _shoutWindow.Toggle();
        SelectShout(0, rank == "s" ? "s" : "a");
    }

    private void SelectShout(int group, string key)
    {
        _shoutGroup = group;
        _shoutKey = _lastShout[group] = key;
        _shoutStatus = "";
    }

    private void ToggleShoutPin(string key)
    {
        var before = _settings.Collection.ToList();
        try
        {
            if (_library.Collection.Contains(key)) _library.Unpin(key);
            else _library.Pin(key);
            _save();
            _shoutStatus = "";
        }
        catch
        {
            _settings.Collection = before;
            _shoutStatus = "宏集合保存失败，请重试";
        }
    }

    private string ShoutText(string key, bool defaults = false) => key switch
    {
        "a" => defaults ? HuntPointMacroSettings.DefaultTemplate : _settings.A,
        "a80" => defaults ? HuntPointMacroSettings.DefaultAAuto80Call : (string.IsNullOrWhiteSpace(_settings.AAuto80CallTemplate) ? HuntPointMacroSettings.DefaultAAuto80Call : _settings.AAuto80CallTemplate),
        "traffic" => defaults ? HuntPointMacroSettings.DefaultTrafficMacro : (string.IsNullOrWhiteSpace(_settings.TrafficMacroTemplate) ? HuntPointMacroSettings.DefaultTrafficMacro : _settings.TrafficMacroTemplate),
        "transfer" => defaults ? HuntPointMacroSettings.DefaultTransferMacroText :
            (_settings.Custom?.FirstOrDefault(m => m.Id == HuntPointMacroSettings.DefaultTransferMacroId)?.Text is { } transferText && !string.IsNullOrWhiteSpace(transferText)
                ? transferText
                : HuntPointMacroSettings.DefaultTransferMacroText),
        "s" => defaults ? HuntPointMacroSettings.DefaultSTemplate : _settings.S,
        "current" => defaults ? HuntPointMacroSettings.DefaultCurrentCall : _settings.CurrentCallTemplate,
        "thanks" => defaults ? HuntPointMacroSettings.DefaultTriggerThanksTemplate : _settings.TriggerThanksTemplate,
        "joint" => defaults ? HuntPointMacroSettings.DefaultJointThanksTemplate : _settings.JointThanksTemplate,
        "rift" => defaults ? HuntPointMacroSettings.DefaultRiftMacro : ReadRiftMacro?.Invoke() ?? HuntPointMacroSettings.DefaultRiftMacro,
        "split" => defaults ? HuntPointMacroSettings.DefaultSplitMacro : (string.IsNullOrWhiteSpace(_settings.SplitShoutTemplate) ? HuntPointMacroSettings.DefaultSplitMacro : _settings.SplitShoutTemplate),
        "queue" => defaults ? HuntPointMacroSettings.DefaultQueueShoutMacro : (string.IsNullOrWhiteSpace(_settings.QueueShoutTemplate) ? HuntPointMacroSettings.DefaultQueueShoutMacro : _settings.QueueShoutTemplate),
        _ => !defaults && _settings.ReportTemplates.TryGetValue(key, out var value) ? value : HuntSTrainTemplates.DefaultReport(key),
    };

    private void SetShoutText(string key, string value)
    {
        switch (key)
        {
            case "a": _settings.A = value; break;
            case "a80": _settings.AAuto80CallTemplate = value; break;
            case "traffic": _settings.TrafficMacroTemplate = value; break;
            case "transfer":
                _settings.Custom ??= new();
                var transfer = _settings.Custom.FirstOrDefault(m => m.Id == HuntPointMacroSettings.DefaultTransferMacroId);
                if (transfer == null)
                    _settings.Custom.Add(new Utilities.HuntCustomMacro { Id = HuntPointMacroSettings.DefaultTransferMacroId, Name = "转站宏", Text = value });
                else
                    transfer.Text = value;
                break;
            case "s": _settings.S = value; break;
            case "current": _settings.CurrentCallTemplate = value; break;
            case "split": _settings.SplitShoutTemplate = value; break;
            case "queue": _settings.QueueShoutTemplate = value; break;
            case "thanks": _settings.TriggerThanksTemplate = value; break;
            case "joint": _settings.JointThanksTemplate = value; break;
            default:
                if (value == HuntSTrainTemplates.DefaultReport(key)) _settings.ReportTemplates.Remove(key);
                else _settings.ReportTemplates[key] = value;
                break;
        }
    }

    private void SaveShout(string key, string text)
    {
        try
        {
            if (key == "rift")
            {
                if (WriteRiftMacro == null) { _shoutStatus = "狭缝模块尚未就绪。"; return; }
                WriteRiftMacro(text);
            }
            else
            {
                var previous = ShoutText(key);
                string? previousName = key is "a" or "s" ? _library.Find(key)!.Name : null;
                if (previousName != null)
                    _library.Save(key, _shoutNames.GetValueOrDefault(key, previousName), text);
                else SetShoutText(key, text);
                try { _save(); }
                catch
                {
                    if (previousName != null) _library.Save(key, previousName, previous);
                    else SetShoutText(key, previous);
                    throw;
                }
                _settings.ShoutRevision++;
            }
            _shoutDrafts.Remove(key);
            _shoutNames.Remove(key);
            if (key == "transfer") _drafts.Remove(HuntPointMacroSettings.DefaultTransferMacroId);
            _shoutStatus = "已保存";
        }
        catch (Exception ex) { _shoutStatus = "保存失败，草稿已保留。" + ex.Message; }
    }

    private void PreviewShout(string key, string draft)
    {
        if (_previewedShout == (key, draft)) return;
        _previewedShout = (key, draft);
        _shoutPreview = _shoutError = "";
        if (key is "thanks" or "joint")
        {
            HuntTriggerThanks.TryFormatList(draft, ["甲@银泪湖", "乙@水晶塔"], out _shoutPreview, out _shoutError);
            return;
        }
        bool timed = key is "et" or "lt" or "countdown";
        if (timed && !draft.Contains("<时间>")) { _shoutError = "请保留 <时间>，用于填入开怪时间。"; return; }
        if ((!timed && key != "queue" && draft.Contains("<时间>")) || draft.Contains("<名单>") || draft.Contains("<ID>", StringComparison.OrdinalIgnoreCase))
        { _shoutError = "该模板不支持这些时间或名单变量。"; return; }
        try
        {
            var previewDraft = key == "queue"
                ? draft.Replace("<人数>", "35").Replace("<时间>", "2分钟").Replace("<目标服>", "红茶川")
                : draft.Replace("<时间>", "12:30");
            var example = HuntPointMacro.ExampleText(previewDraft, key is "a" or "a80" or "traffic" or "transfer" ? "A" : "S");
            var expandedExample = example
                .Replace("<flag>", "点位", StringComparison.OrdinalIgnoreCase)
                .Replace("<水晶坐标>", "水晶附近点位", StringComparison.OrdinalIgnoreCase)
                .Replace("<大水晶坐标>", "水晶附近点位", StringComparison.OrdinalIgnoreCase)
                .Replace("<水晶flag>", "水晶附近点位", StringComparison.OrdinalIgnoreCase);
            var lines = HuntPointChatDelivery.Build(HuntPointMacro.Expand(expandedExample, null, key is "a" or "a80" or "traffic" or "transfer" ? "A" : "S", 0));
            if (!lines.Any(l => !l.IsWaitOnly)) { _shoutError = "请填写喊话内容。"; return; }
            if (key is not ("a" or "a80" or "traffic" or "transfer" or "s" or "rift" or "split" or "queue") && (lines.Count != 1 ||
                !HuntPointMacro.IsChatCommand(lines[0].Channel) || lines[0].WaitSeconds > 0))
            { _shoutError = "请填写单行聊天宏，如 /sh 喊话内容。"; return; }
            _shoutPreview = example;
        }
        catch (ArgumentException ex) { _shoutError = ex.Message; }
    }

    private void DrawShoutTemplates()
    {
        var font = ImGui.GetFontSize();
        var scale = font / 14f;
        var neutral = new TrainTheme(TrainButtonTone.Neutral);
        var accent = new TrainTheme(TrainButtonTone.Accent);
        var height = Math.Max(ImGui.GetFrameHeight(), 27 * scale);
        var spacing = MathF.Ceiling(6 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(spacing, spacing));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6, 4) * scale);
        var width = ImGui.GetContentRegionAvail().X;

        // Keep each category's last choice while moving between the three groups.
        var groupWidth = MathF.Floor((width - 2 * spacing) / 3);
        for (var i = 0; i < ShoutGroups.Length; i++)
        {
            if (i != 0) ImGui.SameLine();
            if ((i == _shoutGroup ? accent : neutral).Button(ShoutGroups[i].Label, new(groupWidth, height)))
                SelectShout(i, _lastShout[i]);
            Remember("shout-group:" + i);
        }

        var items = ShoutGroups[_shoutGroup].Items;
        var columns = Math.Clamp((int)((width + spacing) / (font * 6 + spacing)), 1, items.Length);
        var choiceWidth = MathF.Floor((width + spacing) / columns - spacing);
        for (var i = 0; i < items.Length; i++)
        {
            var option = items[i];
            if (i % columns != 0) ImGui.SameLine();
            var selected = option.Key == _shoutKey;
            ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
            if (ImGui.Button(option.Label + "###shout-" + option.Key, new Vector2(choiceWidth, height)))
                SelectShout(_shoutGroup, option.Key);
            ImGui.PopStyleColor();
            Remember("shout-choice:" + option.Key);
            var edge = ImGui.GetItemRectMax();
            var left = ImGui.GetItemRectMin().X;
            var draw = ImGui.GetWindowDrawList();
            if (selected)
                draw.AddRectFilled(new(left, edge.Y - 2 * scale), edge, ImGui.GetColorU32(ImGuiCol.CheckMark), 2 * scale);
            if (_shoutDrafts.ContainsKey(option.Key) || _shoutNames.ContainsKey(option.Key))
                draw.AddCircleFilled(new(edge.X - 4 * scale, edge.Y - height + 5 * scale), 2 * scale, ImGui.GetColorU32(ImGuiCol.PlotHistogram));
            if (ImGui.IsItemHovered()) TextTooltip(_shoutDrafts.GetValueOrDefault(option.Key) ?? ShoutText(option.Key));
        }

        var key = _shoutKey;
        ImGui.PushID(key);
        if (key is "a" or "s")
        {
            var entry = _library.Find(key)!;
            var name = _shoutNames.GetValueOrDefault(key, entry.Name);
            var pinned = _library.Collection.Contains(key);
            var pinLabel = pinned ? "移出宏集合" : "加入宏集合";
            var pinWidth = ImGui.CalcTextSize(pinLabel).X + 18 * scale;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("快捷名称");
            ImGui.SameLine();
            var sameLine = ImGui.GetContentRegionAvail().X >= pinWidth + spacing + 6 * font;
            ImGui.SetNextItemWidth(sameLine ? ImGui.GetContentRegionAvail().X - pinWidth - spacing : -1);
            if (ImGui.InputText("##ShortcutName", ref name, 80))
            {
                _shoutNames[key] = name;
                _shoutStatus = "";
            }
            Remember("shout-name");
            if (sameLine) ImGui.SameLine();
            if (neutral.Button(pinLabel, new(pinWidth, ImGui.GetFrameHeight()))) ToggleShoutPin(key);
            Remember("shout-pin");
        }

        var hint = key switch
        {
            "thanks" or "joint" => "<名单> 触发人列表，兼容 <ID>@<服务器> ｜ <共同词> 在单人时为空、≥2人时展开为「共同」（一条宏即可自动通吃）",
            "et" or "lt" or "countdown" => "<时间> 开怪时间 ｜游戏实时替换：<t> 目标  <targethpp> 血量  <pos> 位置  <hpp>",
            "current" or "unset" => "游戏实时替换：<t> 当前目标  <targethpp> 目标血量  <pos> 当前位置  <hpp> 自身血量",
            "a80" => "A 怪血量降至 80% 时自动播报（需在设置开启「自动播报」）。未选中目标时自动替为怪名、实测血量%与怪坐标旗标",
            "traffic" => "堵车宏（需在「功能」窗口开启「堵车模式」开关）。无分线时 <flag> 自动替换为下一只 A 怪最近大水晶；有分线时直接发 A 怪点位",
            "transfer" => "转站宏（用于 A 车悬浮条「转站」按钮与宏集合），目标固定为下一服第一只存活 A 怪。支持多行与 <wait.N>",
            "rift" => "<记录服务器> 狭缝所在服  <flag> 狭缝点位 ｜游戏实时替换：<pos>",
            "split" => "点击 S 车顶部「分流宏」按钮发送，支持多行与 <wait.N> ｜游戏实时：<pos> <t>",
            "queue" => "点击跨服排队/队尾胶囊发送。<人数> 当前排队/队尾人数  <时间> 预计等待（如 2分钟 / 45秒）  <目标服> 目标服务器",
            "s" => "用于 S 车坐标和下一站。<服务器> 同服显示本地  <名字> 怪名  <flag> 点位 ｜游戏实时：<t> <targethpp> <pos>",
            _ => "<服务器> 同服显示本地  <名字> 怪名  <flag> 记录点位  <水晶坐标> 最近水晶略微错开 ｜游戏实时：<t> <targethpp> <pos>",
        };
        (string Token, string Tip)[] quickTokens = key switch
        {
            "thanks" or "joint" => [("<名单>", "触发人列表"), ("<共同词>", "单人为空，≥2人自动展开为「共同」"), ("<ID>@<服务器>", "触发人单人格式")],
            "et" or "lt" or "countdown" => [("<时间>", "计划开怪时间"), ("<t>", "当前目标（游戏实时替换）"), ("<targethpp>", "目标血量%（游戏实时替换）"), ("<pos>", "玩家当前位置（游戏实时替换）")],
            "current" or "unset" => [("<t>", "当前目标（游戏实时替换）"), ("<targethpp>", "目标血量%（游戏实时替换）"), ("<pos>", "玩家当前位置（游戏实时替换）"), ("<hpp>", "自身血量%（游戏实时替换）")],
            "a80" => [("<t>", "当前目标（未选中时自动替换为怪名）"), ("<targethpp>", "目标血量%（未选中时自动替换实测%）"), ("<pos>", "玩家位置（未选中时自动替换怪坐标旗标）"), ("<名字>", "记录怪物名"), ("<flag>", "记录点位链接")],
            "traffic" => [("<flag>", "自动取大水晶（无分线）或 A 怪点位（有分线）"), ("<名字>", "记录怪物名"), ("<服务器>", "同服显示本地"), ("<分线>", "分线编号")],
            "transfer" => [("<服务器>", "下一站服务器名"), ("<水晶坐标>", "最近大水晶附近点位（略微错开不挡点击）"), ("<flag>", "记录点位链接"), ("<名字>", "记录怪物名"), ("<wait.3>", "延迟3秒再发下一行")],
            "rift" => [("<记录服务器>", "狭缝所在服务器"), ("<flag>", "狭缝点位链接"), ("<pos>", "玩家当前位置（游戏实时替换）")],
            "split" => [("<wait.2>", "延迟2秒再发下一行"), ("<pos>", "玩家当前位置（游戏实时替换）"), ("<t>", "当前目标（游戏实时替换）")],
            "queue" => [("<人数>", "排队/队尾人数"), ("<时间>", "预计等待时间（如 2分钟）"), ("<目标服>", "目标服务器名"), ("<wait.2>", "延迟2秒再发下一行")],
            "a" => [("<名字>", "记录怪物名"), ("<服务器>", "同服显示本地"), ("<flag>", "记录点位链接"), ("<水晶坐标>", "最近大水晶附近点位（略微错开不挡点击）"), ("<t>", "当前目标（游戏实时替换）"), ("<targethpp>", "目标血量%（游戏实时替换）"), ("<pos>", "玩家当前位置（游戏实时替换）")],
            _ => [("<名字>", "记录怪物名"), ("<服务器>", "同服显示本地"), ("<flag>", "记录点位链接"), ("<t>", "当前目标（游戏实时替换）"), ("<targethpp>", "目标血量%（游戏实时替换）"), ("<pos>", "玩家当前位置（游戏实时替换）")],
        };
        var draft = _shoutDrafts.GetValueOrDefault(key) ?? ShoutText(key);
        var dirty = _shoutDrafts.ContainsKey(key) || _shoutNames.ContainsKey(key);
        ImGui.TextUnformatted("喊话内容");
        if (dirty)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("· 未保存");
        }
        if (ImGui.InputTextMultiline("##ShoutText", ref draft, 6000, new Vector2(-1, font * 5.4f)))
        {
            _shoutDrafts[key] = draft;
            _shoutStatus = "";
        }
        Remember("shout-text");
        if (DrawTokenChips("shout-insert:", quickTokens, scale, ref draft, singleRow: false))
        {
            _shoutDrafts[key] = draft;
            _shoutStatus = "";
        }
        MutedWrapped(hint);
        PreviewShout(key, draft);
        var invalid = _shoutError.Length > 0;
        var tint = TrainTheme.Color(invalid ? ImGuiCol.PlotHistogram : ImGuiCol.CheckMark);
        var preview = invalid ? _shoutError : _shoutPreview;
        var pad = new Vector2(10, 7) * scale;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, pad);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, ImGui.GetColorU32(ImGuiCol.FrameBg, .47f));
        ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Zero);
        if (ImGui.BeginChild("##ShoutPreview", new Vector2(0, font * 4.5f + pad.Y * 2), true))
        {
            var start = ImGui.GetWindowPos();
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(start + new Vector2(1, pad.Y), start + new Vector2(1 + 2 * scale, ImGui.GetWindowHeight() - pad.Y),
                ImGui.GetColorU32(tint), scale);
            ImGui.TextColored(Vector4.Lerp(TrainTheme.Color(ImGuiCol.Text), tint, .5f), invalid ? "请检查模板" : "发送预览");
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted(preview);
            Remember("shout-preview");
            ImGui.PopTextWrapPos();
        }
        ImGui.EndChild();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar();

        var actionWidth = MathF.Floor((width - spacing * 2) / 3);
        var oneRow = actionWidth >= font * 4 + 14 * scale;
        var size = new Vector2(oneRow ? actionWidth : width, height);
        ImGui.BeginDisabled(invalid);
        if (accent.Button("保存模板", size)) SaveShout(key, draft);
        Remember("shout-save");
        ImGui.EndDisabled();
        if (oneRow) ImGui.SameLine();
        ImGui.BeginDisabled(!dirty);
        if (neutral.Button("撤销修改", size))
        {
            _shoutDrafts.Remove(key);
            _shoutNames.Remove(key);
            _shoutStatus = "";
        }
        Remember("shout-undo");
        ImGui.EndDisabled();
        if (oneRow) ImGui.SameLine();
        if (neutral.Button("恢复默认", size))
        {
            _shoutDrafts[key] = ShoutText(key, true);
            _shoutStatus = "已载入默认文案，保存后生效";
        }
        Remember("shout-reset");
        if (_shoutStatus.Length > 0) MutedWrapped(_shoutStatus);
        ImGui.Separator();
        var shareW = MathF.Floor((width - spacing) / 2f);
        if (neutral.Button("复制宏配置码", new Vector2(shareW, height)))
        {
            try
            {
                var code = HuntMacroShareCode.Export(_settings, ReadRiftMacro?.Invoke());
                ImGui.SetClipboardText(code);
                _shoutStatus = "已复制全部喊话宏配置码（含转站宏/堵车宏/报点/报时/感谢/狭缝）";
            }
            catch (Exception ex) { _shoutStatus = "复制配置码失败：" + ex.Message; }
        }
        if (ImGui.IsItemHovered()) TextTooltip("将全部喊话模板打包为 HHTMAC1 配置码复制到剪贴板，方便换电脑或分享。");
        ImGui.SameLine();
        if (neutral.Button("粘贴导入配置码", new Vector2(shareW, height)))
        {
            string clip = "";
            try { clip = ImGui.GetClipboardText() ?? ""; } catch { }
            if (HuntMacroShareCode.TryImport(clip, _settings, out var importedRift, out var importErr))
            {
                try
                {
                    if (importedRift != null) WriteRiftMacro?.Invoke(importedRift);
                    _save();
                    _shoutDrafts.Clear();
                    _shoutNames.Clear();
                    _drafts.Remove(HuntPointMacroSettings.DefaultTransferMacroId);
                    _previewedShout = null;
                    _shoutStatus = "已导入并保存全部喊话宏配置";
                }
                catch (Exception ex) { _shoutStatus = "导入保存失败：" + ex.Message; }
            }
            else
            {
                _shoutStatus = importErr;
            }
        }
        if (ImGui.IsItemHovered()) TextTooltip("从剪贴板读取 HHTMAC1 配置码并覆盖保存喊话模板（不会影响自定义宏列表和车序）。");
        ImGui.PopID();
        ImGui.PopStyleVar(2);
    }
}
