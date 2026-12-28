namespace AutoMarket.Core;

internal sealed class MarketQueryException(string message) : Exception(message);

internal interface IRepriceOperations
{
    MarketItem RequireListing(MarketItem item);
    IReadOnlyList<ItemKey> TryConsolidate(MarketItem item);
    IEnumerable<WorkStep> Query(uint itemId);
    MarketQuote? Quote(ItemKey key);
    ItemRule Rule(ItemKey key);
    LowProfitPolicy? LowProfitPolicy { get; }
    void SetPrice(MarketItem item, uint price);
    void HandleRuleAction(MarketItem item, PriceDecision decision);
    void CancelQuery();
    void Log(string message);
}

/// <summary>One listing at a time, including its market board selection and acknowledgement.</summary>
internal sealed class RepriceWorkflow(IRepriceOperations operations, int timeoutMs)
{
    public IEnumerable<WorkStep> Build(IEnumerable<MarketItem> items, uint? manual = null)
    {
        // Scoped to this batch. Non-adjacent slots and both qualities may share the
        // same result, but a different target or any unconfirmed write must be reported.
        HashSet<(uint ItemId, uint Price)> reportedPrices = [];
        HashSet<(uint ItemId, string Reason)> reportedSkips = [];
        HashSet<(ulong RetainerId, ItemKey Key)> consolidated = [];
        foreach (var item in items)
            foreach (var step in Steps(item, manual, reportedPrices, reportedSkips, consolidated))
                yield return step;
    }

    private IEnumerable<WorkStep> Steps(MarketItem item, uint? manual,
        HashSet<(uint ItemId, uint Price)> reportedPrices, HashSet<(uint ItemId, string Reason)> reportedSkips,
        HashSet<(ulong RetainerId, ItemKey Key)> consolidated)
    {
        var skipped = false;
        var submitted = false;
        uint target = 0;
        uint previous = 0;
        MarketQuote? quote = null;
        string? pricingSource = null;
        WorkStep Once(string name, Action action, bool continueImmediately = false) =>
            new(name, () => { action(); return true; }, timeoutMs, IntervalMs: 0, ContinueImmediately: continueImmediately);
        void ReportPrice()
        {
            if (reportedPrices.Add((item.Key.Id, target)))
                operations.Log($"{item.Name}{(item.Key.Hq ? " HQ" : "")}：{previous:N0} → {target:N0}；{pricingSource ?? "手动价格"}");
        }

        yield return Once($"检查 {item.Name}", () =>
        {
            // Relisting can reuse the old market slots. Skip every old member of this
            // group before checking slot identity or scheduling another quote.
            var group = (item.RetainerId, item.Key);
            if (consolidated.Contains(group)) { skipped = true; return; }
            operations.RequireListing(item);
            if (!manual.HasValue && !operations.Rule(item.Key).Enabled)
            {
                skipped = true;
                if (reportedSkips.Add((item.Key.Id, "该物品规则已停用")))
                    operations.Log($"跳过 {item.Name}：该物品规则已停用；继续下一件");
                return;
            }
            // Skip before invoking the game adapter, so exempt items do not need
            // a backpack snapshot or enter the quantity-driven withdrawal path.
            if (!manual.HasValue && ConsolidationPlanner.CanConsolidate(item) && operations.TryConsolidate(item) is { Count: > 0 } keys)
            {
                foreach (var key in keys) consolidated.Add((item.RetainerId, key));
                skipped = true;
                return;
            }
        }, continueImmediately: true);
        if (!manual.HasValue)
            foreach (var step in operations.Query(item.Key.Id))
                yield return step with
                {
                    IntervalMs = 0,
                    ContinueImmediately = true,
                    Tick = () => skipped || step.Tick(),
                    Recover = error =>
                    {
                        if (error is not (MarketQueryException or TimeoutException)) return false;
                        operations.RequireListing(item);
                        skipped = true;
                        operations.CancelQuery();
                        operations.Log($"跳过 {item.Name}：{error.Message}；继续下一件");
                        return true;
                    }
                };
        // Always yield after submitting a price (or scheduling a rule action), so a
        // single frame cannot issue multiple price mutations before observing the game.
        yield return Once($"计算并修改 {item.Name} 的价格", () =>
        {
            if (skipped) return;
            var current = operations.RequireListing(item);
            quote = manual.HasValue ? null : operations.Quote(item.Key);
            var rule = operations.Rule(item.Key);
            var result = manual.HasValue
                ? PricingEngine.Decide(rule, current.Price, 0, current.VendorPrice, manual, operations.LowProfitPolicy, current.IsCrystal)
                : PricingEngine.DecideAutomatic(rule, current.Price, quote, current.VendorPrice, operations.LowProfitPolicy, current.IsCrystal);
            if (result.SetsPrice)
            {
                pricingSource = result.ReferencePrice.HasValue ? result.Reason : quote?.Source;
                previous = current.Price;
                target = result.Price;
                operations.SetPrice(item, target);
                submitted = true;
            }
            else
            {
                skipped = true;
                if (result.Action is RuleAction.ReturnToPlayer or RuleAction.ReturnToRetainer or RuleAction.Vendor)
                    operations.HandleRuleAction(current, result);
                else if (reportedSkips.Add((item.Key.Id, result.Reason)))
                    operations.Log($"跳过 {item.Name}：{result.Reason}；继续下一件");
            }
        });
        yield return new($"等待 {item.Name} 报价更新", () =>
            {
                if (skipped || !submitted) return true;
                if (operations.RequireListing(item).Price != target) return false;
                ReportPrice();
                return true;
            },
            Math.Min(timeoutMs, 5000), error =>
            {
                if (error is not TimeoutException) return false;
                var current = operations.RequireListing(item);
                if (current.Price == target) { ReportPrice(); return true; }
                skipped = true;
                operations.Log($"{item.Name}：已提交 {target:N0}，未收到报价更新确认，当前 {current.Price:N0}；继续下一件");
                return true;
            }, IntervalMs: 0, ContinueImmediately: true);
    }
}
