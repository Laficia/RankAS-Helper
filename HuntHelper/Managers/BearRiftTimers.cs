using System;

namespace HuntHelper.Managers;

internal sealed record BearRiftWindow(string WorldName, uint Instance, long CycleId, bool Maintenance, DateTimeOffset CheckedAt)
{
    private DateTimeOffset Baseline => DateTimeOffset.FromUnixTimeMilliseconds(CycleId);
    internal DateTimeOffset OpensAt => Baseline.AddHours(Maintenance ? 50.4 : 84);
    internal DateTimeOffset ForcedAt => Baseline.AddHours(Maintenance ? 79.2 : 132);
    internal bool IsFresh(DateTimeOffset now) => now >= CheckedAt && now - CheckedAt < TimeSpan.FromMinutes(2);
    internal bool IsOpen(DateTimeOffset now) => now >= OpensAt;
    internal bool IsForced(DateTimeOffset now) => now >= ForcedAt;

    internal int ProgressPercent(DateTimeOffset now)
    {
        if (now >= ForcedAt) return 100;
        if (now < OpensAt) return 0;
        var span = (ForcedAt - OpensAt).TotalSeconds;
        if (span <= 0) return 100;
        var pct = (int)Math.Round((now - OpensAt).TotalSeconds / span * 100.0);
        return Math.Clamp(pct, 1, 99);
    }

    internal double ProgressScore(DateTimeOffset now)
    {
        if (now >= ForcedAt) return 1000.0 + (now - ForcedAt).TotalSeconds / 3600.0;
        if (now < OpensAt) return -1.0;
        var span = Math.Max(1.0, (ForcedAt - OpensAt).TotalSeconds);
        return (now - OpensAt).TotalSeconds / span * 100.0;
    }

    internal string ProgressBadge(DateTimeOffset now) =>
        now >= ForcedAt ? "强制 100%" : now >= OpensAt ? $"进闸 {ProgressPercent(now)}%" : "冷却中";

    internal string ProgressDetail(DateTimeOffset now)
    {
        var maint = Maintenance ? " · 维护周期" : "";
        if (now >= ForcedAt) return $"已超强制 {FormatDuration(now - ForcedAt)}{maint}";
        if (now >= OpensAt) return $"距强制 {FormatDuration(ForcedAt - now)}{maint}";
        return $"距开闸 {FormatDuration(OpensAt - now)}{maint}";
    }

    internal static string FormatDuration(TimeSpan duration)
    {
        var totalSeconds = Math.Max(0, (long)duration.TotalSeconds);
        if (totalSeconds < 60) return "不足1m";
        var totalMinutes = totalSeconds / 60;
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;
        if (hours >= 24) return $"{hours}h";
        if (hours > 0) return minutes > 0 ? $"{hours}h{minutes:D2}m" : $"{hours}h";
        return $"{minutes}m";
    }
}
