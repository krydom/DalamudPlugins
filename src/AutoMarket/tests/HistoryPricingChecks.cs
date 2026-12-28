using AutoMarket;
using AutoMarket.Core;
using Dalamud.Game.Network.Structures;

internal static class HistoryPricingChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static readonly DateTime Now = new(2026, 10, 4, 1, 0, 0, DateTimeKind.Utc);
    private static MarketSnapshot Snapshot(params SaleHistory[] history) => new(10, Now, [], history, 100);
    private static MarketQuote? Quote(MarketSnapshot snapshot, bool hq = false) => PricingEngine.Quote(snapshot, new(10, hq), new HashSet<ulong> { 1 });

    internal static void Reply(MarketFixture f, uint id, params uint[] prices)
    {
        f.RespondEmpty(id, history: false);
        f.Packets.HistoryRows(id, prices.Select((price, index) => new HistoryListing(false, price, false, Now.AddMinutes(-index))).ToArray());
    }

    internal static void Cache(MarketFixture f, uint id, params uint[] prices)
    {
        f.Time += f.Config.SearchIntervalMs;
        Assert(f.Data.Request(id)); Reply(f, id, prices);
        f.Time += 600; Assert(f.Data.Finish(id));
    }

    public static void Run(Action<string, Action> check)
    {
        foreach (var (price, target) in new (uint, uint)[]
        {
            (1, 1), (9, 9), (10, 19), (19, 19), (99, 99), (100, 199), (999, 999),
            (1000, 1999), (9999, 9999), (10000, 19999), (12345, 19999), (19999, 19999), (90900, 99999),
            (100000, 109999), (123456, 129999), (129999, 129999), (1234567, 1239999),
            (12345678, 12349999), (100000000, 100009999), (987654321, 987659999), (999999999, 999999999)
        })
            check($"成交回退 {price} → {target}：新上架与已有商品同价且不再减 1", () =>
            {
                var quote = Quote(Snapshot(new SaleHistory(10, false, price, false, Now)));
                Assert(quote?.Kind == MarketQuoteKind.LastSale && quote.Price == price);
                Assert(PricingEngine.DecideAutomatic(new(), 0, quote, 0).Price == target);
                Assert(PricingEngine.DecideNewListing(new(), 20, quote, 0, true, null).Price == target);
            });
        check("最近成交按成交时间选择，NQ/HQ 共用且不按最低、最高或回包顺序选择", () =>
        {
            var s = Snapshot(new SaleHistory(10, false, 80000, false, Now.AddDays(-3)), new(10, false, 3000, false, Now.AddDays(-1)),
                new(10, true, 12345, false, Now), new(10, false, 4000, false, Now.AddHours(-2)));
            foreach (var hq in new[] { false, true })
                Assert(PricingEngine.DecideAutomatic(new(), 30000, Quote(s, hq), 1).Price == 19999);
        });
        check("本服有有效在售报价时优先最低价减 1，历史高价不影响", () =>
        {
            var s = Snapshot(new SaleHistory(10, false, 12345, false, Now)) with
                { Offers = [new(10, false, 900, 1, 90, false), new(10, true, 800, 1, 91, false)] };
            Assert(Quote(s)?.Kind == MarketQuoteKind.Listing);
            Assert(PricingEngine.DecideAutomatic(new(), 500, Quote(s), 1).Price == 799);
        });
        check("只剩本人雇员和成套出售报价时改用最近成交", () =>
        {
            var s = Snapshot(new SaleHistory(10, true, 12345, false, Now)) with
                { Offers = [new(10, false, 500, 1, 1, false), new(10, true, 600, 1, 90, true)] };
            Assert(PricingEngine.DecideAutomatic(new(), 500, Quote(s), 1).Price == 19999);
        });
        check("别的物品、零单价和越界历史不能生成回退价格", () =>
        {
            var s = Snapshot(new SaleHistory(11, false, 12345, false, Now), new(10, false, 0, false, Now),
                new(10, true, uint.MaxValue, false, Now));
            Assert(Quote(s) == null && !PricingEngine.DecideAutomatic(new(), 1000, Quote(s), 100).SetsPrice);
            Assert(!PricingEngine.DecideAutomatic(new(), 1000, new(uint.MaxValue, "无效成交", MarketQuoteKind.LastSale), 100).SetsPrice);
        });
        check("成交回退沿用价格保护和停用规则，不把 19999 改成规则的其他价格", () =>
        {
            var quote = Quote(Snapshot(new SaleHistory(10, false, 12345, false, Now)));
            Assert(!PricingEngine.DecideAutomatic(new() { Maximum = 18000 }, 30000, quote, 1).SetsPrice);
            Assert(!PricingEngine.DecideAutomatic(new() { Minimum = 20000 }, 30000, quote, 1).SetsPrice);
            Assert(!PricingEngine.DecideAutomatic(new() { Enabled = false }, 30000, quote, 1).SetsPrice);
            Assert(!PricingEngine.DecideAutomatic(new(), 19999, quote, 1).SetsPrice);
        });
        check("税后阈值使用转换后的成交目标单价，而非原成交价", () =>
        {
            var quote = Quote(Snapshot(new SaleHistory(10, false, 100, false, Now)));
            var policy = new LowProfitPolicy(10, 5);
            Assert(PricingEngine.DecideAutomatic(new(), 1000, quote, 100, policy).Price == 199);
            var d = PricingEngine.DecideNewListing(new(), 20, quote, 180, true, policy);
            Assert(d.Action == RuleAction.Vendor && d.LowProfit?.UnitPrice == 199 && d.LowProfit.AfterTaxUnitPrice == 189.05m);
        });
        check("一位数成交回退也执行不可出售保留策略，不减成零价", () =>
        {
            var quote = Quote(Snapshot(new SaleHistory(10, false, 1, false, Now)));
            var d = PricingEngine.DecideAutomatic(new(), 1000, quote, 0, new(10, 5));
            Assert(d.Action == RuleAction.ReturnToPlayer && d.LowProfit?.UnitPrice == 1);
        });
        check("原生空在售后迟到的历史按真实成交时间定价，收到前不提前完成", () =>
        {
            using var f = new MarketFixture(); f.Data.Request(10); f.RespondEmpty(10, history: false);
            f.Time = 600; Assert(!f.Data.Finish(10)); Assert(f.Data.Get(10) == null);
            f.Packets.HistoryRows(10, new(false, 1, false, Now.AddHours(-1)), new(true, 12345, false, Now),
                new(false, 50000, false, Now.AddDays(-1)));
            f.Time = 800; Assert(f.Data.Finish(10));
            var s = f.Data.Get(10)!;
            Assert(s.WorldId == f.World && s.History[1].PurchaseTime == Now);
            Assert(PricingEngine.DecideAutomatic(new(), 1000, Quote(s), 1).Price == 19999);
            Assert(f.Native.NativeRequests == 1);
        });
        check("先收到历史仍必须等到服务器确认无人出售", () =>
        {
            using var f = new MarketFixture(); f.Data.Request(10);
            f.Packets.HistoryRows(10, [new(false, 12345, false, Now)]);
            f.Time = 600; Assert(!f.Data.Finish(10)); Assert(f.Data.Get(10) == null);
            f.RespondEmpty(10, history: false); Assert(f.Data.Finish(10));
            Assert(PricingEngine.DecideAutomatic(new(), 1000, Quote(f.Data.Get(10)!), 1).Price == 19999);
        });
        check("只有本人报价时等待历史，不能完成后丢掉迟到的历史", () =>
        {
            using var f = new MarketFixture(); f.Data.Request(10);
            f.Native.State = new(10, 1, true, [new(10, false, 800, 1, 1, false)]); f.Packets.Offers(10);
            f.Time = 600; Assert(!f.Data.Finish(10));
            f.Packets.HistoryRows(10, [new(false, 12345, false, Now)]);
            Assert(f.Data.Finish(10) && Quote(f.Data.Get(10)!)?.Price == 12345);
        });
        check("历史缺失时保持 2 秒请求下限并在限次重试后抛出可跳过错误", () =>
        {
            using var f = new MarketFixture();
            f.Native.RequestResult = () => { f.RespondEmpty(10, history: false); return true; };
            f.Data.Request(10); f.Time = 4999; Assert(!f.Data.Finish(10)); Assert(f.Native.NativeRequests == 1);
            f.Time = 5000; Assert(!f.Data.Finish(10)); Assert(f.Native.NativeRequests == 2);
            f.Time = 10000; Assert(!f.Data.Finish(10)); Assert(f.Native.NativeRequests == 3);
            f.Time = 15000;
            try { f.Data.Finish(10); }
            catch (MarketQueryException e) { Assert(e.Message.Contains("本服成交历史") && f.Data.Get(10) == null); return; }
            throw new Exception("Missing history must not become a completed cache entry");
        });
        check("重复出售可按有效历史缓存直接判断税后直售，使用新阈值且不打开 DR", () =>
        {
            using var f = new MarketFixture(); Cache(f, 10, 100);
            f.Ipc.Open.Calls.Clear(); f.Ipc.Search.Calls.Clear(); var requests = f.Native.NativeRequests;
            Assert(f.Data.CachedDisposition(new(10, false), 100, f.OwnRetainers) == null);
            var d = f.Data.CachedDisposition(new(10, false), 180, f.OwnRetainers);
            Assert(d?.Action == RuleAction.Vendor && d.LowProfit?.UnitPrice == 199);
            f.Config.VendorProfitThreshold = 0;
            Assert(f.Data.CachedDisposition(new(10, false), 180, f.OwnRetainers) == null);
            Assert(f.Native.NativeRequests == requests && f.Ipc.Open.Calls.Count == 0 && f.Ipc.Search.Calls.Count == 0);
        });
    }
}
