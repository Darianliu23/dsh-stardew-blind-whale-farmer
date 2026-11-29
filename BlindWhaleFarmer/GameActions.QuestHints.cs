using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;
using StardewValley.GameData.FarmAnimals;
using StardewValley.GameData.Machines;
using StardewValley.Quests;
using StardewValley.TokenizableStrings;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        private const string QuestSeenPrefix = "Darian.BlindWhaleFarmer/quest-seen/";

        private static string QuestSeenKey(Quest q) => QuestSeenPrefix + q.questType.Value + "/" + q.id.Value;

        // Story and mail quests don't normally record an acceptance date in vanilla.
        // Remember the first day we see each open quest on this farmer's save.
        internal static void RecordOpenQuests()
        {
            var keys = Player.questLog.Where(q => !q.completed.Value && q.dayQuestAccepted.Value < 0
                && !string.IsNullOrEmpty(q.id.Value)).Select(QuestSeenKey).ToHashSet();
            foreach (string key in Player.modData.Keys.Where(k => k.StartsWith(QuestSeenPrefix, StringComparison.Ordinal)
                && !keys.Contains(k)).ToArray())
                Player.modData.Remove(key);
            foreach (string key in keys)
                if (!Player.modData.ContainsKey(key))
                    Player.modData[key] = Game1.Date.TotalDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        internal static string QuestReminderLabel(bool timed, int remaining, int today, int accepted, int firstSeen)
        {
            if (timed && remaining is >= 0 and <= 1)
                return remaining == 0 ? "今天到期" : "仅剩 1 天";
            if (accepted >= 0 && today - accepted >= 7)
                return $"已挂 {today - accepted} 天";
            if (firstSeen >= 0 && today - firstSeen >= 7)
                return $"至少已挂 {today - firstSeen} 天";
            return null;
        }

        internal static string QuestReminder(Quest q)
        {
            if (q.completed.Value)
                return null;
            int seen = Player.modData.TryGetValue(QuestSeenKey(q), out string day) && int.TryParse(day, out int d) ? d : -1;
            return QuestReminderLabel(q.IsTimedQuest(), q.GetDaysLeft(), Game1.Date.TotalDays, q.dayQuestAccepted.Value, seen);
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
                needed.Add(ingredients[i].StartsWith('-') ? $"{ingredients[i + 1]} 个类别 {ingredients[i]} 的材料"
                    : $"{ingredients[i + 1]} 个{Util.ObjectName(ingredients[i])}");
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
    }
}
