using AutoMarket;
using AutoMarket.Core;

internal static class WorldCacheChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static void MustStop(Action action)
    {
        try { action(); }
        catch (InvalidOperationException e) { Assert(e.Message.Contains("服务器")); return; }
        throw new Exception("World change must invalidate the pending operation");
    }
    private static uint Target(MarketFixture f, uint id = 10) => PricingEngine.DecideAutomatic(new(), 0,
        PricingEngine.Quote(f.Data.Get(id)!, new(id, false), f.OwnRetainers), 1).Price;

    public static void Run(Action<string, Action> check)
    {
        check("同物品在不同服务器的在售缓存分别保存，读价始终匹配当前服", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 10, 800);
            Assert(f.Data.Get(10)?.WorldId == 100 && Target(f) == 799);
            f.World = 200; Assert(f.Data.Get(10) == null && !f.Data.HasFresh(10) && f.Data.CacheCount == 0);
            CacheSaleChecks.Cache(f, 10, 1500); Assert(f.Data.Get(10)?.WorldId == 200 && Target(f) == 1499);
            f.World = 100; Assert(f.Data.HasFresh(10) && Target(f) == 799 && f.Data.CacheCount == 1);
            f.World = 200; Assert(Target(f) == 1499 && f.Data.CacheCount == 1);
        });
        check("重复出售和改价的成交价缓存也只读当前服，同物品跨服不会串价", () =>
        {
            using var f = new MarketFixture(); HistoryPricingChecks.Cache(f, 10, 12345);
            f.World = 200; Assert(f.Data.Get(10) == null);
            HistoryPricingChecks.Cache(f, 10, 56789);
            foreach (var world in new uint[] { 100, 200, 100, 200 })
            {
                f.World = world; var target = world == 100 ? 19999u : 59999u;
                Assert(Target(f) == target && f.Data.Get(10)?.WorldId == world);
                var quote = PricingEngine.Quote(f.Data.Get(10)!, new(10, true), f.OwnRetainers);
                Assert(PricingEngine.DecideNewListing(new(), 20, quote, 1, true, f.Config.GetLowProfitPolicy()).Price == target);
            }
        });
        check("另一服务器的低价缓存不能触发当前服务器的委托出售", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 10, 116);
            Assert(f.Data.CachedDisposition(new(10, false), 100, f.OwnRetainers)?.Action == RuleAction.Vendor);
            f.World = 200; Assert(f.Data.CachedDisposition(new(10, false), 100, f.OwnRetainers) == null);
            CacheSaleChecks.Cache(f, 10, 800); Assert(f.Data.CachedDisposition(new(10, false), 100, f.OwnRetainers) == null);
            f.World = 100; Assert(f.Data.CachedDisposition(new(10, false), 100, f.OwnRetainers)?.Action == RuleAction.Vendor);
        });
        check("另一服务器的低成交价缓存不能触发当前服务器的委托出售", () =>
        {
            using var f = new MarketFixture(); HistoryPricingChecks.Cache(f, 10, 100);
            Assert(f.Data.CachedDisposition(new(10, false), 180, f.OwnRetainers)?.Action == RuleAction.Vendor);
            f.World = 200; HistoryPricingChecks.Cache(f, 10, 12345);
            Assert(f.Data.CachedDisposition(new(10, false), 180, f.OwnRetainers) == null);
        });
        check("切服后即使 DR 仍选中同一物品，也必须重新查询当前服", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 10, 800);
            f.World = 200; Assert(f.Data.NeedsBoardSearch(10)); f.Time += 2000;
            var steps = f.Data.QuerySteps(10, "物品", 30000).ToArray();
            Assert(steps[0].Tick() && f.Native.NativeRequests == 2); Assert(!steps[1].Tick());
            f.Respond(10, 1500); f.Time += 600; Assert(steps[1].Tick()); Assert(Target(f) == 1499);
        });
        check("已命中缓存的查询步骤中途切服也停止，不会直接沿用原缓存", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 10, 800);
            var steps = f.Data.QuerySteps(10, "物品", 30000).ToArray();
            Assert(steps[0].Tick()); f.World = 200;
            MustStop(() => steps[1].Tick()); Assert(f.Data.Get(10) == null && f.Native.NativeRequests == 1);
        });
        check("正在冷却等待的查询也在切服后停止，不替旧任务请求新服务器", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 11, 800);
            var steps = f.Data.QuerySteps(10, "物品", 30000).ToArray();
            Assert(!steps[0].Tick()); f.World = 200; f.Time += 2000;
            MustStop(() => steps[0].Tick()); Assert(f.Native.NativeRequests == 1);
        });
        check("切服前排队的行情和历史不能缓存成新服务器的价格", () =>
        {
            using var f = new MarketFixture(); f.Data.Request(10); f.RespondEmpty(10, history: false);
            f.Packets.History(10, 12345); f.World = 200; f.Time = 600;
            MustStop(() => f.Data.Finish(10)); Assert(f.Data.Get(10) == null && f.Data.Pending == 0);
            f.Time = 2000; Assert(f.Data.Request(10)); f.RespondEmpty(10, history: false);
            f.Time = 2600; Assert(!f.Data.Finish(10)); Assert(f.Data.Get(10) == null);
            f.Packets.History(10, 56789); Assert(f.Data.Finish(10) && Target(f) == 59999);
            f.World = 100; Assert(f.Data.Get(10) == null);
        });
        check("网络事件到达时已不是请求服务器，丢弃该历史事件", () =>
        {
            using var f = new MarketFixture(); f.Data.Request(10); f.World = 200;
            f.Packets.History(10, 12345);
            f.World = 100; f.RespondEmpty(10, history: false); f.Time = 600;
            Assert(!f.Data.Finish(10)); f.Packets.History(10, 56789);
            Assert(f.Data.Finish(10) && Target(f) == 59999);
        });
        check("当前服务器未知时不读缓存、不查价、不直接出售", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 10, 116); f.World = 0;
            Assert(!f.Data.HasFresh(10) && f.Data.Get(10) == null && f.Data.CacheCount == 0);
            Assert(f.Data.CachedDisposition(new(10, false), 100, f.OwnRetainers) == null);
            MustStop(() => f.Data.Request(10)); Assert(f.Native.NativeRequests == 1 && f.Data.Pending == 0);
        });
        check("同服重复处理仍能使用有效缓存，不额外发出市场查询", () =>
        {
            using var f = new MarketFixture(); HistoryPricingChecks.Cache(f, 10, 12345);
            for (var i = 0; i < 2; i++)
            {
                var steps = f.Data.QuerySteps(10, "物品", 30000).ToArray();
                Assert(steps[0].Tick() && steps[1].Tick() && Target(f) == 19999);
            }
            Assert(f.Native.NativeRequests == 1);
        });
        check("清除角色缓存会清除所有服务器分区及布告板状态", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 10, 800);
            f.World = 200; HistoryPricingChecks.Cache(f, 10, 12345); f.Data.Clear();
            Assert(f.Data.Get(10) == null && f.Data.NeedsBoardSearch(10));
            f.World = 100; Assert(f.Data.Get(10) == null && f.Data.CacheCount == 0);
        });
    }
}
