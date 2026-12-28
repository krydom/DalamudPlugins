using AutoMarket.Core;
using AutoMarket.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

internal static class NativeListingChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }

    internal static MarketOffer Listing(uint price, bool rawMannequin, bool sellingAsSet = false, bool hq = false, ulong retainer = 90)
    {
        var row = new MarketBoardListing { ItemId = 27768, UnitPrice = price, Quantity = 4,
            RetainerId = retainer, IsHqItem = hq, IsMannequin = rawMannequin, IsSellingAsSet = sellingAsSet };
        return NativeMarketListing.ToOffer(row);
    }

    public static void Run(Action<string, Action> check)
    {
        check("原生普通药水的 IsMannequin 标志不能丢弃 800 报价并误取 1499", () =>
        {
            var snapshot = new MarketSnapshot(27768, DateTimeOffset.UtcNow,
                [Listing(800, true), Listing(1499, false), Listing(1500, false)], []);
            foreach (var hq in new[] { false, true })
            {
                var quote = PricingEngine.Quote(snapshot, new(27768, hq), new HashSet<ulong> { 1 });
                Assert(quote?.Price == 800);
                Assert(PricingEngine.DecideAutomatic(new ItemRule(), 1498, quote, 1).Price == 799);
                Assert(!PricingEngine.DecideAutomatic(new ItemRule(), 799, quote, 1).SetsPrice);
                Assert(PricingEngine.DecideAutomatic(new ItemRule(), 0, quote, 1).Price == 799);
            }
        });
        check("确实成套出售的原生报价仍排除，即使另一个标志为假", () =>
        {
            var snapshot = new MarketSnapshot(27768, DateTimeOffset.UtcNow,
                [Listing(10, false, sellingAsSet: true), Listing(800, true)], []);
            Assert(PricingEngine.Quote(snapshot, new(27768, false), new HashSet<ulong>())?.Price == 800);
        });
        check("原生映射后 NQ/HQ 都取合并最低价，与 IsMannequin 字节无关", () =>
        {
            var snapshot = new MarketSnapshot(27768, DateTimeOffset.UtcNow,
                [Listing(800, true), Listing(300, true, hq: true), Listing(1499, false)], []);
            foreach (var hq in new[] { false, true })
            {
                var quote = PricingEngine.Quote(snapshot, new(27768, hq), new HashSet<ulong>());
                Assert(quote?.Price == 300);
                Assert(PricingEngine.DecideAutomatic(new ItemRule(), 0, quote, 1).Price == 299);
            }
        });
        check("修正原生标志后仍排除本人雇员的报价", () =>
        {
            var snapshot = new MarketSnapshot(27768, DateTimeOffset.UtcNow,
                [Listing(100, false, retainer: 1), Listing(800, true), Listing(1499, false)], []);
            Assert(PricingEngine.Quote(snapshot, new(27768, false), new HashSet<ulong> { 1 })?.Price == 800);
        });
    }
}
