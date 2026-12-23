using HuntHelper.Managers.Hunts.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HuntHelper.Utilities;

/// <summary>Groups the finder's live destinations for display. Travel always receives the original world row.</summary>
internal sealed class HuntFinderWorldCatalog
{
    private static readonly string[] OriginalChineseDataCenters = ["陆行鸟", "猫小胖", "莫古力", "豆豆柴"];
    private static readonly string[] TriggerThanksDataCenters = ["陆行鸟", "猫小胖", "莫古力", "豆豆柴"];
    internal static readonly HuntFinderWorldCatalog Empty = new([], false);

    private readonly Dictionary<string, HuntTrainWorld[]> _groups;
    private readonly Dictionary<uint, HuntTrainWorld> _byId;
    private readonly bool _chineseRegion;

    internal IReadOnlyList<string> DataCenters { get; }
    internal IReadOnlyList<HuntTrainWorld> Worlds { get; }

    // Bear and trigger thanks use the four published rosters with the actual client IDs.
    internal static HuntFinderWorldCatalog ForNarrowRift(IReadOnlyList<HuntTrainWorld> worlds, bool chineseRegion) =>
        PublicChineseWorlds(worlds, chineseRegion, OriginalChineseDataCenters);

    internal static HuntFinderWorldCatalog ForTriggerThanks(IReadOnlyList<HuntTrainWorld> worlds, bool chineseRegion) =>
        PublicChineseWorlds(worlds, chineseRegion, TriggerThanksDataCenters);

    private static HuntFinderWorldCatalog PublicChineseWorlds(IReadOnlyList<HuntTrainWorld> worlds, bool chineseRegion, string[] groupOrder) =>
        chineseRegion
            ? new(worlds.Where(w => OriginalChineseGroup(w.WorldName).Length != 0).ToArray(), true, groupOrder)
            : Empty;

    internal HuntFinderWorldCatalog(IReadOnlyList<HuntTrainWorld> worlds, bool chineseRegion, string[]? groupOrder = null)
    {
        _chineseRegion = chineseRegion;
        if (chineseRegion && worlds.Any(w => HuntWorldCatalog.IsUnopened(w.WorldName)))
            worlds = worlds.Where(w => !HuntWorldCatalog.IsUnopened(w.WorldName)).ToArray();
        _byId = worlds.ToDictionary(w => w.WorldID);
        _groups = worlds.GroupBy(GroupName).ToDictionary(
            g => g.Key,
            g => chineseRegion ? g.OrderBy(w => CnWorldCatalog.GetBearWorldRank(w.WorldName)).ThenBy(w => w.WorldID).ToArray() : g.ToArray());
        DataCenters = chineseRegion ? groupOrder ?? OriginalChineseDataCenters : _groups.Keys.ToArray();
        Worlds = chineseRegion
            ? DataCenters.SelectMany(WorldsInGroup).Concat(WorldsInGroup(string.Empty)).ToArray()
            : worlds;
    }

    internal HuntTrainWorld? Find(uint worldId) => _byId.GetValueOrDefault(worldId);

    internal string CurrentGroup(uint worldId) => Find(worldId) is { } world ? GroupName(world) : string.Empty;

    internal IReadOnlyList<HuntTrainWorld> VisibleWorlds(string group) => group.Length == 0 ? Worlds : WorldsInGroup(group);

    private HuntTrainWorld[] WorldsInGroup(string name) => _groups.GetValueOrDefault(name) ?? Array.Empty<HuntTrainWorld>();

    // The CN client now reports a shared data center. Match the pre-maintenance names so
    // a live world can change ID without inheriting another server's historical group.
    private string GroupName(HuntTrainWorld world) => _chineseRegion ? OriginalChineseGroup(world.WorldName) : world.DataCenterName;

    private static string OriginalChineseGroup(string worldName) => CnWorldCatalog.ResolveDataCenter(worldName);
}
