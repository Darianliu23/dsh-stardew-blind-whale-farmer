using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

static class StateSlimBatch2Tests
{
    public static void Run(Assembly modAsm, Action<bool, string> check)
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var tObserver = modAsm.GetType("BlindWhaleFarmer.Observer");
        var tSnap = tObserver.GetNestedType("WorldProgressSnapshot", Any);
        var tItem = tObserver.GetNestedType("TodayActionItem", Any);
        var tTracker = tObserver.GetNestedType("DailyHintTracker", Any);
        var tActions = modAsm.GetType("BlindWhaleFarmer.GameActions");
        var tServer = modAsm.GetType("BlindWhaleFarmer.McpServer");

        // ── 1. 世界进度一行（常驻，≤120字，覆盖早/中/后期/明天开放/Joja/农场工人；不重复农场类型与 SVE） ──
        var mProgress = tObserver.GetMethod("FormatWorldProgressLine", Any);
        object MakeSnap(
            int house = 0, bool joja = false,
            bool ccDoor = false, bool ccDone = false, int ccAreas = 0,
            bool gh = false, bool ghTmr = false, bool bus = false, bool busTmr = false,
            bool cart = false, bool cartTmr = false, bool bridge = false, bool bridgeTmr = false,
            bool pan = false, bool panTmr = false, int mine = 0,
            bool skull = false, bool rusty = false, bool ink = false,
            bool willyInv = false, bool boat = false, bool boatTmr = false, string boatMiss = "",
            int walnuts = 0, int walnutsFound = 0,
            bool iN = false, bool iW = false, bool iH = false, bool iR = false, bool iB = false, bool iT = false, bool qi = false,
            int mDon = 0, int mTot = 95, int rcOwned = 0, bool rcDone = false, bool fhClosed = false)
            => Activator.CreateInstance(tSnap, new object[]
            {
                house, joja, ccDoor, ccDone, ccAreas,
                gh, ghTmr, bus, busTmr, cart, cartTmr, bridge, bridgeTmr, pan, panTmr,
                mine, skull, rusty, ink,
                willyInv, boat, boatTmr, boatMiss, walnuts, walnutsFound,
                iN, iW, iH, iR, iB, iT, qi,
                mDon, mTot, rcOwned, rcDone, fhClosed
            });

        string pEarly = (string)mProgress.Invoke(null, new[] { MakeSnap(mine: 12) });
        check(pEarly.StartsWith("世界进度：") && pEarly.Contains("农舍0级") && pEarly.Contains("社区中心未开") && pEarly.Contains("温室✗") && pEarly.Contains("巴士✗") && pEarly.Contains("矿洞12层(电梯10)") && !pEarly.Contains("标准农场") && pEarly.Length <= 120,
            $"世界进度-早期（{pEarly.Length}字）：{pEarly}");

        string pMid = (string)mProgress.Invoke(null, new[] { MakeSnap(house: 2, ccDoor: true, ccAreas: 4, gh: true, busTmr: true, cart: true, bridge: true, mine: 80, rusty: true, willyInv: true, boatMiss: "铱锭5/电池组5", mDon: 42, rcOwned: 3) });
        check(pMid.Contains("农舍2级") && pMid.Contains("社区中心4/6") && pMid.Contains("温室✓") && pMid.Contains("巴士(明天)") && pMid.Contains("生锈钥匙✓") && pMid.Contains("船：差铱锭5/电池组5") && pMid.Contains("珍奇乌鸦3/8(section=背包)") && pMid.Length <= 120,
            $"世界进度-中期含明天开放与修船（{pMid.Length}字）：{pMid}");

        string pLate = (string)mProgress.Invoke(null, new[] { MakeSnap(house: 3, ccDone: true, mine: 120, skull: true, rusty: true, willyInv: true, boat: true, walnuts: 18, walnutsFound: 87, iN: true, iW: true, iH: true, iR: true, iB: true, iT: true, qi: true, mDon: 95, mTot: 95, rcDone: true) });
        check(pLate.Contains("社区中心✓") && pLate.Contains("矿洞120✓") && pLate.Contains("骷髅钥匙✓") && pLate.Contains("姜岛全开(核桃余18/共87)") && pLate.Contains("博物馆✓") && pLate.Length <= 120,
            $"世界进度-后期姜岛全开（{pLate.Length}字）：{pLate}");

        string pFarmhand = (string)mProgress.Invoke(null, new[] { MakeSnap(fhClosed: true) });
        check(pFarmhand.Contains("社区中心未开(需主机开门)") && !pFarmhand.Contains("SVE"),
            $"世界进度-农场工人（不含重复SVE标签）：{pFarmhand}");

        // ── 2. 今日可做：DailyHintTracker（同一提示类型+日期+目标当天首次给全文，次日重置） ──
        var tracker = Activator.CreateInstance(tTracker);
        var mFilterFirst = tTracker.GetMethod("FilterFirstToday", Any);
        var mResetTracker = tTracker.GetMethod("Reset", Any);
        var mFormatToday = tObserver.GetMethod("FormatTodayActionable", Any);

        object MakeItem(string kind, string target, string tag, string full) =>
            Activator.CreateInstance(tItem, new object[] { kind, target, tag, full });

        var listType = typeof(List<>).MakeGenericType(tItem);
        System.Collections.IList MakeList(params object[] items)
        {
            var l = (System.Collections.IList)Activator.CreateInstance(listType);
            foreach (var it in items) l.Add(it);
            return l;
        }
        var day1Items = MakeList(
            MakeItem("night_market", "pearl", "夜市（今晚最后一晚 17:00-24:00，珍珠未拿）", "夜市全文：美人鱼表演拿珍珠"),
            MakeItem("cart", "Forest", "猪车（Forest，今天 20:00 收摊）", "猪车全文：今天在森林营业"));

        // 2a. record=false 不写入
        var noRecFirst = (System.Collections.IList)mFilterFirst.Invoke(tracker, new object[] { 101, day1Items, false, false });
        check(noRecFirst.Count == 2, "DailyHintTracker：record=false 返回全文但不写记录");

        // 2b. 第 101 天第一次调用：给全文
        var d1First = (System.Collections.IList)mFilterFirst.Invoke(tracker, new object[] { 101, day1Items, true, false });
        string out1 = (string)mFormatToday.Invoke(null, new object[] { day1Items, d1First });
        check(d1First.Count == 2 && out1.Contains("今日可做：") && out1.Contains("夜市全文") && out1.Contains("猪车全文") && out1.Contains("section=今日可做"),
            "今日可做：当天首次输出索引与全部长提示全文");

        // 2c. 第 101 天第二次调用：只剩索引，不再重复全文
        var d1Second = (System.Collections.IList)mFilterFirst.Invoke(tracker, new object[] { 101, day1Items, true, false });
        string out2 = (string)mFormatToday.Invoke(null, new object[] { day1Items, d1Second });
        check(d1Second.Count == 0 && out2.Contains("夜市（今晚最后一晚") && out2.Contains("猪车（Forest") && !out2.Contains("夜市全文") && !out2.Contains("猪车全文"),
            "今日可做：同一天第二次调用只留索引，不重复全文");

        // 2d. 同一天出现新目标：只给新目标全文
        var day1ItemsPlus = MakeList(
            MakeItem("night_market", "pearl", "夜市（今晚最后一晚 17:00-24:00，珍珠未拿）", "夜市全文：美人鱼表演拿珍珠"),
            MakeItem("urgent_quest", "q42", "任务“送铜矿”（明天到期）", "限时任务全文：明天到期"));
        var d1Third = (System.Collections.IList)mFilterFirst.Invoke(tracker, new object[] { 101, day1ItemsPlus, true, false });
        var pKind = tItem.GetProperty("Kind", Any);
        check(d1Third.Count == 1 && (string)pKind.GetValue(d1Third[0]) == "urgent_quest",
            "今日可做：同一天新增不同目标时仅给新增项全文");

        // 2e. 换一天（第 102 天）：重新给全文
        var d2First = (System.Collections.IList)mFilterFirst.Invoke(tracker, new object[] { 102, day1Items, true, false });
        check(d2First.Count == 2, "今日可做：换一天后再次给出全文");

        // 2f. Reset 后同天也会重给全文
        mResetTracker.Invoke(tracker, null);
        var afterReset = (System.Collections.IList)mFilterFirst.Invoke(tracker, new object[] { 102, day1Items, true, false });
        check(afterReset.Count == 2, "今日可做：Reset（新会话）后再次给出全文");

        // 2g. 空列表
        var emptyList = MakeList();
        string emptyOut = (string)mFormatToday.Invoke(null, new object[] { emptyList, emptyList });
        check(emptyOut == "今日可做：无", "今日可做：无事时输出“今日可做：无”");

        // ── 3. 按需查摘要纯函数：出口、机器 ──
        var mExits = tObserver.GetMethod("FormatCompactExits", Any);
        string exText = (string)mExits.Invoke(null, new object[] { new[] { "Town", "Farm", "Town", "Backwoods" } });
        check(exText.Contains("Backwoods") && exText.Contains("Farm") && exText.Contains("Town") && exText.Contains("section=出口"),
            "紧凑版出口摘要：去重列出直达地点并指向 section=出口：" + exText);
        check((string)mExits.Invoke(null, new object[] { Array.Empty<string>() }) == "无", "紧凑版出口摘要：无出口返回“无”");

        var mMachSum = tActions.GetMethod("FormatFarmMachineSummary", Any);
        string m0 = (string)mMachSum.Invoke(null, new object[] { 0, 0, 0, 0, null });
        string mReady = (string)mMachSum.Invoke(null, new object[] { 12, 4, 5, 3, new[] { ("小桶", 3), ("熔炉", 1) } });
        string mIdle = (string)mMachSum.Invoke(null, new object[] { 5, 0, 2, 3, Array.Empty<(string, int)>() });
        check(m0.Contains("没有已摆放"), "机器摘要：0 台正确");
        check(mReady.Contains("共 12 台") && mReady.Contains("可收 4") && mReady.Contains("小桶3") && mReady.Contains("collect_machines") && mReady.Contains("section=machines") && mReady.Contains("list_machines"),
            "机器摘要：保留可收数量、类型与查询入口：" + mReady);
        check(mIdle.Contains("共 5 台") && mIdle.Contains("可收 0") && !mIdle.Contains("collect_machines") && mIdle.Contains("section=machines"),
            "机器摘要：无可收时不催收：" + mIdle);

        // ── 4. 人物段送礼表收窄：只给寿星和最近 3 个村民 ──
        var mGift = tObserver.GetMethod("ShouldIncludeGiftTable", Any);
        bool Gift(bool bday, int rank, int dist) => (bool)mGift.Invoke(null, new object[] { bday, rank, dist });
        check(Gift(true, 10, 40), "送礼表：寿星即使距离远、排位靠后也保留");
        check(Gift(false, 0, 5) && Gift(false, 2, 20), "送礼表：最近 3 个（20 格内）保留");
        check(!Gift(false, 3, 5), "送礼表：第 4 个村民收窄");
        check(!Gift(false, 0, 25), "送礼表：超过 20 格的非寿星收窄");

        // ── 5. 任务“怎么做”：紧凑版只给今天或明天到期的 ──
        var mHow = tObserver.GetMethod("ShouldIncludeQuestHowTo", Any);
        bool How(bool compact, bool timed, int daysLeft, bool done) => (bool)mHow.Invoke(null, new object[] { compact, timed, daysLeft, done });
        check(How(true, true, 0, false) && How(true, true, 1, false), "任务怎么做：紧凑版保留今天或明天到期的限时任务");
        check(!How(true, true, 2, false) && !How(true, false, 0, false), "任务怎么做：紧凑版省略非即将到期和不限时任务");
        check(How(false, false, 0, false) && How(false, true, 5, false), "任务怎么做：完整版/section=任务全部保留");
        check(!How(false, true, 0, true), "任务怎么做：已完成任务不给怎么做");

        // ── 6. section=今日可做 别名不与“最近的提示/台词”撞名，且 5 个取一次就没的函数不丢 ──
        var mFilter = tServer.GetMethod("FilterSections", Any);
        string fakeState = "【上一个动作的结果】完成\n【留着的东西到日子了】草莓种子\n\n## 基本状态\n💬 玩家A：你好\n背包外物品\n今日可做：夜市（今晚最后一晚）\n## 当前界面\n无\n## 最近的提示/台词\n你收到了信\n## 位置\nFarm\n## 今日可做\n- 夜市全文：美人鱼表演拿珍珠\n";
        string F(string s) => (string)mFilter.Invoke(null, new object[] { fakeState, s });

        foreach (var alias in new[] { "今日可做", "today", "todo", "hints", "提示", "可做" })
        {
            string res = F(alias);
            check(res.Contains("夜市全文：美人鱼表演拿珍珠") && res.Contains("你收到了信") && !res.Contains("没有对应的段落"),
                $"section={alias} 命中今日可做且保留最近的提示/台词");
        }
        string onlyLoc = F("位置");
        check(!onlyLoc.Contains("## 今日可做") && onlyLoc.Contains("你收到了信") && onlyLoc.Contains("💬 玩家A：你好")
            && onlyLoc.Contains("背包外物品") && onlyLoc.Contains("【上一个动作的结果】完成") && onlyLoc.Contains("【留着的东西到日子了】草莓种子"),
            "section=位置 不夹带今日可做详单，且 5 个取一次就没的消息全部保留");

        // ── 7. McpNotes 与 instructions 长度检查 ──
        var mcpNotes = (string)tServer.GetField("McpNotes", Any).GetValue(null);
        check(mcpNotes.Contains("紧凑版") && mcpNotes.Contains("今日可做") && mcpNotes.Contains("full=true") && mcpNotes.Contains("section"),
            "McpNotes 已同步说明紧凑版、今日可做、section 与 full=true");
        var offlineInstr = (string)tServer.GetProperty("Instructions", Any).GetValue(null);
        int instrBytes = Encoding.UTF8.GetByteCount("### MCP server: stardew\n\n" + offlineInstr);
        check(instrBytes <= 32768, $"Batch 2 同步说明后 MCP instructions {instrBytes} / 32768 字节");
    }
}
