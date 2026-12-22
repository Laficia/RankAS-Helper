using System;
using System.Globalization;
using System.Linq;
using HuntHelper.Gui.Resource;
using HuntHelper.Utilities;

namespace HuntHelper.Gui;

public unsafe partial class CounterUI
{
    internal void TickForWebUi()
    {
        if (_clientState.TerritoryType == (ushort)MapID.SouthernThanalan)
            FateUpdateLoop();
    }

    internal object WebUiSnapshot()
    {
        var territory = _clientState.TerritoryType;
        var zoneName = MapHelpers.GetMapName(territory);

        if (territory == (ushort)MapID.UltimaThule)
        {
            var weeCount = _objectTable.Count(obj => obj.BaseId == Constants.WeeEa);
            return new
            {
                visible = WindowVisible,
                mode = "wee",
                territoryId = territory,
                zoneName,
                countInBackground = _countInBackground,
                rows = new[] { new { name = GuiResources.CounterGuiText["WeeEa"], count = weeCount } },
                note = "实时统计当前视野内「小异亚」数量",
            };
        }

        if (territory == (ushort)MapID.SouthernThanalan)
        {
            var endTime = _startTime.AddHours(1);
            var countdown = endTime - DateTime.Now;
            if (countdown.TotalSeconds < 0) countdown = TimeSpan.Zero;
            var fates = _currentFates.Select(cf => new
            {
                id = cf.FateId,
                name = cf.Name.ToString(),
                progress = cf.Progress,
                state = FateStateText(cf.State),
                timeRemaining = (int)cf.TimeRemaining,
                timeText = GetFateTimeString(cf),
                severity = cf.TimeRemaining is > 0 and <= 67 ? "danger" : cf.TimeRemaining is > 67 and < 127 ? "warn" : "normal",
            }).ToArray();

            return new
            {
                visible = WindowVisible,
                mode = "nunyunuwi",
                territoryId = territory,
                zoneName,
                countInBackground = _countInBackground,
                startTime = _startTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                endTime = endTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                countdown = countdown.ToString(@"mm\:ss", CultureInfo.InvariantCulture),
                countdownUrgent = countdown.TotalSeconds <= 300,
                lastFailed = _lastFailedFateInfo,
                fates,
                note = "计时可能因进入地区前最后一次危命失败而提前结束",
            };
        }

        var counter = _counters.FirstOrDefault(c => c.MapID == territory);
        return new
        {
            visible = WindowVisible,
            mode = counter == null ? "empty" : "tally",
            territoryId = territory,
            zoneName,
            countInBackground = _countInBackground,
            rows = counter?.Tally.Select(kv => new { name = kv.Name, count = kv.Count }).ToArray() ?? [],
            note = territory == (ushort)MapID.TheSeaofClouds
                ? "啾啾的使用次数不影响极乐鸟刷新，此计数仅供参考。"
                : counter == null ? "当前地图没有对应的 S 怪触发计数器" : "自动监听聊天日志统计触发进度",
        };
    }

    internal object WebUiDispatch(string action, bool value = false, uint fateId = 0)
    {
        switch (action)
        {
            case "background":
                _countInBackground = value;
                SaveSettings();
                _config.Save();
                return new { ok = true };
            case "reset":
                if (_clientState.TerritoryType == (ushort)MapID.SouthernThanalan)
                {
                    _startTime = DateTime.Now;
                    _lastFailedFateInfo = string.Empty;
                }
                else
                {
                    _counters.FirstOrDefault(c => c.MapID == _clientState.TerritoryType)?.Reset();
                }
                return new { ok = true };
            case "open-fate":
                var fate = _currentFates.FirstOrDefault(f => f.FateId == fateId);
                if (fate != null) OpenMapOnFateClick(fate);
                return new { ok = true };
        }
        return new { ok = false };
    }
}
