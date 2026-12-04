using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.GameData.Crops;
using StardewValley.GameData.Locations;
using StardewValley.Locations;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using xTile.Tiles;

partial class Program
{
    sealed class OfflineStandingFarmer : Farmer
    {
        public Rectangle Box;
        public override Rectangle GetBoundingBox() => Box;
    }

    static void TestPlantingResults(Type actions)
    {
        var originalGame = Game1.game1;
        var originalCrops = Game1.cropData;
        var originalLocations = Game1.locationData;
        var playerField = typeof(Game1).GetField("_player", Any);
        var originalPlayer = playerField?.GetValue(null);
        try
        {
            // 只创建内存地图和耕地。不构造游戏实例、不加载图形或存档。
            Game1.game1 = (Game1)RuntimeHelpers.GetUninitializedObject(typeof(Game1));
            Game1.cropData = new Dictionary<string, CropData>
            {
                ["472"] = new CropData { Seasons = new List<Season> { Season.Spring } },
                ["473"] = new CropData { Seasons = new List<Season> { Season.Spring }, IsRaised = true }
            };
            Game1.locationData = new Dictionary<string, LocationData>
            {
                ["IslandWest"] = new LocationData { CanPlantHere = true },
                ["PlantingTestFarm"] = new LocationData { CanPlantHere = true },
                ["PlantingTestRoom"] = new LocationData { CanPlantHere = false }
            };

            var find = actions.GetMethod("FindPlantableTiles", Any);
            var place = actions.GetMethod("TryPlaceOnSoil", Any);
            var summary = actions.GetMethod("FormatPlantSummary", Any);
            var till = actions.GetMethod("TillSiteAllowed", Any);
            List<Point> Find(GameLocation loc, string id, bool fertilizer, out string rejection)
            {
                object[] args = { loc, id, fertilizer, (Func<Vector2, bool>)(_ => true), null };
                var tiles = (List<Point>)find.Invoke(null, args);
                rejection = (string)args[4];
                return tiles;
            }
            string Try(GameLocation loc, Point tile, string id, bool fertilizer, Func<bool> attempt, bool allowGardenPot = false) =>
                (string)place.Invoke(null, new object[] { loc, tile, id, fertilizer, attempt, allowGardenPot });
            string Summary(int done, int stock, List<Point> tiles, bool fertilizer) =>
                (string)summary.Invoke(null, new object[] { done, fertilizer ? "肥料" : "防风草种子", stock, tiles, 0, 0, 0, fertilizer });

            var island = new IslandWest { Map = MakeLocation("IslandWest", true, 5, 3).Map };
            island.name.Value = "IslandWest";
            island.isOutdoors.Value = true;
            island.Map.Properties["SeasonOverride"] = "spring";
            Game1.game1.instanceGameLocation = island;
            var sand = new Point(1, 1);
            var field1 = new Point(2, 1);
            var field2 = new Point(3, 1);
            var back = island.Map.GetLayer("Back");
            var farmSheet = new TileSheet("untitled tile sheet2", island.Map, "farm",
                new xTile.Dimensions.Size(1, 1), new xTile.Dimensions.Size(16, 16));
            island.Map.AddTileSheet(farmSheet);
            foreach (var tile in new[] { field1, field2 })
                back.Tiles[tile.X, tile.Y] = new StaticTile(back, farmSheet, BlendMode.Alpha, 0);
            foreach (var tile in new[] { sand, field1, field2 })
            {
                back.Tiles[tile.X, tile.Y].Properties["Diggable"] = "T";
                island.terrainFeatures.Add(tile.ToVector2(), new HoeDirt());
            }
            HoeDirt Soil(GameLocation loc, Point tile) => (HoeDirt)loc.terrainFeatures[tile.ToVector2()];

            var candidates = Find(island, "472", false, out string rejection);
            Check(candidates.ToHashSet().SetEquals(new[] { field1, field2 }) && rejection.Contains("姜岛"),
                "姜岛播种候选只含可种空耕地，能锄不能种的格子给出原因");
            Check(!(bool)till.Invoke(null, new object[] { island, sand, false })
                && (bool)till.Invoke(null, new object[] { island, sand, true })
                && (bool)till.Invoke(null, new object[] { island, field1, false }),
                "姜岛默认开田跳过沙地，force 可开沙地，农田正常可开");
            bool attempted = false;
            string denied = Try(island, sand, "472", false, () => attempted = true);
            Check(denied?.Contains("姜岛") == true && !attempted && Soil(island, sand).crop == null,
                "直接放种子也在调用原版放置前拒绝姜岛沙地");

            int seeds = 2;
            int planted = candidates.Count(t => Try(island, t, "472", false, () =>
            {
                // 两次原版都报告 true，但只在一格产生作物并消耗种子。
                if (t == field1)
                {
                    Soil(island, t).crop = new Crop();
                    seeds--;
                }
                return true;
            }) == null);
            string plantSummary = Summary(planted, seeds, Find(island, "472", false, out _), false);
            Check(planted == 1 && Soil(island, field1).crop != null && Soil(island, field2).crop == null
                && plantSummary.Contains("种下了 1 格") && plantSummary.Contains("剩余种子 1 颗")
                && plantSummary.Contains("剩余空耕地 1 格") && plantSummary.Contains("x1=3,y1=1"),
                "种子计数、背包余额与剩余范围只反映实际结果");
            Check(Try(island, field1, "472", false, () => attempted = true)?.Contains("已有作物") == true && !attempted,
                "目标格已有作物时不会把已有作物算作本次落种");

            const string fertilizerId = "(O)368";
            int fertilizer = 2;
            var fertilizerCandidates = Find(island, fertilizerId, true, out _);
            int fertilized = fertilizerCandidates.Count(t => Try(island, t, fertilizerId, true, () =>
            {
                if (t == field2)
                {
                    Soil(island, t).fertilizer.Value = fertilizerId;
                    fertilizer--;
                }
                return true;
            }) == null);
            string fertilizerSummary = Summary(fertilized, fertilizer, Find(island, fertilizerId, true, out _), true);
            Check(fertilizerCandidates.ToHashSet().SetEquals(new[] { sand, field2 })
                && fertilized == 1 && Soil(island, field2).HasFertilizer() && !Soil(island, sand).HasFertilizer()
                && fertilizerSummary.Contains("施肥了 1 格") && fertilizerSummary.Contains("剩余肥料 1 份")
                && fertilizerSummary.Contains("剩余可施肥空耕地 1 格")
                && Try(island, field2, fertilizerId, true, () => attempted = true)?.Contains("已施过肥") == true && !attempted,
                "肥料沿用原版施肥条件，原版报告 true 但未施肥或已经施过的格子均不计成功");

            var farm = MakeLocation("PlantingTestFarm", true, 3, 3);
            farm.IsFarm = true;
            farm.Map.Properties["SeasonOverride"] = "spring";
            Game1.game1.instanceGameLocation = farm;
            farm.terrainFeatures.Add(field1.ToVector2(), new HoeDirt());
            var standingPlayer = (OfflineStandingFarmer)RuntimeHelpers.GetUninitializedObject(typeof(OfflineStandingFarmer));
            standingPlayer.Box = new Rectangle(field1.X * 64 + 8, field1.Y * 64 + 16, 48, 32);
            playerField?.SetValue(null, standingPlayer);
            Check(!Soil(farm, field1).canPlantThisSeedHere("473")
                && Find(farm, "473", false, out _).SequenceEqual(new[] { field1 }),
                "棚架作物在玩家正站在目标格上时仍算候选格，不被走位前预检漏掉");
            Check(Soil(farm, field1).canPlantThisSeedHere("472")
                && Find(farm, "472", false, out _).SequenceEqual(new[] { field1 }),
                "非棚架作物在玩家站着时候选行为不受影响");
            standingPlayer.Box = new Rectangle((field1.X - 1) * 64 + 8, field1.Y * 64 + 16, 48, 32);
            Check(Soil(farm, field1).canPlantThisSeedHere("473"),
                "玩家走到旁边后棚架作物通过原版完整检查");
            var fallFarm = MakeLocation("PlantingTestFarm", true, 3, 3);
            fallFarm.IsFarm = true;
            fallFarm.Map.Properties["SeasonOverride"] = "fall";
            fallFarm.terrainFeatures.Add(field1.ToVector2(), new HoeDirt());
            Game1.game1.instanceGameLocation = fallFarm;
            Check(Find(fallFarm, "473", false, out _).Count == 0 && Find(fallFarm, "472", false, out _).Count == 0,
                "反季的棚架作物和非棚架作物仍会被候选筛选拒绝");
            Game1.game1.instanceGameLocation = farm;
            Check(Find(farm, "472", false, out _).SequenceEqual(new[] { field1 })
                && Try(farm, field1, "472", false, () =>
                {
                    Soil(farm, field1).crop = new Crop();
                    return true;
                }) == null
                && Find(farm, "472", false, out _).Count == 0,
                "普通农场当季种子可种，落种后从空耕地中移除");

            var room = MakeLocation("PlantingTestRoom", false, 4, 3);
            room.Map.Properties["SeasonOverride"] = "spring";
            Game1.game1.instanceGameLocation = room;
            var potTile = new Point(1, 1);
            var potSoil = new HoeDirt();
            var pot = new IndoorPot();
            pot.hoeDirt.Value = potSoil;
            room.objects.Add(potTile.ToVector2(), pot);
            // 即使盆下碰巧存在旧耕地，自动播种也应把这格视为已占用。
            room.terrainFeatures.Add(potTile.ToVector2(), new HoeDirt());
            Check(!room.CanPlantSeedsHere("472", potTile.X, potTile.Y, isGardenPot: false, out _)
                && Find(room, "472", false, out _).Count == 0 && Find(room, fertilizerId, true, out _).Count == 0,
                "室内花盆所在格禁止地面播种，批量播种和施肥自动找位跳过花盆");

            string Pot(string id, bool fertilizer, Func<bool> attempt) =>
                Try(room, potTile, id, fertilizer, attempt, allowGardenPot: true);
            Check(Pot("472", false, () => true)?.Contains("没有种下") == true
                && Pot("472", false, () =>
                {
                    potSoil.crop = new Crop();
                    return true;
                }) == null
                && potSoil.crop != null && Soil(room, potTile).crop == null,
                "显式房内花盆播种通过检查，按盆土作物变化确认成功");
            Check(Pot("472", false, () => attempted = true)?.Contains("花盆里已有作物") == true && !attempted,
                "花盆已有作物时拒绝再次播种");
            Check(Pot(fertilizerId, true, () => true)?.Contains("没有施上") == true
                && Pot(fertilizerId, true, () =>
                {
                    potSoil.fertilizer.Value = fertilizerId;
                    return true;
                }) == null
                && potSoil.HasFertilizer() && !Soil(room, potTile).HasFertilizer(),
                "允许给花盆里未发芽的作物施初级肥料，并按盆土变化确认成功");
            Check(Pot(fertilizerId, true, () => attempted = true)?.Contains("已施过肥") == true && !attempted,
                "花盆已施过肥时拒绝再次施肥");
            Check(Pot("(O)465", true, () => attempted = true)?.Contains("不能覆盖") == true && !attempted,
                "已有其他肥料时明确提示不能覆盖");
            potSoil.fertilizer.Value = null;
            potSoil.crop.currentPhase.Value = 1;
            Check(Pot(fertilizerId, true, () => attempted = true)?.Contains("作物已发芽") == true && !attempted,
                "花盆作物发芽后拒绝初级肥料");
            Check(Pot("(O)465", true, () => { potSoil.fertilizer.Value = "(O)465"; return true; }) == null
                && potSoil.HasFertilizer(),
                "1.6 规则：发芽后无肥的作物允许补施生长激素");
            potSoil.fertilizer.Value = null;
            Check(Pot("(O)919", true, () => { potSoil.fertilizer.Value = "(O)919"; return true; }) == null
                && potSoil.HasFertilizer(),
                "1.6 规则：发芽后无肥的作物允许补施顶级肥料");
            potSoil.fertilizer.Value = null;
            Check(Pot("(O)370", true, () => { potSoil.fertilizer.Value = "(O)370"; return true; }) == null
                && potSoil.HasFertilizer(),
                "1.6 规则：发芽后无肥的作物允许补施保湿土壤");
            potSoil.fertilizer.Value = null;
            potSoil.crop = null;
            pot.bush.Value = new Bush();
            Check(Pot("472", false, () => attempted = true)?.Contains("已有灌木") == true
                && Pot(fertilizerId, true, () => attempted = true)?.Contains("已有灌木") == true && !attempted,
                "花盆里的灌木占用盆土，拒绝种子和肥料");

            var occupied = new Point(2, 1);
            room.objects.Add(occupied.ToVector2(), new OfflineNamedObject { ItemId = "388", Name = "Wood" });
            room.terrainFeatures.Add(occupied.ToVector2(), new HoeDirt());
            Check(Try(room, occupied, "472", false, () => attempted = true, allowGardenPot: true)?.Contains("这格已有") == true
                && Try(room, occupied, fertilizerId, true, () => attempted = true, allowGardenPot: true)?.Contains("这格已有") == true
                && !attempted, "地面其他物件仍拦截显式播种和施肥");
        }
        finally
        {
            playerField?.SetValue(null, originalPlayer);
            Game1.game1 = originalGame;
            Game1.cropData = originalCrops;
            Game1.locationData = originalLocations;
        }
    }
}
