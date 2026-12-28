namespace AutoMarket.Core;

/// <summary>Track the exact same-quality increase across all possible return destinations.</summary>
internal sealed class ReturnedItemReceipt
{
    private readonly BagItem[] before;
    private readonly ItemKey key;
    private readonly int quantity;

    public ReturnedItemReceipt(IEnumerable<BagItem> inventory, ItemKey key, int quantity)
    {
        if (quantity < 1) throw new ArgumentOutOfRangeException(nameof(quantity));
        before = inventory.Where(x => x.Key == key).ToArray();
        this.key = key; this.quantity = quantity;
    }

    public bool TryResolve(IEnumerable<BagItem> inventory, out IReadOnlyList<(BagItem Item, int Quantity)> returned)
    {
        returned = [];
        var current = inventory.Where(x => x.Key == key).ToArray();
        var bySlot = current.ToDictionary(x => (x.Container, x.Slot));
        foreach (var old in before)
            if (!bySlot.TryGetValue((old.Container, old.Slot), out var item) || item.Quantity < old.Quantity ||
                (item with { Quantity = old.Quantity }) != old)
                throw new InvalidOperationException("收回期间原有同品质库存发生变化，已停止自动出售");
        var increase = current.Sum(x => (long)x.Quantity) - before.Sum(x => (long)x.Quantity);
        if (increase > quantity) throw new InvalidOperationException("新增库存超过本次收回数量，已停止自动出售");
        if (increase != quantity) return false;
        returned = InventoryPlanner.ReturnedItems(before, current, key, quantity);
        return true;
    }
}
