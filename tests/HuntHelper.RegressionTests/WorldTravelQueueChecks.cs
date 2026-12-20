using HuntHelper.Utilities;

internal static class WorldTravelQueueChecks
{
    public static readonly (string Name, Action Run)[] Tests =
    [
        ("Same-world next S station reports zero-wait immediate transfer", SameWorldImmediate),
        ("Idle cross-world state stays at zero instead of guessing without an active queue", IdleZeroWithoutGuess),
        ("Live queue EWMA tracks batch releases, resets to zero on cancel, and learns on arrival", LiveQueueBatchCancelAndLearning),
        ("Manual tail position estimates remaining time, counts down, and clears cleanly to zero", ManualTailEstimateAndReset),
    ];

    private static void SameWorldImmediate()
    {
        var model = new WorldTravelQueueModel([]);
        var utc = new DateTime(2026, 12, 19, 13, 0, 0, DateTimeKind.Utc);
        var est = model.Estimate(default, 1177, "海猫茶屋", 1177, "海猫茶屋", 85, 10_000, utc);
        if (!est.Available || est.Level != WorldTravelQueueLevel.SameWorld || est.EstimatedSeconds != 0 ||
            !est.ChipText.Contains("免排队"))
            throw new Exception($"Unexpected same-world estimate: {est}");
    }

    private static void IdleZeroWithoutGuess()
    {
        var model = new WorldTravelQueueModel([]);
        var utc = new DateTime(2026, 12, 19, 13, 0, 0, DateTimeKind.Utc);
        model.RecordCrowd(95, 10_000);
        var idle = model.Estimate(default, 1177, "海猫茶屋", 1042, "拉诺西亚", 95, 12_000, utc);
        if (!idle.Available || idle.EstimatedSeconds != 0 || idle.ChipText != "跨服 0s" || idle.Level != WorldTravelQueueLevel.Smooth)
            throw new Exception($"Expected idle zero estimate without guessing, got: {idle}");
        if (idle.Tooltip.Contains("车头建议") || idle.Tooltip.Contains("依据：") || idle.Tooltip.Contains("自学习校准"))
            throw new Exception($"Trimmed tooltip lines must not appear: {idle.Tooltip}");
    }

    private static void LiveQueueBatchCancelAndLearning()
    {
        var samples = new List<WorldTravelQueueSample>();
        var model = new WorldTravelQueueModel(samples);
        var utc = new DateTime(2026, 12, 19, 13, 0, 0, DateTimeKind.Utc);

        // Enter queue at position #60, then release in 20-player batches every 12 seconds.
        var q0 = new WorldTravelLiveState(true, false, 1106, "静语庄园", 60, 0, 0);
        model.UpdateLiveState(q0, 1177, "海猫茶屋", 45, 10_000, utc, out _);
        var q1 = new WorldTravelLiveState(true, false, 1106, "静语庄园", 40, 12, 0);
        model.UpdateLiveState(q1, 1177, "海猫茶屋", 45, 22_000, utc, out _);
        var mid = model.Estimate(q1, 1177, "海猫茶屋", 1106, "静语庄园", 45, 22_000, utc);
        if (mid.Level != WorldTravelQueueLevel.Queuing || !mid.ChipText.Contains("#40") || mid.QueueProgress <= 0.25f)
            throw new Exception($"Live queue estimate mismatch: {mid}");

        // Cancel queue while staying on origin world -> immediately returns to 0s.
        model.UpdateLiveState(default, 1177, "海猫茶屋", 45, 25_000, utc, out var cancelledSample);
        var afterCancel = model.Estimate(default, 1177, "海猫茶屋", 1106, "静语庄园", 45, 25_000, utc);
        if (cancelledSample != null || afterCancel.EstimatedSeconds != 0 || afterCancel.ChipText != "跨服 0s")
            throw new Exception($"Cancelling queue must reset estimate to zero: {afterCancel}");

        // Restart queue and complete arrival on destination world 1106 -> learns sample.
        model.UpdateLiveState(q0, 1177, "海猫茶屋", 45, 30_000, utc, out _);
        var ready = new WorldTravelLiveState(true, true, 1106, "静语庄园", 0, 36, 0);
        model.UpdateLiveState(ready, 1177, "海猫茶屋", 45, 66_000, utc, out _);
        var readyEst = model.Estimate(ready, 1177, "海猫茶屋", 1106, "静语庄园", 45, 66_000, utc);
        if (readyEst.Level != WorldTravelQueueLevel.Ready || readyEst.QueueProgress < 0.99f)
            throw new Exception($"Ready queue state mismatch: {readyEst}");

        model.UpdateLiveState(default, 1177, "海猫茶屋", 10, 68_000, utc, out var pending);
        if (pending != null || samples.Count != 0) throw new Exception("Should wait for arrival confirmation before learning");
        var saved = model.UpdateLiveState(default, 1106, "静语庄园", 10, 72_000, utc, out var learned);
        if (!saved || learned == null || samples.Count != 1 || learned.ActualSeconds != 42 || learned.DestinationWorldId != 1106)
            throw new Exception($"Arrival sample not learned properly: saved={saved} count={samples.Count} sec={learned?.ActualSeconds}");

        model.ClearSamples();
        if (model.SampleCount != 0) throw new Exception("ClearSamples failed");
    }

    private static void ManualTailEstimateAndReset()
    {
        var model = new WorldTravelQueueModel([]);
        var utc = new DateTime(2026, 12, 19, 13, 0, 0, DateTimeKind.Utc);
        model.SetManualTailPosition(120, 1173, "宇宙和音", 10_000);
        var start = model.Estimate(default, 1177, "海猫茶屋", 1173, "宇宙和音", 0, 10_000, utc);
        if (start.Level != WorldTravelQueueLevel.Moderate || start.EstimatedSeconds < 60 || !start.ChipText.Contains("队尾 120"))
            throw new Exception($"Manual tail start estimate unexpected: {start}");

        var later = model.Estimate(default, 1177, "海猫茶屋", 1173, "宇宙和音", 0, 40_000, utc);
        if (later.EstimatedSeconds >= start.EstimatedSeconds || later.QueueProgress <= 0f)
            throw new Exception($"Manual tail should count down over time: start={start.EstimatedSeconds} later={later.EstimatedSeconds}");

        // Clear manually -> resets immediately to zero.
        model.ClearManualTail();
        var cleared = model.Estimate(default, 1177, "海猫茶屋", 1173, "宇宙和音", 0, 41_000, utc);
        if (cleared.EstimatedSeconds != 0 || cleared.ChipText != "跨服 0s")
            throw new Exception($"Manual tail clear must return to zero: {cleared}");

        // Entering a real queue clears any lingering manual tail position.
        model.SetManualTailPosition(80, 1173, "宇宙和音", 50_000);
        model.UpdateLiveState(new WorldTravelLiveState(true, false, 1173, "宇宙和音", 30, 0, 0), 1177, "海猫茶屋", 20, 52_000, utc, out _);
        if (model.ManualTailPosition != 0) throw new Exception("Live queue should supersede manual tail estimate");
    }
}
