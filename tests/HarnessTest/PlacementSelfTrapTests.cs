using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;

partial class Program
{
    static void TestPlacementSelfTrap(Type tActions)
    {
        var mTrap = tActions.GetMethod("WouldTrapStandingTile", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mPick = tActions.GetMethod("PickSafeStandTile", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mHint = tActions.GetMethod("FormatTrappedEscapeHint", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var tBlocker = tActions.GetNestedType("TrappedBlocker", BindingFlags.NonPublic | BindingFlags.Public);

        Check(mTrap != null && mPick != null && mHint != null && tBlocker != null,
            "自堵防护与脱困纯函数存在（WouldTrapStandingTile / PickSafeStandTile / FormatTrappedEscapeHint）");
        if (mTrap == null || mPick == null || mHint == null || tBlocker == null)
            return;

        bool WouldTrap(Point stand, Point target, Func<Point, bool> passable, IReadOnlyCollection<Point> anchors, int maxNodes = 12000) =>
            (bool)mTrap.Invoke(null, new object[] { stand, target, passable, anchors, maxNodes });

        Point? PickSafe(Point current, Point target, IReadOnlyList<Point> stands, Func<Point, bool> passable, IReadOnlyCollection<Point> anchors, int maxNodes = 12000) =>
            (Point?)mPick.Invoke(null, new object[] { current, target, stands, passable, anchors, maxNodes });

        // 复现群友截图地形：右列靠悬崖（x>=10 不可走），(9,5) 上方是箱子 (9,4)、下方是机器 (9,6)、左边 (8,5) 是唯一出口
        var blocked = new HashSet<Point>
        {
            new Point(9, 4), // 上：箱子
            new Point(9, 6), // 下：机器
            new Point(8, 4), // 左上：避雷针
            new Point(8, 6), // 左下：机器
        };
        bool FarmGrid(Point p) => p.X >= 0 && p.X <= 9 && p.Y >= 0 && p.Y <= 9 && !blocked.Contains(p);
        var anchors = new[] { new Point(2, 2) }; // 农舍门口

        // 1. 站在口袋里 (9,5) 往唯一出口 (8,5) 放东西 -> 判定为把自己围死
        Check(WouldTrap(new Point(9, 5), new Point(8, 5), FarmGrid, anchors),
            "站在口袋内 (9,5) 往出口 (8,5) 放东西 -> WouldTrapStandingTile = true");

        // 2. 站在外侧 (7,5) 往 (8,5) 放东西 -> 安全，仍能走到农舍门口 (2,2)
        Check(!WouldTrap(new Point(7, 5), new Point(8, 5), FarmGrid, anchors),
            "站在外侧 (7,5) 往 (8,5) 放东西 -> WouldTrapStandingTile = false");

        // 3. 站在目标格本身 -> 判定不安全
        Check(WouldTrap(new Point(8, 5), new Point(8, 5), FarmGrid, anchors),
            "站在目标格本身 -> WouldTrapStandingTile = true");

        // 4. PickSafeStandTile：玩家正站在口袋里 (9,5)，想在 (8,5) 放东西 -> 应挪到外侧 (7,5) 再放
        var standsForExit = new[] { new Point(9, 5), new Point(7, 5) };
        var chosenFromInside = PickSafe(new Point(9, 5), new Point(8, 5), standsForExit, FarmGrid, anchors);
        Check(chosenFromInside == new Point(7, 5),
            $"站在口袋内放出口时自动挑外侧站位：期望 (7,5)，实际 {chosenFromInside}");

        // 5. PickSafeStandTile：玩家站在外侧 (7,5)，不会走进 (9,5)
        var chosenFromOutside = PickSafe(new Point(7, 5), new Point(8, 5), standsForExit, FarmGrid, anchors);
        Check(chosenFromOutside == new Point(7, 5),
            $"站在外侧时保持外侧站位：期望 (7,5)，实际 {chosenFromOutside}");

        // 6. 如果外侧 (7,5) 也挡住了（没有安全站位）-> 返回 null，必须拒绝放置
        var blockedNoOut = new HashSet<Point>(blocked) { new Point(7, 5) };
        bool TightGrid(Point p) => p.X >= 0 && p.X <= 9 && p.Y >= 0 && p.Y <= 9 && !blockedNoOut.Contains(p);
        var chosenNone = PickSafe(new Point(9, 5), new Point(8, 5), new[] { new Point(9, 5) }, TightGrid, anchors);
        Check(chosenNone == null,
            $"没有能走出去的外侧站位时返回 null（拒绝放置）：实际 {chosenNone}");

        // 7. 无出口锚点时的兜底：空旷房间里把人封进 1 格死角也会被拦
        Check(WouldTrap(new Point(9, 5), new Point(8, 5), FarmGrid, Array.Empty<Point>()),
            "无出口锚点时把人封进 1 格死角 -> WouldTrapStandingTile = true");
        Check(!WouldTrap(new Point(7, 5), new Point(8, 5), FarmGrid, Array.Empty<Point>()),
            "无出口锚点时站在外侧开阔区 -> WouldTrapStandingTile = false");

        // 8. 被围死时的脱困提示：优先推荐敲掉能打通出路的避雷针/机器
        object MakeBlocker(Point tile, string name, bool direct, bool nonEmptyChest, bool opensOut) =>
            Activator.CreateInstance(tBlocker, new object[] { tile, name, direct, nonEmptyChest, opensOut });

        var listType = typeof(List<>).MakeGenericType(tBlocker);
        var blockers1 = (System.Collections.IList)Activator.CreateInstance(listType);
        blockers1.Add(MakeBlocker(new Point(9, 4), "宝箱", false, true, false));
        blockers1.Add(MakeBlocker(new Point(8, 5), "避雷针", true, false, true));
        string hint1 = (string)mHint.Invoke(null, new object[] { new Point(9, 5), 1, blockers1, "Pickaxe", null });
        Check(hint1.Contains("被困住了") && hint1.Contains("use_tool tool=Pickaxe x=8 y=5") && hint1.Contains("避雷针"),
            "被围死脱困提示优先敲掉能打通出路的避雷针：" + hint1);

        // 9. 四周只有装满东西的箱子 + 背包有传送图腾 -> 提示先取空再敲，也提示可用图腾
        var blockers2 = (System.Collections.IList)Activator.CreateInstance(listType);
        blockers2.Add(MakeBlocker(new Point(8, 5), "宝箱", false, true, true));
        string hint2 = (string)mHint.Invoke(null, new object[] { new Point(9, 5), 1, blockers2, "Pickaxe", "传送图腾：农场" });
        Check(hint2.Contains("take_items") && hint2.Contains("传送图腾：农场") && hint2.Contains("force=true"),
            "只有非空箱子时提示先取空再敲并提示图腾：" + hint2);

        // 10. 2 格小死角且没有镐/斧 -> 仍提示被困与缺工具
        var blockers3 = (System.Collections.IList)Activator.CreateInstance(listType);
        blockers3.Add(MakeBlocker(new Point(8, 5), "回收机", true, false, true));
        string hint3 = (string)mHint.Invoke(null, new object[] { new Point(9, 5), 2, blockers3, null, "回程魔杖" });
        Check(hint3.Contains("只能活动 2 格") && hint3.Contains("没有镐子或斧头") && hint3.Contains("回程魔杖"),
            "2 格小死角且无工具时提示缺工具和回程魔杖：" + hint3);
    }
}
