namespace AutoMarket.Core;

/// <summary>Compare a single unit, without stack rounding or floating-point loss.</summary>
public sealed record LowProfitPolicy(int Threshold, int TaxPercent)
{
    public PriceDecision? Evaluate(uint unitPrice, uint vendorPrice)
    {
        if (Threshold < 0 || TaxPercent is < 0 or > 5)
            throw new InvalidOperationException("税后差额阈值或卖出税率无效");
        var afterTax = unitPrice * (100m - TaxPercent) / 100m;
        if (afterTax > (decimal)vendorPrice + Threshold) return null;
        var comparison = new LowProfitResult(unitPrice, afterTax, vendorPrice, Threshold, TaxPercent);
        // A zero buyback value is still compared, but must never turn into a discard
        // or an attempt to vendor an item the game does not allow selling.
        return new(vendorPrice == 0 ? RuleAction.ReturnToPlayer : RuleAction.Vendor, 0, comparison.Description)
        {
            LowProfit = comparison,
        };
    }
}

public sealed record LowProfitResult(uint UnitPrice, decimal AfterTaxUnitPrice, uint VendorPrice, int Threshold, int TaxPercent)
{
    public string Description => $"税后单价 {AfterTaxUnitPrice:N2} ≤ 收购单价 {VendorPrice:N0} + 阈值 {Threshold:N0}（目标单价 {UnitPrice:N0}，税率 {TaxPercent}%）";
}
