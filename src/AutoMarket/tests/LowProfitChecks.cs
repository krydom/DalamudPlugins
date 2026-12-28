using AutoMarket;
using AutoMarket.Core;

internal static class LowProfitChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static PriceDecision Auto(uint quote, uint vendor = 100, uint old = 1000, LowProfitPolicy? policy = null) =>
        PricingEngine.DecideAutomatic(new(), old, new(quote, "本服 NQ/HQ 最低价"), vendor, policy ?? new(10, 5));

    public static void Run(Action<string, Action> check)
    {
        check("税后差额新功能默认启用、阈值 10、税率 5%，旧配置迁移不改变确认选择", () =>
        {
            var config = new Configuration { Version = 3, AutoConfirmNew = false }; config.Normalize();
            Assert(config.Version == 5 && config.AutoVendorLowProfit && config.VendorProfitThreshold == 10 && config.SellingTaxPercent == 5);
            Assert(!config.AutoConfirmNew && config.SearchIntervalMs == 2000 && config.GetLowProfitPolicy() == new LowProfitPolicy(10, 5));
        });
        check("差额阈值、减税税率和关闭选择保存后仍有效", () =>
        {
            var config = new Configuration { AutoVendorLowProfit = false, VendorProfitThreshold = 25, SellingTaxPercent = 3 };
            var restored = System.Text.Json.JsonSerializer.Deserialize<Configuration>(System.Text.Json.JsonSerializer.Serialize(config))!;
            restored.Normalize();
            Assert(restored.Version == 5 && !restored.AutoVendorLowProfit && restored.GetLowProfitPolicy() == null);
            Assert(restored.VendorProfitThreshold == 25 && restored.SellingTaxPercent == 3);
        });
        check("阈值和税率配置限制在允许范围", () =>
        {
            var config = new Configuration { VendorProfitThreshold = -1, SellingTaxPercent = -1 }; config.Normalize();
            Assert(config.VendorProfitThreshold == 0 && config.SellingTaxPercent == 0);
            config.VendorProfitThreshold = int.MaxValue; config.SellingTaxPercent = 100; config.Normalize();
            Assert(config.VendorProfitThreshold == 999_999_999 && config.SellingTaxPercent == 5);
        });
        check("恰好等于收购价加阈值也委托出售", () =>
        {
            var d = Auto(201, vendor: 180);
            Assert(!d.SetsPrice && d.Action == RuleAction.Vendor && d.LowProfit?.AfterTaxUnitPrice == 190m);
        });
        check("小数边界不向下取整误卖：115 税后 109.25 出售，116 税后 110.20 上架", () =>
        {
            var low = Auto(116); var high = Auto(117);
            Assert(low.Action == RuleAction.Vendor && low.LowProfit?.AfterTaxUnitPrice == 109.25m);
            Assert(high.SetsPrice && high.Price == 116 && high.LowProfit == null);
        });
        check("按最低价减 1 后的目标比较，不使用最低价本身或旧上架价", () =>
        {
            var d = Auto(117, vendor: 100, old: 1, policy: new(11, 5));
            Assert(d.Action == RuleAction.Vendor && d.LowProfit?.UnitPrice == 116 && d.LowProfit?.AfterTaxUnitPrice == 110.2m);
        });
        check("原价已等于目标时仍执行低差额收回出售", () =>
        {
            var d = Auto(116, old: 115);
            Assert(d.Action == RuleAction.Vendor && !d.SetsPrice);
        });
        check("减税和零税率可改变临界物品去向", () =>
        {
            Assert(Auto(116).Action == RuleAction.Vendor);
            Assert(Auto(116, policy: new(10, 3)).Price == 115);
            Assert(Auto(116, policy: new(10, 0)).Price == 115);
        });
        check("自定义阈值零仍比较收购价，调高阈值立即生效", () =>
        {
            Assert(Auto(116, policy: new(0, 5)).Price == 115);
            Assert(Auto(106, policy: new(0, 5)).Action == RuleAction.Vendor);
            Assert(Auto(117, policy: new(11, 5)).Action == RuleAction.Vendor);
        });
        check("无本服报价、零值或越界报价不会被当作低利润出售", () =>
        {
            foreach (var quote in new MarketQuote?[] { null, new(0, "无效"), new(uint.MaxValue, "无效") })
            {
                var d = PricingEngine.DecideAutomatic(new(), 1, quote, 999_999_999, new(10, 5));
                Assert(d.Action == RuleAction.Skip && d.LowProfit == null);
            }
        });
        check("停用的自动规则不会触发低利润处分", () =>
        {
            var d = PricingEngine.DecideAutomatic(new() { Enabled = false }, 1000, new(10, "test"), 100, new(10, 5));
            Assert(d.Action == RuleAction.Skip && d.LowProfit == null);
        });
        check("全局低差额规则先于单品价格下限，关闭后恢复原规则", () =>
        {
            var rule = new ItemRule { Minimum = 500 };
            Assert(PricingEngine.DecideAutomatic(rule, 1000, new(116, "test"), 100, new(10, 5)).Action == RuleAction.Vendor);
            Assert(PricingEngine.DecideAutomatic(rule, 1000, new(116, "test"), 100).Action == RuleAction.Skip);
        });
        check("不可出售按收购价零比较，只收回保留，不进入系统出售", () =>
        {
            var low = Auto(11, vendor: 0); var high = Auto(12, vendor: 0);
            Assert(low.Action == RuleAction.ReturnToPlayer && low.LowProfit?.VendorPrice == 0 && !low.SetsPrice);
            Assert(high.SetsPrice && high.Price == 11);
        });
        check("本服最低价为 1 时允许转为委托出售，但永不写入零价", () =>
        {
            var d = Auto(1); var unsellable = Auto(1, vendor: 0);
            Assert(d.Action == RuleAction.Vendor && d.LowProfit?.UnitPrice == 0 && !d.SetsPrice);
            Assert(unsellable.Action == RuleAction.ReturnToPlayer && !unsellable.SetsPrice);
        });
        check("大额收购价加阈值不会发生整数溢出", () =>
        {
            var d = new LowProfitPolicy(999_999_999, 5).Evaluate(999_999_999, uint.MaxValue);
            Assert(d?.Action == RuleAction.Vendor && d?.LowProfit?.AfterTaxUnitPrice == 949_999_999.05m);
        });
        check("NQ/HQ 用同一个市场目标，但使用各自实际收购单价", () =>
        {
            MarketSnapshot snapshot = new(100, DateTimeOffset.UtcNow,
                [new(100, false, 131, 99, 2, false), new(100, true, 126, 1, 3, false)], []);
            var nq = PricingEngine.Quote(snapshot, new(100, false), new HashSet<ulong> { 1 });
            var hq = PricingEngine.Quote(snapshot, new(100, true), new HashSet<ulong> { 1 });
            Assert(nq?.Price == 126 && nq == hq);
            Assert(PricingEngine.DecideAutomatic(new(), 1000, nq, 100, new(10, 5)).Price == 125);
            Assert(PricingEngine.DecideAutomatic(new(), 1000, hq, 110, new(10, 5)).Action == RuleAction.Vendor);
        });
        check("新上架先作差额决策：可出售转商店、不可出售留背包，不生成上架价", () =>
        {
            foreach (var vendor in new uint[] { 0, 100 })
            {
                var d = PricingEngine.DecideNewListing(new(), 999, new(11, "test"), vendor, true, new(10, 5));
                Assert(!d.SetsPrice && d.LowProfit != null);
                Assert(d.Action == (vendor == 0 ? RuleAction.ReturnToPlayer : RuleAction.Vendor));
            }
        });
        check("新物品高于阈值时继续原 NQ/HQ 减 1 上架路径", () =>
        {
            var d = PricingEngine.DecideNewListing(new(), 999, new(800, "test"), 100, true, new(10, 5));
            Assert(d.SetsPrice && d.Price == 799 && d.LowProfit == null);
        });
        check("新上架查不到价格不会按窗口旧价格转商店", () =>
        {
            var d = PricingEngine.DecideNewListing(new(), 1, null, 100, true, new(10, 5));
            Assert(d.Action == RuleAction.Skip && d.LowProfit == null);
        });
        check("新上架关闭自动定价时按窗口单价检查阈值", () =>
        {
            Assert(PricingEngine.DecideNewListing(new(), 115, null, 100, false, new(10, 5)).Action == RuleAction.Vendor);
            Assert(PricingEngine.DecideNewListing(new(), 116, null, 100, false, new(10, 5)).Price == 116);
        });
        check("手动改价同样执行阈值；非法手动价不触发处分", () =>
        {
            Assert(PricingEngine.Decide(new(), 115, 0, 100, 115, new(10, 5)).Action == RuleAction.Vendor);
            Assert(PricingEngine.Decide(new(), 1000, 0, 100, 0, new(10, 5)).Action == RuleAction.Skip);
        });
    }
}
