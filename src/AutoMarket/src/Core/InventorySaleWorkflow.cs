namespace AutoMarket.Core;

internal interface IInventorySaleOperations : IConsolidateSaleOperations
{
    void PrepareConsolidation(BagItem source, bool dialogOpen);
    bool ReadyToConsolidate();
    IEnumerable<WorkStep> SellInventory(BagItem source, bool dialogOpen);
}

/// <summary>Inspect the retainer once, before pricing or splitting a player inventory sale.</summary>
internal sealed class InventorySaleWorkflow(WorkQueue queue, IInventorySaleOperations operations, int timeoutMs)
{
    public IEnumerable<WorkStep> Build(ulong retainer, BagItem source, bool dialogOpen,
        Func<ItemKey, ItemRule> rule, Func<BagItem, bool>? includeOther = null)
    {
        yield return new($"检查 {source.Name} 的同类在售商品", () =>
        {
            // Exempt items enter the existing sale/cache path without inspecting stock for withdrawal.
            if (!ConsolidationPlanner.CanConsolidate(source))
            {
                queue.Prepend(operations.SellInventory(source, dialogOpen));
                return true;
            }
            var inventory = operations.Inventory();
            if (!inventory.Contains(source)) throw new InvalidOperationException("待出售的背包物品已变化");
            var listings = operations.Listings();
            var consolidation = ConsolidationPlanner.FromInventory(rule, retainer, source, inventory, listings, includeOther);
            if (consolidation == null)
            {
                queue.Prepend(operations.SellInventory(source, dialogOpen));
                return true;
            }
            var (anchor, plan) = consolidation.Value;
            var keys = plan.Keys.ToHashSet();
            var stock = inventory.Where(x => keys.Contains(x.Key)).ToHashSet();
            var current = listings.Where(x => x.RetainerId == retainer && keys.Contains(x.Key)).ToHashSet();
            queue.Prepend(Prepare().Concat(new ConsolidateSaleWorkflow(queue, operations, timeoutMs).Build(anchor, plan)));
            return true;

            IEnumerable<WorkStep> Prepare()
            {
                yield return new("准备收回同类商品", () =>
                {
                    operations.PrepareConsolidation(source, dialogOpen);
                    return true;
                }, timeoutMs, IntervalMs: 0);
                yield return new("等待上架窗口关闭并核对库存", () =>
                {
                    if (!operations.ReadyToConsolidate()) return false;
                    if (!stock.SetEquals(operations.Inventory().Where(x => keys.Contains(x.Key))) ||
                        !current.SetEquals(operations.Listings().Where(x => x.RetainerId == retainer && keys.Contains(x.Key))))
                        throw new InvalidOperationException("准备收回期间库存或同类货架已变化");
                    return true;
                }, timeoutMs, IntervalMs: 0, ContinueImmediately: true);
            }
        }, timeoutMs, IntervalMs: 0, ContinueImmediately: true);
    }
}
