using AutoMarket;
using AutoMarket.Core;

internal static class CacheReuseChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static BagItem Item(int quantity, ushort slot = 0, uint vendor = 100) =>
        new(0, slot, new(10, false), "缓存测试物品", quantity, vendor, true, StackCapacity: 999);

    public static void Run(Action<string, Action> check)
    {
        foreach (var history in new[] { false, true })
            check($"缓存{(history ? "成交价" : "在售价")}不依赖 DR 当前选中物品，读取不打开、不切换、不等待冷却", () =>
            {
                using var f = new MarketFixture();
                if (history) HistoryPricingChecks.Cache(f, 10, 123456); else CacheSaleChecks.Cache(f, 10, 800);
                CacheSaleChecks.Cache(f, 11, 900);
                var requests = f.Native.NativeRequests; var prepared = f.Native.Prepared.Count; var time = f.Time;
                f.Ipc.Open.Calls.Clear(); f.Ipc.Search.Calls.Clear();
                var steps = f.Data.QuerySteps(10, "物品", 5000).ToArray();
                Assert(steps.All(s => s.Tick()));
                var target = PricingEngine.DecideAutomatic(new(), 0, f.Data.Quote(new(10, true)), 1).Price;
                Assert(target == (history ? 129999u : 799u));
                Assert(f.Ipc.Open.Calls.Count == 0 && f.Ipc.Search.Calls.Count == 0 && f.Native.NativeRequests == requests);
                Assert(f.Native.Prepared.Count == prepared && f.Time == time && f.Native.ItemId == 11 && f.Data.Pending == 0);
            });
        check("缓存刚过期重新查价，DR 每次新请求只打开一次", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 10, 800); CacheSaleChecks.Cache(f, 11, 900);
            f.UtcNow = f.UtcNow.AddMinutes(10); f.Time += 2000;
            f.Ipc.Open.Calls.Clear(); f.Ipc.Search.Calls.Clear();
            var steps = f.Data.QuerySteps(10, "物品", 5000).ToArray();
            Assert(steps[0].Tick() && !steps[1].Tick());
            Assert(f.Ipc.Search.Calls.SequenceEqual([10u]) && f.Ipc.Open.Calls.Count == 1);
            f.Respond(10, 600); f.Time += 600; Assert(steps[1].Tick());
            Assert(f.Data.Quote(new(10, false))?.Price == 600);
        });
        check("查询步骤之间缓存过期，会等待并刷新，不能直接拿过期价格写入", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 10, 800);
            f.Ipc.Open.Calls.Clear(); f.Ipc.Search.Calls.Clear();
            var steps = f.Data.QuerySteps(10, "物品", 5000).ToArray(); Assert(steps[0].Tick());
            f.UtcNow = f.UtcNow.AddMinutes(10); Assert(!steps[1].Tick());
            f.Time += 2000; Assert(!steps[1].Tick());
            f.Respond(10, 700); f.Time += 600; Assert(steps[1].Tick());
            Assert(f.Data.Quote(new(10, false))?.Price == 700 && f.Ipc.Open.Calls.Count == 1);
        });
        check("主动查看行情仍定位 DR，缓存不会导致预览停在上一物品", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 10, 800); CacheSaleChecks.Cache(f, 11, 900);
            f.Time += 2000; f.Ipc.Open.Calls.Clear(); f.Ipc.Search.Calls.Clear();
            var steps = f.Data.QuerySteps(10, "预览", 5000, preview: true).ToArray();
            Assert(steps[0].Tick() && f.Ipc.Search.Calls.SequenceEqual([10u]) && f.Ipc.Open.Calls.Count == 1);
            f.Respond(10, 750); f.Time += 600; Assert(steps[1].Tick());
            f.Ipc.Open.Calls.Clear(); f.Ipc.Search.Calls.Clear();
            Assert(f.Data.QuerySteps(10, "预览", 5000, preview: true).All(s => s.Tick()));
            Assert(f.Ipc.Open.Calls.Count == 1 && f.Ipc.Search.Calls.Count == 0);
        });
        check("禁用缓存后每次查询都取新行情，不受上次缓存命中影响", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 10, 800); f.Config.CacheMinutes = 0; f.Time += 2000;
            var steps = f.Data.QuerySteps(10, "物品", 5000).ToArray();
            Assert(steps[0].Tick() && f.Native.NativeRequests == 2); Assert(!steps[1].Tick());
            f.Respond(10, 600); f.Time += 600; Assert(steps[1].Tick());
            Assert(f.Data.Quote(new(10, false))?.Price == 600);
        });
        check("查价缓存存在时关闭 DR 模块也能正常连续上架，窗口确认不可省", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(110, vendor: 1));
            CacheSaleChecks.Cache(f.Market, 10, 800); CacheSaleChecks.Cache(f.Market, 11, 900);
            f.Market.Ipc.Search.HasFunction = false; f.Market.Ipc.Open.HasFunction = false;
            f.Market.Ipc.Open.Calls.Clear(); f.Market.Ipc.Search.Calls.Clear();
            var requests = f.Market.Native.NativeRequests;
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([99, 10, 1]) && f.Listings.All(x => x.Price == 799));
            Assert(f.Market.Native.NativeRequests == requests && f.Market.Ipc.Open.Calls.Count == 0 && f.Market.Ipc.Search.Calls.Count == 0);
            Assert(f.Generations.Distinct().Count() == 3 && f.Submitted.Count == 3);
        });
        check("缓存直售两堆 50、60：零合并、零上架窗口，直接出售原有两堆", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(50), Item(60, 1));
            CacheSaleChecks.Cache(f.Market, 10, 116); f.Market.Ipc.Open.Calls.Clear(); f.Market.Ipc.Search.Calls.Clear();
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([50, 60]) && f.Bags.Count == 0 && f.Merges == 0);
            Assert(f.OpenedSources.Count == 0 && f.Submitted.Count == 0 && f.Market.Ipc.Open.Calls.Count == 0 && f.Market.Ipc.Search.Calls.Count == 0);
        });
        check("缓存直售按全库存扣保留量，不套用市场的 99 数量限制", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(50), Item(60, 1)); f.Rule.KeepQuantity = 20;
            CacheSaleChecks.Cache(f.Market, 10, 116); f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([50, 40]) && f.Bags.Single().Quantity == 20 && f.Merges == 0);
        });
        check("雇员货架已满时缓存委托出售仍可进行，不需要空的市场位置", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(110));
            f.Listings.AddRange(Enumerable.Range(0, 20).Select(x => new MarketItem(1, (ushort)x, new(11, false), "其他物品", 1, 500, 1, 0)));
            CacheSaleChecks.Cache(f.Market, 10, 116); f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([110]) && f.Listings.Count == 20 && f.Bags.Count == 0);
        });
        check("缓存确认无行情时整组直接保留，不做合并、上架或重复查询", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(50), Item(60, 1));
            f.Market.Data.Request(10); f.Market.RespondEmpty(10); f.Market.Time += 600; Assert(f.Market.Data.Finish(10));
            var requests = f.Market.Native.NativeRequests;
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.Count == 0 && f.Merges == 0 && f.OpenedSources.Count == 0);
            Assert(f.Bags.Sum(x => x.Quantity) == 110 && f.Market.Native.NativeRequests == requests);
        });
        check("缓存不可出售的低利润物品按全量保留，不先合堆", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(50, vendor: 0), Item(60, 1, vendor: 0));
            CacheSaleChecks.Cache(f.Market, 10, 11); f.Start(); f.Run();
            Assert(f.Failure == null && f.Merges == 0 && f.OpenedSources.Count == 0 && f.Sold.Count == 0 && f.Bags.Count == 2);
        });
        check("首堆商店回执未到，不提交第二堆；收到后才继续", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(50), Item(60, 1)); f.ReceiptDelay = 1000;
            CacheSaleChecks.Cache(f.Market, 10, 116); f.Start();
            for (var i = 0; i < 30; i++) f.Tick();
            Assert(f.Sold.Count == 0 && f.Bags.Sum(x => x.Quantity) == 110);
            f.Run(); Assert(f.Failure == null && f.Sold.SequenceEqual([50, 60]));
        });
        check("直接委托出售期间取消，停止后不处理第二堆", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(50), Item(60, 1));
            CacheSaleChecks.Cache(f.Market, 10, 116); f.AfterAcknowledged = f.Queue.Cancel;
            f.Start(); f.Run(); Assert(f.Sold.SequenceEqual([50]) && f.Bags.Single().Quantity == 60 && f.Completed == 0);
        });
        check("准备缓存直售时缓存到期，不沿用此前的出售决定", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(110)); CacheSaleChecks.Cache(f.Market, 10, 116);
            f.Start(); f.Tick(); // Close the original sale dialog, then expire before the disposition action.
            f.Market.UtcNow = f.Market.UtcNow.AddMinutes(10); f.Run();
            Assert(f.Failure != null && f.Sold.Count == 0 && f.Bags.Single().Quantity == 110);
        });
        check("商店出售回执导致计划外库存变化时停止剩余部分", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(50), Item(60, 1));
            CacheSaleChecks.Cache(f.Market, 10, 116); f.AfterAcknowledged = () => f.Bags.Add(Item(1, 8));
            f.Start(); f.Run(); Assert(f.Failure != null && f.Sold.SequenceEqual([50]));
        });
        check("价格保护命中的最终价格已经相同，不重复写价", () =>
        {
            var rule = new ItemRule { Expected = 799 };
            rule.Guards.Add(new() { Conditions = PriceCondition.AboveExpected, Action = RuleAction.Expected });
            Assert(!PricingEngine.Decide(rule, 799, 1000, 1).SetsPrice);
        });
    }
}
