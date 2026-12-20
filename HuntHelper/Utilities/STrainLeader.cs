using HuntHelper.Gui.Native;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace HuntHelper.Utilities;

// One session per S train, shared by both presentations. Transient state belongs to the
// actual record, so a replacement imported at the same location cannot inherit its timer.
internal sealed class STrainLeader(TrainManager manager, HuntTrainSettings settings, HuntPointMacroManager? macros = null)
{
    private sealed record Schedule(int Minute, DateTimeOffset Due, bool Local, bool Countdown);
    private sealed record LastAction(HuntTrainMob Stop, bool WasDead, DateTime? SonarKill, Schedule? Time);
    // One time per station. Only the conductor can change it or make the station undecided again.
    private readonly Dictionary<HuntTrainMob, Schedule> times = new();
    internal Func<HuntTrainMob, (bool CanThank, string Preview)>? ThanksState { get; set; }
    private (string Template, uint World, bool Filter, int Revision) lastMacro;
    private bool lastCurrentPreRecorded, lastNextPreRecorded;
    private List<HuntTrainMob> rows = new();
    private uint[] worldOrder = [];
    private long revision = -1, generation;
    private HuntTrainMob? current, next;
    private int dead;
    private LastAction? undo;
    private string feedback = "";
    private DateTimeOffset clearAt;
    private TrainLeaderView? cached;
    private long lastSecond, lastRemaining;
    private static readonly TrainLeaderView Off = new(false, "", "", "", "", "", "", false, "", false);

    internal string CurrentKey { get; private set; } = "";
    internal HuntTrainMob? Current => current;
    internal HuntTrainMob? Next => next;
    internal bool Enabled => settings.STrainLeaderEnabled;
    private Schedule? CurrentTime => current == null ? null : times.GetValueOrDefault(current);
    internal string Input => CurrentTime is { } time ? ClockText(time.Minute) : "";
    internal bool LocalInput => CurrentTime?.Local == true;
    internal bool CountdownInput => CurrentTime?.Countdown == true;

    internal void Refresh() => Refresh(current);

    private void Refresh(HuntTrainMob? holdIfDead)
    {
        var order = settings.HuntTrainWorldTabOrder;
        if (revision != manager.RecordsRevision || !order.SequenceEqual(worldOrder))
        {
            revision = manager.RecordsRevision;
            worldOrder = order.ToArray();
            var updated = manager.GetAllTrainRecords(order);
            // A stale undo must not restore the wrong position after a reorder,
            // cleanup or replacement. Appending new stops leaves the old slots valid.
            if (undo != null && !rows.SequenceEqual(updated.Take(rows.Count)))
            {
                undo = null;
                feedback = "";
            }
            rows = updated;
            foreach (var m in times.Keys.Where(m => !rows.Contains(m)).ToArray()) times.Remove(m);
            cached = null;
        }

        // Health is independent of progress. Keep the exact current record after a
        // death until the leader advances. A newly imported copy is a different stop.
        HuntTrainMob? first = holdIfDead is { Dead: true } && rows.Contains(holdIfDead) ? holdIfDead : null;
        HuntTrainMob? second = null;
        int killed = 0;
        foreach (var row in rows)
        {
            if (row.Dead)
            {
                killed++;
                if (row != first && times.Remove(row)) cached = null;
                continue;
            }
            if (first == null) first = row;
            else second ??= row;
        }
        if (undo != null && (!undo.Stop.Dead || undo.Stop.SonarKilledUtc != undo.SonarKill))
        {
            undo = null;
            feedback = "";
            cached = null;
        }
        if (current != first || next != second)
        {
            // A press or queued coordinate macro must not silently switch either station.
            current = first;
            next = second;
            CurrentKey = first == null ? "" : (++generation).ToString(CultureInfo.InvariantCulture);
            cached = null;
        }
        if (killed != dead) cached = null;
        dead = killed;
    }

    internal TrainLeaderView View(DateTimeOffset now, bool canSend)
    {
        if (!Enabled) return Off;
        Refresh();
        var second = now.ToUnixTimeSeconds();
        var time = CurrentTime;
        // ET minute boundaries can land between real-world seconds. Do not show zero early.
        long remaining = time == null ? 0 : Math.Max(0, (long)Math.Ceiling((time.Due - now).TotalSeconds));
        var canReport = canSend && current is { Dead: false };
        var macro = macros?.SPreviewKey ?? default;
        var thanks = current is { TriggerWorldID: > 0 } && ThanksState != null ? ThanksState(current) : (CanThank: false, Preview: "");
        var currentPreRecorded = current?.IsEffectivelyPreRecordedPoint == true;
        var nextPreRecorded = next?.IsEffectivelyPreRecordedPoint == true;
        if (cached != null && lastSecond == second && lastRemaining == remaining && lastMacro == macro &&
            lastCurrentPreRecorded == currentPreRecorded && lastNextPreRecorded == nextPreRecorded &&
            cached.CanReport == canReport && cached.CanThank == (canSend && thanks.CanThank) &&
            cached.ThanksPreview == thanks.Preview)
            return cached;
        lastMacro = macro;
        lastCurrentPreRecorded = currentPreRecorded;
        lastNextPreRecorded = nextPreRecorded;
        lastSecond = second;
        lastRemaining = remaining;
        var clock = "设置开怪时间";
        var count = current == null ? "已结束" : "未定";
        if (time != null)
        {
            var local = LocalText(time.Due, now);
            clock = time.Local ? $"LT {local}" : $"ET {ClockText(time.Minute)} → 本地 {local}";
            // ET cycles in 70 minutes. Local targets can be nearly a full day away.
            count = time.Local && remaining >= 3600
                ? FormattableString.Invariant($"{remaining / 3600:00}:{remaining / 60 % 60:00}:{remaining % 60:00}")
                : FormattableString.Invariant($"{remaining / 60:00}:{remaining % 60:00}");
        }
        var progress = $"已击杀 {dead} · 剩余 {rows.Count - dead}";
        var totalStations = rows.Count;
        var currentIndex = current == null ? -1 : rows.IndexOf(current);
        var currentStation = currentIndex >= 0 ? currentIndex + 1 : 0;
        return cached = new(true, CurrentKey, current == null ? (rows.Count == 0 ? "暂无记录" : "本轮已结束") : Describe(current),
            next == null ? (current == null ? "—" : "已是最后一站") : Describe(next),
            clock, count, progress, undo != null, now < clearAt ? feedback : "", canReport,
            canSend && next != null, current?.TriggerLabel ?? "", next?.TriggerLabel ?? "", BuildRoute(), time?.Countdown == true,
            canSend && thanks.CanThank, current == null ? "" : Report(), next == null ? "" : macros?.PreviewNextS(next) ?? "",
            thanks.Preview, current == null ? "" : CurrentShout(), currentStation, totalStations, dead,
            current is { Dead: false } ? macros?.PreviewS(current) ?? "" : "");
    }

    internal void Notify(string message, DateTimeOffset now)
    {
        feedback = message;
        clearAt = now.AddSeconds(6);
        cached = null;
    }

    internal bool Matches(string expected)
    {
        if (!Enabled) return false;
        Refresh();
        return expected == CurrentKey;
    }

    internal bool SetTime(string expected, int? minute, DateTimeOffset now, bool local = false, bool countdown = false)
    {
        if (!Matches(expected) || current == null || minute is < 0 or >= 1440) return false;
        if (minute is int value)
        {
            var due = local ? NextLocalOccurrence(value, now) : EorzeaChatTime.NextOccurrence(value, now);
            times[current] = new(value, due, local, local && countdown);
        }
        else times.Remove(current);
        Notify("", now);
        return true;
    }

    internal bool TryApplyPublicEt(int minute, uint world, uint territory, uint instance, DateTimeOffset now)
    {
        if (!Enabled || minute is < 0 or >= 1440 || world == 0 || territory == 0) return false;
        Refresh();
        if (current is not { Dead: false } row || row.WorldID != world ||
            row.TerritoryID != territory || row.Instance != instance) return false;
        if (times.ContainsKey(row)) return false;
        times[row] = new(minute, EorzeaChatTime.NextOccurrence(minute, now), false, false);
        cached = null;
        return true;
    }

    internal bool Advance(string expected, DateTimeOffset now)
    {
        if (!Matches(expected) || current is not { } row) return false;
        var action = new LastAction(row, row.Dead, row.SonarKilledUtc, times.GetValueOrDefault(row));
        if (!action.WasDead)
        {
            manager.SetDead(row, true);
            if (manager.ActionError != null || !row.Dead)
            {
                Notify(manager.ActionError ?? "标记失败，车序未推进", now);
                return false;
            }
        }
        undo = action;
        Notify($"{row.WorldName} · {row.Name} 已完成", now);
        Refresh(null);
        return true;
    }

    internal bool Undo(string expected, DateTimeOffset now)
    {
        if (!Matches(expected) || undo is not { } action) return false;
        // Undo the manual death mark only if this action actually set it.
        if (!action.WasDead)
        {
            manager.SetDead(action.Stop, false);
            if (manager.ActionError != null || action.Stop.Dead)
            {
                Notify(manager.ActionError ?? "未能恢复本次标记", now);
                return false;
            }
        }
        if (action.Time != null) times[action.Stop] = action.Time;
        undo = null;
        Notify("已撤回上一步", now);
        Refresh(action.Stop);
        return true;
    }

    internal void CopyRoute(Func<string, bool> copy, DateTimeOffset now)
    {
        var route = Route();
        Notify(route.Length == 0 ? "暂无可复制的车序" :
            copy(route) ? "已复制剩余车序" : "复制失败，请重试", now);
    }

    internal string Route()
    {
        Refresh();
        return BuildRoute();
    }

    private string BuildRoute()
    {
        var route = new StringBuilder();
        HuntTrainMob? previous = null;
        foreach (var row in rows)
        {
            if (row.Dead) continue;
            if (previous != null) route.Append('→');
            if (row.WorldID != previous?.WorldID || row.WorldName != previous?.WorldName)
                route.Append('【').Append(row.WorldName).Append('】');
            var place = Place(row, includeInstance: false);
            route.Append(macros?.DisplayName(place) ?? place);
            if (row.Instance != 0) route.Append(' ').Append(row.Instance).Append("线");
            previous = row;
        }
        return route.ToString();
    }

    internal string? Announcement(string expected)
    {
        if (!Matches(expected) || current is not { Dead: false }) return null;
        return Report();
    }

    internal string CurrentShout() => string.IsNullOrWhiteSpace(macros?.Settings.CurrentCallTemplate)
        ? TrainLeaderView.CurrentCall : macros.Settings.CurrentCallTemplate;

    private string Report()
    {
        var line = CurrentTime is { } t
            ? HuntSTrainTemplates.RenderReport(macros?.Settings, ClockText(t.Minute), t.Local, t.Countdown)
            : HuntSTrainTemplates.RenderReport(macros?.Settings, null);
        return macros?.FormatTarget(line, current!) ?? line;
    }

    internal bool StillCurrent(string expected, HuntTrainMob target) =>
        Matches(expected) && current == target && !target.Dead;

    internal bool StillNext(string expected, HuntTrainMob target) =>
        Matches(expected) && next == target && !target.Dead;

    private static string ClockText(int minute) => FormattableString.Invariant($"{minute / 60:00}:{minute % 60:00}");
    private static string LocalText(DateTimeOffset due, DateTimeOffset now) =>
        due.ToLocalTime().ToString(due.LocalDateTime.Date == now.LocalDateTime.Date ? "HH:mm" : "MM-dd HH:mm", CultureInfo.InvariantCulture);

    internal static string PreviewLocal(int minute, DateTimeOffset now, bool countdown) =>
        $"本地 {LocalText(NextLocalOccurrence(minute, now), now)}" + (countdown ? " 开始倒计时" : " 开怪");

    private static DateTimeOffset NextLocalOccurrence(int minute, DateTimeOffset now)
    {
        var zone = TimeZoneInfo.Local;
        var here = now.ToLocalTime();
        if (minute == here.Hour * 60 + here.Minute) return now;
        // Use wall-clock dates instead of adding 24h across a local offset change.
        for (var wall = here.Date.AddMinutes(minute); ; wall = wall.AddDays(1))
        {
            if (zone.IsInvalidTime(wall)) continue;
            if (zone.IsAmbiguousTime(wall))
            {
                foreach (var offset in zone.GetAmbiguousTimeOffsets(wall).OrderDescending())
                {
                    var occurrence = new DateTimeOffset(wall, offset);
                    if (occurrence > now) return occurrence;
                }
                continue;
            }
            var due = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
            if (due > now) return due;
        }
    }

    private static string Describe(HuntTrainMob row) => $"{row.WorldName} · {row.Name} · {Place(row)}";
    private static string Place(HuntTrainMob row, bool includeInstance = true)
    {
        var map = MapHelpers.GetMapName(row.TerritoryID);
        if (string.IsNullOrWhiteSpace(map) || map == "未知地区") map = row.MapName;
        return !includeInstance || row.Instance == 0 ? map : $"{map} {row.Instance}线";
    }
}
