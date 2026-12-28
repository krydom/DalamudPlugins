using AutoMarket;
using AutoMarket.Core;

internal static class RoseGoldSaleChecks
{
    private const uint Id = 5067;
    private static void Assert(bool value) { if (!value) throw new Exception("Assertion failed"); }
    private static BagItem Item(int quantity, bool hq = false, ushort slot = 0) =>
        new(0, slot, new(Id, hq), "玫瑰金锭", quantity, 1, true, false, 9999);
    private static Configuration Config() { var config = new Configuration(); config.Normalize(); return config; }
    private static void Quantities(IEnumerable<SaleQualityPlan> plans, bool hq, params int[] expected) =>
        Assert(plans.Single(x => x.Source.Key.Hq == hq).Batches.SequenceEqual(expected));

    public static void Run(Action<string, Action> check)
    {
        foreach (var (total, expected) in new (int, int[])[]
        {
            (0, []), (1, [1]), (2, [1, 1]), (12, [11, 1]), (13, [12, 1]), (20, [19, 1]),
            (21, [12, 8, 1]), (24, [12, 11, 1]), (35, [18, 16, 1]), (36, [18, 17, 1]),
            (37, [19, 17, 1]), (50, [17, 17, 15, 1]), (60, [20, 20, 19, 1]),
            (99, [20, 20, 20, 20, 18, 1]), (110, [16, 16, 16, 16, 16, 16, 13, 1]),
        })
            check($"玫瑰金锭 {total} → [{string.Join(',', expected)}]，先整组再余数再 1", () =>
            {
                foreach (var hq in new[] { false, true })
                {
                    var item = Item(total, hq);
                    Assert(InventoryPlanner.SaleBatches(new(), item, [item]).SequenceEqual(expected));
                }
            });
        check("玫瑰金锭 1～9999 数量守恒，所选 s 的差值全局最小且同分选最大 s", () =>
        {
            for (var total = 1; total <= 9999; total++)
            {
                var item = Item(total);
                var batches = InventoryPlanner.SaleBatches(new(), item, [item]);
                Assert(batches.Sum() == total && batches.Last() == 1 && batches.All(x => x is > 0 and <= 20));
                if (total <= 20) continue; // n=0: no full group is observable in these small inventories.
                var size = batches[0]; var remainder = (total - 1) % size;
                Assert(size is >= 12 and <= 20);
                foreach (var candidate in Enumerable.Range(12, 9))
                {
                    var gap = candidate - (total - 1) % candidate;
                    Assert(size - remainder < gap || (size - remainder == gap && size >= candidate));
                }
                var full = (total - 1) / size;
                Assert(batches.Take(full).All(x => x == size));
                Assert(batches.Count == full + (remainder == 0 ? 1 : 2));
                if (remainder > 0) Assert(batches[full] == remainder);
            }
        });
        foreach (var hqFirst in new[] { false, true })
            check($"玫瑰金锭 36 NQ / 37 HQ 从 {(hqFirst ? "HQ" : "NQ")} 开始也独立选 s=18/19，余数相等留 NQ 的 1", () =>
            {
                var config = Config(); BagItem[] bags = [Item(36), Item(37, true, 1)];
                var plans = InventoryPlanner.PlanSale(config.Rule, bags[hqFirst ? 1 : 0], bags);
                Assert(plans[0].Source.Key.Hq == hqFirst);
                Quantities(plans, false, 18, 17, 1); Quantities(plans, true, 19, 18);
            });
        check("玫瑰金锭比较各自 s 的余数，较大的一侧保留单个且合并侧不重新选 s", () =>
        {
            var config = Config(); BagItem[] bags = [Item(110), Item(200, true, 1)];
            var plans = InventoryPlanner.PlanSale(config.Rule, bags[0], bags);
            Quantities(plans, false, 16, 16, 16, 16, 16, 16, 14);
            Quantities(plans, true, 20, 20, 20, 20, 20, 20, 20, 20, 20, 19, 1);
            bags = [Item(37), Item(36, true, 1)];
            plans = InventoryPlanner.PlanSale(config.Rule, bags[0], bags);
            Quantities(plans, false, 19, 17, 1); Quantities(plans, true, 18, 18);
            bags = [Item(35), Item(50, true, 1)];
            plans = InventoryPlanner.PlanSale(config.Rule, bags[0], bags);
            Quantities(plans, false, 18, 16, 1); Quantities(plans, true, 17, 17, 16);
        });
        check("玫瑰金锭先扣除各品质保留量，较小自定义上限仍约束实际每组数量", () =>
        {
            var config = Config(); BagItem[] bags = [Item(46), Item(57, true, 1)];
            config.Rule(new(Id, false)).KeepQuantity = 10; config.Rule(new(Id, true)).KeepQuantity = 20;
            var plans = InventoryPlanner.PlanSale(config.Rule, bags[0], bags);
            Quantities(plans, false, 18, 17, 1); Quantities(plans, true, 19, 18);
            config.Rule(new(Id, false)).StackSize = 14; config.Rule(new(Id, true)).StackSize = 15;
            plans = InventoryPlanner.PlanSale(config.Rule, bags[0], bags);
            Quantities(plans, false, 14, 14, 7, 1); Quantities(plans, true, 15, 15, 7);
            config.Rule(new(Id, true)).KeepQuantity = 57;
            plans = InventoryPlanner.PlanSale(config.Rule, bags[0], bags);
            Quantities(plans, false, 14, 14, 7, 1); Quantities(plans, true);
        });
        check("玫瑰金锭按编号识别且不是只卖一组的例外，普通物品仍按 99 拆分", () =>
        {
            var item = Item(110);
            Assert(!InventoryPlanner.SingleBatchOnly(item));
            var localized = item with { Name = "Rose Gold Ingot" };
            Assert(InventoryPlanner.SaleBatches(new(), localized, [localized]).SequenceEqual([16, 16, 16, 16, 16, 16, 13, 1]));
            var ordinary = item with { Key = new(5066, false) };
            Assert(InventoryPlanner.SaleBatches(new(), ordinary, [ordinary]).SequenceEqual([99, 10, 1]));
        });
        foreach (var hqFirst in new[] { false, true })
            check($"玫瑰金锭从 {(hqFirst ? "HQ" : "NQ")} 出售贯穿两个品质的窗口与回执，价格只查一次", () =>
            {
                using var f = new StackSaleChecks.Fixture(Item(36), Item(37, true, 1));
                f.Queue.Add(f.PlanPairedSale(f.Bags[hqFirst ? 1 : 0], true).ToArray()); f.Run();
                Assert(f.Failure == null && f.Bags.Count == 0 && f.Completed == 1);
                Assert(f.Listings.Where(x => !x.Key.Hq).Select(x => x.Quantity).SequenceEqual([18, 17, 1]));
                Assert(f.Listings.Where(x => x.Key.Hq).Select(x => x.Quantity).SequenceEqual([19, 18]));
                Assert(f.SoldItems.First().Key.Hq == hqFirst && f.Market.Native.NativeRequests == 1);
                Assert(f.Listings.All(x => x.Price == 7999) && f.Generations.Distinct().Count() == 5);
            });
        check("玫瑰金锭 110 NQ / 200 HQ 全程固定最初的 s1、s2，后续组不随剩余数量重算", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(110), Item(200, true, 1));
            f.Queue.Add(f.PlanPairedSale(f.Bags[0], true).ToArray()); f.Run();
            Assert(f.Failure == null && f.Bags.Count == 0 && f.Submitted.Count == 18);
            Assert(f.Listings.Where(x => !x.Key.Hq).Select(x => x.Quantity).SequenceEqual([16, 16, 16, 16, 16, 16, 14]));
            Assert(f.Listings.Where(x => x.Key.Hq).Select(x => x.Quantity).SequenceEqual([20, 20, 20, 20, 20, 20, 20, 20, 20, 19, 1]));
        });
        check("玫瑰金锭分散库存先合计选 s，再合堆出售，保留两边各自的保留数量", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(5), Item(6, slot: 1), Item(9, slot: 2), Item(26, slot: 3), Item(57, true, 4));
            f.Market.Config.Rule(new(Id, false)).KeepQuantity = 10; f.Market.Config.Rule(new(Id, true)).KeepQuantity = 20;
            f.Queue.Add(f.PlanPairedSale(f.Bags[0], true).ToArray()); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([18, 17, 1, 19, 18]) && f.Merges > 0);
            Assert(f.Bags.Where(x => !x.Key.Hq).Sum(x => x.Quantity) == 10 && f.Bags.Single(x => x.Key.Hq).Quantity == 20);
        });
        check("玫瑰金锭的缓存低利润处置直接出售计划总数，不按小组拆给商店", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(36) with { VendorPrice = 100 });
            CacheSaleChecks.Cache(f.Market, Id, 116); var requests = f.Market.Native.NativeRequests;
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Bags.Count == 0 && f.Sold.SequenceEqual([36]) && f.Submitted.Count == 0);
            Assert(f.Market.Native.NativeRequests == requests && f.Merges == 0);
        });
        check("玫瑰金锭货架不足或用户停止时保留未完成组，不改用新的 s 继续上架", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(110)); f.Rule.MaxListings = 2;
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([16, 16]) && f.Bags.Single().Quantity == 78);
            using var stopped = new StackSaleChecks.Fixture(Item(36), Item(37, true, 1));
            stopped.AfterAcknowledged = () => stopped.Queue.Cancel();
            stopped.Queue.Add(stopped.PlanPairedSale(stopped.Bags[0], true).ToArray()); stopped.Run();
            Assert(stopped.Sold.SequenceEqual([18]) && stopped.Bags.Single(x => x.Key.Hq).Quantity == 37 && stopped.Completed == 0);
        });
    }
}
