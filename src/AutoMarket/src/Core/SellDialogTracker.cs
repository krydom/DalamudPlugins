namespace AutoMarket.Core;

public sealed record SellDialogKey(ulong RetainerId, uint Container, ushort Slot, ItemKey Item);

/// <summary>Keeps the latest sale window pending until its handler accepts it.</summary>
public sealed class SellDialogTracker(Func<long> clock)
{
    public SellDialogKey? Current { get; private set; }
    public bool Pending { get; private set; }
    private long readyAfter;

    public bool Observe(SellDialogKey? current)
    {
        if (Current == current) return false;
        Current = current;
        Pending = current != null;
        readyAfter = clock() + 250;
        return true;
    }
    public void Reset() { Current = null; Pending = false; }
    public void TryHandle(Func<SellDialogKey, bool> handler)
    {
        var current = Current;
        if (!Pending || current == null || clock() < readyAfter) return;
        if (handler(current) && Current == current) Pending = false;
    }
}
