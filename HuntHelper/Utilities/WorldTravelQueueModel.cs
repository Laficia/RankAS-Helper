using System;
using System.Collections.Generic;
using System.Linq;

namespace HuntHelper.Utilities;

public sealed class WorldTravelQueueSample
{
    public DateTime TimestampUtc { get; set; }
    public uint SourceWorldId { get; set; }
    public uint DestinationWorldId { get; set; }
    public string DestinationWorldName { get; set; } = string.Empty;
    public string DestinationGroup { get; set; } = string.Empty;
    public int BeijingHour { get; set; }
    public bool IsWeekend { get; set; }
    public int CrowdScore { get; set; }
    public uint InitialQueuePosition { get; set; }
    public int ActualSeconds { get; set; }
}

internal enum WorldTravelQueueLevel
{
    SameWorld,
    Smooth,
    Moderate,
    Busy,
    Queuing,
    Ready,
}

internal readonly record struct WorldTravelLiveState(
    bool IsInQueue,
    bool IsReady,
    uint DestinationWorldId,
    string DestinationWorldName,
    uint QueuePosition,
    uint QueueElapsedSeconds,
    uint QueueEstimatedWaitSeconds);

internal readonly record struct WorldTravelQueueEstimate(
    bool Available,
    WorldTravelQueueLevel Level,
    string ChipText,
    string CompactText,
    string Tooltip,
    int EstimatedSeconds,
    int LowSeconds,
    int HighSeconds,
    float QueueProgress,
    int SampleCount,
    int QueuePosition = 0,
    string DestinationWorld = "")
{
    internal static readonly WorldTravelQueueEstimate Empty = new(
        false, WorldTravelQueueLevel.Smooth, string.Empty, string.Empty, string.Empty, 0, 0, 0, 0f, 0);
}

/// <summary>
/// Local hybrid predictor for FFXIV cross-world travel queues:
/// combines nearby crowd + 3-minute decaying peak, CN data center / server heat,
/// Beijing prime-time curve, online kernel-weighted self-calibration from real travels,
/// and live AgentWorldTravel batch-release EWMA tracking while queuing.
/// </summary>
internal sealed class WorldTravelQueueModel
{
    internal const int MaxSamples = 40;
    private const long PeakWindowMs = 180_000;
    private const double PeakHalfLifeSeconds = 75.0;
    private const int MinValidSampleSeconds = 5;
    private const int MaxValidSampleSeconds = 600;

    private readonly List<(long TimeMs, int Count)> _crowdHistory = new();
    private readonly List<WorldTravelQueueSample> _samples;

    // Active live queue tracker
    private bool _trackingQueue;
    private uint _queueSourceWorldId;
    private uint _queueDestWorldId;
    private string _queueDestWorldName = string.Empty;
    private long _queueStartMs;
    private int _queueStartCrowd;
    private uint _queueInitialPos;
    private uint _queueLastPos;
    private long _queueLastDropMs;
    private double _ewmaDropRate; // players / sec
    private int _dropEvents;
    private int _preQueuePriorSeconds;
    private long _queueEndedAtMs;
    private uint _pendingArrivalWorldId;
    private WorldTravelQueueSample? _pendingArrivalSample;

    // Manual tail position estimator (used only when the user explicitly inputs a tail position).
    private int _manualTailPosition;
    private int _manualTailTotalSeconds;
    private double _manualTailRate;
    private long _manualTailSetAtMs;
    private uint _manualTailWorldId;
    private string _manualTailWorldName = string.Empty;

    internal int ManualTailPosition => _manualTailPosition;

    internal WorldTravelQueueModel(List<WorldTravelQueueSample> samples)
    {
        _samples = samples;
    }

    internal int SampleCount => _samples.Count;

    internal void ClearSamples() => _samples.Clear();

    internal void SetManualTailPosition(int position, uint targetWorldId, string targetWorldName, long nowMs)
    {
        if (position <= 0)
        {
            ClearManualTail();
            return;
        }
        var destGroup = ResolveChinaGroup(targetWorldName);
        var rate = ResolveManualTailRate(targetWorldId, destGroup);
        var total = Math.Clamp((int)Math.Round(position / rate + 5.0), 5, 3600);
        _manualTailPosition = position;
        _manualTailRate = rate;
        _manualTailTotalSeconds = total;
        _manualTailSetAtMs = nowMs;
        _manualTailWorldId = targetWorldId;
        _manualTailWorldName = targetWorldName;
    }

    internal void ClearManualTail()
    {
        _manualTailPosition = 0;
        _manualTailTotalSeconds = 0;
        _manualTailRate = 0;
        _manualTailSetAtMs = 0;
        _manualTailWorldId = 0;
        _manualTailWorldName = string.Empty;
    }

    private double ResolveManualTailRate(uint targetWorldId, string destGroup)
    {
        if (_dropEvents > 0 && _ewmaDropRate > 0.05)
            return _ewmaDropRate;
        double rateSum = 0;
        double weightSum = 0;
        foreach (var s in _samples)
        {
            if (s.InitialQueuePosition < 5 || s.ActualSeconds < 5) continue;
            var r = Math.Clamp(s.InitialQueuePosition / (double)s.ActualSeconds, 0.15, 12.0);
            var w = targetWorldId != 0 && s.DestinationWorldId == targetWorldId ? 2.0
                : destGroup.Length > 0 && s.DestinationGroup == destGroup ? 1.3 : 0.7;
            rateSum += r * w;
            weightSum += w;
        }
        if (weightSum > 0.05) return Math.Clamp(rateSum / weightSum, 0.15, 12.0);
        return ResolvePriorThroughput(destGroup);
    }

    internal void RecordCrowd(int nearbyCount, long nowMs)
    {
        if (nearbyCount < 0) return;
        PruneCrowd(nowMs);
        if (_crowdHistory.Count > 0 && nowMs - _crowdHistory[^1].TimeMs < 900)
        {
            if (nearbyCount > _crowdHistory[^1].Count)
                _crowdHistory[^1] = (nowMs, nearbyCount);
            return;
        }
        _crowdHistory.Add((nowMs, nearbyCount));
        if (_crowdHistory.Count > 240)
            _crowdHistory.RemoveRange(0, _crowdHistory.Count - 240);
    }

    internal (int Current, int Peak, int Effective) GetCrowdMetrics(int currentNearby, long nowMs)
    {
        var current = Math.Max(0, currentNearby);
        PruneCrowd(nowMs);
        var peak = current;
        double effective = current;
        foreach (var (t, c) in _crowdHistory)
        {
            if (c > peak) peak = c;
            var ageSec = Math.Max(0.0, (nowMs - t) / 1000.0);
            var decayed = c * Math.Pow(0.5, ageSec / PeakHalfLifeSeconds);
            if (decayed > effective) effective = decayed;
        }
        return (current, peak, (int)Math.Round(effective));
    }

    /// <summary>
    /// Updates live queue state and emits a completed calibration sample when the character finishes world travel.
    /// </summary>
    internal bool UpdateLiveState(
        WorldTravelLiveState live,
        uint currentWorldId,
        string currentWorldName,
        int currentNearby,
        long nowMs,
        DateTime utcNow,
        out WorldTravelQueueSample? learnedSample)
    {
        learnedSample = null;
        if (currentNearby >= 0 && !live.IsInQueue)
            RecordCrowd(currentNearby, nowMs);

        // Confirm arrival after leaving queue (world switch happens right after IsReady / queue exit).
        if (_pendingArrivalSample != null)
        {
            if (currentWorldId != 0 && currentWorldId == _pendingArrivalWorldId)
            {
                var elapsed = (int)Math.Round((nowMs - _queueStartMs) / 1000.0);
                if (elapsed is >= MinValidSampleSeconds and <= MaxValidSampleSeconds)
                {
                    _pendingArrivalSample.ActualSeconds = elapsed;
                    AddSample(_pendingArrivalSample);
                    learnedSample = _pendingArrivalSample;
                }
                _pendingArrivalSample = null;
                _pendingArrivalWorldId = 0;
                return learnedSample != null;
            }
            if (nowMs - _queueEndedAtMs > 45_000)
            {
                // Player cancelled or failed to travel within 45s of exiting queue.
                _pendingArrivalSample = null;
                _pendingArrivalWorldId = 0;
            }
        }

        if (live.IsInQueue)
        {
            if (live.QueuePosition > 0 && _manualTailPosition > 0) ClearManualTail();
            var destChanged = _trackingQueue && live.DestinationWorldId != 0 && _queueDestWorldId != 0 &&
                live.DestinationWorldId != _queueDestWorldId;
            if (!_trackingQueue || destChanged)
            {
                var (_, _, effCrowd) = GetCrowdMetrics(Math.Max(0, currentNearby), nowMs);
                var destName = live.DestinationWorldName;
                var prior = ComputePriorSeconds(
                    effCrowd,
                    ResolveChinaGroup(currentWorldName),
                    ResolveChinaGroup(destName),
                    destName,
                    ToBeijingTime(utcNow),
                    out _, out _, out _);

                _trackingQueue = true;
                _queueSourceWorldId = currentWorldId;
                _queueDestWorldId = live.DestinationWorldId;
                _queueDestWorldName = destName;
                _queueStartMs = live.QueueElapsedSeconds > 0
                    ? nowMs - live.QueueElapsedSeconds * 1000L
                    : nowMs;
                _queueStartCrowd = effCrowd;
                _queueInitialPos = live.QueuePosition;
                _queueLastPos = live.QueuePosition;
                _queueLastDropMs = nowMs;
                _ewmaDropRate = 0;
                _dropEvents = 0;
                _preQueuePriorSeconds = prior;
                _pendingArrivalSample = null;
            }
            else
            {
                if (live.DestinationWorldId != 0) _queueDestWorldId = live.DestinationWorldId;
                if (!string.IsNullOrWhiteSpace(live.DestinationWorldName)) _queueDestWorldName = live.DestinationWorldName;
                if (_queueInitialPos == 0 && live.QueuePosition > 0)
                {
                    _queueInitialPos = live.QueuePosition;
                    _queueLastPos = live.QueuePosition;
                    _queueLastDropMs = nowMs;
                }
                else if (live.QueuePosition > _queueInitialPos)
                {
                    _queueInitialPos = live.QueuePosition;
                }

                // FFXIV releases cross-world queues in discrete batches; update EWMA only when position drops.
                if (live.QueuePosition > 0 && _queueLastPos > 0 && live.QueuePosition < _queueLastPos)
                {
                    var dropped = _queueLastPos - live.QueuePosition;
                    var dtSec = Math.Max(1.0, (nowMs - _queueLastDropMs) / 1000.0);
                    var stepRate = Math.Clamp(dropped / dtSec, 0.08, 25.0);
                    _ewmaDropRate = _dropEvents == 0 ? stepRate : 0.45 * stepRate + 0.55 * _ewmaDropRate;
                    _dropEvents++;
                    _queueLastPos = live.QueuePosition;
                    _queueLastDropMs = nowMs;
                }
            }
            return false;
        }

        if (_trackingQueue)
        {
            _trackingQueue = false;
            _ewmaDropRate = 0;
            _dropEvents = 0;
            _queueInitialPos = 0;
            _queueLastPos = 0;
            ClearManualTail();
            _queueEndedAtMs = nowMs;
            var elapsed = (int)Math.Round((nowMs - _queueStartMs) / 1000.0);
            var bj = ToBeijingTime(utcNow);
            if (_queueDestWorldId != 0 && _queueDestWorldId != _queueSourceWorldId)
            {
                var sample = new WorldTravelQueueSample
                {
                    TimestampUtc = utcNow,
                    SourceWorldId = _queueSourceWorldId,
                    DestinationWorldId = _queueDestWorldId,
                    DestinationWorldName = _queueDestWorldName,
                    DestinationGroup = ResolveChinaGroup(_queueDestWorldName),
                    BeijingHour = bj.Hour,
                    IsWeekend = bj.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
                    CrowdScore = _queueStartCrowd,
                    InitialQueuePosition = _queueInitialPos,
                    ActualSeconds = Math.Clamp(elapsed, MinValidSampleSeconds, MaxValidSampleSeconds),
                };
                if (currentWorldId == _queueDestWorldId)
                {
                    if (elapsed is >= MinValidSampleSeconds and <= MaxValidSampleSeconds)
                    {
                        AddSample(sample);
                        learnedSample = sample;
                        return true;
                    }
                }
                else
                {
                    _pendingArrivalWorldId = _queueDestWorldId;
                    _pendingArrivalSample = sample;
                }
            }
        }
        return false;
    }

    internal WorldTravelQueueEstimate Estimate(
        WorldTravelLiveState live,
        uint currentWorldId,
        string currentWorldName,
        uint targetWorldId,
        string targetWorldName,
        int currentNearby,
        long nowMs,
        DateTime utcNow)
    {
        if (currentWorldId == 0) return WorldTravelQueueEstimate.Empty;

        if (live.IsInQueue)
            return EstimateLiveQueue(live, currentWorldName, nowMs);

        if (_manualTailPosition > 0)
        {
            var elapsed = Math.Max(0, (int)((nowMs - _manualTailSetAtMs) / 1000L));
            var remaining = Math.Max(0, _manualTailTotalSeconds - elapsed);
            if (remaining <= 0)
            {
                ClearManualTail();
            }
            else
            {
                var displayRem = remaining >= 20 ? RoundDisplaySeconds(remaining) : remaining;
                var shortDur = FormatShortDuration(displayRem);
                var remainingPos = ComputeRemainingManualTail(remaining);
                var progress = Math.Clamp((float)elapsed / Math.Max(1f, _manualTailTotalSeconds), 0f, 1f);
                var destName = !string.IsNullOrWhiteSpace(_manualTailWorldName)
                    ? _manualTailWorldName
                    : targetWorldName;
                var destGroup = ResolveChinaGroup(destName);
                var destLabel = string.IsNullOrWhiteSpace(destName)
                    ? "跨服队列"
                    : destName + (destGroup.Length > 0 ? $"（{destGroup}）" : string.Empty);
                var low = Math.Max(3, RoundDisplaySeconds((int)Math.Round(remaining * 0.8)));
                var high = Math.Max(low + 5, RoundDisplaySeconds((int)Math.Round(remaining * 1.25)));
                var tip =
                    $"队尾人数估算 → {destLabel}\n" +
                    $"队尾人数：约 {remainingPos} / {_manualTailPosition} 人（约 {_manualTailRate:F1} 人/秒）\n" +
                    $"预计耗时：约 {FormatLongDuration(displayRem)}（已过 {FormatLongDuration(elapsed)}）\n" +
                    $"右键可重输人数或归零";
                return new WorldTravelQueueEstimate(
                    true, WorldTravelQueueLevel.Moderate,
                    $"队尾 {remainingPos} · ~{shortDur}", $"尾{remainingPos} ~{shortDur}", tip,
                    displayRem, low, high, progress, _samples.Count,
                    remainingPos, destName);
            }
        }

        var hasTarget = targetWorldId != 0 && !string.IsNullOrWhiteSpace(targetWorldName);
        if (hasTarget && targetWorldId == currentWorldId)
        {
            var tooltip = $"当前未在跨服排队\n下一站：{targetWorldName}（同服免排队）\n右键可输入队尾人数估算";
            return new WorldTravelQueueEstimate(
                true, WorldTravelQueueLevel.SameWorld,
                "同服 免排队", "免排队", tooltip,
                0, 0, 0, 0f, _samples.Count);
        }

        var idleTip = "当前未在跨服排队（已归零）\n右键可输入队尾人数估算等待时间";
        return new WorldTravelQueueEstimate(
            true, WorldTravelQueueLevel.Smooth,
            "跨服 0s", "0s", idleTip,
            0, 0, 0, 0f, _samples.Count);
    }

    private WorldTravelQueueEstimate EstimateLiveQueue(WorldTravelLiveState live, string currentWorldName, long nowMs)
    {
        var destName = !string.IsNullOrWhiteSpace(live.DestinationWorldName)
            ? live.DestinationWorldName
            : (_queueDestWorldName.Length > 0 ? _queueDestWorldName : "目标服务器");
        var elapsedSec = live.QueueElapsedSeconds > 0
            ? (int)live.QueueElapsedSeconds
            : Math.Max(0, (int)Math.Round((nowMs - _queueStartMs) / 1000.0));

        // Do not short-circuit on IsReady: in FFXIV, ReadyingVisitOtherWorld/IsReady can stay true
        // while the player is still waiting in the cross-world queue.
        var pos = live.QueuePosition;
        var initialPos = Math.Max(_queueInitialPos, pos);
        var progress = initialPos > 0 && pos <= initialPos
            ? Math.Clamp((float)(initialPos - pos) / Math.Max(1f, initialPos), 0.04f, 0.96f)
            : 0f;

        var priorRate = ResolvePriorThroughput(ResolveChinaGroup(destName));
        if (pos == 0)
        {
            if (live.QueueEstimatedWaitSeconds is > 0 and <= 1800)
            {
                var serverRem = Math.Clamp((int)live.QueueEstimatedWaitSeconds, 3, 1800);
                var serverDisplay = serverRem >= 20 ? RoundDisplaySeconds(serverRem) : serverRem;
                var serverLow = Math.Max(2, RoundDisplaySeconds((int)Math.Round(serverRem * 0.8)));
                var serverHigh = Math.Max(serverLow + 5, RoundDisplaySeconds((int)Math.Round(serverRem * 1.25)));
                var serverShort = FormatShortDuration(serverDisplay);
                var serverTip =
                    $"跨服排队实时追踪 → {destName}\n" +
                    $"已等待：{FormatLongDuration(elapsedSec)}\n" +
                    $"预计剩余：约 {FormatLongDuration(serverDisplay)}（区间 {FormatShortDuration(serverLow)}～{FormatShortDuration(serverHigh)}）";
                return new WorldTravelQueueEstimate(
                    true, WorldTravelQueueLevel.Queuing,
                    $"排队中 ~{serverShort}", $"~{serverShort}", serverTip,
                    serverDisplay, serverLow, serverHigh, 0.25f, _samples.Count,
                    0, destName);
            }

            if (_manualTailPosition > 0)
            {
                var manualElapsed = Math.Max(0, (int)((nowMs - _manualTailSetAtMs) / 1000L));
                var manualRem = Math.Max(0, _manualTailTotalSeconds - manualElapsed);
                if (manualRem > 0)
                {
                    var manualDisplay = manualRem >= 20 ? RoundDisplaySeconds(manualRem) : manualRem;
                    var manualRemPos = ComputeRemainingManualTail(manualRem);
                    var manualLow = Math.Max(3, RoundDisplaySeconds((int)Math.Round(manualRem * 0.8)));
                    var manualHigh = Math.Max(manualLow + 5, RoundDisplaySeconds((int)Math.Round(manualRem * 1.25)));
                    var manualShort = FormatShortDuration(manualDisplay);
                    var manualProgress = Math.Clamp((float)manualElapsed / Math.Max(1f, _manualTailTotalSeconds), 0f, 1f);
                    var manualTip =
                        $"跨服排队实时追踪 → {destName}\n" +
                        $"参考队尾：约 {manualRemPos} / {_manualTailPosition} 人（约 {_manualTailRate:F1} 人/秒，已等 {FormatLongDuration(elapsedSec)}）\n" +
                        $"预计剩余：约 {FormatLongDuration(manualDisplay)}（区间 {FormatShortDuration(manualLow)}～{FormatShortDuration(manualHigh)}）";
                    return new WorldTravelQueueEstimate(
                        true, WorldTravelQueueLevel.Queuing,
                        $"排队 尾{manualRemPos} · ~{manualShort}", $"尾{manualRemPos} ~{manualShort}", manualTip,
                        manualDisplay, manualLow, manualHigh, manualProgress, _samples.Count,
                        manualRemPos, destName);
                }
                ClearManualTail();
            }

            var waitedShort = FormatShortDuration(elapsedSec);
            var pendingTip =
                $"跨服排队实时追踪 → {destName}\n" +
                $"已等待：{FormatLongDuration(elapsedSec)}\n" +
                "暂未读到当前排队人数，右键可输入队尾人数估算";
            return new WorldTravelQueueEstimate(
                true, WorldTravelQueueLevel.Queuing,
                $"排队中 · {waitedShort}", $"已等{waitedShort}", pendingTip,
                0, 0, 0, 0f, _samples.Count,
                0, destName);
        }

        // Estimate remaining seconds purely from live queue position, measured drop rate and server estimate.
        double remainingSec;
        string rateText;
        if (_dropEvents > 0 && _ewmaDropRate > 0.01)
        {
            var overallRate = elapsedSec >= 3 && initialPos > pos
                ? Math.Clamp((initialPos - pos) / (double)elapsedSec, 0.08, 25.0)
                : _ewmaDropRate;
            var blendedRate = 0.55 * _ewmaDropRate + 0.45 * overallRate;
            var sinceLastDrop = Math.Max(0.0, (nowMs - _queueLastDropMs) / 1000.0);
            var rateRemaining = Math.Max(3.0, pos / blendedRate - Math.Min(sinceLastDrop, 12.0));
            if (live.QueueEstimatedWaitSeconds is > 0 and <= 1800)
            {
                var trustRate = Math.Clamp(0.45 + _dropEvents * 0.15, 0.50, 0.85);
                remainingSec = rateRemaining * trustRate + live.QueueEstimatedWaitSeconds * (1.0 - trustRate);
            }
            else
            {
                remainingSec = rateRemaining;
            }
            rateText = $"约 {blendedRate:F1} 人/秒（动态追踪）";
        }
        else
        {
            var posEstimate = pos / priorRate + 5.0;
            remainingSec = live.QueueEstimatedWaitSeconds is > 0 and <= 1800
                ? 0.55 * live.QueueEstimatedWaitSeconds + 0.45 * posEstimate
                : posEstimate;
            rateText = $"先验约 {priorRate:F1} 人/秒";
        }

        var remInt = Math.Clamp((int)Math.Round(remainingSec), 3, 1800);
        var low = Math.Max(2, RoundDisplaySeconds((int)Math.Round(remInt * 0.8)));
        var high = Math.Max(low + 5, RoundDisplaySeconds((int)Math.Round(remInt * 1.25)));
        var displayRem = remInt >= 20 ? RoundDisplaySeconds(remInt) : remInt;
        var shortDur = FormatShortDuration(displayRem);

        var chipText = $"排队 #{pos} · ~{shortDur}";
        var compactText = $"#{pos} ~{shortDur}";

        var tooltip =
            $"跨服排队实时追踪 → {destName}\n" +
            $"当前排队：{pos} 人（已等 {FormatLongDuration(elapsedSec)}，{rateText}）\n" +
            $"预计完成：约 {FormatLongDuration(displayRem)}（区间 {FormatShortDuration(low)}～{FormatShortDuration(high)}）";

        return new WorldTravelQueueEstimate(
            true, WorldTravelQueueLevel.Queuing,
            chipText, compactText, tooltip,
            displayRem, low, high, progress, _samples.Count,
            (int)pos, destName);
    }

    private int ComputeRemainingManualTail(int remainingSeconds) =>
        Math.Clamp((int)Math.Ceiling(_manualTailPosition * (remainingSeconds / (double)Math.Max(1, _manualTailTotalSeconds))), 1, _manualTailPosition);

    internal static string FormatMacroWait(int seconds)
    {
        if (seconds <= 0) return "即将完成";
        if (seconds < 60) return $"{seconds}秒";
        return $"{(int)Math.Ceiling(seconds / 60.0)}分钟";
    }

    internal static string RenderQueueShout(string template, WorldTravelQueueEstimate est)
    {
        var raw = string.IsNullOrWhiteSpace(template)
            ? HuntPointMacroSettings.DefaultQueueShoutMacro
            : template;
        // Cap public shout text at 50+ to match the game's visible queue limit while keeping the ETA from the real count.
        var countText = est.QueuePosition > 50 ? "50以上"
            : est.QueuePosition > 0 ? est.QueuePosition.ToString() : "未知";
        var timeText = FormatMacroWait(est.EstimatedSeconds);
        var worldText = string.IsNullOrWhiteSpace(est.DestinationWorld) ? "目标服务器" : est.DestinationWorld;
        return raw
            .Replace("<人数>", countText, StringComparison.Ordinal)
            .Replace("<时间>", timeText, StringComparison.Ordinal)
            .Replace("<目标服>", worldText, StringComparison.Ordinal);
    }

    internal static int ComputePriorSeconds(
        int effectiveCrowd,
        string sourceGroup,
        string destGroup,
        string destWorldName,
        DateTime beijingNow,
        out string timeLabel,
        out string dcLabel,
        out double crowdQueueSeconds)
    {
        // Base handshake + loading time when there is zero queue (~11s).
        const double baseTransferSeconds = 11.0;

        // Nonlinear crowd curve accounting for FFXIV's ~100-player object rendering cap.
        crowdQueueSeconds = effectiveCrowd switch
        {
            <= 10 => effectiveCrowd * 0.25,
            <= 35 => 2.5 + (effectiveCrowd - 10) * 0.72,
            <= 70 => 20.5 + (effectiveCrowd - 35) * 1.35,
            <= 100 => 67.75 + (effectiveCrowd - 70) * 1.95,
            _ => 126.25 + (effectiveCrowd - 100) * 2.2,
        };

        var timeFactor = ResolveBeijingTimeFactor(beijingNow, out timeLabel);
        var dcFactor = ResolveDataCenterFactor(destGroup, destWorldName, out dcLabel);
        var crossDcFactor = sourceGroup.Length > 0 && destGroup.Length > 0 && sourceGroup != destGroup ? 1.08 : 1.0;

        // Even with 0 nearby players locally (e.g. just landed in an empty zone), prime-time big DCs still have light baseline wait.
        var ambientWait = Math.Max(0.0, (timeFactor * dcFactor - 0.85) * 14.0);
        var total = baseTransferSeconds + (crowdQueueSeconds + ambientWait) * timeFactor * dcFactor * crossDcFactor;
        return Math.Clamp((int)Math.Round(total), 10, 420);
    }

    private void AddSample(WorldTravelQueueSample sample)
    {
        _samples.Add(sample);
        if (_samples.Count > MaxSamples)
            _samples.RemoveRange(0, _samples.Count - MaxSamples);
    }

    private void PruneCrowd(long nowMs)
    {
        var cutoff = nowMs - PeakWindowMs;
        var removeCount = 0;
        while (removeCount < _crowdHistory.Count && _crowdHistory[removeCount].TimeMs < cutoff)
            removeCount++;
        if (removeCount > 0) _crowdHistory.RemoveRange(0, removeCount);
    }

    private static double ResolveBeijingTimeFactor(DateTime bj, out string label)
    {
        var h = bj.Hour;
        var weekend = bj.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        double f;
        if (h is >= 2 and <= 7) { f = 0.65; label = "凌晨低谷"; }
        else if (h is >= 8 and <= 11) { f = 0.85; label = "上午平缓"; }
        else if (h is >= 12 and <= 13) { f = 1.05; label = "午间小峰"; }
        else if (h is >= 14 and <= 18) { f = 1.00; label = "下午常规"; }
        else if (h is >= 20 and <= 22) { f = 1.42; label = "晚间S车黄金档"; }
        else if (h is 19 or 23) { f = 1.28; label = "晚间高峰"; }
        else { f = 0.92; label = "深夜过渡"; }

        if (weekend && h is >= 13 and <= 23)
        {
            f *= 1.12;
            label += "(周末)";
        }
        return f;
    }

    private static double ResolveDataCenterFactor(string group, string worldName, out string dcLabel)
    {
        dcLabel = group;
        var baseFactor = group switch
        {
            "陆行鸟" => 1.16,
            "猫小胖" => 1.14,
            "莫古力" => 1.02,
            "豆豆柴" => 0.85,
            _ => 1.00,
        };
        if (worldName is "拉诺西亚" or "幻影群岛" or "红玉海" or "晨曦王座" or "紫水栈桥" or "海猫茶屋" or "摩杜纳" or "白银乡" or "旅人栈桥")
            baseFactor += 0.06;
        return baseFactor;
    }

    private static double ResolvePriorThroughput(string group) => group switch
    {
        "陆行鸟" => 1.05,
        "猫小胖" => 1.10,
        "莫古力" => 1.25,
        "豆豆柴" => 1.55,
        _ => 1.20,
    };

    internal static string ResolveChinaGroup(string worldName) => CnWorldCatalog.ResolveDataCenter(worldName);

    internal static DateTime ToBeijingTime(DateTime utcNow) => utcNow.Kind == DateTimeKind.Utc
        ? utcNow.AddHours(8)
        : utcNow.ToUniversalTime().AddHours(8);

    internal static int RoundDisplaySeconds(int seconds)
    {
        if (seconds <= 15) return Math.Max(5, seconds);
        if (seconds < 120) return (int)(Math.Round(seconds / 5.0) * 5);
        return (int)(Math.Round(seconds / 10.0) * 10);
    }

    internal static string FormatShortDuration(int seconds)
    {
        if (seconds <= 0) return "0s";
        if (seconds < 60) return $"{seconds}s";
        var mins = seconds / 60;
        var rem = seconds % 60;
        return rem == 0 ? $"{mins}m" : $"{mins}m{rem:00}s";
    }

    internal static string FormatLongDuration(int seconds)
    {
        if (seconds <= 0) return "0 秒";
        if (seconds < 60) return $"{seconds} 秒";
        var mins = seconds / 60;
        var rem = seconds % 60;
        return rem == 0 ? $"{mins} 分钟" : $"{mins} 分 {rem} 秒";
    }
}
