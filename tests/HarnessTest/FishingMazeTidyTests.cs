using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;

partial class Program
{
    static void TestFishingMazeTidy(Assembly asm, Type tActions)
    {
        TestFishingNpcExclusion(asm);
        TestSpiritsEveChestSelection(tActions);
        TestTidyKeepBestTools(asm, tActions);
    }

    static void TestFishingNpcExclusion(Assembly asm)
    {
        var tPath = asm.GetType("BlindWhaleFarmer.Pathfinder");
        Check(tPath != null, "Pathfinder 类型存在（钓鱼节 NPC 排除）");

        var mFilter = tPath.GetMethod("FilterUnoccupiedStandTiles", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mTilesInter = tPath.GetMethod("TilesIntersectingBoxes", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(mFilter != null && mTilesInter != null, "Pathfinder.FilterUnoccupiedStandTiles 与 TilesIntersectingBoxes 存在");

        // 鳟鱼大赛宽碰撞箱参赛者（96x32）覆盖两格
        var wideNpcBox = new Rectangle(84 * 64 + 8, 40 * 64 + 16, 96, 32);
        var occupied = (HashSet<Point>)mTilesInter.Invoke(null, new object[] { new[] { wideNpcBox }, 120, 120, false, 32 });
        Check(occupied.Contains(new Point(84, 40)) && occupied.Contains(new Point(85, 40)) && !occupied.Contains(new Point(83, 40)),
            $"钓鱼节宽碰撞箱 NPC（96×32）正确覆盖 (84,40) 和 (85,40)：[{string.Join(",", occupied)}]");

        var cands = new List<Point> { new(84, 40), new(85, 40), new(83, 40) };
        var noFallback = (List<Point>)mFilter.Invoke(null, new object[] { cands, occupied, false });
        Check(noFallback.Count == 1 && noFallback[0] == new Point(83, 40),
            "FilterUnoccupiedStandTiles(allowFallback=false) 排除 NPC 占住的候选格");

        // 全部被占时：allowFallback=false 返回空，allowFallback=true 回退返回原列表
        var allOccupied = new List<Point> { new(84, 40), new(85, 40) };
        var emptyRes = (List<Point>)mFilter.Invoke(null, new object[] { allOccupied, occupied, false });
        var fallbackRes = (List<Point>)mFilter.Invoke(null, new object[] { allOccupied, occupied, true });
        Check(emptyRes.Count == 0, "全部被占且 allowFallback=false 返回空列表（不站到 NPC 脚下）");
        Check(fallbackRes.Count == 2, "全部被占且 allowFallback=true 回退保留原候选列表（不卡死窄路交互）");
    }

    static void TestSpiritsEveChestSelection(Type tActions)
    {
        var mPick = tActions.GetMethod("PickFestivalTreasureChest", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var tCand = tActions.GetNestedType("FestivalChestCandidate", BindingFlags.NonPublic | BindingFlags.Public);
        Check(mPick != null && tCand != null, "GameActions.PickFestivalTreasureChest 与 FestivalChestCandidate 存在");

        object Cand(int x, int y, bool prize, bool reachable, int pathLen) =>
            Activator.CreateInstance(tCand, new Point(x, y), prize, reachable, pathLen);

        object InvokePick(params object[] items)
        {
            var listType = typeof(List<>).MakeGenericType(tCand);
            var list = Activator.CreateInstance(listType);
            var add = listType.GetMethod("Add");
            foreach (var it in items) add.Invoke(list, new[] { it });
            return mPick.Invoke(null, new[] { list });
        }

        Point TileOf(object cand) => (Point)tCand.GetProperty("Tile").GetValue(cand);

        // 原版单数年：小镇栅栏外隐藏箱 (123,58)、(114,17) 不可达，迷宫宝箱 (33,13) 可达
        var y1 = InvokePick(
            Cand(123, 58, false, false, int.MaxValue),
            Cand(114, 17, false, false, int.MaxValue),
            Cand(33, 13, true, true, 120));
        Check(y1 != null && TileOf(y1) == new Point(33, 13), "万灵节单数年跳过不可达的 (123,58)/(114,17)，选迷宫宝箱 (33,13)");

        // 原版双数年：选迷宫宝箱 (63,16)
        var y2 = InvokePick(
            Cand(123, 58, false, false, int.MaxValue),
            Cand(114, 17, false, false, int.MaxValue),
            Cand(63, 16, true, true, 180));
        Check(y2 != null && TileOf(y2) == new Point(63, 16), "万灵节双数年选迷宫宝箱 (63,16)");

        // 模组地图（如 SVE）：自定义坐标和奖品（IsFestivalPrize=false），只要可达就会被选中
        var modded = InvokePick(
            Cand(123, 58, false, false, int.MaxValue),
            Cand(90, 20, false, true, 150));
        Check(modded != null && TileOf(modded) == new Point(90, 20), "模组改过迷宫位置/奖品时，仍优先选可达宝箱");

        // 两个都可达时：有奖品宝箱则只在奖品宝箱里选
        var preferPrize = InvokePick(
            Cand(40, 40, false, true, 10),
            Cand(33, 13, true, true, 120));
        Check(preferPrize != null && TileOf(preferPrize) == new Point(33, 13), "有奖品宝箱时优先选奖品宝箱");

        // 奖品宝箱不可达，但普通隐藏箱可达：绝不去开普通隐藏箱，返回 null
        var prizeBlockedOtherReachable = InvokePick(
            Cand(123, 58, false, true, 15),
            Cand(33, 13, true, false, int.MaxValue));
        Check(prizeBlockedOtherReachable == null, "奖品宝箱不可达时返回 null，不误开其他可达的常驻隐藏箱");

        // 多个奖品宝箱都可达时选路径最短的
        var twoPrizes = InvokePick(
            Cand(63, 16, true, true, 180),
            Cand(33, 13, true, true, 95));
        Check(twoPrizes != null && TileOf(twoPrizes) == new Point(33, 13), "多个奖品宝箱都可达时选路径最短的");

        var preferShort = InvokePick(
            Cand(80, 20, false, true, 90),
            Cand(40, 20, false, true, 30));
        Check(preferShort != null && TileOf(preferShort) == new Point(40, 20), "无奖品宝箱时退回所有可达箱选路径最短的");

        // 全部不可达返回 null
        var none = InvokePick(
            Cand(123, 58, false, false, int.MaxValue),
            Cand(114, 17, false, false, int.MaxValue));
        Check(none == null, "所有候选宝箱都不可达时返回 null");
    }

    static void TestTidyKeepBestTools(Assembly asm, Type tActions)
    {
        var mMinFree = tActions.GetMethod("MinFreeSlotsForPurpose", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var mTrim = tActions.GetMethod("SelectToolsToTrimForSpace", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(mMinFree != null && mTrim != null, "GameActions.MinFreeSlotsForPurpose 与 SelectToolsToTrimForSpace 存在");

        Check((int)mMinFree.Invoke(null, new object[] { new[] { "mine" } }) == 4, "下矿整理要求至少留 4 个空位");
        Check((int)mMinFree.Invoke(null, new object[] { new[] { "fish" } }) == 2, "钓鱼整理要求至少留 2 个空位");
        Check((int)mMinFree.Invoke(null, new object[] { Array.Empty<string>() }) == 0, "无目的通用整理不因空位裁剪工具");

        var fullTools = new List<(string kind, bool usefulForPurpose, bool explicitlyKept)>
        {
            ("镐子", true, false),
            ("近战武器", true, false),
            ("斧头", false, false),
            ("锄头", false, false),
            ("水壶", false, false),
            ("鱼竿", false, false),
            ("镰刀", false, false),
            ("淘盘", false, false),
            ("挤奶桶", false, false),
            ("回城权杖", false, false),
        };

        // 24 格或 36 格背包：留 14 样东西，空位充足（10 / 22 格），一件常用工具也不存
        var trim24 = (List<string>)mTrim.Invoke(null, new object[] { fullTools, 14, 24, new[] { "mine" } });
        Check(trim24.Count == 0, "24 格背包下矿整理时每类最好工具全部留在身上，不存进箱子");

        // 12 格初期背包：留 10 样东西，只剩 2 空位，下矿需要 4 空位（差 2 格）→ 按优先级只暂存 挤奶桶、淘盘
        var trim12 = (List<string>)mTrim.Invoke(null, new object[] { fullTools, 10, 12, new[] { "mine" } });
        Check(trim12.Count == 2 && trim12[0] == "挤奶桶" && trim12[1] == "淘盘",
            $"12 格背包空位不足 4 格时按优先级只暂存 2 件用不上的工具：[{string.Join(",", trim12)}]");

        // 玩家用 keep 点名保留淘盘：跳过淘盘，改暂存下一顺位水壶
        var keepPan = fullTools.Select(t => t.kind == "淘盘" ? (t.kind, t.usefulForPurpose, true) : t).ToList();
        var trimKeepPan = (List<string>)mTrim.Invoke(null, new object[] { keepPan, 10, 12, new[] { "mine" } });
        Check(trimKeepPan.Count == 2 && !trimKeepPan.Contains("淘盘") && trimKeepPan.Contains("水壶"),
            $"keep 点名保留的工具绝不因空位紧张被暂存：[{string.Join(",", trimKeepPan)}]");

        // 绝不暂存回城权杖和下矿必需的镐子/武器
        var extremeTight = new List<(string kind, bool usefulForPurpose, bool explicitlyKept)>
        {
            ("镐子", true, false),
            ("近战武器", true, false),
            ("回城权杖", false, false),
        };
        var trimExtreme = (List<string>)mTrim.Invoke(null, new object[] { extremeTight, 11, 12, new[] { "mine" } });
        Check(trimExtreme.Count == 0, "极端紧张时也不暂存下矿必需工具或回城权杖");

        // MCP instructions 总长仍 ≤ 32768 字节
        var tMcp = asm.GetType("BlindWhaleFarmer.McpServer");
        var mBuild = tMcp.GetMethod("BuildSafeInstructions", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, Type.EmptyTypes, null);
        var res = mBuild.Invoke(null, null);
        int origBytes = (int)res.GetType().GetField("Item3").GetValue(res);
        bool truncated = (bool)res.GetType().GetField("Item2").GetValue(res);
        Check(!truncated && origBytes <= 32768, $"MCP instructions 未超限：{origBytes} / 32768 字节");
    }
}
