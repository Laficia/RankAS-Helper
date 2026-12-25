using System;
using System.Collections.Generic;

namespace HuntHelper.Utilities;

/// <summary>
/// Single authoritative source for the 28 CN FFXIV worlds, their 4 data centers, and Nest history API labels.
/// Default order matches Bear Tracker: 陆行鸟 → 猫小胖 → 莫古力 → 豆豆柴, with Bear's exact per-DC world order.
/// </summary>
public static class CnWorldCatalog
{
    public readonly record struct Entry(uint WorldId, string WorldName, string DataCenter, string NestLabel);

    public static readonly IReadOnlyList<string> DataCenters = ["陆行鸟", "猫小胖", "莫古力", "豆豆柴"];

    public static readonly IReadOnlyList<Entry> Entries =
    [
        // 陆行鸟（熊站顺序）
        new(1167, "红玉海", "陆行鸟", "HongYuHai"),
        new(1081, "神意之地", "陆行鸟", "ShenYiZhiDi"),
        new(1042, "拉诺西亚", "陆行鸟", "LaNuoXiYa"),
        new(1044, "幻影群岛", "陆行鸟", "HuanYingQunDao"),
        new(1060, "萌芽池", "陆行鸟", "MengYaChi"),
        new(1173, "宇宙和音", "陆行鸟", "YuZhouHeYin"),
        new(1174, "沃仙曦染", "陆行鸟", "WoXianXiRan"),
        new(1175, "晨曦王座", "陆行鸟", "ChenXiWangZuo"),
        // 猫小胖（熊站顺序）
        new(1043, "紫水栈桥", "猫小胖", "ZiShuiZhanQiao"),
        new(1169, "延夏", "猫小胖", "YanXia"),
        new(1106, "静语庄园", "猫小胖", "JingYuZhuangYuan"),
        new(1045, "摩杜纳", "猫小胖", "MoDuNa"),
        new(1177, "海猫茶屋", "猫小胖", "HaiMaoChaWu"),
        new(1178, "柔风海湾", "猫小胖", "RouFengHaiWan"),
        new(1179, "琥珀原", "猫小胖", "HuPoYuan"),
        // 莫古力（熊站顺序）
        new(1172, "白银乡", "莫古力", "BaiYinXiang"),
        new(1076, "白金幻象", "莫古力", "BaiJinHuanXiang"),
        new(1171, "神拳痕", "莫古力", "ShenQuanHen"),
        new(1170, "潮风亭", "莫古力", "ChaoFengTing"),
        new(1113, "旅人栈桥", "莫古力", "LvRenZhanQiao"),
        new(1121, "拂晓之间", "莫古力", "FuXiaoZhiJian"),
        new(1166, "龙巢神殿", "莫古力", "LongChaoShenDian"),
        new(1176, "梦羽宝境", "莫古力", "MengYuBaoJing"),
        // 豆豆柴（熊站顺序）
        new(1192, "水晶塔", "豆豆柴", "ShuiJingTa2"),
        new(1183, "银泪湖", "豆豆柴", "YinLeiHu2"),
        new(1180, "太阳海岸", "豆豆柴", "TaiYangHaiAn2"),
        new(1186, "伊修加德", "豆豆柴", "YiXiuJiaDe2"),
        new(1201, "红茶川", "豆豆柴", "HongChaChuan2"),
    ];

    public static readonly IReadOnlyDictionary<string, string[]> DcWorlds = BuildDcWorlds();
    public static readonly IReadOnlyDictionary<string, string> WorldToNestLabel = BuildWorldToNestLabel();
    private static readonly Dictionary<uint, string> IdToNestLabel = BuildIdToNestLabel();
    private static readonly Dictionary<string, string> WorldToDc = BuildWorldToDc();
    private static readonly Dictionary<string, int> WorldToRank = BuildWorldToRank();
    private static readonly Dictionary<uint, int> IdToRank = BuildIdToRank();

    public static int GetBearWorldRank(string? worldName) =>
        !string.IsNullOrEmpty(worldName) && WorldToRank.TryGetValue(worldName, out var rank) ? rank : int.MaxValue;

    public static int GetBearWorldRank(uint worldId) =>
        worldId != 0 && IdToRank.TryGetValue(worldId, out var rank) ? rank : int.MaxValue;

    public static int CompareBearWorldOrder(string? worldA, string? worldB)
    {
        var c = GetBearWorldRank(worldA).CompareTo(GetBearWorldRank(worldB));
        return c != 0 ? c : string.Compare(worldA, worldB, StringComparison.Ordinal);
    }

    public static int CompareBearWorldOrder(uint worldIdA, uint worldIdB)
    {
        var c = GetBearWorldRank(worldIdA).CompareTo(GetBearWorldRank(worldIdB));
        return c != 0 ? c : worldIdA.CompareTo(worldIdB);
    }

    public static string ResolveDataCenter(string worldName) =>
        !string.IsNullOrEmpty(worldName) && WorldToDc.TryGetValue(worldName, out var dc) ? dc : string.Empty;

    public static string? ResolveNestLabel(uint worldId) =>
        IdToNestLabel.TryGetValue(worldId, out var label) ? label : null;

    public static string? ResolveNestLabel(string worldName) =>
        !string.IsNullOrEmpty(worldName) && WorldToNestLabel.TryGetValue(worldName, out var label) ? label : null;

    public static string? ResolveNestDcSlug(string? dc) => dc switch
    {
        "陆行鸟" => "LuXingNiao",
        "猫小胖" => "MaoXiaoPang",
        "莫古力" => "MoGuLi",
        "豆豆柴" => "DouDouChai",
        _ => null,
    };

    public static string ResolveWorldName(uint worldId)
    {
        for (var i = 0; i < Entries.Count; i++)
            if (Entries[i].WorldId == worldId) return Entries[i].WorldName;
        return string.Empty;
    }

    public static string ResolveDataCenter(uint worldId)
    {
        for (var i = 0; i < Entries.Count; i++)
            if (Entries[i].WorldId == worldId) return Entries[i].DataCenter;
        return string.Empty;
    }

    /// <summary>Default Nest A-rank history lookback aligned with Magic Bucket: 4A = 7.5h, others = 24h.</summary>
    public static double GetALiveHistoryLookbackHours(int version) => version == 4 ? 7.5 : 24.0;

    private static Dictionary<string, string[]> BuildDcWorlds()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var dc in DataCenters) map[dc] = new List<string>();
        foreach (var e in Entries) map[e.DataCenter].Add(e.WorldName);
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (dc, list) in map) result[dc] = list.ToArray();
        return result;
    }

    private static Dictionary<string, string> BuildWorldToNestLabel()
    {
        var map = new Dictionary<string, string>(Entries.Count, StringComparer.Ordinal);
        foreach (var e in Entries) map[e.WorldName] = e.NestLabel;
        return map;
    }

    private static Dictionary<uint, string> BuildIdToNestLabel()
    {
        var map = new Dictionary<uint, string>(Entries.Count);
        foreach (var e in Entries) map[e.WorldId] = e.NestLabel;
        return map;
    }

    private static Dictionary<string, string> BuildWorldToDc()
    {
        var map = new Dictionary<string, string>(Entries.Count, StringComparer.Ordinal);
        foreach (var e in Entries) map[e.WorldName] = e.DataCenter;
        return map;
    }

    private static Dictionary<string, int> BuildWorldToRank()
    {
        var map = new Dictionary<string, int>(Entries.Count, StringComparer.Ordinal);
        for (int i = 0; i < Entries.Count; i++) map[Entries[i].WorldName] = i;
        return map;
    }

    private static Dictionary<uint, int> BuildIdToRank()
    {
        var map = new Dictionary<uint, int>(Entries.Count);
        for (int i = 0; i < Entries.Count; i++) map[Entries[i].WorldId] = i;
        return map;
    }
}
