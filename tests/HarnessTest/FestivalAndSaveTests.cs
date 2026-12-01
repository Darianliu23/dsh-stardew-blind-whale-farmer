using System;
using System.Collections.Generic;
using System.Reflection;

static class FestivalAndSaveTests
{
    public static void Run(Assembly modAsm, Action<bool, string> check)
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var tActions = modAsm.GetType("BlindWhaleFarmer.GameActions");
        var tServer = modAsm.GetType("BlindWhaleFarmer.McpServer");
        var tSaveEntry = tServer.GetNestedType("SaveEntry", Any);

        // ── 1. 节日商店纯函数 ──
        var mResolve = tActions.GetMethod("ResolveFestivalShopId", Any);
        string Resolve(string festId, string arg) => (string)mResolve.Invoke(null, new object[] { festId, arg });
        check(Resolve("festival_spring13", "shop") == "Festival_EggFestival_Pierre", "复活节 Shop shop 解析为 Festival_EggFestival_Pierre");
        check(Resolve("festival_spring24", "shop") == "Festival_FlowerDance_Pierre", "花舞节 Shop shop 解析为 Festival_FlowerDance_Pierre");
        check(Resolve("festival_summer11", "shop") == "Festival_Luau_Pierre", "夏威夷宴会 Shop shop 解析为 Festival_Luau_Pierre");
        check(Resolve("festival_summer28", "shop") == "Festival_DanceOfTheMoonlightJellies_Pierre", "月光水母 Shop shop 解析为 Festival_DanceOfTheMoonlightJellies_Pierre");
        check(Resolve("festival_fall27", "shop") == "Festival_SpiritsEve_Pierre", "万灵节 Shop shop 解析为 Festival_SpiritsEve_Pierre");
        check(Resolve("festival_winter8", "shop") == "Festival_FestivalOfIce_TravelingMerchant", "冰雪节 Shop shop 解析为 Festival_FestivalOfIce_TravelingMerchant");
        check(Resolve("festival_winter25", "shop") == "Festival_FeastOfTheWinterStar_Pierre", "冬日星盛宴 Shop shop 解析为 Festival_FeastOfTheWinterStar_Pierre");
        check(Resolve("festival_spring13", "CustomModShop") == "CustomModShop", "模组节日自定义 shop_id 原样保留");
        check(Resolve("festival_unknown", "shop") == null && Resolve("festival_spring13", "") == null, "未知节日或空动作参数返回 null");

        var mHint = tActions.GetMethod("FestivalShopHintForDay", Any);
        string Hint(string season, int day) => (string)mHint.Invoke(null, new object[] { season, day });
        check(Hint("spring", 13)?.Contains("草莓种子") == true, "春 13 复活节商店提示包含草莓种子");
        check(Hint("fall", 16)?.Contains("星星币") == true, "秋 16 展览会商店提示包含星星币");
        check(Hint("winter", 8)?.Contains("旅行货车") == true, "冬 8 冰雪节商店提示包含旅行货车");
        check(Hint("spring", 1) == null && Hint("winter", 15) == null, "非入场节日当天不返回节日摊位提示");

        var mUnit = tActions.GetMethod("ShopCurrencyUnit", Any);
        var mCurName = tActions.GetMethod("ShopCurrencyName", Any);
        check((string)mUnit.Invoke(null, new object[] { 0 }) == "g"
            && (string)mUnit.Invoke(null, new object[] { 1 }) == " 星星币"
            && (string)mUnit.Invoke(null, new object[] { 2 }) == " 齐币"
            && (string)mUnit.Invoke(null, new object[] { 4 }) == " 齐钻",
            "ShopCurrencyUnit 正确映射 金币/星星币/齐币/齐钻");
        check((string)mCurName.Invoke(null, new object[] { 1 }) == "星星币"
            && (string)mCurName.Invoke(null, new object[] { 4 }) == "齐钻",
            "ShopCurrencyName 正确映射货币名称");

        // ── 2. AI 存档识别与选择 ──
        object MakeEntry(string slot, DateTime played) => Activator.CreateInstance(tSaveEntry, new object[] { slot, played });
        var listType = typeof(List<>).MakeGenericType(tSaveEntry);
        object MakeList(params (string slot, DateTime played)[] items)
        {
            var list = Activator.CreateInstance(listType);
            var add = listType.GetMethod("Add");
            foreach (var (slot, played) in items)
                add.Invoke(list, new[] { MakeEntry(slot, played) });
            return list;
        }

        var t0 = new DateTime(2026, 11, 30, 12, 0, 0);
        var saves = MakeList(
            ("玩家存档_111", t0),
            ("大肥鱼_222", t0.AddHours(-2)),
            ("旧AI档_333", t0.AddDays(-1)));

        var mSelect = tServer.GetMethod("SelectSaveSlot", Any);
        (string slot, string reason, bool isAi, string err) Select(object saveList, string want, string lastAi, string[] aiSaves)
        {
            object res = mSelect.Invoke(null, new object[] { saveList, want, lastAi, aiSaves });
            var rt = res.GetType();
            object pickBox = rt.GetField("Item1").GetValue(res);
            string slot = pickBox != null ? (string)tSaveEntry.GetProperty("Slot").GetValue(pickBox) : null;
            string reason = (string)rt.GetField("Item2").GetValue(res);
            bool isAi = (bool)rt.GetField("Item3").GetValue(res);
            string err = (string)rt.GetField("Item4").GetValue(res);
            return (slot, reason, isAi, err);
        }

        var r1 = Select(saves, null, "大肥鱼_222", new[] { "大肥鱼_222", "旧AI档_333" });
        check(r1.slot == "大肥鱼_222" && r1.isAi && r1.reason.Contains("AI 最近游玩") && r1.err == null,
            "不传 save 时优先选 AI 最近游玩的存档，即使玩家存档更新");

        var r2 = Select(saves, null, "已删除_999", new[] { "旧AI档_333" });
        check(r2.slot == "旧AI档_333" && r2.isAi && r2.reason.Contains("AI 的存档") && r2.err == null,
            "lastAiSave 不存在时回退到其他 AI 玩过的存档");

        var r3 = Select(saves, null, null, Array.Empty<string>());
        check(r3.slot == "玩家存档_111" && !r3.isAi && r3.reason.Contains("尚无 AI 存档记录") && r3.err == null,
            "尚无 AI 存档记录时回退到最近玩的存档并写明原因");

        var r4 = Select(saves, "玩家存档", "大肥鱼_222", new[] { "大肥鱼_222" });
        check(r4.slot == "玩家存档_111" && !r4.isAi && r4.reason == "指定存档" && r4.err == null,
            "明确传 save 时严格按名字匹配，不被 AI 存档覆盖");

        var r5 = Select(saves, "不存在", "大肥鱼_222", new[] { "大肥鱼_222" });
        check(r5.slot == null && r5.err.Contains("没有名字里带“不存在”的存档") && r5.err.Contains("大肥鱼_222【AI 的存档·最近游玩】"),
            "明确传不存在的 save 时列出所有存档并标出 AI 存档");

        var mFormat = tServer.GetMethod("FormatSaveList", Any);
        string formatted = (string)mFormat.Invoke(null, new object[] { saves, "大肥鱼_222", new[] { "大肥鱼_222", "旧AI档_333" }, "大肥鱼_222" });
        check(formatted.Contains("大肥鱼_222【当前，AI 的存档·最近游玩】")
            && formatted.Contains("旧AI档_333【AI 的存档】")
            && formatted.Contains("玩家存档_111（"),
            "FormatSaveList 正确标注当前存档、AI 最近游玩与 AI 存档：" + formatted);
    }
}
