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
    int SampleCount)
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

    internal WorldTravelQueueModel(List<WorldTravelQueueSample> samples)
    {
        _samples = samples;
    }

    internal int SampleCount => _samples.Count;

    internal void ClearSamples() => _samples.Clear();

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

        var (current, peak, effCrowd) = GetCrowdMetrics(Math.Max(0, currentNearby), nowMs);
        var hasTarget = targetWorldId != 0 && !string.IsNullOrWhiteSpace(targetWorldName);
        if (hasTarget && targetWorldId == currentWorldId)
        {
            var tooltip = $"跨服排队智能估算\n" +
                $"下一站：{targetWorldName}（同服免排队）";
            return new WorldTravelQueueEstimate(
                true, WorldTravelQueueLevel.SameWorld,
                "同服 免排队", "免排队", tooltip,
                0, 0, 0, 0f, _samples.Count);
        }

        var bj = ToBeijingTime(utcNow);
        var srcGroup = ResolveChinaGroup(currentWorldName);
        var dstName = hasTarget ? targetWorldName : currentWorldName;
        var dstGroup = ResolveChinaGroup(dstName);

        var prior = ComputePriorSeconds(effCrowd, srcGroup, dstGroup, dstName, bj,
            out var timeLabel, out var dcLabel, out var crowdBase);
        var calibrated = ApplyCalibration(prior, effCrowd, targetWorldId, dstGroup, bj, utcNow,
            out var blendWeight, out var matchedCount);

        var est = Math.Clamp((int)Math.Round(calibrated), 10, 480);
        var spread = blendWeight >= 0.45 ? 0.22 : blendWeight >= 0.2 ? 0.28 : 0.34;
        var low = Math.Max(8, RoundDisplaySeconds((int)Math.Round(est * (1.0 - spread))));
        var high = Math.Max(low + 5, RoundDisplaySeconds((int)Math.Round(est * (1.0 + spread))));
        var displayEst = RoundDisplaySeconds(est);

        var level = displayEst < 25
            ? WorldTravelQueueLevel.Smooth
            : displayEst < 60
                ? WorldTravelQueueLevel.Moderate
                : WorldTravelQueueLevel.Busy;

        var shortDur = FormatShortDuration(displayEst);
        var chipText = $"跨服 ~{shortDur}";
        var compactText = $"~{shortDur}";

        var targetDesc = hasTarget
            ? $"目标：{targetWorldName}" + (dstGroup.Length > 0 ? $"（{dstGroup}）" : string.Empty)
            : $"当前大区：{(dcLabel.Length > 0 ? dcLabel : "国服")}常规跨服";

        var tooltipText =
            $"跨服排队智能估算\n" +
            $"{targetDesc}\n" +
            $"预计耗时：约 {FormatLongDuration(displayEst)}（区间 {FormatShortDuration(low)}～{FormatShortDuration(high)}）";

        return new WorldTravelQueueEstimate(
            true, level, chipText, compactText, tooltipText,
            displayEst, low, high, 0f, _samples.Count);
    }

    private WorldTravelQueueEstimate EstimateLiveQueue(WorldTravelLiveState live, string currentWorldName, long nowMs)
    {
        var destName = !string.IsNullOrWhiteSpace(live.DestinationWorldName)
            ? live.DestinationWorldName
            : (_queueDestWorldName.Length > 0 ? _queueDestWorldName : "目标服务器");
        var elapsedSec = live.QueueElapsedSeconds > 0
            ? (int)live.QueueElapsedSeconds
            : Math.Max(0, (int)Math.Round((nowMs - _queueStartMs) / 1000.0));

        if (live.IsReady)
        {
            var tip = $"跨服排队实时追踪\n" +
                $"状态：已排到 → {destName}（准备切服）\n" +
                $"已等待：{FormatLongDuration(elapsedSec)}";
            return new WorldTravelQueueEstimate(
                true, WorldTravelQueueLevel.Ready,
                "跨服 就绪", "就绪", tip,
                0, 0, 0, 1f, _samples.Count);
        }

        var pos = live.QueuePosition;
        var initialPos = Math.Max(_queueInitialPos, pos);
        var progress = initialPos > 0 && pos <= initialPos
            ? Math.Clamp((float)(initialPos - pos) / Math.Max(1f, initialPos), 0.04f, 0.96f)
            : Math.Clamp(elapsedSec / Math.Max(15f, _preQueuePriorSeconds), 0.05f, 0.90f);

        // Estimate remaining seconds via batch EWMA + overall rate + game server estimate + prior.
        var priorRate = ResolvePriorThroughput(ResolveChinaGroup(destName));
        double remainingSec;
        string rateText;

        if (pos == 0)
        {
            var baseLeft = live.QueueEstimatedWaitSeconds is > 0 and <= 1800
                ? (int)live.QueueEstimatedWaitSeconds
                : Math.Max(6, _preQueuePriorSeconds - elapsedSec);
            remainingSec = Math.Max(4, baseLeft);
            rateText = "等待服务端分配位次";
        }
        else if (_dropEvents > 0 && _ewmaDropRate > 0.01)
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
            var posEstimate = pos / priorRate + 8.0;
            if (live.QueueEstimatedWaitSeconds is > 0 and <= 1800)
                remainingSec = 0.55 * live.QueueEstimatedWaitSeconds + 0.45 * posEstimate;
            else
                remainingSec = 0.70 * posEstimate + 0.30 * Math.Max(8, _preQueuePriorSeconds - elapsedSec);
            rateText = $"先验估算约 {priorRate:F1} 人/秒";
        }

        var remInt = Math.Clamp((int)Math.Round(remainingSec), 3, 900);
        var low = Math.Max(2, RoundDisplaySeconds((int)Math.Round(remInt * 0.8)));
        var high = Math.Max(low + 5, RoundDisplaySeconds((int)Math.Round(remInt * 1.25)));
        var displayRem = remInt >= 20 ? RoundDisplaySeconds(remInt) : remInt;
        var shortDur = FormatShortDuration(displayRem);

        var chipText = pos > 0 ? $"排队 #{pos} · ~{shortDur}" : $"排队中 ~{shortDur}";
        var compactText = pos > 0 ? $"#{pos} ~{shortDur}" : $"~{shortDur}";

        var tooltip =
            $"跨服排队实时追踪 → {destName}\n" +
            (pos > 0 ? $"当前排位：第 {pos} 位（已等 {FormatLongDuration(elapsedSec)}）\n" : $"已等待：{FormatLongDuration(elapsedSec)}\n") +
            $"预计剩余：约 {FormatLongDuration(displayRem)}（区间 {FormatShortDuration(low)}～{FormatShortDuration(high)}）";

        return new WorldTravelQueueEstimate(
            true, WorldTravelQueueLevel.Queuing,
            chipText, compactText, tooltip,
            displayRem, low, high, progress, _samples.Count);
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

    private double ApplyCalibration(
        int priorSeconds,
        int effectiveCrowd,
        uint targetWorldId,
        string destGroup,
        DateTime beijingNow,
        DateTime utcNow,
        out double blendWeight,
        out int matchedCount)
    {
        blendWeight = 0;
        matchedCount = 0;
        if (_samples.Count == 0) return priorSeconds;

        double weightedLogRatioSum = 0;
        double weightSum = 0;

        foreach (var s in _samples)
        {
            if (s.ActualSeconds < MinValidSampleSeconds || s.ActualSeconds > MaxValidSampleSeconds) continue;
            var sampleTime = new DateTime(2026, 1, s.IsWeekend ? 3 : 5, Math.Clamp(s.BeijingHour, 0, 23), 0, 0);
            var samplePrior = ComputePriorSeconds(s.CrowdScore, string.Empty, s.DestinationGroup, s.DestinationWorldName,
                sampleTime, out _, out _, out _);
            if (samplePrior <= 0) continue;

            // Kernel similarity across crowd, hour-of-day (circular), DC/world match, and recency.
            var crowdDiff = (effectiveCrowd - s.CrowdScore) / 28.0;
            var crowdSim = Math.Exp(-0.5 * crowdDiff * crowdDiff);

            var rawHourDiff = Math.Abs(beijingNow.Hour - s.BeijingHour);
            var hourDiff = Math.Min(rawHourDiff, 24 - rawHourDiff) / 3.5;
            var hourSim = Math.Exp(-0.5 * hourDiff * hourDiff);

            var worldBoost = targetWorldId != 0 && s.DestinationWorldId == targetWorldId ? 1.6
                : destGroup.Length > 0 && s.DestinationGroup == destGroup ? 1.25 : 0.85;

            var ageDays = Math.Max(0.0, (utcNow - s.TimestampUtc).TotalDays);
            var recency = Math.Exp(-ageDays / 21.0);

            var w = crowdSim * hourSim * worldBoost * recency;
            if (w < 0.05) continue;

            var ratio = Math.Clamp(s.ActualSeconds / (double)samplePrior, 0.35, 3.2);
            weightedLogRatioSum += w * Math.Log(ratio);
            weightSum += w;
            matchedCount++;
        }

        if (weightSum < 0.05) return priorSeconds;

        // Bayesian shrinkage: smoothly ramps from prior to locally calibrated multiplier (cap 0.78).
        blendWeight = Math.Min(0.78, weightSum / (weightSum + 3.0));
        var calibratedMultiplier = Math.Exp(weightedLogRatioSum / weightSum);
        return priorSeconds * (1.0 - blendWeight + blendWeight * calibratedMultiplier);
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
