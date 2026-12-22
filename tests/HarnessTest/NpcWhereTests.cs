using System;
using System.Reflection;
using Microsoft.Xna.Framework;

partial class Program
{
    /// <summary>联机时农场工人按日程推算村民位置：该在哪一站、还在路上时几点到。</summary>
    static void TestNpcWhere(Assembly asm)
    {
        var actions = asm.GetType("BlindWhaleFarmer.GameActions");
        var stopType = actions.GetNestedType("ScheduleStop", BindingFlags.NonPublic);
        var estimate = actions.GetMethod("EstimateStop", BindingFlags.NonPublic | BindingFlags.Static);
        object Stop(int time, string loc, int steps) => Activator.CreateInstance(stopType, time, loc, new Point(1, 1), steps);
        var stops = Array.CreateInstance(stopType, 3);
        stops.SetValue(Stop(0, "HaleyHouse", 0), 0);
        stops.SetValue(Stop(1630, "Saloon", 39), 1);
        stops.SetValue(Stop(2300, "HaleyHouse", 40), 2);
        (string loc, int? eta)? At(int now)
        {
            var r = estimate.Invoke(null, new object[] { stops, now });
            if (r == null)
                return null;
            var stop = r.GetType().GetField("Item1").GetValue(r);
            return ((string)stopType.GetProperty("Location").GetValue(stop), (int?)r.GetType().GetField("Item2").GetValue(r));
        }
        Check(At(1200) == ("HaleyHouse", null), "推算村民位置：还没出门时在家");
        Check(At(1640) == ("Saloon", 1700), "推算村民位置：刚出门去酒馆，39 格约 30 分钟，17:00 到");
        Check(At(1700) == ("Saloon", null), "推算村民位置：上班时间在酒馆，不再说在家");
        Check(At(2310) == ("HaleyHouse", 2340), "推算村民位置：下班回家的路上（40 格向上取整 40 分钟）");
        Check(estimate.Invoke(null, new object[] { Array.CreateInstance(stopType, 0), 1200 }) == null, "推算村民位置：没有日程返回空，不瞎猜");
    }
}
