using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HuntHelper.Managers;
using HuntHelper.Utilities;

namespace HuntHelper.Gui;

internal sealed partial class NarrowRiftUI
{
    internal void CloseForWebUi() => CloseWindow();

    internal void PollTasksForWebUi()
    {
        PollRiftTask();
        PollAfkTask();
        PollKirlirgerTask();
    }

    internal object WebUiSnapshot()
    {
        RefreshVisibleRiftStops();
        var curZone = currentTerritory();
        var curIsSSZone = SSMinionCatalog.TryGetZone(curZone, out _);
        if (_ssFollowCurrentZone)
            _ssSelectedTerritory = curIsSSZone ? curZone : 0u;
        var hasSSZone = SSMinionCatalog.TryGetZone(_ssSelectedTerritory, out var ssZone);

        var tab = _activeTab switch
        {
            PointCenterTab.Afk => "afk",
            PointCenterTab.Kirlirger => "kirlirger",
            PointCenterTab.SSMinion => "ss",
            _ => "rift",
        };

        object? riftData = _riftSnapshot == null ? null : new
        {
            fetchedAt = _riftSnapshot.FetchedAt.ToLocalTime().ToString("HH:mm"),
            fromCache = _riftSnapshot.FromCache,
            totalForced = _riftSnapshot.TotalForced,
            totalOpen = _riftSnapshot.TotalOpen,
            totalWorlds = _riftSnapshot.TotalWorlds,
            gridDimension = _riftSnapshot.GridDimension,
            warningNote = _riftSnapshot.WarningNote ?? "",
            sourceSummary = _riftSnapshot.SourceSummary ?? "",
            allPoints = _riftSnapshot.AllValidPoints.Select(p => new { id = p.Id, x = p.X, y = p.Y }).ToArray(),
            stops = _riftVisible.Select(s => new
            {
                key = s.RowKey,
                dc = s.DataCenter,
                worldName = s.WorldName,
                instance = s.Instance,
                stage = s.Stage.ToString().ToLowerInvariant(),
                percent = s.Percent,
                tag = s.Tag,
                detail = s.Detail,
                pointId = s.PointId,
                x = s.X,
                y = s.Y,
                greenCount = s.GreenCount,
                opensAt = s.OpensAt?.ToLocalTime().ToString("MM-dd HH:mm") ?? "",
                forcedAt = s.ForcedAt?.ToLocalTime().ToString("MM-dd HH:mm") ?? "",
            }).ToArray(),
            cooling = _riftSnapshot.CoolingWorlds.Take(24).Select(w => new
            {
                dc = w.DataCenter,
                worldName = w.WorldName,
                instance = w.Instance,
                percent = w.Percent,
                tag = w.Tag,
                opensAt = w.OpensAt?.ToLocalTime().ToString("MM-dd HH:mm") ?? "",
            }).ToArray(),
        };

        object? afkData = _afkSnapshot == null ? null : new
        {
            fetchedAt = _afkSnapshot.FetchedAt.ToLocalTime().ToString("HH:mm"),
            blocks = _afkSnapshot.Blocks.Select((b, idx) => new
            {
                index = idx,
                expansion = b.Hunt.Expansion,
                name = b.Hunt.NameCn,
                zone = b.Hunt.ZoneCn,
                territoryId = b.Hunt.TerritoryId,
                forcedCount = b.ForcedWorldCount,
                openCount = b.OpenWorldCount,
                soonCount = b.SoonWorldCount,
                coolingCount = b.CoolingList.Count,
                gridDimension = b.GridDimension,
                allPoints = b.AllValidPoints.Select(p => new { id = p.Id, x = p.X, y = p.Y }).ToArray(),
                activePoints = b.ActivePoints.Select(ap => new
                {
                    id = ap.Id,
                    x = ap.X,
                    y = ap.Y,
                    worlds = ap.Worlds.Select(w => new
                    {
                        dc = w.DataCenter,
                        worldName = w.WorldName,
                        stage = w.Stage.ToString().ToLowerInvariant(),
                        percent = w.Percent,
                        shortTag = w.ShortTag,
                        subText = w.SubText,
                    }).ToArray(),
                }).ToArray(),
            }).ToArray(),
        };

        var now = DateTimeOffset.UtcNow;
        object? kirlData = _kirlSnapshot == null ? null : new
        {
            fetchedAt = _kirlSnapshot.FetchedAt.ToLocalTime().ToString("HH:mm"),
            totalForced = _kirlSnapshot.TotalForced,
            totalOpenOrForced = _kirlSnapshot.TotalOpenOrForced,
            totalWorlds = _kirlSnapshot.TotalWorlds,
            condition = KirlirgerClient.ConditionText,
            warningNote = _kirlSnapshot.WarningNote ?? "",
            nextWindows = _kirlSnapshot.NextWindows.Take(4).Select(w => new
            {
                begin = w.Begin.ToLocalTime().ToString("MM-dd HH:mm"),
                end = w.End.ToLocalTime().ToString("HH:mm"),
                durationMin = w.DurationMinutes,
                active = w.IsActiveAt(now),
            }).ToArray(),
            dcs = _kirlSnapshot.DataCenters.Select(dc => new
            {
                name = dc.DataCenter,
                forced = dc.ForcedCount,
                open = dc.OpenOrForcedCount,
                worlds = dc.Worlds.Select(w => new
                {
                    worldName = w.WorldName,
                    stage = w.Stage.ToString().ToLowerInvariant(),
                    windowPercent = w.WindowPercent,
                    currentPercent = w.CurrentPercent,
                    tag = w.Tag,
                    openAt = w.OpenAt?.ToLocalTime().ToString("MM-dd HH:mm") ?? "",
                }).ToArray(),
            }).ToArray(),
            activePoints = _kirlSnapshot.ActivePoints.Select(ap => new
            {
                id = ap.Id,
                x = ap.X,
                y = ap.Y,
                count = ap.Worlds.Count,
                worlds = ap.Worlds.Select(w => new { name = w.WorldName, stage = w.Stage.ToString().ToLowerInvariant(), tag = w.Tag }).ToArray(),
            }).ToArray(),
        };

        var ssData = new
        {
            listenEnabled = config.SSMinionListenEnabled,
            autoBroadcast = config.SSMinionAutoBroadcast,
            bossAutoBroadcast = config.SSBossAutoBroadcast,
            followCurrentZone = _ssFollowCurrentZone,
            activeAlertTerritory = ssMinion.ActiveAlertTerritory,
            activeBossTerritory = ssMinion.ActiveBossTerritory,
            minionMacro = config.SSMinionMacro ?? "",
            bossMacro = config.SSBossMacro ?? "",
            selectedTerritory = _ssSelectedTerritory,
            selectedZone = !hasSSZone ? null : new
            {
                territoryId = ssZone.TerritoryId,
                expansion = ssZone.Expansion,
                zoneName = ssZone.ZoneName,
                minionName = ssZone.MinionName,
                bossName = ssMinion.ResolveBossName(ssZone),
                bossPoint = new { x = ssZone.BossPoint.X, y = ssZone.BossPoint.Y },
                points = ssZone.Points.Select((p, i) => new { index = i + 1, x = p.X, y = p.Y }).ToArray(),
            },
            zones = SSMinionCatalog.Zones.Select(z => new
            {
                territoryId = z.TerritoryId,
                expansion = z.Expansion,
                zoneName = z.ZoneName,
                minionName = z.MinionName,
                bossName = ssMinion.ResolveBossName(z),
                isCurrent = z.TerritoryId == curZone,
            }).ToArray(),
        };

        return new
        {
            visible = _open,
            activeTab = tab,
            dataCenters = AfkSpotClient.DataCenters,
            riftDc = group,
            riftLoading = _riftTask != null,
            riftCooldown = _riftTask != null ? 0 : riftBucket.GetRefreshCooldownSeconds(),
            riftError = _riftError,
            riftMapMode = _riftMapMode,
            riftMacro = getMacro(),
            riftStatus = status,
            rift = riftData,
            afkDc = _afkDcFilter,
            afkIncludeSoon = _afkIncludeSoon,
            afkSelectedZone = _afkSelectedZoneIndex,
            afkLoading = _afkTask != null,
            afkCooldown = _afkTask != null ? 0 : afkClient.GetRefreshCooldownSeconds(),
            afkError = _afkError,
            afk = afkData,
            kirlDc = _kirlDcFilter,
            kirlLoading = _kirlTask != null,
            kirlCooldown = _kirlTask != null ? 0 : kirlirgerClient.GetRefreshCooldownSeconds(),
            kirlError = _kirlError,
            kirl = kirlData,
            ss = ssData,
        };
    }

    internal object WebUiDispatch(string action, JsonElement payload)
    {
        string Str(string p, string def = "") =>
            payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(p, out var el) ? (el.GetString() ?? def) : def;
        bool Bool(string p, bool def = false) =>
            payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(p, out var el) && el.ValueKind == JsonValueKind.True;
        int Int(string p, int def = 0) =>
            payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(p, out var el) && el.TryGetInt32(out var v) ? v : def;

        var world = currentWorld();
        switch (action)
        {
            case "tab":
                var targetTab = Str("tab") switch
                {
                    "afk" => PointCenterTab.Afk,
                    "kirlirger" => PointCenterTab.Kirlirger,
                    "ss" => PointCenterTab.SSMinion,
                    _ => PointCenterTab.Rift,
                };
                OpenTab(targetTab, world, toggleIfSameOpen: false);
                return new { ok = true };

            case "rift-dc":
                group = Str("dc");
                config.RiftDcFilter = group;
                config.Save();
                RequestRiftFetch(forceRefresh: false);
                return new { ok = true };

            case "rift-refresh":
                RequestRiftFetch(forceRefresh: true);
                return new { ok = true };

            case "rift-map-mode":
                _riftMapMode = Bool("value");
                return new { ok = true };

            case "rift-macro-save":
                saveMacro(Str("text"));
                status = "狭缝报点宏已保存";
                return new { ok = true };

            case "rift-send":
                var rowKey = Str("key");
                var stopRow = _riftVisible.FirstOrDefault(r => r.RowKey == rowKey);
                if (stopRow != null && !macroBusy())
                {
                    var stop = new HuntRiftStop(
                        _worldNameToId.GetValueOrDefault(stopRow.WorldName, 0u),
                        stopRow.WorldName,
                        stopRow.Instance,
                        stopRow.X,
                        stopRow.Y,
                        _riftSnapshot?.FetchedAt ?? DateTimeOffset.UtcNow);
                    status = sendMacro(stop, false);
                    return new { ok = true };
                }
                return new { ok = false };

            case "afk-dc":
                _afkDcFilter = Str("dc");
                config.AfkSpotDcFilter = _afkDcFilter;
                config.Save();
                RequestAfkFetch(forceRefresh: false);
                return new { ok = true };

            case "afk-soon":
                _afkIncludeSoon = Bool("value");
                config.AfkSpotIncludeSoon = _afkIncludeSoon;
                config.Save();
                RequestAfkFetch(forceRefresh: false);
                return new { ok = true };

            case "afk-zone":
                _afkSelectedZoneIndex = Math.Max(0, Int("index"));
                return new { ok = true };

            case "afk-refresh":
                RequestAfkFetch(forceRefresh: true);
                return new { ok = true };

            case "kirl-dc":
                _kirlDcFilter = Str("dc");
                config.KirlirgerDcFilter = _kirlDcFilter;
                config.Save();
                RequestKirlirgerFetch(forceRefresh: false);
                return new { ok = true };

            case "kirl-refresh":
                RequestKirlirgerFetch(forceRefresh: true);
                return new { ok = true };

            case "ss-zone":
                var terr = (uint)Int("territoryId");
                if (terr == 0)
                {
                    _ssFollowCurrentZone = true;
                    var cur = currentTerritory();
                    _ssSelectedTerritory = SSMinionCatalog.TryGetZone(cur, out _) ? cur : 0u;
                }
                else
                {
                    _ssSelectedTerritory = terr;
                    _ssFollowCurrentZone = terr == currentTerritory();
                }
                return new { ok = true };

            case "ss-listen":
                config.SSMinionListenEnabled = Bool("value");
                config.Save();
                return new { ok = true };

            case "ss-auto":
                config.SSMinionAutoBroadcast = Bool("value");
                config.Save();
                return new { ok = true };

            case "ss-boss-auto":
                config.SSBossAutoBroadcast = Bool("value");
                config.Save();
                return new { ok = true };

            case "ss-macro-save":
                config.SaveSSMinionMacro(Str("text"));
                return new { ok = true };

            case "ss-boss-macro-save":
                config.SaveSSBossMacro(Str("text"));
                return new { ok = true };

            case "focus-s":
                var wid = (uint)Int("worldId");
                var mid = (uint)Int("mobId");
                var ins = (uint)Int("instance");
                var tid = (uint)Int("territoryId");
                var ok = FocusSTrainRecord?.Invoke(wid, mid, ins, tid) ?? false;
                return new { ok };
        }
        return new { ok = false, error = $"Unknown points action: {action}" };
    }
}
