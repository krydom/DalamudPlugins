using AutoMarket;
using AutoMarket.Core;

internal static class HistorySelectionChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static readonly DateTime Now = new(2026, 10, 9, 3, 0, 0, DateTimeKind.Utc);
    private static readonly LowProfitPolicy Policy = new(10, 5);
    private static MarketSnapshot Snapshot(params uint[] prices) => new(10, Now, [],
        prices.Select((price, index) => new SaleHistory(10, index % 2 != 0, price, false, Now.AddMinutes(-index))).ToArray(), 100);
    private static MarketQuote Quote(params uint[] prices) => PricingEngine.Quote(Snapshot(prices), new(10, false), new HashSet<ulong> { 1 })!;

    public static void Run(Action<string, Action> check)
    {
        check("无在售时跳过低利润最近成交，使用第一条符合条件的历史价，新出售和改价一致", () =>
        {
            var quote = Quote(100, 200, 10000, 150);
            var sale = PricingEngine.DecideNewListing(new(), 20, quote, 180, true, Policy);
            var reprice = PricingEngine.DecideAutomatic(new(), 1000, quote, 180, Policy);
            Assert(sale.Price == 299 && reprice.Price == 299 && sale.ReferencePrice == 200 && reprice.ReferencePrice == 200);
            Assert(sale.LowProfit == null && reprice.LowProfit == null);
        });
        check("按成交时间选最近符合条件，不按回包顺序、品质或最高最低价选择", () =>
        {
            var snapshot = new MarketSnapshot(10, Now, [], [new(10, true, 200, false, Now.AddHours(-2)),
                new(10, false, 10000, false, Now.AddDays(-1)), new(10, false, 100, false, Now),
                new(11, false, 9999, false, Now.AddMinutes(1)), new(10, true, 300, false, Now.AddHours(-1))], 100);
            foreach (var hq in new[] { false, true })
            {
                var quote = PricingEngine.Quote(snapshot, new(10, hq), new HashSet<ulong> { 1 });
                var result = PricingEngine.DecideAutomatic(new(), 1000, quote, 180, Policy);
                Assert(result.Price == 399 && result.ReferencePrice == 300);
            }
        });
        check("先末尾改 9 再比较税后价：原始成交 100 不足，转为 199 后可选最新记录", () =>
        {
            var result = PricingEngine.DecideAutomatic(new(), 1000, Quote(100, 200), 100, Policy);
            Assert(result.Price == 199 && result.ReferencePrice == 100);
        });
        check("先转换再检查价格上限：最新 1000 转 1999 越界，选前一笔 999", () =>
        {
            var result = PricingEngine.DecideAutomatic(new() { Minimum = 500, Maximum = 1800 }, 5000, Quote(1000, 999, 600), 1, Policy);
            Assert(result.Price == 999 && result.ReferencePrice == 999);
        });
        check("先转换再检查价格下限：最新 100 转 199 达标，不跳到更早的 200", () =>
        {
            var result = PricingEngine.DecideAutomatic(new() { Minimum = 150 }, 1000, Quote(100, 200), 1, Policy);
            Assert(result.Price == 199 && result.ReferencePrice == 100);
        });
        check("无在售历史选择仍只改最多末 4 位且保留首位", () =>
        {
            var result = PricingEngine.DecideAutomatic(new(), 200000, Quote(1, 123456, 200000), 10, Policy);
            Assert(result.Price == 129999 && result.ReferencePrice == 123456);
        });
        check("历史选择使用当前上架价检查最大降幅，不能把旧价当作 0", () =>
        {
            var rule = new ItemRule { MaxReduction = 100, Guards = [new() { Conditions = PriceCondition.ExcessiveReduction, Action = RuleAction.ReturnToPlayer }] };
            var reprice = PricingEngine.DecideAutomatic(rule, 1000, Quote(100, 900, 2000), 1, Policy);
            var listing = PricingEngine.DecideNewListing(rule, 20, Quote(100, 900, 2000), 1, true, Policy);
            Assert(reprice.Price == 999 && reprice.ReferencePrice == 900);
            Assert(listing.Price == 199 && listing.ReferencePrice == 100);
        });
        check("历史价格保护不能用替代价冒充符合条件的历史记录", () =>
        {
            var rule = new ItemRule { Expected = 500, Guards = [new() { Conditions = PriceCondition.BelowExpected, Action = RuleAction.Expected }] };
            var result = PricingEngine.DecideAutomatic(rule, 1000, Quote(100, 600, 1000), 1, Policy);
            Assert(result.Price == 699 && result.ReferencePrice == 600);
        });
        check("第一条符合条件的转换价已等于当前价时保持原价，不继续选择更早记录", () =>
        {
            var result = PricingEngine.DecideAutomatic(new(), 299, Quote(100, 200, 900), 180, Policy);
            Assert(result.Action == RuleAction.Skip && result.Price == 0 && result.ReferencePrice == 200 && result.LowProfit == null);
        });
        check("全部历史都不合格时按最新低利润记录委托出售，不能按最后检查的记录决定", () =>
        {
            var result = PricingEngine.DecideAutomatic(new() { Maximum = 500 }, 1000, Quote(100, 1000), 180, Policy);
            Assert(result.Action == RuleAction.Vendor && result.ReferencePrice == 100 && result.LowProfit?.UnitPrice == 199);
            Assert(result.Reason.Contains("无符合条件记录"));
        });
        check("全部历史不合格且最新受上限保护时继续跳过，不因较早低价而卖给系统", () =>
        {
            var result = PricingEngine.DecideAutomatic(new() { Maximum = 500 }, 1000, Quote(1000, 100), 180, Policy);
            Assert(result.Action == RuleAction.Skip && result.ReferencePrice == 1000 && result.LowProfit == null);
        });
        check("无合格历史时不可出售物品仍按最新记录收回保留", () =>
        {
            var result = PricingEngine.DecideAutomatic(new(), 1000, Quote(1, 2, 3), 0, Policy);
            Assert(result.Action == RuleAction.ReturnToPlayer && result.ReferencePrice == 1 && result.LowProfit?.UnitPrice == 1);
        });
        check("水晶类免除价格条件，继续使用最新有效成交记录", () =>
        {
            var result = PricingEngine.DecideAutomatic(new() { Minimum = 100, Maximum = 200 }, 1000, Quote(1, 100, 900), 180, Policy, isCrystal: true);
            Assert(result.Price == 1 && result.ReferencePrice == 1 && result.LowProfit == null);
        });
        check("有有效在售报价时仍按最低价处理，不用高价历史绕过低利润出售条件", () =>
        {
            var snapshot = Snapshot(10000) with { Offers = [new(10, false, 100, 1, 90, false)] };
            var quote = PricingEngine.Quote(snapshot, new(10, false), new HashSet<ulong> { 1 });
            var result = PricingEngine.DecideAutomatic(new(), 1000, quote, 180, Policy);
            Assert(quote?.Kind == MarketQuoteKind.Listing && quote.HistoryPrices == null);
            Assert(result.Action == RuleAction.Vendor && result.LowProfit?.UnitPrice == 99 && result.ReferencePrice == null);
        });
        check("零价、其他物品和越界历史不参与符合条件记录选择", () =>
        {
            var snapshot = new MarketSnapshot(10, Now, [], [new(11, false, 12345, false, Now),
                new(10, false, 0, false, Now), new(10, true, uint.MaxValue, false, Now),
                new(10, false, 100, false, Now.AddMinutes(-1)), new(10, false, 200, false, Now.AddMinutes(-2))], 100);
            var quote = PricingEngine.Quote(snapshot, new(10, false), new HashSet<ulong> { 1 });
            Assert(quote!.HistoryPrices!.SequenceEqual([100u, 200u]));
            Assert(PricingEngine.DecideAutomatic(new(), 1000, quote, 180, Policy).Price == 299);
        });
        check("缓存保留完整历史，每次按当前阈值、税率和单品保护重新筛选且不重查", () =>
        {
            using var f = new MarketFixture(); HistoryPricingChecks.Cache(f, 10, 100, 200, 1000);
            var key = new ItemKey(10, false); var requests = f.Native.NativeRequests;
            f.Ipc.Open.Calls.Clear(); f.Ipc.Search.Calls.Clear();
            uint Target() => PricingEngine.DecideAutomatic(f.Config.Rule(key), 0, f.Data.Quote(key), 180, f.Config.GetLowProfitPolicy()).Price;
            Assert(Target() == 299 && f.Data.CachedDisposition(key, 180) == null);
            f.Config.SellingTaxPercent = 0; Assert(Target() == 199);
            f.Config.SellingTaxPercent = 5; f.Config.VendorProfitThreshold = 110; Assert(Target() == 1999);
            f.Config.Rule(key).Maximum = 500;
            Assert(f.Data.CachedDisposition(key, 180)?.LowProfit?.UnitPrice == 199);
            f.Config.AutoVendorLowProfit = false; Assert(Target() == 199 && f.Data.CachedDisposition(key, 180) == null);
            f.Config.Rule(key).Enabled = false; Assert(f.Data.CachedDisposition(key, 180)?.Action == RuleAction.Skip);
            Assert(f.Native.NativeRequests == requests && f.Ipc.Open.Calls.Count == 0 && f.Ipc.Search.Calls.Count == 0);
        });
        check("历史筛选仍按当前服务器，跨服缓存不能提供较早合格记录", () =>
        {
            using var f = new MarketFixture(); HistoryPricingChecks.Cache(f, 10, 100, 200);
            f.World = 200; HistoryPricingChecks.Cache(f, 10, 100, 400);
            foreach (var world in new uint[] { 100, 200, 100 })
            {
                f.World = world;
                var result = PricingEngine.DecideAutomatic(new(), 0, f.Data.Quote(new(10, false)), 180, Policy);
                Assert(result.Price == (world == 100 ? 299u : 499u));
            }
        });
        foreach (var cached in new[] { false, true })
            check($"新上架选择较早合格历史后完成数量拆分、确认和交易回执（{(cached ? "缓存" : "新查价")}）", () =>
            {
                var item = new BagItem(0, 0, new(10, false), "历史筛选物品", 110, 180, true);
                using var f = new StackSaleChecks.Fixture(item) { HistoryPrices = [100, 200, 10000] };
                if (cached) HistoryPricingChecks.Cache(f.Market, 10, 100, 200, 10000);
                var requests = f.Market.Native.NativeRequests;
                f.Market.Ipc.Search.Calls.Clear(); f.Market.Ipc.Open.Calls.Clear();
                f.Start(); f.Run();
                Assert(f.Failure == null && f.Submitted.Count == 3 && f.Sold.SequenceEqual([99, 10, 1]) && f.Bags.Count == 0);
                Assert(f.Listings.All(x => x.Price == 299) && f.Market.Native.NativeRequests == requests + (cached ? 0 : 1));
                if (cached) Assert(f.Market.Ipc.Search.Calls.Count == 0 && f.Market.Ipc.Open.Calls.Count == 0);
            });
        check("全部缓存历史低利润时仍按最新价格走原堆叠直接委托出售", () =>
        {
            var item = new BagItem(0, 0, new(10, false), "历史筛选物品", 110, 180, true);
            using var f = new StackSaleChecks.Fixture(item);
            HistoryPricingChecks.Cache(f.Market, 10, 100, 99, 10);
            var requests = f.Market.Native.NativeRequests;
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([110]) && f.Submitted.Count == 0 && f.OpenedSources.Count == 0);
            Assert(f.Bags.Count == 0 && f.Listings.Count == 0 && f.Market.Native.NativeRequests == requests);
        });
    }
}
