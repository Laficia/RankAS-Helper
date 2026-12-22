using System;
using System.Collections.Generic;
using System.Linq;
using HuntHelper.Gui.Native;
using HuntHelper.Managers.Automation;

namespace HuntHelper.Gui;

public sealed partial class HuntFinderUI
{
    internal bool IsOpenForWebUi => _open;
    internal void SetOpenForWebUi(bool open) => _open = open;

    internal object WebUiSnapshot()
    {
        var active = _automation.Session.Active;
        var paused = active && _automation.Session.Paused;
        var dr = _options.RouteMode == PatrolRouteMode.DRCoverage;
        var patrol = _options.RouteMode == PatrolRouteMode.RecordedPatrol;
        var maps = SortedMaps(_automation.GetMaps(patrol ? PatrolRouteMode.Preset : _options.RouteMode));
        var modeId = _options.RouteMode switch
        {
            PatrolRouteMode.DRCoverage => "dr",
            PatrolRouteMode.RecordedPatrol => "patrol",
            _ => "preset",
        };

        RefreshWorlds();
        var selectedWorlds = _config.HuntFinderWorlds ??= new();
        var dcs = _worldCatalog.DataCenters;
        var currentDc = _worldPicker.DataCenter;
        var catalogWorlds = _worldCatalog.Worlds
            .Select(w => new
            {
                id = w.WorldID,
                name = w.WorldName,
                dc = _worldCatalog.CurrentGroup(w.WorldID),
                selected = selectedWorlds.Contains(w.WorldID),
                order = selectedWorlds.IndexOf(w.WorldID),
            })
            .ToArray();

        var versions = maps.Select(m => m.Expansion).Distinct().OrderDescending()
            .Select(v => new { id = v, label = $"{v + 2}.0" })
            .ToArray();

        var visibleMaps = maps.Where(MatchesExpansion)
            .Select(m => new
            {
                territoryId = m.TerritoryId,
                name = m.Name,
                expansion = m.Expansion,
                versionLabel = $"{m.Expansion + 2}.0",
                selected = _selectedMaps.Contains(m.TerritoryId),
            })
            .ToArray();

        var recording = _recording;
        object? recordingState = null;
        if (recording is not null)
        {
            recordingState = new
            {
                version = recording.Version,
                canStart = CanStartRecording(recording),
                status = RecordingStatus(recording),
                dataCenter = recording.Picker.DataCenter,
                selectedWorlds = recording.Worlds.ToArray(),
                worlds = _worldCatalog.Worlds.Select(w => new
                {
                    id = w.WorldID,
                    name = w.WorldName,
                    dc = _worldCatalog.CurrentGroup(w.WorldID),
                    selected = recording.Worlds.Contains(w.WorldID),
                }).ToArray(),
            };
        }

        var preview = _automation.Preview;
        return new
        {
            visible = _open,
            active,
            paused,
            quickPatrol = QuickPatrolActive,
            actionLabel = FinderActionLabel,
            status = FinderStatus(),
            mode = modeId,
            expansion = _expansion,
            multiWorld = _config.HuntFinderMultiWorld,
            travelProvider = TravelProvider.ToString(),
            travelHelp = TravelHelp,
            travelError = _automation.WorldTravelError,
            coverageError = _automation.CoverageDataError,
            worldCatalogError = Utilities.MapHelpers.WorldCatalogError,
            currentDc,
            dataCenters = dcs,
            selectedWorldIds = selectedWorlds.ToArray(),
            worlds = catalogWorlds,
            versions,
            maps = visibleMaps,
            selectedMapCount = _selectedMaps.Count,
            patrolSummary = patrol ? RecordedPatrolSummary() : string.Empty,
            options = new
            {
                useRecorded = _options.UseRecordedHunts,
                recheckMissing = _options.RecheckMissingOnce,
                deathMonitoring = _config.HuntDeathMonitoring,
                rankA = _options.RankA,
                rankB = _options.RankB,
                mount = _options.Mount,
                takeoff = _options.Takeoff,
                smartTeleport = _options.SmartTeleport,
                teleportSeconds = (int)_options.TeleportSeconds,
                adaptiveDetection = _options.AdaptiveDetection,
                radius = (int)_options.Radius,
                waitSeconds = Math.Max(1, _options.WaitMs / 1000),
            },
            recording = recordingState,
            preview = preview == null ? null : new
            {
                territoryId = preview.Territory,
                worldName = preview.WorldName,
                mapName = preview.MapName,
                status = preview.Status,
                pathStatus = preview.PathStatus,
                mapScale = preview.MapScale,
                foundA = preview.FoundA,
                points = preview.Points.Select(p => new
                {
                    x = Utilities.MapHelpers.ConvertToMapCoordinate(p.Position.X, preview.MapScale),
                    y = Utilities.MapHelpers.ConvertToMapCoordinate(p.Position.Z, preview.MapScale),
                    covered = p.Covered,
                    passed = p.Passed,
                }).ToArray(),
                player = new
                {
                    x = Utilities.MapHelpers.ConvertToMapCoordinate(preview.Player.X, preview.MapScale),
                    y = Utilities.MapHelpers.ConvertToMapCoordinate(preview.Player.Z, preview.MapScale),
                },
                monsters = preview.Monsters.Select(m => new
                {
                    x = Utilities.MapHelpers.ConvertToMapCoordinate(m.X, preview.MapScale),
                    y = Utilities.MapHelpers.ConvertToMapCoordinate(m.Z, preview.MapScale),
                }).ToArray(),
            },
            isDr = dr,
            isPatrol = patrol,
        };
    }

    internal object WebUiDispatch(string key, string value)
    {
        var prevOpen = _open;
        _open = true;
        try
        {
            NativeDispatch(new NativeFormRequest(key, value ?? string.Empty));
        }
        finally
        {
            if (key != "close" && key != "record-cancel" && key != "record-start")
                _open = prevOpen;
        }
        return new { ok = true };
    }
}
