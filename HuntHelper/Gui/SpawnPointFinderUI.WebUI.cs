using System;
using System.Collections.Generic;
using System.Linq;
using HuntHelper.Managers.MapData.Models;
using HuntHelper.Utilities;

namespace HuntHelper.Gui;

public unsafe partial class SpawnPointFinderUI
{
    private string _webFilter = string.Empty;

    internal object WebUiSnapshot()
    {
        _mapDataManager.SortSpawnlistByRecordingStatus();
        var q = _webFilter.Trim();
        var rows = _spawnPoints
            .Select(msp => new
            {
                mapId = msp.MapID,
                mapName = MapHelpers.GetMapName(msp.MapID),
                recording = msp.Recording,
                pointCount = msp.Positions?.Count ?? 0,
                takenCount = msp.Positions?.Count(p => p.Taken) ?? 0,
            })
            .Where(r => q.Length == 0 || r.mapName.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        return new
        {
            visible = WindowVisible,
            filter = _webFilter,
            recordAll = _recordAll,
            rows,
            importPreview = _importList.Select(msp => new
            {
                mapId = msp.MapID,
                mapName = MapHelpers.GetMapName(msp.MapID),
                pointCount = msp.Positions?.Count ?? 0,
            }).ToArray(),
        };
    }

    internal object WebUiDispatch(string action, uint mapId = 0, string text = "")
    {
        switch (action)
        {
            case "filter":
                _webFilter = text ?? "";
                return new { ok = true };
            case "toggle-map":
                var target = _spawnPoints.FirstOrDefault(m => m.MapID == mapId);
                if (target != null)
                {
                    if (target.Recording)
                    {
                        target.Recording = false;
                        _mapDataManager.ClearTakenSpawnPoints(target.MapID);
                    }
                    else target.Recording = true;
                    _mapDataManager.SaveSpawnPointData();
                }
                return new { ok = true };
            case "toggle-all":
                _recordAll = !_recordAll;
                if (_recordAll) _spawnPoints.ForEach(m => m.Recording = true);
                else _mapDataManager.ClearAllTakenSpawnPoints();
                SaveSettings();
                return new { ok = true };
            case "export-map":
                var one = _spawnPoints.FirstOrDefault(m => m.MapID == mapId);
                return new { ok = one != null, code = one == null ? "" : ExportImport.Export(new List<MapSpawnPoints> { one }) };
            case "export-all":
                var recordingList = _spawnPoints.Where(m => m.Recording).ToList();
                return new { ok = true, code = ExportImport.Export(recordingList) };
            case "import-parse":
                _mapDataManager.Import(text ?? "");
                return new { ok = true, count = _importList.Count };
            case "import-overwrite":
                _mapDataManager.ImportOverwrite();
                _mapDataManager.SaveSpawnPointData();
                return new { ok = true };
            case "import-new":
                _mapDataManager.ImportOnlyNew();
                _mapDataManager.SaveSpawnPointData();
                return new { ok = true };
            case "import-clear":
                _importList.Clear();
                return new { ok = true };
        }
        return new { ok = false };
    }
}
