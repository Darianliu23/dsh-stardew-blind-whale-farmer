using System;
using System.Reflection;

partial class Program
{
    static void TestWalkAnimation(Type actions)
    {
        Console.WriteLine("== 走路/跑步动画 ==");
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var pick = actions.GetMethod("WalkAnimation", flags);
        int Pick(int dir, bool running, bool carrying) => (int)pick.Invoke(null, new object[] { dir, running, carrying });
        Check(Pick(0, false, false) == 16 && Pick(1, false, false) == 8 && Pick(2, false, false) == 0 && Pick(3, false, false) == 24, "走路：上右下左 16/8/0/24");
        Check(Pick(0, true, false) == 48 && Pick(1, true, false) == 40 && Pick(2, true, false) == 32 && Pick(3, true, false) == 56, "跑步：上右下左 48/40/32/56");
        Check(Pick(0, false, true) == 112 && Pick(1, false, true) == 104 && Pick(2, false, true) == 96 && Pick(3, false, true) == 120, "举着东西走：112/104/96/120");
        Check(Pick(0, true, true) == 144 && Pick(1, true, true) == 136 && Pick(2, true, true) == 128 && Pick(3, true, true) == 152, "举着东西跑：144/136/128/152");

        var frame = actions.GetMethod("AnimationFrameAt", flags);
        var run = new[] { 90, 60, 120, 60, 90, 60, 120, 60 };
        int At(float ms) => (int)frame.Invoke(null, new object[] { run, ms });
        Check(At(0) == 0 && At(89) == 0 && At(90) == 1 && At(149) == 1 && At(150) == 2 && At(269) == 2 && At(270) == 3, "跑步每帧长短不一，按累计时长换帧");
        Check(At(659) == 7 && At(660) == 0 && At(660 + 95) == 1, "一轮 660 毫秒后从头放");
        Check((int)frame.Invoke(null, new object[] { new[] { 0, 0 }, 1f }) == 1, "时长是 0 也不出错");
    }
}
