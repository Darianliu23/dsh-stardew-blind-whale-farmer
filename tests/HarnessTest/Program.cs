using System;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using StardewValley;
using StardewValley.Tools;

// 通过反射调用模组里的 internal 类型，在不启动游戏的情况下测试：工具 schema、参数解析、DeepSeek 客户端收发。
partial class Program
{
    static int failures = 0;
    static string Shorten(string s) => s.Length <= 60 ? s : s.Substring(0, 60) + "…";

    static void Check(bool cond, string what) { Console.WriteLine((cond ? "PASS " : "FAIL ") + what); if (!cond) failures++; }

    static async Task<int> Main(string[] args)
    {
        var asm = Assembly.Load("BlindWhaleFarmer");
        var tMain = asm.GetType("BlindWhaleFarmer.MainThread");
        var tActions = asm.GetType("BlindWhaleFarmer.GameActions");
        var tTools = asm.GetType("BlindWhaleFarmer.Tools");
        var tConfig = asm.GetType("BlindWhaleFarmer.ModConfig");
        var tClient = asm.GetType("BlindWhaleFarmer.DeepSeekClient");

        var main = Activator.CreateInstance(tMain, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { null }, null);
        var actions = Activator.CreateInstance(tActions, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { null, null }, null);
        Func<string, string> notes = s => "成功：笔记已更新(" + s + ")";
        var tools = Activator.CreateInstance(tTools, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { main, actions, notes }, null);
        var schema = (JsonArray)tTools.GetProperty("Schema").GetValue(tools);

        Check(schema.Count >= 24, $"schema 有 {schema.Count} 个工具");
        foreach (var t in schema)
        {
            var fn = t["function"];
            string name = fn["name"].GetValue<string>();
            bool ok = t["type"].GetValue<string>() == "function" && fn["parameters"]["type"].GetValue<string>() == "object";
            foreach (var r in (JsonArray)fn["parameters"]["required"])
                ok &= fn["parameters"]["properties"][r.GetValue<string>()] != null;
            Check(ok, "schema 合法：" + name);
        }
        Console.WriteLine("schema 字节数：" + schema.ToJsonString().Length);
        TestTidyBackpack(tActions);
        TestInventoryDiff(asm);
        TestScreenHistory(asm);
        TestMineNodeScoring(tActions, schema);
        TestPrepareFishing(tActions, schema);
        TestWalkAnimation(tActions);
        TestGrubTargeting(tActions);
        TestPrepareField(tActions, schema);
        TestPlantingResults(tActions);

        var machineParams = schema.FirstOrDefault(t => t["function"]["name"].GetValue<string>() == "list_machines")?["function"]?["parameters"];
        Check(machineParams?["properties"] is JsonObject machineProps && machineProps.Count == 1
            && machineProps["item"]?["type"]?.GetValue<string>() == "string" && machineParams["required"] is JsonArray { Count: 0 },
            "list_machines 的 schema：只有一个可选的 item(string)");
        var readOnly = (HashSet<string>)tTools.GetField("ReadOnlyTools", BindingFlags.Public | BindingFlags.Static).GetValue(null);
        Check(readOnly.Contains("list_machines"), "list_machines 注册为只读工具");
        TestMuseumInfo(asm, schema, readOnly);
        TestQuestLabels(tActions);
        TestVaultBundles(asm, tActions, schema);
        TestHayAndStorage(tActions, schema, readOnly);
        TestGiftInfoReverse(tActions, schema, readOnly);
        TestSveCompat(asm);
        TestVolcanoTravel(asm);
        TestNpcWhere(asm);
        TestCoopLink(asm);
        TestPoolEntrance(asm);
        TestStardrop(asm);
        TestHudPosition(asm);
        TestKnowledgeAndMail(asm);
        TestDoorExitTrigger(tActions);
        TestDestroyedJojaTravel(asm, tActions);
        TestHeartEventsAndBathHouse(asm);
        TestTeaObeliskCoal(asm, tActions);
        TestDarkTalismanQuestLine(asm, tActions);
        TestSlayerRewardCollected(tActions);
        TestMountRingBuff(asm, tActions);
        TestFishingMazeTidy(asm, tActions);
        TestMapSeat(asm, tActions);
        TestPlacementSelfTrap(tActions);
        TestLocationWeather(asm);
        TestRest(tActions, schema);
        TestMineDwarfPathfinding(asm, tActions);
        TestIndoorPotInspection(asm);
        TestCornerLootMinecartFamilyHotbar(asm, tActions);
        TestUseToolTreasure(tActions);
        TestObeliskTravel(tActions);
        TestAiHostCoop(asm, tActions);
        await TestCoalesceScytheAndRarecrow(asm, tMain, tActions, schema);

        var exec = tTools.GetMethod("Execute");
        string r1 = await (Task<string>)exec.Invoke(tools, new object[] { "update_notes", "{\"notes\":\"种防风草\"}" });
        Check(r1.Contains("种防风草"), "update_notes 直接执行：" + r1);
        string r2 = await (Task<string>)exec.Invoke(tools, new object[] { "no_such_tool", "{}" });
        Check(r2.StartsWith("失败"), "未知工具报错：" + r2);
        string r3 = await (Task<string>)exec.Invoke(tools, new object[] { "move_to", "{bad json" });
        Check(r3.StartsWith("失败"), "非法 JSON 报错：" + r3);

        // move_to 会排队到主线程；手动 Tick 一下。世界未就绪时应当失败而不是崩溃
        var pending = (Task<string>)exec.Invoke(tools, new object[] { "move_to", "{\"x\":\"5\",\"y\":6}" });
        tMain.GetMethod("Tick").Invoke(main, new object[] { false });
        tMain.GetMethod("Tick").Invoke(main, new object[] { false });
        string r4 = await pending;
        Check(r4.StartsWith("失败") || r4.StartsWith("错误"), "世界未就绪时动作安全失败：" + r4);

        // ── 参数别名、必填检查（M1）：参数没问题的会排进动作队列，世界未就绪时报“游戏世界未就绪”；参数有问题的在排队前就被拦下 ──
        async Task<string> Run(string name, string json)
        {
            var t = (Task<string>)exec.Invoke(tools, new object[] { name, json });
            for (int i = 0; i < 3 && !t.IsCompleted; i++)
                tMain.GetMethod("Tick").Invoke(main, new object[] { false });
            return await t;
        }
        bool ArgsAccepted(string r) => !r.Contains("不认识参数") && !r.Contains("缺少必填参数") && !r.Contains("缺少参数");
        string autoInteract = await Run("interact", "{\"item\":\"铜矿石\"}");
        Check(autoInteract.Contains("游戏世界未就绪"), "interact 只传 item 通过参数校验");
        string reverseGiftDefault = await Run("gift_info", "{}");
        Check(reverseGiftDefault.Contains("游戏世界未就绪"), "gift_info 不传 npc 通过参数校验");
        string reverseGiftChests = await Run("gift_info", "{\"chests\":true}");
        Check(reverseGiftChests.Contains("游戏世界未就绪"), "gift_info 只传 chests=true 通过参数校验");
        foreach (var (name, json) in new[]
        {
            ("craft", "{\"item\":\"Chest\"}"),
            ("craft", "{\"name\":\"箱子\",\"count\":2}"),
            ("plant_seeds", "{\"item\":\"防风草种子\"}"),
            ("plant_seeds", "{\"seed_name\":\"防风草种子\"}"),
            ("place_item", "{\"name\":\"Chest\",\"x\":60,\"y\":15}"),
            ("craft", "{\"recipe\":\"Chest\",\"item\":\"Scarecrow\"}"),
            ("till_area", "{\"width\":4,\"height\":3}"),
            ("till_area", "{\"near\":\"60,15\",\"width\":5}"),
            ("till_area", "{\"x1\":60,\"y1\":15,\"Width\":4}"),
        })
        {
            string r = await Run(name, json);
            Check(ArgsAccepted(r), $"别名参数被接受 {name}{json}：{Shorten(r)}");
        }
        string rMissing = await Run("craft", "{}");
        Check(rMissing.StartsWith("失败：craft 缺少必填参数 recipe") && rMissing.Contains("这个工具的参数有"), "不传必填参数时报清楚缺哪个：" + Shorten(rMissing));
        string rNull = await Run("place_item", "{\"name\":\"Chest\",\"x\":60}");
        Check(rNull.StartsWith("失败：place_item 的 x、y 要一起给，你只给了 x"), "place_item 只给 x 时报要成对给：" + Shorten(rNull));
        string rNoItem = await Run("place_item", "{\"x\":60,\"y\":15}");
        Check(rNoItem.StartsWith("失败：place_item 缺少必填参数 item"), "place_item 不给 item 照样报缺必填：" + Shorten(rNoItem));
        string rAutoPlace = await Run("place_item", "{\"item\":\"Chest\"}");
        Check(ArgsAccepted(rAutoPlace) && !rAutoPlace.Contains("要一起给"), "place_item 不给 x,y 时参数被接受（进游戏后自动找位置）：" + Shorten(rAutoPlace));
        TestCoopCartGiftDrop(asm, tActions, schema, Run);
        TestMachinesBooksGiftNaming(asm, tActions, schema, readOnly, Run);
        TestCommunitySuggestions(tActions, actions, schema);
        TestEventRescueAndSprinkler(tActions);
        string rUnknown = await Run("craft", "{\"recipe\":\"Chest\",\"colour\":\"red\"}");
        Check(rUnknown.Contains("不认识参数 colour"), "真不认识的参数照样拒绝：" + Shorten(rUnknown));
        string rOtherTool = await Run("move_to", "{\"x\":1,\"y\":2,\"width\":3}");
        Check(rOtherTool.Contains("不认识参数 width"), "width 只对 till_area 有效：" + Shorten(rOtherTool));

        // till_area 的 width/height/near 在 schema 里，模型才看得到
        var tillProps = schema.FirstOrDefault(t => t["function"]["name"].GetValue<string>() == "till_area")?["function"]["parameters"]["properties"] as JsonObject;
        Check(tillProps != null && tillProps["width"]?["type"]?.GetValue<string>() == "integer" && tillProps["height"]?["type"]?.GetValue<string>() == "integer"
              && tillProps["near"]?["type"]?.GetValue<string>() == "string", "till_area 的 schema 里有 width/height(integer)、near(string)");

        // 类型错误：传了但不是整数，报“要整数，你给的是 …”，不报“缺少参数”
        string rBadX = await Run("move_to", "{\"x\":\"abc\",\"y\":6}");
        Check(rBadX.StartsWith("失败：move_to 的参数 x 要整数，你给的是 abc") && !rBadX.Contains("缺少"), "x:\"abc\" 报类型错误：" + Shorten(rBadX));
        string rBadBool = await Run("use_tool", "{\"tool\":\"axe\",\"x\":true,\"y\":[1]}");
        Check(rBadBool.Contains("x 要整数，你给的是 true") && rBadBool.Contains("y 要整数，你给的是 [1]"), "两个类型错误一起报：" + Shorten(rBadBool));
        string rBadOpt = await Run("till_area", "{\"width\":\"宽一点\"}");
        Check(rBadOpt.Contains("width 要整数，你给的是 宽一点"), "可选参数类型错误也报：" + Shorten(rBadOpt));
        string rStrNum = await Run("move_to", "{\"x\":\"5\",\"y\":6.4}");
        Check(ArgsAccepted(rStrNum) && !rStrNum.Contains("要整数"), "\"5\" 和 6.4 照样当整数用：" + Shorten(rStrNum));

        // 开关参数：认不出的值报“要 true/false”，不静默当 false
        string rMaybe = await Run("travel_to", "{\"location\":\"Town\",\"detour\":\"maybe\"}");
        Check(rMaybe.StartsWith("失败：travel_to 的参数 detour 要 true/false，你给的是 maybe"), "detour:\"maybe\" 报开关类型错误：" + Shorten(rMaybe));
        string rTwo = await Run("travel_to", "{\"location\":\"Town\",\"detour\":2}");
        Check(rTwo.Contains("detour 要 true/false，你给的是 2"), "detour:2 报开关类型错误：" + Shorten(rTwo));
        string rMixed2 = await Run("place_item", "{\"item\":\"Chest\",\"x\":\"左边\",\"y\":1,\"force\":\"也许\"}");
        Check(rMixed2.Contains("x 要整数，你给的是 左边") && rMixed2.Contains("force 要 true/false，你给的是 也许"), "整数和开关类型错误一起报：" + Shorten(rMixed2));
        foreach (var ok in new[] { "true", "false", "\"true\"", "\"no\"", "\"是\"", "\"否\"", "1", "0", "\"on\"" })
        {
            string rb = await Run("travel_to", "{\"location\":\"Town\",\"detour\":" + ok + "}");
            Check(ArgsAccepted(rb) && !rb.Contains("true/false"), $"detour:{ok} 照样认：" + Shorten(rb));
        }
        // travel_to 带坐标（M3）：x、y 成对；location 和坐标至少一样；只给坐标按当前地点算
        string rTravelX = await Run("travel_to", "{\"location\":\"Town\",\"x\":10}");
        Check(rTravelX.StartsWith("失败：travel_to 的 x、y 要一起给，你只给了 x"), "travel_to 只给 x 报要一起给：" + Shorten(rTravelX));
        string rTravelY = await Run("travel_to", "{\"y\":10}");
        Check(rTravelY.StartsWith("失败：travel_to 的 x、y 要一起给，你只给了 y"), "travel_to 只给 y 报要一起给：" + Shorten(rTravelY));
        string rTravelNone = await Run("travel_to", "{}");
        Check(rTravelNone.StartsWith("失败：travel_to 要给 location") && !rTravelNone.Contains("缺少参数"), "travel_to 什么都不给报清楚：" + Shorten(rTravelNone));
        foreach (var json in new[] { "{\"location\":\"Town\",\"x\":10,\"y\":20}", "{\"x\":10,\"y\":20}", "{\"location\":\"Town\"}", "{\"location\":\"Town\",\"x\":\"10\",\"y\":20,\"detour\":true}" })
        {
            string rt = await Run("travel_to", json);
            Check(ArgsAccepted(rt) && !rt.Contains("要一起给") && !rt.Contains("要给 location"), $"travel_to{json} 参数被接受：" + Shorten(rt));
        }
        var travelProps = schema.FirstOrDefault(t => t["function"]["name"].GetValue<string>() == "travel_to")?["function"]["parameters"];
        Check(travelProps?["properties"]?["x"]?["type"]?.GetValue<string>() == "integer" && travelProps?["properties"]?["y"] != null
              && !((JsonArray)travelProps["required"]).Any(r => r.GetValue<string>() == "location"), "travel_to 的 schema 有 x/y，location 不再必填");

        // build 支持 action=move：schema、成对 x/y、建筑坐标解析
        var buildProps = schema.FirstOrDefault(t => t["function"]["name"].GetValue<string>() == "build")?["function"]["parameters"]?["properties"] as JsonObject;
        Check(buildProps != null && buildProps["action"]?["type"]?.GetValue<string>() == "string"
              && buildProps["building"]?["type"]?.GetValue<string>() == "string"
              && buildProps["x"]?["type"]?.GetValue<string>() == "integer" && buildProps["y"]?["type"]?.GetValue<string>() == "integer",
            "build 的 schema 有 action/building/x/y");
        string rBuildOnlyX = await Run("build", "{\"action\":\"move\",\"building\":\"Coop\",\"x\":40}");
        Check(rBuildOnlyX.StartsWith("失败：build 的 x、y 要一起给，你只给了 x"), "build 只给 x 报要一起给：" + Shorten(rBuildOnlyX));
        foreach (var json in new[] { "{\"action\":\"move\"}", "{\"action\":\"move\",\"building\":\"Coop\"}", "{\"action\":\"move\",\"building\":\"50,15\",\"x\":40,\"y\":20}" })
        {
            string rb = await Run("build", json);
            Check(ArgsAccepted(rb) && !rb.Contains("要一起给"), $"build{json} 参数被接受：" + Shorten(rb));
        }
        var mParseCoord = tActions.GetMethod("TryParseBuildingCoord", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(mParseCoord != null, "GameActions.TryParseBuildingCoord 存在");
        if (mParseCoord != null)
        {
            foreach (var (input, wantOk, wx, wy) in new[]
            {
                ("50,15", true, 50, 15),
                ("(50, 15)", true, 50, 15),
                ("50，15", true, 50, 15),
                ("Coop@50,15", true, 50, 15),
                ("鸡舍(50,15)", true, 50, 15),
                ("Coop", false, 0, 0),
                ("鸡舍", false, 0, 0),
                ("", false, 0, 0),
            })
            {
                var pArgs = new object[] { input, null, null };
                bool ok = (bool)mParseCoord.Invoke(null, pArgs);
                var pt = (Microsoft.Xna.Framework.Point)pArgs[1];
                Check(ok == wantOk && (!wantOk || (pt.X == wx && pt.Y == wy)), $"TryParseBuildingCoord(\"{input}\") => {ok} ({pt.X},{pt.Y})");
            }
        }

        // 结果拼接只砍真正的“成功：”“失败：”前缀（M3 修 Substring(3)）
        var strip = tActions.GetMethod("StripResultPrefix", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        string Strip(string s) => (string)strip.Invoke(null, new object[] { s });
        Check(Strip("成功：已放下") == "已放下" && Strip("失败：放不了") == "放不了", "StripResultPrefix 砍掉成功/失败前缀");
        Check(Strip("对话已推进") == "对话已推进" && Strip("错误：崩了") == "错误：崩了" && Strip("") == "" && Strip(null) == "", "StripResultPrefix 不是成功/失败开头的原样返回");

        // say 聊天文字清理：开头的 / 去掉；模型吐坏的工具调用标记从最早出现的位置截断
        var clean = tActions.GetMethod("CleanChatText", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        string Clean(string s) => (string)clean.Invoke(null, new object[] { s });
        Check(Clean("你好呀</text> </｜DSML｜ invoke> </｜DSML｜ calls>") == "你好呀", "CleanChatText 截掉 </text> 和 DSML 标记");
        Check(Clean("/helpme 来啦 <invoke name=\"x\">") == "helpme 来啦" && Clean("好的</invoke>") == "好的" && Clean("a</parameter>b") == "a", "CleanChatText 去掉开头 / 并截掉 invoke/parameter");
        Check(Clean("正常的话") == "正常的话" && Clean("</text>") == "" && Clean(null) == "" && Clean("  <｜x ") == "", "CleanChatText 正常话原样，只有标记返回空");

        // 版本号（M3）：装进游戏要能和上游 v1.1.25 的包区分
        // 从测试程序所在目录往上找仓库根（有 BlindWhaleFarmer/manifest.json 的那一层）
        var repo = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (repo != null && !System.IO.File.Exists(System.IO.Path.Combine(repo.FullName, "BlindWhaleFarmer", "manifest.json")))
            repo = repo.Parent;
        string ReadVersion(string rel, string key) => repo == null ? null
            : JsonNode.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(repo.FullName, rel)).TrimStart('﻿'))?[key]?.GetValue<string>();
        string manifestVersion = ReadVersion(System.IO.Path.Combine("BlindWhaleFarmer", "manifest.json"), "Version");
        Check(manifestVersion != null && manifestVersion.Length > 0, "manifest.json 有版本号：" + manifestVersion);
        Check(ReadVersion(System.IO.Path.Combine("release", "BlindWhaleFarmer", "manifest.json"), "Version") == manifestVersion, "release/BlindWhaleFarmer/manifest.json 和 manifest.json 版本一致");
        Check(ReadVersion("package.json", "version") == manifestVersion, "package.json 和 manifest.json 版本一致（DSH 插件按版本号决定要不要更新模组）");

        // ── M11：地图认知与卡住诊断（离线拼地图，不进游戏） ──
        await TestMapInfo(asm, schema, Run);

        var parseBool = tTools.GetMethod("ParseBool", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check((bool?)parseBool.Invoke(null, new object[] { JsonNode.Parse("\"no\"") }) == false && (bool?)parseBool.Invoke(null, new object[] { JsonNode.Parse("\"maybe\"") }) == null,
            "ParseBool：\"no\" 是 false，\"maybe\" 认不出");

        if (args.Contains("--no-http"))
        {
            await TestMcp(asm, tMain, tTools, tActions, tConfig, notes, noHttp: true);
            TestFruitTreeAndSprinkler(asm, tActions, schema);
            Console.WriteLine(failures == 0 ? "\n非 HTTP 测试全部通过，已跳过 DeepSeek 和 MCP 的 HTTP 集成测试" : $"\n{failures} 项失败");
            return failures;
        }

        // ── DeepSeek 客户端：本地假服务器 ──
        var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:18765/");
        listener.Start();
        string received = null, auth = null;
        var server = Task.Run(async () =>
        {
            // 两次请求：第一次带文字内容，第二次 content 为 null（只调用工具，DeepSeek 常见）
            for (int n = 0; n < 2; n++)
            {
                var ctx = await listener.GetContextAsync();
                auth = ctx.Request.Headers["Authorization"];
                using (var rd = new System.IO.StreamReader(ctx.Request.InputStream, Encoding.UTF8)) received = await rd.ReadToEndAsync();
                string contentJson = n == 0 ? "\"先浇水。\"" : "null";
                string resp = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":" + contentJson + ",\"tool_calls\":[{\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"water_crops\",\"arguments\":\"{}\"}},{\"id\":\"call_2\",\"type\":\"function\",\"function\":{\"name\":\"move_to\",\"arguments\":\"{\\\"x\\\":3,\\\"y\\\":4}\"}}]}}],\"usage\":{\"prompt_tokens\":1234,\"completion_tokens\":56}}";
                var bytes = Encoding.UTF8.GetBytes(resp);
                ctx.Response.ContentType = "application/json";
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.Close();
            }
        });

        var config = Activator.CreateInstance(tConfig);
        tConfig.GetProperty("ApiKey").SetValue(config, "sk-test");
        tConfig.GetProperty("BaseUrl").SetValue(config, "http://127.0.0.1:18765");
        var client = Activator.CreateInstance(tClient, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { config }, null);
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = "sys" }, new JsonObject { ["role"] = "user", ["content"] = "状态" } };
        // 和 Agent 一样，每次都传同一个 Schema 对象
        var chatTask = (Task)tClient.GetMethod("Chat").Invoke(client, new object[] { messages, schema, CancellationToken.None });
        await chatTask;
        var reply = chatTask.GetType().GetProperty("Result").GetValue(chatTask);
        var tReply = reply.GetType();
        string content = (string)tReply.GetField("Content").GetValue(reply);
        var calls = (System.Collections.IList)tReply.GetField("ToolCalls").GetValue(reply);
        Check(auth == "Bearer sk-test", "Authorization 头正确");
        var body = JsonNode.Parse(received);
        Check(body["model"].GetValue<string>() == "deepseek-v4-flash", "请求体 model 正确");
        Check(((JsonArray)body["tools"]).Count == schema.Count, "请求体包含全部工具");
        Check(content == "先浇水。", "解析回复内容");
        Check(calls.Count == 2, "解析出 2 个工具调用");
        var c2 = calls[1];
        Check((string)c2.GetType().GetField("Name").GetValue(c2) == "move_to", "第二个调用名 move_to");
        Check(((int)tReply.GetField("PromptTokens").GetValue(reply)) == 1234, "解析 token 用量");

        string err2 = null;
        object reply2 = null;
        try
        {
            var chat2 = (Task)tClient.GetMethod("Chat").Invoke(client, new object[] { messages, schema, CancellationToken.None });
            await chat2;
            reply2 = chat2.GetType().GetProperty("Result").GetValue(chat2);
        }
        catch (Exception ex)
        {
            err2 = ex.Message;
        }
        Check(err2 == null, "同一个 schema 连续第二次请求不报错" + (err2 != null ? "：" + err2 : ""));
        Check(reply2 != null && (string)tReply.GetField("Content").GetValue(reply2) == "", "content 为 null 时解析成空字符串");
        await server;
        listener.Stop();

        await TestMcp(asm, tMain, tTools, tActions, tConfig, notes);
        TestFruitTreeAndSprinkler(asm, tActions, schema);

        Console.WriteLine(failures == 0 ? "\n全部通过" : $"\n{failures} 项失败");
        return failures;
    }

    static void TestTidyBackpack(Type tActions)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var parse = tActions.GetMethod("TryParsePurposes", flags);
        (bool ok, List<string> purposes, string error) Parse(string spec)
        {
            object[] args = { spec, null, null };
            bool ok = (bool)parse.Invoke(null, args);
            return (ok, (List<string>)args[1], (string)args[2]);
        }

        var mixed = Parse(" Fish，去镇上、下矿 和 种地 fish ");
        Check(mixed.ok && mixed.purposes.SequenceEqual(new[] { "fish", "town", "mine", "farm" }), "整理背包识别逗号、顿号、空格和「和」，重复目的只算一次");
        var fishTown = Parse("fish,town");
        var purposeName = tActions.GetMethod("TripPurposeName", flags);
        Check(fishTown.ok && (string)purposeName.Invoke(null, new object[] { fishTown.purposes }) == "钓鱼+去镇上", "整理背包合并显示出门目的");
        var unspecified = Parse(" ");
        Check(unspecified.ok && unspecified.purposes.Count == 0, "整理背包没写目的时按通用规则");
        var unknown = Parse("fish,看电影,town");
        Check(!unknown.ok && unknown.error.Contains("不认识出门目的“看电影”")
            && new[] { "mine", "fish", "farm", "town" }.All(p => unknown.error.Contains(p)), "整理背包拒绝含未知段的目的并列出可选值");
        Check(!Parse("、,").ok, "整理背包拒绝只有分隔符的目的");

        // 选留哪些东西要建 Hoe、MeleeWeapon 等游戏对象，离线没有物品注册表（ItemId 一设就抛 KeyNotFoundException），只能进游戏测
    }

    // ── MCP 服务器：真实启动 HttpListener，用 HTTP 发 JSON-RPC，和 WorkBuddy 等客户端一样 ──
    static async Task TestMcp(Assembly asm, Type tMain, Type tTools, Type tActions, Type tConfig, Func<string, string> notes, bool noHttp = false)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var tMod = asm.GetType("BlindWhaleFarmer.ModEntry");
        var mod = Activator.CreateInstance(tMod);
        var config = Activator.CreateInstance(tConfig);
        var main = Activator.CreateInstance(tMain, all, null, new object[] { null }, null);
        var actions = Activator.CreateInstance(tActions, all, null, new object[] { null, null }, null);
        var tools = Activator.CreateInstance(tTools, all, null, new object[] { main, actions, notes }, null);
        var agent = Activator.CreateInstance(asm.GetType("BlindWhaleFarmer.Agent"), all, null, new object[] { mod }, null);
        tMod.GetField("Config", all).SetValue(mod, config);
        tMod.GetField("MainThread", all).SetValue(mod, main);
        tMod.GetField("Tools", all).SetValue(mod, tools);
        tMod.GetField("Agent", all).SetValue(mod, agent);

        // ── 本次游玩时长（PlaySession）：玩满 1 个游戏日后拒绝游戏动作，界面类工具照常；读档重置 ──
        var tSession = asm.GetType("BlindWhaleFarmer.PlaySession");
        var limitCfg = Activator.CreateInstance(tConfig);
        tConfig.GetProperty("SessionDays").SetValue(limitCfg, 1);
        var session = Activator.CreateInstance(tSession, all, null, new object[] { limitCfg }, null);
        string Gate(string tool) => (string)tSession.GetMethod("Gate").Invoke(session, new object[] { tool });
        tSession.GetMethod("Touch").Invoke(session, null);
        Check(Gate("move_to") == null, "时长限制：第一天可以正常行动");
        tSession.GetMethod("OnDayStarted").Invoke(session, null);
        Check((Gate("move_to") ?? "").StartsWith("失败：本次游玩已经结束"), "时长限制：玩满 1 天后拒绝游戏动作：" + Shorten(Gate("move_to") ?? "null"));
        Check(Gate("dialogue") == null && Gate("close_menu") == null, "时长限制：结束后仍可处理界面");
        tSession.GetMethod("Reset").Invoke(session, null);
        Check(Gate("move_to") == null, "时长限制：读档后重新计");
        // 分钟用完后只剩 sleep 可用：不能再被“一天还长”拦住（没到点时照旧要 force）
        var minuteCfg = Activator.CreateInstance(tConfig);
        tConfig.GetProperty("SessionMinutes").SetValue(minuteCfg, 60);
        var minuteSession = Activator.CreateInstance(tSession, all, null, new object[] { minuteCfg }, null);
        bool SleepForced(bool? force, object s) => (bool)tTools.GetMethod("SleepForced", all | BindingFlags.Static).Invoke(null, new object[] { force, s });
        void PlayedMinutes(double m) => tSession.GetField("startedUtc", all).SetValue(minuteSession, (DateTime?)DateTime.UtcNow.AddMinutes(-m));
        PlayedMinutes(30);
        Check(!SleepForced(null, minuteSession) && !SleepForced(false, minuteSession) && SleepForced(true, minuteSession), "时长没到：sleep 要自己传 force");
        PlayedMinutes(61);
        Check(tSession.GetMethod("Gate").Invoke(minuteSession, new object[] { "move_to" }) is string && tSession.GetMethod("Gate").Invoke(minuteSession, new object[] { "sleep" }) == null
              && SleepForced(null, minuteSession), "时长到了：只放行 sleep，而且不用传 force");
        Check(!SleepForced(null, null) && SleepForced(true, null), "没有游玩计时：sleep 照 force 参数来");
        foreach (bool pollDuringNight in new[] { false, true })
        {
            tSession.GetMethod("Reset").Invoke(minuteSession, null);
            PlayedMinutes(59.9);
            bool allowedBefore = tSession.GetMethod("Gate").Invoke(minuteSession, new object[] { "sleep" }) == null;
            PlayedMinutes(60.1);
            if (pollDuringNight)
                tSession.GetMethod("Status").Invoke(minuteSession, null);
            tSession.GetMethod("OnDayStarted").Invoke(minuteSession, null);
            Check(allowedBefore && (bool)tSession.GetProperty("Ended").GetValue(minuteSession)
                && tSession.GetMethod("Gate").Invoke(minuteSession, new object[] { "sleep" }) is string,
                $"过夜期间达到分钟上限，醒来后不允许再睡（夜间轮询={pollDuringNight}）");
        }
        tSession.GetMethod("Reset").Invoke(minuteSession, null);
        PlayedMinutes(30);
        tSession.GetMethod("OnDayStarted").Invoke(minuteSession, null);
        Check(tSession.GetMethod("Gate").Invoke(minuteSession, new object[] { "water_crops" }) == null,
            "过夜时尚未达到时长上限，第二天可以正常浇水");
        var defaultCfg = Activator.CreateInstance(tConfig);
        Check((int)tConfig.GetProperty("SessionDays").GetValue(defaultCfg) == 3
              && (int)tConfig.GetProperty("SessionMinutes").GetValue(defaultCfg) == 60,
            "默认游玩上限：3 个游戏日 / 60 分钟");
        var noLimitCfg = Activator.CreateInstance(tConfig);
        tConfig.GetProperty("SessionDays").SetValue(noLimitCfg, 0);
        tConfig.GetProperty("SessionMinutes").SetValue(noLimitCfg, 0);
        var noLimit = Activator.CreateInstance(tSession, all, null, new object[] { noLimitCfg }, null);
        tSession.GetMethod("OnDayStarted").Invoke(noLimit, null);
        Check(tSession.GetMethod("Status").Invoke(noLimit, null) == null, "不设上限时不显示进度");
        tMod.GetField("Session", all).SetValue(mod, Activator.CreateInstance(tSession, all, null, new object[] { config }, null));

        // 加载仓库里真实的攻略文件（从测试输出目录往上找 BlindWhaleFarmer/guide），这样下面的大小检查量的是完整说明
        var repo = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (repo != null && !System.IO.Directory.Exists(System.IO.Path.Combine(repo.FullName, "BlindWhaleFarmer", "guide")))
            repo = repo.Parent;
        string guideLog = (string)asm.GetType("BlindWhaleFarmer.Guide").GetMethod("Load")
            .Invoke(null, new object[] { System.IO.Path.Combine(repo?.FullName ?? "", "BlindWhaleFarmer"), "" });
        Check(guideLog.StartsWith("已加载攻略"), "读取攻略文件：" + guideLog);

        const int port = 18799;
        var tServer = asm.GetType("BlindWhaleFarmer.McpServer");

        // get_state 的 section：中英文都认，写错的名字明说
        var filter = tServer.GetMethod("FilterSections", BindingFlags.Static | BindingFlags.NonPublic);
        string fake = "笔记\n## 基本状态\n时间\n## 当前界面\n无\n## 位置\n农场\n## 背包（序号: 物品）\n0: 锄头\n## 穿戴（背包里有更好的鞋子…）\n鞋\n## 箱子（所有地点）\n箱A\n## 本地出口（…）\n门\n## 任务\n任务A\n";
        string F(string s) => (string)filter.Invoke(null, new object[] { fake, s });
        foreach (var s in new[] { "背包", "inventory", "Inventory", "BAG", "物品栏" })
            Check(F(s).Contains("0: 锄头") && !F(s).Contains("箱A") && !F(s).Contains("鞋"), $"section={s} 只给背包（不带穿戴）");
        Check(F("箱子,quests").Contains("箱A") && F("箱子,quests").Contains("任务A") && !F("箱子,quests").Contains("锄头"), "section 中英文混写：箱子,quests");
        Check(F("背包、任务").Contains("0: 锄头") && F("背包、任务").Contains("任务A"), "section 用顿号分隔");
        Check(F("出口").Contains("门") && F("exits").Contains("门"), "section 出口/exits 都对上“本地出口”");
        string fBad = F("背包,钱包");
        Check(fBad.Contains("0: 锄头") && fBad.Contains("钱包 没有对应的段落"), "section 写错的名字明说：" + Shorten(fBad.Substring(fBad.LastIndexOf('（'))));
        Check(!F("背包").Contains("没有对应的段落"), "section 都对上时不报写错");
        FestivalAndSaveTests.Run(asm, Check);
        StateSlimBatch1Tests.Run(asm, Check);
        StateSlimBatch2Tests.Run(asm, Check);
        StateSlimBatch3Tests.Run(asm, Check);
        if (noHttp)
        {
            var offlineInstructions = (string)tServer.GetProperty("Instructions", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            int bytes = Encoding.UTF8.GetByteCount("### MCP server: stardew\n\n" + offlineInstructions);
            Check(bytes <= 32768, $"MCP instructions {bytes} 字节，在 DSH 默认上限 32768 以内");
            return;
        }
        var server = Activator.CreateInstance(tServer, all, null, new object[] { mod, port }, null);
        tServer.GetMethod("Start").Invoke(server, null);

        // 模拟游戏主线程：不停 Tick（世界未就绪）
        var stop = new CancellationTokenSource();
        var pump = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    tMain.GetMethod("Tick").Invoke(main, new object[] { false });
                }
                catch (Exception ex)
                {
                    Console.WriteLine("主线程模拟出错：" + (ex.InnerException ?? ex));
                }
                await Task.Delay(16);
            }
        });

        using var http = new System.Net.Http.HttpClient();
        string url = $"http://127.0.0.1:{port}/mcp";
        string lastContentType = null, lastRaw = null;
        async Task<(int code, JsonNode body)> Post(string json, string origin = null)
        {
            var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, url)
            {
                Content = new System.Net.Http.StringContent(json, Encoding.UTF8, "application/json")
            };
            req.Headers.Add("Accept", "application/json, text/event-stream");
            if (origin != null)
                req.Headers.Add("Origin", origin);
            var resp = await http.SendAsync(req);
            string text = await resp.Content.ReadAsStringAsync();
            lastContentType = resp.Content.Headers.ContentType?.MediaType;
            lastRaw = text;
            // 工具调用用 SSE 回复：取 data: 行里的 JSON-RPC 消息
            if (lastContentType == "text/event-stream")
                text = string.Join("\n", text.Split('\n').Where(l => l.StartsWith("data:")).Select(l => l.Substring(5).Trim()));
            return ((int)resp.StatusCode, string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text));
        }

        var (c1, init) = await Post("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"test\",\"version\":\"1\"}}}");
        Check(c1 == 200 && init?["result"]?["protocolVersion"]?.GetValue<string>() == "2025-03-26", "MCP initialize 协商协议版本");
        Check(init?["result"]?["capabilities"]?["tools"] != null, "MCP 声明 tools 能力");
        string instructions = init?["result"]?["instructions"]?.GetValue<string>() ?? "";
        Check(instructions.Contains("get_state") && instructions.Contains("行动原则"), "MCP instructions 带操作规则");
        Check(instructions.Contains("游戏常识") && instructions.Contains("第一年春季路线"), "MCP instructions 带攻略");

        var (c2, _) = await Post("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
        Check(c2 == 202, $"MCP 通知返回 202（实际 {c2}）");

        var (c3, list) = await Post("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"tools/list\"}");
        var toolArr = list?["result"]?["tools"] as JsonArray;
        Check(c3 == 200 && toolArr != null && toolArr.Count >= 27, $"MCP tools/list 返回 {toolArr?.Count} 个工具（含 get_state）");
        bool shapeOk = toolArr != null;
        foreach (var t in toolArr ?? new JsonArray())
            shapeOk &= t["name"] != null && t["inputSchema"]?["type"]?.GetValue<string>() == "object";
        Check(shapeOk, "MCP 工具都有 name 和 inputSchema");
        Check(list?["id"]?.GetValue<string>() == "a", "MCP 原样返回字符串 id");
        // DSH 的 mcp-client 默认只接受 32KB 以内的 instructions（含它加的标题），超了整个服务器连不上
        int instrBytes = System.Text.Encoding.UTF8.GetByteCount("### MCP server: stardew\n\n" + (init?["result"]?["instructions"]?.GetValue<string>() ?? ""));
        Check(instrBytes <= 32768, $"MCP instructions {instrBytes} 字节，在 DSH 默认上限 32768 以内");
        // 设置 MCP_DUMP=目录 时导出 initialize / tools/list，方便用客户端自己的校验器离线检查
        var dump = Environment.GetEnvironmentVariable("MCP_DUMP");
        if (!string.IsNullOrEmpty(dump))
        {
            System.IO.File.WriteAllText(System.IO.Path.Combine(dump, "mcp-initialize.json"), init?.ToJsonString() ?? "");
            System.IO.File.WriteAllText(System.IO.Path.Combine(dump, "mcp-tools.json"), list?.ToJsonString() ?? "");
        }

        // 连续两次 tools/list：确认共用 Schema 不会触发“已有父节点”
        var (c3b, _) = await Post("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
        Check(c3b == 200, "MCP 第二次 tools/list 正常");

        Check(toolArr?.Any(t => t["name"]?.GetValue<string>() == "get_guide") == true, "MCP tools/list 含 get_guide");
        var (cg, guide) = await Post("{\"jsonrpc\":\"2.0\",\"id\":21,\"method\":\"tools/call\",\"params\":{\"name\":\"get_guide\",\"arguments\":{}}}");
        string guideText = guide?["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        Check(cg == 200 && guideText.Contains("第一年春季路线") && guide?["result"]?["isError"]?.GetValue<bool>() == false, "MCP get_guide 返回攻略全文且不算出错");
        // 专题攻略按需读，不在连接说明里
        var (ct, topic) = await Post("{\"jsonrpc\":\"2.0\",\"id\":23,\"method\":\"tools/call\",\"params\":{\"name\":\"get_guide\",\"arguments\":{\"topic\":\"钓鱼\"}}}");
        string topicText = topic?["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        Check(ct == 200 && topicText.Contains("传说鱼") && !instructions.Contains("各水域能钓到的鱼"), "MCP get_guide topic=钓鱼 读专题，专题不占连接说明");
        // 长动作超过 5 分钟时 Node 的 fetch 会断开：工具调用必须用 SSE 先发响应头、动作期间发心跳
        Check(lastContentType == "text/event-stream" && lastRaw.StartsWith(": start") && lastRaw.Contains("event: message"),
            "MCP 工具调用用 SSE 回复（先发响应头，结果是 message 事件）");
        var (cj, initAgain) = await Post("{\"jsonrpc\":\"2.0\",\"id\":22,\"method\":\"ping\"}");
        Check(cj == 200 && lastContentType == "application/json", "MCP 非工具调用仍然用普通 JSON 回复");

        // ── /settings：DSH 插件推设置 ──
        var post = new System.Net.Http.StringContent(
            "{\"revision\":\"r1\",\"settings\":{\"sessionDays\":3,\"sessionMinutes\":45,\"freezeTime\":false,\"idleSeconds\":90,\"extraInstructions\":\"专心钓鱼\",\"reservedItems\":\"草莓种子, 远古水果\"}}",
            Encoding.UTF8, "application/json");
        var sp = await http.PostAsync($"http://127.0.0.1:{port}/settings", post);
        var spBody = JsonNode.Parse(await sp.Content.ReadAsStringAsync());
        Check((int)sp.StatusCode == 200 && spBody?["settings"]?["sessionDays"]?.GetValue<int>() == 3
              && spBody?["settings"]?["sessionMinutes"]?.GetValue<int>() == 45
              && spBody?["settings"]?["freezeTime"]?.GetValue<bool>() == false,
            "POST /settings 应用设置：" + Shorten(spBody?["message"]?.GetValue<string>() ?? ""));
        Check((int)tConfig.GetProperty("SessionMinutes").GetValue(config) == 45 && (string)tConfig.GetProperty("ExtraInstructions").GetValue(config) == "专心钓鱼"
              && (string)tConfig.GetProperty("ReservedItems").GetValue(config) == "草莓种子, 远古水果",
            "设置写进了模组配置");
        var sg = JsonNode.Parse(await http.GetStringAsync($"http://127.0.0.1:{port}/settings"));
        Check(sg?["revision"]?.GetValue<string>() == "r1" && !string.IsNullOrEmpty(sg?["instance"]?.GetValue<string>()),
            "GET /settings 返回版本号和游戏实例标识（插件靠它判断要不要重推）");
        var badSettings = await http.PostAsync($"http://127.0.0.1:{port}/settings", new System.Net.Http.StringContent("{}", Encoding.UTF8, "application/json"));
        Check((int)badSettings.StatusCode == 400, "POST /settings 格式不对返回 400");

        // ── /thought：DSH 插件推 AI 想法到左上角 HUD ──
        var hudField = tMod.GetField("Hud", all).GetValue(mod);
        var thoughtField = hudField.GetType().GetField("thought", BindingFlags.Instance | BindingFlags.NonPublic);
        var tp = await http.PostAsync($"http://127.0.0.1:{port}/thought",
            new System.Net.Http.StringContent("{\"text\":\"第一行\\r\\n第二行\\t\\u0000\\u0007去浇水啦\"}", Encoding.UTF8, "application/json"));
        var tpBody = JsonNode.Parse(await tp.Content.ReadAsStringAsync());
        string hudThought = (string)thoughtField.GetValue(hudField);
        Check((int)tp.StatusCode == 200 && tpBody?["ok"]?.GetValue<bool>() == true && hudThought == "第一行 第二行 去浇水啦",
            "POST /thought 过滤控制字符、合成一行并写入 Hud.SetThought：" + hudThought);

        string longText = new string('鱼', 260);
        var tpLong = await http.PostAsync($"http://127.0.0.1:{port}/thought",
            new System.Net.Http.StringContent(new JsonObject { ["text"] = longText }.ToJsonString(), Encoding.UTF8, "application/json"));
        string hudLong = (string)thoughtField.GetValue(hudField);
        Check((int)tpLong.StatusCode == 200 && hudLong.Length == 200 && hudLong.EndsWith("…"),
            $"POST /thought 超长文字截断到 200 字（实际 {hudLong.Length}）");

        var tpBad = await http.PostAsync($"http://127.0.0.1:{port}/thought",
            new System.Net.Http.StringContent("{}", Encoding.UTF8, "application/json"));
        Check((int)tpBad.StatusCode == 400, "POST /thought 缺少 text 返回 400");

        var tgGet = await http.GetAsync($"http://127.0.0.1:{port}/thought");
        Check((int)tgGet.StatusCode == 405, "GET /thought 返回 405");

        var evilThought = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, $"http://127.0.0.1:{port}/thought")
        {
            Content = new System.Net.Http.StringContent("{\"text\":\"hi\"}", Encoding.UTF8, "application/json")
        };
        evilThought.Headers.Add("Origin", "http://evil.example.com");
        var tpEvil = await http.SendAsync(evilThought);
        Check((int)tpEvil.StatusCode == 403, $"POST /thought 拒绝外部网页来源（{(int)tpEvil.StatusCode}）");

        var (c4, st) = await Post("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"get_state\",\"arguments\":{}}}");
        string stText = st?["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        // 测试环境没有 SMAPI 运行时，读 Context 会抛异常；这里要求的是：不卡住、返回正常的 JSON-RPC 结果
        Check(c4 == 200 && (stText.Contains("存档") || stText.StartsWith("错误：TypeInitialization")),
            "MCP get_state 不会卡住，异常变成普通结果：" + Shorten(stText));

        var (c5, mv) = await Post("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"move_to\",\"arguments\":{\"x\":3,\"y\":4}}}");
        Check(c5 == 200 && mv?["result"]?["isError"]?.GetValue<bool>() == true, "MCP 动作失败时 isError=true：" + mv?["result"]?["content"]?[0]?["text"]);

        var (c6, bad) = await Post("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"no_such\",\"arguments\":{}}}");
        Check(bad?["error"]?["code"]?.GetValue<int>() == -32602, "MCP 未知工具返回 -32602");

        var (c7, nf) = await Post("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"foo/bar\"}");
        Check(nf?["error"]?["code"]?.GetValue<int>() == -32601, "MCP 未知方法返回 -32601");

        var (c8, pong) = await Post("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\"}");
        Check(c8 == 200 && pong?["result"] != null, "MCP ping");

        var (c9, _) = await Post("{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"ping\"}", origin: "http://evil.example.com");
        Check(c9 == 403, $"MCP 拒绝外部网页来源（{c9}）");

        var get = await http.GetAsync(url);
        Check((int)get.StatusCode == 405, "MCP GET 返回 405（不开 SSE）");

        bool active = (bool)tServer.GetMethod("IsActive").Invoke(server, new object[] { 120 });
        Check(active, "收到请求后判定 MCP 客户端在玩（用于冻结时间）");

        stop.Cancel();
        await pump;
        ((IDisposable)server).Dispose();
    }

    static void TestDoorExitTrigger(Type tActions)
    {
        var m = tActions.GetMethod("ShouldUsePerformActionForDoor", BindingFlags.NonPublic | BindingFlags.Static);
        Check(m != null, "GameActions.ShouldUsePerformActionForDoor 存在");
        bool Call(string action, bool lockedWizard, bool destroyedJoja, bool lockedGuild = false)
            => (bool)m.Invoke(null, new object[] { action, lockedWizard, destroyedJoja, lockedGuild });

        Check(Call("LockedDoorWarp 5 19 Blacksmith 900 1600", false, false),
            "铁匠铺门直接走 performAction（不被门口停着的马/NPC 抢走 checkAction）");
        Check(Call("LockedDoorWarp 6 29 SeedShop 900 2100", false, false),
            "皮埃尔杂货店门直接走 performAction");
        Check(!Call(null, false, false) && !Call("", false, false),
            "无 Action 属性的门（如齐先生核桃房）回退 checkAction");
        Check(!Call("Warp 8 24 WizardHouse", true, false),
            "未解锁的法师塔门保留走 Forest.checkAction");
        Check(!Call("LockedDoorWarp 13 29 JojaMart 900 2300", false, true),
            "废墟 Joja 门保留走 Town.checkAction");
        Check(!Call("LockedDoorWarp 6 19 AdventureGuild 1400 2600", false, false, true),
            "未取得入会资格的冒险家公会门保留走 Mountain.checkAction（图块 1136）");
        Check(Call("LockedDoorWarp 6 19 AdventureGuild 1400 2600", false, false, false),
            "已取得入会资格的冒险家公会门照旧走 performAction");
    }

    static void TestDestroyedJojaTravel(Assembly asm, Type tActions)
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var tExits = asm.GetType("BlindWhaleFarmer.Exits");
        var tExit = asm.GetType("BlindWhaleFarmer.Exit");
        var tState = tExits.GetNestedType("JojaBuildingState", Any);
        var mState = tExits.GetMethod("GetJojaBuildingState", Any);
        var mAdjust = tExits.GetMethod("AdjustTownJojaExit", Any);
        var mReason = tExits.GetMethod("JojaMartBlockedReason", Any);
        var mExpected = tActions.GetMethod("IsExpectedWarpDestination", Any);

        object sOpen = Enum.Parse(tState, "Open");
        object sBoarded = Enum.Parse(tState, "BoardedUp");
        object sAbandoned = Enum.Parse(tState, "AbandonedOpen");
        object sTheater = Enum.Parse(tState, "MovieTheater");

        Check(mState.Invoke(null, new object[] { false, false, false, false }).Equals(sOpen),
            "社区中心未完成时 JojaBuildingState 为 Open");
        Check(mState.Invoke(null, new object[] { true, false, false, false }).Equals(sBoarded),
            "社区中心完成且未雷雨劈门时 JojaBuildingState 为 BoardedUp");
        Check(mState.Invoke(null, new object[] { true, true, false, false }).Equals(sAbandoned),
            "雷雨劈门后 JojaBuildingState 为 AbandonedOpen");
        Check(mState.Invoke(null, new object[] { true, true, true, false }).Equals(sTheater),
            "社区中心路线建成电影院后 JojaBuildingState 为 MovieTheater");
        Check(mState.Invoke(null, new object[] { false, false, true, true }).Equals(sOpen),
            "Joja 路线电影院建在社区中心原址，Joja 超市仍为 Open");

        object MakeDoor(string target, int open, int close)
        {
            var e = Activator.CreateInstance(tExit);
            tExit.GetField("Kind").SetValue(e, Enum.Parse(asm.GetType("BlindWhaleFarmer.ExitKind"), "Door"));
            tExit.GetField("Tile").SetValue(e, new Microsoft.Xna.Framework.Point(95, 50));
            tExit.GetField("Target").SetValue(e, target);
            tExit.GetField("OpenTime").SetValue(e, open);
            tExit.GetField("CloseTime").SetValue(e, close);
            return e;
        }

        var jojaDoor = MakeDoor("JojaMart", 900, 2300);
        var seedDoor = MakeDoor("SeedShop", 900, 2100);

        var openRes = mAdjust.Invoke(null, new[] { jojaDoor, sOpen, true });
        Check(openRes != null && (string)tExit.GetField("Target").GetValue(openRes) == "JojaMart",
            "Open 状态保留 Town→JojaMart 出口");

        Check(mAdjust.Invoke(null, new[] { jojaDoor, sBoarded, true }) == null,
            "BoardedUp 状态移除失效的 Town→JojaMart 出口");
        Check(mAdjust.Invoke(null, new[] { jojaDoor, sTheater, true }) == null,
            "MovieTheater 状态移除失效的 Town→JojaMart 出口");
        Check(mAdjust.Invoke(null, new[] { seedDoor, sAbandoned, true }) == seedDoor,
            "非 JojaMart 门不受 AdjustTownJojaExit 影响");

        var abRes = mAdjust.Invoke(null, new[] { jojaDoor, sAbandoned, true });
        Check(abRes != null
            && (string)tExit.GetField("Target").GetValue(abRes) == "AbandonedJojaMart"
            && (int)tExit.GetField("OpenTime").GetValue(abRes) == -1
            && (int)tExit.GetField("CloseTime").GetValue(abRes) == -1,
            "AbandonedOpen 状态将 Joja 门改写为无营业时间限制的 AbandonedJojaMart 出口");

        Check(mReason.Invoke(null, new[] { "JojaMart", sOpen }) == null,
            "Open 时去 JojaMart 不拦截");
        Check(((string)mReason.Invoke(null, new[] { "JojaMart", sAbandoned }))?.Contains("AbandonedJojaMart") == true,
            "AbandonedOpen 时去 JojaMart 明确拦截并提示改去 AbandonedJojaMart");
        Check(((string)mReason.Invoke(null, new[] { "JojaMart", sBoarded }))?.Contains("倒闭") == true,
            "BoardedUp 时去 JojaMart 明确拦截");
        Check(((string)mReason.Invoke(null, new[] { "JojaMart", sTheater }))?.Contains("MovieTheater") == true,
            "MovieTheater 时去 JojaMart 明确提示改去 MovieTheater");
        Check(mReason.Invoke(null, new[] { "AbandonedJojaMart", sAbandoned }) == null,
            "AbandonedOpen 时去 AbandonedJojaMart 放行");
        Check(mReason.Invoke(null, new[] { "AbandonedJojaMart", sBoarded }) != null,
            "BoardedUp 时去 AbandonedJojaMart 明确拦截");

        Check(!(bool)mExpected.Invoke(null, new object[] { "JojaMart", "JojaMart", "AbandonedJojaMart", false }),
            "实际落入与出口目标不同的地图时触发防循环保护");
        Check((bool)mExpected.Invoke(null, new object[] { "AbandonedJojaMart", "AbandonedJojaMart", "AbandonedJojaMart", false }),
            "正常落入预期目标地图放行");
        Check((bool)mExpected.Invoke(null, new object[] { "Beach", "Beach", "BeachNightMarket", false }),
            "夜市期间 Beach 落入 BeachNightMarket 视为符合预期");
        Check((bool)mExpected.Invoke(null, new object[] { "Desert", "Desert", "DesertFestival", false }),
            "沙漠节期间 Desert 落入 DesertFestival 视为符合预期");
        Check((bool)mExpected.Invoke(null, new object[] { "Town", "Town", "Temp", true }),
            "节日期间落入 Temp 临时图视为符合预期");
    }

    static void TestHeartEventsAndBathHouse(Assembly asm)
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        // ── 1. 心事件解析与筛选 ──
        var tHeart = asm.GetType("BlindWhaleFarmer.HeartEvents");
        var tSpec = tHeart.GetNestedType("HeartEventSpec", Any);
        var tCtx = tHeart.GetNestedType("PlayerEventContext", Any);
        var mParse = tHeart.GetMethod("ParseEventKey", Any);
        var mFormat = tHeart.GetMethod("FormatNpcHeartEvents", Any);
        var mIsGroup = tHeart.GetMethod("IsGroupTenHeartEvent", Any);

        object Parse(string loc, string key) => mParse.Invoke(null, new object[] { loc, key });

        var evPenny10 = Parse("BathHouse_Pool", "38/f Penny 2500/t 1900 2400/n pennySpa");
        var evPenny8 = Parse("Forest", "181928/f Penny 2000/t 900 1600/w sunny/d Wed");
        var evPenny14 = Parse("FarmHouse", "4325434/f Penny 3500/O Penny/t 600 2600");
        var evNonHeart = Parse("Town", "100162/t 600 1800/w sunny");
        var evGroupBoys = Parse("Saloon", "195099/f Shane 2500/f Sebastian 2500/f Sam 2500/f Harvey 2500/f Alex 2500/f Elliott 2500/e 911526/e 528052/e 9581348/e 43/e 384882/e 233104/i 446/k 195013");

        Check(evPenny10 != null && evPenny8 != null && evPenny14 != null, "成功解析 8/10/14 心事件键");
        Check(evNonHeart == null, "不含 f/Friendship 的非心事件返回 null");
        Check((bool)mIsGroup.Invoke(null, new object[] { "195099" })
            && (bool)mIsGroup.Invoke(null, new object[] { "195012" })
            && !(bool)mIsGroup.Invoke(null, new object[] { "38" }),
            "正确识别群体 10 心事件 ID");

        var listType = typeof(List<>).MakeGenericType(tSpec);
        object MakeSpecs(params object[] items)
        {
            var list = Activator.CreateInstance(listType);
            var add = listType.GetMethod("Add");
            foreach (var it in items) add.Invoke(list, new[] { it });
            return list;
        }
        var specs = MakeSpecs(evPenny10, evPenny8, evPenny14, evGroupBoys);

        object MakeCtx(string npc, int pts, bool dating, string spouse, bool male, int year,
            string[] seen, string[] mail, Dictionary<string, int> all, bool hasFoot)
            => Activator.CreateInstance(tCtx, new object[]
            {
                npc, pts, dating, spouse, male, year,
                new HashSet<string>(seen ?? Array.Empty<string>(), StringComparer.Ordinal),
                new HashSet<string>(mail ?? Array.Empty<string>(), StringComparer.Ordinal),
                all ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                hasFoot
            });

        // 10 心未看过：按心数降序列出 10 心与 8 心，不含未婚时的 14 心配偶事件
        var ctxUnseen = MakeCtx("Penny", 2500, true, null, true, 1,
            Array.Empty<string>(), Array.Empty<string>(),
            new Dictionary<string, int> { ["Penny"] = 2500 }, false);
        string outUnseen = (string)mFormat.Invoke(null, new object[] { specs, ctxUnseen, 5 });
        Check(outUnseen != null
            && outUnseen.Contains("10心：BathHouse_Pool（19:00-24:00，需先收信）")
            && outUnseen.Contains("8心：Forest（9:00-16:00，晴天，非周三）")
            && !outUnseen.Contains("14心"),
            "未看心事件正确列出地点/时间/天气/收信条件且排除未婚 14 心：" + outUnseen);

        // 10 心与 8 心均已看过：明确告知 10 心事件已看过
        var ctxSeen = MakeCtx("Penny", 2500, true, null, true, 1,
            new[] { "38", "181928" }, new[] { "pennySpa" },
            new Dictionary<string, int> { ["Penny"] = 2500 }, false);
        string outSeen = (string)mFormat.Invoke(null, new object[] { specs, ctxSeen, 5 });
        Check(outSeen != null && outSeen.Contains("10 心事件已看过"),
            "个人 10 心事件已看过时给出已看过提示：" + outSeen);

        // 女生群体 10 心：6 人均 10 心且看完 6 个个人 10 心，未带兔子的脚 -> 明确提醒带兔子的脚
        var allGirls = new Dictionary<string, int>
        {
            ["Haley"] = 2500, ["Emily"] = 2500, ["Penny"] = 2500,
            ["Abigail"] = 2500, ["Leah"] = 2500, ["Maru"] = 2500
        };
        var allGirlsPersonal = new[] { "38", "2123343", "10", "901756", "54", "15", "181928" };
        var ctxGroupNoFoot = MakeCtx("Penny", 2500, true, null, true, 2, allGirlsPersonal, new[] { "pennySpa" }, allGirls, false);
        string outGroupNoFoot = (string)mFormat.Invoke(null, new object[] { specs, ctxGroupNoFoot, 5 });
        Check(outGroupNoFoot != null && outGroupNoFoot.Contains("HaleyHouse") && outGroupNoFoot.Contains("兔子的脚") && outGroupNoFoot.Contains("冷战"),
            "群体 10 心满足条件且未带兔子的脚时提醒带兔子的脚：" + outGroupNoFoot);

        var ctxGroupWithFoot = MakeCtx("Penny", 2500, true, null, true, 2, allGirlsPersonal, new[] { "pennySpa" }, allGirls, true);
        string outGroupWithFoot = (string)mFormat.Invoke(null, new object[] { specs, ctxGroupWithFoot, 5 });
        Check(outGroupWithFoot != null && outGroupWithFoot.Contains("背包已有兔子的脚") && outGroupWithFoot.Contains("和平结局"),
            "群体 10 心已带兔子的脚时提示将走和平结局：" + outGroupWithFoot);

        var ctxGroupMarried = MakeCtx("Penny", 2500, true, "Penny", true, 2, allGirlsPersonal, new[] { "pennySpa" }, allGirls, false);
        string outGroupMarried = (string)mFormat.Invoke(null, new object[] { specs, ctxGroupMarried, 5 });
        Check(outGroupMarried == null || !outGroupMarried.Contains("群体 10 心"),
            "已婚后不再提示群体 10 心事件");

        // ── 2. 澡堂/温泉开放条件与更衣室性别限制 ──
        var tExits = asm.GetType("BlindWhaleFarmer.Exits");
        var tExit = asm.GetType("BlindWhaleFarmer.Exit");
        var mBathReason = tExits.GetMethod("BathHouseBlockedReason", Any);
        var mParseDoor = tExits.GetMethod("ParseDoorAction", Any);

        string BathReason(string target, bool rrBlocked, bool isMale)
            => (string)mBathReason.Invoke(null, new object[] { target, rrBlocked, isMale });

        Check(BathReason("BathHouse_Pool", true, true)?.Contains("夏季第 3 天") == true,
            "铁路山体滑坡未开时去 BathHouse_Pool 明确提示第一年夏 3 地震后开放");
        Check(BathReason("BathHouse_Entry", true, false)?.Contains("Railroad") == true,
            "铁路未开时去 BathHouse_Entry 明确拦截");
        Check(BathReason("BathHouse_Pool", false, true) == null && BathReason("BathHouse_Pool", false, false) == null,
            "铁路开放后男女均可去 BathHouse_Pool");
        Check(BathReason("BathHouse_MensLocker", false, false)?.Contains("性别") == true
            && BathReason("BathHouse_WomensLocker", false, true)?.Contains("性别") == true,
            "明确拦截进入异性更衣室");
        Check(BathReason("BathHouse_MensLocker", false, true) == null
            && BathReason("BathHouse_WomensLocker", false, false) == null,
            "同性别更衣室放行");

        Func<string, bool> alwaysExists = _ => true;
        var mensDoor = mParseDoor.Invoke(null, new object[] { "WarpMensLocker 3 5 BathHouse_MensLocker", 5, 4, alwaysExists });
        var womensDoor = mParseDoor.Invoke(null, new object[] { "WarpWomensLocker 3 5 BathHouse_WomensLocker", 12, 4, alwaysExists });
        var entryDoor = mParseDoor.Invoke(null, new object[] { "Warp 5 10 BathHouse_Entry", 10, 56, alwaysExists });
        Check((bool?)tExit.GetField("MaleOnly").GetValue(mensDoor) == true
            && (bool?)tExit.GetField("MaleOnly").GetValue(womensDoor) == false
            && (bool?)tExit.GetField("MaleOnly").GetValue(entryDoor) == null,
            "ParseDoorAction 正确标记 WarpMensLocker / WarpWomensLocker 的性别限制");
    }

    static void TestTeaObeliskCoal(Assembly asm, Type tActions)
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        // ── 1. 茶苗等负数类别配方材料显示 ──
        var mIng = tActions.GetMethod("RecipeIngredientName", Any, null, new[] { typeof(string), typeof(Func<string, string>) }, null);
        Check(mIng != null, "GameActions.RecipeIngredientName 存在");
        string Ing(string id) => (string)mIng.Invoke(null, new object[] { id, null });
        Check(Ing("-777").Contains("野生种子") && !Ing("-777").Contains("错误物品"),
            "茶苗的 -777 材料解析为任意野生种子，不再显示错误物品：" + Ing("-777"));
        Check(Ing("-4") == "任意鱼" && Ing("-5") == "任意蛋" && Ing("-6") == "任意奶",
            "烹饪通用类别 -4/-5/-6 正确显示");

        // ── 2. 方尖碑落点与路线优选 ──
        var tExits = asm.GetType("BlindWhaleFarmer.Exits");
        var tExit = asm.GetType("BlindWhaleFarmer.Exit");
        var tKind = asm.GetType("BlindWhaleFarmer.ExitKind");
        var mObDest = tExits.GetMethod("TryGetObeliskDestination", Any);
        var mPrefer = tExits.GetMethod("ShouldPreferObeliskRoute", Any);

        foreach (var (btype, wantLoc, wx, wy) in new[]
        {
            ("Earth Obelisk", "Mountain", 31, 20),
            ("Water Obelisk", "Beach", 20, 4),
            ("Desert Obelisk", "Desert", 35, 43),
            ("Island Obelisk", "IslandSouth", 11, 11)
        })
        {
            var args = new object[] { btype, null, default(Microsoft.Xna.Framework.Point), null };
            bool ok = (bool)mObDest.Invoke(null, args);
            var pt = (Microsoft.Xna.Framework.Point)args[2];
            Check(ok && (string)args[1] == wantLoc && pt.X == wx && pt.Y == wy,
                $"{btype} 落点与原版 Building.TryPerformObeliskWarp 一致：{wantLoc} ({wx},{wy})");
        }

        var listType = typeof(List<>).MakeGenericType(tExit);
        object MakeRoute(params string[] kinds)
        {
            var list = Activator.CreateInstance(listType);
            var add = listType.GetMethod("Add");
            foreach (var k in kinds)
            {
                var e = Activator.CreateInstance(tExit);
                tExit.GetField("Kind").SetValue(e, Enum.Parse(tKind, k));
                add.Invoke(list, new[] { e });
            }
            return list;
        }
        Check((bool)mPrefer.Invoke(null, new[] { MakeRoute("Obelisk"), MakeRoute("Warp", "Warp") }),
            "方尖碑路线跳数更少（1 vs 2）时优先用方尖碑");
        Check((bool)mPrefer.Invoke(null, new[] { MakeRoute("Obelisk"), MakeRoute("Warp", "Bus") }),
            "普通路线需坐巴士/坐船时优先用方尖碑");
        Check((bool)mPrefer.Invoke(null, new[] { MakeRoute("Obelisk"), null }),
            "普通路线不通时优先用方尖碑");
        Check(!(bool)mPrefer.Invoke(null, new[] { MakeRoute("Obelisk", "Warp"), MakeRoute("Warp", "Warp") }),
            "跳数相同且不涉及巴士/坐船时不绕路用方尖碑");

        // ── 3. 熔炉缺煤提示与批量预检 ──
        var mCoal = tActions.GetMethod("FormatFurnaceCoalHint", Any);
        string Coal(int bag, int need, int cnt, int chest, string where = null)
            => (string)mCoal.Invoke(null, new object[] { bag, need, cnt, chest, where });

        Check(Coal(5, 3, 3, 0) == null, "背包煤炭足够时不拦截");
        string c1 = Coal(0, 1, 1, 12, "Farm(69,15)有12个");
        Check(c1 != null && c1.Contains("12 个煤炭") && c1.Contains("take_items"),
            "单台缺煤且箱子有煤时提示箱子数量和 take_items：" + c1);
        string c2 = Coal(0, 1, 1, 0);
        Check(c2 != null && c2.Contains("克林特") && c2.Contains("矿井") && c2.Contains("烧炭窑"),
            "单台缺煤且箱子无煤时提示获取途径：" + c2);
        string c3 = Coal(1, 3, 3, 5, "Farm(69,15)有5个");
        Check(c3 != null && c3.Contains("3 台熔炉共需 3 个煤炭") && c3.Contains("还差 2 个") && c3.Contains("煤炭x2"),
            "批量烧矿煤不够时提前算清差额并指引取煤：" + c3);

        // ── 4. 群友 #1844131583 四项修复（野树种子、攻略编码乱码回退、TryGetFarm、联机断连检测） ──
        var mSeedKind = tActions.GetMethod("ClassifySeedPlantingKind", Any);
        Check(mSeedKind != null, "存在 GameActions.ClassifySeedPlantingKind");
        if (mSeedKind != null)
        {
            string Kind(bool fert, bool wild, bool sapling) => mSeedKind.Invoke(null, new object[] { fert, wild, sapling })?.ToString();
            Check(Kind(false, true, true) == "WildTreeSeed", "野树种子分类为 WildTreeSeed（不要求空耕地）");
            Check(Kind(false, false, true) == "OtherSapling", "果树苗/茶苗分类为 OtherSapling");
            Check(Kind(true, false, false) == "Fertilizer", "肥料分类为 Fertilizer");
            Check(Kind(false, false, false) == "CropSeed", "普通作物种子分类为 CropSeed");
        }

        var tGuide = asm.GetType("BlindWhaleFarmer.Guide");
        var mGarbled = tGuide?.GetMethod("LooksLikeGarbledGuideFile", Any);
        var mGuideLoad = tGuide?.GetMethod("Load", Any);
        Check(mGarbled != null && mGuideLoad != null, "存在 Guide.LooksLikeGarbledGuideFile 与 Guide.Load");
        if (mGarbled != null && mGuideLoad != null)
        {
            Check((bool)mGarbled.Invoke(null, new object[] { "guide/\uFFFD\uFFFD.md" }), "包含 U+FFFD 判定为乱码攻略路径");
            Check((bool)mGarbled.Invoke(null, new object[] { "guide/鏀荤暐.md" }), "GBK 错解 UTF-8“攻略”判定为乱码攻略路径");
            Check(!(bool)mGarbled.Invoke(null, new object[] { "guide/攻略.md" }), "正常中文路径不误判为乱码");

            string tmpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bwf-guide-fallback-" + Guid.NewGuid().ToString("N"));
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(tmpDir, "guide"));
                System.IO.File.WriteAllText(System.IO.Path.Combine(tmpDir, "guide", "攻略.md"), "# 测试主攻略", new UTF8Encoding(false));
                System.IO.File.WriteAllText(System.IO.Path.Combine(tmpDir, "guide", "钓鱼.md"), "# 测试钓鱼", new UTF8Encoding(false));
                string loadMsg = (string)mGuideLoad.Invoke(null, new object[] { tmpDir, "guide/\uFFFD\uFFFD.md" });
                Check(loadMsg.Contains("乱码") && loadMsg.Contains("已自动回退到默认攻略") && loadMsg.Contains("已加载攻略"),
                    "攻略路径乱码时自动回退加载默认攻略：" + loadMsg);
                string mainText = (string)tGuide.GetProperty("Text", Any)?.GetValue(null);
                Check(mainText == "# 测试主攻略", "回退后主攻略正文正确加载");
            }
            finally
            {
                if (System.IO.Directory.Exists(tmpDir))
                    System.IO.Directory.Delete(tmpDir, recursive: true);
            }
        }

        var mDisc = tActions.GetMethod("IsMultiplayerClientDisconnected", Any);
        Check(mDisc != null, "存在 GameActions.IsMultiplayerClientDisconnected");
        if (mDisc != null)
        {
            bool Disc(bool isClient, bool clientNull, bool timedOut, bool pending)
                => (bool)mDisc.Invoke(null, new object[] { isClient, clientNull, timedOut, pending });
            Check(!Disc(false, true, false, false), "单机/主机不判定为客户端断连");
            Check(!Disc(true, false, false, false), "正常联机客户端不判定为断连");
            Check(Disc(true, true, false, false), "联机客户端 Game1.client 为 null 判定为断连");
            Check(Disc(true, false, true, false), "联机客户端 timedOut 判定为断连");
            Check(Disc(true, false, false, true), "联机客户端 pendingDisconnect!=None 判定为断连");
        }

        var tUtil = asm.GetType("BlindWhaleFarmer.Util");
        Check(tUtil?.GetMethod("TryGetFarm", Any) != null, "存在 Util.TryGetFarm 安全获取农场场景");
        string dir = AppContext.BaseDirectory;
        while (dir != null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir, "BlindWhaleFarmer")))
            dir = System.IO.Directory.GetParent(dir)?.FullName;
        string modSrcDir = dir != null ? System.IO.Path.Combine(dir, "BlindWhaleFarmer") : null;
        Check(modSrcDir != null, "找到模组源码目录以校验 Game1.getFarm() 用法");
        if (modSrcDir != null)
        {
            var badFarmCalls = System.IO.Directory.GetFiles(modSrcDir, "*.cs")
                .SelectMany(f => System.IO.File.ReadAllLines(f).Select((line, idx) => (file: System.IO.Path.GetFileName(f), line: idx + 1, text: line)))
                .Where(x => x.text.Contains("Game1.getFarm()", StringComparison.Ordinal) && !x.text.TrimStart().StartsWith("//"))
                .ToList();
            Check(badFarmCalls.Count == 0, "模组源码不再直接调用会抛 KeyNotFoundException 的 Game1.getFarm()："
                + string.Join(", ", badFarmCalls.Select(x => $"{x.file}:{x.line}")));
        }
    }
}
