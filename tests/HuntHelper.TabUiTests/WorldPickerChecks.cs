using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using HuntHelper.Gui;
using HuntHelper.Gui.Native;
using HuntHelper.Utilities;

internal static class WorldPickerChecks
{
    internal static readonly HuntFinderWorldCatalog Worlds = CreateCatalog();
    private static HuntFinderWorldCatalog CreateCatalog()
    {
        var rows = JsonSerializer.Deserialize<List<HuntWorldCatalogEntry>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "CnWorldCatalog.json")))!;
        var merged = rows.Select(w => w.Region == 5 ? w with { DataCenterId = 101, DataCenterName = "陆行鸟" } : w);
        var worlds = HuntWorldCatalog.Select(merged, 1183, true, out var chineseRegion);
        return new(worlds, chineseRegion);
    }
    private static readonly HuntWorldPicker Picker=new();
    private static readonly List<uint> Order=new();
    private static void Check(bool ok){if(!ok)throw new Exception("Native world picker assertion failed");}
    private static void Frame()
    {
        ImGui.NewFrame();ImGui.SetNextWindowPos(Vector2.Zero);ImGui.SetNextWindowSize(new(700,390));
        ImGui.Begin("WorldPickerChecks",ImGuiWindowFlags.NoSavedSettings|ImGuiWindowFlags.NoTitleBar);
        Picker.Draw(Worlds,1183,Order);ImGui.End();ImGui.Render();
    }
    private static void Click((Vector2 Min,Vector2 Max) bounds)
    {
        var p=(bounds.Min+bounds.Max)/2;var io=ImGui.GetIO();io.AddMousePosEvent(p.X,p.Y);Frame();
        io.AddMouseButtonEvent(0,true);Frame();io.AddMouseButtonEvent(0,false);Frame();Frame();
    }
    private static void Group(string name){Click(Picker.ComboBounds);Check(Picker.GroupBounds.ContainsKey(name));Click(Picker.GroupBounds[name]);}
    public static void Run()
    {
        NativeRows();
        Frame();Frame();Check(Picker.DataCenter=="豆豆柴" && Picker.VisibleWorlds.Count==5 && Picker.WorldBounds.Count==5 &&
            !Picker.WorldBounds.ContainsKey(1200));
        Console.WriteLine("PASS CN selector shows the five available Doudouchai servers");
        Click(Picker.ComboBounds);Check(Picker.GroupBounds.Count==5 && new[]{"陆行鸟","猫小胖","莫古力","豆豆柴",""}.All(Picker.GroupBounds.ContainsKey));
        Click(Picker.GroupBounds["陆行鸟"]);Check(Picker.VisibleWorlds.Count==8);
        Console.WriteLine("PASS Native data-center dropdown exposes all four CN groups and All");
        Click(Picker.WorldBounds[1044]);Click(Picker.WorldBounds[1042]);Check(Order.SequenceEqual(new uint[]{1044,1042}));
        Group("豆豆柴");Click(Picker.WorldBounds[1183]);Check(Order.SequenceEqual(new uint[]{1044,1042,1183}));
        Click(Picker.WorldBounds[1183]);Click(Picker.WorldBounds[1201]);Click(Picker.WorldBounds[1183]);Check(Order.SequenceEqual(new uint[]{1044,1042,1201,1183}));
        Group("莫古力");Check(Picker.VisibleWorlds.Count==8 && Picker.WorldBounds.ContainsKey(1113));
        Group("猫小胖");Check(Picker.VisibleWorlds.Count==7 && Picker.WorldBounds.ContainsKey(1045));
        Group("");Check(Picker.VisibleWorlds.Count==28 && !Picker.WorldBounds.ContainsKey(1200) &&
            Picker.DataCenter=="" && Order.SequenceEqual(new uint[]{1044,1042,1201,1183}));
        Console.WriteLine("PASS Native checkbox order survives data-center filtering and rechecking appends to the queue");
    }

    private static void NativeRows()
    {
        var picker = new HuntWorldPicker();
        List<uint> order = [1113, 1183, 1045];
        var rows = new List<NativeFormRow>();
        picker.AddNativeRows(rows, HuntFinderWorldCatalog.Empty, 0, order, true);
        rows.Clear();
        picker.AddNativeRows(rows, Worlds, 1183, order, true);
        var filter = rows.Single(r => r.Key == "dc");
        Check(filter.Value == "豆豆柴" && filter.Choices!.Select(c => c.Label).SequenceEqual(new[] { "全部大区", "陆行鸟", "猫小胖", "莫古力", "豆豆柴" }));
        foreach (var group in filter.Choices!)
        {
            rows.Clear();
            picker.DataCenter = group.Id;
            picker.AddNativeRows(rows, Worlds, 1183, order, true);
            var choices = rows.Single(r => r.Key == "world").Choices!;
            Check(choices.All(c => c.Id != "1200" && !c.Label.Contains("亚马乌罗提")));
            Check(choices.Select(c => uint.Parse(c.Id)).SequenceEqual(Worlds.VisibleWorlds(group.Id).Select(w => w.WorldID)));
            foreach (var choice in choices)
            {
                var id = uint.Parse(choice.Id);
                var index = order.IndexOf(id);
                Check(choice.Selected == (index >= 0) && choice.Label == (index >= 0 ? $"{index + 1}. " : "") + Worlds.Find(id)!.WorldName);
            }
            Check(rows.Single(r => r.Key == "queue").Label.EndsWith("旅人栈桥 → 银泪湖 → 摩杜纳"));
        }
        Console.WriteLine("PASS KamiToolKit finder rows show every pre-merge group with live checkbox IDs and the cross-group queue");
    }
}
