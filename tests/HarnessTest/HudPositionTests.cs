using System.Reflection;
using Microsoft.Xna.Framework;

partial class Program
{
    /// <summary>状态面板位置：默认和以前一样在左上角，百分比挪到边上也不出屏幕。</summary>
    static void TestHudPosition(Assembly asm)
    {
        var m = asm.GetType("BlindWhaleFarmer.Hud").GetMethod("PanelPosition", BindingFlags.NonPublic | BindingFlags.Static);
        Point At(int vw, int vh, int px, int py) => (Point)m.Invoke(null, new object[] { vw, vh, 520, 200, px, py });
        Check(At(1280, 720, 0, 0) == new Point(8, 8), "状态面板：默认还在左上角");
        Check(At(1280, 720, 100, 100) == new Point(752, 512), "状态面板：100% 贴右下角，留 8 像素");
        Check(At(1280, 720, 50, 0) == new Point(380, 8), "状态面板：50% 居中");
        Check(At(1280, 720, 999, -5) == new Point(752, 8), "状态面板：超出范围的值收回来");
        Check(At(400, 150, 100, 100) == new Point(8, 8), "状态面板：窗口太小时贴左上角");
    }
}
