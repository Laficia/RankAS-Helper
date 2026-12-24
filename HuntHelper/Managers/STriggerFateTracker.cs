using System;
using System.Collections.Generic;
using System.Linq;
using HuntHelper.Utilities;

namespace HuntHelper.Managers;

public enum ObservedFateKind { Preparing, Running, Ended, Failed }

public readonly record struct ObservedFateEntry(
    uint FateId,
    string Name,
    byte Level,
    byte Progress,
    int StartTimeEpoch,
    ObservedFateKind Kind);

public sealed record STriggerFateSummary(
    bool TargetActive,
    string TargetStatus,
    IReadOnlyList<string> ActiveMutexNames,
    int PlaceholderLevelCount,
    string LastOutcome,
    bool? LastSuccess);

public sealed record STriggerNoFailSummary(
    DateTimeOffset StartedAt,
    TimeSpan Elapsed,
    TimeSpan Remaining,
    string LastFailedText,
    int ActiveFateCount);

/// <summary>
/// Pure-logic FATE tracker for chain S-rank spawns (Senmurv 831, Sansheya 1862),
/// previous-outcome spawns (Orghana 1259), and Nunyunuwi's 1-hour no-fail timer (146).
/// </summary>
public sealed class STriggerFateTracker
{
    private readonly Dictionary<STriggerScope, HashSet<(uint FateId, int StartEpoch)>> _seenActive = new();
    private readonly Dictionary<STriggerScope, HashSet<(uint FateId, int StartEpoch)>> _resolved = new();
    private readonly Dictionary<STriggerScope, (string Text, bool? Success)> _lastOutcome = new();
    private readonly Dictionary<STriggerScope, (DateTimeOffset StartedAt, string LastFailed)> _noFailState = new();
    private readonly Dictionary<STriggerScope, Dictionary<(uint FateId, int StartEpoch), ObservedFateEntry>> _preparingWatch = new();

    public STriggerFateSummary UpdateFateWatch(
        STriggerScope scope,
        STriggerZoneDef zone,
        IReadOnlyList<ObservedFateEntry> fates,
        STriggerCounterStore store)
    {
        if (zone.FateWatch is not { } watch)
            return new(false, "", [], 0, "", null);

        if (!_seenActive.TryGetValue(scope, out var seen))
            _seenActive[scope] = seen = new();
        if (!_resolved.TryGetValue(scope, out var done))
            _resolved[scope] = done = new();

        var targetActive = false;
        var targetStatus = "未刷新";
        var mutexNames = new List<string>();
        var placeholderCount = 0;
        var chainRule = zone.RuleList.FirstOrDefault(r => r.Kind == STriggerEventKind.FateChain && r.Subject == watch.FateId);

        for (var i = 0; i < fates.Count; i++)
        {
            var f = fates[i];
            if (f.FateId == watch.FateId)
            {
                var instKey = (f.FateId, f.StartTimeEpoch);
                if (f.Kind is ObservedFateKind.Preparing or ObservedFateKind.Running)
                {
                    targetActive = true;
                    targetStatus = f.Kind == ObservedFateKind.Preparing ? "准备中" : $"进行中 {f.Progress}%";
                    seen.Add(instKey);
                }
                else if (f.Kind == ObservedFateKind.Ended)
                {
                    if ((seen.Contains(instKey) || f.Progress >= 100) && done.Add(instKey))
                    {
                        if (chainRule != null)
                        {
                            store.Adjust(scope, chainRule.Key, 1);
                            _lastOutcome[scope] = ("完成 +1", true);
                        }
                        else
                        {
                            _lastOutcome[scope] = ("上次已完成 ✓", true);
                        }
                    }
                    targetStatus = "刚完成";
                }
                else if (f.Kind == ObservedFateKind.Failed)
                {
                    if ((seen.Contains(instKey) || !done.Contains(instKey)) && done.Add(instKey))
                    {
                        if (chainRule != null)
                        {
                            store.ResetKey(scope, chainRule.Key);
                            _lastOutcome[scope] = ("失败 · 连次已归零", false);
                        }
                        else
                        {
                            _lastOutcome[scope] = ("上次失败 ✗", false);
                        }
                    }
                    targetStatus = "刚失败";
                }
            }

            if (watch.MutexFateIds.Contains(f.FateId) && f.Kind is ObservedFateKind.Preparing or ObservedFateKind.Running)
                mutexNames.Add(string.IsNullOrWhiteSpace(f.Name) ? $"#{f.FateId}" : f.Name);

            if (watch.PlaceholderLevel > 0 && f.Level == watch.PlaceholderLevel &&
                !watch.ExcludedIds.Contains(f.FateId) && f.Kind is ObservedFateKind.Preparing or ObservedFateKind.Running)
            {
                placeholderCount++;
            }
        }

        _lastOutcome.TryGetValue(scope, out var last);
        return new(targetActive, targetStatus, mutexNames, placeholderCount, last.Text ?? "", last.Success);
    }

    public STriggerNoFailSummary UpdateNoFailHour(
        STriggerScope scope,
        IReadOnlyList<ObservedFateEntry> fates,
        DateTimeOffset now)
    {
        if (!_noFailState.TryGetValue(scope, out var state))
        {
            state = (now, "");
            _noFailState[scope] = state;
        }
        if (!_preparingWatch.TryGetValue(scope, out var prep))
            _preparingWatch[scope] = prep = new();

        var liveKeys = new HashSet<(uint, int)>();
        var activeCount = 0;
        for (var i = 0; i < fates.Count; i++)
        {
            var f = fates[i];
            var k = (f.FateId, f.StartTimeEpoch);
            if (f.Kind is ObservedFateKind.Preparing or ObservedFateKind.Running)
            {
                liveKeys.Add(k);
                activeCount++;
                if (f.Kind == ObservedFateKind.Preparing) prep[k] = f;
                else prep.Remove(k);
            }
            else if (f.Kind == ObservedFateKind.Ended)
            {
                prep.Remove(k);
            }
            else if (f.Kind == ObservedFateKind.Failed)
            {
                prep.Remove(k);
                state = (now, $"失败：{f.Name} ({now.ToLocalTime():HH:mm:ss})");
                _noFailState[scope] = state;
            }
        }

        // Preparing FATEs that vanished without becoming Running/Ended count as timed-out failures.
        var vanished = prep.Keys.Where(k => !liveKeys.Contains(k)).ToList();
        foreach (var vk in vanished)
        {
            var old = prep[vk];
            prep.Remove(vk);
            if (fates.Any(f => f.FateId == vk.FateId && f.StartTimeEpoch == vk.StartEpoch && f.Kind == ObservedFateKind.Ended))
                continue;
            state = (now, $"超时未开：{old.Name} ({now.ToLocalTime():HH:mm:ss})");
            _noFailState[scope] = state;
        }

        var elapsed = now - state.StartedAt;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        var rem = TimeSpan.FromHours(1) - elapsed;
        if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
        return new(state.StartedAt, elapsed, rem, state.LastFailed, activeCount);
    }

    public void ResetNoFail(STriggerScope scope, DateTimeOffset now)
    {
        _noFailState[scope] = (now, "");
        _preparingWatch.Remove(scope);
    }

    public void ResetTerritoryWorld(string worldName, uint territoryId)
    {
        foreach (var k in _lastOutcome.Keys.Where(s => s.World == worldName && s.TerritoryId == territoryId).ToList())
            _lastOutcome.Remove(k);
        foreach (var k in _noFailState.Keys.Where(s => s.World == worldName && s.TerritoryId == territoryId).ToList())
            _noFailState.Remove(k);
        foreach (var k in _preparingWatch.Keys.Where(s => s.World == worldName && s.TerritoryId == territoryId).ToList())
            _preparingWatch.Remove(k);
    }
}
