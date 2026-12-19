using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;

partial class Program
{
    static void TestVolcanoTravel(Assembly asm)
    {
        var exits = asm.GetType("BlindWhaleFarmer.Exits");
        var arrivalTile = exits.GetMethod("RouteArrivalTile", Any);
        var gridFor = exits.GetMethod("GetAreaGrid", Any);
        // 火山构造函数需要运行中的游戏内容管理器。离线测试沿用普通地图的基础字段。
        var map = MakeLocation("VolcanoRouteTest", false, 8, 5);
        var volcano = (VolcanoDungeon)RuntimeHelpers.GetUninitializedObject(typeof(VolcanoDungeon));
        foreach (var field in typeof(GameLocation).GetFields(Any & ~BindingFlags.Static))
            field.SetValue(volcano, field.GetValue(map));
        volcano.level = new();
        volcano.dwarfGates = new();
        volcano.startPosition = new Point(3, 3);
        volcano.endPosition = new Point(5, 2);
        volcano.waterTiles = new WaterTiles(8, 5);

        Point Arrival(string from, Point warp) => (Point)arrivalTile.Invoke(null, new object[] { from, volcano, warp });
        Check(Arrival("Caldera", new Point(20, 30)) == new Point(44, 50), "火山口捷径按第 0 层机关门内侧的实际落点规划");
        Check(Arrival("VolcanoDungeon1", Point.Zero) == volcano.endPosition, "从上层下火山时，(0,0) 表示下一层的楼梯出口");
        Check(Arrival("IslandNorth", new Point(1, 1)) == volcano.startPosition, "从岛北正门进火山时，(1,1) 表示第 0 层入口");
        Check(Arrival("IslandNorth", new Point(6, 48)) == new Point(6, 48), "从岛北西侧进火山时，保留西侧的地图落点");

        // 模拟第 0 层：机关门和岩浆可处理，后面的整面岩壁仍隔开两块区域。
        for (int y = 0; y < 5; y++)
        {
            Wall(volcano, 2, y);
            Wall(volcano, 4, y);
            Wall(volcano, 6, y);
        }
        Water(volcano, 4, 2);
        volcano.waterTiles[4, 2] = true;
        int[,] Grid() => (int[,])gridFor.Invoke(null, new object[] { volcano });
        var beforeGateSync = Grid();
        Check(beforeGateSync[1, 2] != beforeGateSync[3, 2], "火山分区：还没有同步机关门时保留地图碰撞");
        var gate = new DwarfGate();
        gate.tilePosition.Value = new Point(2, 1);
        volcano.dwarfGates.Add(gate);
        var grid = Grid();
        Check(grid[1, 2] == grid[3, 2] && grid[3, 2] == grid[5, 2], "火山分区：纳入可踩开的机关门和可浇冷的岩浆");
        Check(grid[5, 2] != grid[7, 2], "火山分区：保留岩壁隔断");

        volcano.name.Value = "VolcanoSpringTest";
        volcano.level.Value = 5;
        grid = Grid();
        Check(grid[3, 2] != grid[5, 2], "火山分区：第 5 层泉水依旧挡路");

        TestVolcanoSwitchRetry(asm);
    }

    static void TestVolcanoSwitchRetry(Assembly asm)
    {
        var outcomeType = asm.GetType("BlindWhaleFarmer.Outcome");
        var outcome = Activator.CreateInstance(outcomeType);
        var fail = outcomeType.GetMethod("Fail", Any);
        var succeed = outcomeType.GetMethod("Succeed", Any);
        var interruptedProp = outcomeType.GetProperty("InterruptedByThreat", Any);

        fail.Invoke(outcome, new object[] { "清石头时有怪靠近", true });
        Check((bool)interruptedProp.GetValue(outcome), "Outcome.Fail(interruptedByThreat: true) 标记被怪打断");
        fail.Invoke(outcome, new object[] { "走不到机关开关", false });
        Check(!(bool)interruptedProp.GetValue(outcome), "Outcome.Fail 默认不标记被怪打断");
        fail.Invoke(outcome, new object[] { "清石头时有怪靠近", true });
        succeed.Invoke(outcome, new object[] { "" });
        Check(!(bool)interruptedProp.GetValue(outcome), "Outcome.Succeed 会清掉被怪打断标记");

        var actions = asm.GetType("BlindWhaleFarmer.GameActions");
        var eval = actions.GetMethod("EvaluateVolcanoSwitchFailure", BindingFlags.Static | BindingFlags.NonPublic);
        var decisionType = eval.ReturnType;
        bool PropBool(object obj, string name) => (bool)decisionType.GetProperty(name).GetValue(obj);
        int PropInt(object obj, string name) => (int)decisionType.GetProperty(name).GetValue(obj);

        object Eval(bool byThreat, string msg, bool hurt, bool near, int pathFails, int threatInts, int maxPath = 3, int maxThreat = 10) =>
            eval.Invoke(null, new object[] { byThreat, msg, hurt, near, pathFails, threatInts, maxPath, maxThreat });

        // 被怪打断 5 次：不计入路径失败次数，也不提前放弃
        int pathFails = 0, threatInts = 0;
        for (int i = 0; i < 5; i++)
        {
            var d = Eval(true, "清石头时有怪靠近", false, true, pathFails, threatInts);
            Check(PropBool(d, "InterruptedByThreat") && PropInt(d, "PathFailures") == 0
                && PropInt(d, "ThreatInterrupts") == i + 1 && !PropBool(d, "GiveUp"),
                $"火山开关第 {i + 1} 次被怪打断不计入走不过去次数");
            pathFails = PropInt(d, "PathFailures");
            threatInts = PropInt(d, "ThreatInterrupts");
        }

        // 途中掉血或附近有怪（即使 o.Ok，没触发开关）也算被怪打断，不计路径失败
        var hurtDecision = Eval(false, null, true, false, pathFails, threatInts);
        Check(PropBool(hurtDecision, "InterruptedByThreat") && PropInt(hurtDecision, "PathFailures") == 0
            && PropInt(hurtDecision, "ThreatInterrupts") == 6 && !PropBool(hurtDecision, "GiveUp"),
            "踩开关途中掉血算被怪打断，不计入走不过去次数");

        // 被怪打断累计到上限（10 次）触发防死循环保护并放弃
        var capDecision = Eval(true, "清石头时有怪靠近", false, true, 0, 9);
        Check(PropBool(capDecision, "InterruptedByThreat") && PropInt(capDecision, "PathFailures") == 0
            && PropInt(capDecision, "ThreatInterrupts") == 10 && PropBool(capDecision, "GiveUp")
            && PropBool(capDecision, "GiveUpByThreat"),
            "同一开关被怪打断达到上限时停下放弃，防止死循环");

        // 真正走不过去（寻路失败、岩浆挡路、障碍太多）：计入路径失败，3 次后放弃
        var noPath = Eval(false, "走不到机关开关 (59,13)（路上的杂草石头清掉了也过不去）", false, true, 0, 2);
        Check(!PropBool(noPath, "InterruptedByThreat") && PropInt(noPath, "PathFailures") == 1
            && PropInt(noPath, "ThreatInterrupts") == 2 && !PropBool(noPath, "GiveUp"),
            "寻路失败即使附近有怪也计入走不过去次数");

        var lavaBlock = Eval(false, "挡路的岩浆要用水壶浇冷，但水壶没水了", false, true, 1, 2);
        Check(!PropBool(lavaBlock, "InterruptedByThreat") && PropInt(lavaBlock, "PathFailures") == 2
            && !PropBool(lavaBlock, "GiveUp"),
            "缺水浇岩浆计入走不过去次数");

        var thirdFail = Eval(false, "(58,13) 的石头打了 12 下还没清掉", false, false, 2, 2);
        Check(!PropBool(thirdFail, "InterruptedByThreat") && PropInt(thirdFail, "PathFailures") == 3
            && PropBool(thirdFail, "GiveUp") && !PropBool(thirdFail, "GiveUpByThreat"),
            "真正走不过去累计 3 次后放弃");

        TestTravelAndMineExperience(asm);
    }

    static void TestTravelAndMineExperience(Assembly asm)
    {
        var actions = asm.GetType("BlindWhaleFarmer.GameActions");

        // 1) 长途 travel_to 背包预检分类
        var classify = actions.GetMethod("ClassifyLongTravelBagCheck", Any);
        string Plan(string from, bool fromMine = false, bool fromVolcano = false, bool fromDesert = false, bool fromIsland = false,
            string target = "Farm", bool targetIsland = false, bool targetVolcano = false) =>
            classify.Invoke(null, new object[] { from, fromMine, fromVolcano, fromDesert, fromIsland, target, targetIsland, targetVolcano }).ToString();

        Check(Plan("Farm", target: "Town") == "None", "农场去小镇属于短途，不触发长途整理");
        Check(Plan("Town", target: "SeedShop") == "None", "小镇去皮埃尔店属于短途，不触发长途整理");
        Check(Plan("IslandNorth", fromIsland: true, target: "IslandSouth", targetIsland: true) == "None", "姜岛内部短途不触发长途整理");
        Check(Plan("Farm", target: "Mine") == "AutoTidyMine", "农场去矿洞出发前触发下矿整理");
        Check(Plan("Town", target: "Desert") == "None" && Plan("Farm", target: "DesertFestival") == "None", "去沙漠换东西、逛沙漠节不按骷髅洞穴整理（碎影）");
        Check(Plan("Desert", fromDesert: true, target: "Farm") == "ReturnHomeRemind", "从沙漠回农场仍只提醒");
        Check(Plan("Farm", target: "SkullCave") == "AutoTidySkull", "农场去骷髅洞穴出发前触发骷髅洞整理");
        Check(Plan("Farm", target: "IslandSouth", targetIsland: true) == "AutoTidyVolcano", "主大陆去姜岛出发前触发火山/姜岛整理");
        Check(Plan("Farm", target: "VolcanoDungeon0", targetIsland: true, targetVolcano: true) == "AutoTidyVolcano", "主大陆去火山出发前触发整理");
        Check(Plan("VolcanoDungeon7", fromVolcano: true, fromIsland: true, target: "Farm") == "ReturnHomeRemind", "从火山回农场只提醒不折返整理");
        Check(Plan("IslandSouth", fromIsland: true, target: "FarmHouse") == "ReturnHomeRemind", "从姜岛回农舍只提醒不折返整理");

        // 2) explore_mine 结束自动关奖励对话框判定
        var shouldDismiss = actions.GetMethod("ShouldAutoDismissMineNotice", Any);
        bool Dismiss(bool hasEvent, bool hasSpeaker, bool isBox, bool isQ) =>
            (bool)shouldDismiss.Invoke(null, new object[] { hasEvent, hasSpeaker, isBox, isQ });

        Check(Dismiss(false, false, true, false), "纯提示/奖励 DialogueBox 允许自动关闭");
        Check(!Dismiss(false, false, true, true), "选择题 DialogueBox 不自动关闭");
        Check(!Dismiss(false, true, true, false), "NPC 对话不自动关闭");
        Check(!Dismiss(true, false, true, false), "剧情事件中的对话框不自动关闭");
        Check(!Dismiss(false, false, false, false), "非 DialogueBox 菜单不自动关闭");

        // 4) MainThread 失败/异常后立即释放占用，下一动作可马上执行
        var mainType = asm.GetType("BlindWhaleFarmer.MainThread");
        var actionResultType = asm.GetType("BlindWhaleFarmer.ActionResult");
        var failResult = actionResultType.GetMethod("Fail", Any).Invoke(null, new object[] { "模拟失败" });
        var okResult = actionResultType.GetMethod("Success", Any).Invoke(null, new object[] { "模拟成功" });
        var main = Activator.CreateInstance(mainType, new object[] { null });
        var runAction = mainType.GetMethod("RunAction", Any);
        var tick = mainType.GetMethod("Tick", Any);
        var isBusy = mainType.GetProperty("IsBusy", Any);

        System.Collections.Generic.IEnumerable<object> FailCoro() { yield return failResult; }
        System.Collections.Generic.IEnumerable<object> ThrowCoro() { throw new InvalidOperationException("模拟异常"); }
        System.Collections.Generic.IEnumerable<object> OkCoro() { yield return okResult; }

        object InvokeRun(Func<System.Collections.Generic.IEnumerable<object>> factory, string name) =>
            runAction.Invoke(main, new object[] { factory, 10, false, false, name, false, false, false, null });

        var t1 = InvokeRun(FailCoro, "travel_to");
        tick.Invoke(main, new object[] { true });
        Check(!(bool)isBusy.GetValue(main), "动作返回 ActionResult.Fail 后 MainThread.IsBusy 立刻清零");

        var t2 = InvokeRun(ThrowCoro, "explore_mine");
        tick.Invoke(main, new object[] { true });
        Check(!(bool)isBusy.GetValue(main), "动作抛出异常后 MainThread.IsBusy 立刻清零");

        var t3 = InvokeRun(OkCoro, "move_to");
        tick.Invoke(main, new object[] { true });
        var t3Result = t3.GetType().GetProperty("Result").GetValue(t3);
        string t3Msg = (string)t3Result.GetType().GetProperty("Message").GetValue(t3Result);
        Check(t3Msg == "成功：模拟成功" && !(bool)isBusy.GetValue(main), "失败和异常后立刻调用下一个动作不会被“上一个动作还在执行”拒绝");

        // 5) 回家步行估时（不受瞬时工具/帧间隔干扰）
        var estWalk = actions.GetMethod("EstimateWalkMinutes", Any);
        int Est(double tiles, int hops, float speed, int ms = 700) =>
            (int)estWalk.Invoke(null, new object[] { tiles, hops, speed, ms });

        int volcano7Normal = Est(700, 16, 5f, 700);
        int volcano7Coffee = Est(700, 16, 6f, 700);
        int volcano7Exhausted = Est(700, 16, 2f, 700);
        int townHome = Est(120, 3, 5f, 700);
        Check(volcano7Normal is >= 250 and <= 330, $"火山第 7 层常态跑步回家估时合理（实得 {volcano7Normal} 分钟）");
        Check(volcano7Coffee < volcano7Normal, $"喝咖啡加速后估时更短（{volcano7Coffee} < {volcano7Normal}）");
        Check(volcano7Exhausted > volcano7Normal * 2, $"筋疲力尽时估时显著变长（{volcano7Exhausted}）");
        Check(townHome is >= 40 and <= 70, $"小镇回农舍估时合理（实得 {townHome} 分钟）");
    }
}
