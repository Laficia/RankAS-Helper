using HuntHelper.Managers.Hunts.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace HuntHelper.Utilities;

public sealed class HuntPointMacroSettings
{
    public const int CurrentDefaultsVersion = 5;
    public const string DefaultTemplate = "/sh Make...狩猎..Gre..a...t..... (¦3[▓▓]<名字><flag>";
    public const string DefaultCustomMacroText = "/sh 下一站【<服务器>】<名字><flag>";
    public const string DefaultSTemplate = "/sh \uE048无\uE083\uE083下一站\uE0DA【<服务器>】<名字><flag>，请等待触发倒计时/定\uE0D2，不要抢开！\uE048";
    public const string DefaultTriggerThanksTemplate = "/sh 感谢本S的触发【<ID>@<服务器>】";
    public const string DefaultJointThanksTemplate = "/sh 感谢【<名单>】的共同触发";
    public const string DefaultCurrentCall = "/sh \uE034【<t>】这是什么库啵？原来是\uE071/\uE083级恶名精英在<pos>，血量<targethpp>\uE034";
    public const string DefaultAAuto80Call = "/sh \uE034【<t>】这是什么库啵？原来是\uE071级恶名精英在<pos>，血量<targethpp>\uE034";
    public const string DefaultTrafficMacro = "/sh 在这里<flag>取景一下，等等库啵！";
    public const string DefaultTransferMacroText = "/sh 下一站\uE034【<服务器>】<水晶坐标>\uE034  <wait.3>\n/sh \uE034约5分钟后发车\uE034 <wait.3>";
    public const string DefaultRiftMacro = "/sh 请有小异亚的玩家携带小异亚前往\uE0DA<记录服务器><flag>触发";
    public const string DefaultSplitMacro = "/sh 目前S正在井喷，为了适当分流，减少跨服等待时间，接下来会多发个S点位，请大家自行选择吃什么";
    public const string DefaultQueueShoutMacro = "/sh 队尾<人数> 预计<时间>，大家请耐心等待";

    internal const string DefaultStartMacroId = "0c72da3db35e4834b1b70ef4edd3db64";
    internal const string DefaultSlowMacroId = "812b0bed6e914b7993039f6cca6465cf";
    internal const string DefaultNoticeMacroId = "5e2645af839f4a218777f81182bae961";
    internal const string DefaultTransferMacroId = "e7ea70faab5f49dbb23af0754eb80b2b";

    public static readonly IReadOnlyList<string> DefaultCustomCollectionIds =
    [
        DefaultSlowMacroId,
        DefaultStartMacroId,
        DefaultNoticeMacroId,
        DefaultTransferMacroId,
    ];

    public static List<HuntCustomMacro> CreateDefaultCustomMacros() =>
    [
        new()
        {
            Id = DefaultStartMacroId,
            Name = "发车宏",
            Text = "/sh \uE034欢迎参加本次狩猎车，行车路线为山区-湿地-树海-荒野-遗产-记忆\uE034 若有分线换图顺序由1线开始按顺序 <wait.3>\n" +
                   "/sh \uE034本次狩猎车\uE0C0全程落地开\uE0C0\uE034 <wait.3>\n" +
                   "/sh \uE034如果人过多时换图换线默认在\uE048水晶\uE048等待20S\uE034 <wait.3>\n" +
                   "/sh \uE034等待换线时\uE043请不要自行提前找怪\uE043请等水晶人群抵达后再开怪，做到人人有A吃，人人有\uE03C魔晶石/点数\uE03C\uE034 <wait.3>\n" +
                   "/sh \uE034如果本次狩猎车人数较少，请队内多切切\uE0C0DPS\uE0C0加快车速\uE034 <wait.3>\n" +
                   "/sh \uE034麻烦各位看一下招募板，自行组队\uE034 <wait.3>\n" +
                   "/sh \uE034没做前置的宝宝公屏111\uE034 <wait.3>\n" +
                   "/sh \uE034更多A车资讯请加狗A什么都吃群1136121816\uE034 <wait.3>",
        },
        new()
        {
            Id = DefaultSlowMacroId,
            Name = "减速宏",
            Text = "/sh \uE034如果人多，且电脑不好加载速度慢， 请自觉切T避免空中坠机\uE034 <wait.3>\n" +
                   "/sh \uE034如果人数较多，请自行传送/点掉重复传送票，避免堵塞\uE034 <wait.3>\n" +
                   "/sh \uE034本车车速较快，请做好心理准备！不要发呆掉队哦 \uE034  <wait.3>",
        },
        new()
        {
            Id = DefaultNoticeMacroId,
            Name = "通知群广告",
            Text = "/sh 未来的鲜羽精兵、拾穗机、人形凶兽们 <wait.2>\n" +
                   "/sh 你是否仍在苦恼于A车信息获取的不及时 <wait.3>\n" +
                   "/sh 各类A都有需求但不愿加太多群聊？ <wait.3>\n" +
                   "/sh 或已经添加诸多车群却仍然难以获取全面的通知 <wait.3>\n" +
                   "/sh 想接收更多的本区或者其他大区固定或临时车的通知信息？ <wait.4>\n" +
                   "/sh 想全天候都有车跟？想在8.0第一时间吃到最多的8A车？ <wait.4>\n" +
                   "/sh 豆豆柴A级恶名精英狩猎45678a汇总兼临时车通知总群：1136121816！ <wait.4>\n" +
                   "/sh 预计8.0开放后很长一段时间内不会有固定的765A车，请大家需要成就的珍惜现有车次 <wait.5>\n" +
                   "/sh 后续临时车/其他区车/固定车通知详请加入【1136121816】劳烦各位同仍有需求的朋友们宣传，感谢支持豆豆柴狩猎！ <wait.3>",
        },
        new()
        {
            Id = DefaultTransferMacroId,
            Name = "转站宏",
            Text = DefaultTransferMacroText,
        },
    ];

    public string TriggerThanksTemplate { get; set; } = DefaultTriggerThanksTemplate;
    public string JointThanksTemplate { get; set; } = DefaultJointThanksTemplate;
    public bool AutoSplitThanksOverLimit { get; set; } = true;
    public string CurrentCallTemplate { get; set; } = DefaultCurrentCall;
    public string AAuto80CallTemplate { get; set; } = DefaultAAuto80Call;
    public string TrafficMacroTemplate { get; set; } = DefaultTrafficMacro;
    public string SplitShoutTemplate { get; set; } = DefaultSplitMacro;
    public string QueueShoutTemplate { get; set; } = DefaultQueueShoutMacro;
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace, NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, string> ReportTemplates { get; set; } = new();
    [JsonIgnore] internal int ShoutRevision { get; set; }
    public bool SeparateFilteredHuntNames { get; set; } = true;
    public string A { get; set; } = DefaultTemplate;
    public string S { get; set; } = DefaultSTemplate;
    public string AName { get; set; } = "A 报点";
    public string SName { get; set; } = "S 报点";
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<HuntCustomMacro> Custom { get; set; } = new();
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> Collection { get; set; } = new() { "a", "s" };
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    internal Dictionary<string, HuntSTrainTemplateOverride> STrainTemplateOverrides { get; set; } = new();
    // Older settings have no order. An explicitly saved empty list means the player removed every template.
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace, NullValueHandling = NullValueHandling.Ignore)]
    internal List<string>? STrainTemplateOrder { get; set; }
    public float? STrainLabelWidthRatio { get; set; }
    public int DefaultsVersion { get; set; }

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<HuntTrigger> TriggerPresets { get; set; } = new();

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<HuntTrigger> TriggerHistory { get; set; } = new();

    public const int MaxTriggerHistoryEntries = 40;

    public static bool SameTrigger(HuntTrigger a, HuntTrigger b) =>
        a.WorldId == b.WorldId &&
        string.Equals(a.Name.Trim(), b.Name.Trim(), StringComparison.OrdinalIgnoreCase);

    public bool RecordTriggerHistory(IEnumerable<HuntTrigger> people, int maxEntries = MaxTriggerHistoryEntries)
    {
        TriggerHistory ??= new();
        var list = new List<HuntTrigger>();
        foreach (var raw in people)
        {
            if (raw == null || raw.WorldId == 0 || string.IsNullOrWhiteSpace(raw.WorldName) ||
                !HuntTrigger.IsValidName(raw.Name))
                continue;
            list.Add(new HuntTrigger(raw.Name.Trim(), raw.WorldId, raw.WorldName.Trim()));
        }
        if (list.Count == 0) return false;

        var changed = false;
        // Reverse so the first person in recipients ends up at the very top of history
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var entry = list[i];
            var existingIdx = TriggerHistory.FindIndex(x => x != null && SameTrigger(x, entry));
            if (existingIdx == 0 && TriggerHistory[0] == entry) continue;
            if (existingIdx >= 0) TriggerHistory.RemoveAt(existingIdx);
            TriggerHistory.Insert(0, entry);
            changed = true;
        }
        var cap = Math.Max(1, maxEntries);
        if (TriggerHistory.Count > cap)
        {
            TriggerHistory.RemoveRange(cap, TriggerHistory.Count - cap);
            changed = true;
        }
        return changed;
    }

    public bool AddTriggerPreset(HuntTrigger person)
    {
        TriggerPresets ??= new();
        if (person == null || person.WorldId == 0 || string.IsNullOrWhiteSpace(person.WorldName) ||
            !HuntTrigger.IsValidName(person.Name))
            return false;
        var clean = new HuntTrigger(person.Name.Trim(), person.WorldId, person.WorldName.Trim());
        if (TriggerPresets.Any(x => x != null && SameTrigger(x, clean)))
            return false;
        TriggerPresets.Add(clean);
        return true;
    }

    public bool MoveTriggerPreset(int fromIndex, int toIndex)
    {
        TriggerPresets ??= new();
        if (fromIndex < 0 || fromIndex >= TriggerPresets.Count ||
            toIndex < 0 || toIndex >= TriggerPresets.Count || fromIndex == toIndex)
            return false;
        var item = TriggerPresets[fromIndex];
        TriggerPresets.RemoveAt(fromIndex);
        TriggerPresets.Insert(toIndex, item);
        return true;
    }

    public bool RemoveTriggerPreset(int index)
    {
        TriggerPresets ??= new();
        if (index < 0 || index >= TriggerPresets.Count) return false;
        TriggerPresets.RemoveAt(index);
        return true;
    }

    public bool RemoveTriggerHistory(int index)
    {
        TriggerHistory ??= new();
        if (index < 0 || index >= TriggerHistory.Count) return false;
        TriggerHistory.RemoveAt(index);
        return true;
    }

    public bool ClearTriggerHistory()
    {
        TriggerHistory ??= new();
        if (TriggerHistory.Count == 0) return false;
        TriggerHistory.Clear();
        return true;
    }

    public bool UpgradeLegacyDefaults(bool isFreshInstall = false)
    {
        if (DefaultsVersion >= CurrentDefaultsVersion) return false;
        Custom ??= new();
        Collection ??= new() { "a", "s" };
        // Seed default custom macros only once when the player has no custom macros yet.
        // Force-upgrade the built-in 转站宏 to the dynamic <水晶坐标> template once in v5.
        if (Custom.Count == 0)
        {
            Custom.AddRange(CreateDefaultCustomMacros());
            if (isFreshInstall)
            {
                Collection = new List<string>(DefaultCustomCollectionIds);
            }
            else
            {
                foreach (var id in DefaultCustomCollectionIds)
                    if (!Collection.Contains(id)) Collection.Add(id);
            }
        }
        else if (DefaultsVersion < 5)
        {
            var transfer = Custom.FirstOrDefault(m => m.Id == DefaultTransferMacroId)
                ?? Custom.FirstOrDefault(m => string.Equals(m.Name?.Trim(), "转站宏", StringComparison.Ordinal));
            if (transfer != null)
                transfer.Text = DefaultTransferMacroText;
        }
        DefaultsVersion = CurrentDefaultsVersion;
        return true;
    }
}

internal sealed record HuntSTrainTemplateOverride(string? Name, string? Text, string? Label = null)
{
    // Before row labels existed, only the player's edited name was available.
    internal string RowLabel => Label ?? Name ?? string.Empty;
}

public sealed class HuntCustomMacro
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "自定义宏";
    public string Text { get; set; } = HuntPointMacroSettings.DefaultCustomMacroText;
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool CopyOnly { get; set; }
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string? STrainTemplateId { get; set; }
}
