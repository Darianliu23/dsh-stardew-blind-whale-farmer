using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        internal const string HeaterId = "(BC)104";
        private const string HeaterPurchaseHint = "背包里没有取暖器。到玛妮牧场用 open_shop shop_id=AnimalShop、buy item=Heater；原版售价 2000g。";

        private static bool IsHeaterName(string spec) => !string.IsNullOrWhiteSpace(spec)
            && (spec.Trim().Equals("Heater", StringComparison.OrdinalIgnoreCase) || spec.Trim() == HeaterId
                || spec.Trim() == Util.ObjectName(HeaterId) || spec.Trim() is "取暖器" or "加热器");

        private static bool HasHeater(GameLocation loc) => loc.numberOfObjectsWithName("Heater") > 0;

        private static int FindHeaterIndex()
        {
            for (int i = 0; i < Player.Items.Count; i++)
                if (Player.Items[i]?.QualifiedItemId == HeaterId)
                    return i;
            return -1;
        }

        internal static string WinterHeaterHint()
        {
            var missing = AnimalBuildings(includeEmpty: true).Where(h => !HasHeater(h.house))
                .Select(h => h.house.NameOrUniqueName).ToArray();
            return missing.Length == 0 ? null : $"冬季有 {missing.Length} 栋鸡舍/畜棚缺取暖器（{string.Join("、", missing.Take(4))}）。"
                + "每栋放一台，place_item item=Heater building=室内地图名；没带就去玛妮牧场买。";
        }

        internal static bool IsProtectedHeaterTile(Point tile, IEnumerable<Point> troughs, IEnumerable<Point> doors) =>
            troughs.Any(t => Util.Manhattan(tile, t) <= 1)
                || doors.Any(d => Math.Max(Math.Abs(tile.X - d.X), Math.Abs(tile.Y - d.Y)) <= 1);

        private static Func<Point, bool> HeaterPlacementCheck(GameLocation house, Item item)
        {
            var start = Player.TilePoint;
            var troughs = TroughTiles(house);
            var doors = house.warps.SelectMany(warp => new[] { new Point(warp.X, warp.Y), new Point(warp.X, warp.Y - 1) }).ToArray();
            house.TryGetMapPropertyAs("ProduceArea", out Rectangle produceArea);
            var passable = new Dictionary<Point, bool>();
            var reachable = ReachableTiles(house, start, null, passable);
            var fixtures = house.objects.Pairs.Select(p => new Point((int)p.Key.X, (int)p.Key.Y)).ToArray();
            return tile =>
            {
                if (tile == start || !reachable.Contains(tile) || IsProtectedHeaterTile(tile, troughs, doors)
                    || produceArea.Contains(tile) || house.doesTileHaveProperty(tile.X, tile.Y, "TouchAction", "Back") != null
                    || house.doesTileHaveProperty(tile.X, tile.Y, "Action", "Buildings") != null
                    || PlaceableProblem(house, item, tile) != null
                    || house.animals.Values.Any(a => a.GetBoundingBox().Intersects(new Rectangle(tile.X * 64, tile.Y * 64, 64, 64))))
                    return false;
                var after = ReachableTiles(house, start, tile, passable);
                if (after.Count != reachable.Count - 1 || BlockageProblem(house, tile, passable, reachable, start) != null)
                    return false;
                return fixtures.All(f => !Adjacent(f).Any(reachable.Contains) || Adjacent(f).Any(after.Contains));
            };
        }

        private static IEnumerable<Point> Adjacent(Point tile) =>
            Pathfinder.Dirs.Select(d => new Point(tile.X + d.X, tile.Y + d.Y));

        private IEnumerable<object> PlaceAnimalHeater(string itemSpec, string building, Point? requested)
        {
            bool byName = IsHeaterName(itemSpec);
            int idx = byName ? FindHeaterIndex() : Util.FindItemIndex(itemSpec, i => i.QualifiedItemId == HeaterId);
            if (!byName && idx < 0)
            {
                yield return ActionResult.Fail("building 参数用于放取暖器，请传 item=Heater 或背包里的取暖器序号");
                yield break;
            }
            var houses = AnimalBuildings(includeEmpty: true);
            var target = building == null ? Loc as AnimalHouse
                : houses.FirstOrDefault(h => h.house.NameOrUniqueName.Equals(building.Trim(), StringComparison.OrdinalIgnoreCase)).house;
            if (target == null)
            {
                string known = string.Join("、", houses.Select(h => h.house.NameOrUniqueName));
                yield return ActionResult.Fail(known.Length == 0 ? "农场还没有可进入的鸡舍或畜棚" : $"找不到指定的鸡舍或畜棚。building 可填：{known}");
                yield break;
            }
            string map = target.NameOrUniqueName;
            if (HasHeater(target))
            {
                yield return ActionResult.Success($"{map} 已有取暖器，一栋放一台就够");
                yield break;
            }

            if (idx < 0)
            {
                yield return ActionResult.Fail(HeaterPurchaseHint);
                yield break;
            }
            var heater = Player.Items[idx];
            var outcome = new Outcome();
            if (Loc.NameOrUniqueName != map)
            {
                foreach (var step in TravelInner(map, outcome, exactName: true))
                    yield return step;
                if (!outcome.Ok || Loc.NameOrUniqueName != map || Loc is not AnimalHouse)
                {
                    yield return ActionResult.Fail(outcome.Message ?? $"没能走进 {map}");
                    yield break;
                }
            }
            if (HasHeater(Loc))
            {
                yield return ActionResult.Success($"{map} 已有取暖器，一栋放一台就够");
                yield break;
            }
            var check = HeaterPlacementCheck(Loc, heater);
            var layer = Loc.Map.GetLayer("Back");
            var me = Player.TilePoint;
            Point? tile = requested;
            if (tile == null && layer != null)
            {
                var candidates = Enumerable.Range(0, layer.LayerHeight).SelectMany(y =>
                    Enumerable.Range(0, layer.LayerWidth).Select(x => new Point(x, y)));
                tile = candidates.OrderBy(p => Adjacent(p).Count(n => Pathfinder.IsPassable(Loc, n.X, n.Y)))
                    .ThenBy(p => Util.Manhattan(p, me)).Where(check).Select(p => (Point?)p).FirstOrDefault();
            }
            if (tile is not Point spot || (requested.HasValue && !check(spot)))
            {
                yield return ActionResult.Fail($"{map} 里{(requested.HasValue ? $" ({requested.Value.X},{requested.Value.Y}) 不能安全放取暖器" : "没找到安全的取暖器空位")}。要避开门口、食槽、动物活动区和通道");
                yield break;
            }

            idx = Player.Items.IndexOf(heater);
            if (idx < 0)
            {
                yield return ActionResult.Fail(HeaterPurchaseHint);
                yield break;
            }
            foreach (var step in PlaceItem(idx.ToString(), spot.X, spot.Y, force: false))
                yield return step is ActionResult { Ok: true } result
                    ? ActionResult.Success($"{map}：{StripResultPrefix(result.Message)}") : step;
        }
    }
}
