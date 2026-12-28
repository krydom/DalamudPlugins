using AutoMarket;
using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Client.Game;

internal static class CrystalPricingChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static readonly LowProfitPolicy LowProfit = new(10, 5);

    public static void Run(Action<string, Action> check)
    {
        check("水晶类税后低于阈值仍按市场减 1 上架，不受收购价影响", () =>
        {
            foreach (var vendor in new uint[] { 0, 1, 100 })
            {
                var crystal = PricingEngine.DecideNewListing(new(), 1000, new(10, "本服在售"), vendor, true, LowProfit, isCrystal: true);
                var ordinary = PricingEngine.DecideNewListing(new(), 1000, new(10, "本服在售"), vendor, true, LowProfit);
                Assert(crystal.SetsPrice && crystal.Price == 9 && crystal.LowProfit == null);
                Assert(!ordinary.SetsPrice && ordinary.LowProfit != null);
            }
        });
        foreach (var condition in Enum.GetValues<PriceCondition>().Where(x => x != PriceCondition.None))
            check($"水晶类忽略价格保护 {condition}，普通物品继续执行", () =>
            {
                var rule = new ItemRule { Minimum = 100, Maximum = 200, Expected = 150, MaxReduction = 1 };
                foreach (var action in Enum.GetValues<RuleAction>())
                {
                    rule.Guards = [new() { Conditions = condition, Action = action }];
                    var quote = new MarketQuote(condition is PriceCondition.AboveMaximum or PriceCondition.AboveExpected ? 301u : 10u, "本服在售");
                    var crystal = PricingEngine.DecideAutomatic(rule, 1000, quote, 100, isCrystal: true);
                    var ordinary = PricingEngine.DecideAutomatic(rule, 1000, quote, 100);
                    Assert(crystal.SetsPrice && crystal.Price == quote.Price - 1 && crystal.LowProfit == null);
                    Assert(!ordinary.SetsPrice);
                }
            });
        check("水晶类没有价格保护动作时仍忽略最低最高单价", () =>
        {
            var rule = new ItemRule { Minimum = 100, Maximum = 200 };
            foreach (var quote in new uint[] { 10, 301 })
            {
                var result = PricingEngine.DecideAutomatic(rule, 1000, new(quote, "本服在售"), 1, isCrystal: true);
                Assert(result.SetsPrice && result.Price == quote - 1);
            }
        });
        check("水晶类最低在售 1 时使用 1，已是目标价时不收回或重复写价", () =>
        {
            foreach (var quote in new uint[] { 1, 2 })
            {
                var listing = PricingEngine.DecideAutomatic(new(), 0, new(quote, "本服在售"), 1, LowProfit, isCrystal: true);
                var unchanged = PricingEngine.DecideAutomatic(new(), 1, new(quote, "本服在售"), 1, LowProfit, isCrystal: true);
                Assert(listing.SetsPrice && listing.Price == 1 && listing.LowProfit == null);
                Assert(unchanged.Action == RuleAction.Skip && unchanged.LowProfit == null);
            }
        });
        check("水晶类无在售使用本服历史转换价，不被税后阈值或上限拦截", () =>
        {
            foreach (var (last, target) in new (uint, uint)[] { (1, 1), (10, 19), (123456, 129999) })
            {
                var result = PricingEngine.DecideAutomatic(new() { Minimum = 100, Maximum = 200 }, 0,
                    new(last, "本服成交", MarketQuoteKind.LastSale), 999999, LowProfit, isCrystal: true);
                Assert(result.SetsPrice && result.Price == target && result.LowProfit == null);
            }
        });
        check("水晶类窗口价格与手动改价也不转委托出售，非法价格仍不提交", () =>
        {
            var rule = new ItemRule { Minimum = 100, Maximum = 200 };
            foreach (var price in new uint[] { 1, 9, 999_999_999 })
            {
                var manual = PricingEngine.Decide(rule, 1000, 0, 100, price, LowProfit, isCrystal: true);
                var window = PricingEngine.DecideNewListing(rule, price, null, 100, false, LowProfit, isCrystal: true);
                Assert(manual.Price == price && manual.LowProfit == null && window.Price == price && window.LowProfit == null);
            }
            foreach (var invalid in new uint[] { 0, 1_000_000_000, uint.MaxValue })
            {
                Assert(!PricingEngine.Decide(rule, 1000, 0, 1, invalid, LowProfit, isCrystal: true).SetsPrice);
                Assert(!PricingEngine.DecideNewListing(rule, invalid, null, 1, false, LowProfit, isCrystal: true).SetsPrice);
            }
        });
        check("水晶类停用、无行情与无效报价仍跳过，不使用窗口旧价", () =>
        {
            foreach (var quote in new MarketQuote?[] { null, new(0, "无效"), new(uint.MaxValue, "无效"), new(1_000_000_000, "无效", MarketQuoteKind.LastSale) })
            {
                var result = PricingEngine.DecideNewListing(new(), 500, quote, 1, true, LowProfit, isCrystal: true);
                Assert(result.Action == RuleAction.Skip && result.LowProfit == null);
            }
            var disabled = PricingEngine.DecideAutomatic(new() { Enabled = false }, 0, new(10, "本服在售"), 1, LowProfit, isCrystal: true);
            Assert(disabled.Action == RuleAction.Skip && disabled.LowProfit == null);
        });
        foreach (var container in new[] { InventoryType.Crystals, InventoryType.RetainerCrystals })
        foreach (var cached in new[] { false, true })
        foreach (var quote in new uint[] { 1, 10 })
            check($"水晶类 {container} {(cached ? "缓存" : "新查价")}最低 {quote}：完成市场上架一组 3000，其余保留", () =>
            {
                var item = new BagItem((uint)container, 0, new(2, false), "火之碎晶", 9999, 1, true, true, 9999);
                using var f = new StackSaleChecks.Fixture(item) { QuotePrice = quote };
                f.Rule.Minimum = 100; f.Rule.Maximum = 200;
                f.Rule.Guards = [new() { Conditions = PriceCondition.BelowMinimum, Action = RuleAction.Vendor }];
                if (cached) CacheSaleChecks.Cache(f.Market, item.Key.Id, quote);
                var requests = f.Market.Native.NativeRequests;
                f.Market.Ipc.Search.Calls.Clear(); f.Market.Ipc.Open.Calls.Clear();
                f.Start(); f.Run();
                Assert(f.Failure == null && f.Completed == 1 && f.Submitted.Count == 1);
                Assert(f.Sold.SequenceEqual([3000]) && f.Bags.Single().Quantity == 6999);
                Assert(f.Listings.Single().Quantity == 3000 && f.Listings.Single().Price == Math.Max(1u, quote - 1));
                Assert(f.Market.Native.NativeRequests == requests + (cached ? 0 : 1));
                if (cached) Assert(f.Market.Ipc.Search.Calls.Count == 0 && f.Market.Ipc.Open.Calls.Count == 0);
            });
        check("水晶类换服重新查价，不能使用其他服低价缓存上架", () =>
        {
            var item = new BagItem((uint)InventoryType.Crystals, 0, new(14, false), "火之晶簇", 1000, 1, true, true, 9999);
            using var f = new StackSaleChecks.Fixture(item) { QuotePrice = 50 };
            CacheSaleChecks.Cache(f.Market, item.Key.Id, 1); f.Market.World = 200;
            var requests = f.Market.Native.NativeRequests;
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Submitted.Count == 1 && f.Listings.Single().Price == 49 && f.Sold.SequenceEqual([1000]));
            Assert(f.Market.Native.NativeRequests == requests + 1 && f.Market.Data.Get(item.Key.Id)?.WorldId == 200);
        });
        check("水晶缓存豁免只改变当前物品的决定，不修改通用规则或缓存", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 8, 10);
            var snapshot = f.Data.Get(8); var key = new ItemKey(8, false);
            Assert(f.Data.CachedDisposition(key, 1, isCrystal: true) == null);
            Assert(f.Data.CachedDisposition(key, 1)?.Action == RuleAction.Vendor);
            Assert(ReferenceEquals(snapshot, f.Data.Get(8)) && f.Config.GetLowProfitPolicy() == LowProfit);
        });
    }
}
