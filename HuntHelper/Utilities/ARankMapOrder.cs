using HuntHelper.Managers.Hunts.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace HuntHelper.Utilities;

/// <summary>
/// Default insertion and shortest-route ordering for A-rank hunts.
/// Keeps each expansion/map contiguous (ordered by instance within a map) and optimizes
/// travel order inside each (territory, map, instance) using crystal-entry + teleport-penalty
/// distance (inspired by DR coverage routing) unless the player manually reordered that world.
/// </summary>
public static class ARankMapOrder
{
    /// <summary>Approximate teleport cast + load penalty in HHT map units (25s / (50m/unit / 20m/s) = 10).</summary>
    public const float TeleportPenaltyMapUnits = 10.0f;

    private static readonly Dictionary<uint, (int Version, int Position)> Maps = Build();
    private static Dictionary<uint, (int, int)> Build()
    {
        var maps = new Dictionary<uint, (int, int)>();
        void Add(int version, params uint[] territories)
        { for (var i = 0; i < territories.Length; i++) maps.Add(territories[i], (version, i)); }
        // TerritoryType IDs, verified against Data/SpawnPointData.json.
        // Fringes, Peaks, Lochs, Ruby Sea, Yanxia, Azim Steppe.
        Add(4, 612, 620, 621, 613, 614, 622);
        // Lakeland, Kholusia, Amh Araeng, Il Mheg, Rak'tika, Tempest.
        Add(5, 813, 814, 815, 816, 817, 818);
        // Thavnair, Labyrinthos, Garlemald, Mare, Elpis, Ultima Thule.
        Add(6, 957, 956, 958, 959, 961, 960);
        // Urqopacha, Kozama'uka, Yak T'el, Shaaloani, Heritage Found, Living Memory.
        Add(7, 1187, 1188, 1189, 1190, 1191, 1192);
        return maps;
    }

    public static int InsertionIndex(IReadOnlyList<HuntTrainMob> records, HuntTrainMob incoming)
    {
        if (!Maps.TryGetValue(incoming.TerritoryID, out var key)) return records.Count;
        var sameMap = -1;
        var sameMapHigherInst = -1;
        var firstLater = -1;
        var lastVersion = -1;
        for (var i = 0; i < records.Count; i++)
        {
            // The caller supplies a world-specific list; also reject any foreign row here.
            if (records[i].WorldID != incoming.WorldID || !Maps.TryGetValue(records[i].TerritoryID, out var existing) ||
                existing.Version != key.Version) continue;
            lastVersion = i;
            if (existing.Position == key.Position)
            {
                if (records[i].Instance <= incoming.Instance)
                    sameMap = i;
                else if (sameMapHigherInst < 0)
                    sameMapHigherInst = i;
            }
            if (existing.Position > key.Position && firstLater < 0) firstLater = i;
        }
        // Keep discoveries from the same map together, ordered by instance ascending to minimize switching.
        return sameMap >= 0 ? sameMap + 1
            : sameMapHigherInst >= 0 ? sameMapHigherInst
            : firstLater >= 0 ? firstLater
            : lastVersion >= 0 ? lastVersion + 1
            : records.Count;
    }

    /// <summary>
    /// Optimizes living A-rank visit order within each (TerritoryID, MapID, Instance) slice of a single
    /// world train using a crystal-aware shortest open route (exact Held-Karp DP for &lt;= 12 stops).
    /// Returns true if any rows were reordered.
    /// </summary>
    public static bool OptimizeZoneRoutes(
        IList<HuntTrainMob> train,
        Func<uint, IReadOnlyList<Vector2>> crystalsOf,
        uint territoryFilter = 0,
        uint instanceFilter = uint.MaxValue)
    {
        if (train.Count < 2) return false;
        var changed = false;
        var groups = train
            .Select((mob, idx) => (Mob: mob, Index: idx))
            .Where(x => !x.Mob.Dead &&
                        (territoryFilter == 0 || x.Mob.TerritoryID == territoryFilter) &&
                        (instanceFilter == uint.MaxValue || x.Mob.Instance == instanceFilter) &&
                        float.IsFinite(x.Mob.Position.X) && float.IsFinite(x.Mob.Position.Y))
            .GroupBy(x => (x.Mob.TerritoryID, x.Mob.MapID, x.Mob.Instance));

        foreach (var grp in groups)
        {
            var slots = grp.ToArray();
            if (slots.Length < 2 || slots.Length > 64) continue;
            // Ensure slots share the contiguous range or reorder strictly within their occupied slots.
            var points = slots.Select(s => s.Mob.Position).ToArray();
            var crystals = crystalsOf(grp.Key.TerritoryID)
                .Where(c => float.IsFinite(c.X) && float.IsFinite(c.Y))
                .ToArray();

            var startCosts = points.Select(p =>
                crystals.Length == 0 ? 0f : crystals.Min(c => Vector2.Distance(c, p))).ToArray();

            float LegCost(int from, int to)
            {
                var direct = Vector2.Distance(points[from], points[to]);
                if (crystals.Length == 0) return direct;
                var via = TeleportPenaltyMapUnits + startCosts[to];
                return MathF.Min(direct, via);
            }

            float RouteCost(IReadOnlyList<int> route)
            {
                var sum = startCosts[route[0]];
                for (int i = 1; i < route.Count; i++)
                    sum += LegCost(route[i - 1], route[i]);
                return sum;
            }

            var currentOrder = Enumerable.Range(0, points.Length).ToArray();
            var bestOrder = points.Length <= 12
                ? SolveExact(points.Length, startCosts, LegCost)
                : SolveGreedy(points.Length, startCosts, LegCost, RouteCost);

            if (RouteCost(bestOrder) + 0.001f >= RouteCost(currentOrder)) continue;
            for (int i = 0; i < slots.Length; i++)
                train[slots[i].Index] = slots[bestOrder[i]].Mob;
            changed = true;
        }
        return changed;
    }

    private static int[] SolveExact(int n, float[] starts, Func<int, int, float> legCost)
    {
        var size = 1 << n;
        var dp = new float[size, n];
        var parent = new int[size, n];
        for (int mask = 0; mask < size; mask++)
            for (int i = 0; i < n; i++) { dp[mask, i] = float.PositiveInfinity; parent[mask, i] = -1; }
        for (int i = 0; i < n; i++) dp[1 << i, i] = starts[i];

        for (int mask = 1; mask < size; mask++)
        {
            for (int last = 0; last < n; last++)
            {
                var cur = dp[mask, last];
                if (!float.IsFinite(cur)) continue;
                for (int next = 0; next < n; next++)
                {
                    if ((mask & (1 << next)) != 0) continue;
                    var combined = mask | (1 << next);
                    var cand = cur + legCost(last, next);
                    if (cand + 0.001f >= dp[combined, next]) continue;
                    dp[combined, next] = cand;
                    parent[combined, next] = last;
                }
            }
        }

        var end = 0;
        var best = float.PositiveInfinity;
        for (int i = 0; i < n; i++)
        {
            if (dp[size - 1, i] < best) { best = dp[size - 1, i]; end = i; }
        }
        var route = new int[n];
        var rem = size - 1;
        for (int i = n - 1; i >= 0; i--)
        {
            route[i] = end;
            var prev = parent[rem, end];
            rem ^= 1 << end;
            end = prev;
        }
        return route;
    }

    private static int[] SolveGreedy(int n, float[] starts, Func<int, int, float> legCost, Func<IReadOnlyList<int>, float> routeCost)
    {
        var remaining = Enumerable.Range(0, n).ToList();
        var route = new List<int>(n);
        while (remaining.Count > 0)
        {
            var next = remaining.OrderBy(i => route.Count == 0 ? starts[i] : legCost(route[^1], i)).First();
            route.Add(next);
            remaining.Remove(next);
        }
        var best = routeCost(route);
        for (int pass = 0; pass < 4; pass++)
        {
            for (int i = 0; i < route.Count - 1; i++)
            {
                for (int j = i + 1; j < route.Count; j++)
                {
                    route.Reverse(i, j - i + 1);
                    var c = routeCost(route);
                    if (c + 0.001f < best) best = c;
                    else route.Reverse(i, j - i + 1);
                }
            }
        }
        return route.ToArray();
    }
}
