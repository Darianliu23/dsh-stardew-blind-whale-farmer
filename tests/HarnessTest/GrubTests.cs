using System;
using System.Reflection;

partial class Program
{
    static void TestGrubTargeting(Type actions)
    {
        Console.WriteLine("== 打残的蛆优先补刀 ==");
        var flees = actions.GetMethod("GrubFleesAt", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        bool Flees(int health, int max, bool hard) => (bool)flees.Invoke(null, new object[] { health, max, hard });
        Check(!Flees(20, 20, false) && !Flees(9, 20, false), "普通蛆血还多：不会逃，按平常顺序打");
        Check(Flees(8, 20, false) && Flees(1, 20, false), "普通蛆血量到一半减 2 以下：要去结蛹，优先补刀");
        Check(!Flees(100, 100, true) && Flees(99, 100, true), "困难版蛆掉一点血就会逃");
        Check(!Flees(0, 20, false) && !Flees(-500, 20, true), "已经死了的不算");
    }
}
