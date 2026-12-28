using AutoMarket.Core;
using AutoMarket.Game;
using FFXIVClientStructs.FFXIV.Client.Game;

internal static class ConsolidateSaleChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static BagItem Bag(int quantity, ushort slot = 0, bool hq = false, bool crystal = false, uint capacity = 999) =>
        new(crystal ? 2001u : 0, slot, new(10, hq), "合并测试物品", quantity, 1, true, crystal, capacity);
    private static MarketItem Listing(int quantity, ushort slot = 0, uint id = 10, bool hq = false) =>
        new(1, slot, new(id, hq), $"在售物品{id}", quantity, 5000, 1, 0);

    // Actual repricing -> receive all withdrawals -> split -> quote -> confirmation ->
    // sale acknowledgement -> remaining repricing. Only native inventories/packets/UI are fake.
    internal sealed class Fixture : IRepriceOperations, IInventorySaleOperations, IDisposable
    {
        public readonly StackSaleChecks.Fixture Sale;
        public readonly List<(int Slot, uint Price)> Writes = [];
        public readonly List<ushort> CheckedSlots = [];
        public readonly List<MarketItem> Withdrawn = [];
        public readonly List<long> WithdrawTimes = [];
        public readonly List<BagItem> Relisted = [];
        public readonly List<string> Messages = [];
        public readonly List<PriceDecision> Dispositions = [];
        public int Attempts, InventoryReads, Received, RemoveDelay = 16, ReceiveDelay = 128;
        public bool NeverReceive, NeverRemove, WithdrawFails, MarketClosed, InventoryUnavailable;
        public Action? AfterReceipt;
        public int Preparations, CloseDelay = 16;
        public bool NeverClose, GuardAvailable = true;
        private long readyAt;
        private Func<BagItem, bool>? includeOther;
        private MarketItem? pending;
        private long sentAt;
        private bool removed, received;
        public Fixture(params BagItem[] bags)
        {
            Sale = new(bags);
            Sale.BeforeQueueTick = ApplyReturn;
        }
        public void Start(IEnumerable<MarketItem>? selected = null, uint? manual = null) =>
            Sale.Queue.Add(new RepriceWorkflow(this, 5000).Build(selected ?? Sale.Listings.ToArray(), manual).ToArray());
        public void StartInventory(BagItem? source = null, bool dialogOpen = true, Func<BagItem, bool>? other = null)
        {
            source ??= Sale.Bags[0];
            includeOther = other;
            Sale.SetDialog(dialogOpen ? source : null);
            Sale.Queue.Add(new InventorySaleWorkflow(Sale.Queue, this, 5000).Build(1, source, dialogOpen, Rule, other).ToArray());
        }
        public void PrepareConsolidation(BagItem source, bool dialogOpen)
        {
            RequireMarket();
            if (!GuardAvailable) throw new InvalidOperationException("自动上架保护不可用");
            Preparations++;
            if (dialogOpen) foreach (var step in Sale.CloseDialog(source)) Assert(step.Tick());
            readyAt = Sale.Market.Time + CloseDelay;
        }
        public bool ReadyToConsolidate() { RequireMarket(); return !NeverClose && Sale.Market.Time >= readyAt; }
        public IEnumerable<WorkStep> SellInventory(BagItem source, bool dialogOpen) =>
            Sale.PlanPairedSale(source, dialogOpen, includeOther: includeOther);
        private void RequireMarket()
        {
            if (Sale.RetainerChanged || MarketClosed) throw new InvalidOperationException("雇员或出售品界面已改变");
        }
        public IReadOnlyList<BagItem> Inventory()
        {
            RequireMarket();
            InventoryReads++;
            if (InventoryUnavailable) throw new InvalidOperationException("玩家背包数据尚未完整");
            return Sale.Bags.Where(x => NativeInventorySources.Bags(false).Contains((InventoryType)x.Container)).ToArray();
        }
        public IReadOnlyList<MarketItem> Listings() { RequireMarket(); return Sale.Listings.ToArray(); }
        public MarketItem RequireListing(MarketItem item)
        {
            RequireMarket(); CheckedSlots.Add(item.Slot);
            return Sale.Listings.FirstOrDefault(x => x.RetainerId == item.RetainerId && x.Slot == item.Slot && x.Key == item.Key && x.Quantity == item.Quantity)
                ?? throw new InvalidOperationException("出售槽位已改变");
        }
        public IReadOnlyList<ItemKey> TryConsolidate(MarketItem item)
        {
            Attempts++;
            var stock = Inventory();
            var template = Template(item);
            var anchor = item with { IsCrystal = template.IsCrystal, StackCapacity = template.StackCapacity };
            var plan = ConsolidationPlanner.Create(Sale.Market.Config.Rule, anchor, stock, Listings());
            if (plan == null) return [];
            Sale.Queue.Prepend(new ConsolidateSaleWorkflow(Sale.Queue, this, 5000).Build(anchor, plan));
            return plan.Keys;
        }
        private BagItem Template(MarketItem item) => Inventory().FirstOrDefault(x => x.Key.Id == item.Key.Id && x.Marketable)
            is { } template ? template with { Key = item.Key } : new(item.IsCrystal ? 2001u : 0, 0, item.Key,
                item.Name, 0, item.VendorPrice, true, item.IsCrystal, item.StackCapacity);
        public void Withdraw(MarketItem item)
        {
            RequireListing(item);
            if (WithdrawFails) throw new InvalidOperationException("玩家背包没有空格");
            Assert(pending == null);
            pending = item; sentAt = Sale.Market.Time; removed = received = false;
            Withdrawn.Add(item); WithdrawTimes.Add(sentAt);
        }
        private void ApplyReturn()
        {
            if (pending is not { } item) return;
            if (!removed && !NeverRemove && Sale.Market.Time - sentAt >= RemoveDelay)
            {
                Sale.Listings.RemoveAll(x => x.RetainerId == item.RetainerId && x.Slot == item.Slot);
                removed = true;
            }
            if (!received && !NeverReceive && Sale.Market.Time - sentAt >= ReceiveDelay)
            {
                var template = Template(item);
                var remainder = item.Quantity;
                foreach (var into in Inventory().Where(x => x.Key == item.Key && x.Marketable && x.Quantity < x.StackCapacity).ToArray())
                {
                    var moved = (int)Math.Min(remainder, (long)into.StackCapacity - into.Quantity);
                    Sale.Bags[Sale.Bags.IndexOf(into)] = into with { Quantity = into.Quantity + moved };
                    remainder -= moved;
                }
                while (remainder > 0)
                {
                    var slot = (ushort)Enumerable.Range(0, 140).First(x => Sale.Bags.All(y => y.Container != template.Container || y.Slot != x));
                    var quantity = (int)Math.Min(remainder, template.StackCapacity);
                    Sale.Bags.Add(template with { Slot = slot, Quantity = quantity }); remainder -= quantity;
                }
                received = true; Received++; AfterReceipt?.Invoke();
            }
            if (removed && received) pending = null;
        }
        public IEnumerable<WorkStep> Relist(BagItem source, IReadOnlyList<ItemKey> qualities)
        {
            Assert(pending == null && Sale.Listings.All(x => x.RetainerId != 1 || x.Key != source.Key));
            Relisted.Add(source);
            return Sale.PlanPairedSale(source, false, true, includeOther: x => qualities.Contains(x.Key));
        }
        public IEnumerable<WorkStep> Query(uint id)
        {
            Assert(pending == null);
            return Sale.Market.Data.QuerySteps(id, $"物品{id}", 5000);
        }
        public MarketQuote? Quote(ItemKey key) => Sale.Market.Data.Quote(key);
        public ItemRule Rule(ItemKey key) => Sale.Market.Config.Rule(key);
        public LowProfitPolicy? LowProfitPolicy => Sale.Market.Config.GetLowProfitPolicy();
        public void SetPrice(MarketItem item, uint price)
        {
            var actual = RequireListing(item); Writes.Add((item.Slot, price));
            Sale.Listings[Sale.Listings.IndexOf(actual)] = actual with { Price = price };
        }
        public void HandleRuleAction(MarketItem item, PriceDecision decision) => Dispositions.Add(decision);
        public void CancelQuery() => Sale.Market.Data.Cancel();
        public void Log(string message) => Messages.Add(message);
        public void Dispose() => Sale.Dispose();
    }

    public static void Run(Action<string, Action> check)
    {
        RunLayoutChecks(check);
        check("改价先收回全部同品质商品，合计 110 后上架 99、10、1，再处理下一物品", () =>
        {
            using var f = new Fixture(Bag(1), Bag(10, 1));
            var a = Listing(50, 7); var b = Listing(1, 5, id: 11); var c = Listing(49, 1);
            f.Sale.Listings.AddRange([a, b, c]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Sale.Completed == 1 && f.Withdrawn.SequenceEqual([a, c]));
            Assert(f.Received == 2 && f.Relisted.Count == 1 && f.Sale.Sold.SequenceEqual([99, 10, 1]));
            Assert(f.Writes.SequenceEqual([(5, 7999u)]) && f.Sale.Bags.Count == 0);
            Assert(f.Sale.Listings.All(x => x.Price == 7999) && f.Messages.Count(x => x.Contains("先收回全部")) == 1);
            Assert(f.Sale.Market.Ipc.Search.Calls.SequenceEqual([10u, 11u]));
            Assert(f.CheckedSlots.Count(x => x == 1) == 1); // only the withdrawal; old queued slot is skipped
        });
        check("只选中一条改价时仍收回该雇员所有同品质在售条目", () =>
        {
            using var f = new Fixture(Bag(10));
            var a = Listing(40, 8); var b = Listing(60, 1);
            f.Sale.Listings.AddRange([a, b, Listing(1, 5, id: 11)]);
            f.Start([a]); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.SequenceEqual([a, b]) && f.Sale.Sold.SequenceEqual([99, 10, 1]));
            Assert(f.Sale.Listings.Single(x => x.Key.Id == 11).Price == 5000 && f.Writes.Count == 0);
        });
        check("只有 NQ 在背包也汇总货架上的 HQ，两种品质全部收回后联合拆分", () =>
        {
            using var f = new Fixture(Bag(10));
            var nq = Listing(100, 2); var hq = Listing(10, 6, hq: true);
            f.Sale.Listings.AddRange([nq, hq]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.SequenceEqual([nq, hq]) && f.Sale.Sold.SequenceEqual([99, 10, 1, 10]));
            Assert(f.Writes.Count == 0 && f.Sale.Listings.Single(x => x.Key.Hq).Quantity == 10);
        });
        check("NQ/HQ 都在背包时先全部收回再规划，相同余数仅 NQ 单独拆 1 个", () =>
        {
            using var f = new Fixture(Bag(10), Bag(11, 1, hq: true));
            f.Sale.Listings.AddRange([Listing(100, 6), Listing(99, 8, hq: true)]);
            f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 2 && f.Relisted.Count == 1);
            Assert(f.Sale.Sold.SequenceEqual([99, 10, 1, 99, 11]) && f.Sale.Bags.Count == 0);
            Assert(f.Sale.Listings.Count(x => x.Key.Hq) == 2 && f.Sale.Market.Native.NativeRequests == 1);
            Assert(f.Writes.Count == 0 && f.Sale.Listings.All(x => x.Price == 7999));
        });
        check("混合品质重卖先收齐后按 110 NQ、200 HQ 规划，旧 HQ 槽位不会再次改价", () =>
        {
            using var f = new Fixture(Bag(10), Bag(2, 1, hq: true));
            var nq = Listing(100, 6); var hq1 = Listing(99, 8, hq: true); var hq2 = Listing(99, 12, hq: true);
            f.Sale.Listings.AddRange([nq, hq1, hq2]); f.Start();
            f.Sale.RunUntil(() => f.Withdrawn.Count == 3);
            Assert(f.Relisted.Count == 0 && f.Sale.Submitted.Count == 0 && f.Sale.Market.Native.NativeRequests == 0);
            f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Sale.Sold.SequenceEqual([99, 10, 1, 99, 99, 2]));
            Assert(f.Received == 3 && f.Relisted.Count == 1 && f.Sale.Bags.Count == 0 && f.Writes.Count == 0);
        });
        check("混合品质收回等待期间另一品质库存变化也停止，不能替代当前品质的到账", () =>
        {
            using var f = new Fixture(Bag(10), Bag(2, 1, hq: true));
            f.Sale.Listings.AddRange([Listing(100, 6), Listing(99, 8, hq: true)]);
            f.AfterReceipt = () => f.Sale.Bags[1] = f.Sale.Bags[1] with { Quantity = 3 };
            f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure != null && f.Withdrawn.Count == 1 && f.Sale.Submitted.Count == 0);
        });
        check("另一品质规则停用时不收回、不出售，也不误记为已经合并", () =>
        {
            using var f = new Fixture(Bag(10), Bag(2, 1, hq: true));
            f.Sale.Market.Config.Rule(new(10, true)).Enabled = false;
            var nq = Listing(100, 6); var hq = Listing(99, 8, hq: true);
            f.Sale.Listings.AddRange([nq, hq]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.SequenceEqual([nq]));
            Assert(f.Sale.Sold.SequenceEqual([99, 10, 1]) && f.Sale.Bags.Single().Key.Hq);
            Assert(f.Sale.Listings.Contains(hq));
        });
        foreach (var bag in new[]
        {
            Bag(10) with { Key = new(11, false) }, Bag(10) with { Marketable = false },
            Bag(10) with { Container = (uint)InventoryType.RetainerPage1 }, Bag(10) with { Container = (uint)InventoryType.ArmoryHead }
        })
            check($"背包匹配隔离：{bag.Key}、容器 {bag.Container}、可交易 {bag.Marketable} 不误触发收回", () =>
            {
                using var f = new Fixture(bag); f.Sale.Listings.Add(Listing(1)); f.Start(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.Count == 0 && f.Writes.SequenceEqual([(0, 7999u)]));
                Assert(f.Sale.Bags.Single() == bag);
            });
        check("货架先消失但物品晚到，不提前收回下一条或开始查询", () =>
        {
            using var f = new Fixture(Bag(1)); f.ReceiveDelay = 1000;
            f.Sale.Listings.AddRange([Listing(50, 1), Listing(59, 2)]); f.Start();
            f.Sale.RunUntil(() => f.Withdrawn.Count == 1);
            while (f.Sale.Market.Time < 600) f.Sale.Tick();
            Assert(f.Withdrawn.Count == 1 && f.Received == 0 && f.Sale.Market.Native.NativeRequests == 0 && f.Relisted.Count == 0);
            f.Sale.Run(); Assert(f.Sale.Failure == null && f.Sale.Sold.SequenceEqual([99, 10, 1]));
            Assert(f.WithdrawTimes[1] - f.WithdrawTimes[0] >= 1000);
        });
        check("背包先到账但货架晚消失，也等待两个回执后才重新上架", () =>
        {
            using var f = new Fixture(Bag(10)); f.ReceiveDelay = 16; f.RemoveDelay = 800;
            f.Sale.Listings.Add(Listing(100)); f.Start(); f.Sale.RunUntil(() => f.Received == 1);
            Assert(f.Relisted.Count == 0 && f.Sale.Submitted.Count == 0);
            f.Sale.Run(); Assert(f.Sale.Failure == null && f.Sale.Sold.SequenceEqual([99, 10, 1]));
        });
        foreach (var missingInventory in new[] { true, false })
            check($"收回缺少{(missingInventory ? "背包" : "货架")}回执时停止，不收下一条或上架", () =>
            {
                using var f = new Fixture(Bag(10)); f.NeverReceive = missingInventory; f.NeverRemove = !missingInventory;
                f.Sale.Listings.AddRange([Listing(50, 1), Listing(50, 2)]); f.Start(); f.Sale.Run();
                Assert(f.Sale.Failure != null && f.Withdrawn.Count == 1 && f.Relisted.Count == 0 && f.Sale.Submitted.Count == 0);
            });
        check("等待收回时用户停止，不再收下一条或重新上架", () =>
        {
            using var f = new Fixture(Bag(10)); f.ReceiveDelay = 1000;
            f.Sale.Listings.AddRange([Listing(50, 1), Listing(50, 2)]); f.Start();
            f.Sale.RunUntil(() => f.Withdrawn.Count == 1); f.Sale.Queue.Cancel();
            for (var i = 0; i < 100; i++) f.Sale.Tick();
            Assert(f.Withdrawn.Count == 1 && f.Relisted.Count == 0 && f.Sale.Completed == 0);
        });
        check("收回期间背包新增了额外同物品，不扩大重卖计划", () =>
        {
            using var f = new Fixture(Bag(10)); f.AfterReceipt = () => f.Sale.Bags.Add(Bag(1, 8));
            f.Sale.Listings.AddRange([Listing(50, 1), Listing(50, 2)]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure != null && f.Withdrawn.Count == 1 && f.Relisted.Count == 0);
        });
        check("收回期间原库存被移动，即使总量正确也停止后续出售", () =>
        {
            using var f = new Fixture(Bag(10));
            f.AfterReceipt = () => f.Sale.Bags[0] = f.Sale.Bags[0] with { Slot = 8 };
            f.Sale.Listings.Add(Listing(100)); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure != null && f.Relisted.Count == 0);
        });
        check("收回途中切换雇员或关闭出售界面时终止", () =>
        {
            foreach (var close in new[] { true, false })
            {
                using var f = new Fixture(Bag(10));
                f.AfterReceipt = () => { if (close) f.MarketClosed = true; else f.Sale.RetainerChanged = true; };
                f.Sale.Listings.AddRange([Listing(50, 1), Listing(50, 2)]); f.Start(); f.Sale.Run();
                Assert(f.Sale.Failure != null && f.Withdrawn.Count == 1 && f.Relisted.Count == 0);
            }
        });
        check("背包无空格的收回失败不会被当作查价失败跳过", () =>
        {
            using var f = new Fixture(Bag(10)); f.WithdrawFails = true;
            f.Sale.Listings.AddRange([Listing(100), Listing(1, 3, id: 11)]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure != null && f.Writes.Count == 0 && f.Withdrawn.Count == 0 && f.Sale.Submitted.Count == 0);
        });
        check("重卖时完整货架只空出一个位置，上架 99 后保留其余 11", () =>
        {
            using var f = new Fixture(Bag(10)); var item = Listing(100, 7);
            f.Sale.Listings.Add(item);
            f.Sale.Listings.AddRange(Enumerable.Range(0, 20).Where(x => x != 7).Select(x => Listing(1, (ushort)x, (uint)(100 + x))));
            f.Start([item]); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Sale.Sold.SequenceEqual([99]) && f.Sale.Bags.Sum(x => x.Quantity) == 11);
            Assert(f.Sale.Listings.Count == 20);
        });
        check("重卖保留量和同类上架限制仍生效", () =>
        {
            using var f = new Fixture(Bag(20)); f.Sale.Rule.KeepQuantity = 10; f.Sale.Rule.MaxListings = 1;
            f.Sale.Listings.Add(Listing(100)); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Sale.Sold.SequenceEqual([99]) && f.Sale.Bags.Sum(x => x.Quantity) == 21);
        });
        foreach (var (id, name, limit) in SingleBatchMaterialChecks.Materials)
            check($"单组材料 {name} 收回后只重新上架一次 {limit}，其余库存保留", () =>
            {
                using var f = new Fixture(Bag(11) with { Key = new(id, false) });
                var first = Listing(limit, 2, id); var second = Listing(limit, 4, id);
                f.Sale.Listings.AddRange([first, second]); f.Start(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.SequenceEqual([first, second]) && f.Sale.Sold.SequenceEqual([limit]));
                Assert(f.Sale.Submitted.Count == 1 && f.Sale.Listings.Single().Quantity == limit && f.Sale.Bags.Sum(x => x.Quantity) == limit + 11);
            });
        check("水晶背包有同类库存且在售组不等于 3000 时原地改价，不检测数量或收回", () =>
        {
            var bag = Bag(1000, crystal: true, capacity: 9999);
            using var f = new Fixture(bag);
            f.Sale.Listings.AddRange([Listing(3000, 2) with { IsCrystal = true }, Listing(2000, 4) with { IsCrystal = true }]);
            f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Attempts == 0 && f.InventoryReads == 0 && f.Withdrawn.Count == 0);
            Assert(f.Writes.SequenceEqual([(2, 7999u), (4, 7999u)]) && f.Sale.Listings.Select(x => x.Quantity).SequenceEqual([3000, 2000]));
            Assert(f.Sale.Sold.Count == 0 && f.Relisted.Count == 0 && f.Sale.Bags.SequenceEqual([bag]));
        });
        foreach (var cached in new[] { false, true })
            check($"低价水晶仍原地改价，保留两组原数量与背包库存（{(cached ? "缓存" : "新查价")}）", () =>
            {
                using var f = new Fixture(Bag(1000, crystal: true, capacity: 9999)); f.Sale.QuotePrice = 10;
                if (cached) CacheSaleChecks.Cache(f.Sale.Market, 10, 10);
                var requests = f.Sale.Market.Native.NativeRequests;
                f.Sale.Listings.AddRange([Listing(3000, 2) with { IsCrystal = true }, Listing(2000, 4) with { IsCrystal = true }]);
                f.Start(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Attempts == 0 && f.InventoryReads == 0 && f.Withdrawn.Count == 0 && f.Dispositions.Count == 0);
                Assert(f.Sale.Submitted.Count == 0 && f.Sale.Sold.Count == 0 && f.Sale.Bags.Single().Quantity == 1000);
                Assert(f.Writes.SequenceEqual([(2, 9u), (4, 9u)]) && f.Sale.Listings.Select(x => x.Quantity).SequenceEqual([3000, 2000]));
                Assert(f.Sale.Market.Native.NativeRequests == requests + (cached ? 0 : 1));
            });
        check("水晶背包已满时仍能直接改价，不进入收回容量检查", () =>
        {
            using var f = new Fixture(Bag(9999, crystal: true, capacity: 9999));
            f.Sale.Listings.Add(Listing(3000) with { IsCrystal = true }); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 0 && f.Sale.Submitted.Count == 0);
            Assert(f.Attempts == 0 && f.InventoryReads == 0 && f.Writes.SequenceEqual([(0, 7999u)]) && f.Sale.Bags.Single().Quantity == 9999);
        });
        check("不可堆叠物品背包已有多件同类时只改原有商品，不收回或扩大出售范围", () =>
        {
            BagItem[] bags = [Bag(1, capacity: 1), Bag(1, 1, capacity: 1), Bag(1, 2, hq: true, capacity: 1)];
            using var f = new Fixture(bags);
            f.Sale.Listings.AddRange([Listing(1, 2) with { StackCapacity = 1 }, Listing(1, 4, hq: true) with { StackCapacity = 1 }]);
            f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Attempts == 0 && f.InventoryReads == 0 && f.Withdrawn.Count == 0);
            Assert(f.Writes.SequenceEqual([(2, 7999u), (4, 7999u)]) && f.Sale.Bags.SequenceEqual(bags));
            Assert(f.Sale.Sold.Count == 0 && f.Relisted.Count == 0 && f.Sale.Merges == 0);
        });
        foreach (var crystal in new[] { false, true })
            check($"{(crystal ? "水晶" : "不可堆叠物品")}改价不读取背包，背包未加载也能复用缓存完成", () =>
            {
                using var f = new Fixture { InventoryUnavailable = true };
                var anchor = Listing(crystal ? 2000 : 1) with { IsCrystal = crystal, StackCapacity = crystal ? 9999u : 1 };
                f.Sale.Listings.Add(anchor); CacheSaleChecks.Cache(f.Sale.Market, 10, 8000);
                var requests = f.Sale.Market.Native.NativeRequests;
                f.Start(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Attempts == 0 && f.InventoryReads == 0 && f.Writes.SequenceEqual([(0, 7999u)]));
                Assert(f.Withdrawn.Count == 0 && f.Sale.Submitted.Count == 0 && f.Sale.Market.Native.NativeRequests == requests);
                Assert(ConsolidationPlanner.Create(f.Rule, anchor, [Bag(1)], [anchor]) == null);
            });
        foreach (var unsellable in new[] { false, true })
            check($"不可堆叠物品跳过数量整理后仍按低利润规则{(unsellable ? "收回保留" : "委托出售")}", () =>
            {
                var vendor = unsellable ? 0u : 100u;
                var bag = Bag(1, capacity: 1) with { VendorPrice = vendor };
                using var f = new Fixture(bag);
                f.Sale.Listings.Add(Listing(1) with { StackCapacity = 1, VendorPrice = vendor });
                CacheSaleChecks.Cache(f.Sale.Market, 10, unsellable ? 10u : 100u);
                f.Start(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Attempts == 0 && f.InventoryReads == 0 && f.Withdrawn.Count == 0 && f.Relisted.Count == 0);
                Assert(f.Dispositions.Single().Action == (unsellable ? RuleAction.ReturnToPlayer : RuleAction.Vendor));
                Assert(f.Writes.Count == 0 && f.Sale.Submitted.Count == 0 && f.Sale.Bags.SequenceEqual([bag]));
            });
        check("重新上架无在售时仍用本服历史回退价格", () =>
        {
            using var f = new Fixture(Bag(10)); f.Sale.History = true;
            f.Sale.Listings.Add(Listing(100)); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Sale.Sold.SequenceEqual([99, 10, 1]) && f.Sale.Listings.All(x => x.Price == 7999));
        });
        foreach (var cached in new[] { false, true })
            check($"收回重卖选择较早合格历史，不因最新低价转系统出售（{(cached ? "缓存" : "新查价")}）", () =>
            {
                using var f = new Fixture(Bag(10) with { VendorPrice = 180 });
                f.Sale.HistoryPrices = [100, 200, 10000];
                if (cached) HistoryPricingChecks.Cache(f.Sale.Market, 10, 100, 200, 10000);
                var requests = f.Sale.Market.Native.NativeRequests;
                f.Sale.Listings.Add(Listing(100) with { VendorPrice = 180 }); f.Start(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.Count == 1 && f.Dispositions.Count == 0);
                Assert(f.Sale.Submitted.Count == 3 && f.Sale.Sold.SequenceEqual([99, 10, 1]) && f.Sale.Bags.Count == 0);
                Assert(f.Sale.Listings.All(x => x.Price == 299) && f.Sale.Market.Native.NativeRequests == requests + (cached ? 0 : 1));
            });
        foreach (var unsellable in new[] { false, true })
            check($"合并重卖沿用缓存低利润{(unsellable ? "保留" : "委托出售")}，先完整收回再处理", () =>
            {
                using var f = new Fixture(Bag(10) with { VendorPrice = unsellable ? 0u : 100u });
                CacheSaleChecks.Cache(f.Sale.Market, 10, unsellable ? 11u : 116u);
                var requests = f.Sale.Market.Native.NativeRequests; f.Sale.Market.Ipc.Search.Calls.Clear();
                f.Sale.Listings.AddRange([Listing(50, 1), Listing(50, 2)]); f.Start(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.Count == 2 && f.Sale.Listings.Count == 0 && f.Dispositions.Count == 0);
                Assert(f.Sale.Market.Native.NativeRequests == requests && f.Sale.Market.Ipc.Search.Calls.Count == 0);
                Assert(unsellable ? f.Sale.Bags.Sum(x => x.Quantity) == 110 && f.Sale.Sold.Count == 0 : f.Sale.Sold.SequenceEqual([110]) && f.Sale.Bags.Count == 0);
            });
        check("重卖失败不能继续下一个物品改价", () =>
        {
            using var f = new Fixture(Bag(10)); f.Sale.PriceNeverApplied = true;
            f.Sale.Listings.AddRange([Listing(100), Listing(1, 4, id: 11)]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure != null && f.Withdrawn.Count == 1 && f.Writes.Count == 0 && f.Sale.Submitted.Count == 0);
        });
        check("明确手动指定价格不触发收回重卖", () =>
        {
            using var f = new Fixture(Bag(10)); f.Sale.Listings.AddRange([Listing(50), Listing(50, 1)]);
            f.Start(manual: 6000); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Attempts == 0 && f.Withdrawn.Count == 0 && f.Writes.SequenceEqual([(0, 6000u), (1, 6000u)]));
        });
        check("停用物品规则时不收回重卖", () =>
        {
            using var f = new Fixture(Bag(10)); f.Sale.Rule.Enabled = false;
            f.Sale.Listings.Add(Listing(100)); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Attempts == 0 && f.Withdrawn.Count == 0 && f.Writes.Count == 0);
        });
        check("下一批改价会重新检查背包，不沿用上批已合并标记", () =>
        {
            using var f = new Fixture(Bag(10)); f.Sale.Listings.Add(Listing(100));
            f.Start(); f.Sale.Run(); Assert(f.Sale.Failure == null && f.Relisted.Count == 1);
            f.Sale.Bags.Add(Bag(1)); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Relisted.Count == 2 && f.Withdrawn.Count == 4 && f.Sale.Completed == 2);
            Assert(f.Sale.Listings.Select(x => x.Quantity).SequenceEqual([99, 11, 1]));
        });
    }

    private static void RunLayoutChecks(Action<string, Action> check)
    {
        check("空背包玫瑰金锭旧 99 组合按新 s 收回重卖，接着继续下一物品", () =>
        {
            using var f = new Fixture(); var anchor = Listing(99, 0, 5067);
            f.Sale.Listings.AddRange([anchor, Listing(10, 2, 5067), Listing(1, 4, 5067), Listing(1, 6, id: 11)]);
            f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 3 && f.Sale.Bags.Count == 0);
            Assert(f.Sale.Sold.SequenceEqual([16, 16, 16, 16, 16, 16, 13, 1]) && f.Writes.SequenceEqual([(6, 7999u)]));
        });
        check("空背包玫瑰金锭 NQ/HQ 按各自 s 重组，第二次改价不再次收回", () =>
        {
            using var f = new Fixture();
            f.Sale.Listings.AddRange([Listing(36, 2, 5067), Listing(37, 4, 5067, true)]);
            f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 2 && f.Sale.Sold.SequenceEqual([18, 17, 1, 19, 18]));
            Assert(f.Sale.Bags.Count == 0 && f.Sale.Market.Native.NativeRequests == 1);
            f.Sale.Listings.Reverse(); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 2 && f.Relisted.Count == 1 && f.Sale.Completed == 2);
        });
        check("空背包也把在售 50、60 收齐后重卖为 99、10、1，下一批不重复收回", () =>
        {
            using var f = new Fixture();
            var first = Listing(50, 7); var last = Listing(60, 1); var other = Listing(1, 5, id: 11);
            f.Sale.Listings.AddRange([first, other, last]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.SequenceEqual([first, last]) && f.Received == 2);
            Assert(f.Sale.Sold.SequenceEqual([99, 10, 1]) && f.Sale.Bags.Count == 0 && f.Writes.SequenceEqual([(5, 7999u)]));
            Assert(f.Messages.Count(x => x.Contains("在售数量组合不符合")) == 1);
            f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 2 && f.Relisted.Count == 1 && f.Sale.Completed == 2);
        });
        foreach (var hqFirst in new[] { false, true })
            check($"空背包从 {(hqFirst ? "HQ" : "NQ")} 开始，110 NQ / 200 HQ 联合重组且跳过两边旧槽位", () =>
            {
                using var f = new Fixture();
                var nq = Listing(99, 4); var hq = Listing(99, 8, hq: true);
                f.Sale.Listings.AddRange([nq, Listing(11, 6), hq, Listing(99, 10, hq: true),
                    Listing(1, 13, hq: true), Listing(1, 17, hq: true)]);
                var anchor = hqFirst ? hq : nq;
                f.Start(new[] { anchor }.Concat(f.Sale.Listings.Where(x => x != anchor))); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.Count == 6 && f.Received == 6 && f.Relisted.Count == 1);
                Assert(f.Sale.SoldItems.First().Key.Hq == hqFirst && f.Writes.Count == 0 && f.Sale.Bags.Count == 0);
                Assert(f.Sale.Listings.Where(x => !x.Key.Hq).Select(x => x.Quantity).SequenceEqual([99, 10, 1]));
                Assert(f.Sale.Listings.Where(x => x.Key.Hq).Select(x => x.Quantity).SequenceEqual([99, 99, 2]));
                Assert(f.Sale.Market.Native.NativeRequests == 1);
            });
        check("双品质数量组合正确但显示顺序打乱时只改价，不收回重排", () =>
        {
            using var f = new Fixture();
            f.Sale.Listings.AddRange([Listing(10, 7), Listing(2, 3, hq: true), Listing(1, 9),
                Listing(99, 12, hq: true), Listing(99, 1), Listing(99, 18, hq: true)]);
            f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 0 && f.Sale.Sold.Count == 0 && f.Writes.Count == 6);
            Assert(f.Writes.Select(x => x.Slot).SequenceEqual([7, 3, 9, 12, 1, 18]) && f.Sale.Market.Native.NativeRequests == 1);
        });
        check("只勾选 NQ 且 NQ 本身已正确，HQ 多拆的单个仍触发整组重卖", () =>
        {
            using var f = new Fixture(); var anchor = Listing(99, 0);
            f.Sale.Listings.AddRange([anchor, Listing(10, 1), Listing(1, 2), Listing(99, 3, hq: true),
                Listing(10, 4, hq: true), Listing(1, 5, hq: true)]);
            f.Start([anchor]); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 6 && f.Sale.Sold.SequenceEqual([99, 10, 1, 99, 11]));
        });
        check("背包只有另一品质时也收回当前在售品质，先收齐再联合规划", () =>
        {
            using var f = new Fixture(Bag(200, hq: true));
            f.Sale.Listings.AddRange([Listing(99, 2), Listing(11, 4)]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Sale.Sold.SequenceEqual([99, 10, 1, 99, 99, 2]) && f.Sale.Bags.Count == 0);
        });
        check("空背包重组仍扣除保留量并遵守自定义单组上限", () =>
        {
            using var f = new Fixture(); f.Sale.Rule.KeepQuantity = 10; f.Sale.Rule.StackSize = 30;
            f.Sale.Listings.AddRange([Listing(99, 1), Listing(11, 3)]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Sale.Sold.SequenceEqual([30, 30, 30, 9, 1]) && f.Sale.Bags.Sum(x => x.Quantity) == 10);
        });
        check("空背包重组不收回规则停用的另一品质", () =>
        {
            using var f = new Fixture(); f.Sale.Market.Config.Rule(new(10, true)).Enabled = false;
            var hq = Listing(20, 4, hq: true);
            f.Sale.Listings.AddRange([Listing(99, 1), Listing(11, 3), hq]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 2 && f.Sale.Listings.Contains(hq));
            Assert(f.Sale.Sold.SequenceEqual([99, 10, 1]));
        });
        foreach (var (id, _, _) in SingleBatchMaterialChecks.Materials)
            check($"单组材料 {id} 在空背包时不因在售组合不同而收回", () =>
            {
                using var f = new Fixture();
                f.Sale.Listings.AddRange([Listing(50, 2, id), Listing(60, 4, id)]); f.Start(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.Count == 0 && f.Writes.Count == 2);
            });
        check("空背包的水晶与不可堆叠装备只正常改价", () =>
        {
            foreach (var crystal in new[] { false, true })
            {
                using var f = new Fixture();
                f.Sale.Listings.AddRange(new[] { Listing(crystal ? 1000 : 1, 2), Listing(crystal ? 2000 : 1, 4) }
                    .Select(x => x with { IsCrystal = crystal, StackCapacity = crystal ? 9999u : 1 }));
                f.Start(); f.Sale.Run();
                Assert(f.Sale.Failure == null && f.Withdrawn.Count == 0 && f.Writes.Count == 2);
            }
        });
        check("空背包收回未到账时等待，停止任务不会开始重新出售", () =>
        {
            using var f = new Fixture(); f.ReceiveDelay = 1000;
            f.Sale.Listings.AddRange([Listing(50, 2), Listing(60, 4)]); f.Start();
            f.Sale.RunUntil(() => f.Withdrawn.Count == 1);
            while (f.Sale.Market.Time < 600) f.Sale.Tick();
            Assert(f.Relisted.Count == 0 && f.Withdrawn.Count == 1 && f.Sale.Submitted.Count == 0);
            f.Sale.Queue.Cancel();
            while (f.Sale.Market.Time < 1600) f.Sale.Tick();
            Assert(f.Withdrawn.Count == 1 && f.Sale.Submitted.Count == 0 && f.Sale.Completed == 0);
        });
        check("空背包重组继续使用本服价格缓存，不额外打开 DR 或查询", () =>
        {
            using var f = new Fixture(); CacheSaleChecks.Cache(f.Sale.Market, 10, 8000);
            var requests = f.Sale.Market.Native.NativeRequests;
            f.Sale.Market.Ipc.Search.Calls.Clear(); f.Sale.Market.Ipc.Open.Calls.Clear();
            f.Sale.Listings.AddRange([Listing(50, 1), Listing(60, 3)]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Sale.Sold.SequenceEqual([99, 10, 1]) && f.Sale.Listings.All(x => x.Price == 7999));
            Assert(f.Sale.Market.Native.NativeRequests == requests && f.Sale.Market.Ipc.Search.Calls.Count == 0 && f.Sale.Market.Ipc.Open.Calls.Count == 0);
        });
        check("空背包重组命中缓存低利润时从回收堆叠直接委托出售", () =>
        {
            using var f = new Fixture(); CacheSaleChecks.Cache(f.Sale.Market, 10, 11);
            var requests = f.Sale.Market.Native.NativeRequests;
            f.Sale.Listings.AddRange([Listing(50, 1), Listing(60, 3)]); f.Start(); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Withdrawn.Count == 2 && f.Sale.Sold.SequenceEqual([110]) && f.Sale.Bags.Count == 0);
            Assert(f.Sale.Listings.Count == 0 && f.Sale.Merges == 0 && f.Sale.Submitted.Count == 0 && f.Sale.Market.Native.NativeRequests == requests);
        });
        check("空背包重组货架空间不足时保留未上架的余量", () =>
        {
            using var f = new Fixture(); var first = Listing(50, 0); var second = Listing(60, 1);
            f.Sale.Listings.AddRange([first, second]);
            f.Sale.Listings.AddRange(Enumerable.Range(2, 18).Select(x => Listing(1, (ushort)x, (uint)(100 + x))));
            f.Start([first]); f.Sale.Run();
            Assert(f.Sale.Failure == null && f.Sale.Sold.SequenceEqual([99, 10]) && f.Sale.Bags.Single().Quantity == 1);
            Assert(f.Sale.Listings.Count == 20 && f.Withdrawn.Count == 2);
        });
    }
}
