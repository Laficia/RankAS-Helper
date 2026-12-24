using HuntHelper.Managers;
using HuntHelper.Managers.Hunts.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HuntHelper.Utilities;

public enum STrainAllFilter
{
    All,
    V7S,
    V6S,
    V5S,
    V65S,
    V432S,
    NarrowRift,
    Kirlirger,
    PreRecorded,
}

public static class STrainAllFilterHelper
{
    public static readonly STrainAllFilter[] AllValues =
    [
        STrainAllFilter.All,
        STrainAllFilter.V7S,
        STrainAllFilter.V6S,
        STrainAllFilter.V5S,
        STrainAllFilter.V65S,
        STrainAllFilter.V432S,
        STrainAllFilter.NarrowRift,
        STrainAllFilter.Kirlirger,
        STrainAllFilter.PreRecorded,
    ];

    public static string Label(STrainAllFilter filter) => filter switch
    {
        STrainAllFilter.V7S => "7S",
        STrainAllFilter.V6S => "6S",
        STrainAllFilter.V5S => "5S",
        STrainAllFilter.V65S => "65S",
        STrainAllFilter.V432S => "432S",
        STrainAllFilter.NarrowRift => "狭缝",
        STrainAllFilter.Kirlirger => "奥山",
        STrainAllFilter.PreRecorded => "预录点位S",
        _ => "全部",
    };

    public static string ChipLabel(STrainAllFilter filter) => filter switch
    {
        STrainAllFilter.All => "全部",
        STrainAllFilter.PreRecorded => "全部·预录S",
        _ => $"全部·{Label(filter)}",
    };

    public static bool Matches(HuntTrainMob mob, int? version, STrainAllFilter filter) => filter switch
    {
        STrainAllFilter.All => true,
        STrainAllFilter.V7S => version == 7,
        STrainAllFilter.V6S => version == 6,
        STrainAllFilter.V5S => version == 5,
        STrainAllFilter.V65S => version is 5 or 6,
        STrainAllFilter.V432S => version is 2 or 3 or 4,
        STrainAllFilter.NarrowRift => mob.MobID == NarrowRiftBucketClient.MobId,
        STrainAllFilter.Kirlirger => mob.MobID == KirlirgerClient.MobId,
        STrainAllFilter.PreRecorded => mob.IsEffectivelyPreRecordedPoint,
        _ => true,
    };

    public static int CountMatches(IReadOnlyList<HuntTrainMob> records, Func<HuntTrainMob, int?> versionOf, STrainAllFilter filter)
    {
        if (filter == STrainAllFilter.All) return records.Count;
        var count = 0;
        for (var i = 0; i < records.Count; i++)
            if (Matches(records[i], versionOf(records[i]), filter)) count++;
        return count;
    }
}

public enum ATrainAllFilter
{
    All,
    V7A,
    V6A,
    V5A,
    V4A,
    V65A,
    Other,
}

public static class ATrainAllFilterHelper
{
    public static readonly ATrainAllFilter[] AllValues =
    [
        ATrainAllFilter.All,
        ATrainAllFilter.V7A,
        ATrainAllFilter.V6A,
        ATrainAllFilter.V5A,
        ATrainAllFilter.V4A,
        ATrainAllFilter.V65A,
        ATrainAllFilter.Other,
    ];

    public static string Label(ATrainAllFilter filter) => filter switch
    {
        ATrainAllFilter.V7A => "7A",
        ATrainAllFilter.V6A => "6A",
        ATrainAllFilter.V5A => "5A",
        ATrainAllFilter.V4A => "4A",
        ATrainAllFilter.V65A => "65A",
        ATrainAllFilter.Other => "其他",
        _ => "全部",
    };

    public static string ChipLabel(ATrainAllFilter filter) => filter switch
    {
        ATrainAllFilter.All => "全部",
        _ => $"全部·{Label(filter)}",
    };

    public static bool Matches(int? version, ATrainAllFilter filter) => filter switch
    {
        ATrainAllFilter.All => true,
        ATrainAllFilter.V7A => version == 7,
        ATrainAllFilter.V6A => version == 6,
        ATrainAllFilter.V5A => version == 5,
        ATrainAllFilter.V4A => version == 4,
        ATrainAllFilter.V65A => version is 5 or 6,
        ATrainAllFilter.Other => version is not (4 or 5 or 6 or 7),
        _ => true,
    };

    public static int CountMatches(IReadOnlyList<HuntTrainMob> records, Func<HuntTrainMob, int?> versionOf, ATrainAllFilter filter)
    {
        if (filter == ATrainAllFilter.All) return records.Count;
        var count = 0;
        for (var i = 0; i < records.Count; i++)
            if (Matches(versionOf(records[i]), filter)) count++;
        return count;
    }
}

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

    internal int? VersionOf(HuntTrainMob mob) => _aRankVersion(mob);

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

    /// <summary>
    /// Finds the first living hunt mob in the next world following <paramref name="currentWorldId"/>
    /// according to <paramref name="orderedAllMobs"/>'s world order (wrapping around, never returning the current world).
    /// Prefers a match for <paramref name="preferredPredicate"/> before falling back to any living mob in another world.
    /// </summary>
    public static HuntTrainMob? FindNextWorldFirstLiving(
        IReadOnlyList<HuntTrainMob> orderedAllMobs,
        uint currentWorldId,
        Func<HuntTrainMob, bool>? preferredPredicate = null)
    {
        if (orderedAllMobs.Count == 0) return null;

        var worlds = new List<uint>();
        for (var i = 0; i < orderedAllMobs.Count; i++)
        {
            var wId = orderedAllMobs[i].WorldID;
            if (wId != 0 && !worlds.Contains(wId)) worlds.Add(wId);
        }
        if (worlds.Count == 0) return null;

        var startIdx = worlds.IndexOf(currentWorldId);
        var candidates = new List<uint>();
        if (startIdx >= 0)
        {
            for (var step = 1; step < worlds.Count; step++)
                candidates.Add(worlds[(startIdx + step) % worlds.Count]);
        }
        else
        {
            candidates.AddRange(worlds);
        }
        if (candidates.Count == 0) return null;

        if (preferredPredicate != null)
        {
            foreach (var wId in candidates)
            {
                for (var i = 0; i < orderedAllMobs.Count; i++)
                {
                    var m = orderedAllMobs[i];
                    if (m.WorldID == wId && !m.Dead && preferredPredicate(m))
                        return m;
                }
            }
        }

        foreach (var wId in candidates)
        {
            for (var i = 0; i < orderedAllMobs.Count; i++)
            {
                var m = orderedAllMobs[i];
                if (m.WorldID == wId && !m.Dead)
                    return m;
            }
        }

        return null;
    }
}
