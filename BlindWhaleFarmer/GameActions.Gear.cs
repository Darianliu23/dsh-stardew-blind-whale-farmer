using System.Collections.Generic;
using System.Linq;
using StardewValley;
using StardewValley.Objects;
using StardewValley.Tools;
using SObject = StardewValley.Object;

namespace BlindWhaleFarmer
{
    /// <summary>装备：钓鱼挑最好的鱼竿并装上鱼饵/钓具，背包里有更好的鞋子、戒指就换上。</summary>
    internal partial class GameActions
    {
        /// <summary>
        /// 鱼竿好坏：铱金(3/4) &gt; 玻璃纤维(2) &gt; 竹竿(0) &gt; 训练用鱼竿。
        /// 训练用鱼竿的工具等级是 1，但游戏规定它钓不到难度 50 以上的鱼（GameLocation 里的 TrainingRod 判断），所以排最后。
        /// </summary>
        private static int RodScore(FishingRod rod) =>
            rod.QualifiedItemId == "(T)TrainingRod" ? -1 : rod.UpgradeLevel;

        private static int BestRodIndex()
        {
            int best = -1, bestScore = int.MinValue;
            for (int i = 0; i < Player.Items.Count; i++)
            {
                if (Player.Items[i] is FishingRod rod && RodScore(rod) > bestScore)
                {
                    best = i;
                    bestScore = RodScore(rod);
                }
            }
            return best;
        }

        /// <summary>
        /// 鱼竿能装鱼饵（玻璃纤维以上）/钓具（铱金以上）但空着时，从背包里拿来装上。返回装了什么，没装返回 null。
        /// 鱼饵类别 -21，钓具类别 -22，能不能装由鱼竿自己判断（canThisBeAttached）。
        /// </summary>
        private static string FillRodAttachments(FishingRod rod)
        {
            var added = new List<string>();
            void Fill(int category)
            {
                for (int i = 0; i < Player.Items.Count; i++)
                {
                    if (Player.Items[i] is SObject o && o.Category == category && rod.canThisBeAttached(o))
                    {
                        Player.Items[i] = null;
                        var old = rod.attach(o);
                        if (old != null)
                            Player.addItemToInventory(old);
                        added.Add(o.DisplayName + (o.Stack > 1 ? $"x{o.Stack}" : ""));
                        return;
                    }
                }
            }
            if (rod.CanUseBait() && rod.GetBait() == null)
                Fill(SObject.baitCategory);
            if (rod.CanUseTackle() && rod.GetTackle().All(t => t == null))
                Fill(SObject.tackleCategory);
            return added.Count > 0 ? $"给 {rod.DisplayName} 装上了 {string.Join("、", added)}" : null;
        }

        private const string ManualLeftRingKey = "BlindWhaleFarmer/ManualEquip/LeftRing";
        private const string ManualRightRingKey = "BlindWhaleFarmer/ManualEquip/RightRing";
        private const string ManualBootsKey = "BlindWhaleFarmer/ManualEquip/Boots";

        private static bool gearBaselineInitialized;
        private static Ring lastObservedLeftRing;
        private static Ring lastObservedRightRing;
        private static Boots lastObservedBoots;

        internal readonly record struct RingEval(int Score, bool IsCombined);
        internal readonly record struct RingSlotState(bool HasRing, int Score, bool IsCombined, bool IsManual);

        private static int BootsScore(Boots b) => b == null ? -1 : b.defenseBonus.Value + b.immunityBonus.Value;

        /// <summary>纯逻辑：合成戒指的分值按组成戒指累加（全空时退回自身售价）。</summary>
        internal static int ComputeCombinedRingScore(int fallbackSalePrice, IEnumerable<int> componentScores)
        {
            if (componentScores == null)
                return fallbackSalePrice;
            int sum = 0;
            bool any = false;
            foreach (int s in componentScores)
            {
                if (s > 0)
                {
                    sum += s;
                    any = true;
                }
            }
            return any ? sum : fallbackSalePrice;
        }

        /// <summary>戒指好坏没有统一的数值，用游戏里的售价当参考（越稀有越贵）；合成戒指按两枚组成戒指累加。</summary>
        internal static int RingScore(Ring r)
        {
            if (r == null)
                return -1;
            if (r is CombinedRing cr && cr.combinedRings.Count > 0)
                return ComputeCombinedRingScore(cr.salePrice(), cr.combinedRings.Where(sub => sub != null).Select(RingScore));
            return r.salePrice();
        }

        /// <summary>纯逻辑：检测装备槽变化后更新“玩家主动穿戴”标记。脱空则清除，外部换成非空则锁定，未变则保持原样。</summary>
        internal static bool UpdateManualFlagOnSync(bool wasManual, bool referenceChanged, bool currentIsNull)
        {
            if (currentIsNull)
                return false;
            return referenceChanged || wasManual;
        }

        /// <summary>纯逻辑：决定背包里的戒指该不该自动戴上、戴哪只手（0=左手，1=右手，-1=不换）。</summary>
        internal static int ChooseAutoEquipRingSlot(RingEval candidate, RingSlotState left, RingSlotState right)
        {
            if (!left.HasRing)
                return 0;
            if (!right.HasRing)
                return 1;
            bool leftEligible = !left.IsManual && (candidate.IsCombined || !left.IsCombined);
            bool rightEligible = !right.IsManual && (candidate.IsCombined || !right.IsCombined);
            if (!leftEligible && !rightEligible)
                return -1;
            int chosen = leftEligible && rightEligible
                ? (left.Score <= right.Score ? 0 : 1)
                : (leftEligible ? 0 : 1);
            int chosenScore = chosen == 0 ? left.Score : right.Score;
            return candidate.Score > chosenScore ? chosen : -1;
        }

        /// <summary>纯逻辑：决定背包里的鞋子该不该自动穿上。脚上空着就穿；主动穿过的鞋子不自动顶掉。</summary>
        internal static bool ShouldAutoEquipBoots(int candidateScore, bool hasCurrent, int currentScore, bool currentIsManual)
        {
            if (!hasCurrent)
                return true;
            if (currentIsManual)
                return false;
            return candidateScore > currentScore;
        }

        private static bool IsSlotManual(string key) =>
            Player?.modData != null && Player.modData.ContainsKey(key);

        private static void SetSlotManual(string key, bool manual)
        {
            if (Player?.modData == null)
                return;
            if (manual)
                Player.modData[key] = "1";
            else
                Player.modData.Remove(key);
        }

        /// <summary>回到标题画面时清掉内存基线。</summary>
        internal static void ResetGearTracking()
        {
            gearBaselineInitialized = false;
            lastObservedLeftRing = null;
            lastObservedRightRing = null;
            lastObservedBoots = null;
        }

        /// <summary>读档完成时记录当前穿戴引用作基线，并保留存档中已记录的“主动穿戴”标记（槽位已空的清掉）。</summary>
        internal static void OnGearSaveLoaded()
        {
            if (!StardewModdingAPI.Context.IsWorldReady || Player == null)
            {
                ResetGearTracking();
                return;
            }
            lastObservedLeftRing = Player.leftRing.Value;
            lastObservedRightRing = Player.rightRing.Value;
            lastObservedBoots = Player.boots.Value;
            gearBaselineInitialized = true;
            if (lastObservedLeftRing == null) SetSlotManual(ManualLeftRingKey, false);
            if (lastObservedRightRing == null) SetSlotManual(ManualRightRingKey, false);
            if (lastObservedBoots == null) SetSlotManual(ManualBootsKey, false);
        }

        /// <summary>
        /// 对比当前身上装备与上次 AutoEquip 记录的引用：若在 AutoEquip 之外发生了变更，视为玩家（或工具）主动穿戴，
        /// 记入 Player.modData（跨换天、跨读档保留），后续自动换装不再顶掉。
        /// </summary>
        internal static void SyncManualEquipState()
        {
            if (!StardewModdingAPI.Context.IsWorldReady || Player == null)
                return;
            if (!gearBaselineInitialized)
            {
                OnGearSaveLoaded();
                return;
            }
            SyncSlot(Player.leftRing.Value, ref lastObservedLeftRing, ManualLeftRingKey);
            SyncSlot(Player.rightRing.Value, ref lastObservedRightRing, ManualRightRingKey);
            SyncSlot(Player.boots.Value, ref lastObservedBoots, ManualBootsKey);
        }

        private static void SyncSlot<T>(T current, ref T lastObserved, string key) where T : Item
        {
            bool changed = !ReferenceEquals(current, lastObserved);
            bool nextManual = UpdateManualFlagOnSync(IsSlotManual(key), changed, current == null);
            SetSlotManual(key, nextManual);
            lastObserved = current;
        }

        /// <summary>
        /// 背包里有更好的鞋子（防御+免疫更高）或戒指（空着的手指先戴上，否则换掉分值最低的非手动/非合成那只）就换上，
        /// 换下来的放回背包原来那一格。用游戏的 Farmer.Equip，戒指的光照、加成等效果和手动换装一样生效。
        /// 玩家主动戴上的戒指/鞋子以及合成戒指不会被普通装备自动顶掉。
        /// 返回换了什么，没换返回 null。
        /// </summary>
        public static string AutoEquip()
        {
            if (!StardewModdingAPI.Context.IsWorldReady || Game1.eventUp || Game1.activeClickableMenu != null)
                return null;
            SyncManualEquipState();
            var changes = new List<string>(pendingGearNotes);
            pendingGearNotes.Clear();

            // 帽子没有数值，空着就把背包里的戴上
            if (Player.hat.Value == null)
            {
                for (int i = 0; i < Player.Items.Count; i++)
                {
                    if (Player.Items[i] is Hat h)
                    {
                        Player.Items[i] = null;
                        Player.Items[i] = Player.Equip(h, Player.hat);
                        changes.Add($"戴上了 {h.DisplayName}");
                        break;
                    }
                }
            }

            for (int i = 0; i < Player.Items.Count; i++)
            {
                if (Player.Items[i] is Boots b && ShouldAutoEquipBoots(BootsScore(b), Player.boots.Value != null, BootsScore(Player.boots.Value), IsSlotManual(ManualBootsKey)))
                {
                    Player.Items[i] = null;
                    var old = Player.Equip(b, Player.boots);
                    Player.Items[i] = old;
                    lastObservedBoots = Player.boots.Value;
                    SetSlotManual(ManualBootsKey, false);
                    changes.Add($"穿上了 {b.DisplayName}（防御 +{b.defenseBonus.Value}，免疫 +{b.immunityBonus.Value}）");
                }
            }

            for (int i = 0; i < Player.Items.Count; i++)
            {
                if (Player.Items[i] is not Ring r)
                    continue;
                // 结婚戒指要留着求婚，戴上也没有效果
                if (r.QualifiedItemId == "(O)801")
                    continue;
                var left = Player.leftRing.Value;
                var right = Player.rightRing.Value;
                int chosen = ChooseAutoEquipRingSlot(
                    new RingEval(RingScore(r), r is CombinedRing),
                    new RingSlotState(left != null, RingScore(left), left is CombinedRing, IsSlotManual(ManualLeftRingKey)),
                    new RingSlotState(right != null, RingScore(right), right is CombinedRing, IsSlotManual(ManualRightRingKey)));
                if (chosen < 0)
                    continue;
                var slot = chosen == 0 ? Player.leftRing : Player.rightRing;
                Player.Items[i] = null;
                var old = Player.Equip(r, slot);
                Player.Items[i] = old;
                if (chosen == 0)
                {
                    lastObservedLeftRing = Player.leftRing.Value;
                    SetSlotManual(ManualLeftRingKey, false);
                }
                else
                {
                    lastObservedRightRing = Player.rightRing.Value;
                    SetSlotManual(ManualRightRingKey, false);
                }
                changes.Add($"戴上了 {r.DisplayName}" + (old != null ? $"（换下 {old.DisplayName}）" : ""));
            }

            return changes.Count > 0 ? string.Join("；", changes) : null;
        }

        /// <summary>
        /// 领任务的金币奖励。游戏里任务做完后钱不会自动到账：要打开日志、点开那个任务、再点一下奖励。
        /// 这里做的事和点那一下一样（加钱、把任务标成可以移除），普通任务和特别订单都算。返回领了什么，没有可领的返回 null。
        /// </summary>
        public static string ClaimQuestRewards()
        {
            if (!StardewModdingAPI.Context.IsWorldReady || Game1.eventUp || Game1.activeClickableMenu != null)
                return null;
            var quests = new List<StardewValley.Quests.IQuest>();
            quests.AddRange(Player.questLog);
            quests.AddRange(Player.team.specialOrders);
            var got = new List<string>();
            foreach (var q in quests)
            {
                try
                {
                    if (!q.ShouldDisplayAsComplete() || !q.HasMoneyReward())
                        continue;
                    int money = q.GetMoneyReward();
                    Player.Money += money;
                    q.OnMoneyRewardClaimed();
                    got.Add($"{q.GetName()} {money}g");
                }
                catch
                {
                    // 个别任务类型取不到奖励信息就跳过，不影响别的
                }
            }
            // 领完的任务游戏是在关日志界面时移走的，这里也移走，免得状态里一直挂着“已完成”
            for (int i = Player.questLog.Count - 1; i >= 0; i--)
                if (Player.questLog[i].destroy.Value)
                    Player.questLog.RemoveAt(i);
            return got.Count > 0 ? "领了任务奖励：" + string.Join("、", got) + $"，现在有 {Player.Money}g" : null;
        }

        /// <summary>背包满时直接穿上的装备，等下一次 AutoEquip 一起报给 AI。</summary>
        private static readonly List<string> pendingGearNotes = new();

        /// <summary>装备、武器、工具：独一份，丢了很难再拿到。</summary>
        private static bool IsGear(Item i) => i is Boots or Ring or Hat or Clothing or Tool;

        /// <summary>一格东西大概值多少（整叠）。装备算最贵。</summary>
        private static int StackWorth(Item i) => IsGear(i) ? int.MaxValue / 2 : System.Math.Max(0, i.salePrice()) * System.Math.Max(1, i.Stack);

        /// <summary>
        /// 把东西放进背包。背包满了放不下时不直接丢掉它：
        /// ① 是比身上更好的鞋子、能戴的戒指、没戴帽子时的帽子，直接穿上；
        /// ② 是装备，或者比背包里最不值钱的那一格贵得多，就把最不值钱的那一格丢到脚边，换它进来。
        /// 返回最后掉在地上的东西（可能是换下来的旧鞋、被挤出去的杂物，或者它自己），都放下了返回空列表。
        /// overflow 不为 null 时放不下的东西交给它处理，不丢在地上（比如节日地图是临时的，丢地上节日一结束就没了）。
        /// </summary>
        internal static List<Item> AddOrMakeRoom(Item item, System.Action<Item> overflow = null)
        {
            var onGround = new List<Item>();
            var left = Player.addItemToInventory(item);
            if (left == null)
                return onGround;

            void Drop(Item it)
            {
                onGround.Add(it);
                if (overflow != null)
                    overflow(it);
                else
                    Game1.createItemDebris(it, Player.getStandingPosition(), Player.FacingDirection);
            }

            // ① 直接穿上
            SyncManualEquipState();
            Item displaced = null;
            bool worn = false;
            if (left is Boots b && ShouldAutoEquipBoots(BootsScore(b), Player.boots.Value != null, BootsScore(Player.boots.Value), IsSlotManual(ManualBootsKey)))
            {
                displaced = Player.Equip(b, Player.boots);
                lastObservedBoots = Player.boots.Value;
                SetSlotManual(ManualBootsKey, false);
                pendingGearNotes.Add($"背包满了，直接穿上了 {b.DisplayName}（防御 +{b.defenseBonus.Value}，免疫 +{b.immunityBonus.Value}）");
                worn = true;
            }
            else if (left is Ring r && r.QualifiedItemId != "(O)801" && (Player.leftRing.Value == null || Player.rightRing.Value == null))
            {
                bool toLeft = Player.leftRing.Value == null;
                Player.Equip(r, toLeft ? Player.leftRing : Player.rightRing);
                if (toLeft)
                {
                    lastObservedLeftRing = Player.leftRing.Value;
                    SetSlotManual(ManualLeftRingKey, false);
                }
                else
                {
                    lastObservedRightRing = Player.rightRing.Value;
                    SetSlotManual(ManualRightRingKey, false);
                }
                pendingGearNotes.Add($"背包满了，直接戴上了 {r.DisplayName}");
                worn = true;
            }
            else if (left is Hat h && Player.hat.Value == null)
            {
                Player.Equip(h, Player.hat);
                pendingGearNotes.Add($"背包满了，直接戴上了 {h.DisplayName}");
                worn = true;
            }
            if (worn)
            {
                if (displaced != null && Player.addItemToInventory(displaced) is Item old)
                    Drop(old); // 换下来的旧鞋比身上的差，掉了也不可惜
                return onGround;
            }

            // ② 把最不值钱的一格换出去
            var reserved = ReservedChecker();
            int cheapest = -1, cheapestWorth = int.MaxValue;
            for (int i = 0; i < Player.Items.Count; i++)
            {
                var it = Player.Items[i];
                if (it == null || IsGear(it) || reserved(it) != null || (it is SObject so && so.questItem.Value))
                    continue;
                int w = StackWorth(it);
                if (w < cheapestWorth)
                {
                    cheapest = i;
                    cheapestWorth = w;
                }
            }
            int worth = StackWorth(left);
            bool worthIt = cheapest >= 0 && (IsGear(left) || (worth >= 250 && worth >= cheapestWorth * 3L));
            if (!worthIt)
            {
                Drop(left);
                return onGround;
            }
            var junk = Player.Items[cheapest];
            Player.Items[cheapest] = null;
            var still = Player.addItemToInventory(left);
            Drop(junk);
            if (still != null)
                Drop(still);
            return onGround;
        }

        /// <summary>紧凑版穿戴摘要：鞋/戒/帽 + 箱中有可穿装备提醒，详单用 section=穿戴。</summary>
        public static string GearSummary()
        {
            var boots = Player.boots.Value;
            string bootsText = boots != null ? boots.DisplayName : "无";
            string left = Player.leftRing.Value?.DisplayName ?? "空";
            string right = Player.rightRing.Value?.DisplayName ?? "空";
            string hat = Player.hat.Value?.DisplayName ?? "无";

            bool ringFree = Player.leftRing.Value == null || Player.rightRing.Value == null;
            int chestEquipCount = 0;
            foreach (var (_, _, chest) in AllChests())
            {
                foreach (var it in chest.GetItemsForPlayer())
                {
                    bool better = it is Boots b && BootsScore(b) > BootsScore(boots)
                        || it is Ring r && r.QualifiedItemId != "(O)801" && ringFree
                        || it is Hat && Player.hat.Value == null;
                    if (better)
                        chestEquipCount++;
                }
            }
            string chestHint = chestEquipCount > 0 ? $"；箱中有 {chestEquipCount} 件可穿装备" : "";
            return $"鞋：{bootsText}｜戒：{left}/{right}｜帽：{hat}{chestHint}（详看 section=穿戴）";
        }

        /// <summary>身上穿戴了什么；戒指位空着、箱子里有能穿的更好装备时给出提示。</summary>
        public static string GearOverview()
        {
            var lines = new List<string>();
            var boots = Player.boots.Value;
            lines.Add("鞋子：" + (boots != null ? $"{boots.DisplayName}（防御 +{boots.defenseBonus.Value}，免疫 +{boots.immunityBonus.Value}）" : "没穿"));
            lines.Add($"戒指：{Player.leftRing.Value?.DisplayName ?? "空"}、{Player.rightRing.Value?.DisplayName ?? "空"}");
            lines.Add("帽子：" + (Player.hat.Value?.DisplayName ?? "没戴"));

            // 箱子里放着能穿的：拿到背包里就会自动穿上
            bool ringFree = Player.leftRing.Value == null || Player.rightRing.Value == null;
            var inChests = new List<string>();
            foreach (var (loc, tile, chest) in AllChests())
            {
                foreach (var it in chest.GetItemsForPlayer())
                {
                    bool better = it is Boots b && BootsScore(b) > BootsScore(boots)
                        || it is Ring r && r.QualifiedItemId != "(O)801" && ringFree
                        || it is Hat && Player.hat.Value == null;
                    if (better)
                        inChests.Add($"{it.DisplayName} 在 {loc.NameOrUniqueName} ({tile.X},{tile.Y})");
                }
            }
            if (inChests.Count > 0)
                lines.Add("箱子里有能穿的：" + string.Join("、", inChests.Take(4)) + "。用 take_items 拿到背包里就会自动穿上");

            if (ringFree)
            {
                // 会做的戒指配方（坚固戒指、勇士戒指……）
                var known = Player.craftingRecipes.Keys.Where(k => k.EndsWith("Ring") || k.EndsWith("Band"))
                    .Select(k => { try { return new CraftingRecipe(k).DisplayName; } catch { return k; } }).ToList();
                lines.Add("有戒指位空着：" + (known.Count > 0 ? $"你会做 {string.Join("、", known)}（用 craft，材料不够它会说缺什么）；" : "")
                    + "冒险者公会 AdventureGuild 也卖戒指（open_shop 看价钱）。戒指能加防御、攻击或回血，值得弄一个");
            }
            return string.Join("\n", lines);
        }
    }
}
