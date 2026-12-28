namespace AutoMarket.Core;

internal sealed record ConsolidationPlan(IReadOnlyList<ItemKey> Keys, string Reason);

/// <summary>Compare the current retainer's quantity groups with the same plan used to sell inventory.</summary>
internal static class ConsolidationPlanner
{
    public static bool CanConsolidate(MarketItem item) => !item.IsCrystal && item.StackCapacity > 1;
    // Inventory sales of the one-group-of-99 exceptions leave existing listings in place.
    // Repricing keeps its own consolidation rules, via the MarketItem overload above.
    public static bool CanConsolidate(BagItem item) => !item.IsCrystal && item.StackCapacity > 1 &&
        InventoryPlanner.SingleBatchSize(item) != 99;

    public static (MarketItem Anchor, ConsolidationPlan Plan)? FromInventory(Func<ItemKey, ItemRule> rule,
        ulong retainer, BagItem source, IReadOnlyList<BagItem> inventory, IReadOnlyList<MarketItem> listings,
        Func<BagItem, bool>? includeOther = null)
    {
        if (!CanConsolidate(source) || !source.Marketable || source.Quantity < 1 || !rule(source.Key).Enabled) return null;
        var current = listings.Where(x => x.RetainerId == retainer && x.Key.Id == source.Key.Id &&
            x.Quantity > 0 && rule(x.Key).Enabled).ToArray();
        if (current.Length == 0) return null;
        var stock = inventory.Concat(current.Select(ListingStock)).ToArray();
        var keys = InventoryPlanner.SaleQualities(rule, source, stock, includeOther).Select(x => x.Key).ToArray();
        var anchor = current.FirstOrDefault(x => keys.Contains(x.Key));
        return anchor == null ? null : (anchor, new(keys, "出售列表已有同类物品"));
    }

    public static ConsolidationPlan? Create(Func<ItemKey, ItemRule> rule, MarketItem anchor,
        IReadOnlyList<BagItem> inventory, IReadOnlyList<MarketItem> listings)
    {
        if (!CanConsolidate(anchor) || !rule(anchor.Key).Enabled) return null;
        var source = inventory.FirstOrDefault(x => x.Key == anchor.Key && x.Marketable && x.Quantity > 0);
        var template = ListingStock(anchor);
        // Single-batch materials still consolidate only when matching stock exists.
        if (InventoryPlanner.SingleBatchOnly(template))
            return source == null ? null : new([anchor.Key], "背包已有同类物品");

        var current = listings.Where(x => x.RetainerId == anchor.RetainerId && x.Key.Id == anchor.Key.Id &&
            x.Quantity > 0 && rule(x.Key).Enabled).ToArray();
        var stock = inventory.Where(x => x.Key.Id == anchor.Key.Id && x.Marketable && x.Quantity > 0 &&
            rule(x.Key).Enabled).ToArray();
        // Virtual slots are used only for quantity planning, never for inventory operations.
        var combined = stock.Concat(current.Select(ListingStock)).ToArray();
        var plans = InventoryPlanner.PlanSale(rule, template, combined, allMatching: true);
        var keys = plans.Select(x => x.Source.Key).ToArray();
        if (stock.Length > 0) return new(keys, "背包已有同类物品");

        var matches = plans.All(plan => current.Where(x => x.Key == plan.Source.Key).Select(x => x.Quantity).Order()
            .SequenceEqual(plan.Batches.Order()));
        return matches ? null : new(keys, "在售数量组合不符合拆分规则");
    }

    private static BagItem ListingStock(MarketItem item) => new(uint.MaxValue, item.Slot, item.Key, item.Name,
        item.Quantity, item.VendorPrice, true, item.IsCrystal, item.StackCapacity);
}
