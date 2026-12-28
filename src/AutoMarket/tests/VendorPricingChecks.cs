using AutoMarket;
using AutoMarket.Core;

internal static class VendorPricingChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }

    public static void Run(Action<string, Action> check)
    {
        check("雄略拾壹型基础 197 按魔晶石收购计算为 217，不再用 197 判断利润", () =>
        {
            Assert(VendorPricing.UnitPrice(197, false, 13) == 217);
            Assert(VendorPricing.UnitPrice(197, false, 0) == 197);
        });
        check("魔晶石收购修正按种类应用，不限定某一颗物品或某一服务器", () =>
        {
            Assert(VendorPricing.UnitPrice(143, false, 13) == 158);
            Assert(VendorPricing.UnitPrice(50, false, 13) == 55);
            Assert(VendorPricing.UnitPrice(1, false, 13) == 2);
        });
        check("HQ 收购加成向上取整：玫瑰金锭基础 3 的 HQ 为 4", () =>
        {
            Assert(VendorPricing.UnitPrice(3, false, 0) == 3);
            Assert(VendorPricing.UnitPrice(3, true, 0) == 4);
            Assert(VendorPricing.UnitPrice(197, true, 0) == 217);
            Assert(VendorPricing.UnitPrice(100, true, 0) == 110);
        });
        check("镶嵌装备按实际魔晶石数量加成，HQ 和镶嵌逐次向上取整", () =>
        {
            Assert(VendorPricing.UnitPrice(197, false, 0, 1) == 217);
            Assert(VendorPricing.UnitPrice(197, false, 0, 5) == 296);
            Assert(VendorPricing.UnitPrice(3, true, 0, 1) == 5);
            Assert(VendorPricing.UnitPrice(197, true, 0, 2) == 261);
        });
        check("魔晶石本身只加成一次，不把自身数据再次当作额外镶嵌", () =>
        {
            Assert(VendorPricing.UnitPrice(197, false, 13, 1) == 217);
            Assert(VendorPricing.UnitPrice(197, false, 13, 5) == 217);
        });
        check("不可出售的基础价零经过品质和镶嵌计算仍是零", () =>
        {
            foreach (var hq in new[] { false, true })
                foreach (byte group in new byte[] { 0, 13 })
                    Assert(VendorPricing.UnitPrice(0, hq, group, 5) == 0);
        });
        check("收购计算使用宽整数中间值，不发生乘法溢出", () =>
        {
            Assert(VendorPricing.UnitPrice(999_999_999, true, 0) == 1_099_999_999);
            Assert(VendorPricing.UnitPrice(uint.MaxValue, false, 0) == uint.MaxValue);
        });
        check("出售价格 221 对收购 217 直接委托出售，税后比较不乘堆叠数量", () =>
        {
            var vendor = VendorPricing.UnitPrice(197, false, 13);
            var result = PricingEngine.DecideNewListing(new(), 197, new(222, "本服最低价"), vendor, true, new(10, 5));
            Assert(result.Action == RuleAction.Vendor && !result.SetsPrice);
            Assert(result.LowProfit is { VendorPrice: 217, UnitPrice: 221, AfterTaxUnitPrice: 209.95m });
        });
        check("已有商品在 221 时同样收回委托出售，不被价格无需修改短路", () =>
        {
            var result = PricingEngine.DecideAutomatic(new(), 221, new(222, "本服最低价"),
                VendorPricing.UnitPrice(197, false, 13), new(10, 5));
            Assert(result.Action == RuleAction.Vendor && result.LowProfit?.VendorPrice == 217);
        });
        check("手动窗口单价 221 也使用修正后的收购价", () =>
        {
            var result = PricingEngine.DecideNewListing(new(), 221, null,
                VendorPricing.UnitPrice(197, false, 13), false, new(10, 5));
            Assert(result.Action == RuleAction.Vendor && result.LowProfit?.UnitPrice == 221);
        });
        check("修正收购价不会扩大阈值：238 直售，239 仍可市场出售", () =>
        {
            var vendor = VendorPricing.UnitPrice(197, false, 13);
            Assert(PricingEngine.DecideAutomatic(new(), 1000, new(239, "test"), vendor, new(10, 5)).Action == RuleAction.Vendor);
            Assert(PricingEngine.DecideAutomatic(new(), 1000, new(240, "test"), vendor, new(10, 5)).Price == 239);
        });
        check("已有本服行情缓存用 217 重新判断，命中直售不再打开布告板或查询", () =>
        {
            using var f = new MarketFixture(); CacheSaleChecks.Cache(f, 41760, 222);
            var own = new HashSet<ulong> { 1 };
            Assert(f.Data.CachedDisposition(new(41760, false), 197, own) == null);
            f.Ipc.Open.Calls.Clear(); f.Ipc.Search.Calls.Clear();
            var requests = f.Native.NativeRequests;
            var result = f.Data.CachedDisposition(new(41760, false), VendorPricing.UnitPrice(197, false, 13), own);
            Assert(result?.Action == RuleAction.Vendor && result.LowProfit?.VendorPrice == 217);
            Assert(f.Ipc.Open.Calls.Count == 0 && f.Ipc.Search.Calls.Count == 0 && f.Native.NativeRequests == requests);
        });
        check("无在售历史先改末尾再按实际收购 217 筛选，全不合格才直接出售", () =>
        {
            var quote = new MarketQuote(179, "history", MarketQuoteKind.LastSale, [179, 249]);
            var vendor = VendorPricing.UnitPrice(197, false, 13);
            var result = PricingEngine.DecideAutomatic(new(), 1000, quote, vendor, new(10, 5));
            Assert(result.Price == 299 && result.ReferencePrice == 249);
            result = PricingEngine.DecideAutomatic(new(), 1000, quote with { HistoryPrices = [179, 150] }, vendor, new(10, 5));
            Assert(result.Action == RuleAction.Vendor && result.LowProfit?.UnitPrice == 199);
        });
    }
}
