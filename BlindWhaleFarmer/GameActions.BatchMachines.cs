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
        internal static bool IsBatchMachine(string id) => id is "(BC)13" or "(BC)25";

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
                .Where(m => IsBatchMachine(m.Object.QualifiedItemId) && m.State == MachineState.Idle
                    && MatchesMachineFilter(machineSpec, m.Object.DisplayName, m.Object.Name, m.Object.QualifiedItemId, null, null, null)
                    && BatchTrigger(m, selected) != null)
                .GroupBy(m => m.Location.NameOrUniqueName)
                .ToDictionary(g => g.Key, g => g.ToDictionary(m => m.Tile));
            int planned = candidates.Values.Sum(m => m.Count);
            if (planned == 0)
            {
                yield return ActionResult.Fail($"没有能接收{name}的空闲熔炉或种子生产器。用 list_machines 查状态");
                yield break;
            }

            int Count(string itemId) => Player.Items.Where(i => i?.QualifiedItemId == itemId).Sum(i => i.Stack);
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
                    foreach (var step in GoAdjacent(tile, outcome))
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
