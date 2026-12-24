using System;
using System.Collections.Generic;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Fates;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using HuntHelper.Utilities;

namespace HuntHelper.Managers;

public sealed class STriggerOverlayService : IDisposable
{
    private readonly IClientState _clientState;
    private readonly IPlayerState _playerState;
    private readonly ICondition _condition;
    private readonly IChatGui _chatGui;
    private readonly IObjectTable _objectTable;
    private readonly IFateTable _fateTable;
    private readonly Configuration _config;
    private readonly STriggerCounterStore _store;
    private readonly STriggerFateTracker _fateTracker = new();
    private readonly List<ObservedFateEntry> _fateBuffer = new();

    private long _nextFatePollMs;
    private long _nextWeeEaPollMs;
    private long _nextStoreTickMs;
    private uint _lastTerritoryId;

    public STriggerScope? CurrentScope { get; private set; }
    public STriggerZoneDef? CurrentZone { get; private set; }
    public STriggerFateSummary? CurrentFateSummary { get; private set; }
    public STriggerNoFailSummary? CurrentNoFailSummary { get; private set; }
    public WeeEaCensus? LastWeeEa { get; private set; }
    public string LastNotice { get; private set; } = string.Empty;

    public STriggerOverlayService(
        string configDirectory,
        IClientState clientState,
        IPlayerState playerState,
        ICondition condition,
        IChatGui chatGui,
        IObjectTable objectTable,
        IFateTable fateTable,
        Configuration config)
    {
        _clientState = clientState;
        _playerState = playerState;
        _condition = condition;
        _chatGui = chatGui;
        _objectTable = objectTable;
        _fateTable = fateTable;
        _config = config;
        _store = new STriggerCounterStore(configDirectory, msg => PluginLog.Warning("[S触发悬浮窗] " + msg));
        _chatGui.LogMessage += OnLogMessage;
    }

    public int GetCount(STriggerScope scope, string key) => _store.Get(scope, key);

    public void AdjustCount(STriggerScope scope, string key, int delta)
    {
        if (_store.Adjust(scope, key, delta))
            LastNotice = "";
    }

    public void ResetZone(STriggerScope scope)
    {
        _store.ResetZone(scope);
        _fateTracker.ResetNoFail(scope, DateTimeOffset.UtcNow);
        LastNotice = "已重置本图计数";
    }

    public void ResetNoFail(STriggerScope scope)
    {
        _fateTracker.ResetNoFail(scope, DateTimeOffset.UtcNow);
        LastNotice = "已重置无失败计时";
    }

    public void NotifyMobKilled(uint mobId, uint territoryId, string worldName)
    {
        if (!STriggerCatalog.TryGetZone(territoryId, out var zone) || zone.MobId != mobId) return;
        var cleared = _store.ResetTerritoryWorld(worldName, territoryId);
        _fateTracker.ResetTerritoryWorld(worldName, territoryId);
        if (cleared)
            LastNotice = $"检测到 {zone.HuntNameCn} 已击杀，已清零本图计数";
    }

    public void Tick(long nowMs)
    {
        if (!_config.ShowSTriggerOverlay)
        {
            CurrentScope = null;
            CurrentZone = null;
            CurrentFateSummary = null;
            CurrentNoFailSummary = null;
            LastWeeEa = null;
            return;
        }

        var ready = _clientState.IsLoggedIn && _playerState.IsLoaded && _objectTable.LocalPlayer != null &&
                    !_condition[ConditionFlag.BetweenAreas] && !_condition[ConditionFlag.BetweenAreas51] &&
                    !_condition[ConditionFlag.LoggingOut];
        if (!ready)
        {
            CurrentScope = null;
            CurrentZone = null;
            return;
        }

        var territoryId = (uint)_clientState.TerritoryType;
        var worldName = _playerState.CurrentWorld.ValueNullable?.Name.ToString() ?? "";
        var inst = MapHelpers.CurrentInstance;
        if (!STriggerCatalog.TryGetZone(territoryId, out var zone) || string.IsNullOrWhiteSpace(worldName))
        {
            CurrentScope = null;
            CurrentZone = null;
            CurrentFateSummary = null;
            CurrentNoFailSummary = null;
            LastWeeEa = null;
            return;
        }

        var scope = new STriggerScope(worldName, territoryId, inst);
        if (_lastTerritoryId != territoryId)
        {
            _lastTerritoryId = territoryId;
            _nextFatePollMs = 0;
            _nextWeeEaPollMs = 0;
            CurrentFateSummary = null;
            CurrentNoFailSummary = null;
            LastWeeEa = null;
            LastNotice = "";
        }

        CurrentScope = scope;
        CurrentZone = zone;

        if (nowMs >= _nextStoreTickMs)
        {
            _nextStoreTickMs = nowMs + 1000;
            _store.Tick();
        }

        if ((zone.FateWatch != null || zone.Special == STriggerSpecialKind.NoFailFateHour) && nowMs >= _nextFatePollMs)
        {
            _nextFatePollMs = nowMs + 500;
            _fateBuffer.Clear();
            foreach (var f in _fateTable)
            {
                var kind = f.State switch
                {
                    FateState.Preparing => ObservedFateKind.Preparing,
                    FateState.Running => ObservedFateKind.Running,
                    FateState.Ended => ObservedFateKind.Ended,
                    FateState.Failed => ObservedFateKind.Failed,
                    _ => ObservedFateKind.Ended,
                };
                _fateBuffer.Add(new ObservedFateEntry(
                    f.FateId,
                    f.Name.ToString(),
                    f.Level,
                    f.Progress,
                    f.StartTimeEpoch,
                    kind));
            }

            if (zone.FateWatch != null)
                CurrentFateSummary = _fateTracker.UpdateFateWatch(scope, zone, _fateBuffer, _store);
            if (zone.Special == STriggerSpecialKind.NoFailFateHour)
                CurrentNoFailSummary = _fateTracker.UpdateNoFailHour(scope, _fateBuffer, DateTimeOffset.UtcNow);
        }

        if (zone.Special == STriggerSpecialKind.WeeEaCensus && nowMs >= _nextWeeEaPollMs)
        {
            _nextWeeEaPollMs = nowMs + 250;
            var player = _objectTable.LocalPlayer!;
            var census = new WeeEaCensus(player.Position);
            foreach (var obj in _objectTable)
            {
                if (obj.ObjectKind != ObjectKind.Companion) continue;
                census.Observe(obj.Position, obj.BaseId, obj.Name.TextValue, obj.OwnerId);
            }
            LastWeeEa = census;
        }
    }

    private void OnLogMessage(ILogMessage message)
    {
        if (!_config.ShowSTriggerOverlay || !_config.STriggerOverlayAutoCount) return;
        if (CurrentScope is not { Valid: true } scope) return;

        var id = message.LogMessageId;
        if (id is not (557 or 558 or 559 or 720 or 1049 or 1050 or 1157)) return;

        STriggerCounterRule? rule;
        if (id is 557 or 558 or 559)
        {
            var victim = id == 558 ? message.SourceEntity : message.TargetEntity;
            if (victim is not { IsPlayer: false }) return;
            rule = STriggerCatalog.MatchEvent(scope.TerritoryId, STriggerEventKind.Kill, victim.ObjStrId, 1);
        }
        else
        {
            if (!message.TryGetIntParameter(0, out var encodedItem)) return;
            var quantity = 1;
            if (id != 1049 && !message.TryGetIntParameter(1, out quantity)) return;
            rule = STriggerCatalog.MatchItemLog(scope.TerritoryId, id, encodedItem, quantity);
        }

        if (rule != null)
            _store.Adjust(scope, rule.Key, 1);
    }

    public void Dispose()
    {
        _chatGui.LogMessage -= OnLogMessage;
        _store.Flush();
    }
}
