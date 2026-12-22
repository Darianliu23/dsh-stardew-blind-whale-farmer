using System.Reflection;
using Microsoft.Xna.Framework;

partial class Program
{
    /// <summary>温泉入口格：往北走是上岸，横着路过、往里走、停在这格都还在水里。</summary>
    static void TestPoolEntrance(Assembly asm)
    {
        var m = asm.GetType("BlindWhaleFarmer.GameActions").GetMethod("InWaterAfterPoolEntrance", BindingFlags.NonPublic | BindingFlags.Static);
        bool Wet(params Point[] path) => (bool)m.Invoke(null, new object[] { path, 1 });
        Check(Wet(new Point(6, 8), new Point(6, 9), new Point(6, 10)), "温泉：从岸上走进去是下水");
        Check(!Wet(new Point(6, 10), new Point(6, 9), new Point(6, 8)), "温泉：往北走出去是上岸");
        Check(Wet(new Point(8, 27), new Point(7, 27), new Point(7, 28)), "温泉：在水里路过入口格还在水里");
        Check(Wet(new Point(6, 8), new Point(6, 9)), "温泉：停在入口格算在水里");
    }
}
