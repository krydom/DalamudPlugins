using AutoMarket;
using AutoMarket.Core;

internal static class CacheSaleChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }

    internal static void Cache(MarketFixture fixture, uint itemId, uint price)
    {
        fixture.Time += fixture.Config.SearchIntervalMs;
        Assert(fixture.Data.Request(itemId)); fixture.Respond(itemId, price);
        fixture.Time += 600; Assert(fixture.Data.Finish(itemId));
    }

    public static void Run(Action<string, Action> check)
    {
        check("缓存可直售时不依赖 DR 当前物品，也不调用打开、搜索或原生查询", () =>
        {
            using var f = new MarketFixture(); Cache(f, 10, 116); Cache(f, 11, 800);
            Assert(f.Data.NeedsBoardSearch(10));
            f.Ipc.Open.Calls.Clear(); f.Ipc.Search.Calls.Clear();
            var requests = f.Native.NativeRequests; var prepared = f.Native.Prepared.Count;
            var d = f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1 });
            Assert(d?.Action == RuleAction.Vendor && d.LowProfit?.UnitPrice == 115);
            Assert(f.Ipc.Open.Calls.Count == 0 && f.Ipc.Search.Calls.Count == 0 && f.Native.NativeRequests == requests);
            Assert(f.Native.Prepared.Count == prepared && f.Data.Pending == 0 && f.Native.ItemId == 11);
        });
        check("同一有效缓存按新物品实际 NQ/HQ 收购价重新判断", () =>
        {
            using var f = new MarketFixture(); Cache(f, 10, 126);
            Assert(f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1 }) == null);
            Assert(f.Data.CachedDisposition(new(10, true), 110, new HashSet<ulong> { 1 })?.Action == RuleAction.Vendor);
        });
        check("缓存跨过有效期边界立即失效，禁用缓存也不直接出售", () =>
        {
            using var f = new MarketFixture(); Cache(f, 10, 116);
            var received = f.UtcNow;
            f.UtcNow = received.AddMinutes(10).AddTicks(-1);
            Assert(f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1 }) != null);
            f.UtcNow = received.AddMinutes(10);
            Assert(f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1 }) == null);
            f.UtcNow = received; f.Config.CacheMinutes = 0;
            Assert(f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1 }) == null);
        });
        check("系统时钟回退后不使用未来时间戳的缓存处分物品", () =>
        {
            using var f = new MarketFixture(); Cache(f, 10, 116); f.UtcNow = f.UtcNow.AddSeconds(-1);
            Assert(f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1 }) == null);
        });
        check("缓存不存在或只收到部分行情时不直接出售", () =>
        {
            using var f = new MarketFixture();
            Assert(f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1 }) == null);
            Assert(f.Data.Request(10)); f.Respond(10, 1);
            Assert(f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1 }) == null);
        });
        check("另一物品和空在售缓存不会当作当前物品的低价", () =>
        {
            using var f = new MarketFixture(); Cache(f, 10, 1);
            Assert(f.Data.CachedDisposition(new(11, false), 100, new HashSet<ulong> { 1 }) == null);
            f.Time += 2000; Assert(f.Data.Request(11)); f.RespondEmpty(11); f.Time += 600; Assert(f.Data.Finish(11));
            Assert(f.Data.CachedDisposition(new(11, false), 100, new HashSet<ulong> { 1 })?.Action == RuleAction.Skip);
        });
        check("清空缓存或切换角色服务器后不再使用旧缓存直接出售", () =>
        {
            using var f = new MarketFixture(); Cache(f, 10, 116); f.Data.Clear();
            Assert(f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1 }) == null);
        });
        check("缓存直售仍排除自己的全部雇员和成套出售，无法读取本人雇员时不触发", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10);
            f.Native.State = new(10, 3, true, [new(10, false, 1, 1, 1, false), new(10, true, 2, 1, 2, true), new(10, false, 800, 1, 3, false)]);
            f.Packets.Offers(10); f.Time += 600; Assert(f.Data.Finish(10));
            Assert(f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1 }) == null);
            Assert(f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1, 3 })?.Action == RuleAction.Skip);
            Assert(f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong>()) == null);
        });
        check("缓存只保存价格，不沿用旧阈值、旧税率或已停用的规则决定", () =>
        {
            using var f = new MarketFixture(); Cache(f, 10, 116);
            var key = new ItemKey(10, false); var own = new HashSet<ulong> { 1 };
            Assert(f.Data.CachedDisposition(key, 100, own) != null);
            f.Config.SellingTaxPercent = 0; Assert(f.Data.CachedDisposition(key, 100, own) == null);
            f.Config.SellingTaxPercent = 5; f.Config.VendorProfitThreshold = 0;
            Assert(f.Data.CachedDisposition(key, 100, own) == null);
            f.Config.VendorProfitThreshold = 10; f.Config.Rule(key).Enabled = false;
            Assert(f.Data.CachedDisposition(key, 100, own)?.Action == RuleAction.Skip);
            f.Config.Rule(key).Enabled = true; f.Config.AutoVendorLowProfit = false;
            Assert(f.Data.CachedDisposition(key, 100, own) == null);
        });
        check("明确的单品系统出售规则也可使用缓存直接处理", () =>
        {
            using var f = new MarketFixture(); Cache(f, 10, 101); f.Config.AutoVendorLowProfit = false;
            f.Config.Rule(new(10, false)).Guards.Add(new() { Conditions = PriceCondition.BelowVendor, Action = RuleAction.Vendor });
            var d = f.Data.CachedDisposition(new(10, false), 100, new HashSet<ulong> { 1 });
            Assert(d?.Action == RuleAction.Vendor && d.LowProfit == null);
        });
        check("不可出售物品命中缓存阈值仍返回收回保留，绝不委托出售", () =>
        {
            using var f = new MarketFixture(); Cache(f, 10, 11);
            var d = f.Data.CachedDisposition(new(10, false), 0, new HashSet<ulong> { 1 });
            Assert(d?.Action == RuleAction.ReturnToPlayer && d.LowProfit?.VendorPrice == 0 && !d.SetsPrice);
        });
    }
}
