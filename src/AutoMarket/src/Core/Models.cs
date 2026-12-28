namespace AutoMarket.Core;

public readonly record struct ItemKey(uint Id, bool Hq)
{
    public override string ToString() => $"{Id}_{(Hq ? "HQ" : "NQ")}";
}

public enum ReductionMode { Fixed, Percentage }
public enum RuleAction { Skip, Minimum, Expected, Maximum, ReturnToRetainer, ReturnToPlayer, Vendor }
[Flags]
public enum PriceCondition { None = 0, BelowMinimum = 1, BelowExpected = 2, BelowVendor = 4, ExcessiveReduction = 8, AboveExpected = 16, AboveMaximum = 32 }
public enum ListingSort { Slot, ItemId, Category, EquipmentSet }
public sealed class PriceGuard
{
    public PriceCondition Conditions { get; set; }
    public RuleAction Action { get; set; }
}

public sealed class ItemRule
{
    public uint ItemId { get; set; }
    public bool Hq { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public ReductionMode Mode { get; set; }
    public int Reduction { get; set; } = 1;
    public decimal Percentage { get; set; } = 1;
    public uint Minimum { get; set; } = 1;
    public uint Maximum { get; set; } = 999_999_999;
    public uint Expected { get; set; } = 100;
    public uint MaxReduction { get; set; }
    public int StackSize { get; set; }
    public bool AutoList { get; set; }
    public int KeepQuantity { get; set; }
    public int MaxListings { get; set; } = 20;
    public List<PriceGuard> Guards { get; set; } = [];
    public ItemKey Key => new(ItemId, Hq);

    public void Normalize()
    {
        if (!Enum.IsDefined(Mode)) Mode = ReductionMode.Fixed;
        Minimum = Math.Clamp(Minimum, 1u, 999_999_999u);
        Maximum = Math.Clamp(Maximum, Minimum, 999_999_999u);
        Expected = Math.Clamp(Expected, Minimum, Maximum);
        Reduction = Math.Clamp(Reduction, 0, 999_999_999);
        Percentage = Math.Clamp(Percentage, 0, 100);
        MaxReduction = Math.Min(MaxReduction, 999_999_999u);
        StackSize = Math.Clamp(StackSize, 0, 9999);
        KeepQuantity = Math.Max(KeepQuantity, 0);
        MaxListings = Math.Clamp(MaxListings, 0, 20);
        Guards ??= [];
        Guards.RemoveAll(x => x == null || x.Conditions == PriceCondition.None || !Enum.IsDefined(x.Action));
        if (ItemId == 0) AutoList = false;
    }
}

public sealed record MarketOffer(uint ItemId, bool Hq, uint Price, uint Quantity, ulong RetainerId, bool SellingAsSet);
public sealed record SaleHistory(uint ItemId, bool Hq, uint Price, bool Mannequin, DateTime PurchaseTime = default);
public sealed record MarketSnapshot(uint ItemId, DateTimeOffset Received, IReadOnlyList<MarketOffer> Offers, IReadOnlyList<SaleHistory> History,
    uint WorldId = 0);
public enum MarketQuoteKind { Listing, LastSale }
public sealed record MarketQuote(uint Price, string Source, MarketQuoteKind Kind = MarketQuoteKind.Listing,
    IReadOnlyList<uint>? HistoryPrices = null);
public sealed record PriceDecision(RuleAction Action, uint Price, string Reason)
{
    public LowProfitResult? LowProfit { get; init; }
    public uint? ReferencePrice { get; init; }
    public bool SetsPrice => Price != 0;
    public static PriceDecision Skip(string reason) => new(RuleAction.Skip, 0, reason);
}
public sealed record RetainerInfo(uint Index, ulong Id, string Name, int MarketCount, uint Gil);
public sealed record MarketItem(ulong RetainerId, ushort Slot, ItemKey Key, string Name, int Quantity, uint Price, uint VendorPrice, uint Category,
    bool IsCrystal = false, uint StackCapacity = 9999);
public sealed record BagItem(uint Container, ushort Slot, ItemKey Key, string Name, int Quantity, uint VendorPrice, bool Marketable,
    bool IsCrystal = false, uint StackCapacity = 9999);
