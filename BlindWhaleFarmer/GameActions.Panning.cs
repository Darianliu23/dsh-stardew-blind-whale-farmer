using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Tools;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        // ───────────────────────── 淘盘 ─────────────────────────
        // 社区中心鱼缸修好后（ccFishTank），河、湖边每 10 分钟有机会冒出一个“淘盘点”（水面上闪光的一小片，沙滩没有），
        // 站在 4 格以内对着它用淘盘，出铜铁金矿、晶球、宝石之类；淘完点就没了，过一阵别处再冒。

        /// <summary>现在哪些地点有淘盘点（当前地点排最前）。</summary>
        private static List<GameLocation> PanSpots() =>
            Util.LiveLocations().Where(l => l != null && l.orePanPoint.Value != Point.Zero)
                .OrderBy(l => string.Equals(l.NameOrUniqueName, Game1.currentLocation?.NameOrUniqueName, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();

        /// <summary>状态里的提示：背包里有淘盘、附近有淘盘点。没有返回 null。</summary>
        public static string PanHint()
        {
            if (Util.FindTool<Pan>() < 0 || Game1.currentLocation?.orePanPoint.Value is not Point p || p == Point.Zero)
                return null;
            return $"淘盘点：这里 ({p.X},{p.Y}) 的水面在闪，用 pan 淘一下（出矿石、晶球，有时有宝石）";
        }

        /// <summary>纯逻辑：无可用淘盘点时的提示（联机农工看不到非当前/非常驻地图，不可误报“哪儿都没有”）。</summary>
        internal static string FormatNoPanSpotsMessage(bool ccFishTank, bool isMasterGame)
        {
            if (!ccFishTank)
                return "社区中心的鱼缸还没修好，淘盘点不会出现";
            return isMasterGame
                ? "现在哪儿都没有淘盘点（河、湖边的水面闪光，每 10 分钟有机会冒一个，沙滩没有），过一会儿再看"
                : "当前地图和农场等可见地点没有淘盘点（联机模式下看不到其他未进入地图的水面闪光；进到河、湖边地图后再看或调用 pan）";
        }

        /// <summary>纯逻辑：淘完一盘后关于其余淘盘点的附注（联机农工限定为可见地点）。</summary>
        internal static string FormatRemainingPanSpotsNote(IReadOnlyList<string> leftDisplayNames, bool isMasterGame)
        {
            if (leftDisplayNames is { Count: > 0 })
                return $"。{string.Join("、", leftDisplayNames)} 还有淘盘点";
            return isMasterGame
                ? "。现在别处没有淘盘点了，过一会儿再看"
                : "。当前可见地点没有别的淘盘点了（联机模式下看不到其他未进入地图的水面闪光）";
        }

        public IEnumerable<object> PanOre()
        {
            int pan = Util.FindTool<Pan>();
            if (pan < 0)
            {
                yield return ActionResult.Fail("背包里没有淘盘（社区中心鱼缸收集包交完、看完矿洞口河边那块闪光大石头被清走的剧情就会拿到；在箱子里就先 take_items 拿上）");
                yield break;
            }
            if (Blocked(out string why))
            {
                yield return ActionResult.Fail(why);
                yield break;
            }
            var spots = PanSpots();
            if (spots.Count == 0)
            {
                yield return ActionResult.Fail(FormatNoPanSpotsMessage(
                    Game1.MasterPlayer.mailReceived.Contains("ccFishTank"),
                    Game1.IsMasterGame));
                yield break;
            }

            var o = new Outcome();
            var target = spots[0];
            string targetName = target.NameOrUniqueName;
            if (!string.Equals(Loc.NameOrUniqueName, targetName, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var s in TravelInner(targetName, o))
                    yield return s;
                if (!o.Ok || !string.Equals(Loc.NameOrUniqueName, targetName, StringComparison.OrdinalIgnoreCase))
                {
                    yield return ActionResult.Fail($"去 {targetName} 的淘盘点失败：{o.Message}");
                    yield break;
                }
            }
            var point = Loc.orePanPoint.Value;
            if (point == Point.Zero)
            {
                yield return ActionResult.Fail("走到的时候淘盘点已经没了（过一阵会在别处再冒），再调用 pan 找下一个");
                yield break;
            }
            // 淘盘点在水里，站在 3 格以内的岸上就够得着（游戏算的是 4 格）；优先避开 NPC/马/宠物占住的格子
            var near = new List<Point>();
            for (int dx = -3; dx <= 3; dx++)
                for (int dy = -3; dy <= 3; dy++)
                    if (dx * dx + dy * dy <= 10 && !Loc.isWaterTile(point.X + dx, point.Y + dy))
                        near.Add(new Point(point.X + dx, point.Y + dy));
            near = Pathfinder.FilterUnoccupiedStandTiles(near, Pathfinder.NpcOccupiedTiles(Loc), allowFallback: true);
            foreach (var s in GoToAny(near, o, "淘盘点旁边的岸上"))
                yield return s;
            if (!o.Ok)
            {
                yield return ActionResult.Fail($"走不到淘盘点 ({point.X},{point.Y}) 附近的岸上：{o.Message}");
                yield break;
            }

            var before = Player.Items.Where(i => i != null).GroupBy(i => i.QualifiedItemId).ToDictionary(g => g.Key, g => g.Sum(i => i.Stack));
            foreach (var s in UseToolOnce(pan, point, o))
                yield return s;
            if (!o.Ok)
            {
                yield return ActionResult.Fail("淘盘失败：" + o.Message);
                yield break;
            }
            foreach (var s in WaitPlayerFree(300))
                yield return s;
            // 背包满时游戏会弹物品界面让你挑
            var got = new List<string>();
            if (Game1.activeClickableMenu is StardewValley.Menus.ItemGrabMenu grab)
                GrabAll(grab, got);
            var gained = Player.Items.Where(i => i != null).GroupBy(i => i.QualifiedItemId)
                .Select(g => (item: g.First(), n: g.Sum(i => i.Stack) - before.GetValueOrDefault(g.Key)))
                .Where(x => x.n > 0).Select(x => $"{x.item.DisplayName}x{x.n}").ToList();
            if (Loc.orePanPoint.Value == point && gained.Count == 0)
            {
                yield return ActionResult.Fail($"对着 ({point.X},{point.Y}) 用了淘盘但没淘到（可能站得太远），再试一次");
                yield break;
            }
            var left = PanSpots();
            yield return ActionResult.Success($"在 {Loc.DisplayName} 淘了一盘：{(gained.Count > 0 ? string.Join("、", gained) : "背包满了，东西掉在地上")}"
                + FormatRemainingPanSpotsNote(left.Select(l => l.DisplayName).ToList(), Game1.IsMasterGame));
        }
    }
}
