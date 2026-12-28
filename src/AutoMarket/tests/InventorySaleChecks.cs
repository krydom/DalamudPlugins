using AutoMarket.Core;

internal static class InventorySaleChecks
{
    private static void Assert(bool value) { if (!value) throw new Exception("Assertion failed"); }
    private static BagItem Bag(int quantity, ushort slot = 0, bool hq = false) =>
        new(0, slot, new(10, hq), "背包出售测试", quantity, 1, true, StackCapacity: 999);
    private static MarketItem Listing(int quantity, ushort slot = 0, bool hq = false) =>
        new(1, slot, new(10, hq), "背包出售测试", quantity, 5000, 1, 0, StackCapacity: 999);

    public static void Run(Action<string, Action> check)
    {
        foreach (var open in new[] { false, true })
            check($"背包出售先收齐两条在售再联合拆分，入口窗口{(open ? "已打开" : "未打开")}", () =>
            {
                using var f = new ConsolidateSaleChecks.Fixture(Bag(10));
                var a = Listing(40, 5); var b = Listing(60, 8);
                f.Sale.Listings.AddRange([a, b]); f.StartInventory(dialogOpen: open);
                f.Sale.RunUntil(() => f.Withdrawn.Count == 2);
                Assert(f.Sale.Submitted.Count == 0 && f.Sale.Market.Native.NativeRequests == 0 && f.Relisted.Count == 0);
                f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.SequenceEqual([a, b]) && f.Received == 2 && f.Relisted.Count == 1);
                Assert(f.Sale.Sold.SequenceEqual([99, 10, 1]) && f.Sale.Bags.Count == 0 && f.Preparations == 1);
                Assert(f.Sale.Closes == (open ? 1 : 0) && f.Sale.Market.Native.NativeRequests == 1);
            });
        check("背包只有 NQ、货架只有 HQ 时仍合并，并从点击的 NQ 开始而非货架品质", () =>
        {
            using var f = new ConsolidateSaleChecks.Fixture(Bag(110));
            f.Sale.Listings.AddRange([Listing(99, 3, true), Listing(99, 8, true), Listing(2, 9, true)]);
            f.StartInventory(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 3 && f.Relisted.Single().Key.Hq == false);
            Assert(f.Sale.SoldItems.Where(x => !x.Key.Hq).Select(x => x.Quantity).SequenceEqual([99, 10, 1]));
            Assert(f.Sale.SoldItems.Where(x => x.Key.Hq).Select(x => x.Quantity).SequenceEqual([99, 99, 2]));
            Assert(f.Sale.SoldItems.First().Key.Hq == false && f.Sale.Bags.Count == 0);
        });
        check("从 HQ 点击时即使货架先列 NQ，仍先卖 HQ 再卖 NQ", () =>
        {
            using var f = new ConsolidateSaleChecks.Fixture(Bag(10), Bag(100, 1, true));
            f.Sale.Listings.AddRange([Listing(100, 5), Listing(100, 6, true)]);
            f.StartInventory(f.Sale.Bags[1]); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 2 && f.Sale.Sold.SequenceEqual([99, 99, 2, 99, 10, 1]));
            Assert(f.Relisted.Single().Key.Hq && f.Sale.Market.Native.NativeRequests == 1);
        });
        foreach (var disabled in new[] { false, true })
            check($"另一品质{(disabled ? "规则停用" : "未勾选自动上架")}时不收回或出售", () =>
            {
                using var f = new ConsolidateSaleChecks.Fixture(Bag(10), Bag(200, 1, true));
                f.Rule(new(10, true)).Enabled = !disabled;
                var hq = Listing(99, 7, true);
                f.Sale.Listings.AddRange([Listing(100, 4), hq]);
                f.StartInventory(other: disabled ? null : x => !x.Key.Hq); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.Count == 1 && f.Sale.Listings.Contains(hq));
                Assert(f.Sale.Sold.SequenceEqual([99, 10, 1]) && f.Sale.Bags.Single().Key.Hq);
            });
        check("只收回当前雇员同物品，其他雇员及其他物品保留", () =>
        {
            using var f = new ConsolidateSaleChecks.Fixture(Bag(10));
            var foreign = Listing(99, 18) with { RetainerId = 2 };
            var other = Listing(99, 19) with { Key = new(11, false) };
            var own = Listing(100, 4);
            f.Sale.Listings.AddRange([foreign, other, own]); f.StartInventory(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.SequenceEqual([own]));
            Assert(f.Sale.Listings.Contains(foreign) && f.Sale.Listings.Contains(other) && f.Sale.Sold.SequenceEqual([99, 10, 1]));
        });
        check("没有同类在售时保留原窗口并直接使用缓存，不产生收回或额外查询", () =>
        {
            using var f = new ConsolidateSaleChecks.Fixture(Bag(110));
            f.Sale.Listings.Add(Listing(99, 19) with { Key = new(11, false) });
            CacheSaleChecks.Cache(f.Sale.Market, 10, 8000); var requests = f.Sale.Market.Native.NativeRequests;
            f.Sale.Market.Ipc.Search.Calls.Clear(); f.Sale.Market.Ipc.Open.Calls.Clear();
            f.StartInventory(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 0 && f.Preparations == 0 && f.Sale.Closes == 0);
            Assert(f.Sale.Sold.SequenceEqual([99, 10, 1]) && f.Sale.Market.Native.NativeRequests == requests);
            Assert(f.Sale.Market.Ipc.Search.Calls.Count == 0 && f.Sale.Market.Ipc.Open.Calls.Count == 0);
        });
        foreach (var vendor in new[] { false, true })
            check($"背包与货架合并后的{(vendor ? "系统直售" : "市场上架")}继续复用缓存", () =>
            {
                using var f = new ConsolidateSaleChecks.Fixture(Bag(10) with { VendorPrice = 100 });
                f.Sale.Listings.Add(Listing(100) with { VendorPrice = 100 });
                CacheSaleChecks.Cache(f.Sale.Market, 10, vendor ? 116u : 8000u);
                var requests = f.Sale.Market.Native.NativeRequests;
                f.Sale.Market.Ipc.Search.Calls.Clear(); f.Sale.Market.Ipc.Open.Calls.Clear();
                f.StartInventory(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.Count == 1 && f.Sale.Bags.Count == 0);
                Assert(f.Sale.Sold.SequenceEqual(vendor ? new[] { 110 } : [99, 10, 1]));
                Assert(f.Sale.Market.Native.NativeRequests == requests && f.Sale.Market.Ipc.Search.Calls.Count == 0 && f.Sale.Market.Ipc.Open.Calls.Count == 0);
                if (vendor) Assert(f.Sale.Submitted.Count == 0 && f.Sale.OpenedSources.Count == 0);
            });
        check("货架满 20 条仍先收回同类，重新上架至满后其余数量留在背包", () =>
        {
            using var f = new ConsolidateSaleChecks.Fixture(Bag(10));
            f.Sale.Listings.Add(Listing(100));
            f.Sale.Listings.AddRange(Enumerable.Range(1, 19).Select(x => Listing(1, (ushort)x) with { Key = new((uint)(100 + x), false) }));
            f.StartInventory(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 1 && f.Sale.Sold.SequenceEqual([99]));
            Assert(f.Sale.Bags.Single().Quantity == 11 && f.Sale.Listings.Count == 20);
        });
        foreach (var (id, _, limit) in SingleBatchMaterialChecks.Materials.Where(x => x.Limit == 20))
            check($"单组材料 {id} 从背包合并在售后仅卖 {limit}，且不收另一品质", () =>
            {
                using var f = new ConsolidateSaleChecks.Fixture(Bag(10) with { Key = new(id, false) });
                var own = Listing(limit, 4) with { Key = new(id, false) };
                var other = Listing(limit, 5, true) with { Key = new(id, true) };
                f.Sale.Listings.AddRange([own, other]); f.StartInventory(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.SequenceEqual([own]) && f.Sale.Sold.SequenceEqual([limit]));
                Assert(f.Sale.Bags.Single().Quantity == 10 && f.Sale.Listings.Contains(other));
            });
        foreach (var (id, name, _) in SingleBatchMaterialChecks.Materials.Where(x => x.Limit == 99))
            check($"{name} 背包出售只卖一组最多 99，同品质及另一品质的原货架均保留", () =>
            {
                foreach (var hq in new[] { false, true })
                foreach (var quantity in new[] { 10, 110 })
                {
                    var source = Bag(quantity, hq: hq) with { Key = new(id, hq) };
                    using var f = new ConsolidateSaleChecks.Fixture(source) { InventoryUnavailable = true };
                    MarketItem[] existing = [Listing(99, 4) with { Key = source.Key },
                        Listing(10, 6) with { Key = source.Key }, Listing(99, 5) with { Key = new(id, !hq) }];
                    f.Sale.Listings.AddRange(existing);
                    var cached = quantity == 10;
                    if (cached) CacheSaleChecks.Cache(f.Sale.Market, id, 8000);
                    var requests = f.Sale.Market.Native.NativeRequests;
                    f.Sale.Market.Ipc.Search.Calls.Clear(); f.Sale.Market.Ipc.Open.Calls.Clear();
                    f.StartInventory(dialogOpen: !hq); f.Sale.Run();
                    Assert(f.Sale.Failure == null && f.Withdrawn.Count == 0 && f.Preparations == 0 && f.Relisted.Count == 0);
                    Assert(f.InventoryReads == 0 && f.Sale.Closes == 0 && f.Sale.Sold.SequenceEqual([Math.Min(99, quantity)]));
                    Assert(existing.All(x => f.Sale.Listings.Contains(x)) && f.Sale.Listings.Count == existing.Length + 1);
                    Assert(f.Sale.Bags.Sum(x => x.Quantity) == Math.Max(0, quantity - 99));
                    Assert(f.Sale.Market.Native.NativeRequests == requests + (cached ? 0 : 1));
                    if (cached) Assert(f.Sale.Market.Ipc.Search.Calls.Count == 0 && f.Sale.Market.Ipc.Open.Calls.Count == 0);
                    Assert(ConsolidationPlanner.FromInventory(f.Rule, 1, source, [source], existing) == null);
                }
            });
        check("单组 99 材料命中缓存低利润时只处理背包本组，既有在售物品不收回或委托出售", () =>
        {
            foreach (var (id, _, _) in SingleBatchMaterialChecks.Materials.Where(x => x.Limit == 99))
            {
                var source = Bag(110) with { Key = new(id, false), VendorPrice = 100 };
                using var f = new ConsolidateSaleChecks.Fixture(source);
                var existing = Listing(99, 4) with { Key = source.Key, VendorPrice = 100 };
                f.Sale.Listings.Add(existing);
                CacheSaleChecks.Cache(f.Sale.Market, id, 116); var requests = f.Sale.Market.Native.NativeRequests;
                f.StartInventory(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.Count == 0 && f.Sale.Listings.SequenceEqual([existing]));
                Assert(f.Sale.Sold.SequenceEqual([99]) && f.Sale.Bags.Single().Quantity == 11);
                Assert(f.Sale.Submitted.Count == 0 && f.Sale.OpenedSources.Count == 0 && f.Sale.Market.Native.NativeRequests == requests);
            }
        });
        check("单组 99 材料遇货架满或同类条数上限时保留背包，不通过收回原商品腾位置", () =>
        {
            foreach (var full in new[] { false, true })
            {
                var source = Bag(110) with { Key = new(5530, false) };
                using var f = new ConsolidateSaleChecks.Fixture(source);
                f.Sale.Rule.MaxListings = full ? 20 : 1;
                var existing = Listing(99) with { Key = source.Key };
                f.Sale.Listings.Add(existing);
                if (full) f.Sale.Listings.AddRange(Enumerable.Range(1, 19)
                    .Select(x => Listing(1, (ushort)x) with { Key = new((uint)(100 + x), false) }));
                var before = f.Sale.Listings.ToArray();
                f.StartInventory(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.Count == 0 && f.Sale.Submitted.Count == 0 && f.Sale.Sold.Count == 0);
                Assert(f.Sale.Bags.SequenceEqual([source]) && f.Sale.Listings.SequenceEqual(before) && f.Sale.Market.Native.NativeRequests == 0);
            }
        });
        check("单组 99 材料设置更小上限和保留量后仍不收回货架，只按背包规则出售", () =>
        {
            var source = Bag(110) with { Key = new(5530, false) };
            using var f = new ConsolidateSaleChecks.Fixture(source);
            f.Sale.Rule.StackSize = 20; f.Sale.Rule.KeepQuantity = 20;
            var existing = Listing(99, 4) with { Key = source.Key };
            f.Sale.Listings.Add(existing); f.StartInventory(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 0 && f.Sale.Listings.Contains(existing));
            Assert(f.Sale.Sold.SequenceEqual([20]) && f.Sale.Bags.Single().Quantity == 90);
        });
        foreach (var crystal in new[] { false, true })
            check($"主动出售{(crystal ? "水晶" : "不可堆叠装备")}跳过收回检查，原有货架不动", () =>
            {
                var source = Bag(crystal ? 9999 : 1) with { IsCrystal = crystal, StackCapacity = crystal ? 9999u : 1 };
                var existing = Listing(crystal ? 2000 : 1, 3) with { IsCrystal = crystal, StackCapacity = source.StackCapacity };
                using var f = new ConsolidateSaleChecks.Fixture(source) { InventoryUnavailable = true };
                f.Sale.Listings.Add(existing); f.StartInventory(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.Count == 0 && f.InventoryReads == 0 && f.Preparations == 0);
                Assert(f.Sale.Listings.Contains(existing) && f.Sale.Sold.SequenceEqual([crystal ? 3000 : 1]));
            });
        check("关闭出售窗口尚未完成时不收回、不查价，关闭后才继续", () =>
        {
            using var f = new ConsolidateSaleChecks.Fixture(Bag(10)) { CloseDelay = 1000 };
            f.Sale.Listings.Add(Listing(100)); f.StartInventory();
            while (f.Sale.Market.Time < 600) f.Sale.Tick();
            Assert(f.Preparations == 1 && f.Withdrawn.Count == 0 && f.Sale.Market.Native.NativeRequests == 0);
            f.Sale.Run(); Assert(f.Sale.Failure == null && f.Sale.Sold.SequenceEqual([99, 10, 1]));
        });
        foreach (var changeListings in new[] { false, true })
            check($"关闭窗口期间{(changeListings ? "货架" : "背包")}变化则停止，不将变化后的数量纳入出售", () =>
            {
                using var f = new ConsolidateSaleChecks.Fixture(Bag(10)) { CloseDelay = 1000 };
                f.Sale.Listings.Add(Listing(100)); f.StartInventory();
                f.Sale.RunUntil(() => f.Preparations == 1);
                if (changeListings) f.Sale.Listings.Add(Listing(1, 7));
                else f.Sale.Bags[0] = f.Sale.Bags[0] with { Quantity = 11 };
                f.Sale.Run();
                Assert(f.Sale.Failure != null && f.Withdrawn.Count == 0 && f.Sale.Submitted.Count == 0);
            });
        foreach (var missingInventory in new[] { false, true })
            check($"背包发起合并缺少{(missingInventory ? "背包到账" : "货架移除")}回执时不重新上架", () =>
            {
                using var f = new ConsolidateSaleChecks.Fixture(Bag(10)) { NeverReceive = missingInventory, NeverRemove = !missingInventory };
                f.Sale.Listings.Add(Listing(100)); f.StartInventory(); f.Sale.Run();
                Assert(f.Sale.Failure != null && f.Withdrawn.Count == 1 && f.Relisted.Count == 0 && f.Sale.Submitted.Count == 0);
            });
        check("准备合并期间停止任务不会开始收回或出售", () =>
        {
            using var f = new ConsolidateSaleChecks.Fixture(Bag(10)) { CloseDelay = 1000 };
            f.Sale.Listings.Add(Listing(100)); f.StartInventory(); f.Sale.RunUntil(() => f.Preparations == 1);
            f.Sale.Queue.Cancel(); for (var i = 0; i < 100; i++) f.Sale.Tick();
            Assert(f.Withdrawn.Count == 0 && f.Sale.Submitted.Count == 0 && f.Sale.Completed == 0);
        });
        check("出售窗口始终未关闭时等待超时，不收回或提交交易", () =>
        {
            using var f = new ConsolidateSaleChecks.Fixture(Bag(10)) { NeverClose = true };
            f.Sale.Listings.Add(Listing(100)); f.StartInventory(); f.Sale.Run();
            Assert(f.Sale.Failure != null && f.Withdrawn.Count == 0 && f.Relisted.Count == 0 && f.Sale.Submitted.Count == 0);
        });
        check("自动保护不可用时不能收回，背包完整性不可确认时也不能继续", () =>
        {
            foreach (var unavailable in new[] { false, true })
            {
                using var f = new ConsolidateSaleChecks.Fixture(Bag(10)) { GuardAvailable = unavailable, InventoryUnavailable = unavailable };
                f.Sale.Listings.Add(Listing(100)); f.StartInventory(); f.Sale.Run();
                Assert(f.Sale.Failure != null && f.Withdrawn.Count == 0 && f.Sale.Submitted.Count == 0);
            }
        });
    }
}
