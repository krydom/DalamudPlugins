namespace AutoMarket.Core;

public static class PricingEngine
{
    // These match Daily Routines' condition priority. Combined flags mean OR.
    private static readonly PriceCondition[] Priority = [PriceCondition.AboveMaximum, PriceCondition.AboveExpected,
        PriceCondition.ExcessiveReduction, PriceCondition.BelowVendor, PriceCondition.BelowMinimum, PriceCondition.BelowExpected];

    public static MarketQuote? Quote(MarketSnapshot snapshot, ItemKey key, ISet<ulong> ownRetainers)
    {
        if (snapshot.ItemId != key.Id) return null;
        var price = LowestOffer(snapshot.Offers, key.Id, ownRetainers);
        if (price > 0) return new(price, "本服 NQ/HQ 合并最低在售价");
        // Keep all local history in time order. Selection happens with the current
        // rule, vendor value and old listing price, including when reusing a cache.
        var prices = snapshot.History.Where(x => x.ItemId == key.Id && x.Price is > 0 and <= 999_999_999)
            .OrderByDescending(x => x.PurchaseTime).Select(x => x.Price).ToArray();
        return prices.Length == 0 ? null : new(prices[0], "本服成交单价（由新到旧，末尾改 9 后筛选）", MarketQuoteKind.LastSale, prices);
    }

    public static uint LowestOffer(IEnumerable<MarketOffer> offers, uint itemId, ISet<ulong> ownRetainers) =>
        offers.Where(x => x.ItemId == itemId && !x.SellingAsSet && x.Price > 0 && !ownRetainers.Contains(x.RetainerId))
            .Select(x => x.Price).DefaultIfEmpty(0u).Min();

    private static uint HistoryTarget(uint price)
    {
        uint place = 1;
        while (place < 10_000 && price / place >= 10) place *= 10;
        return (price / place + 1) * place - 1;
    }

    public static PriceDecision DecideAutomatic(ItemRule rule, uint oldPrice, MarketQuote? quote, uint vendorPrice,
        LowProfitPolicy? lowProfit = null, bool isCrystal = false)
    {
        if (!rule.Enabled) return PriceDecision.Skip("该物品规则已停用");
        if (quote == null || quote.Price == 0) return PriceDecision.Skip("本服没有可用在售报价，也没有可用成交记录");
        if (quote.Kind != MarketQuoteKind.LastSale)
            return Unchanged(EvaluateAutomatic(rule, oldPrice, quote.Price, false, vendorPrice, lowProfit, isCrystal), oldPrice);

        PriceDecision? latest = null;
        IReadOnlyList<uint> prices = quote.HistoryPrices is { Count: > 0 } history ? history : [quote.Price];
        foreach (var price in prices)
        {
            var candidate = EvaluateAutomatic(rule, oldPrice, price, true, vendorPrice, lowProfit, isCrystal)
                with { ReferencePrice = price };
            latest ??= candidate;
            // An already-matching price is still eligible. Apply the no-op shortcut
            // only after selecting the newest eligible transaction.
            if (candidate.SetsPrice) return Unchanged(candidate, oldPrice);
        }
        // No usable alternative: retain the original latest-price disposition.
        return latest! with { Reason = $"本服历史无符合条件记录，按最新成交 {latest.ReferencePrice:N0} 处理；{latest.Reason}" };
    }

    private static PriceDecision EvaluateAutomatic(ItemRule rule, uint oldPrice, uint referencePrice, bool fromHistory,
        uint vendorPrice, LowProfitPolicy? lowProfit, bool isCrystal)
    {
        if (referencePrice == 0 || referencePrice > (fromHistory ? 999_999_999u : 1_000_000_000u)) return PriceDecision.Skip("计算价格超出游戏范围");
        var target = fromHistory ? HistoryTarget(referencePrice) : referencePrice - 1;
        if (isCrystal) target = Math.Max(1u, target);
        var reason = fromHistory ? $"本服最近成交单价中首条符合条件：{referencePrice:N0} → {target:N0}（最多末 4 位改为 9，保留首位）" : "NQ/HQ 合并最低在售价减 1";
        if (isCrystal && !fromHistory && referencePrice == 1) reason = "本服最低在售价为 1，按游戏最低单价 1 上架";
        // Check before the unchanged-price shortcut and per-item price floors: a low
        // margin listing must also be withdrawn when its current price already matches.
        if (!isCrystal && lowProfit?.Evaluate(target, vendorPrice) is { } fallback) return fallback;
        if (!isCrystal && !fromHistory && referencePrice <= 1) return PriceDecision.Skip("本服最低价不高于 1 金币，无法再减 1");
        var result = Evaluate(rule, oldPrice, referencePrice, vendorPrice, target, isCrystal: isCrystal);
        // Both qualities must receive the same formula price. A protective rule may skip
        // or withdraw an item, but must not substitute different HQ/NQ price floors.
        if (result.SetsPrice && result.Price != target)
            return PriceDecision.Skip(fromHistory
                ? $"本服成交 {referencePrice:N0} 转换为 {target:N0} 后不符合价格保护规则"
                : $"{reason}不符合价格保护规则");
        return result.SetsPrice ? result with { Reason = reason } : result;
    }

    private static PriceDecision Unchanged(PriceDecision result, uint oldPrice) =>
        result.SetsPrice && result.Price == oldPrice ? PriceDecision.Skip("价格无需修改") with { ReferencePrice = result.ReferencePrice } : result;

    public static PriceDecision DecideNewListing(ItemRule rule, uint dialogPrice, MarketQuote? quote, uint vendorPrice,
        bool autoPrice, LowProfitPolicy? lowProfit, bool isCrystal = false)
    {
        if (autoPrice) return DecideAutomatic(rule, 0, quote, vendorPrice, lowProfit, isCrystal);
        if (dialogPrice is < 1 or > 999_999_999) return PriceDecision.Skip("上架单价超出游戏范围");
        return (!isCrystal ? lowProfit?.Evaluate(dialogPrice, vendorPrice) : null) ?? new(RuleAction.Expected, dialogPrice, "使用窗口单价");
    }

    public static PriceDecision Decide(ItemRule rule, uint oldPrice, uint marketPrice, uint vendorPrice, uint? forcePrice = null,
        LowProfitPolicy? lowProfit = null, bool isCrystal = false) =>
        Unchanged(Evaluate(rule, oldPrice, marketPrice, vendorPrice, forcePrice, lowProfit, isCrystal), oldPrice);

    private static PriceDecision Evaluate(ItemRule rule, uint oldPrice, uint marketPrice, uint vendorPrice, uint? forcePrice = null,
        LowProfitPolicy? lowProfit = null, bool isCrystal = false)
    {
        if (!rule.Enabled && !forcePrice.HasValue) return PriceDecision.Skip("该物品规则已停用");
        if (marketPrice == 0 && !forcePrice.HasValue) return PriceDecision.Skip("没有可用的市场价格");
        var raw = forcePrice.HasValue ? forcePrice.Value : rule.Mode == ReductionMode.Fixed
            ? (decimal)marketPrice - rule.Reduction : marketPrice * (1 - rule.Percentage / 100m);
        if (raw < 1 || raw > 999_999_999) return PriceDecision.Skip("计算价格超出游戏范围");
        var price = (uint)decimal.Floor(raw);
        // Crystals always remain market sales; only the game's valid price range
        // applies. This also covers explicit prices and already-matching listings.
        if (isCrystal) return new(RuleAction.Expected, price, "水晶类市场出售");
        if (lowProfit?.Evaluate(price, vendorPrice) is { } fallback) return fallback;
        foreach (var condition in Priority)
        {
            var guard = rule.Guards.FirstOrDefault(x => (x.Conditions & condition) != 0);
            if (guard == null) continue;
            var met = condition switch
            {
                PriceCondition.AboveMaximum => price > rule.Maximum,
                PriceCondition.AboveExpected => price > rule.Expected,
                PriceCondition.ExcessiveReduction => oldPrice > price && rule.MaxReduction > 0 && (long)oldPrice - price > rule.MaxReduction,
                PriceCondition.BelowVendor => price <= vendorPrice,
                PriceCondition.BelowMinimum => price < rule.Minimum,
                PriceCondition.BelowExpected => price < rule.Expected,
                _ => false,
            };
            if (!met) continue;
            var fixedPrice = guard.Action switch { RuleAction.Minimum => rule.Minimum, RuleAction.Expected => rule.Expected, RuleAction.Maximum => rule.Maximum, _ => 0u };
            if (fixedPrice > 0)
            {
                var guardedPrice = Math.Clamp(fixedPrice, rule.Minimum, rule.Maximum);
                return new(guard.Action, guardedPrice, $"触发 {condition}");
            }
            return new(guard.Action, 0, $"触发 {condition}");
        }
        // Bounds always apply, even if the optional exceptional-condition list is empty.
        price = Math.Clamp(price, rule.Minimum, rule.Maximum);
        return new(RuleAction.Expected, price, forcePrice.HasValue ? "手动指定" : "市场改价");
    }
}
