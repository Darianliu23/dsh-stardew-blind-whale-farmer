using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;

partial class Program
{
    static async Task TestCoalesceScytheAndRarecrow(Assembly asm, Type tMain, Type tActions, System.Text.Json.Nodes.JsonArray schema)
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
        var tUtil = asm.GetType("BlindWhaleFarmer.Util");
        var tActionResult = asm.GetType("BlindWhaleFarmer.ActionResult");
        var tCompletion = asm.GetType("BlindWhaleFarmer.ActionCompletion");

        // ── 1. sleep / rest / wait 同名并入等待 ──
        var canJoin = tMain.GetMethod("CanJoinRunningAction", flags);
        var fmtJoined = tMain.GetMethod("FormatJoinedResult", flags);
        bool Join(string running, string incoming) => (bool)canJoin.Invoke(null, new object[] { running, incoming });
        string Fmt(string name, string msg) => (string)fmtJoined.Invoke(null, new object[] { name, msg });

        Check(Join("wait", "wait"), "wait 同名可并入");
        Check(Join("sleep", "sleep"), "sleep 同名可并入");
        Check(Join("rest", "rest"), "rest 同名可并入");
        Check(!Join("sleep", "rest"), "sleep 和 rest 不同名不可并入");
        Check(!Join("sleep", "move_to"), "sleep 中来 move_to 拒绝");
        Check(!Join("move_to", "move_to"), "普通动作同名不可并入");
        Check(!Join(null, "sleep"), "无正在跑的动作不可并入");

        string sleepJoined = Fmt("sleep", "成功：已睡到第 2 天早上");
        Check(sleepJoined.StartsWith("成功：") && sleepJoined.Contains("接着等上一次的 sleep") && sleepJoined.Contains("未重复执行") && sleepJoined.Contains("第 2 天早上"),
            "sleep 并入结果文字明确提示未重复执行：" + sleepJoined);
        string restJoined = Fmt("rest", "成功：歇了 30 分钟");
        Check(restJoined.StartsWith("成功：") && restJoined.Contains("接着等上一次的 rest") && restJoined.Contains("未重复执行"),
            "rest 并入结果文字明确提示未重复执行：" + restJoined);
        string sleepFail = Fmt("sleep", "失败：还没到 18:00");
        Check(sleepFail.StartsWith("失败：") && sleepFail.Contains("接着等上一次的 sleep"),
            "sleep 失败时并入结果文字同样保留说明：" + sleepFail);
        string waitJoined = Fmt("wait", "成功：等了 10 分钟");
        Check(waitJoined.Contains("合并成了一次"), "wait 并入沿用原提示：" + waitJoined);

        // 实跑 MainThread.RunAction + Tick：sleep 跑着时再来 sleep 并入、再来 move_to 拒绝；rest 同理
        var main = Activator.CreateInstance(tMain, new object[] { null });
        var runAction = tMain.GetMethod("RunAction");
        var tick = tMain.GetMethod("Tick");
        var okResult = tActionResult.GetMethod("Success").Invoke(null, new object[] { "睡醒了" });
        IEnumerable<object> TwoTickCoroutine()
        {
            yield return null;
            yield return okResult;
        }
        Task RunNamed(string name, Func<IEnumerable<object>> factory) =>
            (Task)runAction.Invoke(main, new object[] { factory, 10, false, false, name, false, false, false, null });

        // F7 在排队之后、第一次 Tick 之前到达。即使马上交还，只有新一轮动作能开始。
        void TakeOver() => tMain.GetMethod("CancelCurrent").Invoke(main, new object[] { "玩家按 F7 接管了游戏" });
        string MessageOf(Task task) => (string)tCompletion.GetProperty("Message").GetValue(task.GetType().GetProperty("Result").GetValue(task));
        int starts = 0;
        IEnumerable<object> PendingAction()
        {
            starts++;
            yield return okResult;
        }
        var beforeTakeover = RunNamed("sleep", PendingAction);
        TakeOver();
        var afterHandback = RunNamed("sleep", PendingAction);
        tick.Invoke(main, new object[] { true });
        Check(beforeTakeover.IsCompletedSuccessfully && MessageOf(beforeTakeover).StartsWith("失败：")
            && afterHandback.IsCompletedSuccessfully && MessageOf(afterHandback).StartsWith("成功：") && starts == 1,
            "接管时已排队的动作不能起步或并入，交还后的新请求正常完成");

        // 还有一类请求正等待主线程读取现场，接管时甚至没有调用 RunAction。
        var tTools = asm.GetType("BlindWhaleFarmer.Tools");
        var tools = Activator.CreateInstance(tTools, new object[] { main, null, null });
        tTools.GetProperty("IsWorldReadyCheck", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(tools, (Func<bool>)(() => true));
        var preparing = (Task<string>)tTools.GetMethod("Execute").Invoke(tools, new object[] { "move_to", "{\"x\":5,\"y\":6}" });
        Check(!preparing.IsCompleted, "模拟 F7 前，move_to 仍在等主线程读取现场");
        TakeOver();
        for (int i = 0; i < 100 && !preparing.IsCompleted; i++)
        {
            tick.Invoke(main, new object[] { false });
            await Task.Delay(5);
        }
        Check(preparing.IsCompletedSuccessfully && preparing.Result.StartsWith("失败：") && preparing.Result.Contains("接管"),
            "异步准备中的旧动作在交还后仍因接管被拒绝，不进入世界就绪检查");

        bool postAction = false;
        var running = (Task)runAction.Invoke(main, new object[]
        {
            (Func<IEnumerable<object>>)TwoTickCoroutine, 10, false, false, "move_to", false, false, false,
            (Action)(() => postAction = true)
        });
        tick.Invoke(main, new object[] { true });
        TakeOver();
        tick.Invoke(main, new object[] { true });
        Check(running.IsCompletedSuccessfully && MessageOf(running).Contains("玩家按 F7 接管"),
            "接管时正在执行的动作立即停止并保留中止原因");
        Check(!postAction, "玩家接管后不执行自动换装或领奖等后处理");

        var t1 = RunNamed("sleep", TwoTickCoroutine);
        tick.Invoke(main, new object[] { true }); // dequeue & start t1 (yield null)
        var t2 = RunNamed("sleep", TwoTickCoroutine);
        var t3 = RunNamed("move_to", TwoTickCoroutine);
        tick.Invoke(main, new object[] { true }); // dequeue t2(join) & t3(reject), advance t1 -> Finish
        await Task.WhenAll(t1, t2, t3);

        object c1 = t1.GetType().GetProperty("Result").GetValue(t1);
        object c2 = t2.GetType().GetProperty("Result").GetValue(t2);
        object c3 = t3.GetType().GetProperty("Result").GetValue(t3);
        string m1 = (string)tCompletion.GetProperty("Message").GetValue(c1);
        string m2 = (string)tCompletion.GetProperty("Message").GetValue(c2);
        string m3 = (string)tCompletion.GetProperty("Message").GetValue(c3);
        bool j1 = (bool)tCompletion.GetProperty("Joined").GetValue(c1);
        bool j2 = (bool)tCompletion.GetProperty("Joined").GetValue(c2);
        Check(!j1 && m1 == "成功：睡醒了", "主 sleep 正常完成且 Joined=false：" + m1);
        Check(j2 && m2.Contains("接着等上一次的 sleep") && m2.Contains("睡醒了"), "重复 sleep 并入等待且 Joined=true：" + m2);
        Check(m3.StartsWith("失败：上一个动作（sleep"), "sleep 执行中其他动作仍被拒绝：" + m3);

        // rest 同理
        var r1 = RunNamed("rest", TwoTickCoroutine);
        tick.Invoke(main, new object[] { true });
        var r2 = RunNamed("rest", TwoTickCoroutine);
        tick.Invoke(main, new object[] { true });
        await Task.WhenAll(r1, r2);
        object rc2 = r2.GetType().GetProperty("Result").GetValue(r2);
        Check((bool)tCompletion.GetProperty("Joined").GetValue(rc2)
            && ((string)tCompletion.GetProperty("Message").GetValue(rc2)).Contains("接着等上一次的 rest"),
            "重复 rest 并入等待且 Joined=true");

        // ── 1b. sleep 断连与打断重发防重复睡两次 ──
        var disconnectTokenField = tMain.GetField("CallerDisconnectToken", flags);
        var disconnectLocal = (AsyncLocal<CancellationToken>)disconnectTokenField.GetValue(null);
        Task RunNamedWithToken(string name, Func<IEnumerable<object>> factory, CancellationToken ct)
        {
            var prev = disconnectLocal.Value;
            disconnectLocal.Value = ct;
            try { return RunNamed(name, factory); }
            finally { disconnectLocal.Value = prev; }
        }
        IEnumerable<object> ThreeTickCoroutine()
        {
            yield return null;
            yield return null;
            yield return okResult;
        }

        // 情况 A：单调用方断连 -> 中止正在执行的动作
        using (var ctsSolo = new CancellationTokenSource())
        {
            var sSolo = RunNamedWithToken("sleep", ThreeTickCoroutine, ctsSolo.Token);
            tick.Invoke(main, new object[] { true });
            ctsSolo.Cancel();
            tick.Invoke(main, new object[] { true });
            await sSolo;
            string soloMsg = (string)tCompletion.GetProperty("Message").GetValue(sSolo.GetType().GetProperty("Result").GetValue(sSolo));
            Check(soloMsg.StartsWith("失败：MCP 客户端断开了连接"), "单调用方断连仍中止当前动作：" + soloMsg);
        }

        // 情况 B：第一个 sleep 断连前第二个 sleep 已并入 -> 第一个断连不误杀动作，第二个正常等到“睡醒了”
        using (var cts1 = new CancellationTokenSource())
        using (var cts2 = new CancellationTokenSource())
        {
            var s1 = RunNamedWithToken("sleep", ThreeTickCoroutine, cts1.Token);
            tick.Invoke(main, new object[] { true }); // tick 1
            var s2 = RunNamedWithToken("sleep", ThreeTickCoroutine, cts2.Token);
            tick.Invoke(main, new object[] { true }); // s2 joins, tick 2
            cts1.Cancel();                            // 旧连接迟到断连
            tick.Invoke(main, new object[] { true }); // 处理断连并推进 tick 3 -> 正常睡醒
            await Task.WhenAll(s1, s2);
            object cs1 = s1.GetType().GetProperty("Result").GetValue(s1);
            object cs2 = s2.GetType().GetProperty("Result").GetValue(s2);
            string ms1 = (string)tCompletion.GetProperty("Message").GetValue(cs1);
            string ms2 = (string)tCompletion.GetProperty("Message").GetValue(cs2);
            Check(ms1.StartsWith("失败：MCP 客户端断开了连接"), "旧连接收到断连结果：" + ms1);
            Check(ms2.StartsWith("成功：") && ms2.Contains("接着等上一次的 sleep") && ms2.Contains("睡醒了"),
                "旧连接断连不误杀已并入的新 sleep：" + ms2);
        }

        // 情况 C：两个调用方都断连 -> 动作中止
        using (var cts1 = new CancellationTokenSource())
        using (var cts2 = new CancellationTokenSource())
        {
            var s1 = RunNamedWithToken("sleep", ThreeTickCoroutine, cts1.Token);
            tick.Invoke(main, new object[] { true });
            var s2 = RunNamedWithToken("sleep", ThreeTickCoroutine, cts2.Token);
            tick.Invoke(main, new object[] { true });
            cts1.Cancel();
            cts2.Cancel();
            tick.Invoke(main, new object[] { true });
            await Task.WhenAll(s1, s2);
            string ms2 = (string)tCompletion.GetProperty("Message").GetValue(s2.GetType().GetProperty("Result").GetValue(s2));
            Check(ms2.StartsWith("失败：MCP 客户端断开了连接"), "所有调用方都断连时中止动作：" + ms2);
            Check(!(bool)tMain.GetProperty("IsBusy").GetValue(main), "所有调用方断连后 MainThread 不再繁忙");
        }

        // 情况 D：夜间过场/已睡完判定（防打断后再次 sleep 连续睡两次）
        var isNightTrans = tActions.GetMethod("IsNightTransition", flags);
        var decideSleep = tActions.GetMethod("DecideSleepEntry", flags);
        var markSleep = tActions.GetMethod("MarkSleepCommitted", flags);
        var clearOnOther = tActions.GetMethod("ClearUnreportedSleepOnOtherAction", flags);
        var resetSleep = tActions.GetMethod("ResetSleepTracking", flags);
        var unreportedField = tActions.GetField("unreportedSleepFromDay", flags);

        Check((bool)isNightTrans.Invoke(null, new object[] { true, false, false, false }), "Game1.newDay 属于夜间过场");
        Check((bool)isNightTrans.Invoke(null, new object[] { false, true, false, false }), "farmEvent 属于夜间过场");
        Check((bool)isNightTrans.Invoke(null, new object[] { false, false, true, false }), "ShippingMenu/SaveGameMenu/LevelUpMenu 属于夜间过场");
        Check((bool)isNightTrans.Invoke(null, new object[] { false, false, false, true }), "在床上黑屏淡出属于夜间过场");
        Check(!(bool)isNightTrans.Invoke(null, new object[] { false, false, false, false }), "白天正常状态不属于夜间过场");

        string Decide(bool ready, bool night, uint day, uint? prev) =>
            decideSleep.Invoke(null, new object[] { ready, night, day, prev }).ToString();

        Check(Decide(false, false, 5, null) == "Normal", "普通白天/晚上首次 sleep 走正常流程");
        Check(Decide(true, false, 5, 5u) == "WaitCoopReady", "联机 ReadyCheckDialog 期间继续等待");
        Check(Decide(false, true, 5, 5u) == "WaitNightTransition", "夜间黑屏过场中跳过上床直接等天亮");
        Check(Decide(false, true, 6, 5u) == "WaitNightTransition", "跨天后结算界面仍在时优先等夜间过场结束");
        Check(Decide(false, false, 6, 5u) == "AlreadySleptAfterInterrupt", "被打断的 sleep 已睡到第二天早上时不再重复睡");
        Check(Decide(false, false, 5, 5u) == "Normal", "同一天内未跨天仍可正常重试 sleep");

        resetSleep.Invoke(null, null);
        markSleep.Invoke(null, new object[] { 5u });
        Check((uint?)unreportedField.GetValue(null) == 5u, "记录已触发上床的起始天数");
        markSleep.Invoke(null, new object[] { 6u });
        Check((uint?)unreportedField.GetValue(null) == 5u, "未汇报前不覆盖最初的起始天数");
        clearOnOther.Invoke(null, new object[] { "sleep", false, false });
        Check((uint?)unreportedField.GetValue(null) == 5u, "sleep 自身不清空未汇报记录");
        clearOnOther.Invoke(null, new object[] { "choose_profession", true, false });
        Check((uint?)unreportedField.GetValue(null) == 5u, "夜间过场中的动作不清空未汇报记录");
        clearOnOther.Invoke(null, new object[] { "water_crops", false, false });
        Check(unreportedField.GetValue(null) == null, "新的一天执行其他正常动作后清空未汇报记录");
        resetSleep.Invoke(null, null);

        // 情况 E：结果送达确认（主调用断开且无人并入 / 写回失败时保留标记，重发 sleep 命中 AlreadySleptAfterInterrupt）
        var scheduleClear = tActions.GetMethod("ScheduleUnreportedSleepClear", flags);
        var deliveryRegField = tMain.GetField("CallerDeliveryRegistrar", flags);
        var deliveryRegLocal = (AsyncLocal<Action<Action>>)deliveryRegField.GetValue(null);
        Task RunNamedWithContext(string name, Func<IEnumerable<object>> factory, CancellationToken ct, Action<Action> registrar)
        {
            var prevCt = disconnectLocal.Value;
            var prevReg = deliveryRegLocal.Value;
            disconnectLocal.Value = ct;
            deliveryRegLocal.Value = registrar;
            try { return RunNamed(name, factory); }
            finally
            {
                disconnectLocal.Value = prevCt;
                deliveryRegLocal.Value = prevReg;
            }
        }
        IEnumerable<object> SleepWakeCoroutine(uint fromDay)
        {
            markSleep.Invoke(null, new object[] { fromDay });
            yield return null;
            scheduleClear.Invoke(null, null);
            yield return okResult;
        }

        // E1：主调用断开（token 已取消）、无人并入、动作完成 -> 标记保留；之后重发 sleep -> DecideSleepEntry 返回 AlreadySleptAfterInterrupt
        resetSleep.Invoke(null, null);
        using (var ctsLost = new CancellationTokenSource())
        {
            var tLost = RunNamedWithContext("sleep", () => SleepWakeCoroutine(5u), ctsLost.Token, null);
            tick.Invoke(main, new object[] { true }); // 启动并 MarkSleepCommitted(5)
            // 模拟在动作完成瞬间主调用已断连（尚无 follower）
            ctsLost.Cancel();
            tick.Invoke(main, new object[] { true }); // Finish
            await tLost;
            Check((uint?)unreportedField.GetValue(null) == 5u, "主调用断开且无人并入时，sleep 完成后保留 unreportedSleepFromDay");
            Check(Decide(false, false, 6, (uint?)unreportedField.GetValue(null)) == "AlreadySleptAfterInterrupt",
                "标记保留后次日重发 sleep 命中 AlreadySleptAfterInterrupt");
        }

        // E2：模拟 SSE 在 keep-alive 前断开（动作跑完但写回对端失败，不触发 ack）-> 标记保留；重发 sleep 并成功送达 -> 标记清空
        resetSleep.Invoke(null, null);
        {
            var lostAcks = new List<Action>();
            var tSseLost = RunNamedWithContext("sleep", () => SleepWakeCoroutine(5u), CancellationToken.None, ack => lostAcks.Add(ack));
            tick.Invoke(main, new object[] { true });
            tick.Invoke(main, new object[] { true }); // Finish -> 注册 ack 但未调用（模拟 Send 抛异常）
            await tSseLost;
            Check(lostAcks.Count == 1, "传输层收到待确认的清除回调");
            Check((uint?)unreportedField.GetValue(null) == 5u, "SSE 写回失败未确认送达时保留 unreportedSleepFromDay");
            Check(Decide(false, false, 6, (uint?)unreportedField.GetValue(null)) == "AlreadySleptAfterInterrupt",
                "SSE 写回失败后次日重发 sleep 命中 AlreadySleptAfterInterrupt");

            // 模拟次日重发 sleep 走 AlreadySleptAfterInterrupt 分支并成功写回对端
            var retryAcks = new List<Action>();
            IEnumerable<object> AlreadySleptCoroutine()
            {
                Check(Decide(false, false, 6, (uint?)unreportedField.GetValue(null)) == "AlreadySleptAfterInterrupt",
                    "重发 sleep 进入 AlreadySleptAfterInterrupt");
                scheduleClear.Invoke(null, null);
                yield return tActionResult.GetMethod("Success").Invoke(null, new object[] { "上一次被打断的 sleep 已经睡完并进入新的一天，本次未重复睡觉" });
            }
            var tRetry = RunNamedWithContext("sleep", AlreadySleptCoroutine, CancellationToken.None, ack => retryAcks.Add(ack));
            tick.Invoke(main, new object[] { true });
            await tRetry;
            Check((uint?)unreportedField.GetValue(null) == 5u, "重发 sleep 送达确认前标记尚未清");
            foreach (var ack in retryAcks) ack();
            Check(unreportedField.GetValue(null) == null, "重发 sleep 真正送达后清空 unreportedSleepFromDay");
        }

        // E3：主调用断开，但有 follower 并入且成功送达 -> 标记清空
        resetSleep.Invoke(null, null);
        using (var ctsPrimary = new CancellationTokenSource())
        using (var ctsFollower = new CancellationTokenSource())
        {
            var primaryAcks = new List<Action>();
            var followerAcks = new List<Action>();
            var tP = RunNamedWithContext("sleep", () => SleepWakeCoroutine(5u), ctsPrimary.Token, ack => primaryAcks.Add(ack));
            tick.Invoke(main, new object[] { true });
            var tF = RunNamedWithContext("sleep", () => SleepWakeCoroutine(5u), ctsFollower.Token, ack => followerAcks.Add(ack));
            ctsPrimary.Cancel();
            tick.Invoke(main, new object[] { true }); // tF 并入、tP 断连、动作完成
            await Task.WhenAll(tP, tF);
            Check(primaryAcks.Count == 0 && followerAcks.Count == 1, "仅向在线 follower 注册送达回调");
            foreach (var ack in followerAcks) ack();
            Check(unreportedField.GetValue(null) == null, "follower 收到结果后清空 unreportedSleepFromDay");
        }
        resetSleep.Invoke(null, null);

        // ── 2. 铱镰刀成片收获规划 ──
        var offsets = (Point[][])tActions.GetField("IridiumScytheOffsets", flags).GetValue(null);
        Check(offsets.Length == 4 && offsets.All(d => d.Length >= 13 && d.Distinct().Count() == d.Length),
            "铱镰刀 4 方向实测覆盖表合法");

        var pickSwing = tActions.GetMethod("PickBestIridiumScytheSwing", flags);
        (Point stand, int dir, int cover)? Pick(Point cur, HashSet<Point> targets, Func<Point, bool> canStand, HashSet<Point> prot = null, int minCover = 2) =>
            ((Point, int, int)?)pickSwing.Invoke(null, new object[] { cur, targets, canStand, prot, minCover });

        // 5x5 成片作物：贪心几刀就能覆盖绝大部分
        var patch = new HashSet<Point>();
        for (int y = 16; y <= 20; y++)
            for (int x = 62; x <= 66; x++)
                patch.Add(new Point(x, y));
        int swings = 0;
        var curPos = new Point(64, 15);
        while (patch.Count >= 2 && swings < 10)
        {
            var p = Pick(curPos, patch, _ => true);
            if (p == null)
                break;
            swings++;
            curPos = p.Value.stand;
            foreach (var off in offsets[p.Value.dir])
                patch.Remove(new Point(p.Value.stand.X + off.X, p.Value.stand.Y + off.Y));
        }
        Check(swings <= 4 && patch.Count <= 1, $"铱镰刀 5x5 只需少量挥击（{swings} 刀，剩 {patch.Count} 格）");

        // 存在 1~2 阶段野树苗保护格时，绝不选会波及树苗或其 1 格缓冲的站位+朝向
        var patchWithSapling = new HashSet<Point>();
        for (int y = 16; y <= 20; y++)
            for (int x = 62; x <= 66; x++)
                patchWithSapling.Add(new Point(x, y));
        var sapling = new Point(61, 18);
        var protSet = new HashSet<Point> { sapling };
        var safePick = Pick(new Point(64, 15), patchWithSapling, _ => true, protSet);
        Check(safePick != null, "有树苗时仍能选出安全的铱镰刀站位");
        bool hitSaplingBuffer = offsets[safePick.Value.dir].Any(off =>
        {
            int tx = safePick.Value.stand.X + off.X, ty = safePick.Value.stand.Y + off.Y;
            return Math.Abs(tx - sapling.X) <= 1 && Math.Abs(ty - sapling.Y) <= 1;
        });
        Check(!hitSaplingBuffer, "铱镰刀站位严格避开野树苗及 1 格缓冲");

        // 只剩 1 株时返回 null，交回逐格收割
        Check(Pick(new Point(64, 15), new HashSet<Point> { new Point(64, 16) }, _ => true) == null,
            "只剩 1 株作物时不用铱镰刀成片规划");

        // schema 说明检查
        string useToolDesc = null, harvestDesc = null;
        foreach (var t in schema)
        {
            string n = t["function"]["name"].GetValue<string>();
            if (n == "use_tool") useToolDesc = t["function"]["description"].GetValue<string>();
            if (n == "harvest_crops") harvestDesc = t["function"]["description"].GetValue<string>();
        }
        Check(useToolDesc != null && useToolDesc.Contains("铱镰刀") && useToolDesc.Contains("harvest_crops"),
            "use_tool 说明写清铱镰刀范围并引导用 harvest_crops");
        Check(harvestDesc != null && harvestDesc.Contains("铱镰刀") && harvestDesc.Contains("草"),
            "harvest_crops 说明写清铱镰刀成片收割和割草行为");

        // ── 5. 珍奇稻草人（珍奇乌鸦）编号、匹配与收集进度 ──
        var rcNum = tUtil.GetMethod("RarecrowNumber", flags);
        var fmtItem = tUtil.GetMethod("FormatItemName", flags);
        var parseRc = tUtil.GetMethod("TryParseRarecrowSpec", flags);
        var fmtProg = tUtil.GetMethod("FormatRarecrowProgress", flags);

        var expected = new (string id, int num)[]
        {
            ("(BC)110", 1), ("(BC)113", 2), ("(BC)126", 3), ("(BC)136", 4),
            ("(BC)137", 5), ("(BC)138", 6), ("(BC)139", 7), ("(BC)140", 8),
        };
        foreach (var (id, num) in expected)
        {
            Check((int)rcNum.Invoke(null, new object[] { id }) == num, $"珍奇稻草人 {id} 对应 #{num}");
            string formatted = (string)fmtItem.Invoke(null, new object[] { id, "珍奇乌鸦" });
            Check(formatted == $"珍奇乌鸦#{num}", $"FormatItemName({id}) == 珍奇乌鸦#{num}（实得 {formatted}）");
            string noDouble = (string)fmtItem.Invoke(null, new object[] { id, formatted });
            Check(noDouble == formatted, "FormatItemName 不重复追加 #n");
        }
        Check((int)rcNum.Invoke(null, new object[] { "(BC)8" }) == 0, "普通稻草人不是珍奇稻草人");
        Check((string)fmtItem.Invoke(null, new object[] { "(BC)8", "稻草人" }) == "稻草人", "普通物品名不变");

        bool TryParse(string s, out int n)
        {
            var args = new object[] { s, 0 };
            bool ok = (bool)parseRc.Invoke(null, args);
            n = (int)args[1];
            return ok;
        }
        Check(TryParse("珍奇稻草人#3", out int p3) && p3 == 3, "解析 珍奇稻草人#3");
        Check(TryParse("珍奇乌鸦#6", out int p6) && p6 == 6, "解析 珍奇乌鸦#6");
        Check(TryParse("Rarecrow #8", out int p8) && p8 == 8, "解析 Rarecrow #8");
        Check(!TryParse("珍奇乌鸦#0", out _) && !TryParse("珍奇乌鸦#9", out _) && !TryParse("珍奇乌鸦", out _),
            "非法编号或无编号不误解析");

        // 箱子存取精确匹配：珍奇稻草人#3 只匹配 #3，不混入 #1/#6
        var parseSpecs = tActions.GetMethod("ParseItemSpecs", flags);
        var selectIdx = tActions.GetMethod("SelectMatchingIndices", flags);
        var specs = (System.Collections.IList)parseSpecs.Invoke(null, new object[] { "珍奇稻草人#3" });
        var chestItems = new List<(string name, string displayName)>
        {
            ("Rarecrow#1", "珍奇乌鸦#1"),
            ("Rarecrow#3", "珍奇乌鸦#3"),
            ("Rarecrow#6", "珍奇乌鸦#6"),
        };
        var hits = (List<int>)selectIdx.Invoke(null, new object[] { specs[0], chestItems, true });
        Check(hits.Count == 1 && hits[0] == 1, "箱子按 珍奇稻草人#3 精确匹配到 #3（不匹配 #1/#6）");

        var specsMissing = (System.Collections.IList)parseSpecs.Invoke(null, new object[] { "珍奇稻草人#4" });
        var hitsMissing = (List<int>)selectIdx.Invoke(null, new object[] { specsMissing[0], chestItems, true });
        Check(hitsMissing.Count == 0, "箱子没有 #4 时不会模糊匹配到别的珍奇稻草人");

        // 收集进度行
        Check(fmtProg.Invoke(null, new object[] { Array.Empty<int>(), false }) == null, "0 个珍奇稻草人不显示进度");
        Check(fmtProg.Invoke(null, new object[] { new[] { 1, 2, 3 }, true }) == null, "收到 RarecrowSociety 信后不显示进度");
        string progPartial = (string)fmtProg.Invoke(null, new object[] { new[] { 6, 1, 4, 1 }, false });
        Check(progPartial != null && progPartial.Contains("3/8") && progPartial.Contains("#1、#4、#6")
            && progPartial.Contains("#2、#3、#5、#7、#8"), "部分收集进度清晰列出已有和还差：" + progPartial);
        string progFull = (string)fmtProg.Invoke(null, new object[] { new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, false });
        Check(progFull != null && progFull.Contains("8/8"), "集齐 8 个但未收信时提示等信：" + progFull);

        // ── 6. 店主日程判断（克林特周五不在店里）与工具升级完成提示 ──
        var evalMethod = tActions.GetMethod("EvaluateShopkeeperSchedule", flags);
        var fmtUpgrade = tActions.GetMethod("FormatToolUpgradeStatus", flags);
        var tOutcome = tActions.GetNestedType("ShopkeeperScheduleOutcome", BindingFlags.NonPublic | BindingFlags.Public);

        object Eval(string shop, string curLoc, int now, int open, int close, int walk, (int, string)[] sched) =>
            evalMethod.Invoke(null, new object[] { shop, curLoc, now, open, close, walk, sched });
        bool Out(object o) => (bool)tOutcome.GetProperty("OutBeforeArrival").GetValue(o);
        int? LeaveAt(object o) => (int?)tOutcome.GetProperty("LeavingAt").GetValue(o);
        string LeaveTo(object o) => (string)tOutcome.GetProperty("LeavingTo").GetValue(o);
        int? RetAt(object o) => (int?)tOutcome.GetProperty("ReturnAt").GetValue(o);
        bool HeadingBack(object o) => (bool)tOutcome.GetProperty("AlreadyHeadingBack").GetValue(o);

        var clintFri = new[] { (850, "CommunityCenter"), (1700, "Saloon"), (2400, "Blacksmith") };
        var clintRain = new[] { (1900, "Saloon"), (2400, "Blacksmith") };
        var briefOut = new[] { (920, "Town"), (1100, "Blacksmith"), (1700, "Saloon") };

        // 1) 在店里、马上要走、不回来（8:00 在农场走 30 分钟，8:50 离开去社区中心，下班前不回）
        var c1Out = Eval("Blacksmith", "Blacksmith", 800, 900, 1600, 30, clintFri);
        Check(Out(c1Out) && LeaveAt(c1Out) == 850 && LeaveTo(c1Out) == "CommunityCenter" && RetAt(c1Out) == null,
            "在店里但到店/开门前离开且下班前不回：提前拦截");

        // 2) 在店里、出去一会儿又回来（9:00 走 30 分钟，9:20 去 Town，11:00 回店里）
        var c2Out = Eval("Blacksmith", "Blacksmith", 900, 900, 1600, 30, briefOut);
        Check(Out(c2Out) && LeaveAt(c2Out) == 920 && LeaveTo(c2Out) == "Town" && RetAt(c2Out) == 1100,
            "在店里但会短暂离开：识别离开时间和回店时间 11:00");

        // 3) 雨天照常开店（只有 19:00 去 Saloon，8:00/10:00 都在店里）
        var c3Morning = Eval("Blacksmith", "Blacksmith", 800, 900, 1600, 30, clintRain);
        var c3Noon = Eval("Blacksmith", "Blacksmith", 1200, 900, 1600, 30, clintRain);
        Check(!Out(c3Morning) && !Out(c3Noon), "雨天照常开店：8:00 和 12:00 都放行");

        // 4) 不在店里（10:00 已在社区中心且不回；以及 11:00 正在回店里路上）
        var c4Gone = Eval("Blacksmith", "CommunityCenter", 1000, 900, 1600, 30, clintFri);
        Check(Out(c4Gone) && RetAt(c4Gone) == null && !HeadingBack(c4Gone), "不在店里且下班前不回：识别为不在");
        var c4Back = Eval("Blacksmith", "Town", 1100, 900, 1600, 30, briefOut);
        Check(Out(c4Back) && HeadingBack(c4Back), "不在店里但最近日程就是回店里：识别为在路上");

        // 工具升级完成提示共用同一判断
        string upReady = (string)fmtUpgrade.Invoke(null, new object[] { "铜斧头", 0, c3Noon, null });
        Check(upReady.Contains("去铁匠铺") && upReady.Contains("领取"), "正常日升级完成提示去领取：" + upReady);
        string upFri = (string)fmtUpgrade.Invoke(null, new object[] { "铜斧头", 0, c1Out, "社区中心（CommunityCenter）" });
        Check(!upFri.Contains("去铁匠铺（Blacksmith）用 upgrade_tool 领取") && upFri.Contains("今天克林特不在店里")
            && upFri.Contains("社区中心") && upFri.Contains("明天再去领"), "周五不在店里提示明天再去领：" + upFri);
        string upWait = (string)fmtUpgrade.Invoke(null, new object[] { "铜斧头", 2, c1Out, "社区中心（CommunityCenter）" });
        Check(upWait.Contains("还要 2 天"), "还在升级中照常显示剩余天数：" + upWait);
    }
}
