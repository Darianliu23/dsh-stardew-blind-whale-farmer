using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.SpecialOrders;
using StardewValley.SpecialOrders.Objectives;
using StardewValley.SpecialOrders.Rewards;
using xLocation = xTile.Dimensions.Location;

namespace BlindWhaleFarmer
{
    /// <summary>特别订单：镇上刘易斯家门口的订单板、齐先生的核桃房订单板、订单的投递箱，以及奖券兑换机。</summary>
    internal sealed partial class GameActions
    {
        // ───────────────────────── 特别订单板 ─────────────────────────

        /// <summary>board 参数换成游戏里的订单类型："" = 镇上，"Qi" = 齐先生。</summary>
        private static string OrderType(string board) =>
            board?.Trim().ToLowerInvariant() is "qi" or "齐" or "齐先生" or "qichallenge" ? "Qi" : "";

        private static bool QiBoardUnlocked() => IslandWest.IsQiWalnutRoomDoorUnlocked(out _);

        /// <summary>判断某个特别订单的 orderType 是否归属指定的订单板（镇上订单板一并展示 SVE 等模组的剧情特别订单）。</summary>
        internal static bool MatchesOrderBoard(string orderType, string boardType)
        {
            string ot = orderType ?? "";
            string bt = boardType ?? "";
            if (bt == "Qi")
                return ot == "Qi";
            // 镇上视图：展示原版镇上特别订单（""）以及 SVE 等模组事件触发的自定义特别订单（排除 Qi 与沙漠节）
            return ot == "" || (ot != "Qi" && !ot.StartsWith("DesertFestival", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>正在做的订单（按订单板分）。</summary>
        private static List<SpecialOrder> ActiveOrders(string type) =>
            Player.team.specialOrders.Where(s => MatchesOrderBoard(s.orderType.Value, type) && s.questState.Value == SpecialOrderStatus.InProgress).ToList();

        /// <summary>
        /// 状态里的提示：订单板有新订单可接、要往投递箱里放东西（背包里正好有）、有奖券没领/没换。没事返回 null。
        /// </summary>
        public static string SpecialOrderHint()
        {
            var hints = new List<string>();
            if (SpecialOrder.IsSpecialOrdersBoardUnlocked() && !Player.team.acceptedSpecialOrderTypes.Contains("") && Player.team.GetAvailableSpecialOrder(0, "") != null)
                hints.Add("刘易斯家门口的特别订单板（Town）有新订单可以接（用 special_orders 查看/接受，一周只能接一个）");
            if (QiBoardUnlocked() && !Player.team.acceptedSpecialOrderTypes.Contains("Qi") && Player.team.GetAvailableSpecialOrder(0, "Qi") != null)
                hints.Add("齐先生的核桃房（姜岛西边）有新的齐挑战订单（special_orders board=qi）");
            foreach (var order in Player.team.specialOrders)
            {
                foreach (var d in order.objectives.OfType<DonateObjective>())
                {
                    if (d.IsComplete() || string.IsNullOrEmpty(d.dropBox.Value))
                        continue;
                    int have = Player.Items.Where(i => i != null && d.IsValidItem(i)).Sum(i => i.Stack);
                    if (have > 0)
                        hints.Add($"特别订单“{order.GetName()}”{SpecialOrderLabels(order)}要往投递箱里放东西，背包里有 {have} 个能交（special_order_dropbox）");
                }
            }
            int pending = (int)Player.stats.Get("specialOrderPrizeTickets");
            int tickets = Player.Items.CountId("(O)PrizeTicket");
            if (pending > 0)
                hints.Add($"完成特别订单奖励的奖券还有 {pending} 张没领（订单板左边的小机器，prize_machine 会顺路领）");
            if (tickets > 0)
                hints.Add($"背包里有 {tickets} 张奖券，可以去刘易斯家的奖券机换奖品（prize_machine）");
            return hints.Count > 0 ? string.Join("；", hints) : null;
        }

        internal static string QuestLabels(bool timed, int daysLeft, bool? repeatable, int overdueDays = 0)
        {
            string timing = timed ? $"【限时 剩{Math.Max(0, daysLeft)}天】"
                : overdueDays >= QuestOverdueDays ? $"【已拖 {overdueDays} 天】"
                : "";
            return timing + (repeatable switch
            {
                true => "【可重复】",
                false => "【一次性】",
                null => "【未知】"
            });
        }

        internal static string SpecialOrderLabels(SpecialOrder order) =>
            QuestLabels(order.IsTimedQuest() && order.questState.Value == SpecialOrderStatus.InProgress,
                order.GetDaysLeft(), order.GetData()?.Repeatable);

        internal static string GiftLikeLevelHint(GiftObjective.LikeLevels level) => level switch
        {
            GiftObjective.LikeLevels.Loved => "只算对方最爱的礼物，送前用 gift_info 查",
            GiftObjective.LikeLevels.Liked => "只算对方喜欢或最爱的礼物，送前用 gift_info 查",
            GiftObjective.LikeLevels.Neutral => "只算对方一般及以上的礼物，送前用 gift_info 查",
            GiftObjective.LikeLevels.Disliked => "只算对方不喜欢及以上的礼物（讨厌的不算），送前用 gift_info 查",
            _ => null
        };

        internal static IEnumerable<string> GetObjectiveContextTagSets(OrderObjective obj) => obj switch
        {
            DonateObjective d => d.acceptableContextTagSets,
            CollectObjective c => c.acceptableContextTagSets,
            ShipObjective s => s.acceptableContextTagSets,
            DeliverObjective dv => dv.acceptableContextTagSets,
            _ => null,
        };

        /// <summary>
        /// 识别特别订单目标里的蔬菜/水果标签要求（category_vegetable = -75 / category_fruits = -79），
        /// 明确列出常见作物和易混项（辣椒在游戏里属于水果 -79，番茄/玉米/南瓜属于蔬菜 -75）。纯函数便于单测。
        /// </summary>
        internal static string OrderCategoryTagHint(IEnumerable<string> acceptableContextTagSets)
        {
            if (acceptableContextTagSets == null)
                return null;
            bool wantsVeg = false, wantsFruit = false, bothInOne = false;
            bool wantsGold = false, wantsIridium = false;
            foreach (string rawSet in acceptableContextTagSets)
            {
                if (string.IsNullOrWhiteSpace(rawSet))
                    continue;
                foreach (string clause in rawSet.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var alts = clause.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    bool cVeg = alts.Any(t => t.Equals("category_vegetable", StringComparison.OrdinalIgnoreCase));
                    bool cFruit = alts.Any(t => t.Equals("category_fruits", StringComparison.OrdinalIgnoreCase));
                    if (cVeg && cFruit)
                        bothInOne = true;
                    else if (cVeg)
                        wantsVeg = true;
                    else if (cFruit)
                        wantsFruit = true;
                    if (alts.Any(t => t.Equals("quality_gold", StringComparison.OrdinalIgnoreCase)))
                        wantsGold = true;
                    if (alts.Any(t => t.Equals("quality_iridium", StringComparison.OrdinalIgnoreCase)))
                        wantsIridium = true;
                }
            }
            if (!wantsVeg && !wantsFruit && !bothInOne)
                return null;

            string qual = wantsGold ? (wantsIridium ? "需金星或铱星，" : "需金星，") : "";
            if (bothInOne || (wantsVeg && wantsFruit))
                return $"{qual}蔬菜类（Category -75，如防风草、番茄、玉米、南瓜）或水果类（Category -79，如辣椒、蓝莓、甜瓜）都算";
            if (wantsVeg)
                return $"{qual}只要蔬菜类（Category -75，如防风草、土豆、番茄、玉米、南瓜、小麦、啤酒花、茄子都算；辣椒、蓝莓、甜瓜、草莓在游戏里算水果 -79，不算蔬菜）";
            return $"{qual}只要水果类（Category -79，如蓝莓、甜瓜、草莓、蔓越莓、辣椒、杨桃、果树水果都算；番茄、玉米、南瓜在游戏里算蔬菜 -75，不算水果）";
        }

        /// <summary>识别特别订单目标里指定收集/出货姜（ginger_item / item_ginger / id_o_829 / id_(o)829，如卡洛琳“岛屿食材”订单），补充在姜岛用锄头挖野生姜的说明。</summary>
        internal static string OrderGingerHint(IEnumerable<string> acceptableContextTagSets)
        {
            if (acceptableContextTagSets == null)
                return null;
            foreach (string rawSet in acceptableContextTagSets)
            {
                if (string.IsNullOrWhiteSpace(rawSet))
                    continue;
                foreach (string clause in rawSet.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var alts = clause.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (alts.Any(t => t.Equals("item_ginger", StringComparison.OrdinalIgnoreCase)
                        || t.Equals("ginger_item", StringComparison.OrdinalIgnoreCase)
                        || t.Equals("id_o_829", StringComparison.OrdinalIgnoreCase)
                        || t.Equals("id_(o)829", StringComparison.OrdinalIgnoreCase)))
                        return "野生姜每天刷在姜岛西边（IslandWest）和岛北（IslandNorth）的可挖土地上，不能用手收，必须用锄头 use_tool tool=hoe 或 clear_area 挖取";
                }
            }
            return null;
        }

        /// <summary>识别特殊规则/剧情特别订单，补充专题攻略指引（如齐先生“大家族”五条传说鱼二代）。纯函数便于单测。</summary>
        internal static string OrderSpecialGuideHint(string questKey, string specialRule)
        {
            if (string.Equals(questKey, "QiChallenge8", StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(specialRule) && specialRule.Contains("LEGENDARY_FAMILY", StringComparison.OrdinalIgnoreCase)))
                return "五条传说鱼二代仅在接单 3 天内出现，不限季节/天气/时间，可重复钓（不能用训练用鱼竿）；站位与钓鱼等级要求见 get_guide topic=钓鱼";
            return null;
        }

        /// <summary>格式化特别订单的单条目标文字，对送礼喜好档位及蔬菜/水果分类要求补上明确说明。</summary>
        internal static string FormatOrderObjective(SpecialOrder order, OrderObjective obj)
        {
            string text = order.Parse(obj.GetDescription() ?? "")?.Trim() ?? "";
            if (string.IsNullOrEmpty(text))
                return text;
            if (obj is GiftObjective gift && GiftLikeLevelHint(gift.minimumLikeLevel.Value) is string note)
                text += $"（{note}）";
            if (OrderCategoryTagHint(GetObjectiveContextTagSets(obj)) is string catNote)
                text += $"（{catNote}）";
            if (OrderGingerHint(GetObjectiveContextTagSets(obj)) is string gingerNote)
                text += $"（{gingerNote}）";
            return text;
        }

        /// <summary>一个特别订单给 AI 看的说明：名字、委托人的话、目标、期限、报酬。</summary>
        private static string DescribeSpecialOrder(SpecialOrder order, bool progress)
        {
            var sb = new System.Text.StringBuilder();
            string who = order.requester.Value;
            var npc = string.IsNullOrEmpty(who) ? null : Game1.getCharacterFromName(who);
            sb.Append(order.GetName());
            if (npc != null)
                sb.Append($"（委托人：{npc.displayName}）");
            if (Player.team.completedSpecialOrders.Contains(order.questKey.Value))
                sb.Append("（以前完成过）");
            sb.Append(SpecialOrderLabels(order));
            sb.AppendLine();
            string desc = order.GetDescription()?.Trim();
            if (!string.IsNullOrEmpty(desc))
                sb.AppendLine("  内容：" + desc.Replace("\n", " "));
            foreach (var obj in order.objectives)
            {
                // 目标文字是 [Pierre_Objective_0_Text] 这样的占位符，要用订单的 Parse 换成本地化文字（任务日志也是这么做的）
                string text = FormatOrderObjective(order, obj);
                if (string.IsNullOrEmpty(text))
                    continue;
                string where = obj is DonateObjective d && !string.IsNullOrEmpty(d.dropBox.Value)
                    ? $"；放进 {d.GetDropboxLocationName()} 的投递箱，用 special_order_dropbox"
                    : obj is DeliverObjective dv && !string.IsNullOrEmpty(dv.targetName.Value)
                        ? $"；拿到后用 give_gift npc={dv.targetName.Value} item=东西名 交给{NpcName(dv.targetName.Value)}（交任务不算送礼，不受次数限制；要一次交够数，同一堆）"
                        : obj is CollectObjective
                            ? "；只算接单以后第一次进背包的（每天去鸡舍捡新蛋、收新产物就会涨），箱子里拿出来的和接单前背包里就有的不算"
                            : "";
                sb.AppendLine(progress ? $"  目标：{text}（{obj.GetCount()}/{obj.GetMaxCount()}{(obj.IsComplete() ? "，已完成" : "")}{where}）" : $"  目标：{text}{(where != "" ? "（" + where.TrimStart('；') + "）" : "")}");
            }
            // 法师的“灵外质”订单：灵外质只在订单进行中从幽灵身上掉（约 9.5%，捡到一个后就不再掉），幽灵在矿洞 51～69 层（每层最多一只），骷髅洞穴的暗层也有
            if (order.questKey.Value == "Wizard")
                sb.AppendLine("  提示：灵外质从幽灵身上掉（只在接了这个订单后掉，约一成概率，捡到一个就不再掉）。幽灵在矿洞 51～69 层，每层最多一只，用 explore_mine 去那几层打幽灵；捡到后 give_gift npc=Wizard item=灵外质 交给法师（在法师塔）");
            if (OrderSpecialGuideHint(order.questKey.Value, order.specialRule.Value) is string guideHint)
                sb.AppendLine("  提示：" + guideHint);
            var rewards = new List<string>();
            if (order.GetMoneyReward() > 0)
                rewards.Add($"{order.GetMoneyReward()}g");
            foreach (var r in order.rewards)
            {
                switch (r)
                {
                    case FriendshipReward f:
                        string target = string.IsNullOrEmpty(f.targetName.Value) ? who : f.targetName.Value;
                        string name = Game1.getCharacterFromName(target)?.displayName ?? target;
                        rewards.Add($"{name} 好感 +{f.amount.Value}");
                        break;
                    case GemsReward g:
                        rewards.Add($"齐钻 {g.amount.Value} 颗");
                        break;
                    case ObjectReward ob:
                        rewards.Add($"{ItemRegistry.GetDataOrErrorItem(ob.itemKey.Value).DisplayName} ×{ob.amount.Value}");
                        break;
                    case MailReward:
                        rewards.Add("解锁新东西（完成后会收到信）");
                        break;
                }
            }
            if (order.orderType.Value == "" && !order.questKey.Value.Contains("QiChallenge"))
                rewards.Add("奖券 1 张");
            if (rewards.Count > 0)
                sb.AppendLine("  报酬：" + string.Join("、", rewards));
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// 去订单板：镇上的在刘易斯家门口（board 不传），齐先生的在姜岛西边的核桃房里（board=qi，找到 100 个金核桃后开门）。
        /// 列出左右两个订单的内容，accept=left/right（或订单名的一部分）接下其中一个。
        /// 接受的逻辑和订单板界面点“接受任务”一样（acceptedSpecialOrderTypes + AddSpecialOrder）。
        /// </summary>
        public IEnumerable<object> SpecialOrders(string accept, string board = null)
        {
            var team = Player.team;
            string type = OrderType(board);
            bool qi = type == "Qi";
            string boardName = qi ? "齐先生的订单板" : "特别订单板";
            var active = ActiveOrders(type);
            string activeText = active.Count > 0
                ? "正在做的" + (qi ? "齐挑战" : "特别订单") + "：\n" + string.Join("\n", active.Select(s => DescribeSpecialOrder(s, true)))
                : null;
            if (!qi && !SpecialOrder.IsSpecialOrdersBoardUnlocked())
            {
                // 订单板还没开但手上已经有订单：照样报进度
                yield return activeText != null
                    ? ActionResult.Success("特别订单板还没开放（第一年秋季 2 日起，在刘易斯家门口），还不能接新订单。" + activeText)
                    : ActionResult.Fail("特别订单板还没开放（第一年秋季 2 日起，在刘易斯家门口）");
                yield break;
            }
            if (qi && !QiBoardUnlocked(out string qiWhy))
            {
                yield return ActionResult.Fail(qiWhy);
                yield break;
            }
            // 这周接过了：订单板上没东西可接，不用跑一趟，直接报正在做的进度
            if (team.acceptedSpecialOrderTypes.Contains(type))
            {
                string msg = $"这周已经接过{boardName}上的订单了，一周只能接一个（每周一刷新）。" + (activeText != null ? "\n" + activeText : "");
                yield return string.IsNullOrWhiteSpace(accept) ? ActionResult.Success(msg) : ActionResult.Fail(msg);
                yield break;
            }

            var o = new Outcome();
            string place = qi ? "QiNutRoom" : "Town";
            if (!Loc.Name.Equals(place, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var s in TravelInner(place, o))
                    yield return s;
                if (!o.Ok)
                {
                    yield return ActionResult.Fail(o.Message);
                    yield break;
                }
            }
            if (FindActionTile(Loc, qi ? "QiChallengeBoard" : "SpecialOrders") is Point boardTile)
            {
                foreach (var s in GoAdjacent(boardTile, o))
                    yield return s;
                o.Succeed();
            }

            var orders = new[] { team.GetAvailableSpecialOrder(0, type), team.GetAvailableSpecialOrder(1, type) };
            if (orders.All(x => x == null))
            {
                yield return ActionResult.Success($"{boardName}上现在没有订单（每周一刷新）" + (activeText != null ? "\n" + activeText : ""));
                yield break;
            }
            string list = string.Join("\n", orders.Select((x, i) => x == null ? null : $"{(i == 0 ? "left（左边）" : "right（右边）")}：{DescribeSpecialOrder(x, false)}").Where(x => x != null));
            string boardArg = qi ? " board=qi" : "";
            if (string.IsNullOrWhiteSpace(accept))
            {
                yield return ActionResult.Success($"{boardName}上的订单（一周只能接一个，接了不能取消，过期没完成也没有惩罚）：\n" + list
                    + $"\n（想接就用 special_orders{boardArg} accept=left 或 right；先想想期限内做不做得完）");
                yield break;
            }

            string key = accept.Trim().ToLowerInvariant();
            int pick = key is "left" or "左" or "左边" or "0" ? 0 : key is "right" or "右" or "右边" or "1" ? 1 : -1;
            if (pick < 0)
                for (int i = 0; i < orders.Length; i++)
                    if (orders[i] != null && orders[i].GetName().Contains(accept.Trim(), StringComparison.OrdinalIgnoreCase))
                        pick = i;
            if (pick < 0 || orders[pick] == null)
            {
                yield return ActionResult.Fail($"没找到要接的订单“{accept}”，accept 传 left 或 right。{boardName}上有：\n" + list);
                yield break;
            }
            var chosen = orders[pick];
            team.acceptedSpecialOrderTypes.Add(type);
            team.AddSpecialOrder(chosen.questKey.Value, chosen.generationSeed.Value);
            Game1.playSound("newArtifact");
            var added = team.specialOrders.LastOrDefault(s => s.questKey.Value == chosen.questKey.Value) ?? chosen;
            string packReminder = MineQuestPackReminder(Player.freeSpotsInInventory(), IsMiningSpecialOrder(added));
            yield return ActionResult.Success("接下了订单：" + DescribeSpecialOrder(added, true)
                + $"\n（任务日志里能看到进度；special_orders{boardArg} 不带参数可以再查）" + packReminder);
        }

        internal static bool IsMiningSpecialOrder(SpecialOrder order) =>
            order != null && (order.objectives.Any(obj => obj is ReachMineFloorObjective or SlayObjective)
                || order.questKey.Value is "Wizard" or "Wizard2" or "Clint" or "QiChallenge5" or "QiChallenge6" or "QiChallenge7");

        private static bool QiBoardUnlocked(out string why)
        {
            if (IslandWest.IsQiWalnutRoomDoorUnlocked(out int found))
            {
                why = null;
                return true;
            }
            why = $"齐先生的核桃房还没开：要一共找到 100 个金核桃（现在找到 {found} 个），门在姜岛西边";
            return false;
        }

        // ───────────────────────── 投递箱 ─────────────────────────

        /// <summary>
        /// 把背包里特别订单要的东西放进投递箱（有些订单不是交给人，而是放进指定地点的箱子，比如 Gus 的冰箱、Robin 的木料箱）。
        /// 会自己走到箱子那里，打开箱子，把能交的都放进去，关上箱子算确认（和手动一样，交够数订单就完成）。
        /// </summary>
        public IEnumerable<object> SpecialOrderDropBox(string orderName)
        {
            var targets = Player.team.specialOrders
                .Where(s => s.questState.Value == SpecialOrderStatus.InProgress)
                .SelectMany(s => s.objectives.OfType<DonateObjective>().Where(d => !string.IsNullOrEmpty(d.dropBox.Value) && !d.IsComplete()).Select(d => (order: s, obj: d)))
                .ToList();
            if (!string.IsNullOrWhiteSpace(orderName))
                targets = targets.Where(t => t.order.GetName().Contains(orderName.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (targets.Count == 0)
            {
                // 投递箱目标已经放够、订单却还没完成：说清楚是还差别的目标，不是没认到订单
                var doneBox = Player.team.specialOrders
                    .Where(s => s.questState.Value == SpecialOrderStatus.InProgress
                        && (string.IsNullOrWhiteSpace(orderName) || s.GetName().Contains(orderName.Trim(), StringComparison.OrdinalIgnoreCase))
                        && s.objectives.OfType<DonateObjective>().Any(d => !string.IsNullOrEmpty(d.dropBox.Value) && d.IsComplete()))
                    .ToList();
                if (doneBox.Count > 0)
                {
                    var s0 = doneBox[0];
                    var left = s0.objectives.Where(ob => !ob.IsComplete())
                        .Select(ob => $"{FormatOrderObjective(s0, ob)}（{ob.GetCount()}/{ob.GetMaxCount()}）").ToList();
                    yield return ActionResult.Fail($"“{s0.GetName()}”投递箱那一项已经放够了，不用再放"
                        + (left.Count > 0 ? $"；订单还差：{string.Join("；", left)}。用 special_orders 看每个目标怎么算" : ""));
                    yield break;
                }
                yield return ActionResult.Fail("没有要往投递箱里放东西的特别订单" + (string.IsNullOrWhiteSpace(orderName) ? "" : $"（名字含“{orderName}”的）")
                    + "。用 special_orders 看正在做的订单");
                yield break;
            }
            var (order, goal) = targets.FirstOrDefault(t => Player.Items.Any(i => i != null && t.obj.IsValidItem(i)));
            if (order == null)
            {
                var t0 = targets[0];
                yield return ActionResult.Fail($"背包里没有“{t0.order.GetName()}”要的东西：{FormatOrderObjective(t0.order, t0.obj)}（{t0.obj.GetCount()}/{t0.obj.GetMaxCount()}）");
                yield break;
            }
            string locName = goal.GetDropboxLocationName();
            var o = new Outcome();
            if (!Loc.NameOrUniqueName.Equals(locName, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var s in TravelInner(locName, o, exactName: true))
                    yield return s;
                if (!o.Ok)
                {
                    yield return ActionResult.Fail($"去投递箱所在的 {locName} 失败：{o.Message}");
                    yield break;
                }
            }
            string box = goal.dropBox.Value;
            if (FindActionTile(Loc, "DropBox " + box) is not Point boxTile)
            {
                yield return ActionResult.Fail($"在 {locName} 没找到投递箱（{box}）");
                yield break;
            }
            foreach (var s in GoAdjacent(boxTile, o))
                yield return s;
            if (!o.Ok)
            {
                yield return ActionResult.Fail($"走不到投递箱 ({boxTile.X},{boxTile.Y})：{o.Message}");
                yield break;
            }
            Loc.checkAction(new xLocation(boxTile.X, boxTile.Y), Game1.viewport, Player);
            for (int t = 0; t < 30 && Game1.activeClickableMenu is not QuestContainerMenu; t++)
                yield return null;
            if (Game1.activeClickableMenu is not QuestContainerMenu menu)
            {
                yield return ActionResult.Fail($"投递箱 ({boxTile.X},{boxTile.Y}) 没打开");
                yield break;
            }
            // 和在界面里点背包里的东西一样：TryToPlace 只放订单还要的数量，放完 onItemChanged 会更新订单进度
            var put = new List<string>();
            for (int i = 0; i < Player.Items.Count; i++)
            {
                var item = Player.Items[i];
                if (item == null || !order.HighlightAcceptableItems(item))
                    continue;
                int before = item.Stack;
                string label = item.DisplayName;
                Player.Items[i] = menu.TryToPlace(item, item.Stack);
                int gave = before - (Player.Items[i]?.Stack ?? 0);
                if (gave > 0)
                    put.Add($"{label}×{gave}");
            }
            foreach (var s in WaitTicks(10))
                yield return s;
            menu.exitThisMenu(); // 关上箱子时游戏确认交付（ConfirmCompleteDonations），交够数订单就完成
            foreach (var s in WaitTicks(20))
                yield return s;
            string progress = $"“{order.GetName()}”：{FormatOrderObjective(order, goal)}（{goal.GetCount()}/{goal.GetMaxCount()}）";
            if (put.Count == 0)
            {
                yield return ActionResult.Fail("投递箱打开了，但没有放进去东西（订单已经收够了？）。" + progress);
                yield break;
            }
            bool done = order.questState.Value == SpecialOrderStatus.Complete || goal.IsComplete();
            yield return ActionResult.Success($"往投递箱里放了 {string.Join("、", put)}。{progress}"
                + (done ? "。这一项交够了" + (order.questState.Value == SpecialOrderStatus.Complete ? "，订单完成" : "") : "，还要继续凑"));
        }

        // ───────────────────────── 奖券 ─────────────────────────

        private static readonly string[] PrizeMachinePlaces = { "ManorHouse", "Town", "SeedShop" };

        /// <summary>
        /// 奖券：先去订单板左边的小机器领完成特别订单攒下的奖券，再去刘易斯家的奖券机换奖品（一张换一个，奖品按顺序排好的，前面几个可以先看）。
        /// count 不传 = 有几张换几张；look=true 只看接下来的奖品不换。
        /// </summary>
        public IEnumerable<object> PrizeMachine(int? count, bool look)
        {
            int Claimed() => (int)Game1.stats.Get("ticketPrizesClaimed");
            string Upcoming(int n) => string.Join("、", Enumerable.Range(0, n).Select(i => Util.ItemLabel(PrizeTicketMenu.getPrizeItem(Claimed() + i))));
            int pending = (int)Player.stats.Get("specialOrderPrizeTickets");
            int tickets = Player.Items.CountId("(O)PrizeTicket");
            if (look)
            {
                yield return ActionResult.Success($"背包里有 {tickets} 张奖券" + (pending > 0 ? $"，订单板那边还有 {pending} 张没领" : "")
                    + $"。奖券机接下来的奖品（按顺序）：{Upcoming(5)}");
                yield break;
            }
            if (tickets + pending == 0)
            {
                yield return ActionResult.Fail("背包里没有奖券，什么都没兑换。" + (Util.ItemInChests("(O)PrizeTicket") is string inChest ? $"箱子里有奖券：{inChest}，先 take_items 拿出来再兑换。" : "完成刘易斯家门口的特别订单、或者帮人做完告示板的委托有时会给奖券。") + "（仅供参考：奖券机接下来的奖品是 " + Upcoming(3) + "）");
                yield break;
            }
            var o = new Outcome();
            var notes = new List<string>();
            // 1) 订单板左边的小机器：特别订单完成的奖券要自己去领
            if (pending > 0)
            {
                if (!Loc.Name.Equals("Town", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var s in TravelInner("Town", o))
                        yield return s;
                }
                if (o.Ok && FindActionTile(Loc, "SpecialOrdersPrizeTickets") is Point disp)
                {
                    foreach (var s in GoAdjacent(disp, o))
                        yield return s;
                    int got = 0;
                    for (int k = 0; k < pending + 2 && o.Ok && Player.stats.Get("specialOrderPrizeTickets") > 0; k++)
                    {
                        uint before = Player.stats.Get("specialOrderPrizeTickets");
                        Loc.checkAction(new xLocation(disp.X, disp.Y), Game1.viewport, Player);
                        foreach (var s in WaitTicks(10))
                            yield return s;
                        if (Player.stats.Get("specialOrderPrizeTickets") >= before)
                            break; // 背包满了领不了
                        got++;
                    }
                    if (got > 0)
                        notes.Add($"在订单板旁领了 {got} 张奖券");
                    if (Player.stats.Get("specialOrderPrizeTickets") > 0)
                        notes.Add($"还有 {Player.stats.Get("specialOrderPrizeTickets")} 张没领到" + (Player.couldInventoryAcceptThisItem(ItemRegistry.Create("(O)PrizeTicket")) ? "（机器没反应，等会儿再试）" : "（背包满了）"));
                }
                else
                    notes.Add("没走到订单板旁的领奖券机器" + (o.Ok ? "" : "：" + o.Message));
                o.Succeed();
            }
            tickets = Player.Items.CountId("(O)PrizeTicket");
            if (tickets == 0)
            {
                yield return ActionResult.Fail(string.Join("；", notes.DefaultIfEmpty("没有奖券")));
                yield break;
            }
            // 2) 奖券机：在刘易斯家（ManorHouse）
            GameLocation machineLoc = null;
            Point machine = default;
            foreach (var name in PrizeMachinePlaces)
            {
                var l = Game1.getLocationFromName(name);
                if (l != null && FindActionTile(l, "PrizeMachine") is Point p)
                {
                    machineLoc = l;
                    machine = p;
                    break;
                }
            }
            if (machineLoc == null)
            {
                yield return ActionResult.Fail("没找到奖券机（应该在刘易斯家）。" + string.Join("；", notes));
                yield break;
            }
            if (Loc != machineLoc)
            {
                foreach (var s in TravelInner(machineLoc.NameOrUniqueName, o, exactName: true))
                    yield return s;
                if (!o.Ok)
                {
                    yield return ActionResult.Fail($"去奖券机（{machineLoc.Name}）失败：{o.Message}。" + string.Join("；", notes));
                    yield break;
                }
            }
            foreach (var s in GoAdjacent(machine, o))
                yield return s;
            if (!o.Ok)
            {
                yield return ActionResult.Fail($"走不到奖券机 ({machine.X},{machine.Y})：{o.Message}");
                yield break;
            }
            // 和奖券机界面按按钮一样：拿走排在最前面的奖品，扣一张奖券，奖品队列往前挪一格（PrizeTicketMenu.update）
            int want = Math.Clamp(count ?? tickets, 1, tickets);
            var prizes = new List<string>();
            bool dropped = false;
            for (int k = 0; k < want; k++)
            {
                var prize = PrizeTicketMenu.getPrizeItem(Claimed());
                string label = Util.ItemLabel(prize);
                if (!Player.addItemToInventoryBool(prize))
                {
                    Game1.createItemDebris(prize, Player.getStandingPosition(), 1, Loc);
                    dropped = true;
                }
                Player.Items.ReduceId("(O)PrizeTicket", 1);
                Game1.stats.Increment("ticketPrizesClaimed");
                Game1.playSound("coin");
                prizes.Add(label);
                foreach (var s in WaitTicks(20))
                    yield return s;
            }
            notes.Add($"用 {want} 张奖券换到：{string.Join("、", prizes)}" + (dropped ? "（背包满了，有的掉在脚边，走一步就捡起来）" : ""));
            int left = Player.Items.CountId("(O)PrizeTicket");
            if (left > 0)
                notes.Add($"还剩 {left} 张奖券");
            notes.Add("接下来的奖品：" + Upcoming(3));
            yield return ActionResult.Success(string.Join("；", notes));
        }
    }
}
