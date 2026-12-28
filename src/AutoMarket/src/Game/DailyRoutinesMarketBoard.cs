using Dalamud.Plugin.Ipc;

namespace AutoMarket.Game;

/// <summary>Optional IPC integration; Daily Routines continues to own its window and module lifecycle.</summary>
internal sealed class DailyRoutinesMarketBoard
{
    private readonly ICallGateSubscriber<uint, bool> search = Services.PluginInterface
        .GetIpcSubscriber<uint, bool>("DailyRoutines.Modules.BetterMarketBoard.SearchItem");
    private readonly ICallGateSubscriber<bool?, bool> open = Services.PluginInterface
        .GetIpcSubscriber<bool?, bool>("DailyRoutines.Modules.BetterMarketBoard.ToggleOverlay");
    private readonly Action<string> log;
    private bool notifiedUnavailable;
    public uint SelectedItemId { get; private set; }
    public bool Available => search.HasFunction && open.HasFunction;

    public DailyRoutinesMarketBoard(Action<string> log) => this.log = log;

    public void Open()
    {
        try
        {
            // Pass true, never null: repeated sale windows must not toggle the board shut.
            if (open.HasFunction && open.InvokeFunc(true)) { notifiedUnavailable = false; return; }
            Unavailable();
        }
        catch (Exception e)
        {
            Services.Log.Debug(e, "Daily Routines market board could not be opened");
            Unavailable();
        }
    }

    public bool Search(uint itemId)
    {
        if (itemId == 0) return false;
        try
        {
            if (!Available || !search.InvokeFunc(itemId)) { Unavailable(); return false; }
            SelectedItemId = itemId;
            Open();
            // This acknowledges DR's selection only. MarketData verifies actual responses.
            return true;
        }
        catch (Exception e)
        {
            Services.Log.Debug(e, "Daily Routines item search unavailable; using the native market search");
            Unavailable();
            return false;
        }
    }

    public void Reset() { SelectedItemId = 0; notifiedUnavailable = false; }
    private void Unavailable()
    {
        SelectedItemId = 0;
        if (notifiedUnavailable) return;
        notifiedUnavailable = true;
        log("Daily Routines 市场布告板暂不可用，请启用其「更好的市场布告板」模块；AutoMarket 继续使用自身查价。");
    }
}
