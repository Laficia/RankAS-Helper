using System;
using System.Collections.Generic;
using System.Linq;
using HuntHelper.Gui.Native;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;

namespace HuntHelper.Gui;

public partial class HuntTrainUI
{
    internal Managers.CrystalConductor? Conductor { get; set; }

    internal bool CheckAndConsumeIpcImportForWebUi()
    {
        if (!_showTrainUIDuringIPCImport || !_trainManager.ImportFromIPC) return false;
        _trainManager.ImportFromIPC = false;
        _huntTrainWindowVisible = true;
        return true;
    }

    internal object WebUiSnapshot()
    {
        var snap = NativeSnapshot(forceVisible: true);
        var settings = BuildWebSettingsSnapshot();
        var backups = _trainManager.Snapshots.List()
            .Select(s => new
            {
                id = s.Id,
                createdUtc = s.CreatedUtc.ToLocalTime().ToString("MM-dd HH:mm:ss"),
                operation = s.Operation,
                worldCount = s.Worlds.Length,
                recordCount = s.Records.Count,
                worlds = s.Worlds,
            })
            .ToArray();

        return new
        {
            visible = _huntTrainWindowVisible,
            rank = snap.Rank,
            world = snap.World,
            currentWorld = snap.CurrentWorld,
            nearbyPlayers = snap.NearbyPlayersText,
            recording = snap.Recording,
            patrol = snap.Patrol,
            moving = snap.Moving,
            verifying = snap.Verifying,
            status = snap.Status,
            recordingSummary = snap.RecordingSummary,
            queueEstimate = snap.QueueEstimateText,
            allWorlds = snap.AllWorlds,
            allFilterLabel = snap.AllFilterLabel,
            sAllFilters = snap.SAllFilters?.Select(t => new { id = t.Id, text = t.Text, selected = t.Selected }).ToArray(),
            worlds = snap.Worlds.Select(t => new { id = t.Id, text = t.Text, selected = t.Selected }).ToArray(),
            versions = snap.Versions.Select(t => new { id = t.Id, text = t.Text, selected = t.Selected }).ToArray(),
            rows = snap.Rows.Select(r => new
            {
                key = r.Key,
                territory = r.Territory,
                instance = r.Instance,
                map = r.Map,
                name = r.Name,
                missing = r.Missing,
                dead = r.Dead,
                selected = r.Selected,
                canTeleport = r.CanTeleport,
                canMove = r.CanMove,
                moveReason = r.MoveReason,
                tooltip = r.Tooltip,
                teleportTooltip = r.TeleportTooltip,
                worldId = r.WorldId,
                worldName = r.WorldName,
                isLeaderCurrent = r.IsLeaderCurrent,
                trigger = r.Trigger,
                travelTarget = r.TravelTarget,
                originIcon = r.OriginIcon.ToString().ToLowerInvariant(),
                updateIcon = r.UpdateIcon.ToString().ToLowerInvariant(),
                useRiftMacro = r.UseRiftMacro,
            }).ToArray(),
            clear = snap.Clear == null ? null : new
            {
                token = snap.Clear.Token,
                rank = snap.Clear.Rank,
                scope = snap.Clear.Scope,
                count = snap.Clear.Count,
                worldCount = snap.Clear.WorldCount,
                allWorlds = snap.Clear.AllWorlds,
            },
            leader = snap.Leader == null ? null : new
            {
                enabled = snap.Leader.Enabled,
                currentKey = snap.Leader.CurrentKey,
                current = snap.Leader.Current,
                next = snap.Leader.Next,
                clock = snap.Leader.Clock,
                countdown = snap.Leader.Countdown,
                progress = snap.Leader.Progress,
                canUndo = snap.Leader.CanUndo,
                feedback = snap.Leader.Feedback,
                canReport = snap.Leader.CanReport,
                canNext = snap.Leader.CanNext,
                currentTrigger = snap.Leader.CurrentTrigger,
                nextTrigger = snap.Leader.NextTrigger,
                routePreview = snap.Leader.RoutePreview,
                startsCountdown = snap.Leader.StartsCountdown,
                canThank = snap.Leader.CanThank,
                reportPreview = snap.Leader.ReportPreview,
                nextPreview = snap.Leader.NextPreview,
                thanksPreview = snap.Leader.ThanksPreview,
                currentCallPreview = snap.Leader.CurrentCallPreview,
                currentStation = snap.Leader.CurrentStation,
                totalStations = snap.Leader.TotalStations,
                completedStations = snap.Leader.CompletedStations,
                currentCoordsPreview = snap.Leader.CurrentCoordsPreview,
            },
            exportCode = CreateExportCodeSafe(),
            importCount = _importedTrain.Count,
            importPreview = _importedTrain.Take(40).Select(m => new
            {
                worldName = m.WorldName,
                mapName = MapHelpers.GetMapName(m.TerritoryID),
                name = m.Name,
                dead = m.Dead,
                instance = m.Instance,
            }).ToArray(),
            backups,
            settings,
            crystalConductor = !_isS && Conductor != null ? BuildCrystalConductorPayload(Conductor.GetSnapshot()) : null,
        };
    }

    private static object BuildCrystalConductorPayload(Managers.CrystalConductorSnapshot c) => new
    {
        active = c.Active,
        paused = c.Paused,
        phase = c.Phase,
        phaseLabel = c.PhaseLabel,
        status = c.Status,
        worldId = c.WorldId,
        worldName = c.WorldName,
        currentName = c.CurrentName,
        currentMap = c.CurrentMap,
        currentTerritory = c.CurrentTerritory,
        currentMobId = c.CurrentMobId,
        currentHpPercent = c.CurrentHpPercent,
        currentSeen = c.CurrentSeen,
        nextAnnounced = c.NextAnnounced,
        shoutSent = c.ShoutSent,
        nextName = c.NextName,
        nextMap = c.NextMap,
        remainingCount = c.RemainingCount,
        totalCount = c.TotalCount,
    };

    private string CreateExportCodeSafe()
    {
        try
        {
            return _mobList.Count > 0 ? (CreateExportCode(TrainExportScope.Version, false) ?? string.Empty) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private object BuildWebSettingsSnapshot()
    {
        return new
        {
            showMissingRoster = _settings.HuntTrainShowMissingRoster,
            showInChat = _showInChat,
            convertCoords = _config.ConvertTextMapCoordinates,
            separateNames = _config.PointMacros.SeparateFilteredHuntNames,
            captureSonar = _settings.HuntTrainCaptureSonar,
            captureNest = _settings.HuntTrainCaptureNest,
            syncKills = _isS ? _config.SonarSyncSKills : _config.SonarSyncAKills,
            deathMonitor = _isS ? _config.HuntSDeathMonitoring : _config.HuntDeathMonitoring,
            openMap = _openMap,
            teleportCmd = _teleportMeOnCommand,
            ipcOpen = !_isS && _showTrainUIDuringIPCImport,
            useNativeWindows = _config.UseNativeHuntWindows,
        };
    }

    internal object WebUiDispatch(string action, uint world, string key, string target, bool value, uint? versionTab)
    {
        if (Enum.TryParse<NativeTrainAction>(action, ignoreCase: true, out var nativeAction))
        {
            NativeDispatch(new NativeTrainRequest(nativeAction, world, key, target, value, versionTab));
            return new { ok = true };
        }
        return new { ok = false, error = $"Unknown train action: {action}" };
    }

    internal object WebUiDispatchSettings(string key, bool value)
    {
        NativeSettingsDispatch(new NativeFormRequest(key, value ? "True" : "False"));
        return new { ok = true };
    }

    internal object WebUiDispatchExtra(string action, string text, bool flag)
    {
        switch (action)
        {
            case "import-parse":
                _trainManager.Import(text ?? string.Empty);
                return new { ok = true, count = _importedTrain.Count, needsWorld = _trainManager.NeedsImportWorld };
            case "import-all":
            {
                var targetWorlds = _importedTrain.Select(m => m.WorldID).Where(id => id != 0).Distinct().ToList();
                _selectedIndex = 0;
                var okAll = _trainManager.ImportTrainAll();
                if (okAll)
                {
                    FocusAfterWebImport(targetWorlds);
                    _trainActionMessage = $"已覆盖导入（{targetWorlds.Count} 个服务器）";
                }
                else
                {
                    _trainActionMessage = _trainManager.NeedsImportWorld
                        ? "该分享码未包含服务器信息，请先选择导入目标服务器"
                        : (_trainManager.ActionError ?? "导入失败：无有效记录");
                }
                return new { ok = okAll, message = _trainActionMessage };
            }
            case "import-new":
            {
                var targetWorlds = _importedTrain.Select(m => m.WorldID).Where(id => id != 0).Distinct().ToList();
                _selectedIndex = 0;
                var okNew = _trainManager.ImportTrainNew(flag);
                if (okNew)
                {
                    FocusAfterWebImport(targetWorlds);
                    _trainActionMessage = $"已合并导入新记录（{targetWorlds.Count} 个服务器）";
                }
                else
                {
                    _trainActionMessage = _trainManager.NeedsImportWorld
                        ? "该分享码未包含服务器信息，请先选择导入目标服务器"
                        : (_trainManager.ActionError ?? "导入失败：无有效记录");
                }
                return new { ok = okNew, message = _trainActionMessage };
            }
            case "export-code":
                return new { ok = true, code = CreateExportCode(flag ? TrainExportScope.Version : TrainExportScope.AllServers, false) ?? string.Empty };
            case "backup-restore":
                var restored = _trainManager.RestoreSnapshot(text);
                if (restored) ClampSelection();
                return new { ok = restored, message = restored ? "已恢复备份快照" : (_trainManager.ActionError ?? "恢复失败") };
            case "sync-live":
                RequestLiveSync?.Invoke();
                return new { ok = true };
            case "queue-set-tail":
                if (int.TryParse(text, out var tail))
                {
                    var mob = SelectedMacroMob;
                    SetQueueTailPosition?.Invoke(Math.Max(0, tail), mob?.WorldID ?? 0, mob?.WorldName ?? "");
                    return new { ok = true };
                }
                return new { ok = false, error = "无效人数" };
            case "queue-clear-tail":
                ClearQueueTail?.Invoke();
                return new { ok = true };
            case "queue-reset-samples":
                ResetQueueSamples?.Invoke();
                return new { ok = true };
            case "next-mob":
                GetNextMobCommand();
                return new { ok = true };
            case "next-aetheryte":
                GetNextMobNearestAetheryte();
                return new { ok = true };
            case "conductor-start":
            {
                if (_isS || Conductor == null) return new { ok = false, message = "仅 A 车支持水晶带车" };
                var worldId = AllWorldsSelected ? _trainManager.CurrentWorldId : DisplayWorldId;
                var ordered = VisibleMobs.Where(m => m.WorldID == worldId).ToList();
                if (ordered.Count == 0) ordered = _trainManager.GetTrainRecords(worldId).ToList();
                var ok = Conductor.Start(worldId, ordered, out var msg);
                _trainActionMessage = msg;
                return new { ok, message = msg };
            }
            case "conductor-stop":
                Conductor?.Stop();
                _trainActionMessage = "已停止水晶带车";
                return new { ok = true };
            case "conductor-pause":
                Conductor?.TogglePause();
                return new { ok = true };
            case "conductor-skip":
                Conductor?.SkipCurrent();
                return new { ok = true };
            case "conductor-shout":
                Conductor?.ShoutCurrentNow();
                return new { ok = true };
            default:
                return new { ok = false, error = $"Unknown extra action: {action}" };
        }
    }

    private void FocusAfterWebImport(IReadOnlyList<uint> importedWorlds)
    {
        if (importedWorlds.Count == 1)
        {
            SelectDisplayedWorld(importedWorlds[0]);
            _versions.Select(importedWorlds[0], null);
        }
        else if (importedWorlds.Count > 1)
        {
            SelectAllWorlds();
            _versions.Select(uint.MaxValue, null);
        }
        ClampSelection();
    }
}
