using System.Reflection;

partial class Program
{
    /// <summary>星之果实：吃的动画没放完不能动（打断了体力上限加不上）；以前丢掉的上限按领过的颗数补。</summary>
    static void TestStardrop(Assembly asm)
    {
        var t = asm.GetType("BlindWhaleFarmer.Stardrop");
        var hold = t.GetMethod("Hold", BindingFlags.NonPublic | BindingFlags.Static);
        int ticks = 0;
        bool Hold(bool eating, bool menu, int freeze)
        {
            var args = new object[] { eating, menu, freeze, ticks };
            bool r = (bool)hold.Invoke(null, args);
            ticks = (int)args[3];
            return r;
        }
        Check(!Hold(false, false, 0) && !Hold(false, false, 500), "星之果实：平时不拦动作");
        Check(Hold(true, false, 20000), "星之果实：正在吃时先停住");
        Check(Hold(false, false, 8000), "星之果实：吃完等游戏那句话");
        Check(!Hold(false, true, 2000) && ticks == 0, "星之果实：话弹出来就接着做事");
        Hold(true, false, 20000);
        Check(!Hold(false, false, 0) && ticks == 0, "星之果实：定身结束也接着做事");
        int held = 0;
        while (held < 5000 && Hold(true, false, 20000))
            held++;
        Check(held == 600, "星之果实：卡住时最多等 10 秒");

        var lost = t.GetMethod("LostBoost", BindingFlags.NonPublic | BindingFlags.Static);
        int Lost(int max, int claimed) => (int)lost.Invoke(null, new object[] { max, claimed });
        Check(Lost(270, 1) == 34, "星之果实：领过 1 颗上限还是 270，差 34");
        Check(Lost(304, 3) == 68, "星之果实：领过 3 颗只加了 1 颗，差 68");
        Check(Lost(304, 1) == 0 && Lost(338, 1) == 0 && Lost(270, 0) == 0, "星之果实：没少就不补");
        Check(Lost(200, 1) == 0 && Lost(290, 1) == 0, "星之果实：差的不是整颗就不动");
    }
}
