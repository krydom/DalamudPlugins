using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace AutoMarket.Game;

internal sealed unsafe partial class MarketAutomation
{
    // Also covers single-batch items relisted during the repricing phase of a full task.
    private readonly HashSet<(ulong Retainer, ItemKey Item)> singleBatchSalePlans = [];

    public void ListOne(BagItem item, bool automatic)
    {
        if (!Begin()) return;
        var retainer = GameAccess.ActiveRetainer;
        if (automatic)
        {
            Queue.Add(InventorySaleSteps(retainer, item, false, config.AutoPriceNew).ToArray());
            return;
        }
        Queue.Add(Once("打开上架窗口", () =>
        {
            GameAccess.RequireRetainer(retainer);
            manualDialog = new(retainer, item.Container, item.Slot, item.Key);
            OpenScriptedDialog(item, false);
        }), Step("等待上架窗口", () => GameAccess.DialogMatches(item)));
        if (data.CanPreviewInDailyRoutines) Queue.Add(Query(item.Key.Id, preview: true).ToArray());
    }
    private int NewItemQuantity(BagItem item) => InventoryPlanner.ListQuantity(config.Rule(item.Key), item,
        GameAccess.BagsForSaleSource(item));

    private sealed record SaleBatch(int Quantity, Action Acknowledged, uint? FixedPrice, Action<uint> RecordPrice, Action ValidateInventory);

    private IEnumerable<WorkStep> InventorySaleSteps(ulong retainer, BagItem item, bool dialogOpen, bool autoPrice,
        Action<ItemKey>? skipped = null, Func<BagItem, bool>? includeOther = null)
    {
        // A withdrawal goes to player inventory. Retainer bags and armoury sources
        // retain their existing scope and never collect items into a different inventory.
        if (!NativeInventorySources.Bags().Contains((InventoryType)item.Container))
            return StackSaleSteps(retainer, item, dialogOpen, autoPrice, skipped, includeOther: includeOther);
        var operations = new ConsolidateSaleOperations(this, retainer, autoPrice, skipped, includeOther);
        return new InventorySaleWorkflow(Queue, operations, config.TimeoutSeconds * 1000)
            .Build(retainer, item, dialogOpen, config.Rule, includeOther);
    }

    private IEnumerable<WorkStep> StackSaleSteps(ulong retainer, BagItem item, bool dialogOpen, bool autoPrice, Action<ItemKey>? skipped = null,
        bool allMatching = false, Func<BagItem, bool>? includeOther = null, uint? fixedPrice = null)
    {
        yield return Once($"规划 {item.Name} 的出售数量", () =>
        {
            GameAccess.RequireRetainer(retainer);
            if (dialogOpen && !GameAccess.DialogMatches(item)) throw new InvalidOperationException("上架窗口已改变");
            var bags = GameAccess.BagsForSaleSource(item);
            var plans = InventoryPlanner.PlanSale(config.Rule, item, bags, allMatching, includeOther);
            List<WorkStep> work = [];
            foreach (var plan in plans)
            {
                var source = plan.Source;
                var batches = plan.Batches;
                var useOpen = dialogOpen && source == item;
                Action? onSkipped = skipped == null ? null : () => skipped(source.Key);
                if (InventoryPlanner.SingleBatchOnly(source) && batches.Count > 0) singleBatchSalePlans.Add((retainer, source.Key));
                diagnostic?.Invoke($"Stack sale plan: item={source.Key}, source={source.Container}:{source.Slot}, stacks={InventoryPlanner.SaleSources(source, bags, allMatching).Length}, total={batches.Sum()}, batches=[{string.Join(',', batches.Take(20))}], batchCount={batches.Count}, allMatching={allMatching}, qualities={plans.Length}");
                var operations = new StackSaleOperations(this, retainer, source, autoPrice, onSkipped, allMatching);
                if (useOpen && !autoPrice) operations.FixedPrice = (uint)Math.Max(1, GameAccess.ReadSaleDialog().AgentPrice);
                else if (source == item && !autoPrice) operations.FixedPrice = fixedPrice;
                if (batches.Count == 0) { onSkipped?.Invoke(); log($"{source.Name}：没有超过保留量的可售库存"); }
                else if (batches.Count > 1 || plans.Length > 1) log($"{source.Name}{(source.Key.Hq ? " HQ" : " NQ")}：准备处理可售库存，共 {batches.Sum()} 个");
                // Build both plans against the same inventory snapshot. The second quality
                // validates its original slots before selling and keeps its original batches.
                work.AddRange(new StackSaleWorkflow(Queue, operations, config.TimeoutSeconds * 1000)
                    .Build(source, bags, batches, useOpen, allMatching));
            }
            Queue.Prepend(work);
        }) with { IntervalMs = 0, ContinueImmediately = true };
    }

    private sealed class StackSaleOperations(MarketAutomation owner, ulong retainer, BagItem anchor, bool autoPrice, Action? skipped,
        bool allMatching) : IStackSaleOperations
    {
        public uint? FixedPrice;
        public PriceDecision? CachedDisposition() => autoPrice ? owner.data.CachedDisposition(anchor.Key, anchor.VendorPrice, isCrystal: anchor.IsCrystal) : null;
        public IEnumerable<WorkStep> DisposeStock(BagItem item, int quantity, PriceDecision decision, Action acknowledged, Action validateInventory)
        {
            yield return owner.Once("核对缓存处置与可售库存", () =>
            {
                validateInventory();
                var rule = owner.config.Rule(item.Key);
                var available = InventoryPlanner.SaleSources(anchor, Inventory(), allMatching).Sum(x => x.Quantity) - rule.KeepQuantity;
                if (quantity > available || owner.data.CachedDisposition(item.Key, item.VendorPrice, isCrystal: item.IsCrystal) != decision)
                    throw new InvalidOperationException("可售库存、规则或价格缓存已变化，已停止直接出售");
                owner.manualDialog = null;
                skipped?.Invoke();
            }) with { IntervalMs = 0, ContinueImmediately = true };
            foreach (var step in owner.NewDispositionSteps(retainer, item, quantity, decision, false,
                new(quantity, acknowledged, null, _ => { }, validateInventory))) yield return step;
        }
        public IReadOnlyList<BagItem> Inventory()
        {
            GameAccess.RequireRetainer(retainer);
            if (!GameAccess.MarketLoaded) throw new InvalidOperationException("雇员出售品列表已关闭");
            return GameAccess.BagsForSaleSource(anchor);
        }
        public bool CanSell(int quantity)
        {
            var inventory = Inventory();
            var rule = owner.config.Rule(anchor.Key);
            var listings = GameAccess.Listings();
            var available = InventoryPlanner.SaleSources(anchor, inventory, allMatching).Sum(x => x.Quantity) - rule.KeepQuantity;
            string? reason = !rule.Enabled ? "物品规则已停用" : available < quantity ? "可售数量不足或保留量已改变" :
                listings.Count >= 20 ? "雇员出售品已满" : listings.Count(x => x.Key == anchor.Key) >= rule.MaxListings ? "已达到同类上架条数上限" : null;
            if (reason == null) return true;
            skipped?.Invoke();
            owner.log($"{anchor.Name}：{reason}，停止后续组，剩余物品保留在背包");
            return false;
        }
        public IEnumerable<WorkStep> CloseDialog(BagItem item)
        {
            yield return owner.Once("关闭上一组的上架窗口", () => owner.CloseNewDialog(retainer, item)) with { IntervalMs = 0 };
            yield return owner.Step("等待上架窗口关闭", () =>
            {
                GameAccess.RequireRetainer(retainer);
                return !GameAccess.Ready("RetainerSell");
            }) with { IntervalMs = 0, ContinueImmediately = true };
        }
        public void Merge(BagItem from, BagItem into)
        {
            GameAccess.RequireRetainer(retainer);
            GameAccess.MergeStacks(from, into);
        }
        public IEnumerable<WorkStep> Sell(BagItem item, int quantity, bool dialogOpen, Action acknowledged, Action validateInventory) =>
            owner.OpenAndListSteps(retainer, item, autoPrice, skipped, dialogOpen,
                new(quantity, acknowledged, autoPrice ? null : FixedPrice, price => FixedPrice ??= price, validateInventory));
        public void Log(string message) => owner.log(message);
    }

    private bool TryCachedDialogDisposition(ulong retainer, BagItem item)
    {
        GameAccess.RequireRetainer(retainer);
        if (!GameAccess.MarketLoaded || !GameAccess.Matches(item, 1))
            throw new InvalidOperationException("待出售物品或雇员出售界面已变化");
        var result = data.CachedDisposition(item.Key, item.VendorPrice, isCrystal: item.IsCrystal);
        if (result == null) return false;
        var quantity = NewItemQuantity(item);
        if (quantity < 1) return false;
        Queue.Prepend(NewDispositionSteps(retainer, item, quantity, result, true));
        return true;
    }
    private IEnumerable<WorkStep> OpenAndListSteps(ulong retainer, BagItem item, bool autoPrice, Action? skipped,
        bool dialogOpen, SaleBatch batch)
    {
        yield return Once($"准备 {item.Name} 的上架窗口", () =>
        {
            GameAccess.RequireRetainer(retainer);
            // An explicit automatic action revokes an earlier manual-window exception,
            // including when the game reuses the same item and addon instance.
            manualDialog = null;
        }) with { IntervalMs = 0, ContinueImmediately = true };
        if (!dialogOpen)
        {
            yield return Step("等待上一组上架窗口关闭", () =>
            {
                GameAccess.RequireRetainer(retainer);
                return !GameAccess.Ready("RetainerSell");
            }) with { IntervalMs = 0, ContinueImmediately = true };
            yield return Once("打开上架窗口", () => OpenScriptedDialog(item)) with { IntervalMs = 0 };
            yield return Step("等待上架窗口", () => GameAccess.DialogMatches(item)) with { IntervalMs = 0, ContinueImmediately = true };
        }
        foreach (var step in NewItemSteps(retainer, item, true, autoPrice, skipped, batch)) yield return step;
    }
    private IEnumerable<WorkStep> NewItemSteps(ulong retainer, BagItem item, bool confirm, bool autoPrice, Action? skipped = null,
        SaleBatch? batch = null)
    {
        var cancelled = false;
        var quantity = 0;
        SaleReceipt? receipt = null;
        var owner = new SellDialogKey(retainer, item.Container, item.Slot, item.Key);
        SaleConfirmation? confirmation = null;
        uint appliedPrice = 0;
        var rewriteAttempts = 0;
        long nextRewrite = 0;
        yield return Once($"准备上架 {item.Name}", () =>
        {
            unsafe
            {
            GameAccess.RequireRetainer(retainer);
            if (!GameAccess.DialogMatches(item)) throw new InvalidOperationException("上架窗口已关闭或改变");
            if (confirm && !SaleGuardAvailable) throw new InvalidOperationException("上架确认保护不可用，已停止自动上架");
            confirmation = new(owner, dialogGeneration);
            if (confirm) saleConfirmation = confirmation;
            var available = NewItemQuantity(item);
            quantity = batch?.Quantity ?? available;
            if (quantity > available) throw new InvalidOperationException("本组上架数量已超过可售库存或数量上限");
            if (quantity < 1) { cancelled = true; skipped?.Invoke(); dialogOwner = null; GameAccess.Addon("RetainerSell")->Close(true); }
            }
        }) with { IntervalMs = 0, ContinueImmediately = true };
        if (autoPrice || data.CanPreviewInDailyRoutines)
            foreach (var s in Query(item.Key.Id, preview: !autoPrice)) yield return s with { Tick = () => cancelled || s.Tick(), IntervalMs = 0, ContinueImmediately = true };
        yield return Once("设置上架价格与数量", () =>
        {
            unsafe
            {
            if (cancelled) return;
            GameAccess.RequireRetainer(retainer);
            if (!GameAccess.DialogMatches(item)) throw new InvalidOperationException("上架窗口已改变");
            batch?.ValidateInventory();
            confirmation!.RequireWindow(owner, dialogGeneration);
            var agent = AgentRetainer.Instance();
            var result = PricingEngine.DecideNewListing(config.Rule(item.Key), batch?.FixedPrice ?? (uint)Math.Max(1, agent->SellItemUnitPrice),
                autoPrice ? data.Quote(item.Key) : null, item.VendorPrice, autoPrice, config.GetLowProfitPolicy(), item.IsCrystal);
            diagnostic?.Invoke($"Sale decision: item={item.Key}, vendorUnitPrice={item.VendorPrice}, lowProfitEnabled={config.AutoVendorLowProfit}, threshold={config.VendorProfitThreshold}, taxPercent={config.SellingTaxPercent}, action={result.Action}, price={result.Price}, reason={result.Reason}");
            if (!result.SetsPrice)
            {
                // Revoke the market-sale permission before closing the addon. No fill or
                // confirmation below may run once the item has been routed to a vendor.
                cancelled = true; skipped?.Invoke();
                CloseNewDialog(retainer, item);
                log($"取消上架 {item.Name}：{result.Reason}");
                if (result.Action == RuleAction.Vendor || result.LowProfit != null)
                    Queue.Prepend(NewDispositionSteps(retainer, item, quantity, result, false, batch));
                return;
            }
            var price = result.Price;
            GameAccess.FillDialog(item, price, quantity);
            appliedPrice = price;
            batch?.RecordPrice(price);
            confirmation!.Applied(price, quantity, frame);
            nextRewrite = Environment.TickCount64 + 350;
            log($"{item.Name}：上架单价 {price:N0}，数量 {quantity}{(confirm ? "，等待游戏核对" : "，等待手动确认")}{(result.ReferencePrice.HasValue ? $"；{result.Reason}" : "")}");
            }
        }) with { IntervalMs = 0 };
        if (!confirm) yield break;
        yield return Step("核对游戏价格与数量后确认上架", () =>
        {
            unsafe
            {
            if (cancelled) return true;
            GameAccess.RequireRetainer(retainer);
            if (!GameAccess.DialogMatches(item) || !GameAccess.Matches(item, quantity)) throw new InvalidOperationException("待上架物品已变化");
            var values = GameAccess.ReadSaleDialog();
            if (!confirmation!.Observe(owner, dialogGeneration, values, frame))
            {
                if (!values.Matches(appliedPrice, quantity) && rewriteAttempts < 2 && Environment.TickCount64 >= nextRewrite)
                {
                    GameAccess.FillDialog(item, appliedPrice, quantity);
                    rewriteAttempts++;
                    nextRewrite = Environment.TickCount64 + 350;
                    log($"{item.Name}：价格或数量尚未同步，重新填写第 {rewriteAttempts} 次；尚未提交上架");
                }
                return false;
            }
            batch?.ValidateInventory();
            if (quantity > NewItemQuantity(item)) throw new InvalidOperationException("确认前可售数量或保留量已改变");
            var sourceCount = InventoryManager.Instance()->GetInventorySlot((InventoryType)item.Container, item.Slot)->Quantity;
            receipt = new(item, sourceCount, quantity, appliedPrice, GameAccess.Listings());
            awaitingSaleAck = true;
            confirmation.Submit(owner, dialogGeneration, GameAccess.ReadSaleDialog(), () => GameAccess.Callback(GameAccess.Addon("RetainerSell"), 0));
            log($"{item.Name}：已核对并提交上架，单价 {appliedPrice:N0}，数量 {quantity}");
            return true;
            }
        }) with { IntervalMs = 0, TimeoutMs = Math.Min(config.TimeoutSeconds * 1000, 5000) };
        yield return Step("等待上架生效", () =>
        {
            unsafe
            {
            if (cancelled) return true;
            GameAccess.RequireRetainer(retainer);
            var source = InventoryManager.Instance()->GetInventorySlot((InventoryType)item.Container, item.Slot);
            var left = source == null || source->ItemId == 0 ? 0 : source->Quantity;
            var listings = GameAccess.Listings();
            var acknowledged = receipt!.Acknowledged(left, listings);
            if (acknowledged)
            {
                ResetSaleState();
                log($"{item.Name}：上架已确认，单价 {appliedPrice:N0}，数量 {quantity}");
                batch?.Acknowledged();
            }
            return acknowledged;
            }
        }) with { IntervalMs = 0, ContinueImmediately = true };
    }
    public void AutoList(bool retainerBags = false)
    {
        if (!Begin()) return;
        if (!GameAccess.MarketLoaded) { log("请先打开雇员出售品列表"); return; }
        Queue.Add(Once("按规则自动上架", () => AutoListNext(GameAccess.ActiveRetainer, retainerBags, [], 0)));
    }
    private void AutoListNext(ulong retainerId, bool retainerBags, HashSet<ItemKey> skipped, int iterations)
    {
        GameAccess.RequireRetainer(retainerId);
        if (!GameAccess.MarketLoaded) throw new InvalidOperationException("出售品列表已关闭");
        var listings = GameAccess.Listings();
        if (iterations >= 20) return;
        var bags = GameAccess.Bags(retainerBags);
        bool EligibleQuality(BagItem x)
        {
            var rule = config.Rule(x.Key);
            return x.Marketable && rule.ItemId != 0 && rule.Enabled && rule.AutoList && rule.MaxListings > 0 && !skipped.Contains(x.Key) &&
                (!InventoryPlanner.SingleBatchOnly(x) || !singleBatchSalePlans.Contains((retainerId, x.Key)));
        }
        bool Eligible(BagItem x) => EligibleQuality(x) && InventoryPlanner.ListQuantity(config.Rule(x.Key), x, bags) > 0 &&
            ((!retainerBags && ConsolidationPlanner.FromInventory(config.Rule, retainerId, x, bags, listings, EligibleQuality) != null) ||
             (listings.Count < 20 && listings.Count(l => l.Key == x.Key) < config.Rule(x.Key).MaxListings));
        var next = bags.FirstOrDefault(Eligible);
        if (next == null) return;
        var work = InventorySaleSteps(retainerId, next, false, true, key => skipped.Add(key), includeOther: EligibleQuality).ToList();
        work.Add(Once("检查下一件规则物品", () => AutoListNext(retainerId, retainerBags, skipped, iterations + 1)));
        Queue.Prepend(work);
    }
}
