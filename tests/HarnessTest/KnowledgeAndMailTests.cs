using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;

partial class Program
{
    static void TestKnowledgeAndMail(Assembly asm)
    {
        var actions = asm.GetType("BlindWhaleFarmer.GameActions");
        var knowledge = asm.GetType("BlindWhaleFarmer.Knowledge");

        // 1. 帽子店别名 & ResolveSpecialShopChoice
        var normShop = actions.GetMethod("NormalizeShopAlias", BindingFlags.Static | BindingFlags.NonPublic);
        Check((string)normShop.Invoke(null, new object[] { "帽子店" }) == "HatMouse", "帽子店中文别名归一为 HatMouse");
        Check((string)normShop.Invoke(null, new object[] { "帽子鼠" }) == "HatMouse", "帽子鼠中文别名归一为 HatMouse");
        Check((string)normShop.Invoke(null, new object[] { "Hat Mouse" }) == "HatMouse", "Hat Mouse 英文别名归一为 HatMouse");
        Check((string)normShop.Invoke(null, new object[] { "Traveler" }) == "Traveler", "非别名店名原样返回");

        var resolveSpecial = actions.GetMethod("ResolveSpecialShopChoice", BindingFlags.Static | BindingFlags.NonPublic);
        (string openSpecial, string failMsg, bool fallThrough) Resolve(string req, (string id, string why)? sp, string[] others)
        {
            var r = resolveSpecial.Invoke(null, new object[] { req, sp, others });
            return ((string, string, bool))r;
        }
        var closedTraveler = ((string)null, "旅行货车只在周五、周日来森林");
        var openTraveler = ("Traveler", (string)null);
        var hatOnly = new[] { "HatMouse" };

        var r1 = Resolve("HatMouse", closedTraveler, hatOnly);
        Check(r1.fallThrough && r1.failMsg == null, "非货车日在森林点名 HatMouse 放行到帽子店，不被货车休市拦截");
        var r2 = Resolve("帽子店", closedTraveler, hatOnly);
        Check(r2.fallThrough && r2.failMsg == null, "非货车日在森林点名“帽子店”也能放行到 HatMouse");
        var r3 = Resolve("Traveler", closedTraveler, hatOnly);
        Check(!r3.fallThrough && r3.failMsg != null && r3.failMsg.Contains("周五、周日"), "非货车日在森林点名 Traveler 仍报休市");
        var r4 = Resolve("", closedTraveler, hatOnly);
        Check(r4.fallThrough && r4.failMsg == null, "非货车日在森林不传 shop_id 放行到帽子店");
        var r5 = Resolve("HatMouse", openTraveler, hatOnly);
        Check(r5.fallThrough && r5.failMsg == null, "货车日在森林点名 HatMouse 放行到帽子店");
        var r6 = Resolve("Traveler", openTraveler, hatOnly);
        Check(r6.openSpecial == "Traveler" && !r6.fallThrough, "货车日在森林点名 Traveler 开旅行货车");
        var r7 = Resolve("", openTraveler, hatOnly);
        Check(!r7.fallThrough && r7.failMsg != null && r7.failMsg.Contains("Traveler") && r7.failMsg.Contains("HatMouse"), "货车日在森林不传 shop_id 提示在 Traveler 与 HatMouse 中二选一");

        // 2. 虾虎鱼 FishWhereWhen（IgnoreFishDataRequirements + BobberPosition）
        var spawnType = knowledge.GetNestedType("FishSpawnSummary", BindingFlags.NonPublic);
        var listType = typeof(List<>).MakeGenericType(spawnType);
        var formatFish = knowledge.GetMethod("FormatFishWhereWhen", BindingFlags.Static | BindingFlags.NonPublic);

        var gobyList = Activator.CreateInstance(listType);
        var gobySpawn = Activator.CreateInstance(spawnType, new object[]
        {
            "Forest", "森林(Forest)", true, null, (Rectangle?)new Rectangle(51, 100, 15, 255), false
        });
        listType.GetMethod("Add").Invoke(gobyList, new[] { gobySpawn });
        string gobyText = (string)formatFish.Invoke(null, new object[]
        {
            "Goby/55/dart/3/12/800 1800/spring summer fall/both/684 .35/1/.25/.2/0/false",
            gobyList
        });
        Check(gobyText.Contains("四季") && gobyText.Contains("全天") && !gobyText.Contains("08:00"), "虾虎鱼 IgnoreFishDataRequirements 时按全年全天显示");
        Check(gobyText.Contains("南边瀑布底水潭") && gobyText.Contains("x=51..65, y≥100"), "虾虎鱼显示瀑布底水潭和浮漂落点坐标");
        Check(gobyText.Contains("不能用训练用鱼竿"), "虾虎鱼提示不能用训练用鱼竿");

        var normalList = Activator.CreateInstance(listType);
        var normalSpawn = Activator.CreateInstance(spawnType, new object[]
        {
            "Town", "小镇(Town)", false, null, (Rectangle?)null, true
        });
        listType.GetMethod("Add").Invoke(normalList, new[] { normalSpawn });
        string catfishText = (string)formatFish.Invoke(null, new object[]
        {
            "Catfish/75/mixed/12/72/600 2400/spring fall/rainy/689 .4/4/.4/.1/0/true",
            normalList
        });
        Check(catfishText.Contains("春秋") && catfishText.Contains("雨天") && catfishText.Contains("06:00-00:00(次日)") && !catfishText.Contains("不能用训练用鱼竿"),
            "普通鱼仍按 Data/Fish 的季节、天气与时间显示");

        // 3. 读信时效解析与格式化
        var tryParseDate = actions.GetMethod("TryParseMailDate", BindingFlags.Static | BindingFlags.NonPublic);
        bool ParseMail(string id, out int? y, out int s, out int d)
        {
            object[] p = { id, null, 0, 0 };
            bool ok = (bool)tryParseDate.Invoke(null, p);
            y = (int?)p[1];
            s = (int)p[2];
            d = (int)p[3];
            return ok;
        }
        Check(ParseMail("spring_12", out var y1, out var s1, out var d1) && y1 == null && s1 == 0 && d1 == 12, "解析年度日期信 spring_12");
        Check(ParseMail("spring_2_1", out var y2, out var s2, out var d2) && y2 == 1 && s2 == 0 && d2 == 2, "解析带年份日期信 spring_2_1");
        Check(ParseMail("DesertFestival", out var y3, out var s3, out var d3) && y3 == null && s3 == 0 && d3 == 14, "解析沙漠节预告信 DesertFestival=春14");
        Check(!ParseMail("willyBackroomInvitation", out _, out _, out _), "非日期信 ID 不误判为日期信");

        var ageTag = actions.GetMethod("FormatMailAgeTag", BindingFlags.Static | BindingFlags.NonPublic);
        string Tag(string id, int cy, int cs, int cd, int? ago) =>
            (string)ageTag.Invoke(null, new object[] { id, cy, cs, cd, ago });

        Check(Tag("spring_12", 1, 0, 16, null) == "[旧信：春12日寄出，已过4天]", "春16读春12的复活节信标明旧信且已过4天");
        Check(Tag("spring_12", 1, 0, 12, null) == "[今日来信]", "当天读春12的信标明今日来信");
        Check(Tag("spring_2_1", 2, 0, 2, null) == "[旧信：第1年春2日寄出，已过112天]", "第2年读第1年春2信按整年计算天数");
        Check(Tag("DesertFestival", 1, 0, 16, null) == "[旧信：春14日寄出，已过2天]", "春16读沙漠节预告信标明春14寄出已过2天");
        Check(Tag("winter_24", 2, 0, 2, null) == "[旧信：冬24日寄出，已过6天]", "跨年读冬24信正确按112天回绕算6天");
        Check(Tag("customMail", 1, 0, 16, 0) == "[今日来信]", "非日期信由运行时记录今天到达标明今日来信");
        Check(Tag("customMail", 1, 0, 16, 3) == "[旧信：已过3天]", "非日期信由运行时记录3天前到达标明旧信");
        Check(Tag("customMail", 1, 0, 16, null) == "[收件日期未知，可能是旧信]", "读档时已在邮箱里的非日期信标明收件日期未知");

        var formatSummary = actions.GetMethod("FormatReadMailSummary", BindingFlags.Static | BindingFlags.NonPublic);
        string summary = (string)formatSummary.Invoke(null, new object[]
        {
            1, 0, 16, new[] { "[旧信：春12日寄出，已过4天] 明天复活节" }, Array.Empty<string>(), 0
        });
        Check(summary.Contains("今天是第 1 年春 16 日") && summary.Contains("旧信：春12日寄出，已过4天") && summary.Contains("get_state 的日历为准"),
            "read_mail 返回包含当前日期、旧信标记与日历提醒");

        // 4. 火山金核桃 ID 识别
        var isWalnut = actions.GetMethod("IsGoldenWalnutId", BindingFlags.Static | BindingFlags.NonPublic);
        Check((bool)isWalnut.Invoke(null, new object[] { "(O)73", null }), "识别 QualifiedItemId (O)73 为金核桃");
        Check((bool)isWalnut.Invoke(null, new object[] { null, "(O)73" }), "识别 itemId (O)73 为金核桃");
        Check((bool)isWalnut.Invoke(null, new object[] { null, "73" }), "识别 itemId 73 为金核桃");
        Check(!(bool)isWalnut.Invoke(null, new object[] { "(O)852", "(O)852" }), "龙牙 (O)852 不误判为金核桃");
    }
}
