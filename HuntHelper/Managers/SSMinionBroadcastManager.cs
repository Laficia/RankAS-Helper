using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using HuntHelper.Utilities;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace HuntHelper.Managers;

/// <summary>
/// Tracks the full SS-rank minion lifecycle via native game log messages:
/// - 9332 (Recon started): alerts user & optionally broadcasts 1..4 minion spots; enters ReconActive state.
/// - 9334 (Recon withdrawn/failed): clears ReconActive immediately and NEVER broadcasts SS boss position.
/// - 9331 (Powerful mark presence): when ReconActive is valid for the current zone & world, all 4 minions
///   have been defeated and the SS boss has spawned at its fixed zone coordinate -> alerts & auto-broadcasts.
/// </summary>
public sealed class SSMinionBroadcastManager : IDisposable
{
    public static readonly TimeSpan ReconSessionTimeout = TimeSpan.FromMinutes(12);

    private readonly IChatGui _chat;
    private readonly IGameGui _gameGui;
    private readonly IClientState _client;
    private readonly IPlayerState _player;
    private readonly IDataManager _data;
    private readonly INotificationManager _notifications;
    private readonly Configuration _config;
    private readonly HuntPointMacroManager _macros;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Dictionary<uint, (uint MapId, string PlaceName, string? MapTexturePath)> _zoneMetaCache = new();
    private bool _disposed;

    // Active recon session tracking (cleared on failure 9334, zone/world change, timeout, or after SS spawn 9331)
    private readonly SSMinionSessionTracker _tracker = new(ReconSessionTimeout);

    public bool ReconActive => _tracker.IsReconActive(_client.TerritoryType, _player.IsLoaded ? _player.CurrentWorld.RowId : 0u, _utcNow());
    public uint? ActiveAlertTerritory { get; private set; }
    public DateTimeOffset? ActiveAlertAt { get; private set; }
    public uint? ActiveBossTerritory { get; private set; }
    public DateTimeOffset? ActiveBossAt { get; private set; }
    public string LastStatus { get; private set; } = string.Empty;

    public event System.Action<uint>? MinionAlertTriggered;
    public event System.Action<uint>? BossAlertTriggered;
    public event System.Action? ZoneChanged;

    public SSMinionBroadcastManager(
        IChatGui chat,
        IGameGui gameGui,
        IClientState client,
        IPlayerState player,
        IDataManager data,
        INotificationManager notifications,
        Configuration config,
        HuntPointMacroManager macros,
        Func<DateTimeOffset>? utcNow = null)
    {
        _chat = chat;
        _gameGui = gameGui;
        _client = client;
        _player = player;
        _data = data;
        _notifications = notifications;
        _config = config;
        _macros = macros;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

        _chat.LogMessage += OnLogMessage;
        _client.TerritoryChanged += OnTerritoryChanged;
    }

    private void OnLogMessage(ILogMessage message)
    {
        if (_disposed) return;
        var worldId = _player.IsLoaded ? _player.CurrentWorld.RowId : 0u;
        HandleLogMessage(message.LogMessageId, _client.TerritoryType, worldId);
    }

    /// <summary>
    /// Processes a game log message ID against the SS recon state machine.
    /// Exposed internally for deterministic regression tests.
    /// </summary>
    internal void HandleLogMessage(uint logMessageId, uint territoryId, uint worldId)
    {
        if (_disposed || !_config.SSMinionListenEnabled) return;
        if (!SSMinionCatalog.TryGetZone(territoryId, out var zone)) return;

        var now = _utcNow();
        var outcome = _tracker.HandleLogMessage(logMessageId, territoryId, worldId, now);

        if (outcome == SSLogOutcome.ReconStarted)
        {
            ActiveAlertTerritory = territoryId;
            ActiveAlertAt = now;
            ActiveBossTerritory = null;
            ActiveBossAt = null;
            LastStatus = $"检测到 {zone.ZoneName} SS 前置小怪（{zone.MinionName}）开始侦察！";

            Notify("RankA/S Helper · SS 前置已触发",
                $"{zone.ZoneName} 发现 {zone.MinionName}（4 个固定点位已就绪）",
                NotificationType.Warning);

            MinionAlertTriggered?.Invoke(territoryId);

            if (_config.SSMinionAutoBroadcast)
                LastStatus = BroadcastZone(territoryId, echoTest: false);
            return;
        }

        if (outcome == SSLogOutcome.ReconFailed)
        {
            ActiveAlertTerritory = null;
            ActiveAlertAt = null;
            LastStatus = $"{zone.ZoneName} SS 前置撤退失败（未触发 SS 本体），已取消播报。";
            Notify("RankA/S Helper · SS 前置失败",
                $"{zone.ZoneName} 的 {zone.MinionName} 已撤退，本次未触发 SS 本体。",
                NotificationType.Info);
            return;
        }

        if (outcome == SSLogOutcome.BossSpawned)
        {
            ActiveAlertTerritory = null;
            ActiveAlertAt = null;
            ActiveBossTerritory = territoryId;
            ActiveBossAt = now;

            var bossName = ResolveBossName(zone);
            var (_, placeName, _) = GetZoneMeta(territoryId);
            var displayZone = string.IsNullOrWhiteSpace(placeName) ? zone.ZoneName : placeName;
            LastStatus = $"SS 前置已全灭！{bossName} 已现身：{displayZone} ({zone.BossPoint.X:0.0}, {zone.BossPoint.Y:0.0})";

            Notify("RankA/S Helper · SS 本体已现身！",
                $"{bossName} 已出现在 {displayZone} ({zone.BossPoint.X:0.0}, {zone.BossPoint.Y:0.0})",
                NotificationType.Success);

            BossAlertTriggered?.Invoke(territoryId);

            if (_config.SSBossAutoBroadcast)
                LastStatus = BroadcastBoss(territoryId, echoTest: false, appendIfBusy: true);
        }
    }

    /// <summary>
    /// Fallback arming when the player arrives mid-fight and directly sees a living SS minion
    /// in the zone (having missed the initial 9332 log message). Never triggers 1..4 broadcast,
    /// only enables automatic SS boss broadcast once all 4 minions are killed and 9331 fires.
    /// </summary>
    public void ObserveLivingMinion(uint territoryId, uint worldId)
    {
        if (_disposed || !_config.SSMinionListenEnabled) return;
        _tracker.ArmFromSighting(territoryId, worldId, _utcNow());
    }

    private void OnTerritoryChanged(uint territory)
    {
        if (_disposed) return;
        _tracker.OnTerritoryChanged(territory);
        if (ActiveAlertTerritory.HasValue && ActiveAlertTerritory.Value != territory)
        {
            ActiveAlertTerritory = null;
            ActiveAlertAt = null;
        }
        if (ActiveBossTerritory.HasValue && ActiveBossTerritory.Value != territory)
        {
            ActiveBossTerritory = null;
            ActiveBossAt = null;
        }
        ZoneChanged?.Invoke();
    }

    private void Notify(string title, string content, NotificationType type)
    {
        try
        {
            _notifications.AddNotification(new Notification
            {
                Title = title,
                Content = content,
                Type = type,
                Minimized = false,
            });
        }
        catch (Exception ex)
        {
            PluginLog.Warning(ex, "Could not show SS notification");
        }
    }

    public string ResolveBossName(SSMinionZone zone)
    {
        try
        {
            var localized = MapHelpers.GetMobName(zone.BossNameId, zone.BossName);
            if (!string.IsNullOrWhiteSpace(localized)) return localized;
        }
        catch { }
        return zone.BossName;
    }

    public (uint MapId, string PlaceName, string? MapTexturePath) GetZoneMeta(uint territoryId)
    {
        if (_zoneMetaCache.TryGetValue(territoryId, out var cached)) return cached;
        uint mapId = 0;
        var placeName = string.Empty;
        string? texPath = null;
        try
        {
            var row = _data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territoryId);
            if (row is { } zone)
            {
                mapId = zone.Map.RowId;
                placeName = zone.PlaceName.ValueNullable?.Name.ToString() ?? string.Empty;
                var mapRow = _data.GetExcelSheet<Map>().GetRowOrDefault(mapId);
                var rawId = mapRow?.Id.ToString();
                if (!string.IsNullOrWhiteSpace(rawId) && rawId.Contains('/'))
                    texPath = $"ui/map/{rawId}/{rawId.Replace("/", "")}_m.tex";
            }
        }
        catch (Exception ex)
        {
            PluginLog.Warning(ex, "Failed to resolve territory meta for {Territory}", territoryId);
        }
        var meta = (mapId, placeName, texPath);
        _zoneMetaCache[territoryId] = meta;
        return meta;
    }

    public unsafe bool SetMapFlag(uint territoryId, uint mapId, Vector2 coord)
    {
        if (territoryId == 0 || mapId == 0 || !float.IsFinite(coord.X) || !float.IsFinite(coord.Y))
            return false;
        try
        {
            var link = new MapLinkPayload(territoryId, mapId, coord.X, coord.Y);
            // Match clicking an A-rank entry: pop open the game map centered on the red flag marker.
            _gameGui.OpenMapWithMapLink(link);
            var agent = AgentMap.Instance();
            if (agent != null)
                agent->SetFlagMapMarker(territoryId, mapId, link.RawX / 1000f, link.RawY / 1000f);
            return true;
        }
        catch (Exception ex)
        {
            PluginLog.Warning(ex, "Failed to open map with flag for territory {Territory}", territoryId);
            return false;
        }
    }

    public string BroadcastZone(uint territoryId, bool echoTest)
    {
        if (!SSMinionCatalog.TryGetZone(territoryId, out var zone))
            return LastStatus = "当前地图不是 5.0/6.0/7.0 的 SS 前置刷新区域";
        var (mapId, placeName, _) = GetZoneMeta(territoryId);
        if (mapId == 0)
            return LastStatus = $"无法解析 {zone.ZoneName} 的地图编号";
        var displayZone = string.IsNullOrWhiteSpace(placeName) ? zone.ZoneName : placeName;
        var template = string.IsNullOrWhiteSpace(_config.SSMinionMacro) ? SSMinionCatalog.DefaultMacro : _config.SSMinionMacro;
        _macros.SendSSMinionBroadcast(template, territoryId, mapId, displayZone, zone.MinionName, zone.Points, echoTest);
        return LastStatus = _macros.Status;
    }

    public string BroadcastSinglePoint(uint territoryId, int slotIndex, bool echoTest)
    {
        if (!SSMinionCatalog.TryGetZone(territoryId, out var zone) || slotIndex < 0 || slotIndex >= zone.Points.Count)
            return LastStatus = "无效的 SS 前置点位";
        var (mapId, placeName, _) = GetZoneMeta(territoryId);
        if (mapId == 0)
            return LastStatus = $"无法解析 {zone.ZoneName} 的地图编号";
        var displayZone = string.IsNullOrWhiteSpace(placeName) ? zone.ZoneName : placeName;
        var singleLine = $"/sh ■■■{slotIndex + 1}号■■■<flag{slotIndex + 1}>";
        _macros.SendSSMinionBroadcast(singleLine, territoryId, mapId, displayZone, zone.MinionName, zone.Points, echoTest);
        return LastStatus = _macros.Status;
    }

    public string BroadcastBoss(uint territoryId, bool echoTest, bool appendIfBusy = false)
    {
        if (!SSMinionCatalog.TryGetZone(territoryId, out var zone))
            return LastStatus = "当前地图不是 5.0/6.0/7.0 的 SS 刷新区域";
        var (mapId, placeName, _) = GetZoneMeta(territoryId);
        if (mapId == 0)
            return LastStatus = $"无法解析 {zone.ZoneName} 的地图编号";
        var displayZone = string.IsNullOrWhiteSpace(placeName) ? zone.ZoneName : placeName;
        var bossName = ResolveBossName(zone);
        var template = string.IsNullOrWhiteSpace(_config.SSBossMacro) ? SSMinionCatalog.DefaultBossMacro : _config.SSBossMacro;
        _macros.SendSSBossBroadcast(template, territoryId, mapId, displayZone, bossName, zone.BossPoint, echoTest, appendIfBusy);
        return LastStatus = _macros.Status;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _chat.LogMessage -= OnLogMessage;
        _client.TerritoryChanged -= OnTerritoryChanged;
        MinionAlertTriggered = null;
        BossAlertTriggered = null;
        ZoneChanged = null;
    }
}
