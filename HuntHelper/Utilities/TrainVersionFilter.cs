using HuntHelper.Managers.Hunts.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HuntHelper.Utilities;

/// <summary>Filters a server's existing records without changing their storage or indices.</summary>
public sealed class TrainVersionFilter
{
    private readonly Func<HuntTrainMob, int?> _aRankVersion;
    private readonly Dictionary<int, HashSet<uint>> _rosterIds;
    private readonly string _rankLabel;
    private readonly Dictionary<uint, int?> _selectedByWorld = new();
    public bool ShowEmptyRosters { get; set; } = true;
    public TrainVersionFilter(Func<HuntTrainMob, int?> aRankVersion, HuntRoster? roster = null, string rankLabel = "A")
    {
        _aRankVersion = aRankVersion;
        _rankLabel = rankLabel;
        // Only species membership is fixed. Recount actual records (including world and instance copies) each draw.
        _rosterIds = roster?.Entries.GroupBy(e => e.Version)
            .ToDictionary(group => group.Key, group => group.Select(e => e.NameId).ToHashSet()) ?? new();
    }

    private int Category(HuntTrainMob mob) => _aRankVersion(mob) is { } version && version >= 2 ? version : 0;

    public List<TrainVersionGroup> Groups(IReadOnlyList<HuntTrainMob> records)
    {
        var counts = new Dictionary<int, int>();
        for (int i = 0; i < records.Count; i++)
        {
            var version = Category(records[i]);
            counts[version] = counts.GetValueOrDefault(version) + 1;
        }
        if (ShowEmptyRosters)
            foreach (var version in _rosterIds.Keys) counts.TryAdd(version, 0);

        var result = new List<TrainVersionGroup>(counts.Count + 1);
        foreach (var (version, count) in counts)
        {
            var label = version == 0 ? "其它" : $"{version}{_rankLabel}";
            if (!_rosterIds.TryGetValue(version, out var ids))
            {
                result.Add(new(version, label, count));
                continue;
            }
            var recorded = 0;
            for (int i = 0; i < records.Count; i++)
                if (ids.Contains(records[i].MobID)) recorded++;
            result.Add(new(version, label, recorded, ids.Count));
        }
        result.Sort(static (left, right) => Nullable.Compare(right.Version, left.Version));
        if (records.Count > 0 || result.Count > 0) result.Add(new TrainVersionGroup(null, "全部", records.Count));
        return result;
    }

    public int? Selected(uint world, IReadOnlyList<HuntTrainMob> records) => SelectedGroup(world, Groups(records)).Version;

    internal TrainVersionGroup SelectedGroup(uint world, List<TrainVersionGroup> groups)
    {
        if (groups.Count == 0) return default;
        if (_selectedByWorld.TryGetValue(world, out var selected))
            foreach (var group in groups)
                if (group.Version == selected) return group;
        _selectedByWorld[world] = groups[0].Version;
        return groups[0];
    }

    public void Select(uint world, int? version) => _selectedByWorld[world] = version;
    public void Forget(uint world) => _selectedByWorld.Remove(world);

    public List<int> VisibleIndices(uint world, IReadOnlyList<HuntTrainMob> records) => IndicesForVersion(Selected(world, records), records);

    public List<int> IndicesForVersion(int? version, IReadOnlyList<HuntTrainMob> records)
    {
        var indices = new List<int>(version == null ? records.Count : 0);
        for (int i = 0; i < records.Count; i++)
            if (version == null || Category(records[i]) == version) indices.Add(i);
        return indices;
    }

    public static int Clamp(int selected, IReadOnlyList<int> visible) => visible.Contains(selected) ? selected : visible.FirstOrDefault(0);

    public static int AfterInsertion(int selected, int inserted, int previousCount) =>
        selected >= 0 && selected < previousCount && inserted <= selected ? selected + 1 : selected;

    public static int NextLiving(int selected, IReadOnlyList<int> visible, IReadOnlyList<HuntTrainMob> records)
    {
        var position = -1;
        for (int i = 0; i < visible.Count; i++)
        {
            if (visible[i] == selected) { position = i; break; }
        }
        for (var offset = 1; offset < visible.Count; offset++)
        {
            var index = visible[(Math.Max(0, position) + offset) % visible.Count];
            if (!records[index].Dead) return index;
        }
        return -1;
    }
}
