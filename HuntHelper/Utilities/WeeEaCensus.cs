using System;
using System.Collections.Generic;
using System.Numerics;

namespace HuntHelper.Utilities;

/// <summary>
/// Tracks nearby Wee Ea (小异亚) minions in Ultima Thule (Territory 960) for Narrow-rift spawning.
/// Uses horizontal distance &lt;= 10 yalms for the spawn trigger radius and also counts total visible minions.
/// </summary>
public sealed class WeeEaCensus(Vector3 playerPosition)
{
    public const uint TerritoryId = STriggerCatalog.WeeEaTerritoryId;
    public const uint CompanionBaseId = STriggerCatalog.WeeEaCompanionBaseId;
    public const float Radius = 10f;

    public int NearbyCount { get; private set; }
    public int TotalVisibleCount { get; private set; }
    public int OtherVisibleCount { get; private set; }
    private readonly HashSet<uint> _nearbyOwners = new();
    public int UniqueNearbyOwners => _nearbyOwners.Count;

    public void Observe(Vector3 position, uint baseId, string? fallbackName, uint ownerId)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Z)) return;
        var isWeeEa = baseId == CompanionBaseId || (baseId == 0 && fallbackName == "小异亚");
        if (!isWeeEa)
        {
            OtherVisibleCount++;
            return;
        }

        TotalVisibleCount++;
        var dx = position.X - playerPosition.X;
        var dz = position.Z - playerPosition.Z;
        if (dx * dx + dz * dz <= Radius * Radius)
        {
            NearbyCount++;
            if (ownerId is not (0 or 0xE0000000))
                _nearbyOwners.Add(ownerId);
        }
    }
}
