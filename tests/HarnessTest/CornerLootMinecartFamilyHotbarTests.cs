using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;

partial class Program
{
    static void TestCornerLootMinecartFamilyHotbar(Assembly asm, Type tActions)
    {
        var flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var tPathfinder = asm.GetType("BlindWhaleFarmer.Pathfinder");
        var tObs = asm.GetType("BlindWhaleFarmer.Observer");
        var tExits = asm.GetType("BlindWhaleFarmer.Exits");
        var tExitKind = asm.GetType("BlindWhaleFarmer.ExitKind");
        var tRouteEdge = tExits?.GetNestedType("RouteEdge", BindingFlags.NonPublic | BindingFlags.Public);

        // ── 1. 角落机器/箱子斜角站位 ──
        var mSelectStand = tPathfinder?.GetMethod("SelectCardinalOrDiagonalStandTiles", flags);
        Check(mSelectStand != null, "Pathfinder.SelectCardinalOrDiagonalStandTiles 存在");
        if (mSelectStand != null)
        {
            var orth = new List<Point> { new(2, 1) };
            var diag = new List<Point> { new(3, 2) };
            var pickOrth = (List<Point>)mSelectStand.Invoke(null, new object[] { orth, diag, null });
            Check(pickOrth.Count == 1 && pickOrth[0] == new Point(2, 1), "正方向可站时优先选正方向");

            var fallbackDiag = (List<Point>)mSelectStand.Invoke(null, new object[]
            {
                orth, diag, (Func<IReadOnlyList<Point>, bool>)(pts => pts.Contains(new Point(3, 2)))
            });
            Check(fallbackDiag.Count == 1 && fallbackDiag[0] == new Point(3, 2), "正方向走不到时退回斜角站位");

            var onlyDiag = (List<Point>)mSelectStand.Invoke(null, new object[] { new List<Point>(), diag, null });
            Check(onlyDiag.Count == 1 && onlyDiag[0] == new Point(3, 2), "四面全被墙/桶堵死时选斜角站位");

            var boxedIn = (List<Point>)mSelectStand.Invoke(null, new object[] { new List<Point>(), new List<Point>(), null });
            Check(boxedIn.Count == 0, "正斜八格全堵死时返回空列表");
        }

        var mFormatMachine = tActions.GetMethod("FormatMachineListLine", flags);
        Check(mFormatMachine != null, "GameActions.FormatMachineListLine 存在");
        if (mFormatMachine != null)
        {
            string okLine = (string)mFormatMachine.Invoke(null, new object[] { "Shed (1,3)", "待收：上古水果酒", true });
            string badLine = (string)mFormatMachine.Invoke(null, new object[] { "Shed (1,4)", "待收：上古水果酒", false });
            Check(okLine == "- Shed (1,3) 待收：上古水果酒" && badLine == "- Shed (1,4) 待收：上古水果酒（走不到）",
                "list_machines 仅在正斜都走不到时标（走不到）");
        }

        string root = repo2().FullName;
        string machinesSrc = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "GameActions.Machines.cs"));
        string batchSrc = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "GameActions.BatchMachines.cs"));
        string mushSrc = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "GameActions.Mushrooms.cs"));
        string storageSrc = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "GameActions.Storage.cs"));
        string tidySrc = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "GameActions.Tidy.cs"));
        string actionsSrc = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "GameActions.cs"));
        Check(machinesSrc.Contains("GoAdjacentOrDiagonal(tile, o)")
            && machinesSrc.Contains("CanReachAdjacentOrDiagonal")
            && machinesSrc.Contains("Pathfinder.ComputeReachableTiles(Loc, Player.TilePoint)")
            && machinesSrc.Contains("Pathfinder.ComputeReachableTiles(Loc, me)")
            && batchSrc.Contains("GoAdjacentOrDiagonal(tile, outcome)")
            && mushSrc.Contains("GoAdjacentOrDiagonal(tile, outcome)")
            && storageSrc.Contains("GoAdjacentOrDiagonal(target, o)")
            && storageSrc.Contains("GoAdjacentOrDiagonal(tile, o)")
            && tidySrc.Contains("GoAdjacentOrDiagonal(tiles[next], o)")
            && actionsSrc.Contains("GoAdjacentOrDiagonal(target, o)"),
            "机器收取/批量投料/蘑菇/单个interact/箱子存取升级统一走 GoAdjacentOrDiagonal，且列表/自动找机共用单次 BFS");

        // ── 1b. 单次全图 BFS 可达判定（list_machines / FindNearestAcceptingMachine） ──
        var mReachCore = tPathfinder?.GetMethod("ComputeReachableTilesCore", flags);
        Check(mReachCore != null, "Pathfinder.ComputeReachableTilesCore 存在");
        if (mReachCore != null)
        {
            int classifyCalls = 0;
            Func<Point, int> classify = p =>
            {
                classifyCalls++;
                if ((p.X == 10 || p.X == 15) && p.Y >= 10 && p.Y <= 15) return 0;
                if ((p.Y == 10 || p.Y == 15) && p.X >= 10 && p.X <= 15) return 0;
                if (p == new Point(1, 1) || p == new Point(0, 1) || p == new Point(2, 1) || p == new Point(1, 0) || p == new Point(1, 2)) return 0;
                if (p.Y == 5) return p.X == 5 ? 2 : 0;
                return 1;
            };
            var reach = mReachCore.Invoke(null, new object[] { new Point(3, 3), 20, 20, classify, 60000 });
            var mCanReach = reach.GetType().GetMethod("CanReachAdjacentOrDiagonal");
            Check((bool)mCanReach.Invoke(reach, new object[] { new Point(1, 1) }), "单次 BFS：墙角机器斜角可达判定为 true");
            Check((bool)mCanReach.Invoke(reach, new object[] { new Point(4, 7) }), "单次 BFS：穿过可开门(2)到达对侧机器判定为 true");
            Check(!(bool)mCanReach.Invoke(reach, new object[] { new Point(12, 12) }), "单次 BFS：围栏封死区内的机器判定为 false");
            Check(classifyCalls <= 400, $"单次 BFS 每个格子最多检测 1 次碰撞（实际 {classifyCalls} <= 400）");

            var blockedDoorReach = mReachCore.Invoke(null, new object[]
            {
                new Point(2, 2), 12, 12,
                (Func<Point, int>)(p => p.Y == 5 ? 0 : 1),
                60000
            });
            Check(!(bool)mCanReach.Invoke(blockedDoorReach, new object[] { new Point(2, 8) }),
                "单次 BFS：出口触发格/上锁门封路时对侧机器判定为走不到");

            var bigReach = mReachCore.Invoke(null, new object[]
            {
                new Point(1, 1), 120, 120,
                (Func<Point, int>)(p => p == new Point(118, 118) ? 0 : 1),
                60000
            });
            Check((bool)mCanReach.Invoke(bigReach, new object[] { new Point(118, 118) }),
                "单次 BFS：大地图 120x120 远端机器不受旧 8000 上限限制，不误报走不到");
        }
        string pathfinderSrc = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "Pathfinder.cs"));
        Check(pathfinderSrc.Contains("CanReachAdjacentOrDiagonal(GameLocation loc, Point from, Point target, int maxNodes = 60000)")
            && pathfinderSrc.Contains("MapNodeBudget(loc, maxNodes, 120000)"),
            "Pathfinder 可达上限随地图大小放宽（非写死 8000）");

        // ── 1c. 骑马时机器可达按步行宽度判断，GoAdjacentOrDiagonal 仅在步行可达时下马重试 ──
        var mRetryDismount = tActions.GetMethod("ShouldDismountAndRetryAdjacentOrDiagonal", flags);
        Check(mRetryDismount != null, "GameActions.ShouldDismountAndRetryAdjacentOrDiagonal 存在");
        if (mRetryDismount != null)
        {
            Check(!(bool)mRetryDismount.Invoke(null, new object[] { true, true, false, false, true }),
                "骑马直接走到时不触发下马重试");
            Check(!(bool)mRetryDismount.Invoke(null, new object[] { false, false, false, false, true }),
                "未骑马时不触发下马重试");
            Check(!(bool)mRetryDismount.Invoke(null, new object[] { false, true, true, false, true }),
                "被界面/剧情阻断时不触发下马重试");
            Check(!(bool)mRetryDismount.Invoke(null, new object[] { false, true, false, true, true }),
                "被战斗威胁打断时不触发下马重试");
            Check(!(bool)mRetryDismount.Invoke(null, new object[] { false, true, false, false, false }),
                "步行也走不到的全堵死机器绝不先下马再报错");
            Check((bool)mRetryDismount.Invoke(null, new object[] { false, true, false, false, true }),
                "骑马进不去但步行可达的窄过道机器触发下马重试");
        }
        var mFenceMounted = tPathfinder?.GetMethod("IsSolidFenceWhileMounted", flags);
        Check(mFenceMounted != null
            && (bool)mFenceMounted.Invoke(null, new object[] { true, true, false })
            && !(bool)mFenceMounted.Invoke(null, new object[] { true, true, true })
            && !(bool)mFenceMounted.Invoke(null, new object[] { false, true, false }),
            "骑马状态下不可通行围栏直接判阻挡（绕开 Farmer.collideWith(Fence) 按朝向误放行）");
        var mFallback = tActions.GetMethod("DecideGoToAnyFallback", flags);
        var tFallbackStep = tActions.GetNestedType("GoToAnyFallbackStep", BindingFlags.NonPublic | BindingFlags.Public);
        Check(mFallback != null && tFallbackStep != null, "GameActions.DecideGoToAnyFallback 存在");
        if (mFallback != null && tFallbackStep != null)
        {
            object sWalk = Enum.Parse(tFallbackStep, "WalkNow");
            object sDismountWalk = Enum.Parse(tFallbackStep, "DismountAndWalk");
            object sClearNow = Enum.Parse(tFallbackStep, "ClearNow");
            object sDismountClear = Enum.Parse(tFallbackStep, "DismountAndClear");
            object sFail = Enum.Parse(tFallbackStep, "Fail");

            Check(Equals(mFallback.Invoke(null, new object[] { true, true, true, false, false, false, false }), sWalk),
                "骑马直接可走时直接走");
            Check(Equals(mFallback.Invoke(null, new object[] { false, true, true, false, true, false, false }), sDismountWalk),
                "骑马进不去但步行直接可达时下马走");
            Check(Equals(mFallback.Invoke(null, new object[] { false, true, true, false, false, true, true }), sClearNow),
                "宽路被杂草挡住且骑马清路能过时直接骑马清路（同 v1.1.56）");
            Check(Equals(mFallback.Invoke(null, new object[] { false, true, true, false, false, false, true }), sDismountClear),
                "窄路被杂草挡住（骑马清路不行但步行清路能过）时下马再边走边清");
            Check(Equals(mFallback.Invoke(null, new object[] { false, true, true, false, false, false, false }), sFail),
                "窄路被围栏封死（步行加清路也不通）时不下马直接失败");
            Check(Equals(mFallback.Invoke(null, new object[] { false, true, false, false, false, false, true }), sFail),
                "allowDismount=false 时不提前下马（交由外层斜角/下马重试决策）");
            Check(Equals(mFallback.Invoke(null, new object[] { false, false, true, true, false, true, true }), sFail),
                "矿洞/火山（inDungeon=true）不走户外清路分支");
            Check(Equals(mFallback.Invoke(null, new object[] { false, false, true, false, false, true, false }), sClearNow),
                "不骑马遇杂草挡路照旧直接清路");
        }
        Check(pathfinderSrc.Contains("IsPassable(loc, target.X + d.X, target.Y + d.Y, ridingHorse: false)")
            && pathfinderSrc.Contains("IsPassable(loc, p.X, p.Y, ridingHorse: false)")
            && pathfinderSrc.Contains("BlockedOnlyByAnimal(loc, p.X, p.Y, ridingHorse: false)")
            && pathfinderSrc.Contains("AdjacentStandTiles(loc, target, ridingHorse: false)")
            && pathfinderSrc.Contains("DiagonalStandTiles(loc, target, ridingHorse: false)")
            && pathfinderSrc.Contains("FindPath(loc, from, tiles.ToList(), maxNodes, ridingHorse: false)")
            && pathfinderSrc.Contains("CanReachAdjacentOrDiagonalWithClearing(")
            && actionsSrc.Contains("ShouldDismountAndRetryAdjacentOrDiagonal(")
            && actionsSrc.Contains("CanReachAdjacentOrDiagonalWithClearing(Loc, Player.TilePoint, target, ClearableObstacle)")
            && actionsSrc.Contains("FindPath(Loc, Player.TilePoint, goals, clearBudget, clearable: ClearableObstacle, ridingHorse: false) != null")
            && actionsSrc.Contains("FindPath(Loc, Player.TilePoint, goals, ridingHorse: false) != null"),
            "可达扫描、跨图筛选、单次查询统一按步行宽度判断，GoAdjacentOrDiagonal 与 GoToAny 支持步行清路下马且封死不下马");

        // ── 2. 打怪捡掉落物 & get_state 掉落物详情 ──
        var mShouldLoot = tActions.GetMethod("ShouldCollectCombatLoot", flags);
        var mLootArea = tActions.GetMethod("CombatLootArea", flags);
        var mDebrisLine = tObs?.GetMethod("FormatDebrisLine", flags);
        Check(mShouldLoot != null && mLootArea != null && mDebrisLine != null,
            "打怪拾取与掉落物摘要纯函数存在");
        if (mShouldLoot != null)
        {
            Check(!(bool)mShouldLoot.Invoke(null, new object[] { 0, false, 100, 100, 0.4f, false }), "未击杀怪时不触发战斗拾取");
            Check(!(bool)mShouldLoot.Invoke(null, new object[] { 2, true, 100, 100, 0.4f, false }), "身边有怪追时不冒险捡掉落物");
            Check(!(bool)mShouldLoot.Invoke(null, new object[] { 2, false, 35, 100, 0.4f, false }), "血量低于设定时不捡掉落物");
            Check(!(bool)mShouldLoot.Invoke(null, new object[] { 2, false, 100, 100, 0.4f, true }), "到点回家时不拖延捡掉落物");
            Check((bool)mShouldLoot.Invoke(null, new object[] { 2, false, 80, 100, 0.4f, false }), "击杀且安全血足时触发战斗拾取");
        }
        if (mLootArea != null)
        {
            var rect = (Rectangle)mLootArea.Invoke(null, new object[]
            {
                new List<Point> { new(10, 10), new(30, 30) }, new Point(12, 12), 4, 8
            });
            Check(rect.Left >= 4 && rect.Right <= 21 && rect.Top >= 4 && rect.Bottom <= 21,
                "CombatLootArea 限制拾取半径不跨全图追远掉落物：" + rect);
        }
        if (mDebrisLine != null)
        {
            Check(mDebrisLine.Invoke(null, new object[] { Array.Empty<(string, Point, bool)>(), new Point(5, 5), 6 }) == null,
                "无掉落物时 FormatDebrisLine 返回 null");
            var sample = new List<(string, Point, bool)>
            {
                ("煤炭", new Point(20, 20), true),
                ("虫肉", new Point(6, 5), true),
                ("史莱姆泥", new Point(7, 5), false),
            };
            string line = (string)mDebrisLine.Invoke(null, new object[] { sample, new Point(5, 5), 6 });
            Check(line != null && line.Contains("地上有 3 堆掉落物")
                && line.IndexOf("虫肉(6,5)", StringComparison.Ordinal) < line.IndexOf("煤炭(20,20)", StringComparison.Ordinal)
                && line.Contains("背包满了") && line.Contains("史莱姆泥"),
                "get_state 掉落物行含名称、坐标、按距离排序且提示满包项：" + line);
            var many = Enumerable.Range(0, 9).Select(i => ($"矿石{i}", new Point(5 + i, 5), true)).ToList();
            string capped = (string)mDebrisLine.Invoke(null, new object[] { many, new Point(5, 5), 6 });
            Check(capped != null && capped.Contains("…等共 9 堆") && !capped.Contains("矿石8"),
                "掉落物过多时按上限截断不撑爆 get_state：" + capped);
        }

        string advSrc = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "GameActions.Adventure.cs"));
        string volSrc = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "GameActions.Volcano.cs"));
        Check(advSrc.Contains("CollectCombatLoot(killTiles, minHealth, st)") && advSrc.Contains("打怪捡到：") && volSrc.Contains("打怪捡到："),
            "Fight / ExploreMine / ExploreVolcano 均已接入打怪捡掉落物与结果汇报");

        // ── 3. travel_to 加权选路（计入矿车与图内步数） ──
        var mTransCost = tExits?.GetMethod("ExitTransitionCost", flags);
        var mLegSteps = tExits?.GetMethod("EstimateLegSteps", flags);
        var mWeighted = tExits?.GetMethod("PlanWeightedRoute", flags);
        Check(mTransCost != null && mLegSteps != null && mWeighted != null && tRouteEdge != null,
            "Exits 加权选路纯函数存在");
        if (mTransCost != null && mLegSteps != null && mWeighted != null && tExitKind != null && tRouteEdge != null)
        {
            object kindWarp = Enum.Parse(tExitKind, "Warp");
            object kindDoor = Enum.Parse(tExitKind, "Door");
            object kindCart = Enum.Parse(tExitKind, "Minecart");
            object kindBus = Enum.Parse(tExitKind, "Bus");

            int cWarp = (int)mTransCost.Invoke(null, new object[] { kindWarp, 0, false });
            int cFreeCart = (int)mTransCost.Invoke(null, new object[] { kindCart, 0, false });
            int cPaidCart = (int)mTransCost.Invoke(null, new object[] { kindCart, 50, false });
            int cBus = (int)mTransCost.Invoke(null, new object[] { kindBus, 500, false });
            int cFriend = (int)mTransCost.Invoke(null, new object[] { kindDoor, 0, true });
            Check(cWarp < cFreeCart && cFreeCart < cPaidCart && cPaidCart < cBus && cFriend > cWarp,
                $"出口切换代价梯度合理：warp={cWarp} < freeCart={cFreeCart} < paidCart50={cPaidCart} < bus={cBus}, friend={cFriend}");

            int dKnown = (int)mLegSteps.Invoke(null, new object[] { new Point(10, 10), new Point(25, 15), true });
            int dUnknown = (int)mLegSteps.Invoke(null, new object[] { Point.Zero, new Point(25, 15), true });
            Check(dKnown == 20 && dUnknown == 40, $"图内步数估算与未知落点兜底正确：known={dKnown}, unknown={dUnknown}");

            object MakeEdge(string target, int tArea, Point exitTile, Point arrTile, object kind, int price, bool friend, int idx) =>
                Activator.CreateInstance(tRouteEdge, new object[] { target, tArea, exitTile, arrTile, kind, price, friend, idx });

            // 构造模拟图：BusStop -> Town(西门0,54 / 矿车105,80)，Town -> Blacksmith(94,81) / SeedShop(43,56)
            List<int> RunGraph(bool minecartUnlocked, int cartPrice, string startLoc, Point startPt, string targetLoc, Point? targetPt)
            {
                var edgeType = tRouteEdge;
                var listType = typeof(List<>).MakeGenericType(edgeType);
                var funcType = typeof(Func<,,,>).MakeGenericType(typeof(string), typeof(int), typeof(Point), typeof(IEnumerable<>).MakeGenericType(edgeType));

                Func<string, int, Point, System.Collections.IEnumerable> builder = (loc, area, pt) =>
                {
                    var list = (System.Collections.IList)Activator.CreateInstance(listType);
                    if (loc == "BusStop")
                    {
                        list.Add(MakeEdge("Town", 1, new Point(34, 11), new Point(0, 54), kindWarp, 0, false, 1));
                        if (minecartUnlocked)
                        {
                            list.Add(MakeEdge("Town", 1, new Point(14, 4), new Point(105, 80), kindCart, cartPrice, false, 2));
                            list.Add(MakeEdge("Mine", 1, new Point(14, 4), new Point(13, 9), kindCart, cartPrice, false, 3));
                        }
                    }
                    else if (loc == "Town")
                    {
                        list.Add(MakeEdge("Blacksmith", 1, new Point(94, 81), new Point(5, 19), kindDoor, 0, false, 10));
                        list.Add(MakeEdge("SeedShop", 1, new Point(43, 56), new Point(6, 29), kindDoor, 0, false, 11));
                        list.Add(MakeEdge("Mountain", 1, new Point(80, 0), new Point(15, 40), kindWarp, 0, false, 12));
                        if (minecartUnlocked)
                            list.Add(MakeEdge("Mine", 1, new Point(105, 79), new Point(13, 9), kindCart, cartPrice, false, 13));
                    }
                    else if (loc == "Mountain")
                    {
                        list.Add(MakeEdge("Mine", 1, new Point(54, 6), new Point(18, 13), kindWarp, 0, false, 20));
                    }
                    return list;
                };

                // 用强类型委托包装
                var helper = typeof(Program).GetMethod(nameof(InvokeWeightedRoute), BindingFlags.Static | BindingFlags.NonPublic)
                    .MakeGenericMethod(edgeType);
                return (List<int>)helper.Invoke(null, new object[] { mWeighted, startLoc, 1, startPt, targetLoc, 0, targetPt, builder });
            }

            var busToBlacksmithCart = RunGraph(true, 0, "BusStop", new Point(20, 10), "Blacksmith", null);
            Check(busToBlacksmithCart != null && busToBlacksmithCart.SequenceEqual(new[] { 2, 10 }),
                "矿车开通时：巴士站→铁匠铺选坐矿车（到镇东105,80再进铁匠铺）");

            var busToBlacksmithWalk = RunGraph(false, 0, "BusStop", new Point(20, 10), "Blacksmith", null);
            Check(busToBlacksmithWalk != null && busToBlacksmithWalk.SequenceEqual(new[] { 1, 10 }),
                "矿车未开通时：巴士站→铁匠铺照旧步行");

            var busToPierre = RunGraph(true, 0, "BusStop", new Point(20, 10), "SeedShop", null);
            Check(busToPierre != null && busToPierre.SequenceEqual(new[] { 1, 11 }),
                "巴士站→皮埃尔杂货店：镇西步行更近，不绕远坐矿车到镇东");

            var townToMineCart = RunGraph(true, 0, "Town", new Point(43, 57), "Mine", null);
            Check(townToMineCart != null && townToMineCart.SequenceEqual(new[] { 13 }),
                "镇上→矿洞：选镇东矿车直达矿洞而非绕山上步行");

            var busToBlacksmithExpensiveCart = RunGraph(true, 200, "BusStop", new Point(20, 10), "Blacksmith", null);
            Check(busToBlacksmithExpensiveCart != null && busToBlacksmithExpensiveCart.SequenceEqual(new[] { 1, 10 }),
                "高票价模组矿车（200g）不为省路程乱花钱，选步行");

            // ── 3b. 骑马选矿车策略、RouteCache 骑马键、骑马回家估时 ──
            var mTransRider = tExits?.GetMethod("ExitTransitionCostForRider", flags);
            var mWeightedRider = tExits?.GetMethod("PlanWeightedRouteForRider", flags);
            var mCacheKey = tExits?.GetMethod("BuildRouteCacheKey", flags);
            var mHorseLeftNote = tActions.GetMethod("FormatHorseLeftAtMinecartNote", flags);
            var mSustained = tActions.GetMethod("SustainedWalkSpeed", flags);
            var mMixedWalk = tActions.GetMethod("EstimateMixedWalkMinutes", flags);
            Check(mTransRider != null && mWeightedRider != null && mCacheKey != null
                && mHorseLeftNote != null && mSustained != null && mMixedWalk != null,
                "骑马矿车选路、缓存键、留马提示与骑马估时纯函数均存在");
            if (mTransRider != null && mWeightedRider != null && mCacheKey != null
                && mHorseLeftNote != null && mSustained != null && mMixedWalk != null)
            {
                int cRideCart = (int)mTransRider.Invoke(null, new object[] { kindCart, 0, false, true });
                int cFootCart = (int)mTransRider.Invoke(null, new object[] { kindCart, 0, false, false });
                Check(cRideCart >= 1_000_000 && cFootCart == 12,
                    $"骑马坐矿车加极大惩罚（{cRideCart}），下马仍为免费矿车代价（{cFootCart}）");

                List<int> RunRiderGraph(bool riding, string startLoc, Point startPt, string targetLoc)
                {
                    var edgeType = tRouteEdge;
                    var listType = typeof(List<>).MakeGenericType(edgeType);
                    Func<string, int, Point, System.Collections.IEnumerable> builder = (loc, area, pt) =>
                    {
                        var list = (System.Collections.IList)Activator.CreateInstance(listType);
                        if (loc == "BusStop")
                        {
                            list.Add(MakeEdge("Town", 1, new Point(34, 11), new Point(0, 54), kindWarp, 0, false, 1));
                            list.Add(MakeEdge("Town", 1, new Point(14, 4), new Point(105, 80), kindCart, 0, false, 2));
                            list.Add(MakeEdge("QuarryOnly", 1, new Point(14, 4), new Point(124, 12), kindCart, 0, false, 3));
                        }
                        else if (loc == "Town")
                        {
                            list.Add(MakeEdge("Blacksmith", 1, new Point(94, 81), new Point(5, 19), kindDoor, 0, false, 10));
                            list.Add(MakeEdge("Mountain", 1, new Point(80, 0), new Point(15, 40), kindWarp, 0, false, 12));
                            list.Add(MakeEdge("Mine", 1, new Point(105, 79), new Point(13, 9), kindCart, 0, false, 13));
                        }
                        else if (loc == "Mountain")
                        {
                            list.Add(MakeEdge("Mine", 1, new Point(54, 6), new Point(18, 13), kindWarp, 0, false, 20));
                        }
                        return list;
                    };
                    var helper = typeof(Program).GetMethod(nameof(InvokeWeightedRouteForRider), BindingFlags.Static | BindingFlags.NonPublic)
                        .MakeGenericMethod(edgeType);
                    return (List<int>)helper.Invoke(null, new object[] { mWeightedRider, startLoc, 1, startPt, targetLoc, 0, null, builder, riding });
                }

                var rideToSmith = RunRiderGraph(true, "BusStop", new Point(20, 10), "Blacksmith");
                var footToSmith = RunRiderGraph(false, "BusStop", new Point(20, 10), "Blacksmith");
                Check(rideToSmith != null && rideToSmith.SequenceEqual(new[] { 1, 10 })
                    && footToSmith != null && footToSmith.SequenceEqual(new[] { 2, 10 }),
                    "骑马时不坐矿车改走步行路 [1,10]；下马后走矿车 [2,10]");

                var rideToMine = RunRiderGraph(true, "Town", new Point(43, 57), "Mine");
                var footToMine = RunRiderGraph(false, "Town", new Point(43, 57), "Mine");
                Check(rideToMine != null && rideToMine.SequenceEqual(new[] { 12, 20 })
                    && footToMine != null && footToMine.SequenceEqual(new[] { 13 }),
                    "镇上→矿洞：骑马走山上不丢马 [12,20]，下马坐矿车直达 [13]");

                var rideToIsolated = RunRiderGraph(true, "BusStop", new Point(20, 10), "QuarryOnly");
                Check(rideToIsolated != null && rideToIsolated.SequenceEqual(new[] { 3 }),
                    "只有坐矿车才到得了的目标，骑马时仍能回退选矿车 [3]");

                string kRide = (string)mCacheKey.Invoke(null, new object[] { "Farm", new Point(64, 15), "Town", null, null, false, true, 8u, 1030, 5000, 3, 3, 10 });
                string kFoot = (string)mCacheKey.Invoke(null, new object[] { "Farm", new Point(64, 15), "Town", null, null, false, false, 8u, 1030, 5000, 3, 3, 10 });
                Check(kRide != kFoot, "RouteCache 键区分是否骑马，上下马后不会命中旧路线");

                string leftNote = (string)mHorseLeftNote.Invoke(null, new object[] { "BusStop", new Point(14, 4) });
                Check(leftNote.Contains("BusStop") && leftNote.Contains("(14,4)"), "被迫坐矿车时留马提示写清地点与坐标：" + leftNote);

                float spdRide = (float)mSustained.Invoke(null, new object[] { 5, 0f, 0f, true, false, false });
                float spdFoot = (float)mSustained.Invoke(null, new object[] { 5, 0f, 100f, false, false, false });
                float spdExhausted = (float)mSustained.Invoke(null, new object[] { 5, 0f, 0f, false, false, false });
                Check(Math.Abs(spdRide - 9.6f) < 0.01f && Math.Abs(spdFoot - 5f) < 0.01f && Math.Abs(spdExhausted - 2f) < 0.01f,
                    $"骑马与步行速度符合原版：ride={spdRide}, foot={spdFoot}, exhausted={spdExhausted}");

                int minRideHome = (int)mMixedWalk.Invoke(null, new object[] { 150.0, 10.0, 3, spdRide, spdFoot, 700 });
                int minFootHome = (int)mMixedWalk.Invoke(null, new object[] { 0.0, 160.0, 3, spdRide, spdFoot, 700 });
                Check(minRideHome < minFootHome, $"骑马回家估时（{minRideHome}分）合理快于同路步行（{minFootHome}分）");
            }

            var mVanillaCart = tExits?.GetMethod("VanillaMinecartExcludeId", flags);
            var mExitAreaOk = tExits?.GetMethod("IsExitAreaReachable", flags);
            Check(mVanillaCart != null && mExitAreaOk != null, "VanillaMinecartExcludeId 与 IsExitAreaReachable 存在");
            if (mVanillaCart != null && mExitAreaOk != null)
            {
                Check((string)mVanillaCart.Invoke(null, new object[] { "BusStop", 958, -1 }) == "Bus"
                    && (string)mVanillaCart.Invoke(null, new object[] { "Town", -1, 1080 }) == "Town"
                    && (string)mVanillaCart.Invoke(null, new object[] { "Mountain", 1081, -1 }) == "Quarry"
                    && mVanillaCart.Invoke(null, new object[] { "Farm", 958, -1 }) == null,
                    "原版三处图块矿车（BusStop/Town/Mountain 958/1080/1081）识别正确");
                Check(!(bool)mExitAreaOk.Invoke(null, new object[] { 1, 0, kindWarp })
                    && (bool)mExitAreaOk.Invoke(null, new object[] { 1, 1, kindWarp })
                    && (bool)mExitAreaOk.Invoke(null, new object[] { 1, 0, kindDoor }),
                    "有效区域图上嵌在墙后的 Warp（area=0）会被排除，门类出口不受误杀");
            }
        }

        string exitsSrc = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "Exits.cs"));
        Check(exitsSrc.Contains("RouteCache.Clear()") && exitsSrc.Contains("PlanWeightedRouteForRider(")
            && exitsSrc.Contains("BuildRouteCacheKey(")
            && actionsSrc.Contains("Exits.PlanRoute(from, home.NameOrUniqueName, targetTile: bed, startTile: cur, ridingHorse: riding)")
            && actionsSrc.Contains("Exits.PlanRoute(map, farm.NameOrUniqueName, ridingHorse: riding)")
            && actionsSrc.Contains("FormatHorseLeftAtMinecartNote(")
            && actionsSrc.Contains("if (exit.Kind == ExitKind.Bus || BedtimeExitPath(map, tile, exit) is not { } path)"),
            "Exits 缓存、骑马矿车策略、留马提示、估时 EstimateMinutesToBed 与 BedtimeFarmArrival 均已对齐");

        // ── 4. 齐先生鱼王二代攻略与订单提示 ──
        var mSpecialHint = tActions.GetMethod("OrderSpecialGuideHint", flags);
        Check(mSpecialHint != null, "GameActions.OrderSpecialGuideHint 存在");
        if (mSpecialHint != null)
        {
            string hKey = (string)mSpecialHint.Invoke(null, new object[] { "QiChallenge8", "" });
            string hRule = (string)mSpecialHint.Invoke(null, new object[] { "Custom", "LEGENDARY_FAMILY" });
            string hOther = (string)mSpecialHint.Invoke(null, new object[] { "Caroline", "" });
            Check(hKey != null && hKey.Contains("get_guide topic=钓鱼") && hKey.Contains("3 天") && hKey.Contains("训练用鱼竿"),
                "QiChallenge8 大家族订单带攻略与关键规则提示：" + hKey);
            Check(hRule != null && hRule.Contains("get_guide topic=钓鱼"), "LEGENDARY_FAMILY 规则同样命中提示");
            Check(hOther == null, "无关特别订单不误加大家族提示");
        }

        string fishGuide = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "guide", "钓鱼.md"));
        string islandGuide = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "guide", "姜岛.md"));
        Check(fishGuide.Contains("大家族") && fishGuide.Contains("绯红鱼之子") && fishGuide.Contains("(O)898")
            && fishGuide.Contains("雌鮟鱇鱼") && fishGuide.Contains("(O)899")
            && fishGuide.Contains("传说之鱼二代") && fishGuide.Contains("(O)900")
            && fishGuide.Contains("放射性鲤鱼") && fishGuide.Contains("(O)901")
            && fishGuide.Contains("小冰川鱼") && fishGuide.Contains("(O)902")
            && fishGuide.Contains("(58,87)") && fishGuide.Contains("20 颗齐钻") && fishGuide.Contains("可无限重复钓")
            && islandGuide.Contains("大家族") && islandGuide.Contains("get_guide topic=钓鱼"),
            "钓鱼攻略与姜岛攻略完整收录五条传说鱼二代及核实数据");

        // ── 5. 整理背包第一排重排 ──
        var tHotbarCat = tActions.GetNestedType("HotbarCategory", BindingFlags.NonPublic | BindingFlags.Public);
        var mClassify = tActions.GetMethod("ClassifyHotbarItem", flags, null,
            new[] { typeof(bool), typeof(bool), typeof(int), typeof(string), typeof(string) }, null);
        var mPerm = tActions.GetMethod("ComputeHotbarPermutation", flags);
        Check(tHotbarCat != null && mClassify != null && mPerm != null, "背包第一排重排纯函数存在");
        if (tHotbarCat != null && mClassify != null && mPerm != null)
        {
            object cTool = Enum.Parse(tHotbarCat, "ToolOrWeapon");
            object cFood = Enum.Parse(tHotbarCat, "Food");
            object cBomb = Enum.Parse(tHotbarCat, "Bomb");
            object cStair = Enum.Parse(tHotbarCat, "Staircase");
            object cOther = Enum.Parse(tHotbarCat, "Other");
            object cEmpty = Enum.Parse(tHotbarCat, "Empty");

            Check(Equals(mClassify.Invoke(null, new object[] { false, true, -300, "(T)Pickaxe", "Pickaxe" }), cTool), "工具归为 ToolOrWeapon");
            Check(Equals(mClassify.Invoke(null, new object[] { false, false, 45, "(O)206", "Pizza" }), cFood), "可食用食物归为 Food");
            Check(Equals(mClassify.Invoke(null, new object[] { false, false, -300, "(O)287", "Bomb" }), cBomb), "炸弹归为 Bomb");
            Check(Equals(mClassify.Invoke(null, new object[] { false, false, -300, "(BC)71", "Staircase" }), cStair), "楼梯 (BC)71 归为 Staircase");
            Check(Equals(mClassify.Invoke(null, new object[] { false, false, -300, "(O)388", "Wood" }), cOther), "木材归为 Other");
            Check(Equals(mClassify.Invoke(null, new object[] { true, false, -300, null, null }), cEmpty), "空格归为 Empty");

            Array MakeCats(params object[] items)
            {
                var arr = Array.CreateInstance(tHotbarCat, items.Length);
                for (int i = 0; i < items.Length; i++) arr.SetValue(items[i], i);
                return arr;
            }
            bool IsBijection(int[] perm, int n) => perm.Length == n && perm.OrderBy(x => x).SequenceEqual(Enumerable.Range(0, n));

            // 24 格乱序背包：工具/食物/炸弹/楼梯/杂物/空格
            var bag24 = new object[24];
            for (int i = 0; i < 24; i++) bag24[i] = cEmpty;
            bag24[0] = cOther;
            bag24[2] = cFood;
            bag24[4] = cTool;
            bag24[10] = cStair;
            bag24[13] = cTool;
            bag24[15] = cBomb;
            bag24[18] = cFood;
            bag24[20] = cOther;
            var p24 = (int[])mPerm.Invoke(null, new object[] { MakeCats(bag24), 24 });
            Check(IsBijection(p24, 24), "24 格背包重排结果是严格双射（无丢失无重复）");
            // 顺序应为：工具(4,13) → 食物(2,18) → 炸弹(15) → 楼梯(10)；且第一排里的工具(4)在前、食物(2)在前
            Check(p24[0] == 4 && p24[1] == 13 && p24[2] == 2 && p24[3] == 18 && p24[4] == 15 && p24[5] == 10 && p24[20] == 20,
                $"第一排顺序正确且后排杂物(20)原地不动：[{string.Join(",", p24.Take(7))}]");

            // 二次重排幂等性检查
            var bag24After = new object[24];
            for (int i = 0; i < 24; i++) bag24After[i] = bag24[p24[i]];
            var p24Second = (int[])mPerm.Invoke(null, new object[] { MakeCats(bag24After), 24 });
            Check(Enumerable.Range(0, 24).All(i => p24Second[i] == i), "连续整理第二次不再变动（100% 幂等）");

            // 12 格满背包测试
            var bag12 = new object[] { cOther, cStair, cBomb, cFood, cTool, cOther, cTool, cFood, cOther, cOther, cOther, cOther };
            var p12 = (int[])mPerm.Invoke(null, new object[] { MakeCats(bag12), 12 });
            Check(IsBijection(p12, 12) && p12[0] == 4 && p12[1] == 6 && p12[2] == 3 && p12[3] == 7 && p12[4] == 2 && p12[5] == 1,
                "12 格背包重排双射且顺序正确");

            // 36 格超出第一排（14 个优先项）溢出顺延到第 13-14 格
            var bag36 = new object[36];
            for (int i = 0; i < 36; i++) bag36[i] = cEmpty;
            for (int i = 0; i < 10; i++) bag36[20 + i] = cTool;
            bag36[0] = cFood; bag36[1] = cFood; bag36[2] = cBomb; bag36[3] = cStair;
            var p36 = (int[])mPerm.Invoke(null, new object[] { MakeCats(bag36), 36 });
            Check(IsBijection(p36, 36)
                && Enumerable.Range(0, 10).All(i => Equals(bag36[p36[i]], cTool))
                && Equals(bag36[p36[10]], cFood) && Equals(bag36[p36[11]], cFood)
                && Equals(bag36[p36[12]], cBomb) && Equals(bag36[p36[13]], cStair),
                "36 格背包第一排装不下时多出的炸弹/楼梯按顺序顺延至第 13-14 格");
        }

        string modEntrySrc = File.ReadAllText(Path.Combine(root, "BlindWhaleFarmer", "ModEntry.cs"));
        Check(tidySrc.Contains("IsPlayerInControl?.Invoke() == true")
            && tidySrc.Contains("Player.CurrentToolIndex = i;")
            && modEntrySrc.Contains("GameActions.IsPlayerInControl = () => PlayerInControl;"),
            "玩家 F7 接管时不做背包重排，且重排后保持当前手持为同一件物品");
    }

    private static List<int> InvokeWeightedRoute<TEdge>(
        MethodInfo mWeighted,
        string startLoc, int startArea, Point startPt,
        string targetLoc, int targetArea, Point? targetPt,
        Func<string, int, Point, System.Collections.IEnumerable> builder)
    {
        Func<string, int, Point, IEnumerable<TEdge>> typed = (l, a, p) => builder(l, a, p).Cast<TEdge>();
        var res = mWeighted.Invoke(null, new object[] { startLoc, startArea, startPt, targetLoc, targetArea, targetPt, typed, 24 });
        return (List<int>)res.GetType().GetField("Item1").GetValue(res);
    }

    private static List<int> InvokeWeightedRouteForRider<TEdge>(
        MethodInfo mWeighted,
        string startLoc, int startArea, Point startPt,
        string targetLoc, int targetArea, Point? targetPt,
        Func<string, int, Point, System.Collections.IEnumerable> builder,
        bool ridingHorse)
    {
        Func<string, int, Point, IEnumerable<TEdge>> typed = (l, a, p) => builder(l, a, p).Cast<TEdge>();
        var res = mWeighted.Invoke(null, new object[] { startLoc, startArea, startPt, targetLoc, targetArea, targetPt, typed, ridingHorse, 24 });
        return (List<int>)res.GetType().GetField("Item1").GetValue(res);
    }
}
