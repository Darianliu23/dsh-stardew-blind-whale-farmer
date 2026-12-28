using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.GameData.Machines;
using SObject = StardewValley.Object;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        /// <summary>按 MachineData 判断机器是否支持手动/批量投料（存在 ItemPlacedInMachine 触发规则且有产出）。</summary>
        internal static bool SupportsItemInputMachine(MachineData data) =>
            data?.OutputRules?.Any(rule => rule?.OutputItem is { Count: > 0 }
                && rule.Triggers?.Any(t => t != null && t.Trigger.HasFlag(MachineOutputTrigger.ItemPlacedInMachine)) == true) == true;

        internal static bool IsFurnaceId(string id) => id is "(BC)13" or "(BC)HeavyFurnace";

        internal static int FurnaceCoalPerRun(StardewValley.GameData.Machines.MachineData data, string qualifiedId)
        {
            if (data?.AdditionalConsumedItems is { Count: > 0 } extra)
            {
                int sum = extra.Where(a => (ItemRegistry.QualifyItemId(a.ItemId) ?? a.ItemId) == "(O)382").Sum(a => a.RequiredCount);
                if (sum > 0)
                    return sum;
            }
            return qualifiedId == "(BC)HeavyFurnace" ? 3 : 1;
        }

        /// <summary>烧矿缺煤提示（单台与批量共用）：优先报箱子里有多少煤并指引 take_items，没煤时提示克林特/矿井/烧炭窑。纯函数便于单测。</summary>
        internal static string FormatFurnaceCoalHint(int coalInBag, int coalNeeded, int furnaceCount, int coalInChests, string chestWhere = null)
        {
            if (coalNeeded <= 0 || coalInBag >= coalNeeded)
                return null;
            int shortage = coalNeeded - coalInBag;
            string head = furnaceCount > 1
                ? $"批量烧矿煤炭不够：{furnaceCount} 台熔炉共需 {coalNeeded} 个煤炭，背包只有 {coalInBag} 个（还差 {shortage} 个）。"
                : $"熔炉烧矿缺煤炭：需要 {coalNeeded} 个煤炭，背包只有 {coalInBag} 个。";
            if (coalInChests > 0)
            {
                string whereText = string.IsNullOrWhiteSpace(chestWhere) ? "" : $"（{chestWhere}）";
                int take = Math.Min(shortage, coalInChests);
                return head + $"箱子里共有 {coalInChests} 个煤炭{whereText}，先用 take_items items=\"煤炭x{take}\" 取出来再烧";
            }
            return head + "箱子里也没有煤炭，可去铁匠铺（Blacksmith，克林特商店）买、下矿井挖（40-79 层灰尘精灵掉率高）或用烧炭窑（10 木材烧 1 煤）获取";
        }

        private static int CountCoalInChests(out string chestWhere)
        {
            int total = 0;
            var locs = new List<string>();
            foreach (var (loc, tile, chest) in AllChests())
            {
                int n = chest.GetItemsForPlayer().Where(i => i?.QualifiedItemId == "(O)382").Sum(i => i.Stack);
                if (n <= 0)
                    continue;
                total += n;
                if (locs.Count < 3)
                    locs.Add($"{loc.NameOrUniqueName}({tile.X},{tile.Y})有{n}个");
            }
            chestWhere = locs.Count > 0 ? string.Join("、", locs) : null;
            return total;
        }

        private static MachineOutputTriggerRule BatchTrigger(FarmMachine machine, Item item)
        {
            if (!CanProbeMachine(machine.Object))
                return null;
            // The generic Seed Maker trigger also matches items that its output method rejects.
            if (machine.Object.QualifiedItemId == "(BC)25"
                && !Game1.cropData.Values.Any(c => ItemRegistry.HasItemId(item, c.HarvestItemId)))
                return null;
            bool matches = MachineDataUtility.TryGetMachineOutputRule(machine.Object, machine.Data,
                MachineOutputTrigger.ItemPlacedInMachine, item, Player, machine.Location,
                out var rule, out var trigger, out var shortRule, out var shortTrigger);
            // Seed Maker uses a vanilla output method to randomize the seed.
            return (matches ? rule : shortRule)?.OutputItem is { Count: > 0 } ? (matches ? trigger : shortTrigger) : null;
        }

        internal static string BatchMaterialShortage(int available, int required, string name) =>
            available < required ? $"{name}剩 {available}，每台要 {required}" : null;

        internal static string BatchMaterialProblem(Item[] stacks, string name, Item input, int inputCount, int additionalCount,
            IReadOnlyList<(Func<Item, bool> match, int count, string why)> needs, Func<Item, string> wholeStack)
        {
            if (BatchMaterialShortage(stacks.Sum(i => i.Stack), inputCount + additionalCount, name) is string shortage)
                return shortage;

            var deductions = new int[stacks.Length];
            // PlaceInMachine 先按 Inventory.GetById 的顺序扣辅料，再从选中的堆扣主料。
            for (int i = 0; i < stacks.Length; i++)
            {
                var stack = stacks[i];
                int fuel = Math.Min(stack.Stack, additionalCount);
                additionalCount -= fuel;
                int main = ReferenceEquals(stack, input) ? inputCount : 0;
                if (stack.Stack - fuel < main)
                    return $"{name}扣掉辅料后，同一叠主料还要够 {inputCount} 个";
                int deduction = fuel + main;
                if (deduction > 0 && wholeStack(stack) is string reason)
                    return $"{name}须整叠保留（{reason}）";
                deductions[i] = deduction;
            }

            foreach (var (match, count, why) in needs)
            {
                int remaining = 0;
                int consumed = 0;
                for (int i = 0; i < stacks.Length; i++)
                {
                    bool matches;
                    try
                    {
                        matches = match(stacks[i]);
                    }
                    catch
                    {
                        // 与 ReservedChecker 一样，跳过取不到标签的物品。
                        continue;
                    }
                    if (matches)
                    {
                        consumed += deductions[i];
                        remaining += stacks[i].Stack - deductions[i];
                    }
                }
                if (consumed > 0 && remaining < count)
                    return $"为任务/收集包保留 {count} 个{name}（{why}，投料后只剩 {remaining} 个符合条件）";
            }
            return null;
        }

        private IEnumerable<object> LoadIdleMachines(string itemSpec, string machineSpec)
        {
            int idx = Util.FindItemIndex(itemSpec, item => item is SObject);
            if (idx < 0)
            {
                yield return ActionResult.Fail($"背包里没有可投料的“{itemSpec}”");
                yield break;
            }
            var selected = Player.Items[idx].getOne();
            selected.Stack = Player.Items[idx].Stack;
            string id = selected.QualifiedItemId;
            string name = selected.DisplayName;
            var outcome = new Outcome();
            var locations = new[] { Loc }.Concat(FarmMachineLocations()).DistinctBy(l => l.NameOrUniqueName).ToList();
            var candidates = locations.SelectMany(EnumerateMachines)
                .Where(m => SupportsItemInputMachine(m.Data) && m.State == MachineState.Idle
                    && MatchesMachineFilter(machineSpec, m.Object.DisplayName, m.Object.Name, m.Object.QualifiedItemId, null, null, null)
                    && BatchTrigger(m, selected) != null)
                .GroupBy(m => m.Location.NameOrUniqueName)
                .ToDictionary(g => g.Key, g => g.ToDictionary(m => m.Tile));
            int planned = candidates.Values.Sum(m => m.Count);
            if (planned == 0)
            {
                string filterNote = string.IsNullOrWhiteSpace(machineSpec) ? "" : $"（筛选：{machineSpec}）";
                yield return ActionResult.Fail($"没有能接收{name}的空闲加工机{filterNote}。用 list_machines 查状态");
                yield break;
            }

            int Count(string itemId) => Player.Items.Where(i => i?.QualifiedItemId == itemId).Sum(i => i.Stack);
            // 批量烧矿前先统一核算所需煤炭，不够时提前说明（含箱子库存与获取途径），避免装到一半才失败
            var furnaceList = candidates.Values.SelectMany(d => d.Values)
                .Where(m => IsFurnaceId(m.Object.QualifiedItemId)).ToList();
            if (furnaceList.Count > 0)
            {
                int oreReq = BatchTrigger(furnaceList[0], selected)?.RequiredCount ?? 1;
                int oreBatches = oreReq > 0 ? Count(id) / oreReq : furnaceList.Count;
                int targetFurnaces = Math.Min(furnaceList.Count, oreBatches);
                if (targetFurnaces > 0)
                {
                    int coalNeeded = furnaceList.Take(targetFurnaces).Sum(m => FurnaceCoalPerRun(m.Data, m.Object.QualifiedItemId));
                    int coalInBag = Count("(O)382");
                    if (coalInBag < coalNeeded)
                    {
                        int chestCoal = CountCoalInChests(out string where);
                        yield return ActionResult.Fail(FormatFurnaceCoalHint(coalInBag, coalNeeded, targetFurnaces, chestCoal, where));
                        yield break;
                    }
                }
            }
            var fuelIds = candidates.Values.SelectMany(machines => machines.Values)
                .SelectMany(m => m.Data.AdditionalConsumedItems ?? new())
                .Select(a => ItemRegistry.QualifyItemId(a.ItemId) ?? a.ItemId).Distinct().ToArray();
            var reasons = new HashSet<string>();
            int loaded = 0;

            (Item item, string problem) CheckMaterials(FarmMachine machine)
            {
                var needs = ReserveNeeds();
                var wholeStack = WholeStackReserveChecker();
                var fuelCounts = (machine.Data.AdditionalConsumedItems ?? new())
                    .GroupBy(a => ItemRegistry.QualifyItemId(a.ItemId) ?? a.ItemId)
                    .ToDictionary(g => g.Key, g => g.Sum(a => a.RequiredCount));
                var items = Player.Items.GetById(id).ToArray();
                Item input = null;
                string rejected = null;
                foreach (var stack in items)
                {
                    if (BatchTrigger(machine, stack) is not { } trigger || stack.Stack < trigger.RequiredCount)
                        continue;
                    string problem = BatchMaterialProblem(items, name, stack, trigger.RequiredCount,
                        fuelCounts.GetValueOrDefault(id), needs, wholeStack);
                    if (problem == null)
                    {
                        input = stack;
                        break;
                    }
                    rejected ??= problem;
                }
                if (input == null)
                {
                    int required = BatchTrigger(machine, selected)?.RequiredCount ?? 1;
                    return (null, rejected ?? BatchMaterialShortage(items.Sum(i => i.Stack), required, name)
                        ?? $"{name}每台要同一叠够 {required} 个，或当前品质不适用");
                }

                foreach (var (fuel, needed) in fuelCounts)
                {
                    if (fuel != id && BatchMaterialProblem(Player.Items.GetById(fuel).ToArray(), Util.ObjectName(fuel),
                        null, 0, needed, needs, wholeStack) is string problem)
                        return (null, problem);
                }
                return (input, null);
            }

            foreach (var location in locations)
            {
                if (!candidates.TryGetValue(location.NameOrUniqueName, out var machines))
                    continue;
                bool canLoad = false;
                var locationReasons = new HashSet<string>();
                foreach (var machine in machines.Values)
                {
                    var (input, problem) = CheckMaterials(machine);
                    if (input != null)
                    {
                        canLoad = true;
                        break;
                    }
                    locationReasons.Add(problem);
                }
                if (!canLoad)
                {
                    reasons.UnionWith(locationReasons);
                    continue;
                }
                if (Loc.NameOrUniqueName != location.NameOrUniqueName)
                {
                    foreach (var step in TravelInner(location.NameOrUniqueName, outcome, exactName: true))
                        yield return step;
                    if (!outcome.Ok)
                    {
                        reasons.Add($"{location.NameOrUniqueName} 走不到（{outcome.Message}）");
                        continue;
                    }
                }

                foreach (var tile in Util.NearestOrder(Player.TilePoint, machines.Keys))
                {
                    var original = machines[tile];
                    if (Loc.NameOrUniqueName != location.NameOrUniqueName)
                    {
                        reasons.Add("投料途中离开了机器所在地图");
                        break;
                    }
                    if (Blocked(out string why))
                    {
                        reasons.Add(why);
                        break;
                    }
                    if (CheckMaterials(original).problem is string before)
                    {
                        reasons.Add(before);
                        continue;
                    }
                    foreach (var step in GoAdjacentOrDiagonal(tile, outcome))
                        yield return step;
                    if (!outcome.Ok || Loc.NameOrUniqueName != location.NameOrUniqueName)
                    {
                        reasons.Add("有机器走不到");
                        continue;
                    }
                    if (Blocked(out why))
                    {
                        reasons.Add(why);
                        break;
                    }
                    if (!Loc.objects.TryGetValue(new Vector2(tile.X, tile.Y), out var obj) || obj.QualifiedItemId != original.Object.QualifiedItemId
                        || GetFarmMachineData(obj) is not { } data || GetMachineState(obj) != MachineState.Idle)
                    {
                        reasons.Add("有机器在路上被挪走或已开始加工");
                        continue;
                    }
                    var arrived = new FarmMachine(Loc, tile, obj, data);
                    var (input, problem) = CheckMaterials(arrived);
                    if (input == null)
                    {
                        reasons.Add(problem);
                        continue;
                    }
                    Player.CurrentToolIndex = Player.Items.IndexOf(input);
                    if (obj.PlaceInMachine(data, input, probe: false, who: Player))
                        loaded++;
                    else
                        reasons.Add("有机器拒绝投料");
                }
            }

            var remains = new[] { id }.Concat(fuelIds).Distinct().Select(i => $"{Util.ObjectName(i)} {Count(i)}");
            string report = $"已装 {loaded}/{planned} 台，背包剩 {string.Join("、", remains)}";
            if (reasons.Count > 0)
                report += "。" + string.Join("；", reasons);
            yield return loaded > 0 ? ActionResult.Success(report) : ActionResult.Fail(report);
        }
    }
}
