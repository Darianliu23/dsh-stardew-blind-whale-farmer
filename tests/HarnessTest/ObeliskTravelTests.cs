using System;
using System.Reflection;

partial class Program
{
    static void TestObeliskTravel(Type tActions)
    {
        var flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        var isFarmOrigin = tActions.GetMethod("IsFarmOrigin", flags);
        Check(isFarmOrigin != null, "GameActions.IsFarmOrigin 存在");
        if (isFarmOrigin != null)
        {
            Check((bool)isFarmOrigin.Invoke(null, new object[] { true, false, false, false, false }), "Farm 属于农场范围");
            Check((bool)isFarmOrigin.Invoke(null, new object[] { false, true, false, false, false }), "FarmHouse/Cabin 属于农场范围");
            Check((bool)isFarmOrigin.Invoke(null, new object[] { false, false, true, false, false }), "Cellar 属于农场范围");
            Check((bool)isFarmOrigin.Invoke(null, new object[] { false, false, false, true, false }), "FarmCave 属于农场范围");
            Check((bool)isFarmOrigin.Invoke(null, new object[] { false, false, false, false, true }), "Greenhouse/Coop/Barn/Shed（父地点为 Farm）属于农场范围");
            Check(!(bool)isFarmOrigin.Invoke(null, new object[] { false, false, false, false, false }), "Town/Mountain/Beach 等非农场地点不属于农场范围");
        }

        var formatNotes = tActions.GetMethod("FormatTravelRouteNotes", flags);
        Check(formatNotes != null, "GameActions.FormatTravelRouteNotes 存在");
        if (formatNotes != null)
        {
            string ob = (string)formatNotes.Invoke(null, new object[] { "姜岛方尖碑", null, false, null });
            Check(ob == "（用了姜岛方尖碑）", "正常走方尖碑回执：" + ob);

            string fallbackBoat = (string)formatNotes.Invoke(null, new object[] { null, "姜岛方尖碑走不通（被挡住了）", true, "被挡住了" });
            Check(fallbackBoat.Contains("没用方尖碑：姜岛方尖碑走不通") && fallbackBoat.Contains("1000g 船票") && !fallbackBoat.Contains("用了姜岛方尖碑"),
                "方尖碑受阻改坐船时明说原因和 1000g 船票：" + fallbackBoat);

            string boatOnly = (string)formatNotes.Invoke(null, new object[] { null, null, true, null });
            Check(boatOnly == "（坐威利的船，花了 1000g 船票）", "普通坐船去姜岛写明 1000g 船票：" + boatOnly);

            string genericDetour = (string)formatNotes.Invoke(null, new object[] { null, null, false, "出口被挡" });
            Check(genericDetour == "（近路被挡住了，绕路来的）", "普通绕路说明保持不变：" + genericDetour);
        }
    }
}
