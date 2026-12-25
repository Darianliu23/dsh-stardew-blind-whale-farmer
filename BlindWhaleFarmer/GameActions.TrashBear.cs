using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Network;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        // ───────────────────────── 垃圾熊（第 3 年起煤矿森林，交 4 样东西清理鹈鹕镇） ─────────────────────────

        /// <summary>垃圾熊站的格子（TrashBear 构造函数写死的）。</summary>
        internal static readonly Point TrashBearTile = new(102, 95);

        internal static bool IsTrashBearName(string name)
        {
            string n = name?.Replace(" ", "").Replace("_", "").Trim().ToLowerInvariant() ?? "";
            return n == "trashbear" || (n.Contains("垃圾") && n.EndsWith("熊"));
        }

        /// <summary>已经交了几样（0～4）。</summary>
        private static int TrashBearFed() =>
            NetWorldState.checkAnywhereForWorldStateID("trashBearDone") ? 4
            : NetWorldState.checkAnywhereForWorldStateID("trashBear3") ? 3
            : NetWorldState.checkAnywhereForWorldStateID("trashBear2") ? 2
            : NetWorldState.checkAnywhereForWorldStateID("trashBear1") ? 1 : 0;

        private static TrashBear TrashBearHere() =>
            Loc is StardewValley.Locations.Forest ? Loc.characters.OfType<TrashBear>().FirstOrDefault() : null;

        /// <summary>它现在要什么（物品 id，不带 (O)）。游戏只把它画在头顶气泡里，AI 看不到。</summary>
        private static string TrashBearWants()
        {
            var bear = TrashBearHere() ?? new TrashBear();
            bear.updateItemWanted();
            return bear.itemWantedIndex;
        }

        /// <summary>纯逻辑：今天为什么见不到它；见得到返回 null。它在有人进森林时才出现，所以远处只能按条件判断。</summary>
        internal static string TrashBearAwayReason(int year, bool raining, bool festival, int fed) =>
            fed >= 4 ? "垃圾熊的 4 样东西都交过了，鹈鹕镇已经清理干净，它走了，不用再找"
            : year < 3 ? $"垃圾熊第 3 年春天起才会来（现在是第 {year} 年），到时候在煤矿森林（Forest）东南边 ({TrashBearTile.X},{TrashBearTile.Y})"
            : festival ? "今天过节，垃圾熊不在，换个没有节日的晴天再去"
            : raining ? "煤矿森林今天下雨，垃圾熊不在，换个不下雨的日子再去"
            : null;

        /// <summary>纯逻辑：它要的东西和下一步。</summary>
        internal static string FormatTrashBearNeed(int fed, string wantName, int have, string chests, string source, string seasonName)
        {
            string s = $"垃圾熊想要第 {fed + 1}/4 样：1 个{wantName}（品质不限）";
            if (fed < 2)
                s += $"。这一样会随季节换，{seasonName}季里交才算数";
            return s + (have > 0 ? $"。背包里有 {have} 个，用 give_gift npc=垃圾熊 item={wantName} 交给它"
                : !string.IsNullOrEmpty(chests) ? $"。箱子里有 {chests}，先 take_items 拿一个，再 give_gift npc=垃圾熊 item={wantName}"
                : $"。背包和箱子里都没有{(string.IsNullOrEmpty(source) ? "" : "。获取方法：" + source)}；拿到后 give_gift npc=垃圾熊 item={wantName}");
        }

        private static string TrashBearNeedText()
        {
            string id = "(O)" + TrashBearWants();
            int have = Player.Items.Where(i => i?.QualifiedItemId == id).Sum(i => i.Stack);
            return FormatTrashBearNeed(TrashBearFed(), Util.ObjectName(id), have,
                have > 0 ? null : Util.ItemInChests(id), have > 0 ? null : Knowledge.FishWhereWhen(id) is string fish ? $"用 fish 钓（{fish}）" : QuestItemSource(id), Util.Season);
        }

        /// <summary>给 get_state 人物列表用的标注。</summary>
        internal static string TrashBearTag()
        {
            int fed = TrashBearFed();
            return fed >= 4 ? "" : $" [垃圾熊，想要第 {fed + 1}/4 样：{Util.ObjectName("(O)" + TrashBearWants())}；用 give_gift npc=垃圾熊 交]";
        }

        /// <summary>垃圾熊：不传 item 只查它要什么（不用走过去）；传了就送过去交。</summary>
        private IEnumerable<object> TrashBearAction(string itemSpec)
        {
            int fed = TrashBearFed();
            var forest = Game1.getLocationFromName("Forest");
            string away = TrashBearHere() != null && fed < 4 ? null
                : TrashBearAwayReason(Game1.year, forest?.IsRainingHere() == true, Utility.isFestivalDay(), fed);
            if (string.IsNullOrWhiteSpace(itemSpec) || fed >= 4 || Game1.year < 3)
            {
                bool known = fed < 4 && Game1.year >= 3;
                if (!known && !string.IsNullOrWhiteSpace(itemSpec))
                {
                    yield return ActionResult.Fail("东西没有交，还在你这里：" + away);
                    yield break;
                }
                yield return ActionResult.Success(!known ? away
                    : $"{(away != null ? away + "。" : $"垃圾熊在煤矿森林（Forest）东南边 ({TrashBearTile.X},{TrashBearTile.Y})。")}{TrashBearNeedText()}");
                yield break;
            }

            string wantId = "(O)" + TrashBearWants();
            int idx = Util.FindItemIndex(itemSpec, i => i.QualifiedItemId == wantId);
            if (idx < 0)
            {
                yield return ActionResult.Fail($"没有交：{(Util.FindItemIndex(itemSpec) < 0 ? $"背包里没有“{itemSpec}”" : $"垃圾熊不要“{itemSpec}”")}。{TrashBearNeedText()}");
                yield break;
            }
            // 玩家在设置里要留着的不交
            if (ReservedChecker()(Player.Items[idx]) == PlayerReserved)
            {
                yield return ActionResult.Fail($"{Player.Items[idx].DisplayName} 是玩家要求保留的，没有交给垃圾熊；要交先问玩家");
                yield break;
            }
            if (away != null)
            {
                yield return ActionResult.Fail(away);
                yield break;
            }

            foreach (var _ in WaitPlayerFree())
                yield return null;
            // 路上别举着东西走，会被路过的村民当礼物收走
            PutAwayHeldItem();
            var o = new Outcome();
            if (Loc is not StardewValley.Locations.Forest)
            {
                foreach (var s in TravelInner("Forest", o, targetTile: TrashBearTile))
                    yield return s;
                if (!o.Ok || Loc is not StardewValley.Locations.Forest)
                {
                    yield return ActionResult.Fail($"走不到煤矿森林：{o.Message}");
                    yield break;
                }
            }
            // 它是有人进森林时才加进来的，联机时要等一会儿才同步过来
            for (int t = 0; t < 300 && TrashBearHere() == null; t++)
                yield return null;
            if (TrashBearHere() is not { } bear)
            {
                yield return ActionResult.Fail($"到了煤矿森林，没看到垃圾熊（东西还在背包里），换个不下雨、没有节日的日子再来");
                yield break;
            }
            int slot = -1;
            for (int i = 0; i < Player.Items.Count && slot < 0; i++)
                if (Player.Items[i] is { } it && it.QualifiedItemId == wantId && ReservedChecker()(it) != PlayerReserved)
                    slot = i;
            if (slot < 0)
            {
                yield return ActionResult.Fail($"走到垃圾熊这里时，背包里已经没有{Util.ObjectName(wantId)}了");
                yield break;
            }
            int before = Player.Items.Where(i => i?.QualifiedItemId == wantId).Sum(i => i.Stack);
            string name = Util.ObjectName(wantId);
            ActionResult final = null;
            foreach (var s in Interact(bear.TilePoint.X, bear.TilePoint.Y, null, slot.ToString()))
            {
                if (s is ActionResult r)
                {
                    final = r;
                    break;
                }
                yield return s;
            }
            if (Player.Items.Where(i => i?.QualifiedItemId == wantId).Sum(i => i.Stack) >= before)
            {
                yield return ActionResult.Fail($"没交成，{name}还在背包里。{final?.Message}");
                yield break;
            }
            if (fed + 1 < 4)
            {
                // 吃完才能再交下一样（吃的动画约 5 秒）
                for (int t = 0; t < 420 && bear.Sprite.CurrentAnimation != null; t++)
                    yield return null;
                yield return ActionResult.Success($"把{name}交给了垃圾熊（{fed + 1}/4）。{TrashBearNeedText()}");
                yield break;
            }
            for (int t = 0; t < 900 && !Game1.eventUp; t++)
                yield return null;
            yield return ActionResult.Success($"把{name}交给了垃圾熊，4 样都交齐了！它会把鹈鹕镇和煤矿森林的垃圾清理干净"
                + (Game1.eventUp ? "，现在正在放动画，放完就能继续（不想看用 skip_event）" : ""));
        }
    }
}
