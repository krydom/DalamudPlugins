namespace AutoMarket.Core;

internal sealed class SaleReceipt
{
    private readonly MarketItem[] before;
    private readonly BagItem source;
    private readonly int sourceQuantity;
    private readonly int quantity;
    private readonly uint price;
    public SaleReceipt(BagItem source, int sourceQuantity, int quantity, uint price, IEnumerable<MarketItem> before)
    {
        this.source = source; this.sourceQuantity = sourceQuantity; this.quantity = quantity; this.price = price;
        this.before = before.ToArray();
    }

    public bool Acknowledged(int remaining, IReadOnlyList<MarketItem> current)
    {
        if (remaining != sourceQuantity - quantity) return false;
        if (current.Where(x => x.Key == source.Key).Sum(x => x.Quantity) !=
            before.Where(x => x.Key == source.Key).Sum(x => x.Quantity) + quantity) return false;
        var previousSlots = before.Select(x => x.Slot).ToHashSet();
        var added = current.Where(x => !previousSlots.Contains(x.Slot) && x.Key == source.Key && x.Quantity == quantity).ToArray();
        return added.Length == 1 && added[0].Price == price;
    }
}
