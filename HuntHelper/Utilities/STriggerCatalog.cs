using System;
using System.Collections.Generic;
using System.Linq;

namespace HuntHelper.Utilities;

public enum STriggerEventKind
{
    Kill,
    Gather,
    Discard,
    CraftHq,
    FateChain,
}

public enum STriggerSpecialKind
{
    None,
    WeeEaCensus,
    NoFailFateHour,
    FateStatus,
}

public sealed record STriggerCounterRule(
    string Key,
    uint TerritoryId,
    string Label,
    int Goal,
    STriggerEventKind Kind,
    uint Subject = 0,
    int ExactStackSize = 0,
    int MinStackSize = 0,
    string Note = "")
{
    /// <summary>When Goal is 0, the event triggers probabilistically and the counter tracks attempts.</summary>
    public bool IsProbabilistic => Goal <= 0;
}

public sealed record STriggerFateWatch(
    uint FateId,
    string FateName,
    int ChainGoal,
    uint[] MutexFateIds,
    string MutexHint,
    int PlaceholderLevel = 0,
    uint[] ExcludedLevelFateIds = null!)
{
    public uint[] ExcludedIds => ExcludedLevelFateIds ?? [];
}

public sealed record STriggerWindowState(bool IsOpen, string Text);

public sealed record STriggerZoneDef(
    uint TerritoryId,
    string Expansion,
    string ZoneCn,
    string HuntNameCn,
    string HuntKeyEn,
    uint MobId,
    string Method,
    string ShortHint = "",
    STriggerSpecialKind Special = STriggerSpecialKind.None,
    STriggerFateWatch? FateWatch = null,
    STriggerCounterRule[]? Rules = null)
{
    public IReadOnlyList<STriggerCounterRule> RuleList => Rules ?? [];

    /// <summary>True when this zone has active counters, FATE tracking, no-fail timer, or Wee Ea census.</summary>
    public bool HasActionableTracker =>
        (Rules != null && Rules.Length > 0) ||
        FateWatch != null ||
        Special != STriggerSpecialKind.None;
}

public static class STriggerCatalog
{
    public const long SecPerEtHour = 175;
    public const long SecPerEtDay = 4200;
    public const uint WeeEaTerritoryId = 960;
    public const uint WeeEaCompanionBaseId = 423;
    public const int WeeEaGoal = 10;

    public static readonly IReadOnlyList<STriggerZoneDef> AllZones =
    [
        // ── 2.0 重生之境 (17) ──
        new(148, "2.0", "黑衣森林中央林区", "雷德罗巨蛇", "Laideronnette", 2953,
            "连续30分钟（现实时间）下雨", "强制期固定 ET 2:17 / 10:17 / 18:17"),
        new(152, "2.0", "黑衣森林东部林区", "乌尔伽鲁", "Wulgaru", 2954,
            "开启佣兵理符 / 军队理符（概率）"),
        new(153, "2.0", "黑衣森林南部林区", "夺心魔", "Mindflayer", 2955,
            "新月期间走过或飞过触发点", "1日 ET 0-3 或 2-4日 ET 17-次日03"),
        new(154, "2.0", "黑衣森林北部林区", "千竿口花希达", "Thousand-cast Theda", 2956,
            "秋瓜湖畔(21, 26.2) 钓「审判鳐」（概率）", "ET 17-21，可用鱼眼无视时间"),
        new(141, "2.0", "中萨纳兰", "布隆特斯", "Brontes", 2958,
            "在刷新点上获得「进食」状态（吃食物）"),
        new(145, "2.0", "东萨纳兰", "巴拉乌尔", "Lampalagua", 2959,
            "开启佣兵理符 / 军队理符（概率）"),
        new(140, "2.0", "西萨纳兰", "虚无探索者", "Zona Seeker", 2957,
            "丰饶神井(24.4, 21.5) 钓「铜镜」（概率）", "需碧空/晴朗（鱼眼无效）"),
        new(146, "2.0", "南萨纳兰", "努纽努维", "Nunyunuwi", 2960,
            "地图内连续1小时没有危命任务失败", "含对话触发型危命", STriggerSpecialKind.NoFailFateHour),
        new(147, "2.0", "北萨纳兰", "蚓螈巨虫", "Minhocao", 2961,
            "击杀100只土元精", "可卡危命「核心危机」无限刷",
            Rules: [new("earth", 147, "土元精", 100, STriggerEventKind.Kill, 113)]),
        new(134, "2.0", "中拉诺西亚", "护土精灵", "Croque-Mitaine", 2962,
            "ET 19-22 采矿「3级拉诺西亚土壤」(24.3, 26.9)", "概率触发，可赌再次发现",
            Rules: [new("la-soil", 134, "3级拉诺西亚土壤", 0, STriggerEventKind.Gather, 7760, Note: "概率")]),
        new(135, "2.0", "拉诺西亚低地", "咕尔呱洛斯", "Croakadile", 2963,
            "满月期间走过或飞过触发点", "16日 或 17-19日 ET 17-次日03"),
        new(137, "2.0", "东拉诺西亚", "伽洛克", "The Garlok", 2964,
            "连续200分钟（现实时间）不下雨", "强制期固定 ET 4:33 / 12:33 / 20:33"),
        new(138, "2.0", "西拉诺西亚", "火愤牛", "Bonnacon", 2965,
            "ET 8-11 园艺「拉诺西亚韭葱」(34.2, 28.2)", "概率触发",
            Rules: [new("leek", 138, "拉诺西亚韭葱", 0, STriggerEventKind.Gather, 7593, Note: "概率")]),
        new(139, "2.0", "拉诺西亚高地", "南迪", "Nandi", 2966,
            "带任意宠物走过或飞过刷新点"),
        new(180, "2.0", "拉诺西亚外地", "牛头黑神", "Chernobog", 2967,
            "玩家在刷新点附近陷入无法战斗（概率）"),
        new(155, "2.0", "库尔札斯中央高地", "萨法特", "Safat", 2968,
            "坠落伤害使血量归1（概率）"),
        new(156, "2.0", "摩杜纳", "阿格里帕", "Agrippa the Mighty", 2969,
            "在摩杜纳开启藏宝图宝箱（概率）", "蟾蜍/野猪/毒蜥/隐藏/神秘地图"),

        // ── 3.0 苍穹之禁城 (6) ──
        new(397, "3.0", "库尔札斯西部高地", "凯撒贝希摩斯", "Kaiser Behemoth", 4374,
            "带宠物「皇家贝希摩斯宝宝」踩点"),
        new(401, "3.0", "阿巴拉提亚云海", "极乐鸟", "Bird of Paradise", 4378,
            "让B怪「斯奎克」施放技能「唧唧咋咋」（概率）"),
        new(402, "3.0", "魔大陆阿济兹拉", "卢克洛塔", "Leucrotta", 4380,
            "击杀奇美拉/小海德拉/飞龙各50只",
            Rules:
            [
                new("chimera", 402, "亚拉戈奇美拉", 50, STriggerEventKind.Kill, 3540),
                new("hydra", 402, "小海德拉", 50, STriggerEventKind.Kill, 3580),
                new("vouivre", 402, "美拉西迪亚薇薇尔飞龙", 50, STriggerEventKind.Kill, 3556),
            ]),
        new(398, "3.0", "龙堡参天高地", "神穆尔鸟", "Senmurv", 4375,
            "连续完成5次「龙卵引起的战争」(19.1, 28.1)", "不可失败",
            FateWatch: new(831, "龙卵引起的战争", 5, [830, 832, 838], "互斥：分界河 / 斯瓦洛格 / 塔拉斯克"),
            Rules: [new("eggs-fate", 398, "龙卵引起的战争", 5, STriggerEventKind.FateChain, 831)]),
        new(400, "3.0", "翻云雾海", "刚德瑞瓦", "Gandarewa", 4377,
            "采集星极花50次 + 皇金矿50次",
            Rules:
            [
                new("flower", 400, "星极花", 50, STriggerEventKind.Gather, 12634),
                new("ore", 400, "皇金矿", 50, STriggerEventKind.Gather, 12536),
            ]),
        new(399, "3.0", "龙堡内陆低地", "苍白骑士", "The Pale Rider", 4376,
            "开启G7陈旧飞龙革藏宝图（概率）"),

        // ── 4.0 红莲之狂潮 (6) ──
        new(612, "4.0", "基拉巴尼亚边区", "优昙婆罗花", "Udumbara", 5987,
            "击杀莱西100只 + 狄亚卡100只", "危命「太棒了！」大量出狄亚卡",
            Rules:
            [
                new("leshy", 612, "莱西", 100, STriggerEventKind.Kill, 5671),
                new("diakka", 612, "狄亚卡", 100, STriggerEventKind.Kill, 5685),
            ]),
        new(620, "4.0", "基拉巴尼亚山区", "爬骨怪龙", "Bone Crawler", 5988,
            "乘陆行鸟运输穿过地图南北分界线（概率）"),
        new(613, "4.0", "红玉海", "巨大鳐", "Okina", 5984,
            "满月期击杀无壳观梦螺/观梦螺各100只", "16日 ET12 ~ 20日 ET12；危命「梦之丘」可刷",
            Rules:
            [
                new("clionid", 613, "无壳观梦螺", 100, STriggerEventKind.Kill, 5751),
                new("yumemi", 613, "观梦螺", 100, STriggerEventKind.Kill, 5750),
            ]),
        new(614, "4.0", "延夏", "伽马", "Gamma", 5985,
            "ET 17-次日08 带宠物「迷你亚历山大」踩点"),
        new(622, "4.0", "太阳神草原", "兀鲁忽乃朝鲁", "Orghana", 5986,
            "上次「石人英雄——格尔该朝鲁」未失败后踩点", "位置 (12.7, 14.8)",
            STriggerSpecialKind.FateStatus,
            FateWatch: new(1259, "石人英雄——格尔该朝鲁", 0, [1271], "互斥：霸道归来者——摩尼健陀")),
        new(621, "4.0", "基拉巴尼亚湖区", "盐和光", "Salt and Light", 5989,
            "累计舍弃任意物品50次", "按次数计，以小钓大I/II也算1次",
            Rules: [new("trash", 621, "舍弃任意物品", 50, STriggerEventKind.Discard)]),

        // ── 5.0 暗影之逆焰 (6) ──
        new(813, "5.0", "雷克兰德", "戾虫", "Tyger", 8905,
            "舍弃1份「秧鸡胸脯肉」",
            Rules: [new("rail", 813, "舍弃秧鸡胸脯肉", 1, STriggerEventKind.Discard, 27850)]),
        new(815, "5.0", "安穆·艾兰", "多智兽", "Tarchia", 8900,
            "在刷新点附近使用青魔技能「自爆」"),
        new(814, "5.0", "珂露西亚岛", "得到宽恕的炫学", "Forgiven Pedantry", 8910,
            "所有玩家共采集矮人棉50次",
            Rules: [new("cotton", 814, "矮人棉", 50, STriggerEventKind.Gather, 27759)]),
        new(816, "5.0", "伊尔美格", "阿格拉俄珀", "Aglaope", 8653,
            "带宠物「朱孔雀」踩点"),
        new(817, "5.0", "拉凯提卡大森林", "伊休妲", "Ixtab", 8890,
            "击杀破裂的隆卡人偶/石蒺藜/器皿各100只",
            Rules:
            [
                new("doll", 817, "破裂的隆卡人偶", 100, STriggerEventKind.Kill, 8598),
                new("weed", 817, "破裂的隆卡石蒺藜", 100, STriggerEventKind.Kill, 8599),
                new("vessel", 817, "破裂的隆卡器皿", 100, STriggerEventKind.Kill, 8789),
            ]),
        new(818, "5.0", "黑风海", "顾尼图", "Gunitt", 8895,
            "冰海天使吞食3只深海水蛭后施放「口锥」", "(26, 5) 附近；口锥需套盾防秒"),

        // ── 6.0 晓月之终途 (6) ──
        new(956, "6.0", "迷津", "布弗鲁", "Burfurlur the Canny", 10617,
            "ET 9-17 且碧空/晴朗，带「小巨魔」踩点"),
        new(957, "6.0", "萨维奈岛", "颇胝迦", "Sphatika", 10618,
            "击杀阿输陀花/毕舍遮/金刚尾各100只",
            Rules:
            [
                new("flowering", 957, "阿输陀花", 100, STriggerEventKind.Kill, 10701),
                new("pisaca", 957, "毕舍遮", 100, STriggerEventKind.Kill, 10697),
                new("vajra", 957, "金刚尾", 100, STriggerEventKind.Kill, 10698),
            ]),
        new(958, "6.0", "加雷马", "阿姆斯特朗", "Armstrong", 10619,
            "装备「修好的帝国盔帽+短袍」在刷点死亡", "不可仅幻化外观"),
        new(959, "6.0", "叹息海", "沉思之物", "Ruminator", 10620,
            "击杀思考/彷徨/叹息之物各100只",
            Rules:
            [
                new("thinker", 959, "思考之物", 100, STriggerEventKind.Kill, 10463),
                new("wanderer", 959, "彷徨之物", 100, STriggerEventKind.Kill, 10461),
                new("weeper", 959, "叹息之物", 100, STriggerEventKind.Kill, 10462),
            ]),
        new(961, "6.0", "厄尔庇斯", "俄菲翁尼厄斯", "Ophioneus", 10621,
            "一次性舍弃堆叠为5枚的「厄尔庇斯之鸟蛋」",
            Rules: [new("bird-eggs", 961, "厄尔庇斯之鸟蛋(×5)", 1, STriggerEventKind.Discard, 36256, ExactStackSize: 5)]),
        new(960, "6.0", "天外天垓", "狭缝", "Narrow-rift", 10622,
            "至少10名携带宠物「小异亚」的玩家同时踩点", "附近 10m 自动清点", STriggerSpecialKind.WeeEaCensus),

        // ── 7.0 金曦之遗辉 (6) ──
        new(1187, "7.0", "奥阔帕恰山", "厌忌之人 奇里格", "Kirlirger the Abhorrent", 13360,
            "新月 1-4日 ET 0-8 且天气「薄雾」踩点"),
        new(1188, "7.0", "克扎玛乌卡湿地", "伊努索奇", "Ihnuxokiy", 13444,
            "带宠物「蓝闪蝶」踩点"),
        new(1189, "7.0", "亚克特尔树海", "内尤佐缇", "Neyoozoteel", 12754,
            "一次性舍弃堆叠≥50份的「鱼粉」",
            Rules: [new("fishmeal", 1189, "鱼粉(≥50)", 1, STriggerEventKind.Discard, 7767, MinStackSize: 50)]),
        new(1190, "7.0", "夏劳尼荒野", "山谢亚", "Sansheya", 13399,
            "连续完成3次「恶魔的火种——饮火魔」", "(14, 23.5)；不可失败，可穿插其他危命",
            FateWatch: new(1862, "恶魔的火种——饮火魔", 3, [], "95级危命同屏最多2个（蛇王除外）",
                PlaceholderLevel: 95, ExcludedLevelFateIds: [1867]),
            Rules: [new("flame-fate", 1190, "恶魔的火种——饮火魔", 3, STriggerEventKind.FateChain, 1862)]),
        new(1191, "7.0", "遗产之地", "先驱勇士 阿提卡斯", "Atticus the Primogenitor", 13156,
            "烹调师制作高品质(HQ)「犎牛牛排」", "99级配方",
            Rules: [new("steak", 1191, "HQ 犎牛牛排", 1, STriggerEventKind.CraftHq, 44091)]),
        new(1192, "7.0", "活着的记忆", "天气预报机器人", "The Forecaster", 13437,
            "在刷新点附近使用青魔技能「狂风暴雪」"),
    ];

    public static readonly IReadOnlyDictionary<uint, STriggerZoneDef> ByTerritory =
        AllZones.ToDictionary(z => z.TerritoryId);

    public static readonly IReadOnlyDictionary<string, STriggerCounterRule> RulesByKey =
        AllZones.SelectMany(z => z.RuleList).ToDictionary(r => r.Key, StringComparer.Ordinal);

    public static bool TryGetZone(uint territoryId, out STriggerZoneDef zone) =>
        ByTerritory.TryGetValue(territoryId, out zone!);

    public static STriggerCounterRule? MatchEvent(uint territoryId, STriggerEventKind kind, uint subject, int quantity)
    {
        if (subject == 0 && kind != STriggerEventKind.Discard) return null;
        if (quantity <= 0) return null;
        if (!ByTerritory.TryGetValue(territoryId, out var zone) || zone.Rules == null) return null;

        for (var i = 0; i < zone.Rules.Length; i++)
        {
            var r = zone.Rules[i];
            if (r.Kind != kind) continue;
            if (r.Subject != 0 && r.Subject != subject) continue;
            if (r.ExactStackSize > 0 && quantity != r.ExactStackSize) continue;
            if (r.MinStackSize > 0 && quantity < r.MinStackSize) continue;
            return r;
        }
        return null;
    }

    public static STriggerCounterRule? MatchItemLog(uint territoryId, uint logMessageId, int encodedItem, int quantity)
    {
        if (encodedItem <= 0 || encodedItem >= 2_000_000) return null;
        var isHq = encodedItem >= 1_000_000;
        var itemId = (uint)(isHq ? encodedItem - 1_000_000 : encodedItem);
        return logMessageId switch
        {
            720 => MatchEvent(territoryId, STriggerEventKind.Discard, itemId, quantity),
            1049 or 1050 => MatchEvent(territoryId, STriggerEventKind.Gather, itemId, quantity),
            1157 when isHq => MatchEvent(territoryId, STriggerEventKind.CraftHq, itemId, quantity),
            _ => null,
        };
    }

    public static int MoonDay(long unixSec)
    {
        var totalDays = FloorDiv(unixSec, SecPerEtDay);
        return (int)(((totalDays % 32) + 32) % 32) + 1;
    }

    public static int EorzeaHour(long unixSec)
    {
        var totalHours = FloorDiv(unixSec, SecPerEtHour);
        return (int)(((totalHours % 24) + 24) % 24);
    }

    /// <summary>Lightweight pure-math ET/moon window status for zones with fixed clock or moon constraints.</summary>
    public static STriggerWindowState? EvaluateWindow(uint territoryId, long unixSec)
    {
        var moon = MoonDay(unixSec);
        var hour = EorzeaHour(unixSec);
        return territoryId switch
        {
            153 => (moon == 1 && hour < 3) || (moon is >= 2 and <= 4 && (hour >= 17 || hour < 3))
                ? new(true, $"新月第{moon}日 ET {hour:00} · 窗口中")
                : new(false, $"月相 {moon}日 ET {hour:00} · 需新月1日0-3或2-4日17-3"),
            135 => moon is >= 16 and <= 19 && (hour >= 17 || hour < 3)
                ? new(true, $"满月第{moon}日 ET {hour:00} · 窗口中")
                : new(false, $"月相 {moon}日 ET {hour:00} · 需满月16-19日17-3"),
            613 => (moon == 16 && hour >= 12) || moon is >= 17 and <= 19 || (moon == 20 && hour < 12)
                ? new(true, $"满月第{moon}日 ET {hour:00} · 窗口中")
                : new(false, $"月相 {moon}日 ET {hour:00} · 需满月16日12点~20日12点"),
            1187 => moon is >= 1 and <= 4 && hour < 8
                ? new(true, $"新月第{moon}日 ET {hour:00} · 时段已到（需薄雾）")
                : new(false, $"月相 {moon}日 ET {hour:00} · 需新月1-4日0-8 + 薄雾"),
            134 => hour is >= 19 and < 22
                ? new(true, $"ET {hour:00} · 窗口中 (19-22)")
                : new(false, $"ET {hour:00} · 需 ET 19-22"),
            138 => hour is >= 8 and < 11
                ? new(true, $"ET {hour:00} · 窗口中 (08-11)")
                : new(false, $"ET {hour:00} · 需 ET 08-11"),
            154 => hour is >= 17 and < 21
                ? new(true, $"ET {hour:00} · 窗口中 (17-21)")
                : new(false, $"ET {hour:00} · 需 ET 17-21（可用鱼眼）"),
            614 => hour is >= 17 or < 8
                ? new(true, $"ET {hour:00} · 窗口中 (17-次日08)")
                : new(false, $"ET {hour:00} · 需 ET 17-次日08"),
            956 => hour is >= 9 and < 17
                ? new(true, $"ET {hour:00} · 时段已到（需碧空/晴朗）")
                : new(false, $"ET {hour:00} · 需 ET 09-17 + 碧空/晴朗"),
            _ => null,
        };
    }

    private static long FloorDiv(long a, long b)
    {
        var q = a / b;
        var r = a % b;
        if (r != 0 && ((r < 0) != (b < 0))) q--;
        return q;
    }
}
