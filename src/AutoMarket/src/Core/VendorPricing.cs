namespace AutoMarket.Core;

/// <summary>Convert the Item sheet's base price to the game's per-unit buyback value.</summary>
public static class VendorPricing
{
    // Item.FilterGroup 13 is the materia branch used by the game's item-price
    // calculation. Each adjustment rounds up independently, including HQ first.
    public static uint UnitPrice(uint basePrice, bool hq, byte filterGroup, int materiaCount = 0)
    {
        if (materiaCount is < 0 or > 5) throw new ArgumentOutOfRangeException(nameof(materiaCount));
        var price = hq ? ApplyTenths(basePrice, 11) : basePrice;
        if (filterGroup == 13) return ApplyTenths(price, 11);
        return materiaCount == 0 ? price : ApplyTenths(price, 10 + materiaCount);
    }

    private static uint ApplyTenths(uint price, int tenths) => checked((uint)(((ulong)price * (uint)tenths + 9) / 10));
}
