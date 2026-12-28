using AutoMarket;
using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Client.Game;

internal static class QualitySaleChecks
{
    private static void Assert(bool value) { if (!value) throw new Exception("Assertion failed"); }
    private static BagItem Item(int quantity, bool hq = false, ushort slot = 0) =>
        new(0, slot, new(10, hq), "混合品质物品", quantity, 1, true, false, 9999);
    private static Configuration Config() { var config = new Configuration(); config.Normalize(); return config; }
    private static void Quantities(IEnumerable<SaleQualityPlan> plans, bool hq, params int[] expected) =>
        Assert(plans.Single(x => x.Source.Key.Hq == hq).Batches.SequenceEqual(expected));

    public static void Run(Action<string, Action> check)
    {
        foreach (var hqFirst in new[] { false, true })
            check($"110 NQ / 200 HQ 从 {(hqFirst ? "HQ" : "NQ")} 开始均规划 NQ 99、10、1，HQ 99、99、2", () =>
            {
                var config = Config(); BagItem[] bags = [Item(110), Item(200, true, 1)];
                var source = bags[hqFirst ? 1 : 0];
                var plans = InventoryPlanner.PlanSale(config.Rule, source, bags);
                Assert(plans.Length == 2 && plans[0].Source == source);
                Quantities(plans, false, 99, 10, 1); Quantities(plans, true, 99, 99, 2);
            });
        check("rNQ 小于 rHQ 时合并 NQ 的 1，r 相等时由 NQ 单独出售 1", () =>
        {
            var config = Config(); BagItem[] bags = [Item(200), Item(110, true, 1)];
            var plans = InventoryPlanner.PlanSale(config.Rule, bags[0], bags);
            Quantities(plans, false, 99, 99, 2); Quantities(plans, true, 99, 10, 1);
            bags = [Item(110), Item(110, true, 1)];
            plans = InventoryPlanner.PlanSale(config.Rule, bags[1], bags);
            Quantities(plans, false, 99, 10, 1); Quantities(plans, true, 99, 11);
        });
        check("全部 99×99 种余数组合数量守恒、平局优先 NQ，不生成零组或超过 99", () =>
        {
            var config = Config();
            for (var r1 = 0; r1 < 99; r1++)
            for (var r2 = 0; r2 < 99; r2++)
            {
                BagItem[] bags = [Item(100 + r1), Item(199 + r2, true, 1)];
                var plans = InventoryPlanner.PlanSale(config.Rule, bags[(r1 + r2) % 2], bags);
                foreach (var plan in plans)
                {
                    var full = plan.Source.Key.Hq ? 2 : 1;
                    var remainder = plan.Source.Key.Hq ? r2 : r1;
                    var reserve = plan.Source.Key.Hq ? r1 < r2 : r1 >= r2;
                    var expected = Enumerable.Repeat(99, full).ToList();
                    if (!reserve) expected.Add(remainder + 1);
                    else { if (remainder > 0) expected.Add(remainder); expected.Add(1); }
                    Assert(plan.Batches.SequenceEqual(expected) && plan.Batches.Sum() == plan.Source.Quantity);
                    Assert(plan.Batches.All(x => x is > 0 and <= 99));
                }
            }
        });
        check("只有 1 个或余数为 0、98 时仍逐品质守恒，天然的 1 个组不会丢失", () =>
        {
            var config = Config();
            foreach (var nq in new[] { 1, 2, 98, 99, 100, 199 })
            foreach (var hq in new[] { 1, 2, 98, 99, 100, 199 })
            {
                BagItem[] bags = [Item(nq), Item(hq, true, 1)];
                foreach (var plan in InventoryPlanner.PlanSale(config.Rule, bags[0], bags))
                    Assert(plan.Batches.Sum() == plan.Source.Quantity && plan.Batches.All(x => x is > 0 and <= 99));
            }
        });
        check("比较先扣两边保留量；较小数量上限仍生效，全部保留的一边不参与比较", () =>
        {
            var config = Config(); BagItem[] bags = [Item(130), Item(230, true, 1)];
            config.Rule(new(10, false)).KeepQuantity = 20; config.Rule(new(10, true)).KeepQuantity = 30;
            var plans = InventoryPlanner.PlanSale(config.Rule, bags[0], bags);
            Quantities(plans, false, 99, 10, 1); Quantities(plans, true, 99, 99, 2);
            config.Rule(new(10, false)).StackSize = 20; config.Rule(new(10, true)).StackSize = 30;
            plans = InventoryPlanner.PlanSale(config.Rule, bags[0], bags);
            Assert(plans[0].Batches.Sum() == 110 && plans[0].Batches.All(x => x <= 20) && plans[0].Batches.Last() == 1);
            Assert(plans[1].Batches.Sum() == 200 && plans[1].Batches.All(x => x <= 30) && plans[1].Batches.Last() == 20);
            config.Rule(new(10, true)).KeepQuantity = 230;
            plans = InventoryPlanner.PlanSale(config.Rule, bags[0], bags);
            Assert(plans[1].Batches.Count == 0 && plans[0].Batches.Sum() == 110 && plans[0].Batches.Last() == 1);
        });
        check("没有另一品质、另一品质停用或不能交易时按原有单品质规则", () =>
        {
            var config = Config(); var source = Item(110);
            foreach (var other in new[] { Item(200, true, 1) with { Marketable = false }, Item(200, true, 1) with { Key = new(11, true) }, Item(0, true, 1) })
            {
                var plans = InventoryPlanner.PlanSale(config.Rule, source, [source, other]);
                Assert(plans.Length == 1); Quantities(plans, false, 99, 10, 1);
            }
            config.Rule(new(10, true)).Enabled = false;
            Assert(InventoryPlanner.PlanSale(config.Rule, source, [source, Item(200, true, 1)]).Length == 1);
        });
        check("水晶、四种指定材料和不可堆叠装备继续只处理所选品质", () =>
        {
            var config = Config();
            foreach (var source in new[] { Item(9999) with { IsCrystal = true }, Item(1) with { StackCapacity = 1 } }
                .Concat(new uint[] { 5530, 5532, 36263, 36260 }.Select(id => Item(999) with { Key = new(id, false) })))
            {
                var other = source with { Slot = 1, Key = new(source.Key.Id, true) };
                var plans = InventoryPlanner.PlanSale(config.Rule, source, [source, other]);
                Assert(plans.Length == 1 && plans[0].Batches.Count == 1);
                Assert(plans[0].Batches[0] == (source.IsCrystal ? 3000 : source.StackCapacity == 1 ? 1 : 99));
            }
        });
        foreach (var hqFirst in new[] { false, true })
            check($"从 {(hqFirst ? "HQ" : "NQ")} 点击出售贯穿两边窗口、查价、写价和回执，行情只查一次", () =>
            {
                using var f = new StackSaleChecks.Fixture(Item(110), Item(200, true, 1));
                f.Queue.Add(f.PlanPairedSale(f.Bags[hqFirst ? 1 : 0], true).ToArray()); f.Run();
                Assert(f.Failure == null && f.Completed == 1 && f.Bags.Count == 0);
                Assert(f.Listings.Where(x => !x.Key.Hq).Select(x => x.Quantity).SequenceEqual([99, 10, 1]));
                Assert(f.Listings.Where(x => x.Key.Hq).Select(x => x.Quantity).SequenceEqual([99, 99, 2]));
                Assert(f.Listings.All(x => x.Price == 7999) && f.Market.Native.NativeRequests == 1);
                Assert(f.SoldItems.First().Key.Hq == hqFirst && f.Generations.Distinct().Count() == 6);
            });
        check("多堆 NQ/HQ 分别合并，禁止跨品质合堆或重新计算第二种品质", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(50), Item(60, slot: 1), Item(90, true, 2), Item(110, true, 3));
            f.Queue.Add(f.PlanPairedSale(f.Bags[0], true).ToArray()); f.Run();
            Assert(f.Failure == null && f.Bags.Count == 0 && f.Sold.SequenceEqual([99, 10, 1, 99, 99, 2]));
            Assert(f.Merges == 2 && f.Market.Native.NativeRequests == 1);
        });
        check("两种品质冻结保留预算，不会把保留库存再拆出 1 个出售", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(130), Item(230, true, 1));
            f.Market.Config.Rule(new(10, false)).KeepQuantity = 20; f.Market.Config.Rule(new(10, true)).KeepQuantity = 30;
            f.Queue.Add(f.PlanPairedSale(f.Bags[0], true).ToArray()); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([99, 10, 1, 99, 99, 2]));
            Assert(f.Bags.Single(x => !x.Key.Hq).Quantity == 20 && f.Bags.Single(x => x.Key.Hq).Quantity == 30);
        });
        check("玩家和雇员库存隔离，两种品质只从同一来源库存读取", () =>
        {
            foreach (var retainer in new[] { false, true })
            {
                var container = retainer ? (uint)InventoryType.RetainerPage1 : 0;
                var otherContainer = retainer ? 0 : (uint)InventoryType.RetainerPage1;
                using var f = new StackSaleChecks.Fixture(Item(110) with { Container = container },
                    Item(200, true, 1) with { Container = container }, Item(600, true, 2) with { Container = otherContainer });
                f.Queue.Add(f.PlanPairedSale(f.Bags[0], true).ToArray()); f.Run();
                Assert(f.Failure == null && f.Sold.SequenceEqual([99, 10, 1, 99, 99, 2]));
                Assert(f.Bags.Single().Container == otherContainer && f.Bags.Single().Quantity == 600);
            }
        });
        check("规则上架只联合另一种已勾选品质，不扩大自动上架范围", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(110), Item(200, true, 1));
            f.Queue.Add(f.PlanPairedSale(f.Bags[0], true, includeOther: _ => false).ToArray()); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([99, 10, 1]) && f.Bags.Single().Quantity == 200);
        });
        check("第一品质结束后停止不会继续另一品质，缺失价格确认同样阻止两边上架", () =>
        {
            using (var f = new StackSaleChecks.Fixture(Item(110), Item(200, true, 1)))
            {
                f.AfterAcknowledged = () => { if (f.Sold.Count == 3) f.Queue.Cancel(); };
                f.Queue.Add(f.PlanPairedSale(f.Bags[0], true).ToArray()); f.Run();
                Assert(f.Sold.SequenceEqual([99, 10, 1]) && f.Bags.Single().Key.Hq && f.Completed == 0);
            }
            using (var f = new StackSaleChecks.Fixture(Item(110), Item(200, true, 1)))
            {
                f.PriceNeverApplied = true;
                f.Queue.Add(f.PlanPairedSale(f.Bags[0], true).ToArray()); f.Run();
                Assert(f.Failure != null && f.Submitted.Count == 0 && f.Bags.Sum(x => x.Quantity) == 310);
            }
        });
        check("第二品质等待期间新增库存或移位会停止，不重新规划或扩大出售数量", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(110), Item(200, true, 1));
            f.AfterAcknowledged = () => { if (f.Sold.Count == 3) f.Bags[0] = f.Bags[0] with { Quantity = 201 }; };
            f.Queue.Add(f.PlanPairedSale(f.Bags[0], true).ToArray()); f.Run();
            Assert(f.Failure != null && f.Sold.SequenceEqual([99, 10, 1]) && f.Bags.Single().Quantity == 201);
        });
        check("货架不足时只上架已确认的组，其余数量保留且不提交第二品质", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(110), Item(200, true, 1));
            f.Listings.AddRange(Enumerable.Range(0, 18).Select(x => new MarketItem(1, (ushort)x, new(20, false), "其他", 1, 10, 1, 0)));
            f.Queue.Add(f.PlanPairedSale(f.Bags[0], true).ToArray()); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([99, 10]) && f.Listings.Count == 20);
            Assert(f.Bags.Single(x => !x.Key.Hq).Quantity == 1 && f.Bags.Single(x => x.Key.Hq).Quantity == 200);
        });
        check("两边缓存可直接委托出售时按原堆叠处理，不合堆、不打开窗口、不重查行情", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(50) with { VendorPrice = 100 }, Item(60, slot: 1) with { VendorPrice = 100 },
                Item(200, true, 2) with { VendorPrice = 110 });
            CacheSaleChecks.Cache(f.Market, 10, 116); var requests = f.Market.Native.NativeRequests;
            f.Queue.Add(f.PlanPairedSale(f.Bags[0], true).ToArray()); f.Run();
            Assert(f.Failure == null && f.Bags.Count == 0 && f.Merges == 0 && f.OpenedSources.Count == 0);
            Assert(f.SoldItems.Where(x => !x.Key.Hq).Sum(x => x.Quantity) == 110 && f.SoldItems.Single(x => x.Key.Hq).Quantity == 200);
            Assert(f.Market.Native.NativeRequests == requests && f.Listings.Count == 0);
        });
    }
}
