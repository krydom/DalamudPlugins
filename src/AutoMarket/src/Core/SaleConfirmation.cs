namespace AutoMarket.Core;

internal readonly record struct SaleDialogValues(int AgentPrice, int AgentQuantity, int InputPrice, int InputQuantity)
{
    public bool Matches(uint price, int quantity) => price is > 0 and <= 999_999_999 && quantity > 0 &&
        AgentPrice == price && InputPrice == price && AgentQuantity == quantity && InputQuantity == quantity;
}

/// <summary>A permit for one window and one fully applied price/quantity pair.</summary>
internal sealed class SaleConfirmation(SellDialogKey owner, long generation)
{
    private uint price;
    private int quantity;
    private long lastObservation = -1;
    private int matchingObservations;
    private bool applied;
    public bool Submitted { get; private set; }
    private bool submitting;

    public void Applied(uint targetPrice, int targetQuantity, long frame)
    {
        if (applied || targetPrice is < 1 or > 999_999_999 || targetQuantity < 1)
            throw new InvalidOperationException("上架计划无效或重复写入");
        price = targetPrice; quantity = targetQuantity; applied = true;
        lastObservation = frame;
    }

    public bool Observe(SellDialogKey current, long currentGeneration, SaleDialogValues values, long frame)
    {
        RequireWindow(current, currentGeneration);
        if (!applied || Submitted) return false;
        if (!values.Matches(price, quantity)) { matchingObservations = 0; lastObservation = frame; return false; }
        // A write and two reads within one update must not count as acknowledgement.
        if (frame > lastObservation) { matchingObservations++; lastObservation = frame; }
        return matchingObservations >= 2;
    }

    public void Submit(SellDialogKey current, long currentGeneration, SaleDialogValues values, Action send)
    {
        RequireWindow(current, currentGeneration);
        if (!applied || Submitted || matchingObservations < 2 || !values.Matches(price, quantity))
            throw new InvalidOperationException("价格和数量尚未稳定写入，已阻止上架");
        // Set before calling native code: a reentrant callback must not submit twice.
        Submitted = true;
        submitting = true;
        try { send(); }
        finally { submitting = false; }
    }

    public bool AllowsCallback(SellDialogKey current, long currentGeneration, SaleDialogValues values) =>
        submitting && current == owner && currentGeneration == generation && values.Matches(price, quantity);

    public void RequireWindow(SellDialogKey current, long currentGeneration)
    {
        if (current != owner || currentGeneration != generation)
            throw new InvalidOperationException("上架窗口或物品已改变，旧确认已失效");
    }
}
