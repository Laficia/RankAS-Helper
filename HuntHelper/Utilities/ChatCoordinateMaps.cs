using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;

namespace HuntHelper.Utilities;

/// <summary>Resolves visible map coordinates against the client's localized map sheets.</summary>
internal sealed class ChatCoordinateMaps(IDataManager data, IClientState client)
{
    private Dictionary<string, List<Map>>? names;
    private Dictionary<string, List<Map>> Index => names ??= BuildIndex();
    internal IReadOnlyCollection<string> Names => Index.Keys;

    private Dictionary<string, List<Map>> BuildIndex()
    {
        var index = new Dictionary<string, List<Map>>(StringComparer.OrdinalIgnoreCase);
        foreach (var map in data.GetExcelSheet<Map>())
        {
            if (!IsUsable(map)) continue;
            var name = map.PlaceName.ValueNullable?.Name.ToString() ?? "";
            var layer = map.PlaceNameSub.ValueNullable?.Name.ToString() ?? "";
            Add(name, map);
            if (name.Length != 0 && layer.Length != 0) Add(name + " " + layer, map);
            var zone = map.TerritoryType.ValueNullable;
            if (zone?.Map.RowId == map.RowId) Add(zone.Value.PlaceName.ValueNullable?.Name.ToString() ?? "", map);
        }
        return index;

        void Add(string name, Map map)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            if (!index.TryGetValue(name, out var candidates)) index.Add(name, candidates = new List<Map>());
            if (candidates.Count == 0 || candidates[^1].RowId != map.RowId) candidates.Add(map);
        }
    }

    private static bool IsUsable(Map map) =>
        map.TerritoryType.RowId != 0 && map.SizeFactor != 0 && map.Id.ToString() is not ("" or "default/00");

    internal bool TryGetMap(string? name, float x, float y, out uint territoryId, out uint mapId)
    {
        territoryId = 0;
        mapId = 0;
        var currentTerritory = client.TerritoryType;
        var currentMap = client.MapId;
        bool IsCurrent(Map map) => currentTerritory != 0 && map.RowId == currentMap &&
            (map.TerritoryType.RowId == currentTerritory ||
             data.GetExcelSheet<TerritoryType>().GetRowOrDefault(currentTerritory)?.Map.RowId == currentMap);

        Map? selected;
        if (name == null)
        {
            selected = data.GetExcelSheet<Map>().GetRowOrDefault(currentMap);
            if (selected is not { } current || !IsUsable(current) || !IsCurrent(current)) return false;
        }
        else
        {
            if (!Index.TryGetValue(name, out var candidates)) return false;
            selected = candidates.Count == 1 ? candidates[0] : null;
            if (selected == null)
            {
                int visibleCount = 0;
                foreach (var candidate in candidates)
                {
                    if (IsCurrent(candidate)) { selected = candidate; break; }
                    // Quest/event copies can share an overworld name (e.g. Mor Dhona).
                    // Multiple regular floors still require the current floor or its qualified name.
                    if (candidate.IsEvent || candidate.PriorityUI == 0) continue;
                    selected = ++visibleCount == 1 ? candidate : null;
                }
            }
        }
        if (selected is not { } target) return false;
        // The map texture spans 41 displayed units at SizeFactor 100 and starts at 1.
        var upperBound = 1f + 4100f / target.SizeFactor;
        if (!(x >= 1 && x <= upperBound && y >= 1 && y <= upperBound)) return false;
        territoryId = IsCurrent(target) ? currentTerritory : target.TerritoryType.RowId;
        mapId = target.RowId;
        return true;
    }
}
