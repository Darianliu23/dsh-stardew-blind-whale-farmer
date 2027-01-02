using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;
using StardewValley.Extensions;
using StardewValley.GameData;
using StardewValley.GameData.Objects;
using StardewValley.Locations;
using StardewValley.TokenizableStrings;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        // ───────────────────────── 完美度、怪物讨伐目标 ─────────────────────────
        // 算法照抄 Utility.percentGameComplete 和它调的那些函数，另外把每一项还缺什么列出来（游戏里的追踪器只给百分比）。

        /// <summary>纯逻辑：尚未学会热带咖喱食谱时，按当前姜岛/度假村解锁进度在完美度报告中给出合理指引。</summary>
        internal static string FormatTropicalCurryHint(bool knowsTropicalCurry, bool boatRepaired, bool resortRestored, bool gusVisitingToday)
        {
            if (knowsTropicalCurry)
                return null;
            if (!boatRepaired)
                return "；热带咖喱食谱需后期修船登姜岛并喂 20 核桃解锁度假村后，在格斯随机上岛日去 IslandSouth (14,22) 买（2000g，open_shop shop_id=ResortBar）";
            if (!resortRestored)
                return "；热带咖喱食谱需先在 IslandSouth 喂 20 核桃解锁度假村，再等格斯随机上岛日去 (14,22) 买（2000g，open_shop shop_id=ResortBar）";
            string today = gusVisitingToday ? "（格斯今天就在岛上，约 12:10-17:20 可买！）" : "（需等格斯随机上岛度假日，约 12:10-17:20，留意 get_state 提示）";
            return $"；热带咖喱食谱在姜岛南边度假村酒吧 IslandSouth (14,22) 买（2000g，open_shop shop_id=ResortBar）{today}";
        }

        // 无法直接从 Data/CraftingRecipes 技能/好感字段或 Data/Shops 商店数据算出来的少量特殊制作配方来源（逐条核自 sdv-src 与 Content/Data、Strings）
        internal static readonly Dictionary<string, string> SpecialCraftingRecipeSources = new(StringComparer.OrdinalIgnoreCase)
        {
            // 四项核心完美度配方（Farmer.cs:3641-3643 + mail RarecrowSociety; IslandWest.cs:343-358 / Event.cs:10947 / NPCNames:Birdie; IslandFieldOffice.cs:394-496 + FieldOfficeFinale; SpecialOrders Gunther + guntherBones）
            ["Deluxe Scarecrow"] = "集齐全部 8 个珍奇乌鸦后次日收信解锁",
            ["Fairy Dust"] = "完成姜岛西边海盗妻子贝啼的任务解锁",
            ["Ostrich Incubator"] = "姜岛北边考察站（IslandFieldOffice）捐齐全部 11 件化石并完成 2 项问卷后解锁",
            ["Bone Mill"] = "完成镇上特别订单板冈瑟“历史的碎片”（收集 100 骨头碎片）后次日收信解锁",
            // 其余镇上特别订单板奖励配方（逐条核自 Data/SpecialOrders、Strings/SpecialOrderStrings.zh-CN、Data/mail.zh-CN）
            ["Mini-Obelisk"] = "完成镇上特别订单板法师“奇特物质”后次日收信解锁",
            ["Monster Musk"] = "完成镇上特别订单板法师“五彩胶冻”后次日收信解锁",
            ["Geode Crusher"] = "完成镇上特别订单板克林特“洞穴巡查”后次日收信解锁",
            ["Solar Panel"] = "完成镇上特别订单板卡洛琳“岛屿食材”后次日收信解锁",
            ["Farm Computer"] = "完成镇上特别订单板德米特里厄斯“水生物泛滥”或“生态平衡”后次日收信解锁",
            ["Fiber Seeds"] = "完成镇上特别订单板莱纳斯“社区清理”后次日收信解锁",
            ["Stone Chest"] = "完成镇上特别订单板罗宾“罗宾的资源活动”后次日收信解锁",
            ["Quality Bobber"] = "完成镇上特别订单板威利“需要多汁的虫子！”后解锁",
            // 精通山洞 8 项配方（MasteryTrackerMenu.cs:38-143, 256-258）
            ["Anvil"] = "五项技能全 10 级后在煤矿森林精通山洞领战斗精通解锁",
            ["Mini-Forge"] = "五项技能全 10 级后在煤矿森林精通山洞领战斗精通解锁",
            ["Heavy Furnace"] = "五项技能全 10 级后在煤矿森林精通山洞领采矿精通解锁",
            ["Statue Of The Dwarf King"] = "五项技能全 10 级后在煤矿森林精通山洞领采矿精通解锁",
            ["Statue Of Blessings"] = "五项技能全 10 级后在煤矿森林精通山洞领耕种精通解锁",
            ["Mystic Tree Seed"] = "五项技能全 10 级后在煤矿森林精通山洞领采集精通解锁",
            ["Treasure Totem"] = "五项技能全 10 级后在煤矿森林精通山洞领采集精通解锁",
            ["Challenge Bait"] = "五项技能全 10 级后在煤矿森林精通山洞领钓鱼精通解锁",
        };

        private static readonly string[] KeyCraftingSourcePriority =
            { "Deluxe Scarecrow", "Fairy Dust", "Ostrich Incubator", "Bone Mill" };

        private static readonly Dictionary<string, string> CraftingShopNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Carpenter"] = "木匠铺（ScienceHouse）",
            ["SeedShop"] = "皮埃尔杂货店（SeedShop）",
            ["FishShop"] = "威利鱼店（FishShop）",
            ["AnimalShop"] = "玛妮牧场（AnimalShop）",
            ["Blacksmith"] = "铁匠铺（Blacksmith）",
            ["Saloon"] = "星之果实餐吧（Saloon）",
            ["Dwarf"] = "矿洞矮人（Mine）",
            ["ShadowShop"] = "下水道科罗布斯（Sewer）",
            ["DesertTrade"] = "沙漠商人（Desert）",
            ["IslandTrade"] = "姜岛商人（IslandNorth）",
            ["QiGemShop"] = "齐先生核桃房（QiNutRoom）",
            ["VolcanoShop"] = "火山 5 层矮人（VolcanoDungeon5）",
            ["Traveler"] = "旅行货车（煤矿森林周五/周日）",
            ["Festival_SpiritEve"] = "万灵节摊位",
            ["Festival_SpiritsEve_Pierre"] = "万灵节皮埃尔摊位",
            ["Festival_FlowerDance"] = "花舞节摊位",
            ["Festival_FlowerDance_Pierre"] = "花舞节皮埃尔摊位",
            ["Festival_IceFestival"] = "冰雪节摊位",
            ["Festival_StardewValleyFair_StarTokens"] = "展览会星星币摊位",
            ["DesertFestival_CalicoEggMerchant"] = "沙漠节三花蛋商人",
        };

        /// <summary>纯逻辑：解析 CraftingRecipes 第 5 段条件字段（技能等级 / 好感来信）。</summary>
        internal static string ParseRecipeConditionSource(string conditionField, Func<string, string> npcNameLookup = null)
        {
            if (string.IsNullOrWhiteSpace(conditionField))
                return null;
            string[] parts = conditionField.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return null;
            string head = parts[0].ToLowerInvariant();
            if (head == "default")
                return "开局默认自带";
            static string SkillZh(string s) => s?.ToLowerInvariant() switch
            {
                "farming" => "耕种",
                "fishing" => "钓鱼",
                "foraging" => "采集",
                "mining" => "采矿",
                "combat" => "战斗",
                _ => null
            };
            if (head == "s" && parts.Length >= 3 && SkillZh(parts[1]) is string sk1 && int.TryParse(parts[2], out int lv1))
                return $"{sk1} {lv1} 级解锁";
            if (parts.Length >= 2 && SkillZh(head) is string sk2 && int.TryParse(parts[1], out int lv2))
                return $"{sk2} {lv2} 级解锁";
            if (head == "f" && parts.Length >= 3 && int.TryParse(parts[2], out int hearts))
            {
                string npc = npcNameLookup?.Invoke(parts[1]) ?? parts[1];
                return $"{npc} {hearts} 心好感后收信解锁";
            }
            return null;
        }

        /// <summary>
        /// 结合游戏实时数据（Data/CraftingRecipes 技能与好感字段、Data/Shops 配方商品）和少量不可推导表，返回单个制作配方的简短来源说明；查不到返回 null。
        /// </summary>
        internal static string DescribeCraftingRecipeSource(string recipeKey)
        {
            if (string.IsNullOrWhiteSpace(recipeKey))
                return null;
            // 1. Data/CraftingRecipes 技能 / 好感条件
            if (CraftingRecipe.craftingRecipes != null && CraftingRecipe.craftingRecipes.TryGetValue(recipeKey, out string raw))
            {
                string[] fields = raw.Split('/');
                if (ParseRecipeConditionSource(ArgUtility.Get(fields, 4), name => Game1.getCharacterFromName(name)?.displayName ?? name) is string condSrc)
                    return condSrc;
                // 2. Data/Shops 实时扫描（匹配 IsRecipe 且产出物 QualifiedItemId 吻合）
                string outId = ArgUtility.SplitBySpaceAndGet(ArgUtility.Get(fields, 2), 0);
                bool big = ArgUtility.Get(fields, 3)?.Equals("true", StringComparison.OrdinalIgnoreCase) == true;
                if (!string.IsNullOrEmpty(outId))
                {
                    string qualified = outId.StartsWith("(") ? outId : (big ? "(BC)" : "(O)") + outId;
                    try
                    {
                        foreach (var (shopId, shopData) in DataLoader.Shops(Game1.content))
                        {
                            if (shopData?.Items == null)
                                continue;
                            var hit = shopData.Items.FirstOrDefault(it => it != null && it.IsRecipe
                                && (string.Equals(it.ItemId, qualified, StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(it.ItemId, outId, StringComparison.OrdinalIgnoreCase)));
                            if (hit == null)
                                continue;
                            string shopLabel = CraftingShopNames.TryGetValue(shopId, out string zh) ? zh : shopId;
                            if (!string.IsNullOrEmpty(hit.TradeItemId))
                            {
                                string tradeName = ItemRegistry.GetDataOrErrorItem(hit.TradeItemId)?.DisplayName ?? hit.TradeItemId;
                                int qty = hit.TradeItemAmount > 0 ? hit.TradeItemAmount : 1;
                                return $"在{shopLabel}用 {tradeName}x{qty} 换配方";
                            }
                            string unit = shopData.Currency switch { 1 => "星星币", 2 => "齐币", 4 => "齐钻", _ => "g" };
                            return hit.Price > 0 ? $"在{shopLabel}花 {hit.Price}{unit} 买配方" : $"在{shopLabel}买配方";
                        }
                    }
                    catch
                    {
                        // 离线单测或数据未载入时跳过商店扫描，回退小表
                    }
                }
            }
            // 3. 无法从技能/好感/商店数据推导的特殊来源小表
            return SpecialCraftingRecipeSources.TryGetValue(recipeKey, out string special) ? special : null;
        }

        /// <summary>纯逻辑：在完美度报告中为未学会的制作配方精选并格式化简短来源（优先 4 项易卡点配方，上限 maxItems，已学会的不传入故不显示）。</summary>
        internal static string FormatUnlearnedCraftingSources(
            IReadOnlyList<(string key, string displayName, string source)> unlearnedWithSources,
            int maxItems,
            bool showDetailHint)
        {
            if (unlearnedWithSources == null || unlearnedWithSources.Count == 0 || maxItems <= 0)
                return null;
            var picked = unlearnedWithSources
                .Where(x => !string.IsNullOrWhiteSpace(x.source))
                .OrderBy(x =>
                {
                    int idx = Array.FindIndex(KeyCraftingSourcePriority, k => k.Equals(x.key, StringComparison.OrdinalIgnoreCase));
                    return idx >= 0 ? idx : (SpecialCraftingRecipeSources.ContainsKey(x.key) ? 100 : 200);
                })
                .Take(maxItems)
                .ToList();
            if (picked.Count == 0)
                return null;
            string body = string.Join("；", picked.Select(x => $"{x.displayName}（{x.source}）"));
            string tail = unlearnedWithSources.Count > picked.Count
                ? (showDetailHint ? "（查其余未学会配方来源可直接试 craft 配方名 或看 perfection detail=crafting）" : "（查其余未学会配方来源可直接试 craft 配方名）")
                : "";
            return $"；部分来源：{body}{tail}";
        }

        private static string Names(List<string> list, int max = 25) =>
            list.Count == 0 ? "无" : string.Join("、", list.Take(max)) + (list.Count > max ? $" 等 {list.Count} 项" : "");

        public IEnumerable<object> Perfection(string detail)
        {
            var who = Player;
            string d = detail?.Trim().ToLowerInvariant() ?? "";
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"完美度 {Utility.percentGameComplete() * 100f:0.#}%（满 100% 后睡一晚，第二天去铁路西北角上山顶看结局）");

            // 出货
            var notShipped = new List<string>();
            int shipTotal = 0;
            foreach (var data in ItemRegistry.GetObjectTypeDefinition().GetAllData())
                if (data.Category != -7 && data.Category != -2 && StardewValley.Object.isPotentialBasicShipped(data.ItemId, data.Category, data.ObjectType))
                {
                    shipTotal++;
                    if (!who.basicShipped.ContainsKey(data.ItemId))
                        notShipped.Add(data.DisplayName);
                }
            sb.AppendLine($"- 出货（15%）：{shipTotal - notShipped.Count}/{shipTotal}" + (d == "ship" ? "，没出过：" + Names(notShipped, 200) : notShipped.Count > 0 ? "，没出过：" + Names(notShipped, 12) : ""));

            // 方尖碑、黄金时钟
            var obelisks = new[] { ("Earth Obelisk", "山地"), ("Water Obelisk", "海滩"), ("Desert Obelisk", "沙漠"), ("Island Obelisk", "姜岛") };
            var missingOb = obelisks.Where(o => !Game1.IsBuildingConstructed(o.Item1)).Select(o => o.Item2 + "方尖碑").ToList();
            sb.AppendLine($"- 方尖碑（4%）：{4 - missingOb.Count}/4" + (missingOb.Count > 0 ? "，缺 " + string.Join("、", missingOb) + "（build 找法师建）" : ""));
            sb.AppendLine("- 黄金时钟（10%）：" + (Game1.IsBuildingConstructed("Gold Clock") ? "已建" : "没建（build Gold Clock 找法师建，1000 万金）"));

            // 怪物讨伐
            bool slayerDone = who.hasCompletedAllMonsterSlayerQuests.Value || AdventureGuild.areAllMonsterSlayerQuestsComplete();
            sb.AppendLine("- 怪物讨伐（10%）：" + (slayerDone ? "全部完成" : "还没完成：" + string.Join("；", SlayerGoals().Where(g => !g.done).Select(g => $"{g.name} {g.kills}/{g.count}"))));

            // 好感
            var friendsLeft = new List<string>();
            int friendTotal = 0;
            foreach (var (key, data) in Game1.characterData)
            {
                if (!data.PerfectionScore || GameStateQuery.IsImmutablyFalse(data.CanSocialize))
                    continue;
                friendTotal++;
                int need = (data.CanBeRomanced ? 8 : 10) * 250;
                int have = who.friendshipData.TryGetValue(key, out var f) && f != null ? f.Points : 0;
                if (have < need)
                    friendsLeft.Add($"{TokenParser.ParseText(data.DisplayName) ?? key} {have / 250}/{need / 250}心" + (who.friendshipData.ContainsKey(key) ? "" : "(没见过)"));
            }
            sb.AppendLine($"- 好感（11%）：{friendTotal - friendsLeft.Count}/{friendTotal} 人满心" + (friendsLeft.Count > 0 ? "，还差：" + Names(friendsLeft, d == "friends" ? 200 : 15) : ""));

            // 技能
            string[] skillNames = { "耕种", "钓鱼", "采集", "采矿", "战斗" };
            var lowSkills = Enumerable.Range(0, 5).Where(i => who.GetUnmodifiedSkillLevel(i) < 10).Select(i => $"{skillNames[i]} {who.GetUnmodifiedSkillLevel(i)} 级").ToList();
            sb.AppendLine("- 五项技能 10 级（5%）：" + (lowSkills.Count == 0 ? "都满了" : "还差 " + string.Join("、", lowSkills)));

            // 星之果实
            int museumTotal = Knowledge.MuseumCollection()?.Count ?? 95;
            string woodsStatueWhere = Game1.getLocationFromName("Woods") is StardewValley.Locations.Woods pw
                && Observer.FindWoodsStatueTile(pw) is Microsoft.Xna.Framework.Point wsp
                ? $"秘密森林 Woods ({wsp.X},{wsp.Y}) 的老大师卡诺利雕像前拿着宝石甜莓 interact（眼睛变红后再 interact 领星之果实）"
                : "秘密森林（Woods）的老大师卡诺利雕像前拿着宝石甜莓 interact（眼睛变红后再 interact 领星之果实）";
            var drops = new (string mail, string where)[]
            {
                ("CF_Fair", "秋 16 日展览会用 2000 星星币换"),
                ("CF_Fish", "钓齐鱼类图鉴后威利来信送"),
                ("CF_Mines", "矿井 100 层的宝箱"),
                ("CF_Sewer", "下水道科罗布斯那里 20000 金买（open_shop）"),
                ("museumComplete", $"博物馆捐齐 {museumTotal} 件"),
                ("CF_Spouse", "配偶或室友好感很高时送"),
                ("CF_Statue", woodsStatueWhere),
            };
            bool allDrops = Utility.foundAllStardrops(who);
            var missDrops = drops.Where(s => !(who.hasOrWillReceiveMail(s.mail) || (s.mail == "CF_Mines" && who.chestConsumedMineLevels.GetValueOrDefault(100, false)))).Select(s => s.where).ToList();
            sb.AppendLine($"- 星之果实（10%）：{(allDrops ? 7 : 7 - missDrops.Count)}/7" + (!allDrops && missDrops.Count > 0 ? "，还差：" + string.Join("；", missDrops) : ""));

            // 烹饪
            var notLearned = new List<string>();
            var notCooked = new List<string>();
            foreach (var (key, value) in CraftingRecipe.cookingRecipes)
            {
                string name = new CraftingRecipe(key, true).DisplayName;
                if (!who.cookingRecipes.ContainsKey(key))
                    notLearned.Add(name);
                else if (!who.recipesCooked.ContainsKey(ArgUtility.SplitBySpaceAndGet(ArgUtility.Get(value.Split('/'), 2), 0)))
                    notCooked.Add(name);
            }
            int cookTotal = CraftingRecipe.cookingRecipes.Count, cookMax = d == "cooking" ? 200 : 12;
            bool resortUnlocked = Exits.BoatRepaired && Game1.getLocationFromName("IslandSouth") is IslandSouth prefIsouth && Exits.IslandResortRestored(prefIsouth);
            string curryHint = FormatTropicalCurryHint(
                who.cookingRecipes.ContainsKey("Tropical Curry"),
                Exits.BoatRepaired,
                resortUnlocked,
                Game1.IsVisitingIslandToday("Gus"));
            sb.AppendLine($"- 烹饪（10%）：{cookTotal - notLearned.Count - notCooked.Count}/{cookTotal}"
                + (notCooked.Count > 0 ? "；会做没做过：" + Names(notCooked, cookMax) : "")
                + (notLearned.Count > 0 ? "；还没学会：" + Names(notLearned, cookMax) : "")
                + (curryHint ?? ""));

            // 制作
            var craftNotLearned = new List<string>();
            var craftNotLearnedWithSources = new List<(string key, string displayName, string source)>();
            var craftNotMade = new List<string>();
            foreach (string key in CraftingRecipe.craftingRecipes.Keys)
            {
                if (key == "Wedding Ring")
                    continue;
                string name = new CraftingRecipe(key, false).DisplayName;
                if (!who.craftingRecipes.TryGetValue(key, out int made))
                {
                    craftNotLearned.Add(name);
                    if (DescribeCraftingRecipeSource(key) is string src)
                        craftNotLearnedWithSources.Add((key, name, src));
                }
                else if (made <= 0)
                    craftNotMade.Add(name);
            }
            int craftTotal = CraftingRecipe.craftingRecipes.Count - 1, craftMax = d == "crafting" ? 200 : 12;
            string craftSourceHint = FormatUnlearnedCraftingSources(
                craftNotLearnedWithSources,
                maxItems: d == "crafting" ? 8 : 4,
                showDetailHint: d != "crafting");
            sb.AppendLine($"- 制作（10%）：{craftTotal - craftNotLearned.Count - craftNotMade.Count}/{craftTotal}"
                + (craftNotMade.Count > 0 ? "；会做没做过：" + Names(craftNotMade, craftMax) : "")
                + (craftNotLearned.Count > 0 ? "；还没学会：" + Names(craftNotLearned, craftMax) : "")
                + (craftSourceHint ?? ""));

            // 钓鱼
            var notCaught = new List<string>();
            int fishTotal = 0;
            foreach (var data in ItemRegistry.GetObjectTypeDefinition().GetAllData())
                if (data.ObjectType == "Fish" && !(data.RawData is ObjectData { ExcludeFromFishingCollection: true }))
                {
                    fishTotal++;
                    if (!who.fishCaught.ContainsKey(data.QualifiedItemId))
                        notCaught.Add(data.DisplayName);
                }
            sb.AppendLine($"- 钓鱼（10%）：{fishTotal - notCaught.Count}/{fishTotal}" + (notCaught.Count > 0 ? "，没钓过：" + Names(notCaught, d == "fish" ? 200 : 15) : ""));

            // 金色核桃
            int walnuts = Game1.netWorldState.Value.GoldenWalnutsFound;
            sb.AppendLine($"- 金色核桃（5%）：{Math.Min(walnuts, 130)}/130");

            if (d is "" or "all")
                sb.Append("（某一项想看完整清单：detail 传 ship / friends / cooking / crafting / fish）");
            yield return ActionResult.Success(sb.ToString().TrimEnd());
        }

        /// <summary>
        /// 判断某项怪物讨伐目标的奖励是否已领取。
        /// 游戏原版 <see cref="AdventureGuild.HasCollectedReward"/> 只检查 <c>Gil_&lt;id&gt;</c>，
        /// 但该标记仅在玩家从奖励框拿走物品时由 <see cref="AdventureGuild.OnRewardCollected"/> 写入；
        /// 无物品奖励的目标（如熔岩精灵 <c>FlameSpirits</c>，奖励是 Marlon 的电话号码）不会弹奖励框，
        /// 而是由 <c>AdventureGuild.gil()</c> 直接写入 RewardFlag/RewardFlagAll/RewardMail/RewardMailAll，
        /// 因此需要一并检查这些邮件/标记，避免已领后仍被反复提示去找 Gil。
        /// </summary>
        internal static bool HasCollectedSlayerReward(Farmer player, string id, MonsterSlayerQuestData goal) =>
            player != null && HasCollectedSlayerReward(id, goal, player.mailReceived.Contains, player.hasOrWillReceiveMail);

        internal static bool HasCollectedSlayerReward(
            string id,
            MonsterSlayerQuestData goal,
            Func<string, bool> hasMailReceived,
            Func<string, bool> hasOrWillReceiveMail)
        {
            if (hasMailReceived("Gil_" + id))
                return true;
            if (goal == null || !string.IsNullOrEmpty(goal.RewardItemId))
                return false;
            bool hasTrackable = false;
            if (!string.IsNullOrEmpty(goal.RewardFlag))
            {
                hasTrackable = true;
                if (!hasOrWillReceiveMail(goal.RewardFlag))
                    return false;
            }
            if (!string.IsNullOrEmpty(goal.RewardFlagAll))
            {
                hasTrackable = true;
                if (!hasOrWillReceiveMail(goal.RewardFlagAll))
                    return false;
            }
            if (!string.IsNullOrEmpty(goal.RewardMail))
            {
                hasTrackable = true;
                if (!hasOrWillReceiveMail(goal.RewardMail))
                    return false;
            }
            if (!string.IsNullOrEmpty(goal.RewardMailAll))
            {
                hasTrackable = true;
                if (!hasOrWillReceiveMail(goal.RewardMailAll))
                    return false;
            }
            if (!string.IsNullOrEmpty(goal.RewardDialogue) && !string.IsNullOrEmpty(goal.RewardDialogueFlag))
            {
                hasTrackable = true;
                if (!hasMailReceived(goal.RewardDialogueFlag))
                    return false;
            }
            return hasTrackable || string.IsNullOrEmpty(goal.RewardDialogue);
        }

        private static List<(string id, string name, int kills, int count, bool done, bool collected)> SlayerGoals()
        {
            var list = new List<(string, string, int, int, bool, bool)>();
            foreach (var (id, goal) in DataLoader.MonsterSlayerQuests(Game1.content))
            {
                int kills = goal.Targets?.Sum(t => Game1.stats.getMonstersKilled(t)) ?? 0;
                list.Add((id, TokenParser.ParseText(goal.DisplayName), kills, goal.Count, AdventureGuild.IsComplete(goal), HasCollectedSlayerReward(Player, id, goal)));
            }
            return list;
        }

        /// <summary>冒险家公会有完成了还没领的讨伐奖励时的提示；没有返回 null。</summary>
        public static string SlayerRewardHint()
        {
            if (!Player.mailReceived.Contains("guildMember"))
                return null;
            var ready = SlayerGoals().Where(g => g.done && !g.collected).Select(g => g.name).ToList();
            return ready.Count == 0 ? null
                : $"冒险家公会：讨伐目标 {string.Join("、", ready)} 已完成、奖励还没领，用 interact npc=Gil 领（Gil 坐在冒险家公会里，会自动走过去点他）";
        }

        // 冒险家公会里 Gil 不是普通的 NPC（不在地图的人物列表里），游戏是点他坐的那几格（Buildings 层这些图块）跟他说话领奖励
        private static readonly int[] GilTileIndexes = { 1291, 1292, 1355, 1356, 1357, 1358 };

        internal static bool IsGilName(string name) =>
            !string.IsNullOrWhiteSpace(name) && (name.Trim().Equals("Gil", StringComparison.OrdinalIgnoreCase) || name.Trim() == "吉尔");

        /// <summary>走到冒险家公会 Gil 的椅子旁边点他：有完成没领的讨伐目标就领奖励、把奖励物品收进背包。</summary>
        public IEnumerable<object> TalkToGil()
        {
            if (Loc is not AdventureGuild)
            {
                var go = new Outcome();
                foreach (var s in TravelInner("AdventureGuild", go))
                    yield return s;
                if (!go.Ok || Loc is not AdventureGuild)
                {
                    yield return ActionResult.Fail($"去冒险家公会找 Gil 失败：{go.Message}");
                    yield break;
                }
            }
            var guild = (AdventureGuild)Loc;
            var gilTiles = new List<Microsoft.Xna.Framework.Point>();
            int w = Pathfinder.MapWidth(guild), h = Pathfinder.MapHeight(guild);
            for (int x = 0; x < w; x++)
                for (int y = 0; y < h; y++)
                    if (Array.IndexOf(GilTileIndexes, guild.getTileIndexAt(x, y, "Buildings", "1")) >= 0)
                        gilTiles.Add(new Microsoft.Xna.Framework.Point(x, y));
            // 兜底：若模组调整了图块集编号，扫描 Buildings 层所有图块集
            if (gilTiles.Count == 0 && guild.Map?.GetLayer("Buildings") is { } bldg)
            {
                for (int x = 0; x < w; x++)
                    for (int y = 0; y < h; y++)
                        if (bldg.Tiles[x, y] is { } t && Array.IndexOf(GilTileIndexes, t.TileIndex) >= 0)
                            gilTiles.Add(new Microsoft.Xna.Framework.Point(x, y));
            }
            if (gilTiles.Count == 0)
            {
                yield return ActionResult.Fail("在冒险家公会里没找到 Gil 坐的位置");
                yield break;
            }
            var o = new Outcome();
            foreach (var s in GoAdjacentToAny(gilTiles, o))
                yield return s;
            if (!o.Ok)
            {
                yield return ActionResult.Fail($"走不到 Gil 旁边：{o.Message}");
                yield break;
            }
            var me = Player.TilePoint;
            var tile = gilTiles.OrderBy(t => Util.Manhattan(t, me)).First();
            Player.faceGeneralDirection(new Microsoft.Xna.Framework.Vector2(tile.X, tile.Y) * 64f);
            var ready = SlayerGoals().Where(g => g.done && !g.collected).Select(g => g.name).ToList();
            guild.checkAction(new xTile.Dimensions.Location(tile.X, tile.Y), Game1.viewport, Player);
            foreach (var s in WaitTicks(15))
                yield return s;
            string said = Game1.activeClickableMenu is StardewValley.Menus.DialogueBox db ? db.getCurrentString() : "";
            // 有奖励台词时先说话，说完才弹奖励界面
            foreach (var s in ClickThroughDialogue(_ => 0))
                yield return s;
            foreach (var s in WaitTicks(10))
                yield return s;
            var got = new List<string>();
            var dropped = new List<string>();
            if (Game1.activeClickableMenu is StardewValley.Menus.ItemGrabMenu grab)
                dropped = GrabAll(grab, got);
            foreach (var s in CloseDialogues())
                yield return s;
            if (ready.Count == 0)
            {
                yield return ActionResult.Success($"跟 Gil 说了话，没有完成了还没领的讨伐奖励{(said != "" ? "。他说：" + said.Replace("^", " ") : "")}（讨伐进度用 monster_goals 看）");
                yield break;
            }
            var still = SlayerGoals().Where(g => g.done && !g.collected).Select(g => g.name).ToList();
            string msg = $"找 Gil 领了讨伐奖励（{string.Join("、", ready)}）";
            if (got.Count > 0)
                msg += "，拿到 " + string.Join("、", got);
            else if (dropped.Count == 0 && still.Count == 0 && said != "")
                msg += "。Gil 说：" + said.Replace("^", " ");
            if (dropped.Count > 0)
                msg += $"；背包满了，{string.Join("、", dropped)} 掉在脚边，空出位置走过去捡";
            if (still.Count > 0)
                msg += $"；{string.Join("、", still)} 的奖励还没领到，再 interact npc=Gil 一次";
            yield return ActionResult.Success(msg);
        }

        public IEnumerable<object> MonsterGoals()
        {
            var goals = SlayerGoals();
            var lines = goals.Select(g => $"- {g.name}：{Math.Min(g.kills, g.count)}/{g.count}" + (g.collected ? "（奖励已领）" : g.done ? "（完成了，奖励没领，找 Gil）" : ""));
            string head = goals.All(g => g.done) ? "怪物讨伐目标全部完成（完美度这项 10% 拿到了）" : $"怪物讨伐目标 {goals.Count(g => g.done)}/{goals.Count} 完成";
            yield return ActionResult.Success(head + "：\n" + string.Join("\n", lines)
                + "\n（完成后去冒险家公会 AdventureGuild 找 Gil 领奖励：interact npc=Gil，会自动走过去点他坐的位置）");
        }
    }
}
