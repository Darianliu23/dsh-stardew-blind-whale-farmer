using System;
using System.Reflection;
using System.Text;

static class StateSlimBatch1Tests
{
    public static void Run(Assembly modAsm, Action<bool, string> check)
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var tObserver = modAsm.GetType("BlindWhaleFarmer.Observer");
        var tOnce = tObserver.GetNestedType("OnceCache", Any);
        var tServer = modAsm.GetType("BlindWhaleFarmer.McpServer");
        var tAgent = modAsm.GetType("BlindWhaleFarmer.Agent");
        var tSnap = tAgent.GetNestedType("NotesMilestoneSnapshot", Any);
        var tTracker = tAgent.GetNestedType("NotesReminderTracker", Any);

        // ── 1. OnceCache 三个缺陷修复 ──
        var once = Activator.CreateInstance(tOnce, Any, null, new object[] { TimeSpan.FromMinutes(10) }, null);
        var mCheck = tOnce.GetMethod("Check", Any);
        var t0 = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        string longText = new string('甲', 90);
        string shortText = "农场目前没有已摆放的机器。";

        // 1a. record=false（内置 AI 或被 section 过滤掉的段）不写 Once 记录
        string rNoRec = (string)mCheck.Invoke(once, new object[] { "chests", longText, true, false, false, t0 });
        string rAfterNoRec = (string)mCheck.Invoke(once, new object[] { "chests", longText, false, true, false, t0.AddMinutes(1) });
        string rCollapsed = (string)mCheck.Invoke(once, new object[] { "chests", longText, false, true, false, t0.AddMinutes(2) });
        check(rNoRec == longText && rAfterNoRec == longText, "Once：record=false 不写记录，下次正常调用不会误折叠");
        check(rCollapsed.StartsWith("（") && rCollapsed.Length < 25 && rCollapsed.Contains("full=true"), "Once：长内容重复时使用短折叠语：" + rCollapsed);

        // 1b. full=true 展开；超过 10 分钟重给
        string rFull = (string)mCheck.Invoke(once, new object[] { "chests", longText, true, true, false, t0.AddMinutes(3) });
        string rExpired = (string)mCheck.Invoke(once, new object[] { "chests", longText, false, true, false, t0.AddMinutes(14) });
        check(rFull == longText && rExpired == longText, "Once：full=true 或超 10 分钟后返回全文");

        // 1c. 短内容不折叠；allowShortCollapse=true（如 farmtype 省略整行）仍允许折叠
        string s1 = (string)mCheck.Invoke(once, new object[] { "farm_machines", shortText, false, true, false, t0 });
        string s2 = (string)mCheck.Invoke(once, new object[] { "farm_machines", shortText, false, true, false, t0.AddMinutes(1) });
        check(s1 == shortText && s2 == shortText, "Once：短内容（<80字）不折叠，避免折叠语比原文还长");

        string ft1 = (string)mCheck.Invoke(once, new object[] { "farmtype", "农场类型：标准农场", false, true, true, t0 });
        string ft2 = (string)mCheck.Invoke(once, new object[] { "farmtype", "农场类型：标准农场", false, true, true, t0.AddMinutes(1) });
        check(ft1 == "农场类型：标准农场" && ft2.StartsWith("（"), "Once：allowShortCollapse=true 时短行可正常折叠省略");

        // 1d. BuildSectionFilter 只给会输出的段记 Once
        var mBuildFilter = tServer.GetMethod("BuildSectionFilter", Any);
        var bagFilter = (Func<string, bool>)mBuildFilter.Invoke(null, new object[] { "背包" });
        check(bagFilter("基本状态") && bagFilter("当前界面") && bagFilter("最近的提示/台词") && bagFilter("背包"), "BuildSectionFilter：基本状态/当前界面/最近的提示/请求的段返回 true");
        check(!bagFilter("箱子") && !bagFilter("穿戴") && !bagFilter("农场机器") && !bagFilter("本地出口") && !bagFilter("人物") && !bagFilter("作物") && !bagFilter("文字地图"), "BuildSectionFilter：未请求的段返回 false，不会误记 Once");

        // ── 2. section 别名（machines / notes）与取一次就没的段保留 ──
        var mFilter = tServer.GetMethod("FilterSections", Any);
        string fakeState = "【上一个动作的结果】完成\n【留着的东西到日子了】草莓种子\n\n## 长期笔记\n完整笔记内容\n\n## 基本状态\n💬 玩家A：你好\n背包外物品\n## 当前界面\n无\n## 最近的提示/台词\n你收到了信\n## 背包（序号: 物品）\n0: 锄头\n## 农场机器（含室内）\n小桶×5\n## 箱子（所有地点）\n箱A\n";
        string F(string s) => (string)mFilter.Invoke(null, new object[] { fakeState, s });

        foreach (var alias in new[] { "machines", "machine", "MACHINES", "机器", "农场机器" })
            check(F(alias).Contains("小桶×5") && !F(alias).Contains("没有对应的段落"), $"section={alias} 命中农场机器");
        foreach (var alias in new[] { "notes", "note", "NOTES", "笔记", "长期笔记" })
            check(F(alias).Contains("完整笔记内容") && !F(alias).Contains("没有对应的段落"), $"section={alias} 命中长期笔记");

        string bagOnly = F("背包");
        check(bagOnly.Contains("【上一个动作的结果】完成")
            && bagOnly.Contains("【留着的东西到日子了】草莓种子")
            && bagOnly.Contains("💬 玩家A：你好")
            && bagOnly.Contains("背包外物品")
            && bagOnly.Contains("你收到了信"),
            "传 section 时 5 个取一次就没的消息全部保留不丢失");

        // ── 3. 附近物体：机器按“机器名+产物/状态”合组（去掉剩余分钟，保留产物名与 list_machines 提示） ──
        var mMachine = tObserver.GetMethod("FormatMachineNearbyFeature", Any);
        var p1 = ((char ch, string name, string hint))mMachine.Invoke(null, new object[] { "小桶", false, "上古水果酒", 120, false });
        var p2 = ((char ch, string name, string hint))mMachine.Invoke(null, new object[] { "小桶", false, "上古水果酒", 9800, false });
        var p3 = ((char ch, string name, string hint))mMachine.Invoke(null, new object[] { "小桶", false, "杨桃酒", 400, false });
        var r1 = ((char ch, string name, string hint))mMachine.Invoke(null, new object[] { "小桶", true, "上古水果酒", 0, false });
        var e1 = ((char ch, string name, string hint))mMachine.Invoke(null, new object[] { "小桶", false, null, 0, true });
        check(p1.name == p2.name && p1.name == "小桶（加工中：上古水果酒）" && p1.ch == 'X' && p1.hint == "剩余时间用 list_machines 看",
            "同机器同产物不同剩余分钟合组为“小桶（加工中：上古水果酒）”且带 list_machines 提示");
        check(p3.name == "小桶（加工中：杨桃酒）" && p3.name != p1.name, "不同产物保持区分，不丢产物信息");
        check(r1.ch == '&' && r1.name == "小桶（可收：上古水果酒）" && r1.hint.Contains("collect_machines"), "可收机器显示产物并标 &");
        check(e1.ch == 'X' && e1.name.StartsWith("小桶（空着"), "空机器归入空着组");

        // ── 3b. 洒水器覆盖提示合并 till_area 坐标范围，且不再存在重复的 SprinklerSpareTiles ──
        var tActions = modAsm.GetType("BlindWhaleFarmer.GameActions");
        var mSprHint = tActions.GetMethod("FormatSprinklerCoverageHint", Any);
        string sprBoth = (string)mSprHint.Invoke(null, new object[] { 2, 3, 2, false, "60,18,65,22" });
        string sprBare = (string)mSprHint.Invoke(null, new object[] { 1, 5, 0, false, "60,18,62,20" });
        string sprWinter = (string)mSprHint.Invoke(null, new object[] { 2, 5, 0, true, "60,18,62,20" });
        check(sprBoth.Contains("till_area 60,18,65,22") && sprBare.Contains("till_area 60,18,62,20"), "非冬季洒水器荒地提示带 till_area 范围坐标");
        check(sprWinter.Contains("clear_area") && !sprWinter.Contains("till_area"), "冬季杂物模式不带 till_area 坐标");
        check(tActions.GetMethod("SprinklerSpareTiles", Any) == null, "已移除重复且不再使用的 SprinklerSpareTiles");

        // ── 4. 节日界面说明合并（无 leave_festival，含商店与星星币） ──
        var mFest = tObserver.GetMethod("FormatFestivalMenuLine", Any);
        string festMain = (string)mFest.Invoke(null, new object[] { true, true, null, null });
        string festHost = (string)mFest.Invoke(null, new object[] { false, true, "皮埃尔摊位", 1200 });
        string festGuest = (string)mFest.Invoke(null, new object[] { false, false, null, null });
        check(festMain.Contains("festival start") && festMain.Contains("别 festival leave"), "节日主活动提示正确");
        check(festHost.Contains("星星币：1200") && festHost.Contains("皮埃尔摊位") && festHost.Contains("festival leave") && !festHost.Contains("leave_festival"), "节日主机提示含星星币、商店和 festival leave");
        check(festGuest.Contains("只有主机能开始") && festGuest.Contains("festival leave"), "节日农场工人提示正确");

        // ── 5. 笔记新方案：不截断、1500 字显示阈值、超长提醒、里程碑一次性提醒 ──
        var mReply = tAgent.GetMethod("FormatUpdateNotesReply", Any);
        var mNotesState = tAgent.GetMethod("FormatNotesForState", Any);
        var mClip = tAgent.GetMethod("ClipPrefix", Any);

        string notes300 = new string('记', 300);
        string notes2000 = "开头目标：" + new string('内', 1995);
        string rep300 = (string)mReply.Invoke(null, new object[] { notes300 });
        string rep2000 = (string)mReply.Invoke(null, new object[] { notes2000 });
        check(rep300.Contains("300 字") && !rep300.Contains("精简"), "300 字笔记更新回复简洁不催精简");
        check(rep2000.Contains("2000 字") && rep2000.Contains("精简"), "2000 字笔记更新回复提醒精简且不截断");

        string st300 = (string)mNotesState.Invoke(null, new object[] { notes300, false, true });
        string st2000Def = (string)mNotesState.Invoke(null, new object[] { notes2000, false, true });
        string st2000Full = (string)mNotesState.Invoke(null, new object[] { notes2000, true, true });
        string st2000Ai = (string)mNotesState.Invoke(null, new object[] { notes2000, true, false });
        check(st300 == notes300, "1500 字以内笔记全文显示");
        check(st2000Def.StartsWith("开头目标：") && st2000Def.Length < 700 && st2000Def.Contains("笔记共 2000 字") && st2000Def.Contains("section=notes") && st2000Def.Contains("精简"),
            "超过 1500 字默认只显示开头并提示 section=notes 与精简");
        check(st2000Full.StartsWith(notes2000) && st2000Full.Contains("笔记共 2000 字") && st2000Full.Contains("精简"),
            "fullNotes=true（section=notes 或 full=true）返回全文并附精简提醒");
        check(st2000Ai.StartsWith(notes2000) && !st2000Ai.Contains("section=notes") && st2000Ai.Contains("精简"),
            "内置 AI 路径（fullNotes=true）给全文并附精简提醒，不误提 section=notes");

        string withEmoji = new string('a', 4) + "😀" + "b";
        string clipped = (string)mClip.Invoke(null, new object[] { withEmoji, 5 });
        check(clipped == "aaaa", "ClipPrefix 不拆断 UTF-16 高低代理对");

        // 里程碑提醒：基准不触发；新一天/任务/房子/解锁各只提醒一次；update_notes 清掉待提醒
        object MakeSnap(int day = 1, int house = 0, uint quests = 0, bool gh = false, bool bus = false, bool boat = false) =>
            Activator.CreateInstance(tSnap, Any, null, new object[] { day, house, quests, gh, bus, false, false, boat, false, false, false }, null);
        var tracker = Activator.CreateInstance(tTracker, Any, null, Array.Empty<object>(), null);
        var mSync = tTracker.GetMethod("Sync", Any);
        var mTake = tTracker.GetMethod("TakeReminder", Any);
        var mMark = tTracker.GetMethod("MarkUpdated", Any);

        mSync.Invoke(tracker, new object[] { MakeSnap(day: 1) });
        check(mTake.Invoke(tracker, null) == null, "笔记提醒：读档初始基准不触发提醒");

        mSync.Invoke(tracker, new object[] { MakeSnap(day: 2) });
        string remDay = (string)mTake.Invoke(tracker, null);
        check(remDay != null && remDay.Contains("新的一天") && remDay.Contains("更新笔记"), "笔记提醒：新的一天触发提醒：" + remDay);
        check(mTake.Invoke(tracker, null) == null, "笔记提醒：取一次后清空，同一天不重复提醒");

        mSync.Invoke(tracker, new object[] { MakeSnap(day: 2, quests: 1) });
        string remQuest = (string)mTake.Invoke(tracker, null);
        check(remQuest != null && remQuest.Contains("任务"), "笔记提醒：完成任务触发提醒");

        mSync.Invoke(tracker, new object[] { MakeSnap(day: 2, quests: 1, house: 1, bus: true) });
        mMark.Invoke(tracker, null);
        check(mTake.Invoke(tracker, null) == null, "笔记提醒：已调用 update_notes 后清除待发提醒");

        // ── 6. instructions 运行时保护 ──
        var mSafeInstr = tServer.GetMethod("BuildSafeInstructions", Any, null, new[] { typeof(string), typeof(string), typeof(string) }, null);
        var normal = ((string text, bool truncated, int originalBytes))mSafeInstr.Invoke(null, new object[] { "规则", "普通攻略", "MCP说明" });
        check(!normal.truncated && normal.text.Contains("普通攻略"), "instructions 未超限时保留完整攻略");

        string hugeGuide = new string('攻', 15000); // 45000 UTF-8 字节
        var guarded = ((string text, bool truncated, int originalBytes))mSafeInstr.Invoke(null, new object[] { "规则", hugeGuide, "MCP说明" });
        int guardedBytes = Encoding.UTF8.GetByteCount("### MCP server: stardew\n\n" + guarded.text);
        check(guarded.truncated && guardedBytes <= 32768 && guarded.text.Contains("get_guide") && guarded.text.Contains("规则") && guarded.text.Contains("MCP说明"),
            $"instructions 超长时自动省略攻略并保底在 32768 字节内（实际 {guardedBytes} 字节）");
    }
}
