using System;
using System.Collections.Generic;
using System.Numerics;

namespace HuntHelper.WebUI;

internal static class WebUiContracts
{
    public const string VirtualHostName = "rankas.dalamud";
    public const string UiRootDirName = "UIRoot";
    public const string DevServerEnvVar = "RANKAS_DEV_URL";

    public const string RouteHub = "hub";
    public const string RouteTrainA = "train-a";
    public const string RouteTrainS = "train-s";
    public const string RouteMap = "map";
    public const string RouteFinder = "finder";
    public const string RouteMacro = "macro";
    public const string RouteMacroBar = "macro-bar";
    public const string RoutePoints = "points";
    public const string RouteCounter = "counter";
    public const string RouteSpawns = "spawns";

    public const string StatePreferences = "rankas.prefs";
    public const string StateHub = "rankas.hub";
    public const string StateTrainA = "rankas.trainA";
    public const string StateTrainS = "rankas.trainS";
    public const string StateMap = "rankas.map";
    public const string StateFinder = "rankas.finder";
    public const string StateMacro = "rankas.macro";
    public const string StatePoints = "rankas.points";
    public const string StateCounter = "rankas.counter";
    public const string StateSpawns = "rankas.spawns";

    public const string EventToast = "rankas.toast";

    public const string CmdNavigate = "rankas.openRoute";
    public const string CmdPrefsSet = "rankas.prefs.set";
    public const string CmdTrain = "rankas.train";
    public const string CmdTrainSettings = "rankas.train.settings";
    public const string CmdTrainExtra = "rankas.train.extra";
    public const string CmdMap = "rankas.map";
    public const string CmdFinder = "rankas.finder";
    public const string CmdMacro = "rankas.macro";
    public const string CmdPoints = "rankas.points";
    public const string CmdCounter = "rankas.counter";
    public const string CmdSpawns = "rankas.spawns";
    public const string CmdClipboardCopy = "rankas.clipboard.copy";
    public const string CmdClipboardRead = "rankas.clipboard.read";

    public static readonly IReadOnlyDictionary<string, (string Title, Vector2 Initial, Vector2 Min, Vector2 Max)> WindowSpecs =
        new Dictionary<string, (string, Vector2, Vector2, Vector2)>(StringComparer.Ordinal)
        {
            [RouteHub] = ("RankA/S Helper · 控制台###RankASHub", new(520, 150), new(360, 118), new(960, 320)),
            [RouteTrainA] = ("A 怪车序###RankASTrainA", new(720, 520), new(440, 360), new(1440, 1080)),
            [RouteTrainS] = ("S 怪车序 · 带车###RankASTrainS", new(760, 560), new(460, 380), new(1520, 1120)),
            [RouteMap] = ("狩猎地图###RankASMap", new(560, 600), new(380, 420), new(1200, 1280)),
            [RouteFinder] = ("A 怪自动巡点###RankASFinder", new(620, 640), new(420, 420), new(1180, 1080)),
            [RouteMacro] = ("报点宏与触发人###RankASMacro", new(660, 600), new(420, 400), new(1280, 1040)),
            [RouteMacroBar] = ("快捷宏悬浮条###RankASMacroBar", new(540, 74), new(220, 56), new(1200, 420)),
            [RoutePoints] = ("点位中心###RankASPoints", new(760, 600), new(460, 420), new(1480, 1100)),
            [RouteCounter] = ("计数与危命计时###RankASCounter", new(380, 320), new(280, 220), new(820, 760)),
            [RouteSpawns] = ("刷新点查询与录制###RankASSpawns", new(460, 580), new(340, 360), new(960, 1040)),
        };
}

[Serializable]
public sealed class WebUiPreferences
{
    public bool Enabled { get; set; } = true;
    public string ThemeMode { get; set; } = "auto";
    public string AccentPreset { get; set; } = "glacier";
    public float BlurScale { get; set; } = 1.0f;
    public float GlassOpacity { get; set; } = 1.0f;
    public bool ReducedMotion { get; set; }
}
