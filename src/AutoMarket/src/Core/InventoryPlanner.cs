namespace AutoMarket.Core;

public static class InventoryPlanner
{
    private const uint RoseGoldIngotId = 5067;
    private const uint OldMoneyboxId = 47740; // 辅助道具：古旧的钱箱
    // Use the base item ID so the rule is independent of client language and quality.
    internal static int? SingleBatchSize(BagItem item) => item.IsCrystal ? 3000 : item.Key.Id switch
    {
        // 焦炭、树汁块、天水、彩蝶鳞粉。
        5530 or 5532 or 36263 or 36260 => 99,
        // 绝缘涂料、覆膜成型液、永护塔人工树脂、乳齿象的粗皮、图莱尤拉染料、尤拉精华。
        49223 or 49224 or 49225 or 49226 or 49227 or 49228 => 20,
        _ => null,
    };
    public static bool SingleBatchOnly(BagItem item) => SingleBatchSize(item).HasValue;

    private static int GroupingSize(BagItem source, int available)
    {
        if (SingleBatchSize(source) is { } sizeLimit) return sizeLimit;
        if (source.Key.Id != RoseGoldIngotId) return 99;
        var selected = 12;
        var bestGap = int.MaxValue;
        // Q = 1 + n*s + r. Compare the gap for every allowed s; descending
        // iteration keeps the largest s when several candidates have the same gap.
        for (var size = 20; size >= 12; size--)
        {
            var gap = size - (available - 1) % size;
            if (gap >= bestGap) continue;
            selected = size;
            bestGap = gap;
        }
        return selected;
    }

    public static int AvailableQuantity(ItemRule rule, BagItem source, IEnumerable<BagItem> bags)
    {
        var available = bags.Where(x => x.Key == source.Key).Sum(x => (long)x.Quantity) - rule.KeepQuantity;
        return (int)Math.Max(0, Math.Min(available, source.Quantity));
    }

    public static IReadOnlyList<int> SaleBatches(ItemRule rule, BagItem source, IEnumerable<BagItem> bags, bool allMatching = false,
        bool reserveOne = true)
    {
        var available = Math.Max(0, SaleSources(source, bags, allMatching).Sum(x => x.Quantity) - rule.KeepQuantity);
        if (available == 0) return [];
        var limit = (int)Math.Min(source.StackCapacity, (uint)GroupingSize(source, available));
        if (limit < 1) throw new InvalidOperationException("无法确认物品的堆叠上限");
        if (rule.StackSize > 0) limit = Math.Min(limit, rule.StackSize);
        // Single-batch exceptions leave all surplus in inventory.
        if (SingleBatchOnly(source)) return [Math.Min(available, limit)];
        // Moneyboxes sell all stock as n*99+r, without reserving a separate single.
        reserveOne &= source.Key.Id != OldMoneyboxId;
        // A paired-quality plan reserves the final single only on the chosen quality.
        var remainder = available - (reserveOne ? 1 : 0);
        List<int> batches = [];
        while (remainder >= limit) { batches.Add(limit); remainder -= limit; }
        if (remainder > 0) batches.Add(remainder);
        if (reserveOne) batches.Add(1);
        return batches;
    }

    internal static BagItem[] SaleQualities(Func<ItemKey, ItemRule> rule, BagItem source, IReadOnlyList<BagItem> bags,
        Func<BagItem, bool>? includeOther = null)
    {
        if (SingleBatchOnly(source) || source.StackCapacity <= 1 || !rule(source.Key).Enabled) return [source];
        var other = bags.FirstOrDefault(x => x.Key.Id == source.Key.Id && x.Key.Hq != source.Key.Hq &&
            x.Marketable && x.Quantity > 0 && !SingleBatchOnly(x) && x.StackCapacity > 1 &&
            rule(x.Key).Enabled && (includeOther?.Invoke(x) ?? true));
        return other == null ? [source] : [source, other];
    }

    internal static SaleQualityPlan[] PlanSale(Func<ItemKey, ItemRule> rule, BagItem source, IReadOnlyList<BagItem> bags,
        bool allMatching = false, Func<BagItem, bool>? includeOther = null)
    {
        var plans = SaleQualities(rule, source, bags, includeOther)
            .Select(x => new SaleQualityPlan(x, SaleBatches(rule(x.Key), x, bags, allMatching))).ToArray();
        if (source.Key.Id == OldMoneyboxId || plans.Length != 2 || plans.Any(x => x.Batches.Count == 0)) return plans;
        int Remainder(SaleQualityPlan plan)
        {
            var total = plan.Batches.Sum();
            return (total - 1) % GroupingSize(plan.Source, total);
        }
        // Compare both initial sellable totals once, after each quality's keep amount.
        // A tie belongs to NQ. Never recalculate after selling the first quality.
        // Rose gold chooses its grouping size independently for each quality.
        var singleHq = Remainder(plans.Single(x => !x.Source.Key.Hq)) < Remainder(plans.Single(x => x.Source.Key.Hq));
        return plans.Select(x => x with
        {
            Batches = SaleBatches(rule(x.Source.Key), x.Source, bags, allMatching, x.Source.Key.Hq == singleHq)
        }).ToArray();
    }

    public static BagItem[] SaleSources(BagItem source, IEnumerable<BagItem> bags, bool allMatching = false) => bags
        .Where(x => x.Key == source.Key && x.Marketable && x.Quantity > 0 && x.IsCrystal == source.IsCrystal &&
            (allMatching || source.StackCapacity > 1 || (x.Container == source.Container && x.Slot == source.Slot)))
        .ToArray();

    public static int ListQuantity(ItemRule rule, BagItem source, IEnumerable<BagItem> bags)
    {
        var available = AvailableQuantity(rule, source, bags);
        var perListing = rule.StackSize > 0 ? rule.StackSize : source.Quantity;
        // Shards, crystals and clusters share the dedicated crystal inventory on
        // both the player and retainer. Never classify other items by their names.
        // A bag stack can exceed the market's ordinary-item limit. Plan the actual
        // listing amount so both confirmation and the inventory receipt expect 99,
        // not the entire source stack (e.g. 109).
        // Also cap direct cached dispositions and the new-item dialog path.
        perListing = Math.Min(perListing, SingleBatchSize(source) ?? 99);
        return (int)Math.Max(0, Math.Min(available, Math.Min(source.Quantity, perListing)));
    }

    // Only sell the newly returned quantity, including when the game merged it into existing stacks.
    public static IReadOnlyList<(BagItem Item, int Quantity)> ReturnedItems(IEnumerable<BagItem> before, IEnumerable<BagItem> after, ItemKey key, int expected)
    {
        var previous = before.Where(x => x.Key == key).ToDictionary(x => (x.Container, x.Slot), x => x.Quantity);
        var result = after.Where(x => x.Key == key)
            .Select(x => (Item: x, Quantity: x.Quantity - previous.GetValueOrDefault((x.Container, x.Slot))))
            .Where(x => x.Quantity > 0).ToArray();
        if (result.Sum(x => x.Quantity) != expected) throw new InvalidOperationException("背包变化无法与收回物品对应，已停止系统出售");
        return result;
    }
}

internal sealed record SaleQualityPlan(BagItem Source, IReadOnlyList<int> Batches);
