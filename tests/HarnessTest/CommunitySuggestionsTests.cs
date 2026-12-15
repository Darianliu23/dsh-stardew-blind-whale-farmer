using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.Xna.Framework;
using StardewValley;
using SObject = StardewValley.Object;

partial class Program
{
    private sealed class OfflineNamedObject : SObject
    {
        protected override string loadDisplayName() => Name;
        public override bool IsTapper() => false;
    }

    static void TestCommunitySuggestions(Type actions, object gameActions, JsonArray schema)
    {
        JsonNode Properties(string name) =>
            schema.Single(t => t["function"]["name"].GetValue<string>() == name)["function"]["parameters"]["properties"];
        object Call(string name, params object[] args) => actions.GetMethod(name, Any).Invoke(null, args);
        string ActionMessage(string name, Type[] signature, params object[] args)
        {
            var steps = (IEnumerable<object>)actions.GetMethod(name, signature).Invoke(gameActions, args);
            var result = steps.Single();
            return (string)result.GetType().GetProperty("Message").GetValue(result);
        }

        // Mushroom boxes, logs, tapped mushroom trees, and spawned forage enter the same collection route.
        bool Mushroom(string id, bool spawned, bool treeTapper) => (bool)Call("IsMushroomSource", id, spawned, treeTapper);
        Check(Mushroom("(BC)128", false, false) && Mushroom("(BC)MushroomLog", false, false)
            && Mushroom("(BC)105", false, true) && Mushroom("(O)420", true, false)
            && Mushroom("(O)851", true, false), "蘑菇路线识别四种来源，含熔岩菇");
        Check(!Mushroom("(BC)105", false, false) && !Mushroom("(O)420", false, false)
            && !Mushroom("(O)430", true, false) && !Mushroom("(BC)12", false, false),
            "蘑菇路线跳过普通采集器、未生成的地物、松露及其他机器");
        string[] Maps(string from, string target) => (string[])Call("MushroomCollectionLocations", from, target);
        Check(Maps("Forest", null).SequenceEqual(new[] { "Forest", "Farm", "FarmCave" })
            && Maps("Farm", null).SequenceEqual(new[] { "Farm", "FarmCave" })
            && Maps("Farm", " FarmCave ").SequenceEqual(new[] { "FarmCave" }), "蘑菇路线包含起始地图及农场山洞，地图筛选和去重有效");
        var mushroom = new OfflineNamedObject { ItemId = "422", Name = "Purple Mushroom", Stack = 1 };
        var box = new OfflineNamedObject { ItemId = "128", Name = "Mushroom Box" };
        box.bigCraftable.Value = true;
        box.heldObject.Value = mushroom;
        box.readyForHarvest.Value = true;
        var cave = MakeLocation("MushroomFilterTest", false, 4, 4);
        Item Ready(string filter) => (Item)Call("ReadyMushroom", cave, new Point(1, 1), box, filter);
        Check(Properties("collect_machines")["mushrooms"]["type"].GetValue<string>() == "boolean"
            && Properties("collect_machines")["item"]["type"].GetValue<string>() == "string"
            && ReferenceEquals(Ready("Purple Mushroom"), mushroom) && Ready("Common Mushroom") == null,
            "collect_machines 蘑菇模式按已成熟产物筛选");
        // 满包后的产物留存需要原版拾取及玩家背包流程，交给游戏内实测。

        var mSupports = actions.GetMethod("SupportsItemInputMachine", Any);
        var validRule = new StardewValley.GameData.Machines.MachineData
        {
            OutputRules = new List<StardewValley.GameData.Machines.MachineOutputRule>
            {
                new()
                {
                    Triggers = new List<StardewValley.GameData.Machines.MachineOutputTriggerRule>
                    {
                        new() { Trigger = StardewValley.GameData.Machines.MachineOutputTrigger.ItemPlacedInMachine }
                    },
                    OutputItem = new List<StardewValley.GameData.Machines.MachineItemOutput> { new() { ItemId = "(O)306" } }
                }
            }
        };
        var passiveRule = new StardewValley.GameData.Machines.MachineData
        {
            OutputRules = new List<StardewValley.GameData.Machines.MachineOutputRule>
            {
                new()
                {
                    Triggers = new List<StardewValley.GameData.Machines.MachineOutputTriggerRule>
                    {
                        new() { Trigger = StardewValley.GameData.Machines.MachineOutputTrigger.DayUpdate }
                    },
                    OutputItem = new List<StardewValley.GameData.Machines.MachineItemOutput> { new() { ItemId = "(O)382" } }
                }
            }
        };
        Check((bool)mSupports.Invoke(null, new object[] { validRule })
            && !(bool)mSupports.Invoke(null, new object[] { passiveRule })
            && !(bool)mSupports.Invoke(null, new object[] { null }),
            "批量投料按 MachineData.ItemPlacedInMachine 判定，支持蛋黄酱机/奶酪机/小桶等所有投料加工机");
        string Shortage(int available, int required, string material) => (string)Call("BatchMaterialShortage", available, required, material);
        Check(Shortage(4, 5, "铜矿石") == "铜矿石剩 4，每台要 5" && Shortage(0, 1, "煤炭") == "煤炭剩 0，每台要 1"
            && Shortage(5, 5, "铜矿石") == null && Shortage(1, 1, "作物") == null,
            "批量投料的缺料回报区分 5 矿、1 煤和 1 份作物");
        var interact = new[] { typeof(int?), typeof(int?), typeof(string), typeof(string), typeof(int), typeof(bool), typeof(string) };
        Check(Properties("interact")["all"]["type"].GetValue<string>() == "boolean"
            && Properties("interact")["machine"]["type"].GetValue<string>() == "string"
            && ActionMessage("Interact", interact, 4, 6, null, "Copper Ore", 1, true, null).Contains("不要同时传坐标")
            && ActionMessage("Interact", interact, null, null, null, "Copper Ore", 1, false, "Furnace").Contains("需要 all=true"),
            "interact 确实进入批量投料参数检查");
        TestBatchMachineReserves(actions);

        string Reminder(bool timed, int remaining, int today, int accepted, int seen) =>
            (string)Call("QuestReminderLabel", timed, remaining, today, accepted, seen);
        Check(Reminder(true, 1, 30, 20, -1) == "仅剩 1 天" && Reminder(true, 0, 30, 29, -1) == "今天到期"
            && Reminder(true, 2, 30, 29, -1) == null, "任务提醒优先显示到期日");
        Check(Reminder(false, -1, 30, 22, -1) == null && Reminder(false, -1, 30, -1, 10) == null,
            "无期限任务不走限时到期提醒（改由 14 天已拖标签提醒）");
        const string oil = "766 50 709 20 336 1/Home/19/true/s Farming 8/";
        Check((bool)Call("RecipeProduces", oil, "(BC)19", false) && !(bool)Call("RecipeProduces", oil, "(O)19", false)
            && (bool)Call("RecipeProduces", "388 1/Home/(BC)A 1 93 2/false/default/", "(O)93", false),
            "任务找配方时匹配机器 ID 和多个产物，不混淆普通物品");
        Check((string)Call("RecipeUnlock", "Oil Maker", oil, false) == "耕种 8 级解锁", "任务从油机配方读出耕种 8 级");

        var trough = new[] { new Point(7, 3) };
        var door = new[] { new Point(10, 10) };
        bool Protected(Point tile) => (bool)Call("IsProtectedHeaterTile", tile, trough, door);
        Check(Protected(trough[0]) && Protected(new Point(7, 4))
            && Protected(door[0]) && Protected(new Point(9, 9)) && !Protected(new Point(2, 5)),
            "取暖器放置保护食槽、喂食通道和入口周围");
        var place = new[] { typeof(string), typeof(int?), typeof(int?), typeof(bool), typeof(string), typeof(string) };
        Check(Properties("place_item")["building"]["type"].GetValue<string>() == "string"
            && ActionMessage("PlaceItem", place, "Heater", null, null, false, "1,2", "Barn_1").Contains("放取暖器"),
            "place_item 指定畜棚时进入取暖器分支并拒绝 near");
        // 实际落地需要游戏内畜棚、走位及放置流程。
    }

    static void TestBatchMachineReserves(Type actions)
    {
        var check = actions.GetMethod("BatchMaterialProblem", Any);
        Item Stack(string id, string name, int count, int quality = 0) =>
            new OfflineNamedObject { ItemId = id, Name = name, Stack = count, Quality = quality };
        var copper = Stack("378", "Copper Ore", 6);
        var copperNeeds = new (Func<Item, bool>, int, string)[] { (i => i.ItemId == "378", 5, "任务要交") };
        var protection = actions.GetMethod("WholeStackReserveProblem", Any);
        var keepNames = new[] { "Coal" };
        Func<Item, string> wholeStack = item => (string)protection.Invoke(null, new object[] { item, keepNames });

        string Problem(Item[] stacks, Item input, int main, int fuel, (Func<Item, bool>, int, string)[] needs, string name) =>
            (string)check.Invoke(null, new object[] { stacks, name, input, main, fuel, needs, wholeStack });
        string Copper(params Item[] stacks) => Problem(stacks, copper, 5, 0, copperNeeds, "铜矿石");

        Check(Copper(copper)?.Contains("投料后只剩 1 个") == true && copper.Stack == 6,
            "批量投料有 6 铜矿、任务留 5 时，拒绝投进需要 5 铜矿的熔炉");
        copper.Stack = 10;
        int loaded = 0;
        while (Copper(copper) == null && loaded < 2)
        {
            copper.Stack -= 5; // 模拟原版一次真正扣掉 5 矿；生产代码在投下一台前重新检查。
            loaded++;
        }
        Check(loaded == 1 && copper.Stack == 5 && Copper(copper)?.Contains("为任务/收集包保留 5 个") == true,
            "批量投料有 10 铜矿、任务留 5 时，只允许装一台并留 5 铜矿");
        var second = Stack("378", "Copper Ore", 5);
        Check(Copper(copper, second) == null,
            "主料允许从一叠投 5 铜矿，另一叠补足保留量");

        var fuel = Stack("382", "Fuel", 5);
        var backup = Stack("382", "Fuel", 1);
        var fuelNeeds = new (Func<Item, bool>, int, string)[] { (i => i.ItemId == "382", 5, "收集包要交") };
        string Fuel(params Item[] stacks) => Problem(stacks, null, 0, 1, fuelNeeds, "煤炭");
        Check(Fuel(fuel)?.Contains("投料后只剩 4 个") == true && Fuel(fuel, backup) == null,
            "辅料也按所有叠的扣后总数保留，边界余量相等时允许");
        fuel.Name = "Coal";
        ((SObject)backup).questItem.Value = true;
        Check(Fuel(fuel, backup)?.Contains("须整叠保留") == true
            && Fuel(backup, fuel)?.Contains("任务物品") == true,
            "原版会碰到玩家点名或任务物品的辅料堆时拒绝投料");
        ((SObject)copper).questItem.Value = true;
        Check(Copper(copper, second)?.Contains("任务物品") == true,
            "任务物品作为主料时整叠保留");

        var gold = Stack("24", "Parsnip", 5, 2);
        var regular = Stack("24", "Parsnip", 5);
        var bundle = new (Func<Item, bool>, int, string)[] { (i => i.Quality >= 2, 5, "优质作物收集包要交") };
        Check(Problem(new[] { gold, regular }, gold, 1, 0, bundle, "防风草")?.Contains("4 个符合条件") == true
            && Problem(new[] { gold, regular }, regular, 1, 0, bundle, "防风草") == null,
            "收集包要求品质时，只把符合条件的堆计入剩余量");

        // ── 后半批建议（12-06）：1. 作物分组摘要 & 逐格详情 ──
        var tObs = actions.Assembly.GetType("BlindWhaleFarmer.Observer");
        var tCropInfo = tObs.GetNestedType("CropTileInfo", Any);
        var fmtCrops = tObs.GetMethod("FormatCropGroups", Any);
        object MakeCrop(int x, int y, string name, int days, bool ready, bool needWater, bool watered) =>
            Activator.CreateInstance(tCropInfo, new Microsoft.Xna.Framework.Point(x, y), name, days, ready, needWater, watered);
        var cropListType = typeof(List<>).MakeGenericType(tCropInfo);
        var cropList = Activator.CreateInstance(cropListType);
        var addCrop = cropListType.GetMethod("Add");
        addCrop.Invoke(cropList, new[] { MakeCrop(60, 20, "防风草", 0, true, false, true) });
        addCrop.Invoke(cropList, new[] { MakeCrop(61, 20, "防风草", 3, false, true, false) });
        addCrop.Invoke(cropList, new[] { MakeCrop(62, 21, "防风草", 3, false, false, true) });
        addCrop.Invoke(cropList, new[] { MakeCrop(65, 22, "蓝莓", 5, false, false, true) });

        var compactLines = (List<string>)fmtCrops.Invoke(null, new object[] { cropList, new Microsoft.Xna.Framework.Point(60, 20), true, 60 });
        string compactJoined = string.Join("\n", compactLines);
        Check(compactJoined.Contains("防风草 3 格") && compactJoined.Contains("1 格可收") && compactJoined.Contains("3 天后熟")
              && compactJoined.Contains("1 格没浇") && compactJoined.Contains("(60,20)~(62,21)")
              && compactJoined.Contains("蓝莓 1 格") && compactJoined.Contains("坐标 (65,22)")
              && compactJoined.Contains("section=作物") && !compactJoined.Contains("逐格详情："),
            "作物紧凑摘要：按作物分组、含可收/成熟天数/未浇水/坐标范围，不展开逐格详情");

        var fullLines = (List<string>)fmtCrops.Invoke(null, new object[] { cropList, new Microsoft.Xna.Framework.Point(60, 20), false, 60 });
        string fullJoined = string.Join("\n", fullLines);
        Check(fullJoined.Contains("逐格详情：") && fullJoined.Contains("(60,20)防风草[可收获]") && fullJoined.Contains("(61,20)防风草[3天后熟/未浇水]")
              && fullJoined.Contains("(65,22)蓝莓[5天后熟/已浇水]"),
            "作物完整版：包含逐格详情（坐标、作物名、成熟与浇水状态）");

        // ── 后半批建议（12-06）：3. 金色动物饼干选动物逻辑 ──
        var tCand = actions.GetNestedType("AnimalCrackerCandidate", Any);
        var selectAnimal = actions.GetMethod("SelectAnimalForCracker", Any);
        object MakeAnimal(string display, string raw, string type, bool eaten, bool canEat, bool sameLoc, int dist) =>
            Activator.CreateInstance(tCand, display, raw, type, eaten, canEat, sameLoc, dist);
        var candListType = typeof(List<>).MakeGenericType(tCand);
        var cands = Activator.CreateInstance(candListType);
        var addCand = candListType.GetMethod("Add");
        addCand.Invoke(cands, new[] { MakeAnimal("小红", "小红", "White Chicken", true, true, true, 2) });
        addCand.Invoke(cands, new[] { MakeAnimal("小白", "小白", "White Chicken", false, true, true, 5) });
        addCand.Invoke(cands, new[] { MakeAnimal("大花", "大花", "Pig", false, false, true, 1) });
        addCand.Invoke(cands, new[] { MakeAnimal("哞哞", "哞哞", "White Cow", false, true, false, 9999) });

        int PickAnimal(string q, out string err)
        {
            var args = new object[] { cands, q, null };
            int idx = (int)selectAnimal.Invoke(null, args);
            err = (string)args[2];
            return idx;
        }
        Check(PickAnimal("小白", out _) == 1, "金色饼干按动物名字精确匹配");
        Check(PickAnimal("哞", out _) == 3, "金色饼干按动物名字部分匹配（跨地图也能找到）");
        Check(PickAnimal(null, out _) == 1, "金色饼干不传名字时自动挑当前地点最近且能吃、未吃过的动物");
        Check(PickAnimal("小红", out string errEaten) == -1 && errEaten.Contains("已经吃过"), "金色饼干拒绝已吃过的动物：" + errEaten);
        Check(PickAnimal("大花", out string errPig) == -1 && errPig.Contains("不能吃"), "金色饼干拒绝不能吃的动物（如猪）：" + errPig);

        // ── 后半批建议（12-06）：4. 皮埃尔特别订单蔬菜/水果分类提示 ──
        var catHint = actions.GetMethod("OrderCategoryTagHint", Any);
        string vegGold = (string)catHint.Invoke(null, new object[] { new[] { "category_vegetable, quality_gold" } });
        Check(vegGold != null && vegGold.Contains("Category -75") && vegGold.Contains("需金星") && vegGold.Contains("辣椒") && vegGold.Contains("不算蔬菜"),
            "皮埃尔蔬菜订单提示明确说明 Category -75 与辣椒不算蔬菜：" + vegGold);
        string fruitOnly = (string)catHint.Invoke(null, new object[] { new[] { "category_fruits" } });
        Check(fruitOnly != null && fruitOnly.Contains("Category -79") && fruitOnly.Contains("辣椒") && fruitOnly.Contains("番茄"),
            "水果订单提示明确说明 Category -79 与番茄不算水果：" + fruitOnly);
        string bothCat = (string)catHint.Invoke(null, new object[] { new[] { "category_vegetable/category_fruits" } });
        Check(bothCat != null && bothCat.Contains("蔬菜类") && bothCat.Contains("水果类"), "蔬果混合标签提示两类都算：" + bothCat);
        Check((string)catHint.Invoke(null, new object[] { new[] { "item_wood" } }) == null, "非蔬果标签不附加提示");

        // ── 后半批建议（12-06）：5. 好感封顶提醒（含生日礼物与花束） ──
        var capNote = actions.GetMethod("FriendshipCapNote", Any, null, new[] { typeof(int), typeof(bool), typeof(bool), typeof(bool), typeof(bool) }, null);
        var shortCap = actions.GetMethod("ShortFriendshipCapTag", Any, null, new[] { typeof(int), typeof(bool), typeof(bool), typeof(bool) }, null);
        string Cap(int pts, bool datable, bool dating, bool married, bool bday) =>
            (string)capNote.Invoke(null, new object[] { pts, datable, dating, married, bday });

        Check(Cap(1999, true, false, false, false) == null, "单身可恋爱 7 心(1999) 未封顶");
        string single8 = Cap(2000, true, false, false, false);
        Check(single8 != null && single8.Contains("8 心") && single8.Contains("不再加好感") && single8.Contains("花束"),
            "单身可恋爱 8 心(2000) 封顶提醒送礼无效且需先送花束：" + single8);
        string single8Bday = Cap(2000, true, false, false, true);
        Check(single8Bday != null && single8Bday.Contains("生日礼物") && single8Bday.Contains("花束"),
            "单身 8 心生日当天同样提醒生日礼物也不涨且需先送花束：" + single8Bday);
        Check(Cap(2499, true, true, false, false) == null, "恋爱中 9 心(2499) 未封顶");
        string dating10 = Cap(2500, true, true, false, false);
        Check(dating10 != null && dating10.Contains("10 心") && dating10.Contains("结婚"), "恋爱中 10 心封顶：" + dating10);
        Check(Cap(3499, true, false, true, false) == null, "已婚 13 心(3499) 未封顶");
        string married14 = Cap(3500, true, false, true, false);
        Check(married14 != null && married14.Contains("14 心") && married14.Contains("不再"), "已婚 14 心封顶：" + married14);
        string nonDatable10 = Cap(2500, false, false, false, true);
        Check(nonDatable10 != null && nonDatable10.Contains("10 心") && nonDatable10.Contains("生日礼物"), "非可恋爱 10 心封顶（含生日）：" + nonDatable10);
        string tag8 = (string)shortCap.Invoke(null, new object[] { 2000, true, false, false });
        Check(tag8 != null && tag8.Contains("8心上限") && tag8.Contains("花束"), "get_state 送礼表短标签：" + tag8);
    }
}
