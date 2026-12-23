using HuntHelper.Utilities;
using System.Text.Json;

internal static class WorldCatalogChecks
{
    public static readonly (string Name,Action Run)[] Tests =
    [
        ("CN sheet excludes the unopened world and lists four data centers with 28 destinations", China),
        ("unopened world follows its name across ID changes and cannot return via historical worlds", Unopened),
        ("merged duplicate names and low-ID staging worlds cannot enter the CN selector", Retired),
        ("CN catalog works during partial current-world metadata without adding global servers", Partial),
        ("international catalogs retain the public-flag and region boundaries", Global),
        ("unknown international region and invalid world rows cannot widen a catalog", Invalid),
        ("merged CN sheet retains every historical finder group and live travel destination", MergedFinder),
        ("finder groups follow names through an ID change and keep new CN worlds in All", ChangedWorlds),
        ("international finder uses the live data centers", InternationalFinder),
    ];
    private static List<HuntWorldCatalogEntry> Rows()=>JsonSerializer.Deserialize<List<HuntWorldCatalogEntry>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"CnWorldCatalog.json")))!;
    private static void Check(bool ok){if(!ok)throw new Exception("World catalog assertion failed");}
    private static void China()
    {
        var rows=Rows();var worlds=HuntWorldCatalog.Select(rows,1183,true);
        Check(worlds.Count==28 && worlds.Select(w=>w.DataCenterName).Distinct().SequenceEqual(new[]{"陆行鸟","猫小胖","莫古力","豆豆柴"}));
        Check(worlds.Count(w=>w.DataCenterName=="豆豆柴")==5 && worlds.All(w=>!rows.Single(r=>r.WorldId==w.WorldID).IsPublic));
        Check(worlds.All(w => w.WorldID != 1200 && w.WorldName != "亚马乌罗提"));
    }
    private static void Unopened()
    {
        var rows = Rows();
        rows.RemoveAll(w => w.WorldId == 1200);
        rows.Add(new(1200, "新服务器", 104, "豆豆柴", 5, false));
        rows.Add(new(1700, "亚马乌罗提", 104, "豆豆柴", 5, true));
        var unavailable = new HashSet<uint>();
        var live = HuntWorldCatalog.Select(rows, 1183, false, out var cn, unavailable);
        Check(cn && unavailable.SetEquals([1700u]) && live.Any(w => w.WorldID == 1200));
        var hidden = new HuntHelper.Managers.Hunts.Models.HuntTrainWorld(1700, "亚马乌罗提", "豆豆柴", 1);
        var finder = new HuntFinderWorldCatalog([.. live, hidden], true);
        Check(finder.Find(1700) == null && !finder.Worlds.Contains(hidden));
        var relay = new HuntRelayWorldCatalog(_ => live);
        Check(!relay.Get(1183, [hidden]).Contains(hidden));
    }
    private static void Retired()
    {
        var worlds=HuntWorldCatalog.Select(Rows(),1183,true);
        Check(worlds.Single(w=>w.WorldName=="银泪湖").WorldID==1183 && worlds.Single(w=>w.WorldName=="红茶川").WorldID==1201);
        Check(worlds.All(w=>w.WorldID>=1000) && worlds.All(w=>w.WorldID is not (1050 or 1056)));
    }
    private static void Partial()
    {Check(HuntWorldCatalog.Select(Rows(),0,true).Count==28 && HuntWorldCatalog.Select(Rows(),1183,false).Count==28);}
    private static void Global()
    {
        HuntWorldCatalogEntry[] rows=[new(1,"EU",2,"Europe",2,true),new(2,"JP",1,"Japan",1,true),new(3,"Hidden",2,"Europe",2,false),new(1183,"银泪湖",104,"豆豆柴",5,false)];
        Check(HuntWorldCatalog.Select(rows,1,false).Single().WorldID==1);
    }
    private static void Invalid()
    {
        HuntWorldCatalogEntry[] rows=[new(1,"EU",2,"Europe",2,true),new(0,"invalid",2,"Europe",2,true),new(3,"",2,"Europe",2,true),new(4,"MissingDC",0,"",2,true)];
        Check(HuntWorldCatalog.Select(rows,999,false).Count==0 && HuntWorldCatalog.Select(rows,1,false).Single().WorldID==1);
    }

    private static void MergedFinder()
    {
        var rows = Rows();
        var original = HuntWorldCatalog.Select(rows, 1183, true);
        var merged = rows.Select(w => w.Region == 5 ? w with { DataCenterId = 101, DataCenterName = "陆行鸟" } : w);
        var live = HuntWorldCatalog.Select(merged, 1183, false, out var chineseRegion);
        var finder = new HuntFinderWorldCatalog(live, chineseRegion);
        Check(chineseRegion && live.All(w => w.DataCenterName == "陆行鸟"));
        Check(finder.DataCenters.SequenceEqual(new[] { "陆行鸟", "猫小胖", "莫古力", "豆豆柴" }));
        Check(finder.VisibleWorlds("").Select(w => w.WorldID).SequenceEqual(original.Select(w => w.WorldID)));
        foreach (var group in finder.DataCenters)
        {
            var expected = original.Where(w => w.DataCenterName == group).Select(w => w.WorldID);
            Check(finder.VisibleWorlds(group).Select(w => w.WorldID).SequenceEqual(expected));
        }
        foreach (var world in live)
        {
            Check(ReferenceEquals(finder.Find(world.WorldID), world));
            Check(finder.CurrentGroup(world.WorldID) == original.Single(w => w.WorldID == world.WorldID).DataCenterName);
        }
    }

    private static void ChangedWorlds()
    {
        HuntWorldCatalogEntry[] rows = [
            new(1600, "银泪湖", 101, "陆行鸟", 5, false),
            new(1183, "新服务器", 101, "陆行鸟", 5, false),
            new(1050, "银泪湖", 0, "", 0, false),
        ];
        var worlds = HuntWorldCatalog.Select(rows, 0, true, out var chineseRegion);
        var finder = new HuntFinderWorldCatalog(worlds, chineseRegion);
        Check(finder.DataCenters.Count == 4 && finder.VisibleWorlds("陆行鸟").Count == 0);
        Check(finder.VisibleWorlds("豆豆柴").Single().WorldID == 1600 && finder.Find(1050) == null);
        Check(finder.CurrentGroup(1183) == "" && finder.CurrentGroup(1600) == "豆豆柴");
        Check(finder.VisibleWorlds("").Count == 2 && finder.Find(1600)!.DataCenterName == "陆行鸟");
    }

    private static void InternationalFinder()
    {
        HuntWorldCatalogEntry[] rows = [
            new(1, "EU World", 2, "Light", 2, true), new(2, "Other World", 3, "Chaos", 2, true),
            new(3, "Other Region", 4, "Aether", 3, true),
        ];
        var worlds = HuntWorldCatalog.Select(rows, 1, false, out var chineseRegion);
        var finder = new HuntFinderWorldCatalog(worlds, chineseRegion);
        Check(!chineseRegion && finder.DataCenters.SequenceEqual(new[] { "Light", "Chaos" }));
        Check(finder.CurrentGroup(2) == "Chaos" && finder.VisibleWorlds("Light").Single().WorldID == 1);
    }
}
