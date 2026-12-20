using HuntHelper.Managers.Hunts.Models;
using System;
using System.Globalization;

namespace HuntHelper.Utilities;

public static class HuntRecordInfo
{
    public static string Describe(HuntTrainMob mob) => Describe(mob, out _);

    internal static string Describe(HuntTrainMob mob, out HuntRecordSource updatedBy)
    {
        var source = mob.IsEffectivelyPreRecordedPoint
            ? (mob.PointTriggerPercent.HasValue ? $"预录点位（概率 {mob.PointTriggerPercent.Value}%）" : "预录点位")
            : mob.Source switch
            {
                HuntRecordSource.Scan => "现场扫描",
                HuntRecordSource.Sonar => "Sonar",
                HuntRecordSource.Nest => "雀巢",
                HuntRecordSource.Import => "分享码导入",
                _ => "历史记录（来源未知）",
            };
        var sonar = mob.SonarUpdatedUtc.GetValueOrDefault();
        var nest = mob.NestUpdatedUtc.GetValueOrDefault();
        updatedBy = HuntRecordSource.Unknown;
        string update;
        if (sonar != default || nest != default)
        {
            var useNest = nest > sonar || nest == sonar && mob.Source == HuntRecordSource.Nest;
            updatedBy = useNest ? HuntRecordSource.Nest : HuntRecordSource.Sonar;
            update = "最后更新：" + Time(useNest ? nest : sonar);
        }
        else if (mob.Source == HuntRecordSource.Scan && mob.LastObservedUtc is { } observed && observed != default)
            update = "现场确认：" + Time(observed);
        else
            update = "最后更新：尚无确认时间";
        return $"来源：{source}\n{update}";
    }

    private static string Time(DateTime value) =>
        value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
