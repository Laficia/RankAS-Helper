using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using HuntHelper.Utilities;
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace HuntHelper.Managers;

/// <summary>
/// Samples AgentWorldTravel and NearbyPlayerCounter on the game thread and feeds WorldTravelQueueModel.
/// Resolves AgentWorldTravel fields dynamically at runtime so older/newer FFXIVClientStructs versions
/// never throw a JIT MissingFieldException on DrawUI.
/// </summary>
internal sealed class WorldTravelQueueEstimator
{
    private readonly IClientState _client;
    private readonly IPlayerState _player;
    private readonly ICondition _condition;
    private readonly Configuration _config;
    private readonly NearbyPlayerCounter _nearby;
    private readonly IGameGui? _gameGui;
    private readonly WorldTravelQueueModel _model;

    private static readonly Regex QueuePeopleRegex = new(@"(?:当前排队人数|等待人数|排队人数|当前排位|排位|还有|Position|Waiting)[：:\s#]*(\d{1,4})|第\s*(\d{1,4})\s*(?:位|名|人)|(\d{1,4})\s*(?:人|位)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WaitMinutesRegex = new(@"(\d{1,3})\s*(?:分钟|分|min|m\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WaitSecondsRegex = new(@"(\d{1,3})\s*(?:秒|sec|s\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private long _nextPollMs;
    private WorldTravelLiveState _cachedLive;
    private WorldTravelQueueEstimate _cachedEstimate = WorldTravelQueueEstimate.Empty;
    private uint _cachedTargetWorldId;
    private uint _cachedCurrentWorldId;
    private int _cachedNearbyCount = -1;
    private int _cachedManualTailPos;
    private long _cachedEstimateSecond = -1;
    private bool _pollErrorLogged;

    private static readonly AgentWorldTravelAccessor AgentAccessor = new();

    internal WorldTravelQueueEstimator(
        IClientState client,
        IPlayerState player,
        ICondition condition,
        Configuration config,
        NearbyPlayerCounter nearby,
        IGameGui? gameGui = null)
    {
        _client = client;
        _player = player;
        _condition = condition;
        _config = config;
        _nearby = nearby;
        _gameGui = gameGui;
        _config.WorldTravelQueueSamples ??= new();
        _model = new WorldTravelQueueModel(_config.WorldTravelQueueSamples);
    }

    internal void TickBackground(long nowMs)
    {
        if (!_client.IsLoggedIn || !_player.IsLoaded) return;
        var traveling = _condition[ConditionFlag.WaitingToVisitOtherWorld] ||
            _condition[ConditionFlag.ReadyingVisitOtherWorld];
        var interval = traveling || _cachedLive.IsInQueue ? 500 : 1_500;
        if (nowMs < _nextPollMs) return;
        PollLive(nowMs, interval);
    }

    internal WorldTravelQueueEstimate Read(bool active, uint targetWorldId, string targetWorldName, long nowMs)
    {
        if (!active || !_client.IsLoggedIn || !_player.IsLoaded)
            return WorldTravelQueueEstimate.Empty;

        var currentWorldId = _player.CurrentWorld.RowId;
        if (currentWorldId == 0)
            return WorldTravelQueueEstimate.Empty;

        var currentWorldName = _player.CurrentWorld.ValueNullable?.Name.ToString() ?? string.Empty;
        var nearby = _nearby.LastCount;
        var needPoll = nowMs >= _nextPollMs || currentWorldId != _cachedCurrentWorldId;
        if (needPoll)
            PollLive(nowMs, _cachedLive.IsInQueue ? 500 : 1_000);

        var currentSecond = nowMs / 1000L;
        var manualTail = _model.ManualTailPosition;
        var needTick = manualTail > 0 || _cachedLive.IsInQueue;
        if (!needPoll && _cachedEstimate.Available &&
            targetWorldId == _cachedTargetWorldId &&
            currentWorldId == _cachedCurrentWorldId &&
            nearby == _cachedNearbyCount &&
            manualTail == _cachedManualTailPos &&
            (!needTick || currentSecond == _cachedEstimateSecond))
            return _cachedEstimate;

        _cachedTargetWorldId = targetWorldId;
        _cachedCurrentWorldId = currentWorldId;
        _cachedNearbyCount = nearby;
        _cachedManualTailPos = manualTail;
        _cachedEstimateSecond = currentSecond;
        _cachedEstimate = _model.Estimate(
            _cachedLive,
            currentWorldId,
            currentWorldName,
            targetWorldId,
            targetWorldName,
            nearby,
            nowMs,
            DateTime.UtcNow);
        return _cachedEstimate;
    }

    internal int ManualTailPosition => _model.ManualTailPosition;

    internal void SetManualTail(int position, uint targetWorldId, string targetWorldName, long nowMs)
    {
        _model.SetManualTailPosition(position, targetWorldId, targetWorldName, nowMs);
        _cachedEstimate = WorldTravelQueueEstimate.Empty;
        _cachedEstimateSecond = -1;
        _cachedManualTailPos = _model.ManualTailPosition;
    }

    internal void ClearManualTail()
    {
        _model.ClearManualTail();
        _cachedEstimate = WorldTravelQueueEstimate.Empty;
        _cachedEstimateSecond = -1;
        _cachedManualTailPos = 0;
    }

    internal void ResetSamples()
    {
        _model.ClearSamples();
        _config.Save();
        _cachedEstimate = WorldTravelQueueEstimate.Empty;
        _nextPollMs = 0;
    }

    private void PollLive(long nowMs, int nextIntervalMs)
    {
        _nextPollMs = nowMs + nextIntervalMs;
        try
        {
            var currentWorldId = _player.CurrentWorld.RowId;
            var currentWorldName = _player.CurrentWorld.ValueNullable?.Name.ToString() ?? string.Empty;
            _cachedLive = ReadAgentWorldTravel();
            if (_model.UpdateLiveState(_cachedLive, currentWorldId, currentWorldName, _nearby.LastCount, nowMs, DateTime.UtcNow, out _))
            {
                try { _config.Save(); }
                catch (Exception ex) { PluginLog.Warning(ex, "Unable to save world travel queue calibration sample"); }
            }
            // Invalidate cached estimate so next Read reflects fresh queue/time state.
            _cachedEstimate = WorldTravelQueueEstimate.Empty;
        }
        catch (Exception ex)
        {
            _cachedLive = default;
            _cachedEstimate = WorldTravelQueueEstimate.Empty;
            if (!_pollErrorLogged)
            {
                _pollErrorLogged = true;
                PluginLog.Warning(ex, "[跨服排队估算] 采样失败，已自动降级");
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WorldTravelLiveState ReadAgentWorldTravel()
    {
        var condInQueue = _condition[ConditionFlag.WaitingToVisitOtherWorld];
        var condReady = _condition[ConditionFlag.ReadyingVisitOtherWorld];
        if (!AgentAccessor.TryRead(condInQueue, condReady, out var live))
        {
            if (!condInQueue && !condReady) return default;
            var (addonPos, addonWait) = ReadQueueFinderStatusAddon();
            return new WorldTravelLiveState(
                IsInQueue: true,
                IsReady: false,
                DestinationWorldId: 0,
                DestinationWorldName: string.Empty,
                QueuePosition: addonPos,
                QueueElapsedSeconds: 0,
                QueueEstimatedWaitSeconds: addonWait);
        }
        if (live.IsInQueue && (live.QueuePosition == 0 || live.QueueEstimatedWaitSeconds == 0))
        {
            var (addonPos, addonWait) = ReadQueueFinderStatusAddon();
            if (live.QueuePosition == 0 && addonPos > 0)
                live = live with { QueuePosition = addonPos };
            if (live.QueueEstimatedWaitSeconds == 0 && addonWait > 0)
                live = live with { QueueEstimatedWaitSeconds = addonWait };
        }
        return live;
    }

    private unsafe (uint Position, uint EstimatedWaitSeconds) ReadQueueFinderStatusAddon()
    {
        if (_gameGui == null) return (0, 0);
        try
        {
            var ptr = _gameGui.GetAddonByName("WorldTravelFinderStatus");
            if (ptr.IsNull || !ptr.IsVisible) return (0, 0);
            var addon = (AtkUnitBase*)ptr.Address;
            if (addon == null || addon->UldManager.NodeList == null) return (0, 0);

            uint pos = 0;
            uint estSec = 0;
            var count = addon->UldManager.NodeListCount;
            for (var i = 0; i < count; i++)
            {
                var node = addon->UldManager.NodeList[i];
                if (node == null || !node->IsVisible() || node->Type != NodeType.Text) continue;
                var text = ((AtkTextNode*)node)->NodeText.ToString();
                if (string.IsNullOrWhiteSpace(text)) continue;

                if (pos == 0)
                {
                    var m = QueuePeopleRegex.Match(text);
                    if (m.Success)
                    {
                        var digits = m.Groups[1].Success ? m.Groups[1].Value
                            : m.Groups[2].Success ? m.Groups[2].Value
                            : m.Groups[3].Value;
                        if (uint.TryParse(digits, out var parsed) && parsed is > 0 and <= 5000)
                            pos = parsed;
                    }
                }
                if (estSec == 0)
                {
                    var mm = WaitMinutesRegex.Match(text);
                    var sm = WaitSecondsRegex.Match(text);
                    uint total = 0;
                    if (mm.Success && uint.TryParse(mm.Groups[1].Value, out var mins)) total += mins * 60;
                    if (sm.Success && uint.TryParse(sm.Groups[1].Value, out var secs)) total += secs;
                    if (total is > 0 and <= 1800) estSec = total;
                }
                if (pos > 0 && estSec > 0) break;
            }
            return (pos, estSec);
        }
        catch
        {
            return (0, 0);
        }
    }

    private sealed class AgentWorldTravelAccessor
    {
        private bool _initialized;
        private bool _loggedFallback;
        private MethodInfo? _instanceMethod;
        private int? _destWorldIdOffset;
        private int? _destWorldNameOffset;
        private int? _isInQueueOffset;
        private int? _isReadyOffset;
        private int? _queueElapsedOffset;
        private int? _queuePositionOffset;
        private int? _queueEstimatedWaitOffset;
        private int? _utf8StringPtrOffset;
        private int? _utf8BufUsedOffset;

        private void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;
            try
            {
                Type? agentType = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!string.Equals(asm.GetName().Name, "FFXIVClientStructs", StringComparison.Ordinal))
                        continue;
                    agentType = asm.GetType("FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentWorldTravel", throwOnError: false);
                    if (agentType != null) break;
                }
                agentType ??= Type.GetType("FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentWorldTravel, FFXIVClientStructs", throwOnError: false);
                if (agentType == null)
                {
                    LogFallbackOnce("未在 FFXIVClientStructs 中找到 AgentWorldTravel，跨服排队估算已自动改用状态标记。");
                    return;
                }

                var inst = agentType.GetMethod("Instance", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (inst == null || !inst.ReturnType.IsPointer)
                {
                    LogFallbackOnce("当前版本的 AgentWorldTravel.Instance 签名不匹配，跨服排队估算已自动改用状态标记。");
                    return;
                }

                _instanceMethod = inst;
                _destWorldIdOffset = FindOffset(agentType, "DestinationWorldId", typeof(ushort));
                _isInQueueOffset = FindOffset(agentType, "IsInQueue", typeof(bool));
                _isReadyOffset = FindOffset(agentType, "IsReady", typeof(bool));
                _queueElapsedOffset = FindOffset(agentType, "QueueElapsedSeconds", typeof(uint));
                _queuePositionOffset = FindOffset(agentType, "QueuePosition", typeof(uint));
                _queueEstimatedWaitOffset = FindOffset(agentType, "QueueEstimatedWait", typeof(uint));

                var nameField = agentType.GetField("DestinationWorldName", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (nameField != null && nameField.FieldType.FullName == "FFXIVClientStructs.FFXIV.Client.System.String.Utf8String")
                {
                    _destWorldNameOffset = nameField.GetCustomAttribute<FieldOffsetAttribute>()?.Value;
                    var utf8Type = nameField.FieldType;
                    var strPtrField = utf8Type.GetField("StringPtr", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                    if (strPtrField != null)
                        _utf8StringPtrOffset = strPtrField.GetCustomAttribute<FieldOffsetAttribute>()?.Value;
                    _utf8BufUsedOffset = FindOffset(utf8Type, "BufUsed", typeof(long));
                }

                if (!_isInQueueOffset.HasValue && !_isReadyOffset.HasValue)
                    LogFallbackOnce("当前卫月的 FFXIVClientStructs 不含 AgentWorldTravel.IsInQueue，跨服排队估算已自动改用状态标记。");
            }
            catch (Exception ex)
            {
                _instanceMethod = null;
                LogFallbackOnce($"初始化 AgentWorldTravel 动态读取失败，已降级为状态标记：{ex.Message}");
            }
        }

        private void LogFallbackOnce(string message)
        {
            if (_loggedFallback) return;
            _loggedFallback = true;
            PluginLog.Log($"[跨服排队估算] {message}");
        }

        private static int? FindOffset(Type type, string fieldName, Type expectedType)
        {
            var field = type.GetField(fieldName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (field == null || field.FieldType != expectedType) return null;
            return field.GetCustomAttribute<FieldOffsetAttribute>()?.Value;
        }

        internal unsafe bool TryRead(bool condInQueue, bool condReady, out WorldTravelLiveState result)
        {
            result = default;
            EnsureInitialized();
            if (_instanceMethod == null) return false;
            try
            {
                var boxedPtr = _instanceMethod.Invoke(null, null);
                if (boxedPtr == null) return false;
                var ptr = (byte*)Pointer.Unbox(boxedPtr);
                if (ptr == null) return false;

                var inQueue = condInQueue || condReady || (_isInQueueOffset.HasValue && *(ptr + _isInQueueOffset.Value) != 0);
                var ready = _isReadyOffset.HasValue && *(ptr + _isReadyOffset.Value) != 0;
                if (!inQueue) return true;

                var destWorldId = _destWorldIdOffset.HasValue ? *(ushort*)(ptr + _destWorldIdOffset.Value) : (ushort)0;
                var queuePos = _queuePositionOffset.HasValue ? *(uint*)(ptr + _queuePositionOffset.Value) : 0u;
                var queueElapsed = _queueElapsedOffset.HasValue ? *(uint*)(ptr + _queueElapsedOffset.Value) : 0u;
                var queueWait = _queueEstimatedWaitOffset.HasValue ? *(uint*)(ptr + _queueEstimatedWaitOffset.Value) : 0u;
                var destName = ReadUtf8String(ptr + (_destWorldNameOffset ?? 0), _destWorldNameOffset.HasValue);

                result = new WorldTravelLiveState(
                    IsInQueue: true,
                    IsReady: ready,
                    DestinationWorldId: destWorldId,
                    DestinationWorldName: destName,
                    QueuePosition: queuePos,
                    QueueElapsedSeconds: queueElapsed,
                    QueueEstimatedWaitSeconds: queueWait);
                return true;
            }
            catch
            {
                _instanceMethod = null;
                return false;
            }
        }

        private unsafe string ReadUtf8String(byte* fieldPtr, bool hasOffset)
        {
            if (!hasOffset || !_utf8StringPtrOffset.HasValue) return string.Empty;
            var strPtr = *(nint*)(fieldPtr + _utf8StringPtrOffset.Value);
            if (strPtr == 0) return string.Empty;
            if (_utf8BufUsedOffset.HasValue)
            {
                var used = *(long*)(fieldPtr + _utf8BufUsedOffset.Value);
                if (used <= 0 || used > 1024) return string.Empty;
                return (Marshal.PtrToStringUTF8(strPtr, (int)used) ?? string.Empty).TrimEnd('\0');
            }
            return Marshal.PtrToStringUTF8(strPtr) ?? string.Empty;
        }
    }
}
