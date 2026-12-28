using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using Action = System.Action;

namespace AutoMarket.Game;

internal sealed unsafe partial class MarketAutomation
{
    public void Return(IEnumerable<MarketItem> items, RuleAction action)
    {
        var snapshot = items.ToArray();
        if (snapshot.Length == 0 || !Begin()) return;
        Queue.Add(snapshot.SelectMany(x => ReturnSteps(x, action)).ToArray());
    }
    private IEnumerable<WorkStep> ReturnSteps(MarketItem item, RuleAction action, LowProfitResult? lowProfit = null)
    {
        ReturnedItemReceipt? receipt = null;
        var verifyReturn = action == RuleAction.Vendor || lowProfit != null;
        var containers = verifyReturn ? GameAccess.PlayerReturnContainers(item.Key.Id) : [];
        var player = action != RuleAction.ReturnToRetainer;
        yield return Step($"收回 {item.Name}", () =>
        {
            if (action == RuleAction.Vendor && item.VendorPrice == 0) throw new InvalidOperationException("该物品不可出售给系统商店");
            GameAccess.RequireRetainer(item.RetainerId);
            if (verifyReturn)
            {
                if (!GameAccess.TryReadReturnInventory(containers, out var before)) return false;
                receipt = new(before, item.Key, item.Quantity);
            }
            GameAccess.ReturnItem(item, player);
            return true;
        });
        yield return Step("等待收回完成", () => GameAccess.ListingGone(item));
        if (verifyReturn)
        {
            yield return Step("等待物品进入玩家背包或兵装库", () =>
            {
                GameAccess.RequireRetainer(item.RetainerId);
                if (!GameAccess.MarketLoaded) throw new InvalidOperationException("雇员出售品列表已关闭");
                if (!GameAccess.TryReadReturnInventory(containers, out var inventory) ||
                    !receipt!.TryResolve(inventory, out var parts)) return false;
                diagnostic?.Invoke($"Return receipt: item={item.Key}, quantity={item.Quantity}, destinations=[{string.Join(',', parts.Select(x => $"{(InventoryType)x.Item.Container}:{x.Item.Slot}x{x.Quantity}"))}]");
                if (action == RuleAction.Vendor)
                {
                    var work = parts.SelectMany(x => VendorSteps(item.RetainerId, x.Item, x.Quantity, lowProfit == null)).ToList();
                    if (lowProfit != null)
                        work.Add(Once("记录税后低利润出售结果", () => ReportLowProfit(item.Name, item.Key, item.Quantity, lowProfit, true)));
                    Queue.Prepend(work);
                }
                else if (lowProfit != null) ReportLowProfit(item.Name, item.Key, item.Quantity, lowProfit, true);
                return true;
            });
        }
        else yield return Once("记录收回", () => log($"{item.Name} ×{item.Quantity} 已收回至{(player ? "玩家背包" : "雇员背包")}"));
    }
    public void SellToVendor(BagItem item, int quantity)
    {
        if (!Begin()) return;
        Queue.Add(VendorSteps(GameAccess.ActiveRetainer, item, quantity).ToArray());
    }
    private void ReportLowProfit(string name, ItemKey key, int quantity, LowProfitResult result, bool withdrawn)
    {
        var action = result.VendorPrice == 0
            ? (withdrawn ? "不可出售，已收回并保留在玩家背包或兵装库" : "不可出售，已取消上架并保留在原背包")
            : (withdrawn ? "已收回并委托雇员出售" : "已委托雇员出售");
        dispositionLog($"{name}{(key.Hq ? " HQ" : "")} ×{quantity}：{action}；{result.Description}");
    }
    private IEnumerable<WorkStep> VendorSteps(ulong retainerId, BagItem item, int quantity, bool report = true)
    {
        var beforeQuantity = 0;
        var numericSent = false;
        var yesSent = false;
        yield return Once($"打开 {item.Name} 的出售菜单", () =>
        {
            unsafe
            {
            GameAccess.RequireRetainer(retainerId);
            if (!GameAccess.MarketLoaded) throw new InvalidOperationException("雇员出售品列表已关闭");
            if (!GameAccess.Matches(item, quantity) || item.VendorPrice == 0 || quantity < 1)
                throw new InvalidOperationException("待出售物品或数量已变化");
            if (GameAccess.Ready("SelectYesno") || GameAccess.Ready("InputNumeric"))
                throw new InvalidOperationException("请先关闭当前确认窗口");
            beforeQuantity = InventoryManager.Instance()->GetInventorySlot((InventoryType)item.Container, item.Slot)->Quantity;
            AgentInventoryContext.Instance()->OpenForItemSlot((InventoryType)item.Container, item.Slot, 0, GameAccess.Addon("RetainerSellList")->Id);
            }
        });
        yield return Step("选择出售至系统商店", () =>
        {
            unsafe
            {
            GameAccess.RequireRetainer(retainerId);
            var ctx = AgentInventoryContext.Instance();
            if (ctx == null || ctx->TargetInventoryId != (InventoryType)item.Container || ctx->TargetInventorySlotId != item.Slot)
                throw new InvalidOperationException("物品右键菜单已改变");
            var label = Services.Data.GetExcelSheet<Addon>().GetRow(5480).Text.ToString();
            return GameAccess.SelectMenu("ContextMenu", label);
            }
        });
        yield return Step("等待并核对系统出售", () =>
        {
            unsafe
            {
            GameAccess.RequireRetainer(retainerId);
            var slot = InventoryManager.Instance()->GetInventorySlot((InventoryType)item.Container, item.Slot);
            var remaining = slot != null && slot->GetBaseItemId() == item.Key.Id && slot->IsHighQuality() == item.Key.Hq ? slot->Quantity : 0;
            if (remaining == beforeQuantity - quantity) { if (report) log($"系统出售：{item.Name} ×{quantity}"); return true; }
            if (remaining != beforeQuantity) throw new InvalidOperationException("背包数量出现意外变化");
            var a = AgentRetainer.Instance();
            var shop = a == null ? null : a->ShopEventHandler;
            if (shop == null || !shop->IsTradingWithRetainer || shop->SellInventoryType != (InventoryType)item.Container ||
                shop->SellInventorySlot != item.Slot || shop->TransactionItemId % 1_000_000 != item.Key.Id) return false;
            if (!numericSent && GameAccess.Ready("InputNumeric"))
            {
                GameAccess.Callback(GameAccess.Addon("InputNumeric"), quantity);
                numericSent = true;
            }
            if (!yesSent && shop->WaitingForSellConfirm && shop->TransactionItemCount == quantity && GameAccess.Ready("SelectYesno"))
            {
                GameAccess.Callback(GameAccess.Addon("SelectYesno"), 0);
                yesSent = true;
            }
            return false;
            }
        });
    }
    private IEnumerable<WorkStep> NewDispositionSteps(ulong retainer, BagItem item, int quantity, PriceDecision result, bool closeDialog,
        SaleBatch? batch = null)
    {
        if (closeDialog)
            yield return Once("关闭上架窗口", () => CloseNewDialog(retainer, item)) with { IntervalMs = 0 };
        yield return Step("等待上架窗口关闭", () =>
        {
            GameAccess.RequireRetainer(retainer);
            batch?.ValidateInventory();
            if (!GameAccess.Matches(item, result.Action == RuleAction.Vendor ? quantity : 1))
                throw new InvalidOperationException("待出售来源物品已变化");
            return !GameAccess.Ready("RetainerSell");
        }) with { IntervalMs = 0, ContinueImmediately = true };
        if (result.Action == RuleAction.Vendor)
            foreach (var step in VendorSteps(retainer, item, quantity, result.LowProfit == null)) yield return step;
        if (result.LowProfit != null)
            yield return Once("记录税后低利润处理结果", () => ReportLowProfit(item.Name, item.Key, quantity, result.LowProfit, false)) with { IntervalMs = 0 };
        else if (result.Action != RuleAction.Vendor)
            yield return Once("记录跳过上架", () => log($"跳过 {item.Name}：{result.Reason}；物品保留在背包")) with { IntervalMs = 0 };
        if (result.Action == RuleAction.Vendor && batch != null)
            yield return Once("确认本组系统出售完成", batch.Acknowledged) with { IntervalMs = 0, ContinueImmediately = true };
    }
}
