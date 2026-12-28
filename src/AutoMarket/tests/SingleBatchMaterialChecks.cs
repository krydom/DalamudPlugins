using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Client.Game;

internal static class SingleBatchMaterialChecks
{
    internal static readonly (uint Id, string Name, int Limit)[] Materials =
        [(5530, "焦炭", 99), (5532, "树汁块", 99), (36263, "天水", 99), (36260, "彩蝶鳞粉", 99),
         (49226, "乳齿象的粗皮", 20), (49227, "图莱尤拉染料", 20), (49225, "永护塔人工树脂", 20),
         (49223, "绝缘涂料", 20), (49224, "覆膜成型液", 20), (49228, "尤拉精华", 20)];
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static BagItem Item(uint id, string name, int quantity, ushort slot = 0) =>
        new(0, slot, new(id, false), name, quantity, 1, true, false, 999);

    public static void Run(Action<string, Action> check)
    {
        foreach (var (id, name, limit) in Materials)
        {
            check($"{name}：各数量与品质均只计划一组最多 {limit}，不拆出最后 1 个", () =>
            {
                foreach (var hq in new[] { false, true })
                foreach (var total in new[] { 0, 1, limit - 1, limit, limit + 1, limit * 2, 999 })
                {
                    var item = Item(id, name, total) with { Key = new(id, hq) };
                    var expected = total == 0 ? Array.Empty<int>() : [Math.Min(total, limit)];
                    Assert(InventoryPlanner.SaleBatches(new(), item, [item]).SequenceEqual(expected));
                    Assert(InventoryPlanner.ListQuantity(new(), item, [item]) == Math.Min(total, limit));
                }
            });
            foreach (var retainer in new[] { false, true })
                check($"{name}：{(retainer ? "雇员" : "玩家")}库存 999 + 2 只提交一次 {limit}，保留 {1001 - limit}", () =>
                {
                    var item = Item(id, name, 999) with
                    {
                        Container = retainer ? (uint)InventoryType.RetainerPage1 : (uint)InventoryType.Inventory1
                    };
                    using var f = new StackSaleChecks.Fixture(item, item with { Slot = 1, Quantity = 2 });
                    f.ReceiptDelay = 1000;
                    f.Start(); f.Run();
                    Assert(f.Failure == null && f.Completed == 1 && f.Sold.SequenceEqual([limit]));
                    Assert(f.Submitted.Count == 1 && f.Listings.Single().Quantity == limit && f.Bags.Sum(x => x.Quantity) == 1001 - limit);
                });
            check($"{name}：分散库存合并后只上架一次 {limit}，另一品质不参与", () =>
            {
                var first = limit / 2; var second = limit - first + 3;
                using var f = new StackSaleChecks.Fixture(Item(id, name, first), Item(id, name, second, 1),
                    Item(id, name, limit, 2) with { Key = new(id, true) });
                f.Queue.Add(f.PlanPairedSale(f.Bags[0], true).ToArray()); f.Run();
                Assert(f.Failure == null && f.Sold.SequenceEqual([limit]) && f.Submitted.Count == 1 && f.Merges == 1);
                Assert(f.Bags.Where(x => !x.Key.Hq).Sum(x => x.Quantity) == 3 && f.Bags.Single(x => x.Key.Hq).Quantity == limit);
            });
            check($"{name}：不足 {limit} 时只出售可售数量一次，保留量仍生效", () =>
            {
                using var f = new StackSaleChecks.Fixture(Item(id, name, limit + 10));
                f.Rule.KeepQuantity = 12; f.Start(); f.Run();
                Assert(f.Failure == null && f.Sold.SequenceEqual([limit - 2]) && f.Submitted.Count == 1 && f.Bags.Single().Quantity == 12);
            });
            check($"{name}：缓存触发委托出售也只消耗 {limit}，剩余保留", () =>
            {
                using var f = new StackSaleChecks.Fixture(Item(id, name, 999) with { VendorPrice = 100 });
                CacheSaleChecks.Cache(f.Market, id, 116); var requests = f.Market.Native.NativeRequests;
                f.Start(); f.Run();
                Assert(f.Failure == null && f.Sold.SequenceEqual([limit]) && f.Bags.Single().Quantity == 999 - limit);
                Assert(f.Market.Native.NativeRequests == requests && f.Listings.Count == 0 && f.OpenedSources.Count == 0);
            });
        }
        check("十种单组材料仍遵守较小单组上限、全部保留与货架条数限制", () =>
        {
            foreach (var (id, name, limit) in Materials)
            {
                var item = Item(id, name, 110);
                Assert(InventoryPlanner.SaleBatches(new() { KeepQuantity = 110 }, item, [item]).Count == 0);
                Assert(InventoryPlanner.SaleBatches(new() { StackSize = limit / 2 }, item, [item]).SequenceEqual([limit / 2]));
                Assert(InventoryPlanner.SaleBatches(new() { StackSize = 999 }, item, [item]).SequenceEqual([limit]));
                Assert(InventoryPlanner.ListQuantity(new() { StackSize = 999 }, item, [item]) == limit);
                using var f = new StackSaleChecks.Fixture(item);
                f.Listings.Add(new(1, 0, item.Key, name, limit, 7999, 1, 0));
                f.Rule.MaxListings = 1; f.Start(); f.Run();
                Assert(f.Failure == null && f.Sold.Count == 0 && f.Bags.Single() == item);
            }
        });
        check("再次主动出售彩蝶鳞粉可再售一组 99，复用缓存并保留余量", () =>
        {
            using var f = new StackSaleChecks.Fixture(Item(36260, "彩蝶鳞粉", 999));
            f.Start(); f.Run(); var requests = f.Market.Native.NativeRequests;
            f.Queue.Add(f.PlanSale(f.Bags.Single(), true).ToArray()); f.Run();
            Assert(f.Failure == null && f.Completed == 2 && f.Sold.SequenceEqual([99, 99]) && f.Bags.Single().Quantity == 801);
            Assert(f.Market.Native.NativeRequests == requests && f.Listings.All(x => x.Quantity == 99 && x.Price == 7999));
        });
        foreach (var (id, name, _) in Materials.Where(x => x.Limit == 20))
            check($"{name}：再次主动出售可继续一组 20，复用缓存且不自动售完余量", () =>
            {
                using var f = new StackSaleChecks.Fixture(Item(id, name, 51));
                f.Start(); f.Run(); var requests = f.Market.Native.NativeRequests;
                Assert(f.Failure == null && f.Sold.SequenceEqual([20]) && f.Bags.Single().Quantity == 31);
                f.Queue.Add(f.PlanSale(f.Bags.Single(), true).ToArray()); f.Run();
                Assert(f.Failure == null && f.Completed == 2 && f.Sold.SequenceEqual([20, 20]) && f.Bags.Single().Quantity == 11);
                Assert(f.Market.Native.NativeRequests == requests && f.Listings.All(x => x.Quantity == 20 && x.Price == 7999));
            });
        check("材料例外按物品编号识别，同名普通物品仍按 99、余数、1 出售", () =>
        {
            var item = Item(10, "焦炭", 110);
            Assert(InventoryPlanner.SaleBatches(new(), item, [item]).SequenceEqual([99, 10, 1]));
            var localized = Item(5530, "Coke", 110);
            Assert(InventoryPlanner.SaleBatches(new(), localized, [localized]).SequenceEqual([99]));
            var twenty = Item(49227, "Turali Pigment", 110);
            Assert(InventoryPlanner.SaleBatches(new(), twenty, [twenty]).SequenceEqual([20]));
            var sameName = Item(10, "图莱尤拉染料", 110);
            Assert(InventoryPlanner.SaleBatches(new(), sameName, [sameName]).SequenceEqual([99, 10, 1]));
        });
    }
}
