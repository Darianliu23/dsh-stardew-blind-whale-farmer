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

        Check((bool)Call("IsBatchMachine", "(BC)13") && (bool)Call("IsBatchMachine", "(BC)25")
            && !(bool)Call("IsBatchMachine", "(BC)12"), "批量投料仅选熔炉和种子生产器");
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
        Check(Reminder(false, -1, 30, 22, -1) == "已挂 8 天" && Reminder(false, -1, 30, -1, 23) == "至少已挂 7 天"
            && Reminder(false, -1, 30, -1, 24) == null && Reminder(false, -1, 30, -1, -1) == null,
            "任务提醒正确使用接取日或首次见到日，不猜测旧任务年龄");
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
    }
}
