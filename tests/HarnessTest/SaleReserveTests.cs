using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;

partial class Program
{
    // 对 sell 和 ship_items 实际使用的计划逐格扣减，不需要打开商店或走到出货箱。
    static void TestSaleReserves(Type actions)
    {
        var planner = actions.GetMethod("PlanProtectedSale", Any);
        var protect = actions.GetMethod("WholeStackReserveProblem", Any);
        var goldBundle = new (Func<Item, bool> match, int count, string why)[]
            { (i => i.ItemId == "24" && i.Quality >= 2, 5, "品质作物收集包") };
        Item Crop(int n, int q = 0) => new OfflineNamedObject { ItemId = "24", Name = "Parsnip", Stack = n, Quality = q };

        (int[] left, string error) Sell(Item[] bag, string spec, int? count = null, bool force = false,
            Item original = null, string[] keep = null, (Func<Item, bool>, int, string)[] needs = null,
            Func<Item, bool> accepts = null)
        {
            Func<Item, string> whole = it => (string)protect.Invoke(null, new object[] { it, keep ?? Array.Empty<string>() });
            var left = bag.Select(it => it?.Stack ?? 0).ToArray();
            var (plan, _, error) = ((List<(int slot, int take)>, int, string))planner.Invoke(null, new object[]
            {
                bag, original ?? bag[0], spec, count, force, accepts ?? (_ => true), needs ?? goldBundle, whole
            });
            foreach (var (slot, take) in plan)
                left[slot] -= take;
            if ((plan.Count == 0) != (error != null) || left.Any(n => n < 0))
                throw new InvalidOperationException("出售计划不能超卖，也不能成功出售 0 个");
            return (left, error);
        }

        var gold = Crop(5, 2);
        var mixed = new[] { gold, Crop(10) };
        Check(Sell(new[] { gold }, "防风草 金星", 1).error != null
            && Sell(mixed, "防风草 金星", 1).error != null && Sell(mixed, "0", 1).error != null,
            "出货和出售：单独或混装时，点名受保护的品质或格子都应拒绝");
        Check(Sell(mixed, "防风草").left.SequenceEqual(new[] { 5, 0 })
            && Sell(mixed, "防风草", 3).left.SequenceEqual(new[] { 5, 7 }),
            "出货和出售：按名称仅卖未保留的普通防风草，正确处理全部和限量");
        Check(Sell(new[] { Crop(6, 2) }, "防风草").left[0] == 5
            && Sell(new[] { Crop(6, 2) }, "防风草", 99).left[0] == 5,
            "出货和出售：6 个金星只卖 1 个，保住收集包要求的 5 个");
        Check(Sell(mixed, "防风草 金星", 1, force: true).left.SequenceEqual(new[] { 4, 10 })
            && Sell(mixed, "防风草", force: true, keep: new[] { "Parsnip" }).error != null,
            "明确 force 可以出售收集包物品，不能出售玩家点名保留的东西");
        Check(Sell(new[] { Crop(4) }, "防风草 金星").error != null
            && Sell(mixed, "防风草", accepts: i => i.Quality == 2).error != null,
            "指定品质不存在或商店只收受保护的物品时，返回失败");
        var original = Crop(6, 2);
        var bag = new[] { original };
        var preview = Sell(bag, "0");
        original.Stack = 5;
        Check(preview.left[0] == 5 && Sell(bag, "0").error != null
            && Sell(new[] { Crop(12) }, "0", original: original).error != null,
            "到达时重新检查数量，格子换物品后不误卖新物品");
        var delivery = new (Func<Item, bool>, int, string)[] { (i => i.ItemId == "24", 5, "任务") };
        Check(Sell(new[] { Crop(6), Crop(2, 1) }, "防风草", needs: delivery).left.SequenceEqual(new[] { 5, 2 }),
            "任务交付保留一整叠够数的物品，另一格已标留着也不卖");
        Check(Sell(new[] { Crop(6, 2), Crop(6) }, "防风草", needs: delivery.Concat(goldBundle).ToArray())
            .left.SequenceEqual(new[] { 5, 5 }), "品质收集包与普通任务不能共用同一份保留量");
        var broken = new (Func<Item, bool>, int, string)[] { (_ => throw new InvalidOperationException("取不到标签"), 5, "收集包") };
        Check(Sell(new[] { Crop(7) }, "防风草", needs: broken.Concat(delivery).ToArray()).left.SequenceEqual(new[] { 5 }),
            "某项需求取不到物品标签时跳过它，其他需求照样留货，出售不报错");
        var questStack = new OfflineNamedObject { ItemId = "24", Name = "Parsnip", Stack = 2 };
        questStack.questItem.Value = true;
        Check(Sell(new[] { Crop(3), questStack }, "防风草", force: true).left.SequenceEqual(new[] { 0, 2 }),
            "强制出售也逐格核对，同名的任务专用物品不能跟着出售");
        bool safeAmounts = true;
        for (int n = 1; n <= 10; n++)
            foreach (int? limit in new int?[] { null, 1, 5, 99 })
            {
                int remaining = Math.Max(0, (limit ?? int.MaxValue) - 3);
                int expectedGold = n - Math.Min(remaining, Math.Max(0, n - 5));
                var sold = Sell(new[] { Crop(n, 2), null, Crop(3) }, "防风草", limit);
                safeAmounts &= sold.left.SequenceEqual(new[] { expectedGold, 0, Math.Max(0, 3 - (limit ?? int.MaxValue)) });
            }
        Check(safeAmounts, "混装有空格时，按数量先卖普通品质，再卖金星余量（40 组边界值）");
        var wine = new OfflineNamedObject { ItemId = "348", Name = "Wine", Stack = 2 };
        var other = new OfflineNamedObject { ItemId = "348", Name = "Wine", Stack = 3 };
        wine.preservedParentSheetIndex.Value = "454";
        other.preservedParentSheetIndex.Value = "634";
        Check(Sell(new Item[] { wine, other }, "果酒").left.SequenceEqual(new[] { 0, 3 }),
            "出货和出售：同编号不同原料的果酒不能混卖");
    }
}
