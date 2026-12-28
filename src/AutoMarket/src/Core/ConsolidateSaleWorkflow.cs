namespace AutoMarket.Core;

internal interface IConsolidateSaleOperations
{
    IReadOnlyList<BagItem> Inventory();
    IReadOnlyList<MarketItem> Listings();
    void Withdraw(MarketItem item);
    IEnumerable<WorkStep> Relist(BagItem source, IReadOnlyList<ItemKey> qualities);
    void Log(string message);
}

/// <summary>Receive every matching listing before handing the combined stock to the sale workflow.</summary>
internal sealed class ConsolidateSaleWorkflow(WorkQueue queue, IConsolidateSaleOperations operations, int timeoutMs)
{
    private sealed class Plan(MarketItem anchor, ItemKey firstQuality, HashSet<ItemKey> keys, BagItem[] stock, MarketItem[] listings)
    {
        public readonly MarketItem Anchor = anchor;
        public readonly ItemKey FirstQuality = firstQuality;
        public readonly HashSet<ItemKey> Keys = keys;
        public BagItem[] Stock = stock;
        public readonly List<MarketItem> Remaining = [.. listings];
    }

    private BagItem[] Inventory(HashSet<ItemKey> keys) => operations.Inventory().Where(x => keys.Contains(x.Key)).ToArray();
    private MarketItem[] Listings(MarketItem anchor, HashSet<ItemKey> keys) => operations.Listings()
        .Where(x => x.RetainerId == anchor.RetainerId && keys.Contains(x.Key)).ToArray();

    private static bool SameStock(BagItem[] expected, BagItem[] actual) => expected.Length == actual.Length &&
        expected.All(x => actual.Any(y => y.Container == x.Container && y.Slot == x.Slot && y == x));

    private static bool SameListings(IEnumerable<MarketItem> expected, MarketItem[] actual)
    {
        var items = expected.ToArray();
        return items.Length == actual.Length && items.All(x => actual.Any(y => y.Slot == x.Slot && y.Key == x.Key && y.Quantity == x.Quantity));
    }

    public IEnumerable<WorkStep> Build(MarketItem anchor, ConsolidationPlan consolidation)
    {
        var keys = consolidation.Keys.ToHashSet();
        if (!keys.Contains(anchor.Key) || keys.Any(x => x.Id != anchor.Key.Id))
            throw new InvalidOperationException("收回重卖的物品品质范围无效");
        yield return new($"汇总 {anchor.Name} 的在售商品", () =>
        {
            var stock = Inventory(keys);
            var listings = Listings(anchor, keys);
            if (!listings.Any(x => x.Slot == anchor.Slot && x.Quantity == anchor.Quantity))
                throw new InvalidOperationException("待收回的出售槽位已变化");
            if (anchor.IsCrystal && stock.Sum(x => (long)x.Quantity) + listings.Sum(x => (long)x.Quantity) > anchor.StackCapacity)
                throw new InvalidOperationException("收回后的水晶数量将超过背包容量，请先腾出容量后重试");
            operations.Log($"{anchor.Name}{(keys.Count == 2 ? " NQ/HQ" : anchor.Key.Hq ? " HQ" : "")}：{consolidation.Reason}，先收回全部 {listings.Length} 组，再合并重新出售");
            queue.Prepend(Next(new(anchor, consolidation.Keys[0], keys, stock, listings)));
            return true;
        }, timeoutMs, IntervalMs: 0, ContinueImmediately: true);
    }

    private IEnumerable<WorkStep> Next(Plan plan)
    {
        if (plan.Remaining.Count == 0)
        {
            yield return new($"重新出售 {plan.Anchor.Name}", () =>
            {
                var stock = Inventory(plan.Keys);
                if (!SameStock(plan.Stock, stock) || Listings(plan.Anchor, plan.Keys).Length != 0)
                    throw new InvalidOperationException("收回后的库存或货架发生变化，已停止重新上架");
                var source = stock.FirstOrDefault(x => x.Key == plan.FirstQuality && x.Marketable && x.Quantity > 0)
                    ?? throw new InvalidOperationException("收回后没有可上架物品");
                queue.Prepend(operations.Relist(source, plan.Keys.ToArray()));
                return true;
            }, timeoutMs, IntervalMs: 0, ContinueImmediately: true);
            yield break;
        }

        var item = plan.Remaining[0];
        yield return new($"收回 {item.Name} ×{item.Quantity} 以合并出售", () =>
        {
            if (!SameStock(plan.Stock, Inventory(plan.Keys)) || !SameListings(plan.Remaining, Listings(plan.Anchor, plan.Keys)))
                throw new InvalidOperationException("收回前的库存或同类货架发生变化，已停止合并出售");
            operations.Withdraw(item);
            return true;
        }, timeoutMs, IntervalMs: 0);
        yield return new($"等待 {item.Name} 收回至背包", () =>
        {
            var stock = Inventory(plan.Keys);
            var listings = Listings(plan.Anchor, plan.Keys);
            var removed = SameListings(plan.Remaining.Skip(1), listings);
            if (!removed && !SameListings(plan.Remaining, listings))
                throw new InvalidOperationException("收回期间同类货架发生意外变化");
            var increase = stock.Sum(x => (long)x.Quantity) - plan.Stock.Sum(x => (long)x.Quantity);
            if (increase < 0 || increase > item.Quantity ||
                !SameStock(plan.Stock.Where(x => x.Key != item.Key).ToArray(), stock.Where(x => x.Key != item.Key).ToArray()) ||
                plan.Stock.Any(x =>
                !stock.Any(y => y.Container == x.Container && y.Slot == x.Slot && y.Key == x.Key && y.Quantity >= x.Quantity &&
                    y.StackCapacity == x.StackCapacity && y.Marketable == x.Marketable && y.IsCrystal == x.IsCrystal)))
                throw new InvalidOperationException("收回期间背包数量或槽位发生意外变化");
            if (!removed || increase != item.Quantity) return false;
            InventoryPlanner.ReturnedItems(plan.Stock, stock, item.Key, item.Quantity);
            plan.Stock = stock;
            plan.Remaining.RemoveAt(0);
            queue.Prepend(Next(plan));
            return true;
        }, timeoutMs, IntervalMs: 0, ContinueImmediately: true);
    }
}
