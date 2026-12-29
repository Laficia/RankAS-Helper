using HuntHelper.Managers.Hunts.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HuntHelper.Utilities;

internal static class HuntTriggerThanks
{
    internal const string DefaultTemplate = HuntPointMacroSettings.DefaultTriggerThanksTemplate;
    internal const int SafeLineBytes = 480;
    internal const int HardLineBytes = 500;

    internal static int MeasureUtf8Bytes(string? text) =>
        string.IsNullOrEmpty(text) ? 0 : System.Text.Encoding.UTF8.GetByteCount(text);

    /// <summary>
    /// Automatically chooses wording for 1 vs 2+ triggers with zero manual mode selection:
    /// - If singleTemplate uses &lt;共同词&gt;, always uses singleTemplate (&lt;共同词&gt; expands to "" for 1, "共同" for 2+).
    /// - Otherwise uses singleTemplate for 1 player and jointTemplate for 2+ players.
    /// </summary>
    internal static bool TryRenderAuto(
        string singleTemplate,
        string jointTemplate,
        IReadOnlyList<HuntTrigger> people,
        HuntFinderWorldCatalog catalog,
        out string command,
        out string error)
    {
        var chosen = !string.IsNullOrWhiteSpace(singleTemplate) && singleTemplate.Contains("<共同词>", StringComparison.Ordinal)
            ? singleTemplate
            : (people.Count >= 2 && !string.IsNullOrWhiteSpace(jointTemplate) ? jointTemplate : singleTemplate);
        return TryRenderStandard(chosen, people, catalog, out command, out error);
    }

    /// <summary>
    /// Builds ready-to-send command(s) for 1+ triggers. If a single shout exceeds 500 UTF-8 bytes
    /// and allowSplit is true, splits people greedily into multiple valid /sh lines separated by '\n'.
    /// </summary>
    internal static bool TryBuildAutoCommands(
        string singleTemplate,
        string jointTemplate,
        IReadOnlyList<HuntTrigger> people,
        HuntFinderWorldCatalog catalog,
        bool allowSplit,
        out string command,
        out string error,
        out int messageCount,
        out int maxLineBytes)
    {
        command = "";
        error = "";
        messageCount = 0;
        maxLineBytes = 0;
        if (people.Count == 0) { error = "请先添加触发人。"; return false; }

        if (TryRenderAuto(singleTemplate, jointTemplate, people, catalog, out var singleCmd, out var singleErr))
        {
            command = singleCmd;
            messageCount = 1;
            maxLineBytes = MeasureUtf8Bytes(singleCmd);
            return true;
        }

        if (!allowSplit || people.Count <= 1 || !singleErr.Contains("500 字节", StringComparison.Ordinal))
        {
            error = singleErr;
            return false;
        }

        var lines = new List<string>();
        var idx = 0;
        while (idx < people.Count)
        {
            var batch = new List<HuntTrigger>();
            string? lastValid = null;
            while (idx < people.Count)
            {
                batch.Add(people[idx]);
                if (TryRenderAuto(singleTemplate, jointTemplate, batch, catalog, out var candidate, out _))
                {
                    lastValid = candidate;
                    idx++;
                }
                else
                {
                    batch.RemoveAt(batch.Count - 1);
                    break;
                }
            }
            if (lastValid == null || batch.Count == 0)
            {
                error = "单个触发人已超出聊天字节上限，无法自动拆分。";
                return false;
            }
            lines.Add(lastValid);
            var b = MeasureUtf8Bytes(lastValid);
            if (b > maxLineBytes) maxLineBytes = b;
        }

        command = string.Join("\n", lines);
        messageCount = lines.Count;
        return true;
    }

    internal static bool TryRender(string template, string playerName, HuntFinderWorldCatalog catalog, uint worldId,
        out string command, out string error)
    {
        command = "";
        return TryValidateRecipient(playerName, catalog, worldId, out var world, out error) &&
            TryFormat(template, playerName.Trim(), world, out command, out error);
    }

    internal static bool TryRenderStandard(IReadOnlyList<HuntTrigger> people, HuntFinderWorldCatalog catalog,
        out string command, out string error) => TryRenderStandard(DefaultTemplate, people, catalog, out command, out error);

    internal static bool TryRenderJoint(IReadOnlyList<HuntTrigger> people, HuntFinderWorldCatalog catalog,
        out string command, out string error) =>
        TryRenderStandard(HuntPointMacroSettings.DefaultJointThanksTemplate, people, catalog, out command, out error);

    internal static bool TryRenderStandard(string template, IReadOnlyList<HuntTrigger> people, HuntFinderWorldCatalog catalog,
        out string command, out string error)
    {
        command = "";
        if (people.Count == 0) { error = "请先填写触发人。"; return false; }
        var names = new List<string>(people.Count);
        foreach (var person in people)
        {
            if (!TryValidateRecipient(person.Name, catalog, person.WorldId, out var world, out error)) return false;
            if (world != person.WorldName) { error = "触发人服务器信息有变，请重新选择。"; return false; }
            var label = $"{person.Name.Trim()}@{world}";
            if (names.Contains(label, StringComparer.OrdinalIgnoreCase)) { error = "触发人重复，请核对名单。"; return false; }
            names.Add(label);
        }
        return TryFormatList(template, names, out command, out error);
    }

    private static readonly char[] TriggerSeparators = [' ', '\t', '\u3000', '@', '＠', '·', '-', '－', '—', ','];

    /// <summary>
    /// Parses pasted text such as "欢年眷 沃仙", "欢年眷@沃仙曦染", or "梦羽 传承录"
    /// into a player ID and unique server match.
    /// </summary>
    internal static bool TryParseNameAndWorld(string raw, HuntFinderWorldCatalog catalog,
        out string playerName, out uint worldId, out string worldName)
    {
        playerName = "";
        worldId = 0;
        worldName = "";
        if (string.IsNullOrWhiteSpace(raw) || catalog.Worlds.Count == 0) return false;
        var trimmed = raw.Trim();

        // Try "ID Server" (e.g. "欢年眷 沃仙").
        var lastSep = trimmed.LastIndexOfAny(TriggerSeparators);
        if (lastSep > 0 && lastSep < trimmed.Length - 1)
        {
            var idPart = trimmed[..lastSep].Trim();
            var worldPart = trimmed[(lastSep + 1)..].Trim();
            if (TryMatchWorld(worldPart, catalog, out var match) && idPart.Length > 0 && HuntTrigger.IsValidName(idPart))
            {
                playerName = idPart;
                worldId = match.WorldID;
                worldName = match.WorldName;
                return true;
            }
        }

        // Try "Server ID" (e.g. "梦羽 传承录").
        var firstSep = trimmed.IndexOfAny(TriggerSeparators);
        if (firstSep > 0 && firstSep < trimmed.Length - 1)
        {
            var worldPart = trimmed[..firstSep].Trim();
            var idPart = trimmed[(firstSep + 1)..].Trim();
            if (TryMatchWorld(worldPart, catalog, out var match) && idPart.Length > 0 && HuntTrigger.IsValidName(idPart))
            {
                playerName = idPart;
                worldId = match.WorldID;
                worldName = match.WorldName;
                return true;
            }
        }

        return false;
    }

    private static bool TryMatchWorld(string worldPart, HuntFinderWorldCatalog catalog, out HuntTrainWorld match)
    {
        match = null!;
        if (worldPart.Length < 2) return false;
        foreach (var w in catalog.Worlds)
        {
            if (string.Equals(w.WorldName, worldPart, StringComparison.OrdinalIgnoreCase))
            {
                match = w;
                return true;
            }
        }
        HuntTrainWorld? prefix = null;
        foreach (var w in catalog.Worlds)
        {
            if (w.WorldName.StartsWith(worldPart, StringComparison.OrdinalIgnoreCase))
            {
                if (prefix != null) return false;
                prefix = w;
            }
        }
        if (prefix == null) return false;
        match = prefix;
        return true;
    }

    internal static bool TryValidateRecipient(string playerName, HuntFinderWorldCatalog catalog, uint worldId,
        out string worldName, out string error)
    {
        worldName = "";
        if (string.IsNullOrWhiteSpace(playerName)) { error = "请输入触发者的角色名。"; return false; }
        if (!HuntTrigger.IsValidName(playerName))
        { error = "角色名中含有无效字符，请只输入角色名。"; return false; }
        var world = catalog.Find(worldId);
        if (worldId == 0 || world == null) { error = "请选择触发者所在的服务器。"; return false; }
        worldName = world.WorldName;
        error = "";
        return true;
    }

    internal static bool TryValidateTemplate(string template, out string error) =>
        TryFormat(template, "A", "红玉海", out _, out error);

    private static bool IsUnsafeText(char ch) => char.IsControl(ch)
        || char.GetUnicodeCategory(ch) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    private static bool TryFormat(string template, string id, string world, out string command, out string error) =>
        TryFormatList(template, [$"{id}@{world}"], out command, out error);

    internal static bool TryFormatList(string template, IReadOnlyList<string> labels, out string command, out string error)
    {
        command = "";
        if (string.IsNullOrWhiteSpace(template) || template.Any(IsUnsafeText))
        { error = "请填写单行聊天宏。"; return false; }
        // Expand the whole player fragment for each entry, preserving older templates such as <ID>（<服务器>）.
        var text = template.Trim();
        if (text.Contains("<共同词>", StringComparison.Ordinal))
            text = text.Replace("<共同词>", labels.Count >= 2 ? "共同" : "", StringComparison.Ordinal);
        if (text.Contains("<名单>", StringComparison.Ordinal))
            text = text.Replace("<名单>", string.Join("、", labels), StringComparison.Ordinal);
        else
        {
            var id = text.IndexOf("<ID>", StringComparison.OrdinalIgnoreCase);
            var world = text.IndexOf("<服务器>", StringComparison.Ordinal);
            if (id < 0 || world < 0) { error = "请用 <名单> 或 <ID>@<服务器> 表示触发人。"; return false; }
            int from = Math.Min(id, world), to = Math.Max(id + "<ID>".Length, world + "<服务器>".Length);
            if (to < text.Length && text[to] is ')' or '）' or ']' or '】')
            {
                var opening = text[to] switch { ')' => '(', '）' => '（', ']' => '[', _ => '【' };
                if (text.AsSpan(from, to - from).Contains(opening)) to++;
            }
            var fragment = text[from..to];
            var expanded = labels.Select(label =>
            {
                var at = label.LastIndexOf('@');
                return fragment.Replace("<ID>", label[..at], StringComparison.OrdinalIgnoreCase)
                    .Replace("<服务器>", label[(at + 1)..], StringComparison.Ordinal);
            });
            text = text[..from] + string.Join("、", expanded) + text[to..];
        }
        if (text.Contains("<ID>", StringComparison.OrdinalIgnoreCase) || text.Contains("<服务器>", StringComparison.Ordinal))
        { error = "请只填写一处触发人名单。"; return false; }
        return TryCommand(text, out command, out error);
    }

    private static bool TryCommand(string text, out string command, out string error)
    {
        command = "";
        try
        {
            var line = HuntPointChatDelivery.Build(HuntPointMacro.Expand(text, null, "S", 0))[0];
            if (!HuntPointMacro.IsChatCommand(line.Channel) || line.WaitSeconds != 0)
            { error = "请使用单行聊天命令，例如 /sh 感谢【<ID>@<服务器>】。"; return false; }
            command = line.Text;
            error = "";
            return true;
        }
        catch (ArgumentException ex) { error = ex.Message; return false; }
    }
}
