namespace AutoMarket.Core;

/// <summary>A new sale must resolve its exact source before entering the sale workflow.</summary>
internal static class NewSaleEntry
{
    public static WorkStep WaitForSource(SellDialogKey owner, Func<SellDialogKey?> readDialog, Func<BagItem?> readItem,
        Action<BagItem> enqueueSale, int timeoutMs) => new("等待出售物品的背包信息", () =>
    {
        if (readDialog() != owner) throw new InvalidOperationException("出售窗口已关闭或物品已改变");
        var item = readItem();
        if (item == null) return false;
        if (item.Container != owner.Container || item.Slot != owner.Slot || item.Key != owner.Item || item.Quantity < 1)
            throw new InvalidOperationException("出售窗口与背包来源不一致");
        enqueueSale(item);
        return true;
    }, timeoutMs, IntervalMs: 0, ContinueImmediately: true);
}
