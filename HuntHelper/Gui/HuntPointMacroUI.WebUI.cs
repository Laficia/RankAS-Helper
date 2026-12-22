using System;
using System.Collections.Generic;
using System.Linq;
using HuntHelper.Gui.Native;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;

namespace HuntHelper.Gui;

public sealed partial class HuntPointMacroUI
{
    internal bool IsOpenForWebUi => _open;
    internal void SetOpenForWebUi(bool open) => _open = open;

    internal object WebUiSnapshot()
    {
        var entries = _library.Entries;
        var selected = SelectedCustom(entries);
        var sRecord = _selectedSMob?.Invoke();
        var curWorld = _currentWorld?.Invoke() ?? 0;

        var collection = _library.Collection
            .Select(id => FindEntry(entries, id))
            .OfType<HuntMacroEntry>()
            .Select(e => new
            {
                id = e.Id,
                name = e.Name,
                tab = e.Tab,
                builtIn = e.BuiltIn,
                copyOnly = e.CopyOnly,
                preview = EntryPreview(e, sRecord, curWorld),
                rank = e.SendRank(_sourceRank),
            })
            .ToArray();

        var customPages = entries
            .Where(e => !e.BuiltIn)
            .Select(e =>
            {
                var draft = _drafts.GetValueOrDefault(e.Id, (e.Name, e.Text));
                return new
                {
                    id = e.Id,
                    name = e.Name,
                    tab = e.Tab,
                    copyOnly = e.CopyOnly,
                    draftName = draft.Item1,
                    draftText = draft.Item2,
                    pinned = _library.Collection.Contains(e.Id),
                    preview = EntryPreview(e, sRecord, curWorld),
                };
            })
            .ToArray();

        var templates = _library.STrainTemplates
            .Select(t => new
            {
                id = t.Id,
                name = t.Name,
                text = t.Text,
                copyOnly = t.CopyOnly,
                rendered = t.TryRenderNativeText(sRecord, curWorld, out var r, FormatHuntName) ? r : t.Text,
            })
            .ToArray();

        var shouts = new[]
        {
            new { id = "a", label = _settings.AName ?? "A 报点", text = _settings.A ?? "" },
            new { id = "s", label = _settings.SName ?? "S 报点", text = _settings.S ?? "" },
            new { id = "thanks", label = "单人触发感谢", text = _settings.TriggerThanksTemplate ?? "" },
            new { id = "joint", label = "多人共同感谢", text = _settings.JointThanksTemplate ?? "" },
            new { id = "current", label = "当前目标报点", text = _settings.CurrentCallTemplate ?? "" },
            new { id = "split", label = "S 分流喊话", text = _settings.SplitShoutTemplate ?? "" },
            new { id = "queue", label = "排队进度喊话", text = _settings.QueueShoutTemplate ?? "" },
        };

        var targetPlayer = TargetPlayer?.Invoke();
        var presetRows = (_settings.TriggerPresets ?? new List<HuntTrigger>())
            .Where(t => t != null)
            .Select((t, i) => new { index = i, name = t.Name, worldId = t.WorldId, worldName = t.WorldName })
            .ToArray();
        var historyRows = (_settings.TriggerHistory ?? new List<HuntTrigger>())
            .Where(t => t != null)
            .Select((t, i) => new { index = i, name = t.Name, worldId = t.WorldId, worldName = t.WorldName })
            .ToArray();

        return new
        {
            visible = _open,
            sourceRank = selected?.SendRank(_sourceRank) ?? _sourceRank,
            selectedId = _selected,
            busy = _busy(),
            status = string.Join(" · ", new[] { _status, _sendStatus() }.Where(s => !string.IsNullOrWhiteSpace(s))),
            deletePendingId = _delete,
            deletePendingName = _delete == null ? "" : (_library.Find(_delete)?.Name ?? ""),
            collection,
            customPages,
            templates,
            selectedTemplateId = _templateId ?? templates.FirstOrDefault()?.id ?? "",
            shouts,
            etInput = _etInput,
            etResult = _etResult,
            variableHelp = VariableHelpText,
            commandHelp = GameCommandHelpText,
            quickTokens = CustomQuickTokens.Select(t => new { token = t.Token, tip = t.Tip }).ToArray(),
            targetPlayer = targetPlayer == null ? null : new
            {
                name = targetPlayer.Value.Name,
                worldId = targetPlayer.Value.WorldId,
                worldName = targetPlayer.Value.WorldName,
            },
            triggerPresets = presetRows,
            triggerHistory = historyRows,
            selectedSMobName = sRecord?.Name ?? "",
            selectedSMobWorld = sRecord?.WorldName ?? "",
        };
    }

    internal object WebUiDispatch(string key, string value, string target = "", bool after = false)
    {
        switch (key)
        {
            case "et-input":
                _etInput = value ?? "";
                UpdateEtResult();
                return new { ok = true, result = _etResult };
            case "shout-save":
                switch (target)
                {
                    case "a": _settings.A = value ?? ""; break;
                    case "s": _settings.S = value ?? ""; break;
                    case "thanks": _settings.TriggerThanksTemplate = value ?? ""; break;
                    case "joint": _settings.JointThanksTemplate = value ?? ""; break;
                    case "current": _settings.CurrentCallTemplate = value ?? ""; break;
                    case "split": _settings.SplitShoutTemplate = value ?? ""; break;
                    case "queue": _settings.QueueShoutTemplate = value ?? ""; break;
                }
                _settings.ShoutRevision++;
                _save();
                _status = "喊话模板已保存";
                return new { ok = true };
            case "shout-send":
                var textToSend = target switch
                {
                    "a" => _settings.A,
                    "s" => _settings.S,
                    "current" => _settings.CurrentCallTemplate,
                    "split" => _settings.SplitShoutTemplate,
                    "queue" => _settings.QueueShoutTemplate,
                    _ => "",
                };
                if (!_busy() && _send != null && !string.IsNullOrWhiteSpace(textToSend))
                    _send(textToSend, target == "a" ? "A" : "S");
                return new { ok = true };
            case "template-select":
                _templateId = value;
                return new { ok = true };
            case "template-copy":
                var tpl = _library.STrainTemplates.FirstOrDefault(t => t.Id == value);
                if (tpl != null)
                {
                    var txt = NativeTemplateText(tpl) ?? tpl.Text;
                    _status = CopyText(txt);
                }
                return new { ok = true };
            case "preset-add-target":
                if (TargetPlayer?.Invoke() is { } tp)
                {
                    if (_settings.AddTriggerPreset(new HuntTrigger(tp.Name, tp.WorldId, tp.WorldName)))
                    {
                        _save();
                        _status = $"已添加预设触发人：{tp.Name}@{tp.WorldName}";
                    }
                    else _status = "目标已在预设列表中或信息不完整";
                }
                else _status = "请先选中一名玩家作为目标";
                return new { ok = true };
            case "preset-remove-index":
                if (int.TryParse(value, out var remIdx) && _settings.RemoveTriggerPreset(remIdx))
                    _save();
                return new { ok = true };
            case "preset-move-index":
                if (int.TryParse(value, out var fromIdx))
                {
                    var toIdx = fromIdx + (after ? 1 : -1);
                    if (_settings.MoveTriggerPreset(fromIdx, toIdx)) _save();
                }
                return new { ok = true };
            case "history-promote":
                if (int.TryParse(value, out var hIdx) && hIdx >= 0 && hIdx < (_settings.TriggerHistory?.Count ?? 0))
                {
                    var person = _settings.TriggerHistory![hIdx];
                    if (_settings.AddTriggerPreset(person))
                    {
                        _save();
                        _status = $"已将 {person.Name}@{person.WorldName} 加入预设";
                    }
                }
                return new { ok = true };
            case "history-remove":
                if (int.TryParse(value, out var hrIdx) && _settings.RemoveTriggerHistory(hrIdx))
                    _save();
                return new { ok = true };
            case "history-clear":
                if (_settings.ClearTriggerHistory()) _save();
                return new { ok = true };
            default:
                NativeDispatch(new NativeFormRequest(key, value ?? "", target ?? "", after));
                return new { ok = true };
        }
    }
}
