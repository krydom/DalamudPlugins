using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace AutoMarket.Game;

internal sealed unsafe partial class MarketAutomation
{
    private bool suppressNewDialog;
    private SellDialogKey? dialogOwner;
    private SellDialogKey? scriptedDialog;
    private bool awaitingSaleAck;
    private SaleConfirmation? saleConfirmation;
    private SellDialogKey? manualDialog;
    private SellDialogKey? automaticDialog;
    private long dialogGeneration;
    private long blockedNoticeGeneration = -1;
    internal bool SaleGuardAvailable { get; set; }

    private void ResetSaleState()
    {
        dialogOwner = null; scriptedDialog = null; automaticDialog = null; saleConfirmation = null; awaitingSaleAck = false;
    }
    public void NewDialogOpened() => suppressNewDialog = false;
    public void DialogLifecycleChanged(bool closing)
    {
        dialogGeneration++;
        if (closing) { manualDialog = null; automaticDialog = null; }
    }
    internal bool BlockPrematureSale()
    {
        if (suppressNewDialog || !GameAccess.AtBell) return false;
        var current = GameAccess.SellDialog();
        var agent = AgentRetainer.Instance();
        if (agent == null || agent->SellItemInventoryType == InventoryType.RetainerMarket) return false;
        if (current != null && manualDialog == current) return false;
        if (saleConfirmation != null && current != null &&
            saleConfirmation.AllowsCallback(current, dialogGeneration, GameAccess.ReadSaleDialog())) return false;
        var scriptedSale = automaticDialog != null && (current == null || current == automaticDialog);
        if (saleConfirmation == null && !scriptedSale && !(config.AutoPriceNew && config.AutoConfirmNew)) return false;
        if (blockedNoticeGeneration != dialogGeneration)
        {
            blockedNoticeGeneration = dialogGeneration;
            log("已拦截提前上架：等待本次查价、价格和数量写入完成");
        }
        return true;
    }
    public void ObserveDialog(SellDialogKey? current)
    {
        if (current != null && current != manualDialog) manualDialog = null;
        // Closing/replacing a manually opened window cancels its pending quote before it
        // can write a price. A submitted sale still waits for inventory acknowledgement.
        if (dialogOwner != null && dialogOwner != current && !awaitingSaleAck) CancelWork();
    }
    private void CloseNewDialog(ulong retainer, BagItem item)
    {
        GameAccess.RequireRetainer(retainer);
        if (!GameAccess.DialogMatches(item)) throw new InvalidOperationException("待关闭的上架窗口已改变");
        ResetSaleState();
        GameAccess.Addon("RetainerSell")->Close(true);
    }
    private void OpenScriptedDialog(BagItem item, bool automatic = true)
    {
        scriptedDialog = new(GameAccess.ActiveRetainer, item.Container, item.Slot, item.Key);
        automaticDialog = automatic ? scriptedDialog : null;
        GameAccess.OpenNew(item);
    }
    public bool OnNewDialog(SellDialogKey current)
    {
        // The batch workflow already owns and queries a window it opened itself.
        if (scriptedDialog == current) { scriptedDialog = null; return true; }
        if (manualDialog == current) return true;
        if (suppressNewDialog) return true;
        if (Busy && awaitingSaleAck) return false;
        if (Busy) CancelWork();
        var agent = AgentRetainer.Instance();
        diagnostic?.Invoke($"Sale dialog entry: item={current.Item}, container={current.Container}, slot={current.Slot}, rawSlot={(agent == null ? "null" : agent->SellItemInventorySlot.ToString())}, autoPrice={config.AutoPriceNew}, autoConfirm={config.AutoConfirmNew}");
        // Choose the workflow from the window's source, not from a momentary failure
        // to find that source in the bag list. Otherwise a new sale silently becomes
        // a quote-only preview and reports completion without ever setting a price.
        if (current.Container != (uint)InventoryType.RetainerMarket && (config.AutoPriceNew || config.AutoConfirmNew))
        {
            if (!Begin()) return false;
            dialogOwner = current;
            Queue.Add(NewSaleEntry.WaitForSource(current, GameAccess.SellDialog, GameAccess.NewDialogItem, item =>
            {
                diagnostic?.Invoke($"New sale source ready: item={item.Key}, container={item.Container}, slot={item.Slot}, quantity={item.Quantity}");
                if (config.AutoConfirmNew)
                {
                    Queue.Prepend(InventorySaleSteps(current.RetainerId, item, true, config.AutoPriceNew));
                    return;
                }
                if (config.AutoPriceNew && TryCachedDialogDisposition(current.RetainerId, item)) return;
                Queue.Prepend(NewItemSteps(current.RetainerId, item, config.AutoConfirmNew, config.AutoPriceNew));
            }, config.TimeoutSeconds * 1000));
        }
        else if (data.CanPreviewInDailyRoutines)
        {
            if (!Begin()) return false;
            dialogOwner = current;
            Queue.Add(Query(current.Item.Id, preview: true).ToArray());
        }
        return true;
    }
}
