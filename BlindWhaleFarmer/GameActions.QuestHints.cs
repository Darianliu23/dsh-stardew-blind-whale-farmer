using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.GameData.FarmAnimals;
using StardewValley.GameData.Machines;
using StardewValley.Quests;
using StardewValley.TokenizableStrings;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        internal const string QuestSeenPrefix = "BlindWhaleFarmer/QuestSeen/";
        internal const int QuestOverdueDays = 14;
        private const string LegacyQuestSeenPrefix = "Darian.BlindWhaleFarmer/quest-seen/";

        internal static string QuestSeenKey(string questId) => QuestSeenPrefix + questId;

        private static void SyncQuestSeenCore(
            IEnumerable<string> existingKeys,
            Func<string, string> getValue,
            Action<string, string> setValue,
            Action<string> removeKey,
            IEnumerable<string> currentQuestIds,
            int today)
        {
            var activeKeys = new HashSet<string>(StringComparer.Ordinal);
            if (currentQuestIds != null)
            {
                foreach (string id in currentQuestIds)
                {
                    if (!string.IsNullOrEmpty(id))
                        activeKeys.Add(QuestSeenKey(id));
                }
            }
            // 迁移 v1.1.34~v1.1.41 的旧键 Darian.BlindWhaleFarmer/quest-seen/<questType>/<id>
            foreach (string legacyKey in existingKeys
                .Where(k => k.StartsWith(LegacyQuestSeenPrefix, StringComparison.Ordinal))
                .ToArray())
            {
                int lastSlash = legacyKey.LastIndexOf('/');
                string legacyId = lastSlash >= LegacyQuestSeenPrefix.Length - 1
                    ? legacyKey.Substring(lastSlash + 1)
                    : null;
                if (!string.IsNullOrEmpty(legacyId))
                {
                    string newKey = QuestSeenKey(legacyId);
                    if (activeKeys.Contains(newKey)
                        && int.TryParse(getValue(legacyKey), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int legacyDay)
                        && legacyDay >= 0)
                    {
                        int chosen = legacyDay;
                        if (int.TryParse(getValue(newKey), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int existingDay)
                            && existingDay >= 0)
                            chosen = Math.Min(existingDay, legacyDay);
                        setValue(newKey, chosen.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                }
                removeKey(legacyKey);
            }
            foreach (string key in existingKeys
                .Where(k => k.StartsWith(QuestSeenPrefix, StringComparison.Ordinal) && !activeKeys.Contains(k))
                .ToArray())
                removeKey(key);
            string todayStr = today.ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (string key in activeKeys)
            {
                if (getValue(key) == null)
                    setValue(key, todayStr);
            }
        }

        /// <summary>
        /// 同步当前 questLog 与 modData 的首次出现日：迁移旧键、新出现的任务记今天（同 id 只记一次）、已消失的任务删键。
        /// </summary>
        internal static void SyncQuestSeen(IDictionary<string, string> modData, IEnumerable<string> currentQuestIds, int today)
        {
            if (modData == null)
                return;
            SyncQuestSeenCore(
                modData.Keys,
                k => modData.TryGetValue(k, out string v) ? v : null,
                (k, v) => modData[k] = v,
                k => modData.Remove(k),
                currentQuestIds,
                today);
        }

        // Story and mail quests don't normally record an acceptance date in vanilla.
        // Remember the first day we see each quest in questLog on this farmer's save.
        internal static void RecordOpenQuests()
        {
            if (Player?.modData == null || Player.questLog == null || Game1.Date == null)
                return;
            var modData = Player.modData;
            SyncQuestSeenCore(
                modData.Keys,
                k => modData.TryGetValue(k, out string v) ? v : null,
                (k, v) => modData[k] = v,
                k => modData.Remove(k),
                Player.questLog.Select(q => q?.id?.Value),
                Game1.Date.TotalDays);
        }

        internal static int QuestOverdueElapsed(bool completed, bool timed, int today, int firstSeen)
        {
            if (completed || timed || firstSeen < 0)
                return 0;
            int elapsed = today - firstSeen;
            return elapsed >= QuestOverdueDays ? elapsed : 0;
        }

        internal static int QuestOverdueElapsed(Quest q)
        {
            if (q == null || q.completed.Value || q.IsTimedQuest() || string.IsNullOrEmpty(q.id.Value))
                return 0;
            if (Player?.modData == null
                || !Player.modData.TryGetValue(QuestSeenKey(q.id.Value), out string day)
                || !int.TryParse(day, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int firstSeen))
                return 0;
            return QuestOverdueElapsed(completed: false, timed: false, Game1.Date.TotalDays, firstSeen);
        }

        internal static string QuestReminderLabel(bool timed, int remaining, int today, int accepted, int firstSeen)
        {
            if (timed && remaining is >= 0 and <= 1)
                return remaining == 0 ? "今天到期" : "仅剩 1 天";
            return null;
        }

        internal static string QuestReminder(Quest q)
        {
            if (q.completed.Value)
                return null;
            return QuestReminderLabel(q.IsTimedQuest(), q.GetDaysLeft(), Game1.Date.TotalDays, q.dayQuestAccepted.Value, -1);
        }

        internal static bool RecipeProduces(string rawRecipe, string itemId, bool cooking)
        {
            var fields = rawRecipe.Split('/');
            if (fields.Length < 3)
                return false;
            string kind = !cooking && fields.Length > 3 && bool.TryParse(fields[3], out bool big) && big ? "(BC)" : "(O)";
            var tokens = fields[2].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length; i += 2)
                if ((tokens[i].StartsWith('(') ? tokens[i] : kind + tokens[i]) == itemId)
                    return true;
            return false;
        }

        private static string RecipeUnlock(string key, string raw, bool cooking)
        {
            if (CraftingRecipe.TryParseLevelRequirement(key, raw, cooking, out int skill, out int level, logErrors: false))
            {
                string skillName = Farmer.getSkillNameFromIndex(skill) switch
                {
                    "Farming" => "耕种",
                    "Fishing" => "钓鱼",
                    "Foraging" => "采集",
                    "Mining" => "采矿",
                    "Combat" => "战斗",
                    string other => other
                };
                return $"{skillName} {level} 级解锁";
            }
            var fields = raw.Split('/');
            string unlock = fields.ElementAtOrDefault(cooking ? 3 : 4);
            var tokens = unlock?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens is { Length: >= 3 } && tokens[0] == "f" && int.TryParse(tokens[^1], out int hearts))
                return $"和{NpcName(string.Join(" ", tokens.Skip(1).SkipLast(1)))}达到 {hearts} 心";
            return "须先学配方（查看信件、商店或技能奖励）";
        }

        private static string RecipeStep(string itemId, bool cooking)
        {
            var known = cooking ? Player.cookingRecipes : Player.craftingRecipes;
            var recipes = cooking ? DataLoader.CookingRecipes(Game1.content) : DataLoader.CraftingRecipes(Game1.content);
            var recipe = recipes.Where(p => RecipeProduces(p.Value, itemId, cooking))
                .OrderByDescending(p => known.ContainsKey(p.Key)).FirstOrDefault();
            if (recipe.Key == null)
                return null;
            var ingredients = recipe.Value.Split('/')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var needed = new List<string>();
            for (int i = 0; i + 1 < ingredients.Length; i += 2)
                needed.Add($"{ingredients[i + 1]} 个{RecipeIngredientName(ingredients[i], (CraftingRecipe)null)}");
            string unlock = known.ContainsKey(recipe.Key) ? "" : RecipeUnlock(recipe.Key, recipe.Value, cooking) + "，再 ";
            string kitchen = cooking ? "在升级过的农舍厨房用 " : "";
            return $"{unlock}{kitchen}{(cooking ? "cook" : "craft")} recipe=\"{recipe.Key}\""
                + (needed.Count > 0 ? $"（材料：{string.Join("、", needed)}）" : "");
        }

        private static bool SameQuestItem(string raw, string id) =>
            !string.IsNullOrWhiteSpace(raw) && (raw == id || "(O)" + raw == id);

        private static string AnimalProductStep(Func<string, bool> matches)
        {
            foreach (var (type, data) in DataLoader.FarmAnimals(Game1.content))
            {
                bool normal = data.ProduceItemIds?.Any(p => matches(p.ItemId)) == true;
                var deluxe = data.DeluxeProduceItemIds?.FirstOrDefault(p => matches(p.ItemId));
                if (!normal && deluxe == null)
                    continue;
                string animal = TokenParser.ParseText(data.DisplayName);
                string houseId = data.RequiredBuilding ?? data.House;
                string house = houseId != null && Game1.buildingData.TryGetValue(houseId, out var building)
                    ? TokenParser.ParseText(building.Name) : houseId;
                string ready = $"{animal}（buy_animal type={type}{(house != null ? $"，需{house}" : "")}，成熟需 {data.DaysToMature} 天）";
                if (!normal)
                    ready += $"，要达到至少 {Math.Max(data.DeluxeProduceMinimumFriendship, deluxe.MinimumFriendship)} 好感才可能产高级品";
                if (data.HarvestType == FarmAnimalHarvestType.DigUp)
                    return $"由成年{ready}在非冬季、非雨天出门拱出；用 care_animals door=open 放它出去，在农场用 forage 捡";
                return $"由成年{ready}生产；用 care_animals 收{(string.IsNullOrEmpty(data.HarvestTool) ? "" : $"（需要 {data.HarvestTool}）")}";
            }
            return null;
        }

        private static string GatherItemStep(string itemId)
        {
            if (AnimalProductStep(raw => SameQuestItem(raw, itemId)) is string animal)
                return animal;
            foreach (var (seed, data) in DataLoader.Crops(Game1.content))
            {
                if (SameQuestItem(data.HarvestItemId, itemId))
                    return $"种{Util.ObjectName(seed)}，{string.Join("、", data.Seasons.Select(s => Util.SeasonName(s.ToString().ToLowerInvariant())))}可种，约 {data.DaysInPhase.Sum()} 天后 harvest_crops";
            }
            var forage = DataLoader.Locations(Game1.content)
                .SelectMany(p => (p.Value.Forage ?? new()).Where(f => SameQuestItem(f.ItemId, itemId) && f.Chance > 0)
                    .Select(f => $"{p.Key}{(f.Season is Season s ? $"（{Util.SeasonName(s.ToString().ToLowerInvariant())}季）" : "")}"))
                .Distinct().Take(3).ToArray();
            if (forage.Length > 0)
                return $"到 {string.Join("、", forage)} 用 forage 找";
            return itemId switch
            {
                "(O)388" => "用 use_tool tool=axe 砍树或树枝",
                "(O)390" => "用 use_tool tool=pickaxe 敲石头",
                "(O)709" => "用铜斧砍大树桩或钢斧砍大圆木，可去秘密森林找会刷新的树桩",
                "(O)378" or "(O)380" or "(O)384" => "到矿井用 explore_mine 找对应矿点，再用 use_tool tool=pickaxe 敲矿",
                "(O)382" => "敲岩石、打煤精灵，或去铁匠铺买煤",
                _ => null
            };
        }

        private static string MachineItemStep(string itemId)
        {
            foreach (var (id, data) in DataLoader.Machines(Game1.content))
            {
                foreach (var rule in data.OutputRules ?? new())
                {
                    if (rule.OutputItem?.Any(o => !o.IsRecipe && SameQuestItem(o.ItemId, itemId)) != true)
                        continue;
                    var trigger = rule.Triggers?.FirstOrDefault(t => t.Trigger.HasFlag(MachineOutputTrigger.ItemPlacedInMachine)
                        && !string.IsNullOrWhiteSpace(t.RequiredItemId));
                    if (trigger == null)
                        continue;
                    string inputId = ItemRegistry.QualifyItemId(trigger.RequiredItemId) ?? trigger.RequiredItemId;
                    string machineName = Util.ObjectName(id);
                    string recipe = RecipeStep(id, cooking: false);
                    string inputSource = GatherItemStep(inputId);
                    var inputs = new[] { $"{Math.Max(1, trigger.RequiredCount)} 个{Util.ObjectName(inputId)}" }
                        .Concat((data.AdditionalConsumedItems ?? new()).Select(r => $"{r.RequiredCount} 个{Util.ObjectName(r.ItemId)}"));
                    return $"用{machineName}加工 {string.Join(" + ", inputs)}"
                        + (inputSource == null ? "" : $"；原料{inputSource}")
                        + (recipe == null ? "" : $"；没有{machineName}就先{recipe}，再 place_item")
                        + $"；用 list_machines 查位置，interact x=… y=… item=\"{Util.ObjectName(inputId)}\" 投料，做好后 collect_machines";
                }
            }
            return null;
        }

        private static string QuestItemSource(string itemId, bool gatheredOnly = false)
        {
            if (string.IsNullOrWhiteSpace(itemId))
                return null;
            if (int.TryParse(itemId, out int category) && category < 0)
            {
                var objects = DataLoader.Objects(Game1.content);
                return AnimalProductStep(raw => raw != null
                    && objects.TryGetValue(raw.StartsWith("(O)", StringComparison.Ordinal) ? raw.Substring(3) : raw, out var data)
                    && data.Category == category);
            }
            string id = ItemRegistry.QualifyItemId(itemId) ?? itemId;
            return GatherItemStep(id) ?? MachineItemStep(id) ?? RecipeStep(id, cooking: false) ?? RecipeStep(id, cooking: true)
                ?? (gatheredOnly ? null : "先用 list_chests 查库存，再看商店或对应的采集攻略");
        }

        private static string WithQuestSource(string step, string source) =>
            source == null ? step : $"{step}。获取方法：{source}";

        internal const string WinterMysteryQuestId = "31";

        // 原版“冬日谜团”（看过事件 520702 后进任务日志）：雪地脚印只是装饰，真正的触发在 Bush.shake——
        // 摇镇上 (28,14) 那丛灌木，黑影（科罗布斯）跳出来给放大镜，Town.mgThief_afterSpeech 里移除任务 31
        internal static string WinterMysteryHowTo() =>
            "黑影躲在镇上（Town）(28,14) 那丛灌木里：先 travel_to Town，到了 interact x=28 y=14 摇一下灌木。黑影要跳出来飞一会儿（约 3 秒）才弹对话，看到对话框用 dialogue 关掉，就拿到放大镜、任务完成了。雪地上的脚印只是指路，不用一格格跟着走，也不用拿任何东西";

        // 原版“神秘的齐”一串（GameLocation.performAction、ManorHouse.performAction）：
        // 隧道（Tunnel）保险箱拿着电池组 → 任务 2：铁路箱子拿着彩虹贝壳 → 任务 3：刘易斯家冰箱，背包里 10 个甜菜
        // → 任务 4：沙漠沙龙骨架拿着太阳精华 → 任务 5：木头堆，拿到俱乐部卡（进沙漠赌场）
        internal static string QiTreasureHowTo(string questId) => questId switch
        {
            "2" => QiStep("Railroad", "RailroadBox", "铁路边的箱子", "彩虹贝壳", "(O)394", 1, hold: true, "夏天海滩（Beach）地上能捡到"),
            "3" => QiStep("ManorHouse", "MayorFridge", "刘易斯家的冰箱", "甜菜", "(O)284", 10, hold: false, null),
            "4" => QiStep("Desert", "SandDragon", "沙龙骨架", "太阳精华", "(O)768", 1, hold: true, "很多怪物会掉（矿洞里常见），下水道科罗布斯的店也卖"),
            "5" => QiLumberPileStep(),
            _ => null
        };

        private static string QiStep(string locName, string action, string what, string itemName, string itemId, int count, bool hold, string source)
        {
            var tile = CachedActionTile(Game1.getLocationFromName(locName), action);
            string touch = tile is Point t ? $"interact x={t.X} y={t.Y}" : "interact " + what;
            string step = hold
                ? $"带 1 个{itemName}去 {locName}（travel_to {locName}），{touch} item={itemName}（要拿在手里按{what}）"
                : $"背包里带 {count} 个{itemName}去 {locName}（travel_to {locName}），{touch} 打开{what}（不用拿在手里）";
            int have = Player.Items.Where(i => i?.QualifiedItemId == itemId).Sum(i => i.Stack);
            return have >= count ? step : WithQuestSource($"{step}。现在背包里 {have} 个", source ?? QuestItemSource(itemId));
        }

        private static string QiLumberPileStep()
        {
            // 1.6 起木头堆是农舍这栋建筑的动作格（Data/Buildings 的 ActionTiles），不在地图图块上
            if (Util.TryGetFarm()?.GetMainFarmHouse() is { } house && house.GetData()?.ActionTiles is { } actionTiles)
            {
                foreach (var at in actionTiles)
                {
                    if (ArgUtility.SplitBySpace(at.Action) is { Length: > 0 } parts && parts[0] == "LumberPile")
                        return $"去农场（travel_to Farm），interact x={house.tileX.Value + at.Tile.X} y={house.tileY.Value + at.Tile.Y} 按农舍旁边那堆木头，会拿到俱乐部卡（之后能进沙漠赌场）";
                }
            }
            foreach (string name in new[] { "Mountain", "Town", "Forest", "Farm", "BusStop", "Beach", "Railroad", "Backwoods" })
            {
                if (CachedActionTile(Game1.getLocationFromName(name), "LumberPile") is Point t)
                    return $"去 {name}（travel_to {name}），interact x={t.X} y={t.Y} 按那堆木头，会拿到俱乐部卡（之后能进沙漠赌场）";
            }
            return "去齐先生纸条上说的木头堆，interact 那堆木头，会拿到俱乐部卡（之后能进沙漠赌场）";
        }

        private static readonly Dictionary<string, Point?> ActionTileCache = new();

        /// <summary>这张地图上 Action 是这个动作的格子（按地图名+动作缓存，get_state 每次都要查）。</summary>
        private static Point? CachedActionTile(GameLocation loc, string action)
        {
            if (loc?.Map == null)
                return null;
            string key = loc.NameOrUniqueName + "|" + action;
            if (!ActionTileCache.TryGetValue(key, out var found))
                ActionTileCache[key] = found = FindActionTile(loc, action);
            return found;
        }
    }
}
