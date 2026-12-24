using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HuntHelper.Managers.Hunts;

public enum RelayRecordResult { Ignored, Added, Updated }

public class TrainList<T> : List<T>
{
    public event Action? TrainChanged;

    public new void Add(T item)
    {
        base.Add(item);
        NotifyChanged();
    }

    public new void AddRange(IEnumerable<T> collection)
    {
        base.AddRange(collection);
        NotifyChanged();
    }

    public new void Insert(int index, T item)
    {
        base.Insert(index, item);
        NotifyChanged();
    }

    public new bool Remove(T item)
    {
        var removed = base.Remove(item);
        if (removed) NotifyChanged();
        return removed;
    }

    public new int RemoveAll(Predicate<T> match)
    {
        var removed = base.RemoveAll(match);
        if (removed > 0) NotifyChanged();
        return removed;
    }

    public new void Clear()
    {
        if (Count == 0) return;
        base.Clear();
        NotifyChanged();
    }

    public void ReplaceWith(IEnumerable<T> collection)
    {
        var replacement = collection.ToList();
        base.Clear();
        base.AddRange(replacement);
        NotifyChanged();
    }

    public void Swap(int first, int second)
    {
        (base[first], base[second]) = (base[second], base[first]);
        NotifyChanged();
    }

    public void NotifyChanged() => TrainChanged?.Invoke();
}

public class TrainManager : IDisposable
{
    private readonly IGameGui _gameGui;
    private readonly Func<HuntTrainWorld> _currentWorldProvider;
    private readonly Func<HuntTrainMob, bool> _acceptRecord;
    private readonly bool _defaultARankMapOrder;
    private readonly string _huntTrainFilePath;
    private readonly Dictionary<uint, TrainList<HuntTrainMob>> _trainsByWorld = new();
    private readonly Dictionary<uint, HuntTrainWorld> _worlds = new();
    private readonly List<HuntTrainMob> _importedTrain = new();
    private readonly List<int> _untaggedImportRows = new();
    private readonly object _saveLock = new();
    private uint _selectedWorldId;
    private bool _selectionChosen;
    private bool _suppressSave;
    private bool _canSave = true;
    private DateTime _lastSaveUtc;
    public TrainSnapshotStore Snapshots { get; }
    public string? ActionError { get; private set; }
    public long RecordsRevision { get; private set; }
    private long _preRecordedCacheRev = -1;
    private bool _hasPreRecordedLiving;
    internal bool HasPreRecordedLiving
    {
        get
        {
            if (_defaultARankMapOrder) return false;
            if (_preRecordedCacheRev == RecordsRevision) return _hasPreRecordedLiving;
            _preRecordedCacheRev = RecordsRevision;
            _hasPreRecordedLiving = false;
            foreach (var list in _trainsByWorld.Values)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    if (!list[i].Dead && list[i].IsEffectivelyPreRecordedPoint)
                    {
                        _hasPreRecordedLiving = true;
                        return true;
                    }
                }
            }
            return false;
        }
    }

    public TrainList<HuntTrainMob> HuntTrain => GetOrCreateTrain(SelectedWorldId);
    public IReadOnlyList<HuntTrainMob> ImportedTrain => _importedTrain;
    public Func<HuntTrainMob, bool>? ImportOrderEligible { get; set; }
    public Func<HuntTrainMob, IReadOnlyList<System.Numerics.Vector2>>? ImportEntryPoints { get; set; }
    internal Func<IEnumerable<uint>>? WorldTabOrder { get; set; }
    internal ISet<uint>? ManualOrderWorlds { get; set; }
    internal Action? ManualOrderChanged { get; set; }
    internal Func<uint, IReadOnlyList<System.Numerics.Vector2>>? RouteCrystalPoints { get; set; }
    private bool _recordTrain;
    private Func<uint, uint, uint, bool>? _recordFilter;
    internal long RecordingGeneration { get; private set; }
    internal bool ManualARecording { get; private set; }
    internal IReadOnlyList<uint> ManualARecordingWorlds { get; private set; } = [];
    internal int ManualARecordingVersion { get; private set; }
    internal string RecordingSummary { get; private set; } = string.Empty;
    public bool RecordTrain
    {
        get => _recordTrain;
        set
        {
            if (_recordTrain == value) return;
            SetRecording(value, null);
        }
    }

    private void SetRecording(bool enabled, Func<uint, uint, uint, bool>? filter, bool manualA = false, string summary = "",
        IReadOnlyList<uint>? manualWorlds = null, int manualVersion = 0)
    {
        _recordTrain = enabled;
        _recordFilter = filter;
        RecordingSummary = summary;
        ManualARecording = manualA;
        ManualARecordingWorlds = manualA && manualWorlds != null ? manualWorlds : [];
        ManualARecordingVersion = manualA ? manualVersion : 0;
        RecordingGeneration++;
    }

    internal void StartManualARecording(IReadOnlyList<uint> worlds, int version, Func<uint, int?> resolveVersion)
    {
        if (RecordingSuppressed || worlds.Count == 0 || worlds.Contains(0u) || version is < 2 or > 7) return;
        // Freeze the confirmed scope. Changing finder settings later cannot widen it.
        var frozen = worlds.Distinct().ToArray();
        var selected = frozen.ToHashSet();
        var label = selected.Count == 1 && _worlds.TryGetValue(frozen[0], out var server)
            ? server.WorldName : $"{selected.Count} 服";
        SetRecording(true, (world, mob, _) => selected.Contains(world) && resolveVersion(mob) == version,
            manualA: true, summary: $"{version}A · {label}", manualWorlds: frozen, manualVersion: version);
    }

    internal void StartFinderRecording(Func<uint, uint, uint, bool> filter) => SetRecording(true, filter);

    internal bool AllowsRecording(uint worldId, uint mobId, uint territoryId) =>
        CanRecord && (_recordFilter == null || _recordFilter(worldId, mobId, territoryId));

    // Pause automatic intake only while verifying the existing A train. Keep the user's toggle.
    internal bool RecordingSuppressed { get; set; }
    internal bool CanRecord => RecordTrain && !RecordingSuppressed;
    public bool ImportFromIPC = false;
    public string? PersistenceError { get; private set; }
    public event Action<HuntTrainMob>? ManualDeadStateChanged;
    public event Action<uint>? WorldDeleted;
    public event Action<uint, int, int>? RecordInserted;

    public IReadOnlyList<HuntTrainMob> GetTrainRecords(uint worldId) =>
        _trainsByWorld.TryGetValue(worldId, out var records) ? records : Array.Empty<HuntTrainMob>();

    public uint SelectedWorldId
    {
        get
        {
            if (!_selectionChosen) GetCurrentWorld();
            return _selectedWorldId;
        }
    }

    public uint CurrentWorldId => GetCurrentWorld().WorldID;

    public TrainManager(IChatGui chatGui, IGameGui gameGui, string huntTrainFilePath, IPlayerState playerState,
        Func<HuntTrainMob, bool>? acceptRecord = null, bool defaultARankMapOrder = false)
        : this(chatGui, gameGui, huntTrainFilePath, () => ReadCurrentWorld(playerState), acceptRecord, defaultARankMapOrder)
    {
    }

    public TrainManager(IChatGui chatGui, IGameGui gameGui, string huntTrainFilePath, Func<HuntTrainWorld> currentWorldProvider,
        Func<HuntTrainMob, bool>? acceptRecord = null, bool defaultARankMapOrder = false)
    {
        _ = chatGui;
        _gameGui = gameGui;
        _huntTrainFilePath = huntTrainFilePath;
        _currentWorldProvider = currentWorldProvider;
        _acceptRecord = acceptRecord ?? (_ => true);
        _defaultARankMapOrder = defaultARankMapOrder;
        Snapshots = new TrainSnapshotStore(huntTrainFilePath);
        LoadHuntTrainRecord();
        GetCurrentWorld();
    }

    private static HuntTrainWorld ReadCurrentWorld(IPlayerState playerState)
    {
        var world = playerState.CurrentWorld;
        return new HuntTrainWorld(world.RowId,
            world.ValueNullable?.Name.ToString() ?? string.Empty,
            world.ValueNullable?.DataCenter.ValueNullable?.Name.ToString() ?? string.Empty, 0);
    }

    public HuntTrainWorld GetCurrentWorld()
    {
        var world = _currentWorldProvider();
        RememberWorld(world);
        GetOrCreateTrain(world.WorldID);
        // Follow the visited world until the user explicitly chooses a tab.
        if (!_selectionChosen && world.WorldID != 0) _selectedWorldId = world.WorldID;
        return WorldWithCount(world.WorldID);
    }

    public IReadOnlyList<HuntTrainWorld> GetWorlds()
    {
        GetCurrentWorld();
        return _worlds.Keys
            .Where(id => _trainsByWorld.TryGetValue(id, out var train) && train.Count > 0)
            .Select(WorldWithCount)
            .OrderBy(w => w.WorldID == 0)
            .ThenBy(w => CnWorldCatalog.GetBearWorldRank(w.WorldName))
            .ThenBy(w => w.DataCenterName)
            .ThenBy(w => w.WorldName)
            .ToList();
    }

    public void SelectWorld(uint worldID)
    {
        _selectionChosen = true;
        _selectedWorldId = worldID;
        GetOrCreateTrain(worldID);
    }

    // Include known empty worlds for import choices without creating empty tabs.
    public IReadOnlyList<HuntTrainWorld> GetImportWorlds()
    {
        GetCurrentWorld();
        return _worlds.Keys.Select(WorldWithCount).ToList();
    }

    public bool HasUntaggedImportRows => _untaggedImportRows.Count > 0;
    public HuntTrainMob? ImportWorldPreview => _importedTrain.Count == 0 ? null :
        _importedTrain[HasUntaggedImportRows ? _untaggedImportRows[0] : 0];
    public bool NeedsImportWorld => HasUntaggedImportRows && ImportWorldPreview?.WorldID == 0;
    public bool CanChooseImportWorld => _importedTrain.Count > 0 &&
        (HasUntaggedImportRows || _importedTrain.All(m => m.WorldID == _importedTrain[0].WorldID));

    public bool SetImportWorld(HuntTrainWorld world)
    {
        if (!CanChooseImportWorld || (HasUntaggedImportRows && world.WorldID == 0)) return false;
        // A mixed code may have both untagged rows and rows with an explicit source world.
        IEnumerable<int> indices = HasUntaggedImportRows ? _untaggedImportRows : Enumerable.Range(0, _importedTrain.Count);
        foreach (var i in indices)
            _importedTrain[i] = _importedTrain[i].WithWorld(world);
        RememberWorld(world);
        return true;
    }

    public void ClearImportPreview()
    {
        _importedTrain.Clear();
        _untaggedImportRows.Clear();
    }

    private void RememberWorld(HuntTrainWorld world)
    {
        var name = HuntTrainWorld.GetDisplayName(world.WorldID, world.WorldName);
        var dataCenter = world.DataCenterName ?? string.Empty;
        if (_worlds.TryGetValue(world.WorldID, out var previous))
        {
            if (name == HuntTrainWorld.GetDisplayName(world.WorldID, string.Empty)) name = previous.WorldName;
            if (string.IsNullOrWhiteSpace(dataCenter)) dataCenter = previous.DataCenterName;
        }
        _worlds[world.WorldID] = new HuntTrainWorld(world.WorldID, name, dataCenter, 0);
    }

    private HuntTrainWorld WorldWithCount(uint worldID)
    {
        var world = _worlds[worldID];
        return world with { Count = _trainsByWorld.TryGetValue(worldID, out var train) ? train.Count : 0 };
    }

    private TrainList<HuntTrainMob> GetOrCreateTrain(uint worldID)
    {
        if (_trainsByWorld.TryGetValue(worldID, out var train)) return train;
        train = new TrainList<HuntTrainMob>();
        train.TrainChanged += OnTrainChanged;
        _trainsByWorld.Add(worldID, train);
        if (!_worlds.ContainsKey(worldID))
            RememberWorld(new HuntTrainWorld(worldID, string.Empty, string.Empty, 0));
        return train;
    }

    private void OnTrainChanged()
    {
        RecordsRevision++;
        if (!_suppressSave) SaveHuntTrainRecord();
    }

    public void Dispose()
    {
        SaveHuntTrainRecord();
        foreach (var train in _trainsByWorld.Values) train.TrainChanged -= OnTrainChanged;
    }

    private static bool IsSameSpawn(HuntTrainMob existing, uint mobId, uint territoryId, uint instance, uint worldId) =>
        existing.IsSameAs(mobId, instance, worldId) && (!HuntMobMarkerPalette.IsSSMain(mobId) || existing.TerritoryID == territoryId);

    private static (uint World, uint Mob, uint Territory, uint Instance) SpawnKey(uint worldId, uint mobId, uint territoryId, uint instance) =>
        (worldId, mobId, HuntMobMarkerPalette.IsSSMain(mobId) ? territoryId : 0u, instance);

    private void AddObservedMob(HuntTrainWorld world, IBattleNpc mob, uint territoryId, uint mapId,
        uint instance, string mapName, float zoneMapCoordSize)
    {
        var recorded = mob.ToHuntTrainMob(territoryId, mapId, instance, mapName, zoneMapCoordSize);
        if (_acceptRecord(recorded)) InsertRecordedMob(GetOrCreateTrain(world.WorldID), recorded.WithWorld(world));
    }

    public void RecordScannedLivingMob(IBattleNpc mob, uint territoryid, uint mapid, uint instance, string mapName, float zoneMapCoordSize)
    {
        if (!CanRecord) return;
        var world = GetCurrentWorld();
        if (!AllowsRecording(world.WorldID, mob.NameId, territoryid)) return;
        var existing = GetOrCreateTrain(world.WorldID).FirstOrDefault(m => IsSameSpawn(m, mob.NameId, territoryid, instance, world.WorldID));
        if (existing == null)
        {
            AddObservedMob(world, mob, territoryid, mapid, instance, mapName, zoneMapCoordSize);
            return;
        }
        var revived = existing.Dead;
        var wasPreRecorded = existing.IsEffectivelyPreRecordedPoint;
        if (revived)
        {
            existing.ClearTrigger();
            existing.ClearReportTimes();
        }
        existing.Dead = false;
        existing.LastSeenUTC = DateTime.UtcNow;
        existing.Source = HuntRecordSource.Scan;
        existing.IsPreRecordedPoint = false;
        existing.PointTriggerPercent = null;
        existing.LastObservedUtc = existing.LastSeenUTC;
        existing.RecordedAtUtc ??= existing.LastSeenUTC;
        existing.WorldPosition = mob.Position;
        existing.Position = MapHelpers.ConvertToMapCoordinate(mob.Position, zoneMapCoordSize);
        if (revived || wasPreRecorded) RecordsRevision++;
        if (revived || wasPreRecorded || DateTime.UtcNow - _lastSaveUtc >= TimeSpan.FromSeconds(30)) SaveHuntTrainRecord();
    }

    private HuntTrainMob? FindLivePatrolRecord(uint worldId, uint mobId, uint territoryId, uint mapId, uint instance)
    {
        if (worldId == 0 || mobId == 0 || territoryId == 0 || mapId == 0) return null;
        return GetTrainRecords(worldId).FirstOrDefault(m =>
            m.MobID == mobId && m.TerritoryID == territoryId && m.MapID == mapId && m.Instance == instance && !m.Dead);
    }

    internal bool ConfirmPatrolAlive(uint worldId, uint mobId, uint territoryId, uint mapId, uint instance)
    {
        var record = FindLivePatrolRecord(worldId, mobId, territoryId, mapId, instance);
        if (record == null) return false;
        var before = (record.Source, record.LastSeenUTC, record.LastObservedUtc);
        record.Source = HuntRecordSource.Scan;
        record.LastSeenUTC = DateTime.UtcNow;
        record.LastObservedUtc = record.LastSeenUTC;
        if (SaveHuntTrainRecord()) return true;
        (record.Source, record.LastSeenUTC, record.LastObservedUtc) = before;
        return false;
    }

    public HuntTrainMob? MarkPatrolMissingDead(uint worldId, uint mobId, uint territoryId, uint mapId, uint instance)
    {
        var record = FindLivePatrolRecord(worldId, mobId, territoryId, mapId, instance);
        if (record == null) return null;
        return Change("巡逻标记死亡", new[] { worldId }, () => record.Dead = true) ? record : null;
    }

    public void ObserveMob(IBattleNpc mob, bool isARank, uint territoryId, uint mapId, uint instance,
        string mapName, float zoneMapCoordSize)
    {
        if (!CanRecord) return;
        var world = GetCurrentWorld();
        if (!AllowsRecording(world.WorldID, mob.NameId, territoryId)) return;
        var existing = GetOrCreateTrain(world.WorldID).FirstOrDefault(m => IsSameSpawn(m, mob.NameId, territoryId, instance, world.WorldID));
        if (existing != null) UpdateSeenRecord(existing, mob, zoneMapCoordSize);
        else if (isARank) AddObservedMob(world, mob, territoryId, mapId, instance, mapName, zoneMapCoordSize);
    }

    // Recording always targets the character's visited world, independently of the UI tab.
    public void AddMob(HuntTrainMob mob)
    {
        if (!_acceptRecord(mob)) return;
        var world = GetCurrentWorld();
        if (_recordFilter != null && !AllowsRecording(world.WorldID, mob.MobID, mob.TerritoryID)) return;
        var train = GetOrCreateTrain(world.WorldID);
        if (train.Any(m => IsSameSpawn(m, mob.MobID, mob.TerritoryID, mob.Instance, world.WorldID))) return;
        InsertRecordedMob(train, mob.WithWorld(world));
    }

    // Explicitly adds or refreshes a live S-rank from the Point Center as if freshly scanned in game.
    public RelayRecordResult AddManualLiveMob(HuntTrainMob mob, IEnumerable<uint>? worldOrder = null)
    {
        ActionError = null;
        if (mob == null || mob.WorldID == 0 || mob.TerritoryID == 0 || mob.MapID == 0 || !_acceptRecord(mob) ||
            !float.IsFinite(mob.Position.X) || !float.IsFinite(mob.Position.Y))
            return RelayRecordResult.Ignored;

        if (MapHelpers.DataManager != null)
            MapHelpers.LocaliseMobNames(new List<HuntTrainMob> { mob });

        var nowUtc = DateTime.UtcNow;
        var world = new HuntTrainWorld(mob.WorldID, mob.WorldName, mob.DataCenterName, 0);
        var existing = GetTrainRecords(mob.WorldID)
            .FirstOrDefault(m => m.IsSameAs(mob.MobID, mob.Instance, mob.WorldID) && m.TerritoryID == mob.TerritoryID);

        if (existing != null)
        {
            var ok = Change("从点位中心更新 S 车记录", new[] { mob.WorldID }, () =>
            {
                RememberWorld(world);
                if (existing.Dead)
                {
                    existing.Dead = false;
                    existing.SonarKilledUtc = null;
                    existing.NestKilledUtc = null;
                    existing.DismissedSonarKill = false;
                    existing.ClearTrigger();
                    existing.ClearReportTimes();
                    existing.IsPreRecordedPoint = mob.IsPreRecordedPoint;
                    existing.PointTriggerPercent = mob.IsPreRecordedPoint ? mob.PointTriggerPercent : null;
                }
                else if (existing.IsPreRecordedPoint && mob.IsPreRecordedPoint)
                {
                    existing.PointTriggerPercent = mob.PointTriggerPercent;
                }
                existing.Position = mob.Position;
                existing.WorldPosition = null;
                existing.Source = HuntRecordSource.Scan;
                existing.LastSeenUTC = nowUtc;
                existing.LastObservedUtc = nowUtc;
                existing.RecordedAtUtc ??= nowUtc;
            });
            return ok ? RelayRecordResult.Updated : RelayRecordResult.Ignored;
        }

        mob.Dead = false;
        mob.Source = HuntRecordSource.Scan;
        mob.LastSeenUTC = nowUtc;
        mob.LastObservedUtc = nowUtc;
        mob.RecordedAtUtc = nowUtc;

        var route = !_defaultARankMapOrder ? GetAllTrainRecords(worldOrder ?? WorldTabOrder?.Invoke()) : null;
        var hasOrder = route != null && route.Exists(m => m.STrainOrder.HasValue);
        var hasSameWorld = route != null && route.Exists(m => m.WorldID == mob.WorldID);
        var insertAt = -1;
        if (route != null)
        {
            if (hasSameWorld)
            {
                if (hasOrder) insertAt = route.FindLastIndex(m => m.WorldID == mob.WorldID) + 1;
            }
            else if (mob.IsPreRecordedPoint && mob.PointTriggerPercent is { } prob)
            {
                insertAt = FindPreRecordedInsertIndex(route, prob);
                // Freeze the route once a pre-recorded point is inserted so WorldID ordering never flips it ahead of live stops.
                hasOrder = true;
            }
            else if (hasOrder)
            {
                insertAt = route.Count;
            }
        }
        var existingOrder = hasOrder ? route : null;
        var affectedWorlds = existingOrder != null
            ? existingOrder.Select(m => m.WorldID).Append(mob.WorldID).Distinct().ToList()
            : new List<uint> { mob.WorldID };

        var added = Change("从点位中心加入 S 车", affectedWorlds, () =>
        {
            RememberWorld(world);
            var placed = mob.WithWorld(world);
            placed.Dead = false;
            placed.Source = HuntRecordSource.Scan;
            placed.LastSeenUTC = nowUtc;
            placed.LastObservedUtc = nowUtc;
            placed.RecordedAtUtc = nowUtc;
            InsertRecordedMob(GetOrCreateTrain(mob.WorldID), placed);
            if (existingOrder != null)
            {
                var pos = insertAt >= 0 && insertAt <= existingOrder.Count ? insertAt : existingOrder.Count;
                existingOrder.Insert(pos, placed);
                for (var i = 0; i < existingOrder.Count; i++)
                    existingOrder[i].STrainOrder = i;
            }
        });
        return added ? RelayRecordResult.Added : RelayRecordResult.Ignored;
    }

    // Place unanchored pre-recorded point hunts in descending probability order only within the trailing
    // unanchored pre-recorded pool, so existing live stops and manually ordered stops never shift.
    internal static int FindPreRecordedInsertIndex(IReadOnlyList<HuntTrainMob> route, int triggerPercent)
    {
        var poolStart = route.Count;
        while (poolStart > 0)
        {
            var candidate = route[poolStart - 1];
            if (!candidate.IsPreRecordedPoint || !candidate.PointTriggerPercent.HasValue)
                break;
            var sameWorldEarlier = false;
            for (var j = 0; j < poolStart - 1; j++)
            {
                if (route[j].WorldID == candidate.WorldID)
                {
                    sameWorldEarlier = true;
                    break;
                }
            }
            if (sameWorldEarlier)
                break;
            poolStart--;
        }

        for (var i = poolStart; i < route.Count; i++)
        {
            if (route[i].PointTriggerPercent!.Value < triggerPercent)
                return i;
        }
        return route.Count;
    }

    // A snapshot only fills missing slots. Do not move a manually ordered stop, overwrite a local
    // observation, or revive a kill from an older entry that is still visible in Sonar.
    internal int AddLiveSnapshot(IEnumerable<HuntTrainMob> records)
    {
        if (!CanRecord) return 0;
        var additions = new List<HuntTrainMob>();
        var pending = new Dictionary<(uint World, uint Mob, uint Territory, uint Instance), HuntTrainMob>();
        var refreshed = false;
        foreach (var m in records)
        {
            if (!AllowsRecording(m.WorldID, m.MobID, m.TerritoryID) ||
                m.Source is not (HuntRecordSource.Sonar or HuntRecordSource.Nest) || m.Dead ||
                m.WorldID == 0 || m.TerritoryID == 0 || m.MapID == 0 || !_acceptRecord(m) ||
                !float.IsFinite(m.Position.X) || !float.IsFinite(m.Position.Y)) continue;
            var key = SpawnKey(m.WorldID, m.MobID, m.TerritoryID, m.Instance);
            if (pending.TryGetValue(key, out var prior))
            {
                prior.RefreshReportTime(m);
                continue;
            }
            var existing = GetTrainRecords(m.WorldID).FirstOrDefault(r => IsSameSpawn(r, m.MobID, m.TerritoryID, m.Instance, m.WorldID));
            if (existing != null)
            {
                refreshed |= existing.RefreshReportTime(m);
                continue;
            }
            pending.Add(key, m);
            additions.Add(m);
        }
        if (!CanRecord) return 0;
        if (additions.Count == 0)
        {
            // Refreshing a timestamp must not displace an undo point for a manual action.
            if (refreshed)
            {
                RecordsRevision++;
                if (!SaveHuntTrainRecord()) { ActionError = PersistenceError; return -1; }
            }
            return 0;
        }
        var existingOrder = !_defaultARankMapOrder && _trainsByWorld.Values.Any(t => t.Any(m => m.STrainOrder.HasValue))
            ? GetAllTrainRecords(WorldTabOrder?.Invoke()) : null;
        var worlds = additions.Select(m => m.WorldID).Distinct().ToList();
        if (existingOrder != null) worlds.AddRange(existingOrder.Select(m => m.WorldID));
        return Change(additions[0].Source == HuntRecordSource.Nest ? "补录雀巢存活点位" : "补录 Sonar 存活点位", worlds, () =>
        {
            foreach (var mob in additions)
            {
                RememberWorld(new(mob.WorldID, mob.WorldName, mob.DataCenterName, 0));
                InsertRecordedMob(GetOrCreateTrain(mob.WorldID), mob);
                if (existingOrder == null) continue;
                var last = existingOrder.FindLastIndex(m => m.WorldID == mob.WorldID);
                existingOrder.Insert(last < 0 ? existingOrder.Count : last + 1, mob);
            }
            if (existingOrder != null)
                for (var i = 0; i < existingOrder.Count; i++) existingOrder[i].STrainOrder = i;
        }) ? additions.Count : -1;
    }

    public RelayRecordResult RecordRelay(HuntTrainMob mob)
    {
        if (!AllowsRecording(mob.WorldID, mob.MobID, mob.TerritoryID) || !_acceptRecord(mob) || !mob.HasWorldMetadata || mob.WorldID == 0 || mob.TerritoryID == 0 || mob.MapID == 0 ||
            !float.IsFinite(mob.Position.X) || !float.IsFinite(mob.Position.Y)) return RelayRecordResult.Ignored;
        mob.Source = HuntRecordSource.Sonar;
        mob.SonarReceivedUtc ??= mob.LastSeenUTC;
        mob.RecordedAtUtc ??= mob.SonarReceivedUtc;
        RememberWorld(new(mob.WorldID, mob.WorldName, mob.DataCenterName, 0));
        var train = GetOrCreateTrain(mob.WorldID);
        var existing = train.FirstOrDefault(m => m.IsSameAs(mob.MobID, mob.Instance, mob.WorldID) && m.TerritoryID == mob.TerritoryID);
        if (existing == null) { InsertRecordedMob(train, mob); return RelayRecordResult.Added; }
        var revivedFromStaleDeath = false;
        if (existing.Dead)
        {
            var lastKnown = existing.LastSeenUTC;
            if (existing.LastObservedUtc is { } obs && obs > lastKnown) lastKnown = obs;
            if (existing.LatestKillUtc is { } killedAt && killedAt > lastKnown) lastKnown = killedAt;
            var relayUtc = mob.SonarReceivedUtc ?? mob.LastSeenUTC;
            if (relayUtc - lastKnown >= TimeSpan.FromMinutes(30))
            {
                existing.Dead = false;
                existing.SonarKilledUtc = null;
                existing.ClearTrigger();
                existing.ClearReportTimes();
                existing.Position = mob.Position;
                existing.WorldPosition = null;
                existing.Source = HuntRecordSource.Sonar;
                revivedFromStaleDeath = true;
            }
        }
        if (!revivedFromStaleDeath && (!existing.WorldPosition.HasValue || System.Numerics.Vector2.DistanceSquared(existing.Position, mob.Position) > .2f * .2f))
        { existing.Position = mob.Position; existing.WorldPosition = null; existing.Source = HuntRecordSource.Sonar; }
        existing.IsPreRecordedPoint = false;
        existing.PointTriggerPercent = null;
        if (!existing.SonarReceivedUtc.HasValue || mob.SonarReceivedUtc > existing.SonarReceivedUtc)
            existing.SonarReceivedUtc = mob.SonarReceivedUtc;
        if (existing.Source == HuntRecordSource.Unknown) existing.Source = HuntRecordSource.Sonar;
        if (mob.LastSeenUTC > existing.LastSeenUTC) existing.LastSeenUTC = mob.LastSeenUTC;
        // A recent map-only announcement cannot revive a dead record or fabricate a height.
        RecordsRevision++;
        SaveHuntTrainRecord();
        return RelayRecordResult.Updated;
    }

    // Promotes an already-queued living pre-recorded point to a live S when seen directly in game, even if recording is off.
    internal bool PromoteExistingPreRecordedScan(IBattleNpc mob, uint territoryId, uint instance, float zoneMapCoordSize)
    {
        if (_defaultARankMapOrder || !HasPreRecordedLiving) return false;
        var world = GetCurrentWorld();
        if (world.WorldID == 0) return false;
        var existing = GetTrainRecords(world.WorldID).FirstOrDefault(m =>
            !m.Dead && m.IsEffectivelyPreRecordedPoint && IsSameSpawn(m, mob.NameId, territoryId, instance, world.WorldID));
        if (existing == null) return false;
        existing.LastSeenUTC = DateTime.UtcNow;
        existing.LastObservedUtc = existing.LastSeenUTC;
        existing.RecordedAtUtc ??= existing.LastSeenUTC;
        existing.Source = HuntRecordSource.Scan;
        existing.IsPreRecordedPoint = false;
        existing.PointTriggerPercent = null;
        existing.WorldPosition = mob.Position;
        existing.Position = MapHelpers.ConvertToMapCoordinate(mob.Position, zoneMapCoordSize);
        RecordsRevision++;
        SaveHuntTrainRecord();
        return true;
    }

    // Promotes an already-queued living pre-recorded point to a live S on a Sonar announcement, even if recording is off.
    internal bool PromoteExistingPreRecordedRelay(HuntTrainMob mob)
    {
        if (_defaultARankMapOrder || !HasPreRecordedLiving || !mob.HasWorldMetadata ||
            mob.WorldID == 0 || mob.TerritoryID == 0 || mob.MapID == 0 || !_acceptRecord(mob) ||
            !float.IsFinite(mob.Position.X) || !float.IsFinite(mob.Position.Y))
            return false;
        var existing = GetTrainRecords(mob.WorldID).FirstOrDefault(m =>
            !m.Dead && m.IsEffectivelyPreRecordedPoint && m.IsSameAs(mob.MobID, mob.Instance, mob.WorldID) && m.TerritoryID == mob.TerritoryID);
        if (existing == null) return false;
        existing.Position = mob.Position;
        existing.WorldPosition = null;
        existing.Source = HuntRecordSource.Sonar;
        existing.IsPreRecordedPoint = false;
        existing.PointTriggerPercent = null;
        var received = mob.SonarReceivedUtc ?? mob.LastSeenUTC;
        if (!existing.SonarReceivedUtc.HasValue || received > existing.SonarReceivedUtc)
            existing.SonarReceivedUtc = received;
        if (mob.LastSeenUTC > existing.LastSeenUTC) existing.LastSeenUTC = mob.LastSeenUTC;
        RecordsRevision++;
        SaveHuntTrainRecord();
        return true;
    }

    // An opening sync is one undoable operation, including when it covers several worlds.
    internal int ApplyAKillHistory(Dictionary<HuntTrainMob, DateTime> kills, HuntRecordSource source)
    {
        if (!CanRecord || kills.Count == 0 || source is not (HuntRecordSource.Sonar or HuntRecordSource.Nest)) return 0;
        var pending = kills.Where(pair =>
        {
            var (row, time) = pair;
            return ContainsMob(row) && !row.Dead && AllowsRecording(row.WorldID, row.MobID, row.TerritoryID) &&
                row.LastSeenUTC != default && time > row.LastSeenUTC && time > row.LastObservedUtc.GetValueOrDefault() &&
                time > row.SonarUpdatedUtc.GetValueOrDefault() && time > row.NestUpdatedUtc.GetValueOrDefault() &&
                time > row.LatestKillUtc.GetValueOrDefault() && time > row.RestoredUtc.GetValueOrDefault();
        }).ToArray();
        if (pending.Length == 0) return 0;
        return Change(source == HuntRecordSource.Nest ? "雀巢核对 A 怪击杀" : "Sonar 核对 A 怪击杀",
            pending.Select(pair => pair.Key.WorldID), () =>
            {
                foreach (var (row, time) in pending)
                {
                    row.Dead = true;
                    row.DismissedSonarKill = false;
                    if (source == HuntRecordSource.Nest) row.NestKilledUtc = row.NestUpdatedUtc = time;
                    else row.SonarKilledUtc = row.SonarUpdatedUtc = time;
                }
            }) ? pending.Length : -1;
    }

    internal int ApplySKillReconciliation(IReadOnlyDictionary<HuntTrainMob, (DateTime KilledUtc, HuntRecordSource Source)> kills)
    {
        ActionError = null;
        if (kills.Count == 0) return 0;
        var pending = kills.Where(pair =>
        {
            var (row, info) = pair;
            var time = info.KilledUtc;
            var aliveAnchor = row.LastSeenUTC;
            if (row.LastObservedUtc is { } obs && obs > aliveAnchor) aliveAnchor = obs;
            if (row.SonarUpdatedUtc is { } su && su > aliveAnchor) aliveAnchor = su;
            if (row.NestUpdatedUtc is { } nu && nu > aliveAnchor) aliveAnchor = nu;
            return ContainsMob(row) && !row.Dead && aliveAnchor != default &&
                time >= aliveAnchor - TimeSpan.FromSeconds(10);
        }).ToArray();
        if (pending.Length == 0) return 0;
        return Change("核对 S 怪击杀", pending.Select(pair => pair.Key.WorldID), () =>
        {
            foreach (var (row, info) in pending)
            {
                row.Dead = true;
                row.DismissedSonarKill = false;
                if (info.Source == HuntRecordSource.Nest) row.NestKilledUtc = info.KilledUtc;
                else row.SonarKilledUtc = info.KilledUtc;
            }
        }) ? pending.Length : -1;
    }

    public bool MarkSonarKilled(HuntTrainMob relay, DateTime receivedUtc, out string failure)
    {
        failure = "";
        if (relay.WorldID == 0 || relay.TerritoryID == 0 || relay.MapID == 0 || !_acceptRecord(relay))
        { failure = "击杀信息的服务器或目标无效"; return false; }
        var candidates = GetTrainRecords(relay.WorldID).Where(m => m.MobID == relay.MobID &&
            m.TerritoryID == relay.TerritoryID && m.MapID == relay.MapID).ToList();
        if (relay.Instance == 0 && candidates.Any(m => m.Instance != 0))
        { failure = "击杀播报未明确分线，已保留各线记录"; return false; }
        var matches = candidates.Where(m => m.Instance == relay.Instance).ToList();
        if (matches.Count != 1) { failure = matches.Count == 0 ? "没有对应服务器／地图／分线的已录入记录" : "存在重复记录，无法唯一匹配"; return false; }
        var record = matches[0];
        if (record.LastObservedUtc > receivedUtc || record.SonarKilledUtc >= receivedUtc)
        { failure = "击杀信息早于已有确认时间"; return false; }
        record.Dead = true;
        record.SonarKilledUtc = receivedUtc;
        record.DismissedSonarKill = false;
        // Preserve location, source and observed time. This is not a new encounter.
        SaveHuntTrainRecord();
        return true;
    }

    private void InsertRecordedMob(TrainList<HuntTrainMob> train, HuntTrainMob mob)
    {
        var previousCount = train.Count;
        var index = _defaultARankMapOrder ? ARankMapOrder.InsertionIndex(train, mob) : previousCount;
        train.Insert(index, mob);
        if (_defaultARankMapOrder && (ManualOrderWorlds == null || !ManualOrderWorlds.Contains(mob.WorldID)))
        {
            var crystalsOf = RouteCrystalPoints ?? (_ => Array.Empty<System.Numerics.Vector2>());
            var list = train.ToList();
            if (ARankMapOrder.OptimizeZoneRoutes(list, crystalsOf, mob.TerritoryID, mob.Instance))
            {
                train.ReplaceWith(list);
                index = train.IndexOf(mob);
            }
        }
        RecordInserted?.Invoke(mob.WorldID, index, previousCount);
    }

    private void MarkManualWorldOrder(uint worldId)
    {
        if (!_defaultARankMapOrder || ManualOrderWorlds == null || worldId == 0) return;
        if (ManualOrderWorlds.Add(worldId)) ManualOrderChanged?.Invoke();
    }

    private void ClearManualWorldOrderIfEmpty(uint worldId)
    {
        if (!_defaultARankMapOrder || ManualOrderWorlds == null || worldId == 0) return;
        if (GetTrainRecords(worldId).Count == 0 && ManualOrderWorlds.Remove(worldId))
            ManualOrderChanged?.Invoke();
    }

    public bool UpdateLastSeen(IBattleNpc mob, uint instance, float? zoneMapCoordSize = null)
    {
        if (!CanRecord) return false;
        var world = GetCurrentWorld();
        var existing = GetOrCreateTrain(world.WorldID).FirstOrDefault(m => m.IsSameAs(mob.NameId, instance, world.WorldID));
        if (existing == null || !AllowsRecording(world.WorldID, mob.NameId, existing.TerritoryID)) return false;
        UpdateSeenRecord(existing, mob, zoneMapCoordSize);
        return true;
    }

    private void UpdateSeenRecord(HuntTrainMob existing, IBattleNpc mob, float? zoneMapCoordSize)
    {
        if (existing.Dead && existing.HasConfirmedKill && DateTime.UtcNow - existing.LatestKillUtc!.Value < TimeSpan.FromMinutes(30))
            return;
        var wasPreRecorded = existing.IsEffectivelyPreRecordedPoint;
        existing.LastSeenUTC = DateTime.UtcNow;
        existing.Source = HuntRecordSource.Scan;
        existing.IsPreRecordedPoint = false;
        existing.PointTriggerPercent = null;
        existing.LastObservedUtc = existing.LastSeenUTC;
        existing.RecordedAtUtc ??= existing.LastSeenUTC;
        existing.WorldPosition = mob.Position;
        if (zoneMapCoordSize.HasValue)
            existing.Position = MapHelpers.ConvertToMapCoordinate(mob.Position, zoneMapCoordSize.Value);
        if (wasPreRecorded) RecordsRevision++;
        // Scans run every frame; persist updates periodically instead of writing every frame.
        if (wasPreRecorded || DateTime.UtcNow - _lastSaveUtc >= TimeSpan.FromSeconds(30)) SaveHuntTrainRecord();
    }

    public void OpenMap(HuntTrainMob mob, bool openMap)
    {
        if (openMap) OpenMap((MapLinkPayload)mob.MapLink.Payloads[0]);
    }

    public void OpenMap(AetheryteData aeth, HuntTrainMob mob) =>
        OpenMap(new MapLinkPayload(mob.TerritoryID, mob.MapID, aeth.Position.X, aeth.Position.Y));

    public void OpenMap(MapLinkPayload mapLink) => _gameGui.OpenMapWithMapLink(mapLink);

    public void Import(string importCode) =>
        Import(ExportImport.Import(importCode, new List<HuntTrainMob>()));

    public List<HuntTrainMob> GetAllTrainRecords(IEnumerable<uint>? worldOrder = null)
    {
        var orderedWorlds = (worldOrder ?? Enumerable.Empty<uint>())
            .Concat(_trainsByWorld.Keys.OrderBy(id => CnWorldCatalog.GetBearWorldRank(id)).ThenBy(id => id)).Distinct();
        var records = orderedWorlds.Where(_trainsByWorld.ContainsKey)
            .SelectMany(id => _trainsByWorld[id]).ToList();
        // Until the first manual S reorder, use the existing server tab order.
        // New, unranked rows follow the saved route in stable tab/list order.
        if (!_defaultARankMapOrder && records.Exists(row => row.STrainOrder.HasValue))
            return records.OrderBy(row => row.STrainOrder ?? int.MaxValue).ToList();
        return records;
    }

    public string ExportSelectedTrain() => ExportImport.Export(HuntTrain.ToList());

    public string ExportAllTrains(IEnumerable<uint>? worldOrder = null) =>
        ExportImport.Export(GetAllTrainRecords(worldOrder));

    // Clipboard codes without WorldID require a choice. IPC v1 can supply its own destination.
    public void Import(IList<HuntTrainMob> trainMobs, uint? legacyWorldId = null)
    {
        var snapshot = trainMobs.ToList();
        var destination = new HuntTrainWorld(0, string.Empty, string.Empty, 0);
        if (legacyWorldId is > 0)
        {
            GetOrCreateTrain(legacyWorldId.Value);
            destination = WorldWithCount(legacyWorldId.Value);
        }
        ClearImportPreview();
        foreach (var mob in snapshot)
        {
            if (mob == null || !_acceptRecord(mob)) continue;
            var world = mob.HasWorldMetadata
                ? new HuntTrainWorld(mob.WorldID, mob.WorldName, mob.DataCenterName, 0)
                : destination;
            if (!mob.HasWorldMetadata && destination.WorldID == 0)
                _untaggedImportRows.Add(_importedTrain.Count);
            else
                RememberWorld(world);
            var imported = mob.WithWorld(world);
            imported.Source = HuntRecordSource.Import;
            imported.ImportedAtUtc = DateTime.UtcNow;
            imported.RecordedAtUtc ??= imported.ImportedAtUtc;
            _importedTrain.Add(imported);
        }
        if (MapHelpers.DataManager != null) MapHelpers.LocaliseMobNames(_importedTrain);
    }

    public bool ImportTrainAll()
    {
        if (ImportedTrain.Count == 0 || NeedsImportWorld) return false;
        return Change("覆盖导入", ImportedTrain.Select(m => m.WorldID), () =>
        {
            foreach (var group in ImportedTrain.GroupBy(m => m.WorldID))
                GetOrCreateTrain(group.Key).ReplaceWith(OrderedImport(group.Select(m => ImportCopy(m, WorldWithCount(group.Key))).ToList()));
        });
    }

    public bool ImportTrainNew(bool updateOldTime)
    {
        if (ImportedTrain.Count == 0 || NeedsImportWorld) return false;
        return Change("合并导入", ImportedTrain.Select(m => m.WorldID), () =>
        {
            foreach (var mob in ImportedTrain)
            {
                var train = GetOrCreateTrain(mob.WorldID);
                var existing = train.FirstOrDefault(m => IsSameSpawn(m, mob.MobID, mob.TerritoryID, mob.Instance, mob.WorldID));
                if (existing == null) train.Add(ImportCopy(mob, WorldWithCount(mob.WorldID)));
                else if (updateOldTime && mob.LastSeenUTC > existing.LastSeenUTC)
                {
                    existing.LastSeenUTC = mob.LastSeenUTC;
                    existing.Position = mob.Position;
                    existing.WorldPosition = mob.WorldPosition;
                    existing.Source = HuntRecordSource.Import;
                    existing.ClearReportTimes();
                    existing.ImportedAtUtc = DateTime.UtcNow;
                    existing.LastObservedUtc = mob.LastObservedUtc;
                    existing.SonarReceivedUtc = mob.SonarReceivedUtc;
                }
            }
            var affected = ImportedTrain.Select(m => (m.WorldID, m.TerritoryID, m.MapID, m.Instance)).ToHashSet();
            foreach (var world in ImportedTrain.Select(m => m.WorldID).Distinct())
            {
                var train = GetOrCreateTrain(world);
                train.ReplaceWith(OrderedImport(train, affected));
            }
        });
    }

    private IReadOnlyList<HuntTrainMob> OrderedImport(IReadOnlyList<HuntTrainMob> records,
        ISet<(uint World, uint Territory, uint Map, uint Instance)>? affected = null) =>
        ImportOrderEligible == null ? records : HuntImportOrder.Optimize(records, ImportOrderEligible,
            ImportEntryPoints ?? (_ => Array.Empty<System.Numerics.Vector2>()), affected);

    public int TrainRemoveDead()
    {
        ActionError = null;
        var affectedWorlds = _trainsByWorld.Where(pair => pair.Value.Any(m => m.Dead))
            .Select(pair => pair.Key).ToArray();
        if (affectedWorlds.Length == 0) return 0;

        var removed = 0;
        var saved = Change("清理死亡", affectedWorlds, () =>
        {
            foreach (var world in affectedWorlds)
                removed += _trainsByWorld[world].RemoveAll(m => m.Dead);
        });
        return saved ? removed : 0;
    }

    private static HuntTrainMob ImportCopy(HuntTrainMob mob, HuntTrainWorld world)
    {
        var copy = mob.WithWorld(world);
        copy.Source = HuntRecordSource.Import;
        copy.ClearReportTimes();
        copy.ImportedAtUtc = DateTime.UtcNow;
        copy.RecordedAtUtc ??= copy.ImportedAtUtc;
        return copy;
    }
    public void RemoveRecords(IEnumerable<HuntTrainMob> records, bool pauseRecording = false)
    {
        var selected = records.Where(HuntTrain.Contains).ToHashSet();
        if (selected.Count == 0) return;
        if (!Change(pauseRecording ? "清空标签" : "删除记录", new[] { SelectedWorldId }, () => HuntTrain.RemoveAll(selected.Contains))) return;
        ClearManualWorldOrderIfEmpty(SelectedWorldId);
        if (pauseRecording && SelectedWorldId == CurrentWorldId)
        {
            WorldDeleted?.Invoke(SelectedWorldId);
            RecordTrain = false;
        }
    }

    // One frozen confirmation, one backup and one save across all affected worlds.
    // Only remove the exact rows shown by the confirmation, retaining later scans/imports.
    public int RemoveRecordsAcrossWorlds(IEnumerable<HuntTrainMob> records)
    {
        ActionError = null;
        var requested = records.ToHashSet();
        var selected = GetAllTrainRecords().Where(requested.Contains).ToHashSet();
        if (selected.Count == 0) return 0;
        var worlds = selected.Select(m => m.WorldID).Distinct().ToArray();
        if (!Change("清除全部", worlds, () =>
        {
            foreach (var world in worlds) GetOrCreateTrain(world).RemoveAll(selected.Contains);
        })) return 0;
        RecordTrain = false;
        foreach (var world in worlds)
        {
            ClearManualWorldOrderIfEmpty(world);
            WorldDeleted?.Invoke(world);
        }
        return selected.Count;
    }

    internal void ReconcileRecordedSKills()
    {
        var pending = GetAllTrainRecords().Where(m => !m.Dead && m.HasConfirmedKill &&
            m.Source is HuntRecordSource.Scan or HuntRecordSource.Sonar or HuntRecordSource.Nest).ToList();
        if (pending.Count == 0) return;
        if (Change("核对 S 怪击杀", pending.Select(m => m.WorldID), () => pending.ForEach(m => m.Dead = true)))
            foreach (var mob in pending) ManualDeadStateChanged?.Invoke(mob);
    }

    private static void RestoreLiving(HuntTrainMob mob)
    {
        mob.Dead = false;
        mob.RestoredUtc = DateTime.UtcNow;
        if (mob.LatestKillUtc.HasValue) mob.DismissedSonarKill = true;
    }

    public int RestoreRecords(IEnumerable<HuntTrainMob> records, bool allWorlds = false)
    {
        ActionError = null;
        var restored = records.Where(m => m.Dead && (allWorlds || m.WorldID == SelectedWorldId) &&
            _trainsByWorld.TryGetValue(m.WorldID, out var train) && train.Contains(m)).Distinct().ToList();
        if (restored.Count == 0) return 0;
        if (!Change("恢复存活", restored.Select(m => m.WorldID), () => restored.ForEach(RestoreLiving))) return 0;
        foreach (var mob in restored) ManualDeadStateChanged?.Invoke(mob);
        return restored.Count;
    }
    public bool ContainsMob(HuntTrainMob mob) =>
        _trainsByWorld.TryGetValue(mob.WorldID, out var train) &&
        train.Any(existing => IsSameSpawn(existing, mob.MobID, mob.TerritoryID, mob.Instance, mob.WorldID));
    public void TrainRemove(HuntTrainMob mob)
    {
        if (mob != null && _trainsByWorld.TryGetValue(mob.WorldID, out var train) && train.Contains(mob))
            Change("删除记录", new[] { mob.WorldID }, () => train.Remove(mob));
    }

    public void TrainUnkillAll()
    {
        RestoreRecords(HuntTrain);
    }

    public bool DeleteWorld(uint worldId)
    {
        if (!_trainsByWorld.TryGetValue(worldId, out var train) || train.Count == 0) return false;
        if (!Change("删除服务器", new[] { worldId }, train.Clear)) return false;
        ClearManualWorldOrderIfEmpty(worldId);
        WorldDeleted?.Invoke(worldId);
        // Explicitly deleting a server must not recreate its tab on the next scan.
        // Starting recording again will rediscover any live nearby A rank.
        if (worldId == CurrentWorldId) RecordTrain = false;
        return true;
    }

    public void TrainDelete() => DeleteWorld(SelectedWorldId);
    public void TrainMarkAsDead(int index) => SetDead(index, true);

    public void SetDead(int index, bool dead)
    {
        ActionError = null;
        var train = HuntTrain;
        if (index >= 0 && index < train.Count) SetDead(train[index], dead);
    }

    public void SetDead(HuntTrainMob mob, bool dead)
    {
        ActionError = null;
        if (mob.Dead == dead || !_trainsByWorld.TryGetValue(mob.WorldID, out var train) || !train.Contains(mob)) return;
        if (Change(dead ? "标记死亡" : "恢复存活", new[] { mob.WorldID }, () => { if (dead) mob.Dead = true; else RestoreLiving(mob); }))
            ManualDeadStateChanged?.Invoke(mob);
    }

    internal bool SaveTrigger(HuntTrainMob mob, string name, uint homeId, string homeName) =>
        SaveTrigger(mob, string.IsNullOrWhiteSpace(name) && homeId == 0 ? [] : [new HuntTrigger(name, homeId, homeName)]);

    internal bool SaveTrigger(HuntTrainMob mob, IReadOnlyList<HuntTrigger> people)
    {
        if (_defaultARankMapOrder || !GetTrainRecords(mob.WorldID).Contains(mob)) return false;
        var validated = new List<HuntTrigger>(people.Count);
        foreach (var person in people)
        {
            if (!HuntTrigger.IsValidName(person.Name) || !HuntMacroWorldName.IsValid(person.WorldId, person.WorldName)) return false;
            var name = person.Name.Trim();
            if (validated.Any(p => p.WorldId == person.WorldId && name.Equals(p.Name, StringComparison.OrdinalIgnoreCase))) return false;
            validated.Add(person with { Name = name });
        }
        if (mob.MatchesTriggers(validated)) return true;
        return Change(validated.Count == 0 ? "清除触发人" : "填写触发人", [mob.WorldID], () =>
        {
            mob.SetTriggers(validated);
            RecordsRevision++;
        });
    }

    // Reorder positions, not world membership. Filtered-out versions keep their exact slots.
    internal bool ReorderSAll(IEnumerable<uint> worldOrder, IReadOnlyList<HuntTrainMob> visible,
        IReadOnlyList<HuntTrainMob> reordered)
    {
        if (_defaultARankMapOrder || visible.Count < 2 || visible.Count != reordered.Count || visible.SequenceEqual(reordered)) return false;
        var selected = visible.ToHashSet();
        if (selected.Count != visible.Count || !selected.SetEquals(reordered)) return false;
        var route = GetAllTrainRecords(worldOrder);
        if (!route.Where(selected.Contains).SequenceEqual(visible)) return false;
        int cursor = 0;
        for (var i = 0; i < route.Count; i++)
            if (selected.Contains(route[i])) route[i] = reordered[cursor++];

        var groups = route.GroupBy(m => m.WorldID).ToArray();
        return Change("调整 S 车总车序", groups.Select(g => g.Key), () =>
        {
            for (var i = 0; i < route.Count; i++) route[i].STrainOrder = i;
            foreach (var group in groups) _trainsByWorld[group.Key].ReplaceWith(group);
        });
    }

    private static void SwapSlots(TrainList<HuntTrainMob> train, int first, int second)
    {
        (train[first].STrainOrder, train[second].STrainOrder) = (train[second].STrainOrder, train[first].STrainOrder);
        train.Swap(first, second);
    }

    public void SwapTrainMobs(int first, int second)
    {
        var train = HuntTrain;
        if (first < 0 || second < 0 || first >= train.Count || second >= train.Count || first == second) return;
        var ok = Change("调整车序", new[] { SelectedWorldId }, () => SwapSlots(train, first, second));
        if (ok) MarkManualWorldOrder(SelectedWorldId);
    }

    public void SwapTrainMobs(HuntTrainMob first, HuntTrainMob second)
    {
        if (first == second || first.WorldID != second.WorldID || !_trainsByWorld.TryGetValue(first.WorldID, out var train)) return;
        var from = train.IndexOf(first);
        var to = train.IndexOf(second);
        if (from >= 0 && to >= 0 && Change("调整车序", new[] { first.WorldID }, () => SwapSlots(train, from, to)))
            MarkManualWorldOrder(first.WorldID);
    }

    public bool ReorderTrainMobs(IReadOnlyList<HuntTrainMob> visible, IReadOnlyList<HuntTrainMob> reordered, bool allWorlds = false)
    {
        if (allWorlds)
        {
            if (visible.Count != reordered.Count) return false;
            uint? changedWorld = null;
            for (var i = 0; i < visible.Count; i++)
            {
                if (visible[i].WorldID != reordered[i].WorldID) return false;
                if (visible[i] == reordered[i]) continue;
                if (changedWorld.HasValue && changedWorld != visible[i].WorldID) return false;
                changedWorld = visible[i].WorldID;
            }
            if (changedWorld == null) return false;
            return ReorderWorld(changedWorld.Value, visible.Where(m => m.WorldID == changedWorld).ToList(),
                reordered.Where(m => m.WorldID == changedWorld).ToList());
        }
        return ReorderWorld(SelectedWorldId, visible, reordered);
    }

    private bool ReorderWorld(uint world, IReadOnlyList<HuntTrainMob> visible, IReadOnlyList<HuntTrainMob> reordered)
    {
        if (visible.Count < 2 || visible.Count != reordered.Count || visible.Distinct().Count() != visible.Count ||
            reordered.Distinct().Count() != visible.Count || reordered.Any(m => !visible.Contains(m)) ||
            visible.Any(m => m.WorldID != world) || !_trainsByWorld.TryGetValue(world, out var train)) return false;
        var slots = visible.Select(m => train.IndexOf(m)).ToArray();
        if (slots.Any(i => i < 0) || !slots.SequenceEqual(slots.OrderBy(i => i)) || visible.SequenceEqual(reordered)) return false;
        var replacement = train.ToList();
        for (var i = 0; i < slots.Length; i++) replacement[slots[i]] = reordered[i];
        // Replace only the visible slots, retaining every hidden version's position.
        var ok = Change("拖拽调整车序", new[] { world }, () =>
        {
            var ranks = visible.Select(row => row.STrainOrder).ToArray();
            for (var i = 0; i < slots.Length; i++) reordered[i].STrainOrder = ranks[i];
            train.ReplaceWith(replacement);
        });
        if (ok) MarkManualWorldOrder(world);
        return ok;
    }

    private static List<HuntTrainMob> Clone(IEnumerable<HuntTrainMob> records) =>
        records.Select(mob => mob.Clone()).ToList();

    private void ReplaceWorlds(uint[] worlds, IEnumerable<HuntTrainMob> records)
    {
        var rows = records.ToList();
        foreach (var mob in rows) RememberWorld(new(mob.WorldID, mob.WorldName, mob.DataCenterName, 0));
        foreach (var world in worlds) GetOrCreateTrain(world).ReplaceWith(rows.Where(m => m.WorldID == world));
    }

    private bool Change(string operation, IEnumerable<uint> worldIds, Action change)
    {
        ActionError = null;
        if (!_canSave) { ActionError = "记录文件异常，未执行操作；请先保留原文件并排查"; return false; }
        var worlds = worldIds.Distinct().ToArray();
        var before = Clone(GetAllTrainRecords(WorldTabOrder?.Invoke()).Where(m => worlds.Contains(m.WorldID)));
        if (!Snapshots.Capture(operation, worlds, before)) { ActionError = Snapshots.Error; return false; }
        _suppressSave = true;
        try
        {
            change();
            if (SaveHuntTrainRecord()) return true;
            ReplaceWorlds(worlds, before);
            ActionError = "保存失败，已撤销本次修改：" + PersistenceError;
            return false;
        }
        catch (Exception ex)
        {
            ReplaceWorlds(worlds, before);
            ActionError = "操作失败，已保留原记录：" + ex.Message;
            return false;
        }
        finally { _suppressSave = false; }
    }

    public bool RestoreSnapshot(string id)
    {
        if (!Snapshots.Read(id, out var snapshot)) { ActionError = Snapshots.Error; return false; }
        if (snapshot!.Records.Any(m => !_acceptRecord(m))) { ActionError = "备份包含不属于本模块的记录，未执行恢复"; return false; }
        if (!Change("恢复备份前", snapshot.Worlds, () => ReplaceWorlds(snapshot.Worlds, snapshot.Records))) return false;
        if (snapshot.Worlds.Contains(CurrentWorldId)) { RecordTrain = false; WorldDeleted?.Invoke(CurrentWorldId); }
        foreach (var world in snapshot.Worlds)
            foreach (var mob in GetTrainRecords(world)) ManualDeadStateChanged?.Invoke(mob);
        return true;
    }

    public void LoadHuntTrainRecord()
    {
        if (!File.Exists(_huntTrainFilePath)) return;
        List<HuntTrainMob>? records;
        try
        {
            records = JsonConvert.DeserializeObject<List<HuntTrainMob>>(File.ReadAllText(_huntTrainFilePath));
            if (records == null) throw new JsonSerializationException("HuntTrain.json does not contain a train list.");
        }
        catch (Exception ex)
        {
            _canSave = false;
            PersistenceError = $"无法读取狩猎记录，已保留原文件：{ex.Message}";
            PluginLog.Error(PersistenceError);
            return;
        }
        _canSave = true;
        PersistenceError = null;
        _suppressSave = true;
        try
        {
            foreach (var train in _trainsByWorld.Values) train.TrainChanged -= OnTrainChanged;
            _trainsByWorld.Clear();
            RecordsRevision++;
            _worlds.Clear();
            foreach (var mob in records)
            {
                if (mob == null || !_acceptRecord(mob)) continue;
                // Before 1.0.0.75 only untouched live snapshots have an unambiguous platform time.
                if (mob.LastObservedUtc == null && mob.LastSeenUTC != default && mob.RecordedAtUtc.HasValue)
                {
                    if (mob.Source == HuntRecordSource.Nest && mob.SonarReceivedUtc == null)
                        mob.NestUpdatedUtc ??= mob.LastSeenUTC;
                    if (mob.Source == HuntRecordSource.Sonar && mob.WorldPosition.HasValue &&
                        mob.RecordedAtUtc == mob.SonarReceivedUtc && mob.LastSeenUTC < mob.SonarReceivedUtc)
                        mob.SonarUpdatedUtc ??= mob.LastSeenUTC;
                }
                // Old local files deliberately stay world 0 instead of inheriting a login world.
                RememberWorld(new HuntTrainWorld(mob.WorldID, mob.WorldName, mob.DataCenterName, 0));
                GetOrCreateTrain(mob.WorldID).Add(mob);
            }
        }
        finally { _suppressSave = false; }
    }

    public bool SaveHuntTrainRecord()
    {
        if (!_canSave) return false;
        lock (_saveLock)
        {
            var tempPath = _huntTrainFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var total = 0;
                foreach (var list in _trainsByWorld.Values) total += list.Count;
                var allRecords = new List<HuntTrainMob>(total);
                var keys = _trainsByWorld.Keys.ToArray();
                Array.Sort(keys);
                foreach (var key in keys) allRecords.AddRange(_trainsByWorld[key]);

                var directory = Path.GetDirectoryName(Path.GetFullPath(_huntTrainFilePath));
                if (directory != null) Directory.CreateDirectory(directory);
                using (var writer = new StreamWriter(tempPath, false, new System.Text.UTF8Encoding(false)))
                using (var jsonWriter = new JsonTextWriter(writer) { Formatting = Formatting.Indented })
                {
                    JsonSerializer.CreateDefault().Serialize(jsonWriter, allRecords);
                }
                if (File.Exists(_huntTrainFilePath)) File.Replace(tempPath, _huntTrainFilePath, null);
                else File.Move(tempPath, _huntTrainFilePath);
                _lastSaveUtc = DateTime.UtcNow;
                PersistenceError = null;
                return true;
            }
            catch (Exception ex)
            {
                PersistenceError = $"无法保存狩猎记录：{ex.Message}";
                PluginLog.Error(PersistenceError);
                return false;
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch (Exception) { }
            }
        }
    }
}
