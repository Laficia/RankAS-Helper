// Keep the production finder widgets and patrol options, replacing only the game services.
using HuntHelper.Managers.Automation;
using HuntHelper.Managers.Hunts.Models;

namespace Dalamud.Interface.Utility
{
    internal static class ImGuiHelpers { public static float GlobalScale { get; set; } = 1; }
}

namespace HuntHelper
{
    public sealed class Configuration
    {
        public bool HuntFinderSmartTeleport, HuntFinderAdaptiveDetection, HuntFinderUseRecordedHunts;
        public bool HuntFinderRecheckMissingOnce, HuntFinderMultiWorld = true, HuntDeathMonitoring;
        public float HuntFinderTeleportSeconds = 25;
        public PatrolRouteMode HuntFinderRouteMode = PatrolRouteMode.DRCoverage;
        public HuntWorldTravelProvider HuntFinderTravelProvider = HuntWorldTravelProvider.Lifestream;
        public List<uint> HuntFinderWorlds = [];
        public int Saves;
        public void Save() => Saves++;
    }
}

namespace HuntHelper.Utilities
{
    internal static class MapHelpers
    {
        public static string WorldCatalogError => "";
        public static IReadOnlyList<HuntTrainWorld> GetImportableWorlds(uint current, out bool chinese, ISet<uint>? unopened = null)
        {
            return HuntWorldCatalog.Select([
                new(current, "银泪湖", 104, "豆豆柴", 5, false),
                new(1200, "幻影群岛", 101, "陆行鸟", 5, false),
                new(1700, "亚马乌罗提", 104, "豆豆柴", 5, false),
            ], current, true, out chinese, unopened);
        }
    }
}

namespace HuntHelper.Managers.Automation
{
    public sealed class HuntAutomationManager
    {
        public TestSession Session { get; } = new();
        public PatrolContext Context { get; set; } = new(1183, 134, 24, 0, default, true, true, false, false);
        public string CoverageDataError { get; set; } = "";
        public string WorldTravelError => "";
        public bool CrystalTravelPending => false;
        public string CrystalTravelStatus => "";
        public IReadOnlyList<PatrolRoute> GetMaps(PatrolRouteMode mode) =>
            [new() { TerritoryId = 134, Expansion = 0, Points = [new()] }, new() { TerritoryId = 999, Expansion = 5, Points = [new()] }];
        public void GetRecordedPatrolCounts(IReadOnlyList<uint> worlds, int expansion, out int hits, out int maps, out int total, IReadOnlySet<uint>? territories = null)
            => (hits, maps, total) = (1, 2, 3);

        public int QuickCalls;
        public void StartRecordedPatrol()
        {
            QuickCalls++;
            Session.RouteMode = PatrolRouteMode.RecordedPatrol;
            Session.Active = true;
            Session.Message = "巡逻中";
        }

        public sealed class TestSession
        {
            public bool Active, Paused, IsReviewPass;
            public int PatrolChecked = 2, PatrolTotal = 3, PatrolAlive = 1, PatrolMarkedDead = 1, PatrolFilled, FoundA, FoundB;
            public PatrolRouteMode RouteMode;
            public string Message = "";
            public int Starts;
            public void Start(IEnumerable<PatrolRoute> routes, PatrolOptions options, long now)
            {
                Starts++;
                RouteMode = options.RouteMode;
                Active = true;
                Paused = false;
            }
            public bool Pause(long now) { if (!Active || Paused) return false; Paused = true; Message = "已暂停"; return true; }
            public bool Resume(long now) { if (!Active || !Paused) return false; Paused = false; Message = "已继续"; return true; }
            public void Stop(string reason) { Message = reason; Active = false; Paused = false; }
        }
    }
}
