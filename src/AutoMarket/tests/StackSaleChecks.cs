using AutoMarket;
using AutoMarket.Core;
using AutoMarket.Game;
using FFXIVClientStructs.FFXIV.Client.Game;

internal static class StackSaleChecks
{
    private static void Assert(bool value) { if (!value) throw new Exception("Assertion failed"); }
    private static BagItem Item(int quantity, ushort slot = 0, bool hq = false, bool crystal = false, uint capacity = 999) =>
        new(crystal ? 2001u : 0, slot, new(10, hq), "拆分测试物品", quantity, 1, true, crystal, capacity);

    public static void Run(Action<string, Action> check)
    {
        foreach (var (total, expected) in new (int, int[])[]
        {
            (0, []), (1, [1]), (2, [1, 1]), (37, [36, 1]), (98, [97, 1]), (99, [98, 1]),
            (100, [99, 1]), (109, [99, 9, 1]), (110, [99, 10, 1]),
            (198, [99, 98, 1]), (199, [99, 99, 1]), (200, [99, 99, 1, 1])
        })
            check($"拆分顺序 {total} → [{string.Join(',', expected)}]，不产生 0 数量", () =>
            {
                var item = Item(total);
                Assert(InventoryPlanner.SaleBatches(new(), item, [item]).SequenceEqual(expected));
            });
        check("全部 1～9999 数量均守恒：先 n 组 99、再余数、最后 1", () =>
        {
            for (var total = 1; total <= 9999; total++)
            {
                var item = Item(total, capacity: 9999);
                var batches = InventoryPlanner.SaleBatches(new(), item, [item]);
                var n = (total - 1) / 99; var remainder = (total - 1) % 99;
                Assert(batches.Sum() == total && batches.Last() == 1 && batches.All(x => x is > 0 and <= 99));
                Assert(batches.Take(n).All(x => x == 99) && batches.Count == n + (remainder > 0 ? 2 : 1));
                if (remainder > 0) Assert(batches[n] == remainder);
            }
        });
        check("合计同物品同品质，排除 HQ、其他物品及不可上架来源", () =>
        {
            var item = Item(1);
            BagItem[] bags = [item, Item(10, 1), Item(99, 2), Item(99, 3, hq: true),
                Item(99, 4) with { Key = new(11, false) }, Item(99, 5) with { Marketable = false }];
            Assert(InventoryPlanner.SaleBatches(new(), item, bags).SequenceEqual([99, 10, 1]));
            Assert(InventoryPlanner.SaleSources(item, bags).Length == 3);
        });
        check("保留量按同品质总库存扣除，较小自定义上限继续生效", () =>
        {
            var item = Item(50); BagItem[] bags = [item, Item(60, 1)];
            Assert(InventoryPlanner.SaleBatches(new() { KeepQuantity = 20 }, item, bags).SequenceEqual([89, 1]));
            Assert(InventoryPlanner.SaleBatches(new() { KeepQuantity = 110 }, item, bags).Count == 0);
            Assert(InventoryPlanner.SaleBatches(new() { KeepQuantity = 20, StackSize = 20 }, item, bags).SequenceEqual([20, 20, 20, 20, 9, 1]));
        });
        check("不可堆叠装备只出售所选那件，兵装库修复继续有效", () =>
        {
            var item = Item(1, capacity: 1) with { Container = (uint)InventoryType.ArmoryHead };
            Assert(InventoryPlanner.SaleBatches(new(), item, [item, item with { Slot = 1 }]).SequenceEqual([1]));
            Assert(InventoryPlanner.SaleSources(item, [item, item with { Slot = 1 }]).Single() == item);
        });
        check("碎晶、水晶、晶簇只出售一组，超过 3000 的余量保留", () =>
        {
            foreach (var (total, expected) in new (int, int[])[]
            { (0, []), (1, [1]), (2999, [2999]), (3000, [3000]), (3001, [3000]), (6000, [3000]), (9999, [3000]) })
            {
                var item = Item(total, crystal: true, capacity: 9999);
                Assert(InventoryPlanner.SaleBatches(new(), item, [item]).SequenceEqual(expected));
            }
        });
        check("水晶单组计划仍扣除保留量并遵守较小自定义上限", () =>
        {
            var item = Item(9999, crystal: true, capacity: 9999);
            Assert(InventoryPlanner.SaleBatches(new() { KeepQuantity = 8000 }, item, [item]).SequenceEqual([1999]));
            Assert(InventoryPlanner.SaleBatches(new() { KeepQuantity = 9999 }, item, [item]).Count == 0);
            Assert(InventoryPlanner.SaleBatches(new() { StackSize = 1000 }, item, [item]).SequenceEqual([1000]));
            Assert(InventoryPlanner.SaleBatches(new() { StackSize = 9999 }, item, [item]).SequenceEqual([3000]));
        });
        foreach (var history in new[] { false, true })
            check($"合计 1、10、99，贯穿实际查价定价与上架回执（{(history ? "无在售最近成交 7998" : "最低在售 8000")}）", () =>
            {
                using var f = new Fixture(Item(1), Item(10, 1), Item(99, 2)); f.History = history;
                f.Start(); f.Run();
                Assert(f.Failure == null && f.Completed == 1 && f.Sold.SequenceEqual([99, 10, 1]));
                Assert(f.Listings.Select(x => x.Price).SequenceEqual([7999u, 7999u, 7999u]));
                Assert(f.Bags.Count == 0 && f.Merges == 0 && f.Closes == 1);
                Assert(f.Market.Native.NativeRequests == 1 && f.OpenedSources.Select(x => x.Slot).SequenceEqual(new ushort[] { 2, 1, 0 }));
            });
        foreach (var capacity in new uint[] { 99, 999 })
            check($"零散 50、60 合并后依次 99、10、1，容量 {capacity} 且无需空格", () =>
            {
                using var f = new Fixture(Item(50, capacity: capacity), Item(60, 1, capacity: capacity));
                f.Start(); f.Run();
                Assert(f.Failure == null && f.Sold.SequenceEqual([99, 10, 1]) && f.Bags.Count == 0 && f.Merges == 1);
                Assert(f.Closes == 1 && f.Submitted.All(x => x.Quantity <= capacity));
            });
        check("三堆 70 合并与出售交替，顺序仍为 99、99、11、1", () =>
        {
            using var f = new Fixture(Item(70, capacity: 99), Item(70, 1, capacity: 99), Item(70, 2, capacity: 99));
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([99, 99, 11, 1]) && f.Bags.Count == 0 && f.Merges == 2);
        });
        check("扣除 20 个保留量后完成 89、1，保留库存与另一品质均不出售", () =>
        {
            using var f = new Fixture(Item(50), Item(60, 1), Item(99, 2, hq: true));
            f.Rule.KeepQuantity = 20; f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([89, 1]));
            Assert(f.Bags.Where(x => !x.Key.Hq).Sum(x => x.Quantity) == 20 && f.Bags.Single(x => x.Key.Hq).Quantity == 99);
        });
        check("玩家与雇员库存不会合计，雇员不同背包页可以合计", () =>
        {
            var first = Item(50) with { Container = (uint)InventoryType.RetainerPage1 };
            var second = Item(60, 1) with { Container = (uint)InventoryType.RetainerPage2 };
            using var f = new Fixture(first, second, Item(500, 2));
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([99, 10, 1]) && f.Bags.Single().Quantity == 500);
        });
        foreach (var retainer in new[] { false, true })
            check($"{(retainer ? "雇员" : "玩家")}水晶库存 9999 只上架一次 3000，留下 6999", () =>
            {
                var item = Item(9999, crystal: true, capacity: 9999) with
                { Container = (uint)(retainer ? InventoryType.RetainerCrystals : InventoryType.Crystals) };
                using var f = new Fixture(item);
                f.Start(); f.Run();
                Assert(f.Failure == null && f.Completed == 1 && f.Sold.SequenceEqual([3000]) && f.Merges == 0);
                Assert(f.Submitted.Count == 1 && f.Listings.Single().Quantity == 3000 && f.Bags.Single().Quantity == 6999);
            });
        check("水晶不足 3000 时出售可售数量一次，仍留下保留量", () =>
        {
            using var f = new Fixture(Item(2500, crystal: true, capacity: 9999));
            f.Rule.KeepQuantity = 1000; f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([1500]) && f.Bags.Single().Quantity == 1000);
        });
        check("再次主动出售水晶仍可售一组 3000，复用缓存且保留剩余库存", () =>
        {
            using var f = new Fixture(Item(9999, crystal: true, capacity: 9999));
            f.Start(); f.Run(); var requests = f.Market.Native.NativeRequests;
            f.Queue.Add(f.PlanSale(f.Bags.Single(), true).ToArray()); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([3000, 3000]) && f.Bags.Single().Quantity == 3999);
            Assert(f.Market.Native.NativeRequests == requests && f.Listings.All(x => x.Price == 7999));
        });
        check("水晶原先会触发委托出售的缓存现在用于市场上架一组 3000，余量保留", () =>
        {
            using var f = new Fixture(Item(9999, crystal: true, capacity: 9999) with { VendorPrice = 100 });
            CacheSaleChecks.Cache(f.Market, 10, 116); var requests = f.Market.Native.NativeRequests;
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([3000]) && f.Bags.Single().Quantity == 6999);
            Assert(f.Market.Native.NativeRequests == requests && f.Listings.Single().Price == 115 && f.OpenedSources.Count == 1);
            Assert(f.Submitted.Count == 1 && f.Listings.Single().Quantity == 3000);
        });
        foreach (var crystal in new[] { false, true })
            check($"主动出售{(crystal ? "水晶" : "不可堆叠物品")}只上架本次数量，原有同类货架商品保持不动", () =>
            {
                var item = Item(crystal ? 9999 : 1, crystal: crystal, capacity: crystal ? 9999u : 1);
                var spare = Item(1, 2, capacity: 1);
                using var f = crystal ? new Fixture(item) : new Fixture(item, spare);
                MarketItem[] existing = [new(1, 5, item.Key, item.Name, crystal ? 2000 : 1, 5000, 1, 0, crystal, item.StackCapacity),
                    new(1, 7, item.Key, item.Name, crystal ? 3000 : 1, 6000, 1, 0, crystal, item.StackCapacity)];
                f.Listings.AddRange(existing); f.Start(); f.Run();
                var quantity = crystal ? 3000 : 1;
                Assert(f.Failure == null && f.Submitted.Count == 1 && f.Sold.SequenceEqual([quantity]) && f.Merges == 0);
                Assert(existing.All(x => f.Listings.Contains(x)) && f.Listings.Count == 3);
                Assert(f.Listings.Single(x => x.Slot is not (5 or 7)).Quantity == quantity);
                Assert(crystal ? f.Bags.Single().Quantity == 6999 : f.Bags.SequenceEqual([spare]));
            });
        check("货架只剩一格时只上架首组 99，余数和最后 1 保留", () =>
        {
            using var f = new Fixture(Item(110)); f.MaxBatches = 1;
            f.Start(); f.Run(); Assert(f.Failure == null && f.Sold.SequenceEqual([99]) && f.Bags.Single().Quantity == 11);
        });
        check("同类上架数量限制在每一组前重新检查", () =>
        {
            using var f = new Fixture(Item(110)); f.MaxBatches = 2;
            f.Start(); f.Run(); Assert(f.Failure == null && f.Sold.SequenceEqual([99, 10]) && f.Bags.Single().Quantity == 1);
        });
        check("缓存低利润按物理堆叠一次委托出售，避免市场拆分、查价和填价", () =>
        {
            using var f = new Fixture(Item(110) with { VendorPrice = 100 });
            CacheSaleChecks.Cache(f.Market, 10, 116); var requests = f.Market.Native.NativeRequests;
            f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([110]) && f.Listings.Count == 0 && f.OpenedSources.Count == 0);
            Assert(f.Market.Native.NativeRequests == requests && f.Bags.Count == 0);
        });
        check("缓存触发不可出售保留时结束整组计划，不反复尝试", () =>
        {
            using var f = new Fixture(Item(110) with { VendorPrice = 0 });
            CacheSaleChecks.Cache(f.Market, 10, 11); f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.Count == 0 && f.Bags.Single().Quantity == 110 && f.OpenedSources.Count == 0);
        });
        check("确认价未同步时不得提交本组或继续下一组", () =>
        {
            using var f = new Fixture(Item(110)); f.PriceNeverApplied = true;
            f.Start(); f.Run(); Assert(f.Failure != null && f.Submitted.Count == 0 && f.Sold.Count == 0);
        });
        check("实际上架价格错误时等待回执超时，不报告成功或继续下一组", () =>
        {
            using var f = new Fixture(Item(110)); f.WrongFinalPrice = true;
            f.Start(); f.Run(); Assert(f.Failure != null && f.Submitted.Count == 1 && f.Sold.Count == 0);
        });
        check("第一组回执迟到期间不打开第二组，收到后继续", () =>
        {
            using var f = new Fixture(Item(110)); f.ReceiptDelay = 1000;
            f.Start(); f.RunUntil(() => f.Submitted.Count == 1);
            var sentAt = f.Market.Time;
            while (f.Market.Time < sentAt + 500) f.Tick();
            Assert(f.Queue.Busy && f.Submitted.Count == 1 && f.Sold.Count == 0);
            f.Run(); Assert(f.Failure == null && f.Sold.SequenceEqual([99, 10, 1]));
        });
        check("等待回执时停止，取消后不会启动后续组", () =>
        {
            using var f = new Fixture(Item(110)); f.ReceiptDelay = 1000;
            f.Start(); f.RunUntil(() => f.Submitted.Count == 1); f.Queue.Cancel();
            for (var i = 0; i < 100; i++) f.Tick();
            Assert(f.Submitted.Count == 1 && f.Sold.Count == 0 && f.Completed == 0);
        });
        check("合并回执缺失时停止，不能假定已合并后发送上架", () =>
        {
            using var f = new Fixture(Item(50), Item(60, 1)); f.MergeNeverApplies = true;
            f.Start(); f.Run(); Assert(f.Failure != null && f.Merges == 1 && f.Submitted.Count == 0);
        });
        check("合并过程中停止，不再打开上架窗口", () =>
        {
            using var f = new Fixture(Item(50), Item(60, 1)); f.MergeNeverApplies = true;
            f.Start(); f.RunUntil(() => f.Merges == 1); f.Queue.Cancel(); f.Run();
            Assert(f.Submitted.Count == 0 && f.Completed == 0);
        });
        check("其他同品质库存突然增加或移动，不扩大原出售计划", () =>
        {
            using var f = new Fixture(Item(110)); f.AfterAcknowledged = () => f.Bags.Add(Item(20, 5));
            f.Start(); f.Run(); Assert(f.Failure != null && f.Submitted.Count == 1 && f.Sold.SequenceEqual([99]));
        });
        check("查价期间另一格同物品数量改变，提交前停止本组", () =>
        {
            using var f = new Fixture(Item(100), Item(10, 1));
            f.Start(); f.RunUntil(() => f.Market.Native.NativeRequests == 1);
            f.Bags[1] = f.Bags[1] with { Quantity = 9 };
            f.Run(); Assert(f.Failure != null && f.Submitted.Count == 0 && f.Sold.Count == 0);
        });
        check("雇员变化终止余下拆分，不出售其他雇员的物品", () =>
        {
            using var f = new Fixture(Item(110)); f.AfterAcknowledged = () => f.RetainerChanged = true;
            f.Start(); f.Run(); Assert(f.Failure != null && f.Submitted.Count == 1);
        });
        check("每个游戏帧最多一笔提交，每一组重新获得自己的确认许可", () =>
        {
            using var f = new Fixture(Item(199)); f.Start(); f.Run();
            Assert(f.Failure == null && f.Sold.SequenceEqual([99, 99, 1]));
            Assert(f.Submitted.Select(x => x.Frame).Distinct().Count() == f.Submitted.Count);
            Assert(f.Generations.Distinct().Count() == 3);
        });
    }

    internal sealed class Fixture : IStackSaleOperations, IDisposable
    {
        public readonly MarketFixture Market = new();
        public readonly List<BagItem> Bags;
        public BagItem Anchor;
        public readonly WorkQueue Queue;
        public readonly List<int> Sold = [];
        public readonly List<(ItemKey Key, int Quantity)> SoldItems = [];
        public readonly List<(int Quantity, long Frame)> Submitted = [];
        public readonly List<MarketItem> Listings = [];
        public readonly List<BagItem> OpenedSources = [];
        public readonly List<long> Generations = [];
        public ItemRule Rule => Market.Config.Rule(Anchor.Key);
        public int Completed, Merges, Closes;
        public string? Failure;
        public int MaxBatches = 20;
        public bool History, PriceNeverApplied, WrongFinalPrice, MergeNeverApplies, RetainerChanged;
        public int ReceiptDelay = 64;
        public uint QuotePrice = 8000;
        public uint[]? HistoryPrices;
        public Action? AfterAcknowledged;
        public Action? BeforeQueueTick;
        private BagItem? open;
        private bool allMatching;
        private long generation;
        private int answered;

        public Fixture(params BagItem[] bags)
        {
            Bags = [.. bags]; Anchor = bags.FirstOrDefault() ?? Item(0); open = bags.FirstOrDefault();
            Queue = new(() => Market.Time) { IntervalMs = 0 };
            Queue.Completed += () => Completed++;
            Queue.Failed += error => Failure = error;
        }
        public void Start() => Queue.Add(PlanSale(Anchor, true).ToArray());
        public void SetDialog(BagItem? item) => open = item;
        public IEnumerable<WorkStep> PlanSale(BagItem source, bool dialogOpen, bool includeAll = false)
        {
            Anchor = source; open = dialogOpen ? source : null; allMatching = includeAll;
            return new StackSaleWorkflow(Queue, this, 5000)
                .Build(source, Inventory(), InventoryPlanner.SaleBatches(Rule, source, Inventory(), includeAll), dialogOpen, includeAll);
        }
        public IEnumerable<WorkStep> PlanPairedSale(BagItem source, bool dialogOpen, bool includeAll = false,
            Func<BagItem, bool>? includeOther = null)
        {
            Anchor = source; open = dialogOpen ? source : null; allMatching = includeAll;
            var inventory = Inventory();
            var plans = InventoryPlanner.PlanSale(Market.Config.Rule, source, inventory, includeAll, includeOther);
            List<WorkStep> work = [];
            foreach (var plan in plans)
            {
                // The fixture has one mutable adapter; production allocates one per quality.
                work.Add(new("切换测试品质适配", () => { Anchor = plan.Source; return true; }, IntervalMs: 0, ContinueImmediately: true));
                work.AddRange(new StackSaleWorkflow(Queue, this, 5000)
                    .Build(plan.Source, inventory, plan.Batches, dialogOpen && plan.Source == source, includeAll));
            }
            return work;
        }
        public void Run() { while (Queue.Busy && Market.Time < 60000) Tick(); Assert(!Queue.Busy); }
        public void RunUntil(Func<bool> ready) { while (!ready() && Queue.Busy && Market.Time < 60000) Tick(); Assert(ready()); }
        public void Tick()
        {
            Market.Time += 16;
            if (Market.Native.NativeRequests > answered)
            {
                answered = Market.Native.NativeRequests;
                var id = Market.Native.ItemId;
                if (HistoryPrices != null) HistoryPricingChecks.Reply(Market, id, HistoryPrices);
                else if (History) { Market.RespondEmpty(id, history: false); Market.Packets.History(id, 7998); }
                else Market.Respond(id, QuotePrice, history: false);
            }
            BeforeQueueTick?.Invoke();
            Queue.Tick();
        }
        public IReadOnlyList<BagItem> Inventory()
        {
            if (RetainerChanged) throw new InvalidOperationException("雇员已改变");
            var types = NativeInventorySources.ForSaleSource((InventoryType)Anchor.Container);
            return Bags.Where(x => types.Contains((InventoryType)x.Container)).ToArray();
        }
        public bool CanSell(int quantity) => Rule.Enabled && Sold.Count < MaxBatches && Listings.Count < 20 &&
            Listings.Count(x => x.Key == Anchor.Key) < Rule.MaxListings &&
            InventoryPlanner.SaleSources(Anchor, Inventory(), allMatching).Sum(x => x.Quantity) - Rule.KeepQuantity >= quantity;
        public PriceDecision? CachedDisposition() => Market.Data.CachedDisposition(Anchor.Key, Anchor.VendorPrice, isCrystal: Anchor.IsCrystal);
        public IEnumerable<WorkStep> DisposeStock(BagItem item, int quantity, PriceDecision decision, Action acknowledged, Action validateInventory)
        {
            long sentAt = 0;
            yield return new("核对原堆叠直接出售", () =>
            {
                validateInventory();
                if (Market.Data.CachedDisposition(item.Key, item.VendorPrice, isCrystal: item.IsCrystal) != decision ||
                    quantity > InventoryPlanner.SaleSources(Anchor, Inventory(), allMatching).Sum(x => x.Quantity) - Rule.KeepQuantity)
                    throw new InvalidOperationException("缓存或可售数量变化");
                Assert(open == null); sentAt = Market.Time; return true;
            }, IntervalMs: 0);
            if (decision.Action != RuleAction.Vendor) yield break;
            yield return new("等待原堆叠委托出售回执", () =>
            {
                if (Market.Time - sentAt < ReceiptDelay) return false;
                validateInventory(); Set(item, item.Quantity - quantity); Sold.Add(quantity); SoldItems.Add((item.Key, quantity)); acknowledged(); AfterAcknowledged?.Invoke();
                return true;
            }, 5000, IntervalMs: 0, ContinueImmediately: true);
        }
        public IEnumerable<WorkStep> CloseDialog(BagItem item)
        {
            yield return new("关闭测试出售窗口", () => { Assert(open == item); open = null; Closes++; return true; }, IntervalMs: 0);
        }
        public void Merge(BagItem from, BagItem into)
        {
            Assert(open == null && Bags.Contains(from) && Bags.Contains(into) && from.Key == into.Key);
            Merges++;
            if (MergeNeverApplies) return;
            var moved = (int)Math.Min(from.Quantity, (long)into.StackCapacity - into.Quantity);
            Set(from, from.Quantity - moved); Set(into, into.Quantity + moved);
        }
        public IEnumerable<WorkStep> Sell(BagItem item, int quantity, bool dialogOpen, Action acknowledged, Action validateInventory)
        {
            if (!dialogOpen)
                yield return new("打开本组窗口", () => { Assert(open == null); open = item; return true; }, IntervalMs: 0);
            var owner = new SellDialogKey(1, item.Container, item.Slot, item.Key);
            SaleConfirmation? confirmation = null; SaleReceipt? receipt = null;
            var values = new SaleDialogValues(20, 1, 20, 1); uint price = 0; long sentAt = 0;
            var appliedInventory = false;
            yield return new("准备本组", () =>
            {
                Assert(open == item); OpenedSources.Add(item);
                confirmation = new(owner, ++generation); Generations.Add(generation); return true;
            }, IntervalMs: 0, ContinueImmediately: true);
            foreach (var step in Market.Data.QuerySteps(item.Key.Id, item.Name, 5000))
                yield return step with { IntervalMs = 0, ContinueImmediately = true };
            yield return new("填写本组价格和数量", () =>
            {
                validateInventory();
                var quote = PricingEngine.Quote(Market.Data.Get(item.Key.Id)!, item.Key, Market.OwnRetainers);
                var decision = PricingEngine.DecideNewListing(Rule, 20, quote, item.VendorPrice, true, Market.Config.GetLowProfitPolicy(), item.IsCrystal);
                Assert(decision.SetsPrice && quantity <= InventoryPlanner.ListQuantity(Rule, item, Inventory()));
                price = decision.Price;
                if (!PriceNeverApplied) values = new((int)price, quantity, (int)price, quantity);
                confirmation!.Applied(price, quantity, Market.Time); return true;
            }, IntervalMs: 0);
            yield return new("核对后提交", () =>
            {
                if (!confirmation!.Observe(owner, generation, values, Market.Time)) return false;
                validateInventory();
                receipt = new(item, item.Quantity, quantity, price, Listings);
                confirmation.Submit(owner, generation, values, () =>
                {
                    Assert(confirmation.AllowsCallback(owner, generation, values));
                    Submitted.Add((quantity, Market.Time)); sentAt = Market.Time; open = null;
                });
                return true;
            }, 5000, IntervalMs: 0);
            yield return new("等待本组生效", () =>
            {
                if (Market.Time - sentAt < ReceiptDelay) return false;
                if (!appliedInventory)
                {
                    appliedInventory = true; Set(item, item.Quantity - quantity);
                    var slot = (ushort)Enumerable.Range(0, 20).First(x => Listings.All(y => y.Slot != x));
                    Listings.Add(new(1, slot, item.Key, item.Name, quantity, WrongFinalPrice ? price - 1 : price, item.VendorPrice, 0, item.IsCrystal, item.StackCapacity));
                }
                var remaining = Bags.FirstOrDefault(x => x.Container == item.Container && x.Slot == item.Slot)?.Quantity ?? 0;
                if (!receipt!.Acknowledged(remaining, Listings)) return false;
                Sold.Add(quantity); SoldItems.Add((item.Key, quantity)); acknowledged(); AfterAcknowledged?.Invoke(); return true;
            }, 5000, IntervalMs: 0, ContinueImmediately: true);
        }
        private void Set(BagItem item, int quantity)
        {
            var index = Bags.FindIndex(x => x.Container == item.Container && x.Slot == item.Slot);
            Assert(index >= 0 && Bags[index].Key == item.Key && quantity >= 0);
            if (quantity == 0) Bags.RemoveAt(index); else Bags[index] = item with { Quantity = quantity };
        }
        public void Log(string message) { }
        public void Dispose() => Market.Dispose();
    }
}
