using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

static class StateSlimBatch3Tests
{
    public static void Run(Assembly modAsm, Action<bool, string> check)
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var tAgent = modAsm.GetType("BlindWhaleFarmer.Agent");
        var tQueryEntry = tAgent.GetNestedType("QueryEntry", Any);
        var tObserver = modAsm.GetType("BlindWhaleFarmer.Observer");
        var tOnceCache = tObserver.GetNestedType("OnceCache", Any);
        var tItem = tObserver.GetNestedType("TodayActionItem", Any);
        var tTracker = tObserver.GetNestedType("DailyHintTracker", Any);
        var tTools = modAsm.GetType("BlindWhaleFarmer.Tools");
        var tServer = modAsm.GetType("BlindWhaleFarmer.McpServer");
        var tSession = modAsm.GetType("BlindWhaleFarmer.PlaySession");
        var tConfig = modAsm.GetType("BlindWhaleFarmer.ModConfig");
        var tMain = modAsm.GetType("BlindWhaleFarmer.MainThread");
        var tActions = modAsm.GetType("BlindWhaleFarmer.GameActions");

        // ── 1. “上一步查到的信息”块：空列表、正常全文、超 3000 字从后往前截断 ──
        var mFormatQueries = tAgent.GetMethod("FormatLastQueryResults", Any);
        var qListType = typeof(List<>).MakeGenericType(tQueryEntry);
        IList MakeQueryList(params (string name, string args, string res)[] items)
        {
            var l = (IList)Activator.CreateInstance(qListType);
            foreach (var (name, args, res) in items)
                l.Add(Activator.CreateInstance(tQueryEntry, new object[] { name, args, res }));
            return l;
        }

        string qEmpty = (string)mFormatQueries.Invoke(null, new object[] { MakeQueryList(), 3000 });
        check(qEmpty == null, "上一步查到的信息：无查询时返回 null（不拼空块）");

        var qTwo = MakeQueryList(
            ("get_state", "{\"section\":\"箱子\"}", "## 箱子\nFarm (60,15): 木材x120、石头x80"),
            ("list_chests", "{}", "成功：共 1 个箱子，含木材x120"));
        string qNormal = (string)mFormatQueries.Invoke(null, new object[] { qTwo, 3000 });
        check(qNormal != null && qNormal.Contains("### get_state") && qNormal.Contains("木材x120") && qNormal.Contains("### list_chests") && !qNormal.Contains("已截断"),
            "上一步查到的信息：未超 3000 字时保留两条查询全文");

        string bigHead = "开头特征_HEAD_KEEP_";
        string bigTail = "_TAIL_DROP_末尾特征";
        string bigBody = bigHead + new string('甲', 3500) + bigTail;
        var qBig = MakeQueryList(("get_state", "{\"section\":\"人物\"}", bigBody));
        string qClipped = (string)mFormatQueries.Invoke(null, new object[] { qBig, 3000 });
        check(qClipped != null && qClipped.Length <= 3000 && qClipped.Contains(bigHead) && !qClipped.Contains(bigTail) && qClipped.Contains("已截断"),
            $"上一步查到的信息：超出 3000 字时从后往前截断并注明已截断（实际 {qClipped?.Length} 字）");

        // 代理对不被拆断
        var qEmoji = MakeQueryList(("list_chests", "{}", new string('a', 40) + "🎁🎁🎁🎁🎁🎁🎁🎁🎁🎁🎁🎁🎁🎁🎁🎁🎁🎁🎁🎁"));
        string qEmojiClip = (string)mFormatQueries.Invoke(null, new object[] { qEmoji, 70 });
        bool validSurrogates = qEmojiClip != null && qEmojiClip.Length <= 70 && qEmojiClip.Contains("已截断");
        if (validSurrogates)
        {
            for (int i = 0; i < qEmojiClip.Length; i++)
            {
                if (char.IsHighSurrogate(qEmojiClip[i]) && (i + 1 >= qEmojiClip.Length || !char.IsLowSurrogate(qEmojiClip[i + 1])))
                    validSurrogates = false;
            }
        }
        check(validSurrogates, "上一步查到的信息：截断不拆断 UTF-16 代理对");

        // ── 2. 只保留最近一步的结果，再往前的丢掉 ──
        var agent = Activator.CreateInstance(tAgent, Any, null, new object[] { null }, null);
        var mSetLast = tAgent.GetMethod("SetLastStepQueries", Any);
        var mGetLast = tAgent.GetMethod("GetLastStepQueries", Any);
        var mClearLog = tAgent.GetMethod("ClearLog", Any);

        mSetLast.Invoke(agent, new object[] { MakeQueryList(("get_state", "{\"section\":\"箱子\"}", "步骤1箱子")) });
        var step1Read = (ICollection)mGetLast.Invoke(agent, null);
        check(step1Read.Count == 1, "上一步查到的信息：步骤 1 存入 1 条查询");

        mSetLast.Invoke(agent, new object[] { MakeQueryList(("list_machines", "{}", "步骤2机器")) });
        var step2Read = (IList)mGetLast.Invoke(agent, null);
        string step2Text = (string)mFormatQueries.Invoke(null, new object[] { step2Read, 3000 });
        check(step2Read.Count == 1 && step2Text.Contains("步骤2机器") && !step2Text.Contains("步骤1箱子"),
            "上一步查到的信息：步骤 2 覆盖步骤 1，旧结果被丢掉");

        mSetLast.Invoke(agent, new object[] { MakeQueryList() });
        var step3Read = (ICollection)mGetLast.Invoke(agent, null);
        check(step3Read.Count == 0, "上一步查到的信息：下一步无只读查询时自动清空");

        mSetLast.Invoke(agent, new object[] { MakeQueryList(("gift_info", "{}", "礼物表")) });
        mClearLog.Invoke(agent, null);
        check(((ICollection)mGetLast.Invoke(agent, null)).Count == 0, "上一步查到的信息：ClearLog 同步清空");

        // ── 3. 内置 AI 的 get_state 工具：只读、不算失败、Schema 与参数解析 ──
        var readOnly = (HashSet<string>)tTools.GetField("ReadOnlyTools", Any).GetValue(null);
        check(readOnly.Contains("get_state"), "Tools.ReadOnlyTools 包含 get_state");

        var mIsQuery = tAgent.GetMethod("IsQueryTool", Any);
        var mIsFailed = tAgent.GetMethod("IsToolCallFailed", Any);
        check((bool)mIsQuery.Invoke(null, new object[] { "get_state" })
            && (bool)mIsQuery.Invoke(null, new object[] { "list_chests" })
            && !(bool)mIsQuery.Invoke(null, new object[] { "move_to" }),
            "Agent.IsQueryTool 正确区分只读查询与行动工具");

        check(!(bool)mIsFailed.Invoke(null, new object[] { "get_state", "## 基本状态\n时间：春1日" }),
            "get_state 返回正常状态（不以“成功”开头）不算失败");
        check((bool)mIsFailed.Invoke(null, new object[] { "get_state", "失败：参数 full 要 true/false" })
            && (bool)mIsFailed.Invoke(null, new object[] { "get_state", "错误：异常" }),
            "get_state 返回失败/错误时正确识别为失败");
        check(!(bool)mIsFailed.Invoke(null, new object[] { "move_to", "成功：已到达" })
            && (bool)mIsFailed.Invoke(null, new object[] { "move_to", "失败：走不到" }),
            "普通工具仍按“成功”前缀判定");

        var main = Activator.CreateInstance(tMain, Any, null, new object[] { null }, null);
        var actions = Activator.CreateInstance(tActions, Any, null, new object[] { null, null }, null);
        Func<string, string> notesFn = s => "成功：" + s;
        var tools = Activator.CreateInstance(tTools, Any, null, new object[] { main, actions, notesFn }, null);
        var schema = (JsonArray)tTools.GetProperty("Schema", Any).GetValue(tools);
        var gsSchema = schema.FirstOrDefault(t => t["function"]["name"].GetValue<string>() == "get_state");
        var gsProps = gsSchema?["function"]?["parameters"]?["properties"] as JsonObject;
        var gsReq = gsSchema?["function"]?["parameters"]?["required"] as JsonArray;
        check(gsSchema != null && gsProps?["section"]?["type"]?.GetValue<string>() == "string"
            && gsProps?["full"]?["type"]?.GetValue<string>() == "boolean" && gsReq?.Count == 0,
            "内置 AI Tools.Schema 包含 get_state（可选 section/full）");
        check((bool)tTools.GetMethod("IsKnown", Any).Invoke(tools, new object[] { "get_state" }),
            "Tools.IsKnown 认识 get_state");

        // ParseGetStateArgs 复用别名与校验
        var mParseGs = tServer.GetMethod("ParseGetStateArgs", Any);
        dynamic pAlias = mParseGs.Invoke(null, new object[] { JsonNode.Parse("{\"part\":\"箱子\",\"full\":true}") });
        check((bool)pAlias.Item1 && (string)pAlias.Item3 == "箱子" && (bool)pAlias.Item4,
            "ParseGetStateArgs 复用别名 part→section 与 full=true");
        dynamic pBadFull = mParseGs.Invoke(null, new object[] { JsonNode.Parse("{\"full\":\"maybe\"}") });
        check(!(bool)pBadFull.Item1 && ((string)pBadFull.Item2).Contains("失败"),
            "ParseGetStateArgs 拒绝非法 full 参数");

        // PlaySession.Gate 放行 get_state
        var cfg = Activator.CreateInstance(tConfig);
        tConfig.GetProperty("SessionDays").SetValue(cfg, 1);
        var session = Activator.CreateInstance(tSession, Any, null, new object[] { cfg }, null);
        tSession.GetMethod("Touch").Invoke(session, null);
        tSession.GetMethod("OnDayStarted").Invoke(session, null);
        check(tSession.GetMethod("Gate").Invoke(session, new object[] { "move_to" }) != null
            && tSession.GetMethod("Gate").Invoke(session, new object[] { "get_state" }) == null,
            "PlaySession.Gate 到上限后仍放行 get_state");

        // ── 4. noCollapse 时今日可做每次都给全文，且不影响 MCP 的 DailyHintTracker 与 OnceCache ──
        var tracker = Activator.CreateInstance(tTracker);
        var mFilterFirst = tTracker.GetMethod("FilterFirstToday", Any);
        var itemListType = typeof(List<>).MakeGenericType(tItem);
        var items = (IList)Activator.CreateInstance(itemListType);
        items.Add(Activator.CreateInstance(tItem, new object[] { "birthday", "刘易斯", "生日：刘易斯（今天）", "今天是刘易斯生日全文" }));
        items.Add(Activator.CreateInstance(tItem, new object[] { "cart", "Forest", "猪车（Forest）", "猪车今天营业全文" }));

        // 先让内置 AI 连续调两次（record=false, noCollapse=true）：两次都给全文
        var aiStep1 = (IList)mFilterFirst.Invoke(tracker, new object[] { 7, items, false, true });
        var aiStep2 = (IList)mFilterFirst.Invoke(tracker, new object[] { 7, items, false, true });
        check(aiStep1.Count == 2 && aiStep2.Count == 2,
            "DailyHintTracker：noCollapse=true 时内置 AI 连续两步都拿到今日可做全文");

        // 再让 MCP 调两次（record=true, noCollapse=false）：第一次照常给全文，第二次照常折叠
        var mcpStep1 = (IList)mFilterFirst.Invoke(tracker, new object[] { 7, items, true, false });
        var mcpStep2 = (IList)mFilterFirst.Invoke(tracker, new object[] { 7, items, true, false });
        check(mcpStep1.Count == 2 && mcpStep2.Count == 0,
            "DailyHintTracker：内置 AI 先调过也不影响 MCP 首次给全文、二次折叠");

        // MCP 折叠后，内置 AI 再调（record=false, noCollapse=true）：照样给全文
        var aiStep3 = (IList)mFilterFirst.Invoke(tracker, new object[] { 7, items, false, true });
        check(aiStep3.Count == 2,
            "DailyHintTracker：MCP 折叠后内置 AI（noCollapse=true）仍能拿到今日可做全文");

        // OnceCache：内置 AI (showAll=true, record=false) 与 MCP (showAll=false, record=true) 互不影响
        var once = Activator.CreateInstance(tOnceCache, new object[] { TimeSpan.FromMinutes(10) });
        var mCheckOnce = tOnceCache.GetMethod("Check", Any);
        var t0 = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        string longVal = new string('箱', 120);

        string aiOnce1 = (string)mCheckOnce.Invoke(once, new object[] { "chests", longVal, true, false, false, t0 });
        string mcpOnce1 = (string)mCheckOnce.Invoke(once, new object[] { "chests", longVal, false, true, false, t0.AddSeconds(5) });
        string mcpOnce2 = (string)mCheckOnce.Invoke(once, new object[] { "chests", longVal, false, true, false, t0.AddSeconds(10) });
        string aiOnce2 = (string)mCheckOnce.Invoke(once, new object[] { "chests", longVal, true, false, false, t0.AddSeconds(15) });
        check(aiOnce1 == longVal && mcpOnce1 == longVal && mcpOnce2.StartsWith("（") && aiOnce2 == longVal,
            "OnceCache：内置 AI（noCollapse+record=false）与 MCP 折叠状态完全互不影响");

        // ── 5. Agent.Rules 补充紧凑状态说明 & instructions 长度在 32768 字节内 ──
        string rules = (string)tAgent.GetField("Rules", Any).GetValue(null);
        check(rules.Contains("紧凑状态") && rules.Contains("get_state") && rules.Contains("上一步查到的信息"),
            "Agent.Rules 已补充紧凑状态、get_state section 与“上一步查到的信息”说明");

        var offlineInstr = (string)tServer.GetProperty("Instructions", Any).GetValue(null);
        int instrBytes = Encoding.UTF8.GetByteCount("### MCP server: stardew\n\n" + offlineInstr);
        check(instrBytes <= 32768, $"Batch 3 同步 Rules 后 MCP instructions {instrBytes} / 32768 字节");

        // ── 6. 后期实测发现的 5 项修复单测 ──
        // 6.1 MCP 显式传 section 时被点名段不走 Once 折叠（连查两次均给全文），未点名段照旧折叠
        var mExplicitFilter = tServer.GetMethod("BuildExplicitSectionFilter", Any);
        var expChest = (Func<string, bool>)mExplicitFilter.Invoke(null, new object[] { "箱子" });
        var expMach = (Func<string, bool>)mExplicitFilter.Invoke(null, new object[] { "machines" });
        var expNull = (Func<string, bool>)mExplicitFilter.Invoke(null, new object[] { "" });
        check(expChest != null && expChest("箱子") && !expChest("基本状态") && !expChest("农场机器"),
            "BuildExplicitSectionFilter：仅匹配显式点名的段，不含自动保留的基本状态");
        check(expMach != null && expMach("农场机器") && !expMach("箱子") && expNull == null,
            "BuildExplicitSectionFilter：支持英文别名 machines 且空参返回 null");

        var onceSec = Activator.CreateInstance(tOnceCache, new object[] { TimeSpan.FromMinutes(10) });
        string spendVal = new string('花', 120);
        // 模拟两次连续 get_state(section="箱子")：箱子段 forceFull=expChest("箱子")=true，基本状态 forceFull=expChest("基本状态")=false
        string c1 = (string)mCheckOnce.Invoke(onceSec, new object[] { "chests", longVal, expChest("箱子"), true, false, t0 });
        string s1 = (string)mCheckOnce.Invoke(onceSec, new object[] { "spend", spendVal, expChest("基本状态"), true, false, t0 });
        string c2 = (string)mCheckOnce.Invoke(onceSec, new object[] { "chests", longVal, expChest("箱子"), true, false, t0.AddSeconds(5) });
        string s2 = (string)mCheckOnce.Invoke(onceSec, new object[] { "spend", spendVal, expChest("基本状态"), true, false, t0.AddSeconds(5) });
        check(c1 == longVal && c2 == longVal, "同一个 section=箱子 连查两次，两次均返回全文不被 Once 折叠");
        check(s1 == spendVal && s2.StartsWith("（"), "未显式点名的基本状态段（花钱建议）第二次照常折叠");

        // 6.2 农场机器紧凑摘要：超过 4 类可收机器时补“等另N台”，台数加总一致
        var mMachSum = tActions.GetMethod("FormatFarmMachineSummary", Any);
        string m5 = (string)mMachSum.Invoke(null, new object[]
        {
            45, 15, 17, 13,
            new[] { ("小桶", 4), ("熔炉", 3), ("罐头瓶", 3), ("蜂房", 3), ("种子生产器", 2) }
        });
        check(m5.Contains("可收 15") && m5.Contains("小桶4") && m5.Contains("等另2台"),
            "农场机器紧凑摘要 5 类可收时附“等另2台”，台数加总对得上：" + m5);
        string m4 = (string)mMachSum.Invoke(null, new object[]
        {
            20, 10, 5, 5,
            new[] { ("小桶", 4), ("熔炉", 3), ("罐头瓶", 2), ("蜂房", 1) }
        });
        check(!m4.Contains("等另") && m4.Contains("蜂房1"),
            "农场机器紧凑摘要 ≤4 类可收时不写“等另”：" + m4);

        // 6.3 附近物体：多组加工中机器只在整段末尾提示一次“剩余时间用 list_machines 看”
        var mNearbyLines = tObserver.GetMethod("FormatNearbyGroupLines", Any);
        string procHint = (string)tObserver.GetField("ProcessingMachineHint", Any).GetValue(null);
        string nearbyText = (string)mNearbyLines.Invoke(null, new object[]
        {
            new[]
            {
                ("熔炉（加工中：铜锭）", procHint, "(50,16)"),
                ("熔炉（加工中：铁锭）", procHint, "(51,16)"),
                ("小桶（加工中：果酒）", procHint, "(48,15)"),
                ("宝箱", "箱子", "(63,13)")
            }
        });
        int hintCount = nearbyText.Split(procHint).Length - 1;
        check(hintCount == 1 && !nearbyText.Contains($"[{procHint}]") && nearbyText.Contains("（加工中机器的" + procHint + "）"),
            "附近物体多组加工中机器仅在段末提示一次 list_machines");
        string nearbyNoProc = (string)mNearbyLines.Invoke(null, new object[]
        {
            new[] { ("宝箱", "箱子", "(63,13)") }
        });
        check(!nearbyNoProc.Contains(procHint), "附近物体无加工中机器时不附加 list_machines 提示");

        // 6.4 本地出口：带 36 位 GUID 的鸡舍/畜棚室内名改为“建筑名(x,y)”，普通地点原样保留
        var tExits = tObserver.Assembly.GetType("BlindWhaleFarmer.Exits");
        var mFriendly = tExits.GetMethod("FriendlyExitTarget", Any);
        var ptBarn = new Microsoft.Xna.Framework.Point(25, 25);
        var ptCoop = new Microsoft.Xna.Framework.Point(25, 16);
        string fBarn = (string)mFriendly.Invoke(null, new object[] { "Barn554eee36-3620-4559-bba0-68055156d6e0", "Barn", ptBarn });
        string fCoop = (string)mFriendly.Invoke(null, new object[] { "Coop06f51655-84e9-403e-9164-33f64aaac3e7", "Coop", ptCoop });
        string fNormal = (string)mFriendly.Invoke(null, new object[] { "FarmHouse", "Farmhouse", new Microsoft.Xna.Framework.Point(64, 14) });
        check(fBarn == "畜棚(25,25)" && fCoop == "鸡舍(25,16)" && fNormal == "FarmHouse",
            $"本地出口 GUID 转换正确：{fBarn} / {fCoop} / {fNormal}");

        // 6.5 ResolveLocation 建筑显示名反查（MatchBuildingExitName 纯函数）
        var tCand = tActions.GetNestedType("BuildingExitCandidate", Any);
        var mMatchBld = tActions.GetMethod("MatchBuildingExitName", Any);
        object MakeCand(string disp, string bType, string label, string ind) =>
            Activator.CreateInstance(tCand, new object[] { disp, bType, label, ind });
        var candArray = Array.CreateInstance(tCand, 3);
        candArray.SetValue(MakeCand("鸡舍(25,16)", "Coop", "鸡舍", "Coop06f51655-84e9-403e-9164-33f64aaac3e7"), 0);
        candArray.SetValue(MakeCand("鸡舍(35,16)", "Coop", "鸡舍", "Coop99999999-84e9-403e-9164-33f64aaac3e7"), 1);
        candArray.SetValue(MakeCand("畜棚(25,25)", "Barn", "畜棚", "Barn554eee36-3620-4559-bba0-68055156d6e0"), 2);

        var rExact = ((string indoorsName, string ambiguousError))mMatchBld.Invoke(null, new object[] { "鸡舍(25,16)", candArray });
        check(rExact.indoorsName == "Coop06f51655-84e9-403e-9164-33f64aaac3e7" && rExact.ambiguousError == null,
            "MatchBuildingExitName：精确命中带坐标的显示名“鸡舍(25,16)”");
        var rFullWidth = ((string indoorsName, string ambiguousError))mMatchBld.Invoke(null, new object[] { "鸡舍（35,16）", candArray });
        check(rFullWidth.indoorsName == "Coop99999999-84e9-403e-9164-33f64aaac3e7" && rFullWidth.ambiguousError == null,
            "MatchBuildingExitName：兼容全角括号“鸡舍（35,16）”");
        var rSingle = ((string indoorsName, string ambiguousError))mMatchBld.Invoke(null, new object[] { "畜棚", candArray });
        check(rSingle.indoorsName == "Barn554eee36-3620-4559-bba0-68055156d6e0" && rSingle.ambiguousError == null,
            "MatchBuildingExitName：只有一栋时只写“畜棚”直接命中");
        var rMulti = ((string indoorsName, string ambiguousError))mMatchBld.Invoke(null, new object[] { "鸡舍", candArray });
        check(rMulti.indoorsName == null && rMulti.ambiguousError != null
            && rMulti.ambiguousError.Contains("鸡舍(25,16)") && rMulti.ambiguousError.Contains("鸡舍(35,16)"),
            "MatchBuildingExitName：有多栋时只写“鸡舍”报错并列出各栋显示名：" + rMulti.ambiguousError);
        var rNone = ((string indoorsName, string ambiguousError))mMatchBld.Invoke(null, new object[] { "棚屋", candArray });
        check(rNone.indoorsName == null && rNone.ambiguousError == null,
            "MatchBuildingExitName：不存在的建筑名返回 null");

        // ── 7. 代码审查问题修复补测（#1、#4、#6、#7、#10、#11、#14） ──
        // 7.1 带 "## " 标题的长笔记：section=notes 不截断，section=任务 / 背包 不串段
        var mFilterWithNotes = tServer.GetMethod("FilterSectionsWithNotes", Any);
        string stateForNotes = "## 基本状态\n时间：春 7 日\n## 当前界面\n无\n## 背包（序号: 物品）\n0: 锄头\n## 任务\n- 认识大家\n";
        string headingNotes = "## 阶段目标\n第一段目标内容\n## 任务\n笔记里的假任务段落\n## 重要坐标\n" + new string('记', 1800) + "\n末尾标记_END_OF_NOTES";
        string notesOnly = (string)mFilterWithNotes.Invoke(null, new object[] { stateForNotes, "notes", headingNotes });
        check(notesOnly.Contains("## 长期笔记") && notesOnly.Contains("## 阶段目标") && notesOnly.Contains("## 重要坐标") && notesOnly.Contains("末尾标记_END_OF_NOTES") && !notesOnly.Contains("没有对应的段落"),
            "FilterSectionsWithNotes：含 ## 标题的 2000 字长笔记在 section=notes 下完整保留不截断");
        string questsOnly = (string)mFilterWithNotes.Invoke(null, new object[] { stateForNotes, "任务", headingNotes });
        check(questsOnly.Contains("认识大家") && !questsOnly.Contains("笔记里的假任务段落") && !questsOnly.Contains("阶段目标") && !questsOnly.Contains("重要坐标"),
            "FilterSectionsWithNotes：查 section=任务 时笔记内的 ## 任务 标题不串段也不污染全部段落列表");

        // 7.2 空 section 归一化为 null（[""]、["  "]、",,,"）
        foreach (string emptyJson in new[] { "{\"section\":[\"\"]}", "{\"section\":[\"  \",\"\"]}", "{\"section\":\",,,\"}", "{\"section\":\"   \"}" })
        {
            dynamic pe = mParseGs.Invoke(null, new object[] { JsonNode.Parse(emptyJson) });
            check((bool)pe.Item1 && (string)pe.Item3 == null, $"ParseGetStateArgs：空 section {emptyJson} 归一化为 null");
        }

        // 7.3 NotesReminderTracker 连续两次 Sync 未消费时合并保留，不互相覆盖
        var tNotesSnap = tAgent.GetNestedType("NotesMilestoneSnapshot", Any);
        var tNotesTracker = tAgent.GetNestedType("NotesReminderTracker", Any);
        object MakeNotesSnap(int day = 1, int house = 0, uint quests = 0, bool bus = false) =>
            Activator.CreateInstance(tNotesSnap, Any, null, new object[] { day, house, quests, false, bus, false, false, false, false, false, false }, null);
        var nTracker = Activator.CreateInstance(tNotesTracker, Any, null, Array.Empty<object>(), null);
        var mNSync = tNotesTracker.GetMethod("Sync", Any);
        var mNTake = tNotesTracker.GetMethod("TakeReminder", Any);
        mNSync.Invoke(nTracker, new object[] { MakeNotesSnap(day: 1) });
        mNSync.Invoke(nTracker, new object[] { MakeNotesSnap(day: 2) });
        mNSync.Invoke(nTracker, new object[] { MakeNotesSnap(day: 2, quests: 1) });
        string mergedRem = (string)mNTake.Invoke(nTracker, null);
        check(mergedRem != null && mergedRem.Contains("新的一天") && mergedRem.Contains("任务"),
            "NotesReminderTracker：连续两次 Sync 未消费时合并两条原因：" + mergedRem);
        check(mNTake.Invoke(nTracker, null) == null, "NotesReminderTracker：合并消费后清空");

        // 7.4 BuildSafeInstructions UTF-8 二分截断（连不含攻略的 rules + mcpNotes 也超限时安全截断且不拆代理对）
        var mSafeInstr = tServer.GetMethod("BuildSafeInstructions", Any, null, new[] { typeof(string), typeof(string), typeof(string) }, null);
        string giantRules = new string('规', 11000) + "😀😀😀" + new string('则', 2000); // > 39000 UTF-8 字节
        var binCut = ((string text, bool truncated, int originalBytes))mSafeInstr.Invoke(null, new object[] { giantRules, "短攻略", "尾注" });
        int cutBytes = Encoding.UTF8.GetByteCount(binCut.text);
        bool cutSurrogatesOk = true;
        for (int i = 0; i < binCut.text.Length; i++)
        {
            if (char.IsHighSurrogate(binCut.text[i]) && (i + 1 >= binCut.text.Length || !char.IsLowSurrogate(binCut.text[i + 1])))
                cutSurrogatesOk = false;
        }
        check(binCut.truncated && cutBytes <= 32768 - 256 && cutBytes > 32000 && cutSurrogatesOk,
            $"BuildSafeInstructions：rules 本身超限时走 UTF-8 二分截断，结果 {cutBytes} 字节且不拆代理对");

        // 7.5 ContentSignature + DailyHintTracker：内容不变折叠，内容变化当天再给一次全文
        var mSig = tObserver.GetMethod("ContentSignature", Any);
        string sigA = (string)mSig.Invoke(null, new object[] { "花钱建议：买铜镐" });
        string sigB = (string)mSig.Invoke(null, new object[] { "花钱建议：买铜镐、建鸡舍" });
        check(!string.IsNullOrEmpty(sigA) && sigA != sigB, $"ContentSignature：不同内容生成不同签名（{sigA} vs {sigB}）");
        var dynTracker = Activator.CreateInstance(tTracker);
        var dynList1 = (IList)Activator.CreateInstance(itemListType);
        dynList1.Add(Activator.CreateInstance(tItem, new object[] { "spend", sigA, "有花钱建议", "花钱建议：买铜镐" }));
        var dynList2 = (IList)Activator.CreateInstance(itemListType);
        dynList2.Add(Activator.CreateInstance(tItem, new object[] { "spend", sigB, "有花钱建议", "花钱建议：买铜镐、建鸡舍" }));
        var dFirst = (IList)mFilterFirst.Invoke(dynTracker, new object[] { 10, dynList1, true, false });
        var dSame = (IList)mFilterFirst.Invoke(dynTracker, new object[] { 10, dynList1, true, false });
        var dChanged = (IList)mFilterFirst.Invoke(dynTracker, new object[] { 10, dynList2, true, false });
        var dChangedAgain = (IList)mFilterFirst.Invoke(dynTracker, new object[] { 10, dynList2, true, false });
        check(dFirst.Count == 1 && dSame.Count == 0 && dChanged.Count == 1 && dChangedAgain.Count == 0,
            "DailyHintTracker + ContentSignature：同天内容不变折叠，内容变化再给一次全文后继续折叠");

        // 7.6 升级建筑简称（Big Coop / Deluxe Barn）、全角逗号与无空格匹配，以及 FriendlyExitTarget 空 buildingType 回退
        var upgCands = Array.CreateInstance(tCand, 2);
        upgCands.SetValue(MakeCand("鸡舍(10,12)", "Big Coop", "大鸡舍", "Coop11111111-1111-1111-1111-111111111111"), 0);
        upgCands.SetValue(MakeCand("畜棚(20,12)", "Deluxe Barn", "高级畜棚", "Barn22222222-2222-2222-2222-222222222222"), 1);
        var rUpgCoop = ((string indoorsName, string ambiguousError))mMatchBld.Invoke(null, new object[] { "鸡舍", upgCands });
        var rUpgBarn = ((string indoorsName, string ambiguousError))mMatchBld.Invoke(null, new object[] { "畜棚", upgCands });
        var rNoSpace = ((string indoorsName, string ambiguousError))mMatchBld.Invoke(null, new object[] { "BigCoop", upgCands });
        var rCnComma = ((string indoorsName, string ambiguousError))mMatchBld.Invoke(null, new object[] { "鸡舍（10，12）", upgCands });
        check(rUpgCoop.indoorsName == "Coop11111111-1111-1111-1111-111111111111"
            && rUpgBarn.indoorsName == "Barn22222222-2222-2222-2222-222222222222"
            && rNoSpace.indoorsName == "Coop11111111-1111-1111-1111-111111111111"
            && rCnComma.indoorsName == "Coop11111111-1111-1111-1111-111111111111",
            "MatchBuildingExitName：支持升级建筑简称（Big Coop/Deluxe Barn）、去空格匹配与中文全角逗号");
        string fFallback = (string)mFriendly.Invoke(null, new object[] { "Shed06f51655-84e9-403e-9164-33f64aaac3e7", "", new Microsoft.Xna.Framework.Point(15, 18) });
        check(fFallback == "棚屋(15,18)", $"FriendlyExitTarget：buildingType 为空时按前缀回退为 {fFallback}");

        // 7.7 Tools.Execute("get_state", ...) 端到端走 GetStateHandler 且不触发 GoalReminder；McpServer.ToolList 不重复暴露 get_state
        tTools.GetProperty("Session", Any).SetValue(tools, session);
        tTools.GetProperty("IsWorldReadyCheck", Any).SetValue(tools, (Func<bool>)(() => true));
        tTools.GetProperty("GetStateHandler", Any).SetValue(tools, (Func<JsonObject, string>)(a => "HANDLER_OK:" + (a?["section"]?.GetValue<string>() ?? "default")));
        var gsTask = (System.Threading.Tasks.Task<string>)tTools.GetMethod("Execute", Any).Invoke(tools, new object[] { "get_state", "{\"section\":\"箱子\"}" });
        tMain.GetMethod("Tick", Any).Invoke(main, new object[] { true });
        bool gsDone = gsTask.Wait(1000);
        string gsExec = gsDone ? gsTask.Result : "TIMEOUT";
        check(gsDone && gsExec == "HANDLER_OK:箱子" && !gsExec.Contains("本次游玩"),
            "Tools.Execute(\"get_state\") 端到端走 GetStateHandler 且不附带 GoalReminder：" + gsExec);
        var gsBad = (System.Threading.Tasks.Task<string>)tTools.GetMethod("Execute", Any).Invoke(tools, new object[] { "get_state", "{\"full\":\"bad\"}" });
        check(gsBad.Wait(1000) && gsBad.Result.StartsWith("失败：") && !gsBad.Result.Contains("本次游玩"),
            "Tools.Execute(\"get_state\") 非法参数直接拦截且不附带 GoalReminder：" + gsBad.Result);

        var tModEntry = modAsm.GetType("BlindWhaleFarmer.ModEntry");
        var fakeMod = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(tModEntry);
        tModEntry.GetField("Tools", Any).SetValue(fakeMod, tools);
        var fakeMcp = Activator.CreateInstance(tServer, Any, null, new object[] { fakeMod, 0 }, null);
        var mcpTools = (JsonArray)tServer.GetMethod("ToolList", Any).Invoke(fakeMcp, null);
        int gsCount = mcpTools.Count(t => t["name"]?.GetValue<string>() == "get_state");
        check(gsCount == 1, $"McpServer.ToolList 不重复暴露 get_state（实际出现 {gsCount} 次）");

        // 7.8 用真实 Observer.Build 输出测 section=今日可做 / section=基本状态 / section=notes / full=true
        var fGame1 = typeof(StardewValley.Game1).GetField("game1", Any);
        var fPlayer = typeof(StardewValley.Game1).GetField("_player", Any);
        var fLocations = typeof(StardewValley.Game1).GetField("_locations", Any);
        var prevGame1 = fGame1?.GetValue(null);
        var prevPlayer = fPlayer?.GetValue(null);
        var prevWorldState = StardewValley.Game1.netWorldState;
        try
        {
            var fakeGame = (StardewValley.Game1)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(StardewValley.Game1));
            fGame1?.SetValue(null, fakeGame);
            var worldState = new StardewValley.Network.NetWorldState();
            worldState.LocationWeather["Default"] = new StardewValley.Network.LocationWeather();
            StardewValley.Game1.netWorldState = new Netcode.NetRoot<StardewValley.Network.NetWorldState>(worldState);

            var testLoc = new StardewValley.GameLocation();
            var testMap = new xTile.Map("TestLoc");
            foreach (var layer in new[] { "Back", "Buildings", "Front" })
                testMap.AddLayer(new xTile.Layers.Layer(layer, testMap, new xTile.Dimensions.Size(10, 10), new xTile.Dimensions.Size(64, 64)));
            var sheet = new xTile.Tiles.TileSheet("t", testMap, "probe", new xTile.Dimensions.Size(4, 4), new xTile.Dimensions.Size(16, 16));
            testMap.AddTileSheet(sheet);
            var back = testMap.GetLayer("Back");
            for (int x = 0; x < 10; x++)
                for (int y = 0; y < 10; y++)
                    back.Tiles[x, y] = new xTile.Tiles.StaticTile(back, sheet, xTile.Tiles.BlendMode.Alpha, 0);
            testLoc.Map = testMap;
            testLoc.name.Value = "TestLoc";
            testLoc.isOutdoors.Value = true;

            static void InitNetFields(object obj)
            {
                for (var bt = obj.GetType(); bt != null && bt != typeof(object); bt = bt.BaseType)
                {
                    foreach (var f in bt.GetFields(Any | BindingFlags.DeclaredOnly))
                    {
                        if (!f.IsStatic && f.GetValue(obj) == null && typeof(Netcode.INetSerializable).IsAssignableFrom(f.FieldType))
                        {
                            var ctor = f.FieldType.GetConstructor(Type.EmptyTypes);
                            if (ctor != null)
                                try { f.SetValue(obj, ctor.Invoke(null)); } catch { }
                        }
                    }
                }
            }
            var testFarmer = (StardewValley.Farmer)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(StardewValley.Farmer));
            InitNetFields(testFarmer);
            var fakeTeam = (StardewValley.FarmerTeam)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(StardewValley.FarmerTeam));
            InitNetFields(fakeTeam);
            typeof(StardewValley.Farmer).GetField("team", Any)?.SetValue(testFarmer, fakeTeam);
            typeof(StardewValley.Game1).GetField("player", Any); // keep
            typeof(StardewValley.Farmer).GetField("teamRoot", Any)?.SetValue(testFarmer, new Netcode.NetRoot<StardewValley.FarmerTeam>(fakeTeam));
            var fakeBuffs = new StardewValley.Buffs.BuffManager();
            typeof(StardewValley.Buffs.BuffManager).GetField("Player", Any)?.SetValue(fakeBuffs, testFarmer);
            typeof(StardewValley.Buffs.BuffManager).GetField("Dirty", Any)?.SetValue(fakeBuffs, false);
            typeof(StardewValley.Farmer).GetField("buffs", Any)?.SetValue(testFarmer, fakeBuffs);
            typeof(StardewValley.Character).GetField("position", Any)?.SetValue(testFarmer,
                new StardewValley.Network.NetPosition(new Netcode.NetVector2(new Microsoft.Xna.Framework.Vector2(5 * 64, 5 * 64))));
            var fakeSprite = (StardewValley.AnimatedSprite)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(StardewValley.FarmerSprite));
            typeof(StardewValley.Character).GetField("sprite", Any)?.SetValue(testFarmer, new Netcode.NetRef<StardewValley.AnimatedSprite>(fakeSprite));
            fPlayer?.SetValue(null, testFarmer);
            fLocations?.SetValue(fakeGame, new List<StardewValley.GameLocation> { testLoc });
            StardewValley.Game1.currentLocation = testLoc;
            StardewValley.Game1.dayOfMonth = 7;
            StardewValley.Game1.season = StardewValley.Season.Spring;
            StardewValley.Game1.year = 1;
            StardewValley.Game1.timeOfDay = 800;

            var realObs = Activator.CreateInstance(tObserver, Any, null, new object[] { Activator.CreateInstance(tConfig), null, main }, null);
            var mBuild = tObserver.GetMethod("Build", Any);
            var mBuildSec = tServer.GetMethod("BuildSectionFilter", Any);

            string BuildWith(bool fullFlag, string sec)
            {
                bool comp = !fullFlag && sec == null;
                var sf = (Func<string, bool>)mBuildSec.Invoke(null, new object[] { sec });
                var ef = (Func<string, bool>)mExplicitFilter.Invoke(null, new object[] { sec });
                string raw = (string)mBuild.Invoke(realObs, new object[] { fullFlag, false, true, sf, comp, false, ef, false });
                return sec != null ? (string)mFilterWithNotes.Invoke(null, new object[] { raw, sec, headingNotes }) : raw;
            }

            string outToday = BuildWith(false, "今日可做");
            check(outToday.Contains("## 基本状态") && outToday.Contains("今日可做：") && outToday.Contains("## 今日可做") && !outToday.Contains("没有对应的段落"),
                "真实 Observer.Build + section=今日可做：基本状态保持紧凑且保留 ## 今日可做 段");
            string outBasic = BuildWith(false, "基本状态");
            check(outBasic.Contains("## 基本状态") && !outBasic.Contains("今日可做：") && !outBasic.Contains("## 今日可做"),
                "真实 Observer.Build + section=基本状态：返回完整版基本状态（不走紧凑今日可做）");
            string outFull = BuildWith(true, null);
            check(outFull.Contains("## 基本状态") && !outFull.Contains("今日可做：") && outFull.Contains("## 背包"),
                "真实 Observer.Build + full=true：返回完整版状态");
            string outNotes = BuildWith(false, "notes");
            check(outNotes.Contains("## 长期笔记") && outNotes.Contains("## 阶段目标") && outNotes.Contains("末尾标记_END_OF_NOTES") && outNotes.Contains("今日可做："),
                "真实 Observer.Build + section=notes：完整返回含 ## 标题的长笔记且基本状态保持紧凑");
        }
        finally
        {
            StardewValley.Game1.netWorldState = prevWorldState;
            fPlayer?.SetValue(null, prevPlayer);
            fGame1?.SetValue(null, prevGame1);
        }
    }
}
