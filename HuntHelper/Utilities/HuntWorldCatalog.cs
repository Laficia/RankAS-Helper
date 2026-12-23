using HuntHelper.Managers.Hunts.Models;
using System.Collections.Generic;
using System.Linq;

namespace HuntHelper.Utilities;

public sealed record HuntWorldCatalogEntry(uint WorldId, string Name, uint DataCenterId, string DataCenterName, uint Region, bool IsPublic);

/// <summary>The CN sheet marks active worlds IsPublic=false; valid CN DC assignment identifies them.</summary>
public static class HuntWorldCatalog
{
    // This row is present in the CN sheet even though players cannot visit the world.
    // Match the name so a maintenance change cannot blacklist a reassigned world ID.
    internal static bool IsUnopened(string? name) => name?.Trim() == "亚马乌罗提";

    public static IReadOnlyList<HuntTrainWorld> Select(IEnumerable<HuntWorldCatalogEntry> rows, uint currentWorld, bool chineseClient)
        => Select(rows, currentWorld, chineseClient, out _);

    internal static IReadOnlyList<HuntTrainWorld> Select(IEnumerable<HuntWorldCatalogEntry> rows, uint currentWorld, bool chineseClient,
        out bool chineseRegion, ISet<uint>? unopenedIds = null)
    {
        var entries = rows.ToList();
        var current = entries.FirstOrDefault(w => w.WorldId == currentWorld);
        chineseRegion = chineseClient || current?.Region == 5;
        var region = chineseRegion ? 5u : current?.Region ?? 0;
        if (region == 0) return new List<HuntTrainWorld>();
        if (chineseRegion && unopenedIds != null)
            foreach (var entry in entries)
                if (entry.Region == region && entry.WorldId != 0 && IsUnopened(entry.Name)) unopenedIds.Add(entry.WorldId);
        return entries.Where(w => w.WorldId != 0 && w.DataCenterId != 0 &&
                !string.IsNullOrWhiteSpace(w.Name) && !string.IsNullOrWhiteSpace(w.DataCenterName) &&
                w.Region == region && (region == 5 ? w.WorldId >= 1000 && !IsUnopened(w.Name) : w.IsPublic))
            .DistinctBy(w => w.WorldId)
            .OrderBy(w => region == 5 ? CnWorldCatalog.GetBearWorldRank(w.Name) : (int)w.DataCenterId)
            .ThenBy(w => w.WorldId)
            .Select(w => new HuntTrainWorld(w.WorldId, w.Name, w.DataCenterName, 0)).ToList();
    }
}
