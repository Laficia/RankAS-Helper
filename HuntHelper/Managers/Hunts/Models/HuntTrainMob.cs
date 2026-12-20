using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.SeStringHandling;
using HuntHelper.Utilities;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System;
using System.Numerics;

namespace HuntHelper.Managers.Hunts.Models;

public enum HuntRecordSource { Unknown, Scan, Sonar, Import, Nest }

public partial class HuntTrainMob
{
    public string Name { get; set; }
    public uint MobID { get; init; }
    public string MapName { get; init; } //map name never actually gets used...
    public DateTime LastSeenUTC { get; set; }
    public Vector2 Position { get; set; }
    [JsonIgnore]
    public SeString MapLink => SeString.CreateMapLink(TerritoryID, MapID, Position.X, Position.Y)!;
    public bool Dead { get; set; }

    public uint TerritoryID { get; init; }
    public uint MapID { get; init; }
    public uint Instance { get; init; }
    public uint WorldID { get; init; }
    public string WorldName { get; init; }
    public string DataCenterName { get; init; }
    public Vector3? WorldPosition { get; set; }
    [JsonConverter(typeof(StringEnumConverter))]
    public HuntRecordSource Source { get; set; }
    public DateTime? RecordedAtUtc { get; set; }
    public DateTime? LastObservedUtc { get; set; }
    public DateTime? SonarReceivedUtc { get; set; }
    public DateTime? ImportedAtUtc { get; set; }
    public DateTime? SonarKilledUtc { get; set; }

    // Platform timestamps are independent of local chat receipt and patrol observations.
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public DateTime? SonarUpdatedUtc { get; set; }
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public DateTime? NestUpdatedUtc { get; set; }
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    internal DateTime? NestKilledUtc { get; set; }
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    internal DateTime? RestoredUtc { get; set; }
    [JsonIgnore]
    internal DateTime? LatestKillUtc => NestKilledUtc > SonarKilledUtc.GetValueOrDefault() ? NestKilledUtc : SonarKilledUtc;

    internal void ClearReportTimes()
    {
        SonarUpdatedUtc = NestUpdatedUtc = NestKilledUtc = RestoredUtc = null;
    }

    internal bool RefreshReportTime(HuntTrainMob report)
    {
        if (Dead || TerritoryID != report.TerritoryID || MapID != report.MapID ||
            !IsSameAs(report.MobID, report.Instance, report.WorldID)) return false;
        if (report.Source == HuntRecordSource.Sonar && report.SonarUpdatedUtc > SonarUpdatedUtc.GetValueOrDefault())
            SonarUpdatedUtc = report.SonarUpdatedUtc;
        else if (report.Source == HuntRecordSource.Nest && report.NestUpdatedUtc > NestUpdatedUtc.GetValueOrDefault())
            NestUpdatedUtc = report.NestUpdatedUtc;
        else return false;
        if (report.Source is HuntRecordSource.Sonar or HuntRecordSource.Nest)
        {
            IsPreRecordedPoint = false;
            PointTriggerPercent = null;
        }
        return true;
    }

    // Keep an explicit conductor override separate from automatic life/death observations.
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    internal bool DismissedSonarKill { get; set; }

    [JsonIgnore]
    internal bool HasConfirmedKill => !DismissedSonarKill && LatestKillUtc is { } killed &&
        (LastObservedUtc ?? LastSeenUTC) <= killed;


    // These annotations live in the local train and its snapshots, never in a public share code.
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public int? STrainOrder { get; set; }
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool IsPreRecordedPoint { get; set; }
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public int? PointTriggerPercent { get; set; }

    // Also recognize pre-1.0.0.91 point-center additions saved as 2D Scan rows without live/relay/import timestamps.
    [JsonIgnore]
    internal bool IsEffectivelyPreRecordedPoint =>
        IsPreRecordedPoint ||
        (!HuntMobMarkerPalette.IsSSMain(MobID) &&
         Source == HuntRecordSource.Scan &&
         WorldPosition == null &&
         !SonarReceivedUtc.HasValue &&
         !SonarUpdatedUtc.HasValue &&
         !NestUpdatedUtc.HasValue &&
         !ImportedAtUtc.HasValue);

    internal HuntTrainMob ForSharing()
    {
        if (SonarUpdatedUtc == null && NestUpdatedUtc == null && NestKilledUtc == null && RestoredUtc == null &&
            !DismissedSonarKill && Source != HuntRecordSource.Nest && !STrainOrder.HasValue &&
            !IsPreRecordedPoint && !PointTriggerPercent.HasValue &&
            !ShouldSerializeTriggerName() && !ShouldSerializeTriggerWorldID() &&
            !ShouldSerializeTriggerWorldName() && AdditionalTriggers == null) return this;
        var copy = (HuntTrainMob)MemberwiseClone();
        copy.ClearTrigger();
        copy.ClearReportTimes();
        copy.STrainOrder = null;
        copy.IsPreRecordedPoint = false;
        copy.PointTriggerPercent = null;
        copy.DismissedSonarKill = false;
        // Old HHT versions cannot deserialize the new local source enum value.
        if (copy.Source == HuntRecordSource.Nest) copy.Source = HuntRecordSource.Unknown;
        return copy;
    }

    // An explicitly exported world 0 must remain unknown; only old sharing codes
    // without a WorldID field should inherit their import destination.
    [JsonIgnore]
    public bool HasWorldMetadata { get; }

    [JsonConstructor]
    public HuntTrainMob(string name, uint mobId, uint territoryId, uint mapId, uint instance, string mapName, Vector2 position, DateTime lastSeenUTC, bool dead = false,
        uint? worldId = null, string worldName = "", string dataCenterName = "", Vector3? worldPosition = null,
        HuntRecordSource source = HuntRecordSource.Unknown, DateTime? recordedAtUtc = null,
        DateTime? lastObservedUtc = null, DateTime? sonarReceivedUtc = null, DateTime? importedAtUtc = null, DateTime? sonarKilledUtc = null)
    {
        Name = name;
        MobID = mobId;
        MapName = mapName;
        Position = position;
        LastSeenUTC = lastSeenUTC;
        Dead = dead;
        TerritoryID = territoryId;
        MapID = mapId;
        Instance = instance;
        WorldID = worldId ?? 0;
        WorldName = HuntTrainWorld.GetDisplayName(WorldID, worldName);
        DataCenterName = dataCenterName ?? string.Empty;
        WorldPosition = worldPosition;
        Source = source; RecordedAtUtc = recordedAtUtc; LastObservedUtc = lastObservedUtc;
        SonarReceivedUtc = sonarReceivedUtc; ImportedAtUtc = importedAtUtc; SonarKilledUtc = sonarKilledUtc;
        HasWorldMetadata = worldId.HasValue;
    }


    /// <summary>
    /// returns the time elapsed, in minutes, since the mob was last seen.
    /// </summary>
    /// <returns></returns>
    public int TimeSinceLastSeen()
    {
        return 1;
    }

    /// <summary>
    /// marks the mob as dead
    /// </summary>
    public void MarkDead()
    {
        Dead = true;
    }

    public bool IsSameAs(uint mobID, uint instance)
    {
        return MobID == mobID && Instance == instance;
    }

    public bool IsSameAs(uint mobID, uint instance, uint worldID) =>
        IsSameAs(mobID, instance) && WorldID == worldID;

    public HuntTrainMob WithWorld(HuntTrainWorld world) =>
        new(Name, MobID, TerritoryID, MapID, Instance, MapName, Position, LastSeenUTC,
            Dead, world.WorldID, world.WorldName, world.DataCenterName, WorldPosition,
            Source, RecordedAtUtc, LastObservedUtc, SonarReceivedUtc, ImportedAtUtc, SonarKilledUtc)
        {
            SonarUpdatedUtc = world.WorldID == WorldID ? SonarUpdatedUtc : null,
            NestUpdatedUtc = world.WorldID == WorldID ? NestUpdatedUtc : null,
            NestKilledUtc = world.WorldID == WorldID ? NestKilledUtc : null,
            RestoredUtc = world.WorldID == WorldID ? RestoredUtc : null,
            IsPreRecordedPoint = IsPreRecordedPoint,
            PointTriggerPercent = PointTriggerPercent,
        };
}

public static class HuntTrainMobExtensions
{
    public static HuntTrainMob ToHuntTrainMob(
        this IBattleNpc mob,
        uint territoryId,
        uint mapId,
        uint instance,
        string mapName,
        float zoneMapCoordSize,
        bool isDead = false,
        uint? worldId = null,
        string worldName = "",
        string dataCenterName = ""
    ) =>
        new(
            mob.Name.TextValue,
            mob.NameId,
            territoryId,
            mapId,
            instance,
            mapName,
            MapHelpers.ConvertToMapCoordinate(mob.Position, zoneMapCoordSize),
            DateTime.UtcNow,
            isDead,
            worldId,
            worldName,
            dataCenterName,
            mob.Position, HuntRecordSource.Scan, DateTime.UtcNow, DateTime.UtcNow
        );
}
