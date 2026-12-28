using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Xna.Framework;

partial class Program
{
    static void TestFruitTreeAndSprinkler(Assembly asm, Type actions, JsonArray schema)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        object Call(Type t, string name, params object[] args) => t.GetMethod(name, flags).Invoke(null, args);

        // ── 1. 果树显示名与收获摘要 ──
        var observer = asm.GetType("BlindWhaleFarmer.Observer");
        Check((string)Call(observer, "FormatFruitTreeLabel", "苹果", 3) == "苹果树（3 个果子）", "果树有果子时显示数量");
        Check((string)Call(observer, "FormatFruitTreeLabel", "苹果", 0) == "苹果树", "果树没果子时不加括号");
        Check((string)Call(observer, "FormatFruitTreeLabel", "", 2) == "果树（2 个果子）", "未知果树名有果子时仍显示数量");
        Check((string)Call(observer, "FormatFruitTreeLabel", "", 0) == "果树", "未知果树名没果子时显示“果树”");

        var mixedHarvest = (string)Call(actions, "FormatHarvestSummary", 10, 0, 2,
            new Dictionary<string, int> { ["苹果"] = 3, ["石榴"] = 2 });
        Check(mixedHarvest.Contains("作物 10 株") && mixedHarvest.Contains("果树 2 棵（苹果 3 个、石榴 2 个）"),
            "收获摘要分开报作物与果树明细：" + mixedHarvest);

        var treeOnlyHarvest = (string)Call(actions, "FormatHarvestSummary", 0, 0, 1,
            new Dictionary<string, int> { ["樱桃"] = 3 });
        Check(treeOnlyHarvest == "收获了：果树 1 棵（樱桃 3 个）", "只收果树时的摘要：" + treeOnlyHarvest);

        var allHarvest = (string)Call(actions, "FormatHarvestSummary", 5, 2, 1,
            new Dictionary<string, int> { ["橙子"] = 1 });
        Check(allHarvest.Contains("作物 5 株") && allHarvest.Contains("季节种子野菜 2 个") && allHarvest.Contains("果树 1 棵（橙子 1 个）"),
            "作物+野菜+果树全部列出：" + allHarvest);

        Check((string)Call(actions, "FormatHarvestSummary", 0, 0, 0, new Dictionary<string, int>()) == "收获了 0 株",
            "都没收到时的摘要");

        var harvestDesc = schema.First(t => t["function"]["name"].GetValue<string>() == "harvest_crops")["function"]["description"].GetValue<string>();
        Check(harvestDesc.Contains("果树") && harvestDesc.Contains("3 个"), "harvest_crops 工具说明提到果树和最多挂 3 个：" + harvestDesc);

        // ── 2. 洒水器范围内杂草/杂物工具映射与保护规则 ──
        string ToolFor(char ch) => (string)Call(actions, "SprinklerClutterTool", ch);
        Check(ToolFor('w') == "scythe" && ToolFor('"') == "scythe", "洒水器范围内杂草和草用镰刀");
        Check(ToolFor('o') == "pickaxe", "洒水器范围内小石头用镐");
        Check(ToolFor('/') == "axe", "洒水器范围内小树枝用斧");
        foreach (char keep in new[] { 'S', 'T', 't', 'F', 'c', 'v', '!', 'X', '&', '_', '?', 'b', '\0' })
            Check(ToolFor(keep) == null, $"洒水器范围内不动 '{keep}'");

        // ── 3. 草在 clear_area all=true 与洒水器范围内的处理 ──
        bool CutGrass(bool wholeMap, bool inSprinkler) => (bool)Call(actions, "ShouldCutGrassInClearArea", wholeMap, inSprinkler);
        Check(!CutGrass(true, false), "clear_area all=true 范围外不割草（留干草）");
        Check(CutGrass(true, true), "clear_area all=true 洒水器覆盖范围内可割草");
        Check(CutGrass(false, false) && CutGrass(false, true), "指定范围清理时割草");

        // ── 4. 缺少工具提示 ──
        Check(Call(actions, "FormatMissingClutterTools", new Dictionary<string, int>()) == null, "不缺工具时不提示");
        var missing = (string)Call(actions, "FormatMissingClutterTools",
            new Dictionary<string, int> { ["scythe"] = 2, ["pickaxe"] = 1 });
        Check(missing != null && missing.Contains("跳过 3 格") && missing.Contains("镰刀（2 格）") && missing.Contains("镐子（1 格）"),
            "缺工具时列出缺什么工具和格数：" + missing);

        // ── 5. clear_area 镰刀/树苗/果树保护纯函数与说明 ──
        var planTile = actions.GetMethod("PlanClearAreaTile", flags);
        (string tool, int hits, string miss) Plan(char ch, bool includeTrees = false, bool wholeMap = false, bool inSpr = false,
            bool hasScythe = true, bool hasAxe = true, bool hasPick = true, bool hasHoe = true)
            => ((string, int, string))planTile.Invoke(null, new object[] { ch, includeTrees, wholeMap, inSpr, hasScythe, hasAxe, hasPick, hasHoe });

        Check(Plan('t', includeTrees: false).tool == null, "clear_area 默认不砍野树树苗");
        Check(Plan('T', includeTrees: false).tool == null, "clear_area 默认不砍野树大树");
        Check(Plan('t', includeTrees: true) == ("axe", 8, null), "clear_area include_trees=true 才用斧头砍野树树苗");
        Check(Plan('T', includeTrees: true) == ("axe", 25, null), "clear_area include_trees=true 才用斧头砍野树大树");
        Check(Plan('F', includeTrees: false).tool == null && Plan('F', includeTrees: true).tool == null,
            "clear_area 任何情况下都不动果树/果树苗");
        Check(Plan('w', hasScythe: true, hasAxe: false) is ("scythe", >= 4, null), "clear_area 杂草用镰刀且留足多刀次数");
        Check(Plan('w', hasScythe: false, hasAxe: true) is ("axe", >= 4, null), "clear_area 没镰刀时杂草退回斧头");
        Check(Plan('w', hasScythe: false, hasAxe: false) == (null, 0, "scythe"), "clear_area 缺镰刀和斧头时记录缺镰刀");
        Check(Plan('"', wholeMap: false, hasScythe: true, hasAxe: false) is ("scythe", >= 4, null), "clear_area 指定区域割草留足普通镰刀 4+ 刀次数");
        Check(Plan('"', wholeMap: true, inSpr: false, hasScythe: true).tool == null, "clear_area all=true 范围外不割草");
        Check(Plan('"', wholeMap: true, inSpr: true, hasScythe: true) is ("scythe", >= 4, null), "clear_area all=true 洒水器范围内可割草");
        Check(Plan('S', includeTrees: false) == ("axe", 10, null), "clear_area 默认仍可清树桩");

        Check((int)Call(actions, "ScytheRank", "66") > (int)Call(actions, "ScytheRank", "53")
            && (int)Call(actions, "ScytheRank", "53") > (int)Call(actions, "ScytheRank", "47")
            && (int)Call(actions, "ScytheRank", "(W)47") == 1,
            "镰刀优先级：铱(66) > 金(53) > 普通(47)");

        string keepBoth = (string)Call(actions, "FormatClearAreaPreservedNote", 3, 1, false);
        Check(keepBoth != null && keepBoth.Contains("3 棵野树/树苗") && keepBoth.Contains("include_trees=true") && keepBoth.Contains("1 棵果树"),
            "保留提示同时说明野树/树苗和果树：" + keepBoth);
        string keepFruitOnly = (string)Call(actions, "FormatClearAreaPreservedNote", 3, 1, true);
        Check(keepFruitOnly != null && !keepFruitOnly.Contains("野树") && keepFruitOnly.Contains("1 棵果树"),
            "include_trees=true 时仅提示保留果树：" + keepFruitOnly);
        Check(Call(actions, "FormatClearAreaPreservedNote", 0, 0, false) == null, "无树时不出保留提示");

        var clearDesc = schema.First(t => t["function"]["name"].GetValue<string>() == "clear_area")["function"]["description"].GetValue<string>();
        Check(clearDesc.Contains("默认不砍树和树苗") && clearDesc.Contains("果树任何情况都不砍"),
            "clear_area 工具说明更新：" + clearDesc);
        var tillDesc = schema.First(t => t["function"]["name"].GetValue<string>() == "till_area")["function"]["description"].GetValue<string>();
        Check(!tillDesc.Contains("树桩、小树苗") && tillDesc.Contains("不动树、树苗和果树"),
            "till_area 工具说明不再说清树苗：" + tillDesc);

        // ── 6. 砍树后继续清理树桩（避免倒树变树桩即停下留下一排树桩） ──
        bool IsDestroyed(bool destroy, float health) => (bool)Call(observer, "IsTreeDestroyed", destroy, health);
        Check(IsDestroyed(true, 10f), "destroy=true 视为树已清除");
        Check(IsDestroyed(false, -100f) && IsDestroyed(false, -99f), "树干尚在倒下但树桩已砍掉（health<=-99）视为已清除");
        Check(!IsDestroyed(false, 5f) && !IsDestroyed(false, 10f) && !IsDestroyed(false, 0f), "存活的大树/树桩不视为已清除");

        bool ContClear(char jobCh, char curCh, string beforeName, string curName)
            => (bool)Call(actions, "ShouldContinueClearAreaHits", jobCh, curCh, beforeName, curName);
        Check(ContClear('T', 'T', "橡树", "橡树"), "clear_area 砍大树未倒继续挥斧");
        Check(ContClear('T', 'S', "橡树", "树桩"), "clear_area 砍倒大树变成树桩后继续砍树桩");
        Check(!ContClear('T', '\0', "橡树", null), "clear_area 大树与树桩都清掉后停止");
        Check(ContClear('S', 'S', "树桩", "树桩"), "clear_area 砍原有树桩未清完继续");
        Check(!ContClear('S', '\0', "树桩", null), "clear_area 原有树桩清完后停止");
        Check(!ContClear('o', '\0', "石头", null) && ContClear('o', 'o', "石头", "石头"), "clear_area 普通石头逻辑不变");
        Check(!ContClear('t', '\0', "橡树小树苗", null), "clear_area 小树苗清完即停");

        bool ContUse(bool isAxe, char beforeCh, string beforeName, char curCh, string curName)
            => (bool)Call(actions, "ShouldContinueUseToolHits", isAxe, beforeCh, beforeName, curCh, curName);
        Check(ContUse(true, 'T', "橡树", 'T', "橡树"), "use_tool 斧头砍大树未倒继续");
        Check(ContUse(true, 'T', "橡树", 'S', "树桩"), "use_tool 斧头砍倒大树变树桩后在 times 内继续砍树桩");
        Check(!ContUse(true, 'T', "橡树", '\0', null), "use_tool 斧头把树和树桩都砍完后立即停止");
        Check(!ContUse(true, 'X', "树液采集器", 'T', "橡树"), "use_tool 斧头敲掉采集器后立即停止，不顺手砍树");
        Check(!ContUse(false, 'T', "橡树", 'S', "树桩"), "use_tool 非斧头不延续砍树桩");
        Check(ContUse(true, '\0', null, '\0', null), "use_tool 空地不由此拦截");
        Check(!ContUse(true, 'S', "树桩", '\0', null) && ContUse(true, 'S', "树桩", 'S', "树桩"), "use_tool 单独砍树桩逻辑正常");

        var useTimesDesc = schema.First(t => t["function"]["name"].GetValue<string>() == "use_tool")["function"]["parameters"]["properties"]["times"]["description"].GetValue<string>();
        Check(useTimesDesc.Contains("树桩") && useTimesDesc.Contains("15"), "use_tool times 说明包含砍树连树桩约15次：" + useTimesDesc);
    }
}
