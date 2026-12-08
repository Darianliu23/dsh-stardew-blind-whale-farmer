using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;

partial class Program
{
    static void TestMuseumInfo(Assembly asm, JsonArray schema, HashSet<string> readOnly)
    {
        var parameters = schema.FirstOrDefault(t => t["function"]["name"].GetValue<string>() == "museum_info")?["function"]["parameters"];
        var props = parameters?["properties"];
        Check(parameters?["required"] is JsonArray { Count: 0 }
            && props?["section"]?["type"]?.GetValue<string>() == "string"
            && props["section"]["default"]?.GetValue<string>() == "missing"
            && props["section"]["enum"] is JsonArray sections
            && sections.Select(v => v.GetValue<string>()).SequenceEqual(new[] { "missing", "donated", "all" })
            && props["kind"]?["type"]?.GetValue<string>() == "string"
            && props["kind"]["enum"] is JsonArray kinds
            && kinds.Select(v => v.GetValue<string>()).SequenceEqual(new[] { "minerals", "artifacts" })
            && readOnly.Contains("museum_info"), "museum_info 的 schema 参数、默认值和只读注册");

        // 只传名字和已捐标记，离线不建物品。
        var knowledge = asm.GetType("BlindWhaleFarmer.Knowledge");
        var pieceType = knowledge.GetNestedType("MuseumPiece", BindingFlags.NonPublic);
        var pieces = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(pieceType));
        void Add(string name, bool mineral, bool donated) =>
            pieces.Add(Activator.CreateInstance(pieceType, name, mineral, donated));
        Add("石英", true, true);
        Add("紫水晶", true, false);
        Add("翡翠", true, false);
        Add("矮人卷轴", false, false);
        var format = knowledge.GetMethod("MuseumCollectionText", BindingFlags.Static | BindingFlags.NonPublic);
        string Show(string section, string kind = null) =>
            (string)format.Invoke(null, new object[] { pieces, section, kind });

        string missing = Show("missing");
        Check(missing.Contains("博物馆已捐 1/4 件") && missing.Contains("矿物：已捐 1 件，还缺 2 件")
            && missing.Contains("紫水晶、翡翠") && missing.Contains("矮人卷轴") && !missing.Contains("石英"),
            "博物馆缺件名单按类别计数，同类名称放在一行");
        string donated = Show("donated", "minerals");
        Check(donated.Contains("博物馆已捐 1/4 件") && donated.Contains("已捐：石英")
            && !donated.Contains("文物") && !donated.Contains("紫水晶"), "只看已捐矿物时仍显示博物馆总进度");
        string all = Show("all", "artifacts");
        Check(all.Contains("还缺：矮人卷轴") && all.Contains("已捐：无") && !all.Contains("矿物"),
            "文物的全部名单包含缺件和空的已捐名单");

        for (int i = 0; i < 15; i++)
            Add($"矿物{i:D2}", true, false);
        var lines = Show("missing", "minerals").Split('\n').Where(line => line.StartsWith("  还缺：")).ToArray();
        Check(lines.Length == 2 && lines.Sum(line => line.Count(c => c == '、') + 1) == 17,
            "博物馆缺件较多时分行列全");
    }

    static void TestQuestLabels(Type actions)
    {
        var format = actions.GetMethod("QuestLabels", BindingFlags.Static | BindingFlags.NonPublic);
        string Show(bool timed, int days, bool? repeatable, int overdueDays = 0) =>
            (string)format.Invoke(null, new object[] { timed, days, repeatable, overdueDays });

        Check(Show(true, 2, true) == "【限时 剩2天】【可重复】", "限时和可重复标签可以同时显示");
        Check(Show(false, 0, false) == "【一次性】", "没有运行中期限时只显示一次性标签");
        Check(Show(true, 1, false) == "【限时 剩1天】【一次性】", "限时的一次性任务显示两个标签");
        Check(Show(true, -1, null) == "【限时 剩0天】【未知】", "期限不会显示负天数，重复性可标未知");
        Check(Show(false, 0, false, 13) == "【一次性】", "无期限任务 13 天不加已拖标签");
        Check(Show(false, 0, false, 14) == "【已拖 14 天】【一次性】", "无期限任务满 14 天加已拖标签");
        Check(Show(true, 1, true, 20) == "【限时 剩1天】【可重复】", "有限期任务不受已拖标签影响");

        // 首次出现日记录、去重与消失清理
        var sync = actions.GetMethod("SyncQuestSeen", BindingFlags.Static | BindingFlags.NonPublic);
        var modData = new Dictionary<string, string>
        {
            ["OtherMod/KeepMe"] = "yes",
            ["Darian.BlindWhaleFarmer/quest-seen/1/old"] = "5"
        };
        sync.Invoke(null, new object[] { modData, new[] { "101", "102", "", null }, 20 });
        Check(modData.Count == 3
            && modData["BlindWhaleFarmer/QuestSeen/101"] == "20"
            && modData["BlindWhaleFarmer/QuestSeen/102"] == "20"
            && modData["OtherMod/KeepMe"] == "yes",
            "新任务记当天，清掉旧前缀键，保留无关 modData");

        // 过一天：同 id 不覆盖，新 id 记当天，消失的 id 删键
        sync.Invoke(null, new object[] { modData, new[] { "101", "103" }, 25 });
        Check(modData["BlindWhaleFarmer/QuestSeen/101"] == "20"
            && !modData.ContainsKey("BlindWhaleFarmer/QuestSeen/102")
            && modData["BlindWhaleFarmer/QuestSeen/103"] == "25"
            && modData["OtherMod/KeepMe"] == "yes",
            "同一 id 不重复记，消失的任务删键，新任务记当天");

        // 阈值：13 天不提醒，14 天提醒；已完成/有期限/无记录不提醒
        var overdueMethod = actions.GetMethod("QuestOverdueElapsed", BindingFlags.Static | BindingFlags.NonPublic,
            null, new[] { typeof(bool), typeof(bool), typeof(int), typeof(int) }, null);
        int Overdue(bool completed, bool timed, int today, int firstSeen) =>
            (int)overdueMethod.Invoke(null, new object[] { completed, timed, today, firstSeen });
        Check(Overdue(false, false, 33, 20) == 0, "无期限任务拖 13 天不提醒");
        Check(Overdue(false, false, 34, 20) == 14, "无期限任务拖 14 天开始提醒");
        Check(Overdue(false, false, 50, 20) == 30, "无期限任务拖 30 天返回准确天数");
        Check(Overdue(true, false, 50, 20) == 0, "已完成任务不提醒已拖");
        Check(Overdue(false, true, 50, 20) == 0, "有期限任务不提醒已拖");
        Check(Overdue(false, false, 50, -1) == 0, "无首次记录不提醒已拖");

        // 旧键迁移：仍在 questLog 的旧键保留原日子并搬到新键，新旧都有取更早（更小）的日子，已消失的旧键照删
        var migrateData = new Dictionary<string, string>
        {
            ["Darian.BlindWhaleFarmer/quest-seen/3/201"] = "100",
            ["Darian.BlindWhaleFarmer/quest-seen/3/202"] = "90",
            ["BlindWhaleFarmer/QuestSeen/202"] = "110",
            ["Darian.BlindWhaleFarmer/quest-seen/3/203"] = "120",
            ["BlindWhaleFarmer/QuestSeen/203"] = "95",
            ["Darian.BlindWhaleFarmer/quest-seen/1/gone"] = "50",
        };
        sync.Invoke(null, new object[] { migrateData, new[] { "201", "202", "203" }, 130 });
        Check(migrateData["BlindWhaleFarmer/QuestSeen/201"] == "100"
            && !migrateData.ContainsKey("Darian.BlindWhaleFarmer/quest-seen/3/201")
            && Overdue(false, false, 130, int.Parse(migrateData["BlindWhaleFarmer/QuestSeen/201"])) == 30
            && Show(false, 0, false, Overdue(false, false, 130, int.Parse(migrateData["BlindWhaleFarmer/QuestSeen/201"]))) == "【已拖 30 天】【一次性】",
            "旧键 100 天迁移到新键后今天 130 显示已拖 30 天并删旧键");
        Check(migrateData["BlindWhaleFarmer/QuestSeen/202"] == "90"
            && migrateData["BlindWhaleFarmer/QuestSeen/203"] == "95"
            && !migrateData.ContainsKey("Darian.BlindWhaleFarmer/quest-seen/3/202")
            && !migrateData.ContainsKey("Darian.BlindWhaleFarmer/quest-seen/3/203")
            && !migrateData.ContainsKey("Darian.BlindWhaleFarmer/quest-seen/1/gone")
            && !migrateData.ContainsKey("BlindWhaleFarmer/QuestSeen/gone"),
            "新旧键共存时取更小值，已不在 questLog 的旧键直接删掉");

        // 排序优先级：即将到期(0) < 拖了很久(1) < 普通任务(2)
        var observer = actions.Assembly.GetType("BlindWhaleFarmer.Observer");
        var bucketMethod = observer.GetMethod("QuestSortBucket", BindingFlags.Static | BindingFlags.NonPublic);
        int Bucket(bool urgentTimed, int overdueDays) =>
            (int)bucketMethod.Invoke(null, new object[] { urgentTimed, overdueDays });
        var items = new[]
        {
            (name: "普通", urgent: false, overdue: Overdue(false, false, 20, 20)),
            (name: "拖14天", urgent: false, overdue: Overdue(false, false, 34, 20)),
            (name: "即将到期", urgent: true, overdue: 0),
            (name: "拖30天", urgent: false, overdue: Overdue(false, false, 50, 20)),
            (name: "拖13天", urgent: false, overdue: Overdue(false, false, 33, 20)),
        };
        var ordered = items.OrderBy(x => Bucket(x.urgent, x.overdue)).ThenByDescending(x => x.overdue).Select(x => x.name).ToArray();
        Check(ordered.SequenceEqual(new[] { "即将到期", "拖30天", "拖14天", "普通", "拖13天" }),
            "任务排序：即将到期最前，其次拖了很久（按天数降序），再普通任务");
    }

    static void TestVaultBundles(Assembly asm, Type actions, JsonArray schema)
    {
        var parameters = schema.FirstOrDefault(t => t["function"]["name"].GetValue<string>() == "donate_bundles")?["function"]["parameters"];
        var props = parameters?["properties"];
        Check(parameters?["required"] is JsonArray { Count: 0 }
            && props?["pay_vault"]?["type"]?.GetValue<string>() == "boolean"
            && props?["budget"]?["type"]?.GetValue<string>() == "integer"
            && props?["confirm"]?["type"]?.GetValue<string>() == "boolean",
            "donate_bundles 的 schema 包含 pay_vault / budget / confirm 可选参数");

        var knowledge = asm.GetType("BlindWhaleFarmer.Knowledge");
        var ingType = typeof(StardewValley.Menus.BundleIngredientDescription);
        var goldIng = new StardewValley.Menus.BundleIngredientDescription("-1", 2500, 2500, false);
        var itemIng = new StardewValley.Menus.BundleIngredientDescription("24", 1, 0, false);

        var vaultCost = knowledge.GetMethod("VaultCost", BindingFlags.Static | BindingFlags.Public,
            null, new[] { typeof(int), typeof(IReadOnlyList<StardewValley.Menus.BundleIngredientDescription>) }, null);
        Check((int)vaultCost.Invoke(null, new object[] { 4, new[] { goldIng } }) == 2500, "金库（area=4）的 -1 材料识别为 2500g");
        Check((int)vaultCost.Invoke(null, new object[] { 0, new[] { goldIng } }) == 0, "非金库区域不按交钱收集包算");
        Check((int)vaultCost.Invoke(null, new object[] { 4, new[] { itemIng } }) == 0, "非金币材料不按交钱收集包算");

        var ingName = knowledge.GetMethod("IngredientName", BindingFlags.Static | BindingFlags.Public);
        Check((string)ingName.Invoke(null, new object[] { goldIng }) == "2500g", "金库收集包材料名显示为 2500g");

        var plan = actions.GetMethod("PlanVaultPayments", BindingFlags.Static | BindingFlags.NonPublic);
        var candidates = new (int Index, string Name, int Cost)[]
        {
            (26, "25,000", 25000),
            (24, "5,000", 5000),
            (23, "2,500", 2500),
            (25, "10,000", 10000),
        };
        List<(int Index, string Name, int Cost)> Run(int money, int? budget) =>
            (List<(int Index, string Name, int Cost)>)plan.Invoke(null, new object[] { candidates, money, budget });

        var p1 = Run(8000, null);
        Check(p1.Select(x => x.Cost).SequenceEqual(new[] { 2500, 5000 }), "金库交钱按从便宜到贵挑选（8000g 选 2500+5000）");
        var p2 = Run(50000, 6000);
        Check(p2.Select(x => x.Cost).SequenceEqual(new[] { 2500 }), "金库交钱受 budget 上限限制（6000g 只选 2500）");
        var p3 = Run(1000, null);
        Check(p3.Count == 0, "钱不够最便宜的金库收集包时一个都不选");
        var p4 = Run(42500, null);
        Check(p4.Select(x => x.Cost).SequenceEqual(new[] { 2500, 5000, 10000, 25000 }), "42500g 一次按顺序选齐全部 4 个金库收集包");
    }
}
