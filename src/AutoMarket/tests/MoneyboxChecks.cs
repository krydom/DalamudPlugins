using AutoMarket;
using AutoMarket.Core;

internal static class MoneyboxChecks
{
    private static void Assert(bool value) { if (!value) throw new Exception("Assertion failed"); }
    private static BagItem Item(int quantity, ushort slot = 0) => new(0, slot, new(47740, false),
        "辅助道具：古旧的钱箱", quantity, 0, true, StackCapacity: 999);
    private static MarketItem Listing(int quantity, ushort slot) => new(1, slot, new(47740, false),
        "辅助道具：古旧的钱箱", quantity, 5000, 0, 60, StackCapacity: 999);

    public static void Run(Action<string, Action> check)
    {
        foreach (var (total, expected) in new (int, int[])[]
        {
            (0, []), (1, [1]), (2, [2]), (98, [98]), (99, [99]), (100, [99, 1]),
            (110, [99, 11]), (198, [99, 99]), (199, [99, 99, 1]), (200, [99, 99, 2])
        })
            check($"古旧的钱箱 {total} → [{string.Join(',', expected)}]，不额外保留单个", () =>
            {
                var source = Item(total);
                Assert(InventoryPlanner.SaleBatches(new(), source, [source]).SequenceEqual(expected));
                Assert(!InventoryPlanner.SingleBatchOnly(source));
            });
        check("古旧的钱箱 1～9999 总量均按 n×99+r 守恒，只在实际余数为 1 时出现单个组", () =>
        {
            var config = new Configuration(); config.Normalize();
            for (var total = 1; total <= 9999; total++)
            {
                var source = Item(total);
                var batches = InventoryPlanner.PlanSale(config.Rule, source, [source]).Single().Batches;
                Assert(batches.Sum() == total && batches.Count == (total + 98) / 99);
                Assert(batches.Take(total / 99).All(x => x == 99));
                if (total % 99 != 0) Assert(batches.Last() == total % 99);
            }
        });
        check("钱箱汇总多堆后扣除保留量，较小自定义单组上限继续生效", () =>
        {
            BagItem[] bags = [Item(50), Item(80, 1)];
            Assert(InventoryPlanner.SaleBatches(new() { KeepQuantity = 20 }, bags[0], bags).SequenceEqual([99, 11]));
            Assert(InventoryPlanner.SaleBatches(new() { KeepQuantity = 20, StackSize = 30 }, bags[0], bags).SequenceEqual([30, 30, 30, 20]));
            Assert(InventoryPlanner.SaleBatches(new() { KeepQuantity = 130 }, bags[0], bags).Count == 0);
        });
        check("钱箱新出售贯穿写价和交易回执，合计 198 只卖两组 99 并复用本服缓存", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(70), Item(128, 1));
            CacheSaleChecks.Cache(f.Market, 47740, 8000); var requests = f.Market.Native.NativeRequests;
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([99, 99]) && f.Bags.Count == 0);
            Assert(f.Listings.All(x => x.Price == 7999) && f.Market.Native.NativeRequests == requests);
        });
        check("钱箱改价时把旧的 99、10、1 收回重组为 99、11，下次改价不重复收回", () =>
        {
            using var f = new ConsolidateSaleChecks.Fixture();
            f.Sale.Listings.AddRange([Listing(99, 0), Listing(10, 1), Listing(1, 2)]);
            f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 3 && f.Sale.Sold.SequenceEqual([99, 11]));
            f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 3 && f.Writes.Count == 0);
            Assert(f.Sale.Listings.Select(x => x.Quantity).SequenceEqual([99, 11]));
        });
        check("钱箱背包 11 与在售 99 合并为 99、11，不重复收回本次新上架的组", () =>
        {
            using var f = new ConsolidateSaleChecks.Fixture(Item(11));
            f.Sale.Listings.Add(Listing(99, 3)); f.StartInventory(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 1 && f.Received == 1 && f.Relisted.Count == 1);
            Assert(f.Sale.Sold.SequenceEqual([99, 11]) && f.Sale.Bags.Count == 0);
        });
    }
}
