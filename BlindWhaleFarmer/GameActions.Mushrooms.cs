using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.TerrainFeatures;
using SObject = StardewValley.Object;
using xLocation = xTile.Dimensions.Location;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        internal static bool IsMushroomSource(string id, bool spawnedForage, bool mushroomTreeTapper) =>
            id is "(BC)128" or "(BC)MushroomLog" || mushroomTreeTapper
                || spawnedForage && id is "(O)404" or "(O)420" or "(O)422" or "(O)257" or "(O)281" or "(O)851";

        private static Item ReadyMushroom(GameLocation loc, Point tile, SObject obj, string filter)
        {
            var v = new Vector2(tile.X, tile.Y);
            bool wild = IsGrabbable(obj);
            bool tree = obj.IsTapper() && loc.terrainFeatures.TryGetValue(v, out var feature)
                && feature is Tree t && t.treeType.Value == Tree.mushroomTree;
            if (!IsMushroomSource(obj.QualifiedItemId, wild, tree))
                return null;
            var item = wild ? obj : GetMachineState(obj) == MachineState.Ready ? obj.heldObject.Value : null;
            return item != null && MatchesMachineFilter(filter, obj.DisplayName, obj.Name, obj.QualifiedItemId,
                item.DisplayName, item.Name, item.QualifiedItemId) ? item : null;
        }

        private static IEnumerable<(Point tile, SObject obj)> MushroomCandidates(GameLocation loc, string filter) =>
            loc.objects.Pairs.Select(p => (tile: new Point((int)p.Key.X, (int)p.Key.Y), obj: p.Value))
                .Where(p => ReadyMushroom(loc, p.tile, p.obj, filter) != null);

        internal static string[] MushroomCollectionLocations(string current, string requested) =>
            !string.IsNullOrWhiteSpace(requested) ? new[] { requested.Trim() }
                : new[] { current, "Farm", "FarmCave" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        private IEnumerable<object> CollectMushrooms(string location, string filter)
        {
            var gains = new List<(string id, string name, int quality, int quantity)>();
            var notes = new List<string>();
            int collected = 0, skipped = 0, noRoom = 0;
            var outcome = new Outcome();
            bool wasPicking = pickingForage;
            pickingForage = true;
            try
            {
                foreach (string map in MushroomCollectionLocations(Loc.NameOrUniqueName, location))
                {
                    if (Blocked(out string why))
                    {
                        notes.Add(why);
                        break;
                    }
                    if (!Loc.NameOrUniqueName.Equals(map, StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.IsNullOrWhiteSpace(location)
                            && (Game1.getLocationFromName(map) is not { } remote || !MushroomCandidates(remote, filter).Any()))
                            continue;
                        foreach (var step in TravelInner(map, outcome))
                            yield return step;
                        if (!outcome.Ok)
                        {
                            notes.Add($"{map} 走不到（{outcome.Message}）");
                            continue;
                        }
                    }

                    var loc = Loc;
                    var candidates = MushroomCandidates(loc, filter).ToDictionary(p => p.tile, p => p.obj);
                    foreach (var tile in Util.NearestOrder(Player.TilePoint, candidates.Keys))
                    {
                        if (Loc != loc || Blocked(out _))
                        {
                            notes.Add($"{map} 的采集被打断");
                            break;
                        }
                        var v = new Vector2(tile.X, tile.Y);
                        var obj = candidates[tile];
                        Item CurrentProduct() => loc.objects.TryGetValue(v, out var current) && ReferenceEquals(current, obj)
                            ? ReadyMushroom(loc, tile, current, filter) : null;

                        var product = CurrentProduct();
                        if (product == null)
                            continue;
                        bool wild = ReferenceEquals(product, obj);
                        if (!wild && !Player.couldInventoryAcceptThisItem(product))
                        {
                            noRoom++;
                            continue;
                        }

                        foreach (var step in GoAdjacentOrDiagonal(tile, outcome))
                            yield return step;
                        if (!outcome.Ok || Loc != loc || Blocked(out _))
                        {
                            skipped++;
                            continue;
                        }
                        product = CurrentProduct();
                        if (product == null)
                            continue;
                        var harvest = product;
                        if (wild && obj.isForage())
                        {
                            harvest = obj.getOne();
                            harvest.Stack = obj.Stack;
                            harvest.Quality = loc.GetHarvestSpawnedObjectQuality(Player, true, v);
                        }
                        if (!Player.couldInventoryAcceptThisItem(harvest))
                        {
                            noRoom++;
                            continue;
                        }
                        var bounds = new Rectangle(tile.X * 64, tile.Y * 64, 64, 64);
                        if (wild && loc.characters.Any(c => c.GetBoundingBox().Intersects(bounds)))
                        {
                            skipped++;
                            continue;
                        }

                        PutAwayHeldItem();
                        var before = SnapshotPlayerItems();
                        if (wild)
                            loc.checkAction(new xLocation(tile.X, tile.Y), Game1.viewport, Player);
                        else
                            obj.checkForAction(Player);
                        foreach (var step in WaitPlayerFree(60))
                            yield return step;

                        var diff = InventoryDiff.Difference(before, SnapshotPlayerItems());
                        if (diff.Any(d => d.quantity > 0))
                        {
                            collected++;
                            gains.AddRange(diff);
                        }
                        else if (CurrentProduct() != null && !Player.couldInventoryAcceptThisItem(harvest))
                            noRoom++;
                        else
                            skipped++;
                    }
                }
            }
            finally
            {
                pickingForage = wasPicking;
            }

            if (noRoom > 0)
                notes.Add($"背包装不下，还剩 {noRoom} 处蘑菇没收，先腾背包");
            if (skipped > 0)
                notes.Add($"另有 {skipped} 处走不到或没收成");
            string result = collected > 0 ? $"收了 {collected} 处蘑菇：{InventoryDiff.FormatGains(InventoryDiff.Sum(gains))}"
                : "没有收到蘑菇";
            if (notes.Count > 0)
                result += "。" + string.Join("；", notes);
            yield return collected == 0 && notes.Count > 0 ? ActionResult.Fail(result) : ActionResult.Success(result);
        }
    }
}
