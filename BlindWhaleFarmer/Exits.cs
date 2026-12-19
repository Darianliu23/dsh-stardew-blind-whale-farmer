using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;

namespace BlindWhaleFarmer
{
    internal enum ExitKind
    {
        /// <summary>地图边缘/地面传送点，走过去即可切换地点。</summary>
        Warp,
        /// <summary>需要对门交互（可能有营业时间）。</summary>
        Door,
        /// <summary>农场上的建筑门。</summary>
        BuildingDoor,
        /// <summary>巴士：巴士站的售票机（去沙漠，要买票）、沙漠里停着的巴士（回巴士站，免费）。</summary>
        Bus,
        /// <summary>矿车（巴士站、镇上、矿洞口、采石场之间；锅炉房收集包或 Joja 矿车项目完成后才通）。</summary>
        Minecart,
        /// <summary>农场上的传送方尖碑（土/水/沙漠/姜岛方尖碑）。</summary>
        Obelisk
    }

    internal sealed class Exit
    {
        public ExitKind Kind;
        public Point Tile;
        public string Target;
        public Point TargetTile;
        public Building Building;
        /// <summary>踩上去由游戏自动触发的传送。</summary>
        public bool IsTouch;
        public string Note = "";
        /// <summary>LockedDoorWarp 要求的好感：比如玛鲁房间的侧门要和玛鲁 500 点（2 心）。没有要求时为 null。</summary>
        public string FriendNpc;
        public int FriendPoints;
        /// <summary>LockedDoorWarp 的营业时间（游戏时间，比如 900、1600）；不是有营业时间的门时为 -1。</summary>
        public int OpenTime = -1, CloseTime = -1;
        /// <summary>矿车的目的地，和整条线路的开通条件。</summary>
        public StardewValley.GameData.Minecarts.MinecartDestinationData Minecart;
        public string MinecartUnlock;
        /// <summary>澡堂更衣室性别限制：true=仅男更衣室（WarpMensLocker），false=仅女更衣室（WarpWomensLocker），null=不限。</summary>
        public bool? MaleOnly;

        /// <summary>和 GameLocation.lockedDoorWarp 一样判断好感门槛（冬天这类门不限好感）。</summary>
        public bool FriendshipOk(GameLocation from) =>
            FriendNpc == null || from.IsWinterHere()
            || (Game1.player.friendshipData.TryGetValue(FriendNpc, out var f) && f.Points >= FriendPoints);

        public string DisplayTarget() => Exits.FriendlyExitTarget(Target, Building?.buildingType.Value, Tile);

        public string Describe()
        {
            string kind = Kind switch
            {
                ExitKind.Warp => "出口",
                ExitKind.Door => "门",
                ExitKind.Bus => Target is "IslandSouth" or "BoatTunnel" ? "船" : "巴士",
                ExitKind.Minecart => "矿车",
                ExitKind.Obelisk => "方尖碑",
                _ => "建筑门"
            };
            string shownTarget = DisplayTarget();
            return $"{kind} ({Tile.X},{Tile.Y}) → {shownTarget}{Note}";
        }
    }

    /// <summary>计算每个地点的出口，并在地点之间做广度优先搜索规划路线。</summary>
    internal static class Exits
    {
        /// <summary>判断地点唯一名末尾是否带 36 位 GUID（如农场建造的 Coop/Barn/Shed 室内名）。</summary>
        internal static bool HasGuidSuffix(string name) =>
            !string.IsNullOrEmpty(name) && name.Length >= 36 && Guid.TryParse(name.AsSpan(name.Length - 36), out _);

        internal static string BuildingDisplayName(string buildingType)
        {
            if (string.IsNullOrWhiteSpace(buildingType))
                return "建筑";
            return buildingType switch
            {
                "Coop" => "鸡舍",
                "Big Coop" => "大鸡舍",
                "Deluxe Coop" => "高级鸡舍",
                "Barn" => "畜棚",
                "Big Barn" => "大畜棚",
                "Deluxe Barn" => "高级畜棚",
                "Shed" => "棚屋",
                "Big Shed" => "大棚屋",
                "Slime Hutch" => "史莱姆屋",
                "Cabin" => "小屋",
                _ => buildingType
            };
        }

        /// <summary>把带 36 位 GUID 的建筑室内名格式化为易读的“建筑名(x,y)”，其余地点名原样返回。纯函数便于单测。</summary>
        internal static string FriendlyExitTarget(string target, string buildingType, Point tile)
        {
            if (string.IsNullOrWhiteSpace(target) || !HasGuidSuffix(target))
                return target;
            string prefix = target.Substring(0, target.Length - 36);
            string label = BuildingDisplayName(!string.IsNullOrWhiteSpace(buildingType) ? buildingType : prefix);
            return $"{label}({tile.X},{tile.Y})";
        }
        private static readonly Dictionary<string, List<Exit>> TileExitCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, (xTile.Map Map, int[,] Grid, long DoorMask, int GateCount)> AreaCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, List<string[]>> DoorActionCache = new(StringComparer.OrdinalIgnoreCase);

        public static void ClearCache()
        {
            TileExitCache.Clear();
            AreaCache.Clear();
            DoorActionCache.Clear();
            HeartEvents.ClearCache();
        }

        /// <summary>对照原版 Building.TryPerformObeliskWarp 解析农场方尖碑的传送目的地、落点坐标和中文名。</summary>
        internal static bool TryGetObeliskDestination(string buildingType, out string target, out Point targetTile, out string zhName)
        {
            switch (buildingType)
            {
                case "Earth Obelisk":
                    target = "Mountain"; targetTile = new Point(31, 20); zhName = "土之方尖碑"; return true;
                case "Water Obelisk":
                    target = "Beach"; targetTile = new Point(20, 4); zhName = "水之方尖碑"; return true;
                case "Desert Obelisk":
                    target = "Desert"; targetTile = new Point(35, 43); zhName = "沙漠方尖碑"; return true;
                case "Island Obelisk":
                    target = "IslandSouth"; targetTile = new Point(11, 11); zhName = "姜岛方尖碑"; return true;
                default:
                    target = null; targetTile = Point.Zero; zhName = null; return false;
            }
        }

        internal static string ObeliskZhName(string buildingType) =>
            TryGetObeliskDestination(buildingType, out _, out _, out string zh) ? zh : "方尖碑";

        /// <summary>比较含方尖碑的路线与普通路线：方尖碑能省去巴士/坐船、或严格减少切图跳数、或普通路线走不通时优先用方尖碑。</summary>
        internal static bool ShouldPreferObeliskRoute(IReadOnlyList<Exit> obeliskRoute, IReadOnlyList<Exit> normalRoute)
        {
            if (obeliskRoute == null || obeliskRoute.Count == 0 || !obeliskRoute.Any(e => e.Kind == ExitKind.Obelisk))
                return false;
            if (normalRoute == null || normalRoute.Count == 0)
                return true;
            if (normalRoute.Any(e => e.Kind == ExitKind.Bus))
                return true;
            return obeliskRoute.Count < normalRoute.Count;
        }

        public static List<Exit> Get(GameLocation loc, bool includeObelisks = false)
        {
            var list = new List<Exit>();
            if (loc?.Map == null)
                return list;

            foreach (var w in loc.warps)
            {
                // 岛北去火山的传送点写的是 VolcanoEntrance，游戏踩上去时换成火山第 0 层（GameLocation.isCollidingWithWarp）
                string target = w.TargetName == "VolcanoEntrance" ? StardewValley.Locations.VolcanoDungeon.GetLevelName(0) : w.TargetName;
                // 火山的层是临时生成的：getLocationFromName 会当场生成一整层地图，只看名字对不对就行
                // 岛北悬崖下蜗牛教授的洞（IslandNorthCave1）洞口被大石头堵着，要先用炸弹炸开（IslandNorth.caveOpened）；
                // 没炸开时传送点仍然在，但人走不进去，只能当它不存在，免得寻路往石头里钻
                if (target == "IslandNorthCave1" && loc is StardewValley.Locations.IslandNorth { caveOpened.Value: false })
                    continue;
                // 姜岛南边乌龟挡路：未喂第一只鹦鹉前去岛北被 turtle1 挡住；未喂西乌龟（westernTurtleMoved）前去岛西被 turtle2 挡住
                if (loc is StardewValley.Locations.IslandSouth isouth)
                {
                    if (target == "IslandWest" && !IslandWestTurtleMoved(isouth))
                        continue;
                    if (target == "IslandNorth" && !(Game1.MasterPlayer?.hasOrWillReceiveMail("Island_FirstParrot") ?? false))
                        continue;
                }
                // 山区滑坡/铁路路障未解开前不能通过对应出口
                if (loc is StardewValley.Locations.Mountain mountain)
                {
                    if (target == "Railroad" && Pathfinder.IsMountainRailroadBlocked(mountain))
                        continue;
                    if (target == "Mine" && Pathfinder.IsMountainLandslide(mountain))
                        continue;
                }
                if (w.npcOnly.Value || ModSupport.IsWarpRoom(target)
                    || !IsSewerToBugLandUnlocked(loc.Name, target, Game1.player.mailReceived.Contains("krobusUnseal"))
                    || (!StardewValley.Locations.VolcanoDungeon.IsGeneratedLevel(target) && Game1.getLocationFromName(target) == null))
                    continue;
                list.Add(new Exit { Kind = ExitKind.Warp, Tile = new Point(w.X, w.Y), Target = target, TargetTile = new Point(w.TargetX, w.TargetY) });
            }

            // 去沙漠的巴士要等金库收集包（或 Joja 的巴士项目）完成、巴士修好以后才有
            // 威利的后屋（船坞）要收到威利的邀请信才进得去；去姜岛的船要修好才开
            // 下水道入口（Town / SVE 蓝月葡萄园的 EnterSewer）需要生锈的钥匙
            // 下水道去虫穴（BugLand）的出口需要科罗布斯解封（krobusUnseal）
            var tileExits = GetTileExits(loc).AsEnumerable();
            if (loc is StardewValley.Locations.Town)
            {
                var jojaState = CurrentJojaBuildingState();
                bool hasAbandoned = Game1.getLocationFromName("AbandonedJojaMart") != null;
                tileExits = tileExits
                    .Select(e => AdjustTownJojaExit(e, jojaState, hasAbandoned))
                    .Where(e => e != null);
            }
            list.AddRange(tileExits.Where(e =>
                (e.MaleOnly == null || e.MaleOnly == Game1.player.IsMale)
                && (e.Kind != ExitKind.Bus || e.Target != "Desert" || BusRepaired)
                && (e.Target != "BoatTunnel" || e.Kind != ExitKind.Door || Game1.player.mailReceived.Contains("willyBackRoomInvitation"))
                && (e.Kind != ExitKind.Bus || e.Target != "IslandSouth" || BoatRepaired)
                && (e.Target != "QiNutRoom" || StardewValley.Locations.IslandWest.IsQiWalnutRoomDoorUnlocked(out _))
                && (e.Target != "Sewer" || e.Kind != ExitKind.Door || Game1.player.hasRustyKey)
                && IsSewerToBugLandUnlocked(loc.Name, e.Target, Game1.player.mailReceived.Contains("krobusUnseal"))
                && (e.Kind != ExitKind.Minecart || MinecartUsable(loc, e))));

            foreach (var b in loc.buildings)
            {
                if (b.isUnderConstruction())
                    continue;
                // 农场上的传送方尖碑（无室内，交互即传送，主机和联机农场工人均可直接用）
                if (includeObelisks && loc is Farm
                    && TryGetObeliskDestination(b.buildingType.Value, out string obTarget, out Point obTile, out string obZh)
                    && Game1.getLocationFromName(obTarget) != null)
                {
                    list.Add(new Exit
                    {
                        Kind = ExitKind.Obelisk,
                        Tile = new Point(b.tileX.Value, b.tileY.Value + Math.Max(0, b.tilesHigh.Value - 1)),
                        Target = obTarget,
                        TargetTile = obTile,
                        Building = b,
                        Note = $"（{obZh}）"
                    });
                    continue;
                }
                string indoors = null;
                try
                {
                    indoors = b.GetIndoorsName();
                }
                catch
                {
                    // 某些建筑没有室内
                }
                if (string.IsNullOrEmpty(indoors))
                    continue;
                var door = b.humanDoor.Value;
                if (door.X < 0 || door.Y < 0)
                    continue;
                list.Add(new Exit
                {
                    Kind = ExitKind.BuildingDoor,
                    Tile = new Point(b.tileX.Value + door.X, b.tileY.Value + door.Y),
                    Target = indoors,
                    Building = b,
                    Note = $"（{b.buildingType.Value}）"
                });
            }

            // 合并同一目标、相邻的传送格，只保留一个代表，避免列表太长
            var merged = new List<Exit>();
            foreach (var e in list)
            {
                bool dup = merged.Any(m => m.Kind == e.Kind && m.Target == e.Target
                    && Math.Abs(m.Tile.X - e.Tile.X) + Math.Abs(m.Tile.Y - e.Tile.Y) <= 3);
                if (!dup)
                    merged.Add(e);
            }
            return merged;
        }

        /// <summary>
        /// 这扇有营业时间的门现在进不进得去（和 GameLocation.lockedDoorWarp 的判断一样，好感门槛另算）。
        /// 进得去返回 null；今天晚些时候会开时 opensAt 是开门时间，今天不会再开时为 -1。
        /// </summary>
        public static string DoorClosedReason(GameLocation from, Exit e, out int opensAt)
        {
            opensAt = -1;
            if (e.Kind != ExitKind.Door || e.OpenTime < 0 || from == null)
                return null;
            string place = PlaceName(e.Target);
            if (GameLocation.AreStoresClosedForFestival() && from.InValleyContext())
                return $"今天是节日，镇上的店铺都关门，{place}进不去。今天先干别的（或者去参加节日），明天再来";
            bool townKey = Game1.player.HasTownKey && from.InValleyContext() && (from is not StardewValley.Locations.BeachNightMarket || e.Target == "FishShop");
            if (e.Target == "SeedShop" && Game1.shortDayNameFromDayOfSeason(Game1.dayOfMonth) == "Wed" && !Utility.HasAnyPlayerSeenEvent("191393") && !Game1.player.HasTownKey)
                return $"{place}每周三休息（社区中心修好以后才每天开），今天进不去。种子可以去 JojaMart 买，或者明天再来";
            if (townKey)
                return null;
            if (from.IsGreenRainingHere() && Game1.year == 1 && from is not StardewValley.Locations.Beach && from is not StardewValley.Locations.Forest && e.Target != "AdventureGuild")
                return null;
            int open = e.Target == "FishShop" && Game1.player.mailReceived.Contains("willyHours") ? 800 : e.OpenTime;
            int now = Game1.timeOfDay;
            if (now >= open && now < e.CloseTime)
                return null;
            string hours = $"营业 {Util.TimeString(open)}-{Util.TimeString(e.CloseTime)}，现在 {Util.TimeString(now)}";
            if (now < open)
            {
                opensAt = open;
                return $"{place}还没开门（{hours}）";
            }
            return $"{place}今天已经关门了（{hours}），明天 {Util.TimeString(open)} 以后再来";
        }

        private static string PlaceName(string name)
        {
            var loc = Game1.getLocationFromName(name);
            string display = loc?.DisplayName;
            return string.IsNullOrEmpty(display) || display == name ? name : $"{display}（{name}）";
        }

        /// <summary>巴士修好了没有（和游戏里售票机的判断一样，看主机收没收到 ccVault）。</summary>
        public static bool BusRepaired =>
            Game1.MasterPlayer.mailReceived.Contains("ccVault") || Game1.MasterPlayer.mailReceived.Contains("jojaVault");

        /// <summary>威利去姜岛的船修好了没有（和船坞售票机的判断一样）。</summary>
        public static bool BoatRepaired => Game1.MasterPlayer.mailReceived.Contains("willyBoatFixed");

        /// <summary>这个“巴士”类出口其实是威利的船（去姜岛、从姜岛回来）。</summary>
        public static bool IsBoat(Exit e) => e.Kind == ExitKind.Bus && e.Target is "IslandSouth" or "BoatTunnel";

        // 联机农工只同步自己所在的地图，其他岛上地图的字段是上次见到的旧值（甚至一直是默认值）；
        // 解锁时原版会给所有人发信，信不会过期，所以字段和信两个都看
        internal static bool IslandWestTurtleMoved(StardewValley.Locations.IslandSouth s) =>
            s.westernTurtleMoved.Value || (Game1.MasterPlayer?.hasOrWillReceiveMail("Island_Turtle") ?? false);

        internal static bool IslandHouseRestored(StardewValley.Locations.IslandWest w) =>
            w.farmhouseRestored.Value || (Game1.MasterPlayer?.hasOrWillReceiveMail("Island_UpgradeHouse") ?? false);

        /// <summary>下水道去突变虫穴（BugLand）的路被科罗布斯的魔法封印挡着，拿到 krobusUnseal 邮件后才通（GameLocation.cs MagicalSeal）。</summary>
        internal static bool IsSewerToBugLandUnlocked(string fromName, string targetName, bool krobusUnseal) =>
            !(string.Equals(fromName, "Sewer", StringComparison.OrdinalIgnoreCase)
              && string.Equals(targetName, "BugLand", StringComparison.OrdinalIgnoreCase)
              && !krobusUnseal);

        /// <summary>目标为 BugLand 且尚未解除科罗布斯魔法封印时，给出明确原因与下一步；否则返回 null。</summary>
        internal static string BugLandBlockedReason(string targetName, bool krobusUnseal, bool hasQuest28, bool hasRustyKey)
        {
            if (!string.Equals(targetName, "BugLand", StringComparison.OrdinalIgnoreCase) || krobusUnseal)
                return null;
            if (!hasRustyKey)
                return "下水道去虫穴（BugLand）的路被科罗布斯封住了：需要先拿到生锈的钥匙（博物馆捐 60 件）进 Sewer，接到暗黑护身符任务后找科罗布斯说话（第一次是打招呼，要再说一次）才能解封";
            if (hasQuest28)
                return "下水道去虫穴（BugLand）的路被科罗布斯封住了：先去 Sewer 找科罗布斯说话解封（第一次见面是打招呼，要再说一次）";
            return "下水道去虫穴（BugLand）的路被科罗布斯封住了：接到暗黑护身符任务后去 Sewer 找科罗布斯说话（第一次是打招呼，要再说一次）";
        }

        /// <summary>目标为蜗牛教授的洞（IslandNorthCave1）且洞口大石头还没炸开时，给出石头的坐标和炸弹用法；否则返回 null。</summary>
        internal static string IslandNorthCaveBlockedReason(string targetName, bool caveOpened, bool boatRepaired, bool firstParrot, bool bridgeFixed)
        {
            if (!string.Equals(targetName, "IslandNorthCave1", StringComparison.OrdinalIgnoreCase) || caveOpened)
                return null;
            if (!boatRepaired)
                return "蜗牛教授的洞（IslandNorthCave1）在姜岛北边，要先修好威利的船（repair_boat）才能去姜岛";
            if (!firstParrot)
                return "蜗牛教授的洞（IslandNorthCave1）在姜岛北边（IslandNorth），需先喂东丛林小屋（IslandHut）的第一只鹦鹉（1 颗金核桃）才能去岛北";
            if (!bridgeFixed)
                return "蜗牛教授的洞（IslandNorthCave1）在姜岛北边（IslandNorth）挖掘场旁：需先喂鹦鹉修好通往挖掘场的桥（feed_parrot which=Bridge，10 颗金核桃），再带炸弹到 IslandNorth 用 use_bomb x=21 y=48（或 x=22 y=48）炸开堵在 (21,47)/(22,47) 的洞口大石头（用工具敲没用）";
            return "蜗牛教授的洞（IslandNorthCave1）洞口被大石头堵着，在 IslandNorth 的 (21,47) 和 (22,47) 两格（用工具敲没用）。带炸弹（樱桃炸弹/炸弹/超级炸弹）到 IslandNorth 后调用 use_bomb x=21 y=48（或 x=22 y=48，站得住且爆炸范围能盖到石头）炸开，之后就能 travel_to IslandNorthCave1 进洞救出蜗牛教授";
        }

        /// <summary>目标为女巫沼泽相关地图（WitchSwamp/WitchWarpCave/WitchHut）且铁路山体滑坡或女巫雕像未解除时，给出原因和下一步；否则返回 null。</summary>
        internal static string WitchSwampBlockedReason(string targetName, bool witchStatueGone, bool hasDarkTalisman, bool railroadBlocked, Point? statueTile = null)
        {
            if (targetName == null || !(targetName.Equals("WitchSwamp", StringComparison.OrdinalIgnoreCase)
                || targetName.Equals("WitchWarpCave", StringComparison.OrdinalIgnoreCase)
                || targetName.Equals("WitchHut", StringComparison.OrdinalIgnoreCase)))
                return null;
            if (railroadBlocked)
                return $"去女巫沼泽（{targetName}）要先经过铁路（Railroad），但通往铁路的山体滑坡还没清开（第一年夏季 3 日地震后才会开放）";
            if (witchStatueGone)
                return null;
            var p = statueTile ?? new Point(54, 35);
            if (hasDarkTalisman)
                return $"去女巫沼泽（{targetName}）的洞口被铁路的女巫雕像封住了：你已经有暗黑护身符，先 travel_to Railroad，再对 ({p.X},{p.Y}) 用 interact x={p.X} y={p.Y} 解除雕像封印，之后就能直接 travel_to WitchSwamp";
            return $"去女巫沼泽（{targetName}）的洞口被铁路 Railroad ({p.X},{p.Y}) 的女巫雕像封住了，需要先拿到暗黑护身符（完成社区中心或 Joja 后去铁路触发法师任务，到下水道找科罗布斯开突变虫穴 BugLand 拿暗黑护身符），再带护身符去 Railroad ({p.X},{p.Y}) 用 interact 解除封印";
        }

        /// <summary>目标为矿洞口（Mine）且山区滑坡尚未清理（第一年春 5 日前）时，给出明确原因；否则返回 null。</summary>
        internal static string MineBlockedReason(string targetName, bool mountainLandslide)
        {
            if (!string.Equals(targetName, "Mine", StringComparison.OrdinalIgnoreCase) || !mountainLandslide)
                return null;
            return "通往矿洞（Mine）的山体滑坡还没清开，需要等到第一年春季第 5 天 Joja 清理完山体滑坡后才能进入";
        }

        /// <summary>目标为铁路或澡堂/温泉（Railroad / BathHouse_*）且未开放或误选异性更衣室时，给出明确原因；可进入返回 null。</summary>
        internal static string BathHouseBlockedReason(string targetName, bool railroadBlocked, bool isMale)
        {
            if (string.IsNullOrWhiteSpace(targetName))
                return null;
            bool isRailroad = targetName.Equals("Railroad", StringComparison.OrdinalIgnoreCase);
            bool isMens = targetName.Equals("BathHouse_MensLocker", StringComparison.OrdinalIgnoreCase);
            bool isWomens = targetName.Equals("BathHouse_WomensLocker", StringComparison.OrdinalIgnoreCase);
            bool isBathHouse = isMens || isWomens
                || targetName.Equals("BathHouse_Entry", StringComparison.OrdinalIgnoreCase)
                || targetName.Equals("BathHouse_Pool", StringComparison.OrdinalIgnoreCase);
            if (!isRailroad && !isBathHouse)
                return null;
            if (railroadBlocked)
                return isRailroad
                    ? "通往铁路（Railroad）的山体滑坡还没清开，需要等到第一年夏季第 3 天地震后才会开放"
                    : $"去温泉/澡堂（{targetName}）要经过铁路（Railroad），但山体滑坡还没清开，需要等到第一年夏季第 3 天地震后才会开放";
            if ((isMens && !isMale) || (isWomens && isMale))
                return "澡堂更衣室按角色性别区分，无法进入异性更衣室。直接 travel_to BathHouse_Pool（或 travel_to 温泉）会自动走对应更衣室";
            return null;
        }

        internal enum JojaBuildingState
        {
            /// <summary>正常营业。</summary>
            Open,
            /// <summary>社区中心完成后倒闭封门（Town.showDestroyedJoja），尚未经历雷雨劈开。</summary>
            BoardedUp,
            /// <summary>雷雨劈开大门（Town.crackOpenAbandonedJojaMartDoor），可进入废弃的 Joja 超市。</summary>
            AbandonedOpen,
            /// <summary>社区中心路线完成失踪收集包后改建为电影院（Town-Theater）。</summary>
            MovieTheater
        }

        /// <summary>对照 Town.MakeMapModifications 判断小镇原 Joja 超市建筑当前所处阶段。</summary>
        internal static JojaBuildingState GetJojaBuildingState(
            bool ccCeremonySeen, bool abandonedAccessible, bool hasMovieTheater, bool isJojaTheater)
        {
            if (hasMovieTheater && !isJojaTheater)
                return JojaBuildingState.MovieTheater;
            if (!ccCeremonySeen)
                return JojaBuildingState.Open;
            return abandonedAccessible ? JojaBuildingState.AbandonedOpen : JojaBuildingState.BoardedUp;
        }

        internal static JojaBuildingState CurrentJojaBuildingState() =>
            GetJojaBuildingState(
                ccCeremonySeen: Utility.HasAnyPlayerSeenEvent("191393"),
                abandonedAccessible: Utility.doesMasterPlayerHaveMailReceivedButNotMailForTomorrow("abandonedJojaMartAccessible"),
                hasMovieTheater: Utility.doesMasterPlayerHaveMailReceivedButNotMailForTomorrow("ccMovieTheater"),
                isJojaTheater: Utility.doesMasterPlayerHaveMailReceivedButNotMailForTomorrow("ccMovieTheaterJoja"));

        /// <summary>
        /// 小镇 Joja 超市倒闭后，门格 (95,50)/(96,50) 的 Buildings 层仍残留原始 Action "LockedDoorWarp 13 29 JojaMart 900 2300"，
        /// 实际交互由 Town.checkAction 按瓦片号拦截：雷雨劈开（2000-2033）传送至 AbandonedJojaMart（无营业时间限制），
        /// 未劈开（1913-1946）仅弹倒闭告示。若不改写/过滤该出口，寻路会误把门当作 JojaMart 并在进门落入 AbandonedJojaMart 后反复进出死循环。
        /// </summary>
        internal static Exit AdjustTownJojaExit(Exit e, JojaBuildingState state, bool hasAbandonedLocation)
        {
            if (e == null || !string.Equals(e.Target, "JojaMart", StringComparison.OrdinalIgnoreCase))
                return e;
            return state switch
            {
                JojaBuildingState.Open => e,
                JojaBuildingState.AbandonedOpen => hasAbandonedLocation
                    ? new Exit
                    {
                        Kind = ExitKind.Door,
                        Tile = e.Tile,
                        Target = "AbandonedJojaMart",
                        TargetTile = new Point(9, 13),
                        Note = "（废弃的 Joja 超市）"
                    }
                    : null,
                _ => null
            };
        }

        /// <summary>目标为 JojaMart 或 AbandonedJojaMart 且当前状态不可进入时，返回明确原因与替代目标；可进入返回 null。</summary>
        internal static string JojaMartBlockedReason(string targetName, JojaBuildingState state)
        {
            if (string.Equals(targetName, "JojaMart", StringComparison.OrdinalIgnoreCase))
            {
                return state switch
                {
                    JojaBuildingState.Open => null,
                    JojaBuildingState.BoardedUp => "社区中心修好后 Joja 超市已经倒闭且大门封死，无法进入（等以后经历下雨/雷雨夜晚劈开大门后才能进废弃的 Joja 超市 AbandonedJojaMart）",
                    JojaBuildingState.AbandonedOpen => "社区中心修好后 Joja 超市已经倒闭，现在里面是废弃的 Joja 超市（AbandonedJojaMart，含失踪收集包）。要进去请用 travel_to AbandonedJojaMart",
                    JojaBuildingState.MovieTheater => "社区中心修好后 Joja 超市已经倒闭并改建成了电影院（MovieTheater），无法再进 JojaMart。要去电影院请用 travel_to MovieTheater",
                    _ => null
                };
            }
            if (string.Equals(targetName, "AbandonedJojaMart", StringComparison.OrdinalIgnoreCase))
            {
                return state switch
                {
                    JojaBuildingState.AbandonedOpen => null,
                    JojaBuildingState.Open => "Joja 超市尚未倒闭（社区中心未完成），废弃的 Joja 超市（AbandonedJojaMart）还未开放",
                    JojaBuildingState.BoardedUp => "废弃的 Joja 超市大门目前还封着，要等社区中心完成后经历一次下雨/雷雨夜晚劈开大门才能进入",
                    JojaBuildingState.MovieTheater => "废弃的 Joja 超市已经改建成了电影院（MovieTheater），请用 travel_to MovieTheater",
                    _ => null
                };
            }
            return null;
        }

        private static List<Exit> GetTileExits(GameLocation loc)
        {
            string key = loc.NameOrUniqueName;
            var west = loc as StardewValley.Locations.IslandWest;
            bool westRestored = west != null && IslandHouseRestored(west);
            if (TileExitCache.TryGetValue(key, out var cached)
                && !(westRestored && !cached.Any(e => e.Target == "IslandFarmHouse")))
                return cached;
            // 农工手里的岛西是旧数据时，地图上还没有小屋的门：按原版修好小屋的样子把地图补上（只改本地地图，进岛西时会换成主机同步来的）
            if (westRestored && !west.farmhouseRestored.Value && west.Map != null)
                west.ApplyFarmHouseRestore();

            var list = new List<Exit>();
            int w = Pathfinder.MapWidth(loc), h = Pathfinder.MapHeight(loc);
            for (int x = 0; x < w; x++)
            {
                for (int y = 0; y < h; y++)
                {
                    string action = loc.doesTileHaveProperty(x, y, "Action", "Buildings");
                    if (!string.IsNullOrEmpty(action))
                    {
                        if (action.StartsWith("MinecartTransport"))
                            list.AddRange(MinecartExits(action, x, y));
                        var e = ParseDoorAction(action, x, y);
                        if (e != null)
                            list.Add(e);
                    }

                    // 姜岛西边齐先生核桃房的门：也没有 Action，按图块编号 1470 认（IslandWest.checkAction，找到 100 个金核桃才开）
                    if (loc is StardewValley.Locations.IslandWest && loc.getTileIndexAt(x, y, "Buildings", "untitled tile sheet") == 1470
                        && Game1.getLocationFromName("QiNutRoom") != null)
                    {
                        list.Add(new Exit { Kind = ExitKind.Door, Tile = new Point(x, y), Target = "QiNutRoom", TargetTile = new Point(7, 8),
                            Note = "（齐先生的核桃房，一共找到 100 个金核桃才开）" });
                    }

                    // 巴士站的售票机没有 Action 属性，游戏是按图块编号 1057 认的（BusStop.checkAction）
                    if (loc is StardewValley.Locations.BusStop && loc.getTileIndexAt(x, y, "Buildings") == 1057
                        && Game1.getLocationFromName("Desert") != null)
                    {
                        list.Add(new Exit { Kind = ExitKind.Bus, Tile = new Point(x, y), Target = "Desert",
                            Note = "（售票机，坐巴士去沙漠，车票 500g；帕姆站到驾驶位才发车：她 10:00 左右从家出发，大约 10:30 到 17:00 在站台）" });
                    }

                    string touch = loc.doesTileHaveProperty(x, y, "TouchAction", "Back");
                    if (!string.IsNullOrEmpty(touch) && ParseTouchWarp(touch, x, y) is Exit touchExit)
                        list.Add(touchExit);
                }
            }
            TileExitCache[key] = list;
            return list;
        }

        internal static Exit ParseTouchWarp(string touch, int x, int y, Func<string, bool> locationExists = null)
        {
            if (string.IsNullOrWhiteSpace(touch))
                return null;
            locationExists ??= name => Game1.getLocationFromName(name) != null;
            var parts = touch.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return null;
            string verb = parts[0];
            // 沙漠里停着的巴士：走到车门那一格就问“是否返回星露谷”
            if (verb.Equals("DesertBus", StringComparison.OrdinalIgnoreCase) && locationExists("BusStop"))
                return new Exit { Kind = ExitKind.Bus, Tile = new Point(x, y), Target = "BusStop", IsTouch = true, Note = "（坐巴士回巴士站，免费）" };
            // 姜岛南边码头的船：走上去问“要不要回去”，坐船回威利的船坞（免费）
            if (verb.Equals("LeaveIsland", StringComparison.OrdinalIgnoreCase) && locationExists("BoatTunnel"))
                return new Exit { Kind = ExitKind.Bus, Tile = new Point(x, y), Target = "BoatTunnel", IsTouch = true, Note = "（坐威利的船回鹈鹕镇，免费）" };
            // Warp / MagicWarp / SVE 的 LoadMap <地点> <x> <y> [朝向]
            if (parts.Length >= 4
                && (verb.Equals("Warp", StringComparison.OrdinalIgnoreCase)
                    || verb.Equals("MagicWarp", StringComparison.OrdinalIgnoreCase)
                    || verb.Equals("LoadMap", StringComparison.OrdinalIgnoreCase))
                && !ModSupport.IsWarpRoom(parts[1])
                && locationExists(parts[1])
                && int.TryParse(parts[2], out int tx) && int.TryParse(parts[3], out int ty))
            {
                return new Exit { Kind = ExitKind.Warp, Tile = new Point(x, y), Target = parts[1], TargetTile = new Point(tx, ty), IsTouch = true };
            }
            return null;
        }

        internal static Exit ParseDoorAction(string action, int x, int y, Func<string, bool> locationExists = null)
        {
            var p = action.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0)
                return null;
            locationExists ??= name => Game1.getLocationFromName(name) != null;
            switch (p[0])
            {
                case "Warp":
                case "LockedDoorWarp":
                case "WarpMensLocker":
                case "WarpWomensLocker":
                    if (p.Length >= 4 && !ModSupport.IsWarpRoom(p[3]) && locationExists(p[3])
                        && int.TryParse(p[1], out int tx) && int.TryParse(p[2], out int ty))
                    {
                        string note = "";
                        if (p[0] == "LockedDoorWarp" && p.Length >= 6)
                            note = $"（营业 {p[4]}-{p[5]}）";
                        var exit = new Exit
                        {
                            Kind = ExitKind.Door,
                            Tile = new Point(x, y),
                            Target = p[3],
                            TargetTile = new Point(tx, ty),
                            Note = note,
                            MaleOnly = p[0] == "WarpMensLocker" ? true : p[0] == "WarpWomensLocker" ? false : null
                        };
                        if (p[0] == "LockedDoorWarp" && p.Length >= 6 && int.TryParse(p[4], out int open) && int.TryParse(p[5], out int close))
                        {
                            exit.OpenTime = open;
                            exit.CloseTime = close;
                        }
                        // LockedDoorWarp x y 地点 开门 关门 [NPC 好感点数]
                        if (p[0] == "LockedDoorWarp" && p.Length >= 8 && int.TryParse(p[7], out int points) && points > 0)
                        {
                            exit.FriendNpc = p[6];
                            exit.FriendPoints = points;
                            exit.Note += $"（要和 {p[6]} 有 {points / 250} 心好感）";
                        }
                        return exit;
                    }
                    break;
                case "MagicWarp":
                    if (p.Length >= 4 && !ModSupport.IsWarpRoom(p[1]) && locationExists(p[1])
                        && int.TryParse(p[2], out int mtx) && int.TryParse(p[3], out int mty))
                        return new Exit { Kind = ExitKind.Door, Tile = new Point(x, y), Target = p[1], TargetTile = new Point(mtx, mty) };
                    break;
                case "EnterSewer" when locationExists("Sewer"):
                    return new Exit { Kind = ExitKind.Door, Tile = new Point(x, y), Target = "Sewer", TargetTile = new Point(16, 11), Note = "（下水道，需要生锈的钥匙）" };
                case "WarpCommunityCenter":
                    return new Exit { Kind = ExitKind.Door, Tile = new Point(x, y), Target = "CommunityCenter" };
                // 皮埃尔家通往卡洛琳阳光房的门（GameLocation.performAction，和卡洛琳 2 心以上才开）
                case "Warp_Sunroom_Door" when locationExists("Sunroom"):
                    return new Exit { Kind = ExitKind.Door, Tile = new Point(x, y), Target = "Sunroom", TargetTile = new Point(5, 13),
                        FriendNpc = "Caroline", FriendPoints = 500, Note = "（卡洛琳的阳光房，要和卡洛琳有 2 心好感）" };
                // 威利鱼店里通往后屋船坞的门（FishShop.performAction，收到邀请信才开）
                case "WarpBoatTunnel" when locationExists("BoatTunnel"):
                    return new Exit { Kind = ExitKind.Door, Tile = new Point(x, y), Target = "BoatTunnel", TargetTile = new Point(6, 12), Note = "（威利的船坞）" };
                // 船坞的售票机：买票坐船去姜岛（BoatTunnel.checkAction，船修好以后）
                case "BoatTicket" when locationExists("IslandSouth"):
                    return new Exit { Kind = ExitKind.Bus, Tile = new Point(x, y), Target = "IslandSouth", Note = "（售票机，坐威利的船去姜岛，船票 1000g）" };
            }
            return null;
        }

        /// <summary>从当前地点到目标地点的一串出口（BFS，最多 12 跳）。</summary>
        /// <summary>一个出口的标识：Get 每次可能给新对象，不能直接比较对象。</summary>
        /// <summary>矿车站（Action: MinecartTransport [线路] [本站 Id]）能去的每一站，各算一个出口。开没开通在 Get 里每次现查。</summary>
        private static IEnumerable<Exit> MinecartExits(string action, int x, int y)
        {
            var parts = action.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string networkId = parts.Length > 1 ? parts[1] : "Default";
            string exclude = parts.Length > 2 ? parts[2] : null;
            Dictionary<string, StardewValley.GameData.Minecarts.MinecartNetworkData> data;
            try
            {
                data = DataLoader.Minecarts(Game1.content);
            }
            catch
            {
                yield break;
            }
            if (!data.TryGetValue(networkId, out var network) || network?.Destinations == null)
                yield break;
            foreach (var d in network.Destinations)
            {
                if (d == null || string.IsNullOrWhiteSpace(d.TargetLocation) || d.Id.Equals(exclude, StringComparison.OrdinalIgnoreCase)
                    || Game1.getLocationFromName(d.TargetLocation) == null)
                    continue;
                yield return new Exit
                {
                    Kind = ExitKind.Minecart, Tile = new Point(x, y), Target = d.TargetLocation, TargetTile = d.TargetTile,
                    Minecart = d, MinecartUnlock = network.UnlockCondition,
                    Note = d.Price > 0 ? $"（坐矿车，{d.Price}g）" : "（坐矿车，免费）"
                };
            }
        }

        /// <summary>矿车现在能不能坐：线路开通了（锅炉房收集包/Joja 矿车项目）、这一站的条件满足、钱够。骑着马的话坐之前先下马（马留在原地，第二天自己回家）。</summary>
        public static bool MinecartUsable(GameLocation loc, Exit e) =>
            e.Minecart != null
            && GameStateQuery.CheckConditions(e.MinecartUnlock, loc) && GameStateQuery.CheckConditions(e.Minecart.Condition, loc)
            && Game1.player.Money >= e.Minecart.Price && !e.Target.Equals(loc.NameOrUniqueName, StringComparison.OrdinalIgnoreCase);

        public static string ExitKey(string fromName, Exit e) => $"{fromName}>{e.Target}@{e.Tile.X},{e.Tile.Y}";

        /// <summary>
        /// 地图里被悬崖、水或锁住的室内门隔开、互不相通的区域编号（大多数地图只有一块，都是 1；无法计算时退回 0）。
        /// 动态按静态地图地形做连通分量计算（不因农场/树林上临时长出的杂草树枝误切），同时兼容原版和 SVE 重绘/新增的多分区地图
        /// （如 Backwoods、Railroad、Custom_ForestWest、Custom_Highlands 等）。
        /// </summary>
        public static int Area(string locationName, Point tile)
        {
            if (string.IsNullOrWhiteSpace(locationName))
                return 0;
            GameLocation loc = null;
            try
            {
                loc = Game1.getLocationFromName(locationName);
            }
            catch
            {
                // 离线测试没有 Game1.locations
            }
            return Area(loc, tile);
        }

        private static int Area(GameLocation loc, Point tile)
        {
            if (loc?.Map == null)
                return 0;
            var grid = GetAreaGrid(loc);
            if (grid == null)
                return 0;
            return AreaFromGrid(grid, grid.GetLength(0), grid.GetLength(1), tile);
        }

        /// <summary>判断同一张地图上的两个格子是否属于同一个静态可通行区域（无法分块时视为同一区域）。</summary>
        public static bool IsSameArea(GameLocation loc, Point a, Point b)
        {
            if (loc?.Map == null)
                return true;
            int areaA = Area(loc, a);
            int areaB = Area(loc, b);
            return IsTargetAreaMatch(areaA, areaB);
        }

        /// <summary>纯逻辑：判断跨图到达的区域编号是否匹配目的地目标格所在区域（任一方为 0 表示未分块，均放行）。</summary>
        internal static bool IsTargetAreaMatch(int nextArea, int targetArea) =>
            targetArea == 0 || nextArea == 0 || nextArea == targetArea;

        private static int[,] GetAreaGrid(GameLocation loc)
        {
            string key = loc.NameOrUniqueName;
            long doorMask = ComputeDoorMask(loc, key);
            var volcano = loc as VolcanoDungeon;
            int gateCount = volcano?.dwarfGates.Count ?? 0;
            if (AreaCache.TryGetValue(key, out var cached) && cached.Map == loc.Map
                && cached.DoorMask == doorMask && cached.GateCount == gateCount)
                return cached.Grid;
            int w = Pathfinder.MapWidth(loc), h = Pathfinder.MapHeight(loc);
            if (w <= 0 || h <= 0)
                return null;
            // 机关门能踩开，岩浆能浇冷。区域规划允许经过它们，实际通行由 TakeExit 寻路处理。
            var gateTiles = volcano?.dwarfGates.Select(g => g.tilePosition.Value + new Point(0, 1)).ToHashSet();
            var grid = ComputeComponents(w, h, (x, y) => gateTiles?.Contains(new Point(x, y)) == true
                || (volcano is { level.Value: not 5, waterTiles: not null } && volcano.waterTiles[x, y])
                || StaticTerrainPassable(loc, x, y));
            AreaCache[key] = (loc.Map, grid, doorMask, gateCount);
            return grid;
        }

        /// <summary>
        /// 计算室内门的可开状态掩码：既支持未进过室内（loc.interiorDoors 尚未填充、只从地图属性 Doors 读取）的情况，
        /// 又能让有室内门的地图同样命中缓存，且在好感/解锁条件变化时自动失效重算。
        /// </summary>
        private static long ComputeDoorMask(GameLocation loc, string key)
        {
            if (loc.isOutdoors.Value)
            {
                // 户外地图的动态通行变化（女巫雕像解除、姜岛北桥/洞口、沙滩东桥）：纳入缓存键，避免当天解锁后仍命中旧的连通分量缓存
                return loc switch
                {
                    StardewValley.Locations.Railroad rr =>
                        ((rr.witchStatueGone.Value || Game1.MasterPlayer?.mailReceived.Contains("witchStatueGone") == true) ? 1L : 0L)
                        | (rr.getTileIndexAt(54, 35, "Buildings", "untitled tile sheet") != 287 ? 2L : 0L),
                    StardewValley.Locations.IslandNorth inorth =>
                        (inorth.bridgeFixed.Value ? 1L : 0L) | (inorth.caveOpened.Value ? 2L : 0L),
                    StardewValley.Locations.Beach beach =>
                        beach.bridgeFixed.Value ? 1L : 0L,
                    _ => 0
                };
            }
            if (!DoorActionCache.TryGetValue(key, out var doors))
            {
                doors = new List<string[]>();
                var seen = new HashSet<Point>();
                foreach (var p in InteriorDoorDictionary.GetDoorTilesFromMapProperty(loc))
                {
                    if (!seen.Add(p))
                        continue;
                    if (loc.doesTileHaveProperty(p.X, p.Y, "Action", "Buildings") is { } action
                        && ArgUtility.SplitBySpace(action) is { Length: > 0 } parts
                        && parts[0] == "Door")
                        doors.Add(parts);
                }
                DoorActionCache[key] = doors;
            }
            long mask = 0;
            int n = Math.Min(doors.Count, 62);
            for (int i = 0; i < n; i++)
            {
                if (Pathfinder.CanOpenDoor(loc, doors[i]))
                    mask |= 1L << i;
            }
            return mask;
        }

        /// <summary>
        /// 只看静态地图地形（悬崖、墙、未修好的桥、水域与锁着的室内门），忽略杂草/树枝/树木/石块等动态障碍，
        /// 避免农场长满杂物时把连通的地图误切成孤岛。
        /// </summary>
        private static bool StaticTerrainPassable(GameLocation loc, int x, int y)
        {
            if (!loc.isTileOnMap(x, y))
                return false;
            var p = new Point(x, y);
            if (Pathfinder.InteriorDoor(loc, p) is { } door)
                return Pathfinder.CanOpenDoor(loc, door);
            // 未进过室内地图前 loc.interiorDoors 为空，直接按 Buildings 层 Action="Door ..." 判断室内门是否可开
            if (!loc.isOutdoors.Value
                && loc.doesTileHaveProperty(x, y, "Action", "Buildings") is { } action
                && ArgUtility.SplitBySpace(action) is { Length: > 0 } doorParts
                && doorParts[0] == "Door")
                return Pathfinder.CanOpenDoor(loc, doorParts);
            if (!loc.isTilePassable(new xTile.Dimensions.Location(x, y), Game1.viewport))
                return false;
            // 普通水域不可走，但盖在水上的桥（Buildings 层有 Passable=T）能走
            if (loc.isWaterTile(x, y) && loc.doesTileHaveProperty(x, y, "Passable", "Buildings") is not ("T" or "True"))
                return false;
            return true;
        }

        /// <summary>计算二维网格的四邻域连通分量（可走格从 1 开始编号，不可走格为 0）。纯算法，供离线单测直接验证。</summary>
        internal static int[,] ComputeComponents(int width, int height, Func<int, int, bool> passable)
        {
            var grid = new int[width, height];
            var queue = new Queue<Point>();
            int nextId = 0;
            for (int x = 0; x < width; x++)
            {
                for (int y = 0; y < height; y++)
                {
                    if (grid[x, y] != 0 || !passable(x, y))
                        continue;
                    nextId++;
                    grid[x, y] = nextId;
                    queue.Enqueue(new Point(x, y));
                    while (queue.Count > 0)
                    {
                        var cur = queue.Dequeue();
                        foreach (var d in Pathfinder.Dirs)
                        {
                            int nx = cur.X + d.X, ny = cur.Y + d.Y;
                            if (nx >= 0 && ny >= 0 && nx < width && ny < height && grid[nx, ny] == 0 && passable(nx, ny))
                            {
                                grid[nx, ny] = nextId;
                                queue.Enqueue(new Point(nx, ny));
                            }
                        }
                    }
                }
            }
            return grid;
        }

        /// <summary>
        /// 查 tile 所在的连通分量编号；如果 tile 在地图外（边缘传送点）或本身不可站（门/下水道口），
        /// 先夹回地图内再按优先南侧的顺序找半径 2 以内最近的可站格。找不到返回 0。
        /// </summary>
        internal static int AreaFromGrid(int[,] grid, int width, int height, Point tile)
        {
            if (width <= 0 || height <= 0)
                return 0;
            int cx = Math.Clamp(tile.X, 0, width - 1);
            int cy = Math.Clamp(tile.Y, 0, height - 1);
            if (grid[cx, cy] > 0)
                return grid[cx, cy];
            // 门通常从南侧进入，先查南侧，再查其余三向及半径 2
            var probes = new[] { new Point(0, 1), new Point(0, -1), new Point(1, 0), new Point(-1, 0) };
            for (int r = 1; r <= 2; r++)
            {
                foreach (var d in probes)
                {
                    int nx = cx + d.X * r, ny = cy + d.Y * r;
                    if (nx >= 0 && ny >= 0 && nx < width && ny < height && grid[nx, ny] > 0)
                        return grid[nx, ny];
                }
            }
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (nx >= 0 && ny >= 0 && nx < width && ny < height && grid[nx, ny] > 0)
                        return grid[nx, ny];
                }
            return 0;
        }

        /// <summary>火山跨层传送的落点按 VolcanoDungeon.resetLocalState 换算。执行传送时仍使用地图原坐标。</summary>
        internal static Point RouteArrivalTile(string fromName, GameLocation destination, Point warpTile)
        {
            if (destination is not VolcanoDungeon volcano)
                return warpTile;
            if (fromName == "Caldera" && volcano.level.Value == 0)
                return new Point(44, 50);
            return warpTile.Y switch
            {
                0 => volcano.endPosition ?? Point.Zero,
                1 => volcano.startPosition ?? Point.Zero,
                -1 when fromName == "Caldera" => volcano.endPosition ?? Point.Zero,
                _ => warpTile
            };
        }

        /// <param name="avoid">这次走不通的出口（ExitKey），规划时绕开。</param>
        /// <param name="avoidLocation">路过不了的地图（比如在布置节日的小镇），除非它就是目的地。</param>
        /// <param name="allowObelisks">是否允许使用农场方尖碑（仅从 Farm / FarmHouse 出发时开启）。</param>
        /// <param name="targetTile">可选：目的地内要到达的目标格；多分区地图（如 Mine 的普通矿洞口与采石场矿洞口）据此落入正确区域。</param>
        public static List<Exit> PlanRoute(GameLocation from, string targetName, ISet<string> avoid = null, string avoidLocation = null, bool allowObelisks = false, Point? targetTile = null)
        {
            if (from.NameOrUniqueName.Equals(targetName, StringComparison.OrdinalIgnoreCase))
            {
                if (targetTile == null || from != Game1.currentLocation || Game1.player == null || IsSameArea(from, Game1.player.TilePoint, targetTile.Value))
                    return new List<Exit>();
            }
            if (allowObelisks)
            {
                var obRoute = PlanRouteCore(from, targetName, avoid, avoidLocation, includeObelisks: true, targetTile);
                var normalRoute = PlanRouteCore(from, targetName, avoid, avoidLocation, includeObelisks: false, targetTile);
                return ShouldPreferObeliskRoute(obRoute, normalRoute) ? obRoute : normalRoute;
            }
            return PlanRouteCore(from, targetName, avoid, avoidLocation, includeObelisks: false, targetTile);
        }

        private static List<Exit> PlanRouteCore(GameLocation from, string targetName, ISet<string> avoid, string avoidLocation, bool includeObelisks, Point? targetTile = null)
        {
            int targetArea = 0;
            if (targetTile is Point tt && Game1.getLocationFromName(targetName) is { } targetLoc)
                targetArea = Area(targetLoc, tt);

            // 火山的层每层都要现生成地图，别为了找路把整座火山都生成一遍：
            // 只在要去火山里某层时往上找到那层为止，人在火山里时只往下走回入口
            // 火山口（Caldera）算第 10 层，它有一条直接回第 0 层的捷径；第 0 层只有一层，总是可以走
            bool fromVolcano = StardewValley.Locations.VolcanoDungeon.IsGeneratedLevel(from.NameOrUniqueName, out int fromLevel);
            if (from is StardewValley.Locations.Caldera)
            {
                fromVolcano = true;
                fromLevel = 10;
            }
            bool toVolcano = StardewValley.Locations.VolcanoDungeon.IsGeneratedLevel(targetName, out int toLevel);
            bool VolcanoOk(string name) =>
                !StardewValley.Locations.VolcanoDungeon.IsGeneratedLevel(name, out int n)
                || n == 0 || (toVolcano && n <= toLevel) || (fromVolcano && n < fromLevel);

            // 路线图的点是“地图#区域”：同一张地图被墙隔成互不相通的几块时（见 Area），只走同一块里的出口
            string Key(string n, int area) => n + "#" + area;
            var prev = new Dictionary<string, (string, Exit)>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<(string name, int area, int depth)>();
            int startArea = from == Game1.currentLocation && Game1.player != null ? Area(from, Game1.player.TilePoint) : 0;
            queue.Enqueue((from.NameOrUniqueName, startArea, 0));
            prev[Key(from.NameOrUniqueName, startArea)] = (null, null);

            while (queue.Count > 0)
            {
                var (name, area, depth) = queue.Dequeue();
                if (depth >= 24)
                    continue;
                var loc = Game1.getLocationFromName(name);
                if (loc == null)
                    continue;
                // 好感不够进不去的门（比如玛鲁房间的侧门）不走，同一个目标通常还有正门
                // 去同一个地方有正门也有侧门（比如玛鲁房间的侧门也通科学之家）时先走正门：要好感的门排在后面
                foreach (var e in Get(loc, includeObelisks).Where(e => e.FriendshipOk(loc)).OrderBy(e => e.FriendNpc != null))
                {
                    int exitArea = Area(loc, e.Tile);
                    if (area != 0 && exitArea != 0 && exitArea != area)
                        continue;
                    if (avoid != null && avoid.Contains(ExitKey(name, e)))
                        continue;
                    if (!VolcanoOk(e.Target))
                        continue;
                    if (avoidLocation != null && e.Target.Equals(avoidLocation, StringComparison.OrdinalIgnoreCase)
                        && !e.Target.Equals(targetName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    int nextArea = 0;
                    if (e.Kind != ExitKind.BuildingDoor && (e.TargetTile != Point.Zero || VolcanoDungeon.IsGeneratedLevel(e.Target)))
                    {
                        var destination = Game1.getLocationFromName(e.Target);
                        var arrival = RouteArrivalTile(loc.Name, destination, e.TargetTile);
                        if (arrival != Point.Zero)
                            nextArea = Area(destination, arrival);
                    }
                    string next = Key(e.Target, nextArea);
                    if (prev.ContainsKey(next))
                        continue;
                    prev[next] = (Key(name, area), e);
                    if (e.Target.Equals(targetName, StringComparison.OrdinalIgnoreCase) && IsTargetAreaMatch(nextArea, targetArea))
                    {
                        var route = new List<Exit>();
                        string cur = next;
                        while (prev[cur].Item2 != null)
                        {
                            route.Add(prev[cur].Item2);
                            cur = prev[cur].Item1;
                        }
                        route.Reverse();
                        return route;
                    }
                    queue.Enqueue((e.Target, nextArea, depth + 1));
                }
            }
            return null;
        }
    }
}
