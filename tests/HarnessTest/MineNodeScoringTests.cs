using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Xna.Framework;

partial class Program
{
    static void TestMineNodeScoring(Type actions, JsonArray schema)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var parse = actions.GetMethod("ParseMineGoal", flags);
        var classify = actions.GetMethod("ClassifyMineStone", flags);
        var score = actions.GetMethod("ScoreMineNodeTier", flags);
        object Goal(string text) => parse.Invoke(null, new object[] { text });
        object Tier(string id, bool generatedMine = true) => classify.Invoke(null, new object[] { id, generatedMine });
        int Score(string id, string goal) => (int)score.Invoke(null, new[] { Tier(id), Goal(goal) });

        var parameters = schema.Single(t => t["function"]["name"].GetValue<string>() == "explore_mine")["function"]["parameters"];
        Check(parameters["properties"]["goal"]["type"].GetValue<string>() == "string"
            && !((JsonArray)parameters["required"]).Any(x => x.GetValue<string>() == "goal"),
            "explore_mine 的 goal 是可选字符串");
        Check(Goal(null)?.ToString() == "Balanced" && Goal(" ")?.ToString() == "Balanced"
            && Goal("balanced")?.ToString() == "Balanced" && Goal(" DESCENT ")?.ToString() == "Descent"
            && Goal("ore")?.ToString() == "Ore" && Goal("CoAl")?.ToString() == "Coal"
            && Goal("gems")?.ToString() == "Gems" && Goal("unknown") == null,
            "采矿目标：默认均衡，忽略大小写和首尾空格，拒绝未知目标");

        // 楼梯道具（骷髅洞穴反馈：给了一堆楼梯和炸弹还是慢慢挖）
        Check(parameters["properties"]["stairs"]?["type"]?.GetValue<string>() == "integer"
            && !((JsonArray)parameters["required"]).Any(x => x.GetValue<string>() == "stairs"),
            "explore_mine 有可选的整数参数 stairs");
        var useStairs = actions.GetMethod("ShouldUseStaircase", flags);
        bool Stairs(int? param, int used, int have, bool skull, bool descent = false, bool infested = false, int minutes = 0, bool outOfStones = false)
            => (bool)useStairs.Invoke(null, new object[] { param, used, have, skull, descent, infested, minutes, outOfStones });
        Check(Stairs(null, 0, 3, skull: true) && !Stairs(null, 0, 0, skull: true) && !Stairs(0, 0, 3, skull: true),
            "楼梯：骷髅洞穴里有楼梯就用，没有楼梯或 stairs=0 不用");
        Check(!Stairs(null, 0, 3, skull: false) && Stairs(null, 0, 3, false, descent: true) && Stairs(null, 0, 3, false, infested: true)
            && Stairs(null, 0, 3, false, minutes: 60) && !Stairs(null, 0, 3, false, minutes: 59) && Stairs(null, 0, 3, false, outOfStones: true),
            "楼梯：普通矿洞平时留着，descent、怪物占领层、待满一小时、没石头可敲时才用");
        Check(Stairs(2, 1, 3, skull: false) && !Stairs(2, 2, 3, skull: true),
            "楼梯：传了个数就每层用，用够为止");
        var bombBudget = actions.GetMethod("DefaultMineBombBudget", flags);
        Check((int)bombBudget.Invoke(null, new object[] { false }) == 5 && (int)bombBudget.Invoke(null, new object[] { true }) == 20,
            "不传 bombs：普通矿洞最多 5 颗，骷髅洞穴最多 20 颗");
        var planningSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo2().FullName, "BlindWhaleFarmer", "GameActions.Planning.cs"));
        Check(!planningSrc.Contains("\"(O)71\"") && planningSrc.Contains("QualifiedItemId == StaircaseItemId"),
            "下矿整理背包时认的楼梯是 (BC)71，不是 (O)71（紫色短裤）");
        // 装煤的矿车（夏晓反馈：AI 不点出煤的矿车和煤袋）
        Check((int)actions.GetField("CoalCartTile", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).GetValue(null) == 194,
            "装煤的矿车是 Buildings 层 mine 图块 194");
        var observerSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo2().FullName, "BlindWhaleFarmer", "Observer.cs"));
        var adventureSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo2().FullName, "BlindWhaleFarmer", "GameActions.Adventure.cs"));
        Check(observerSrc.Contains("194 => \"装煤的矿车") && adventureSrc.Contains("NearestMineTile(mine, CoalCartTile)"),
            "get_state 列出装煤的矿车，explore_mine 路过会去点");
        // 夜市潜艇（殘瀷の天使：下潜中 AI 以为没下潜就跑了）：fish 在下潜中会等到底，控制台写出当前状态
        var fishingSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo2().FullName, "BlindWhaleFarmer", "GameActions.Fishing.cs"));
        Check(fishingSrc.Contains("SubmarineState(sub) == SubmarineDescending") && observerSrc.Contains("GameActions.SubmarineState(sub)"),
            "潜艇下潜中 fish 会等到底，get_state 的控制台写出潜艇状态");
        // 殘瀷の天使：玩家说不用天天摸，可清自动采集器只能用 care_animals，它每次都全摸一遍
        var careParams = schema.Single(t => t["function"]["name"].GetValue<string>() == "care_animals")["function"]["parameters"];
        var animalsSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo2().FullName, "BlindWhaleFarmer", "GameActions.Animals.cs"));
        Check(careParams["properties"]["pet"]?["type"]?.GetValue<string>() == "string"
            && !((JsonArray)careParams["required"]).Any(x => x.GetValue<string>() == "pet")
            && animalsSrc.Contains("bool needPet = petMode != PetMode.Never && !animal.wasPet.Value")
            && animalsSrc.Contains("petMode == PetMode.Auto && AnimalGrazesToday(animal, doorTarget)"),
            "care_animals 有可选的 pet：false 不摸，auto 只摸吃不上草的");
        var parsePet = actions.GetMethod("ParsePetMode", flags);
        string Pet(string s) => parsePet.Invoke(null, new object[] { s })?.ToString();
        Check(Pet(null) == "Always" && Pet("true") == "Always" && Pet(" FALSE ") == "Never" && Pet("auto") == "Auto"
            && Pet("自动") == "Auto" && Pet("maybe") == null,
            "pet 参数：不写或 true 全摸，false 不摸，auto 自动，认不出的报错");
        var grazes = actions.GetMethod("GrazesToday", flags);
        bool G(bool outdoors, bool door, int time, bool rain, bool winter, bool grass)
            => (bool)grazes.Invoke(null, new object[] { outdoors, door, time, rain, winter, grass });
        Check(G(false, true, 800, false, false, true) && G(true, false, 1800, false, false, true)
            && !G(false, true, 800, true, false, true) && !G(false, true, 800, false, true, true)
            && !G(false, false, 800, false, false, true) && !G(false, true, 1630, false, false, true)
            && !G(false, true, 800, false, false, false) && !G(true, true, 800, true, false, true),
            "pet=auto：晴天开门、16:30 前、农场有草才算能吃草；下雨、冬天、门关、太晚、没草都要摸");
        // 殘瀷の天使：背包满时去采集器拿牛奶，身上的东西被挤到地上（GrabAll 会把最便宜的一格换出去）
        int careStart = animalsSrc.IndexOf("private IEnumerable<object> CareInLocation(");
        string careBody = careStart >= 0 ? animalsSrc.Substring(careStart, Math.Min(6000, animalsSrc.Length - careStart)) : "";
        Check(careBody.Contains("TakeFromAutoGrabber(here, grabberChest)") && animalsSrc.Contains("if (!Player.couldInventoryAcceptThisItem(item))")
            && careBody.IndexOf("TakeFromAutoGrabber(here, grabberChest)") < careBody.IndexOf("GrabAll(grab)"),
            "care_animals 清自动采集器只拿背包装得下的，不把背包里的东西挤到地上");
        // 碎影：帕姆 10:00 去巴士站要 10:20 才能坐车，格斯 12:00 去吧台 12:30 才到——日程时间是出发时间
        var heading = actions.GetMethod("HeadingToward", flags);
        var nextTrip = actions.GetMethod("NextTripTo", flags);
        var pamDay = new List<(int, string)> { (900, "Trailer"), (1000, "BusStop"), (1700, "Saloon") };
        int? H(int now, string place, bool arrived = false) => (int?)heading.Invoke(null, new object[] { pamDay, now, place, arrived, 30 });
        Check(H(1010, "BusStop") == 1000 && H(1640, "BusStop") == 1000 && H(940, "BusStop") == 1000
            && H(920, "BusStop") == null && H(1010, "BusStop", arrived: true) == null && H(1710, "BusStop") == null,
            "村民日程：最近一条去这里、人还没到，或半小时内出发，算在路上；到了或去别处不算");
        Check((int?)nextTrip.Invoke(null, new object[] { pamDay, 800, "BusStop" }) == 1000
            && (int?)nextTrip.Invoke(null, new object[] { pamDay, 1100, "BusStop" }) == null,
            "今天晚些什么时候出发去这里");
        var gaSrc = System.IO.File.ReadAllText(System.IO.Path.Combine(repo2().FullName, "BlindWhaleFarmer", "GameActions.cs"));
        Check(gaSrc.Contains("foreach (var s in WaitForBusDriver(o))") && gaSrc.Contains("HeadingToward(ownerSchedule, now, hereName, OwnerSettled())"),
            "坐巴士去沙漠先等帕姆到驾驶位，open_shop 店主在路上就等他到柜台");

        foreach (var (expected, ids) in new[]
        {
            ("Copper", "751 849"), ("Iron", "290 850"), ("Gold", "764 VolcanoGoldNode"), ("Iridium", "765"),
            ("Coal", "BasicCoalNode0 BasicCoalNode1 VolcanoCoalNode0 VolcanoCoalNode1"),
            ("CoalStone", "668 670 845 846 847"), ("LowCoalStone", "40 42"), ("Gem", "2 4 6 8 10 12 14 44"),
            ("Geode", "75"), ("FrozenGeode", "76"), ("MagmaGeode", "77"), ("OmniGeode", "819"),
            ("Mystic", "46"), ("Radioactive", "95"), ("CalicoEgg", "CalicoEggStone_0 CalicoEggStone_1 CalicoEggStone_2"),
            ("CinderShard", "843 844"), ("Mussel", "25"), ("Bone", "816 817"), ("Clay", "818")
        })
            Check(ids.Split(' ').All(id => Tier(id).ToString() == expected), $"石头编号 {ids} 的档位是 {expected}");

        Check(new[] { "40", "42" }.All(id => Tier(id, false).ToString() == "Stone")
            && new[] { "343", "450" }.All(id => Tier(id).ToString() == "Stone" && Tier(id, false).ToString() == "CoalStone"),
            "概率掉煤石按地点走对应的掉落分支");
        Check(new[] { "balanced", "descent", "ore", "coal", "gems" }.All(goal => Score("unknown", goal) == 0),
            "没有专属高价值掉落的石头按 0 分算");
        Check(Score("765", "ore") > Score("764", "ore") && Score("764", "ore") > Score("290", "ore")
            && Score("290", "ore") > Score("751", "ore"), "金属目标：铱 > 金 > 铁 > 铜");
        Check(Score("BasicCoalNode0", "coal") > Score("670", "coal") && Score("670", "coal") > Score("765", "coal")
            && Score("670", "coal") > Score("40", "coal") && Score("40", "coal") > Score("unknown", "coal"),
            "找煤目标：煤矿和概率掉煤石优先；小幅提高煤率的石头少加分");
        Check(Score("44", "gems") > Score("765", "gems") && Score("819", "gems") > Score("77", "gems")
            && Score("77", "gems") > Score("76", "gems") && Score("76", "gems") > Score("75", "gems"),
            "宝石目标：优先宝石，晶球按种类分档");
        Check(Score("46", "descent") > 0 && Score("765", "descent") > 0
            && Score("751", "descent") == 0 && Score("BasicCoalNode0", "descent") == 0,
            "下楼目标：只有少数高价值节点得分");

        var isGrabbable = actions.GetMethod("IsGrabbable", flags);
        var dragonTooth = new StardewValley.Object { ItemId = "852", Name = "Dragon Tooth", IsSpawnedObject = true };
        var notSpawnedTooth = new StardewValley.Object { ItemId = "852", Name = "Dragon Tooth", IsSpawnedObject = false };
        Check((bool)isGrabbable.Invoke(null, new object[] { dragonTooth })
            && !(bool)isGrabbable.Invoke(null, new object[] { notSpawnedTooth }),
            "火山地上刷出的龙牙 (O)852 算可徒手捡起，非刷出物不算");

        var volcanoStep = actions.GetMethod("VolcanoStepWaypoint", flags);
        var longPath = Enumerable.Range(0, 20).Select(x => new Point(x, 0)).ToList();
        var shortPath = Enumerable.Range(0, 6).Select(x => new Point(x, 0)).ToList();
        Check((Point?)volcanoStep.Invoke(null, new object[] { longPath, Goal("ore"), 8 }) == new Point(8, 0)
            && (Point?)volcanoStep.Invoke(null, new object[] { longPath, Goal("descent"), 8 }) == null
            && (Point?)volcanoStep.Invoke(null, new object[] { shortPath, Goal("ore"), 8 }) == null,
            "火山非赶楼层目标去出口按段推进，赶楼层或近出口直接走到底");
    }
}
