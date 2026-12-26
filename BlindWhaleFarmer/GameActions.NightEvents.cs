using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Events;
using StardewValley.TerrainFeatures;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        // ───────────────────────── 夜里的事件（女巫、陨石、仙子……） ─────────────────────────
        // 游戏在睡觉后、新的一天开始前播这些画面（Game1.farmEvent），有的一句文字都没有。
        // sleep 会把画面等过去，以前什么都不说，AI 早上不知道夜里出过事，也不知道多出来的东西在哪。

        private static FarmEvent watchedNightEvent;
        /// <summary>没关在棚里的那只动物：“野兽”事件要在它被删掉之前先记下名字。</summary>
        private static (long id, string name) nightPrey;
        /// <summary>只记坐标、房间名等值。读档后同一天仍可提示，但必须查询刚载入的农场和玩家。</summary>
        private static (ulong save, int day, Func<GameLocation, Farmer, string> text)? nightNote;

        internal static void ResetNightWatch()
        {
            // 中途回标题时丢弃还在播放的事件，已播完的提示仍按存档和日期判断。
            watchedNightEvent = null;
            nightPrey = default;
        }

        /// <summary>每帧调用：夜间事件一播完就记下来。</summary>
        internal static void WatchNightEvent()
        {
            var now = Game1.farmEvent;
            if (ReferenceEquals(now, watchedNightEvent))
                return;
            var done = watchedNightEvent;
            watchedNightEvent = now;
            try
            {
                if (now is SoundInTheNightEvent start && NightSoundKind(start) == SoundInTheNightEvent.dogs)
                    nightPrey = FindNightPrey(start);
                // 回标题画面时游戏也会把 farmEvent 清空，那不算播完
                if (done != null && Game1.gameMode == Game1.playingGameMode && DescribeNightEvent(done) is { } text)
                    nightNote = (Game1.uniqueIDForThisGame, Game1.Date.TotalDays, text);
            }
            catch
            {
                // 认不出来（比如别的模组加的事件）就不说
            }
        }

        /// <summary>昨晚发生的事，当天有效；没有就返回 null。</summary>
        internal static string LastNightNote()
        {
            if (nightNote is not { } note || note.save != Game1.uniqueIDForThisGame || note.day != Game1.Date.TotalDays)
                return null;
            try { return note.text(Util.TryGetFarm(), Player) is string s ? "🌙 昨晚：" + s : null; }
            catch { return null; }
        }

        private static T NightField<T>(FarmEvent e, string name) => sharedReflection.GetField<T>(e, name).GetValue();

        private static int NightSoundKind(SoundInTheNightEvent e) => NightField<Netcode.NetInt>(e, "behavior").Value;

        /// <summary>对照 SoundInTheNightEvent.makeChangesToLocation：第一只登记在棚里、人却不在棚里的动物。</summary>
        private static (long id, string name) FindNightPrey(SoundInTheNightEvent e)
        {
            if (NightField<Building>(e, "targetBuilding")?.GetIndoors() is not AnimalHouse house)
                return default;
            long id = house.animalsThatLiveHere.FirstOrDefault(a => !house.animals.ContainsKey(a));
            return Util.TryGetFarm().animals.TryGetValue(id, out var animal) ? (id, $"{animal.displayName}（{animal.displayType}）") : default;
        }

        private static Func<GameLocation, Farmer, string> DescribeNightEvent(FarmEvent e)
        {
            switch (e)
            {
                case WitchEvent witch:
                {
                    var building = NightField<Building>(witch, "targetBuilding");
                    if (building.buildingType.Value == "Slime Hutch")
                    {
                        string where = $"{BuildingDisplayName(building)}（Farm {building.tileX.Value},{building.tileY.Value}）";
                        return (_, _) => $"女巫飞过{where}，把里面的史莱姆都变成了黑色";
                    }
                    string room = building.GetIndoors()?.NameOrUniqueName;
                    bool golden = witch.goldenWitch;
                    return (farm, _) => FindWitchEgg(farm, room, golden);
                }
                case FairyEvent fairy:
                {
                    var crop = NightField<Vector2>(fairy, "targetCrop").ToPoint();
                    return (farm, _) => farm.terrainFeatures.Pairs.Any(p => Math.Abs(p.Key.X - crop.X) <= 2 && Math.Abs(p.Key.Y - crop.Y) <= 2 && p.Value is HoeDirt dirt && dirt.readyForHarvest())
                        ? $"农作物仙子来过，Farm ({crop.X},{crop.Y}) 周围 5x5 格的作物一夜长熟了，去 harvest_crops 收" : null;
                }
                case QiPlaneEvent:
                    return (_, _) => "齐先生的飞机撒下了神秘盒：从今天起砍树、挖矿、打怪、钓鱼时偶尔会得到神秘盒，拿去找克林特用 crack_geodes 打开";
                case WorldChangeEvent change:
                    return WorldChangeNote(change.whichEvent.Value) is string world ? (_, _) => world : null;
                case SoundInTheNightEvent sound:
                {
                    int kind = NightSoundKind(sound);
                    var tile = NightField<Vector2>(sound, "targetLocation");
                    var at = tile.ToPoint();
                    var prey = nightPrey;
                    return kind switch
                    {
                        SoundInTheNightEvent.meteorite => MeteoriteReport(tile),
                        SoundInTheNightEvent.cropCircle => (farm, _) => farm.objects.TryGetValue(tile, out var o) && o.QualifiedItemId == "(BC)96"
                            ? $"有怪声，农场 Farm ({at.X},{at.Y}) 多了一个奇怪的胶囊。这个存档只会来一次，别敲它，放着过些天它会自己打开（里面的东西会跑掉），之后剩个空胶囊能当摆设" : null,
                        SoundInTheNightEvent.owl => (farm, _) => farm.objects.TryGetValue(tile, out var o) && o.QualifiedItemId == "(BC)95"
                            ? $"农场 Farm ({at.X},{at.Y}) 落下一尊石头猫头鹰。只是摆设，挡路就用 use_tool 镐子敲下来收着" : null,
                        // 联机的农场工人也可能看到这段，但动物不会真的少（只有主机会改），所以要看它是不是真没了
                        SoundInTheNightEvent.dogs => (farm, _) => prey.name != null && !farm.animals.ContainsKey(prey.id) && Utility.getAnimal(prey.id) == null
                            ? $"{prey.name}被野兽叼走了：昨晚它被关在棚外面。以后傍晚先等动物都进棚，再 care_animals door=close 关门" : null,
                        SoundInTheNightEvent.earthquake => (_, _) => "地震把通往铁路的山体滑坡震开了：现在可以从山区（Mountain）北边去铁路（Railroad）和温泉",
                        SoundInTheNightEvent.raccoonStump => (_, _) => "暴风把煤矿森林北边的大树吹倒了：备好 100 块硬木用 raccoon action=fix 修大树桩，浣熊一家会搬进来",
                        _ => null
                    };
                }
                default:
                    return null; // 生孩子、动物产崽会弹起名或提问的界面，sleep 已经交给 AI 了
            }
        }

        private static Func<GameLocation, Farmer, string> MeteoriteReport(Vector2 tile) =>
            (farm, player) => farm.resourceClumps.Any(c => c.parentSheetIndex.Value == ResourceClump.meteoriteIndex && c.Tile == tile)
                ? MeteoriteNote(tile.ToPoint(), player?.Items.OfType<StardewValley.Tools.Pickaxe>().Select(p => p.UpgradeLevel).DefaultIfEmpty(-1).Max() ?? -1) : null;

        private static string FindWitchEgg(GameLocation farm, string room, bool golden)
        {
            if (string.IsNullOrEmpty(room))
                return null;
            string egg = golden ? "(O)928" : "(O)305";
            foreach (var building in farm.buildings)
            {
                if (building.GetIndoors() is not { } indoors || indoors.NameOrUniqueName != room)
                    continue;
                foreach (var p in indoors.objects.Pairs)
                {
                    if (p.Value.QualifiedItemId == egg && p.Value.IsSpawnedObject)
                        return WitchEggNote($"{BuildingDisplayName(building)}（Farm {building.tileX.Value},{building.tileY.Value}）", golden, p.Key.ToPoint());
                }
                break;
            }
            return null;
        }

        internal static string WitchEggNote(string where, bool golden, Point egg) => golden
            ? $"金色女巫飞过{where}，留下一枚金蛋，在屋里 ({egg.X},{egg.Y})。care_animals 会顺手收；放进孵化器能孵出金鸡"
            : $"女巫飞过{where}，留下一枚虚空蛋，在屋里 ({egg.X},{egg.Y})。care_animals 会顺手收；放进孵化器能孵出虚空鸡，放蛋黄酱机做成虚空蛋黄酱（别急着卖）";

        /// <param name="pickaxe">背包里最好的镐子等级，没带是 -1。</param>
        internal static string MeteoriteNote(Point at, int pickaxe) =>
            $"一块陨石砸在农场 Farm ({at.X},{at.Y})，占 2x2 格，压住的作物没了。敲开有 10 个铱矿石、8 块石头、2 个万象晶球，还有四分之一机会出五彩碎片。"
            + (pickaxe >= 3 ? $"你的镐子够用：use_tool tool=pickaxe x={at.X} y={at.Y} times=10"
                : pickaxe < 0 ? "要金镐或更好的镐子才敲得动，身上没带镐子" : "要金镐才敲得动，你的镐子还不够，先 upgrade_tool；陨石不会消失，不急");

        /// <summary>修好的地方（对照 WorldChangeEvent.setUp 的编号）；不认识的编号返回 null。</summary>
        internal static string WorldChangeNote(int which) => which switch
        {
            0 or 1 => "农场的温室修好了：里面一年四季什么作物都能种，不用管季节",
            2 or 3 => "矿车修好了：可以在巴士站、矿洞、镇上和采石场之间坐矿车",
            4 or 5 => "去采石场的桥修好了：从山区（Mountain）往东走就到，能采矿",
            6 or 7 => "巴士修好了：在巴士站花 500g 就能去沙漠（Desert）",
            8 or 9 => "矿洞旁湖边那块闪光的大石头清掉了",
            10 or 11 => "电影院盖好了",
            12 => "雷劈开了废弃的 Joja 超市：现在能进去做最后一个收集包",
            13 => "威利的船修好了：可以从威利鱼店后面坐船去姜岛",
            14 => "雷欧搬到山区的树屋住了",
            15 => "姜岛的金鹦鹉把剩下的金核桃都找回来了",
            _ => null
        };
    }
}
