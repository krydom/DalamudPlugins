using AutoMarket;
using AutoMarket.Core;
using AutoMarket.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

internal static class BatchRepriceChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static MarketItem Item(uint id, ushort slot, bool hq = false, uint price = 1000) => new(1, slot, new(id, hq), $"物品{id}", 1, price, 1, 0);

    // Production RepriceWorkflow, WorkQueue, MarketData.QuerySteps and PricingEngine are
    // exercised together. Only game inventory and native/network/IPC boundaries are fake.
    private sealed class Batch(params MarketItem[] items) : IRepriceOperations, IDisposable
    {
        public MarketFixture Market { get; } = new();
        public Dictionary<ushort, MarketItem> Listings { get; } = items.ToDictionary(x => x.Slot);
        public List<(int Slot, uint Price)> Writes { get; } = [];
        public List<long> WriteTimes { get; } = [];
        public Dictionary<ushort, long> FirstListingChecks { get; } = [];
        public List<string> Messages { get; } = [];
        public List<(MarketItem Item, PriceDecision Decision)> Dispositions { get; } = [];
        public Func<MarketItem, PriceDecision, IEnumerable<WorkStep>>? DispositionSteps { get; set; }
        public HashSet<ushort> Unacknowledged { get; } = [];
        public bool Valid { get; set; } = true;
        public bool Failed { get; private set; }
        public int Completions { get; private set; }
        public WorkQueue Queue { get; private set; } = null!;
        public Action? AfterTick { get; set; }
        public int FrameMs { get; set; } = 100;
        public int QueueIntervalMs { get; set; } = 100;
        private bool usesMarketQuery;

        public void Start(uint? manual = null, params WorkStep[] following)
        {
            usesMarketQuery = !manual.HasValue;
            Queue = new(() => Market.Time) { IntervalMs = QueueIntervalMs };
            Queue.Failed += message => { Failed = true; Messages.Add(message); Market.Data.Cancel(); };
            Queue.Completed += () => Completions++;
            Queue.Add(new RepriceWorkflow(this, 30_000).Build(items, manual).ToArray());
            Queue.Add(following);
        }
        public void Run()
        {
            var limit = Market.Time + 200_000;
            while (Market.Time < limit && Queue.Busy)
            {
                Queue.Tick(); AfterTick?.Invoke(); Market.Time += FrameMs;
            }
            Assert(!Queue.Busy);
        }
        public void ReplyWhenSelected(Action<uint> reply)
        {
            Market.Ipc.Search.Callback = id => { Market.Native.Request(); reply(id); return true; };
        }
        public MarketItem RequireListing(MarketItem item)
        {
            FirstListingChecks.TryAdd(item.Slot, Market.Time);
            if (!Valid || !Listings.TryGetValue(item.Slot, out var actual) || actual.Key != item.Key || actual.Quantity != item.Quantity)
                throw new InvalidOperationException("雇员或物品槽位已改变");
            return actual;
        }
        public IReadOnlyList<ItemKey> TryConsolidate(MarketItem item) => [];
        public IEnumerable<WorkStep> Query(uint id) => Market.Data.QuerySteps(id, $"物品{id}", 30_000);
        public MarketQuote? Quote(ItemKey key) => Market.Data.Quote(key);
        public ItemRule Rule(ItemKey key) => Market.Config.Rule(key);
        public LowProfitPolicy? LowProfitPolicy => Market.Config.GetLowProfitPolicy();
        public void SetPrice(MarketItem item, uint price)
        {
            if (usesMarketQuery) Assert(Market.Data.Get(item.Key.Id)?.WorldId == Market.World);
            Assert(!Writes.Any(x => x.Slot == item.Slot));
            Writes.Add((item.Slot, price));
            WriteTimes.Add(Market.Time);
            if (!Unacknowledged.Contains(item.Slot)) Listings[item.Slot] = RequireListing(item) with { Price = price };
        }
        public void HandleRuleAction(MarketItem item, PriceDecision decision)
        {
            Dispositions.Add((item, decision));
            if (DispositionSteps != null) Queue.Prepend(DispositionSteps(item, decision));
        }
        public void CancelQuery() => Market.Data.Cancel();
        public void Log(string message) => Messages.Add(message);
        public void Dispose() => Market.Dispose();
    }

    public static void Run(Action<string, Action> check)
    {
        check("改价以重新核对后的实际收购价判断，收购 217 对目标 221 收回并继续下一件", () =>
        {
            var materia = Item(41760, 0, price: 221) with { VendorPrice = 197 };
            using var batch = new Batch(materia, Item(20, 1));
            batch.Listings[0] = materia with { VendorPrice = VendorPricing.UnitPrice(197, false, 13) };
            batch.ReplyWhenSelected(id => batch.Market.Respond(id, id == 41760 ? 222u : 800u));
            batch.Start(); batch.Run();
            Assert(!batch.Failed && batch.Completions == 1);
            Assert(batch.Dispositions.Count == 1 && batch.Dispositions[0].Item.VendorPrice == 217);
            Assert(batch.Dispositions[0].Decision.Action == RuleAction.Vendor);
            Assert(batch.Writes.Count == 1 && batch.Writes[0] == (1, 799u));
        });
        foreach (var cached in new[] { false, true })
            check($"批量改价用最近合格历史，同物品两种品质复用缓存，全部不合格才处分（{(cached ? "缓存" : "新查价")}）", () =>
            {
                using var b = new Batch(Item(10, 0) with { VendorPrice = 180 }, Item(10, 1, true) with { VendorPrice = 180 },
                    Item(11, 2) with { VendorPrice = 180 });
                if (cached)
                {
                    HistoryPricingChecks.Cache(b.Market, 10, 100, 200, 10000);
                    HistoryPricingChecks.Cache(b.Market, 11, 100, 99);
                }
                b.Market.Ipc.Search.Calls.Clear(); b.Market.Ipc.Open.Calls.Clear();
                b.ReplyWhenSelected(id => HistoryPricingChecks.Reply(b.Market, id, id == 10 ? [100, 200, 10000] : [100, 99]));
                var requests = b.Market.Native.NativeRequests;
                b.Start(); b.Run();
                Assert(!b.Failed && b.Completions == 1 && b.Writes.SequenceEqual([(0, 299u), (1, 299u)]));
                Assert(b.Dispositions.Count == 1 && b.Dispositions[0].Item.Key.Id == 11 && b.Dispositions[0].Decision.LowProfit?.UnitPrice == 199);
                Assert(b.Messages.Count(x => x.Contains("首条符合条件：200 → 299")) == 1);
                Assert(b.Market.Native.NativeRequests == requests + (cached ? 0 : 2));
                if (cached) Assert(b.Market.Ipc.Search.Calls.Count == 0 && b.Market.Ipc.Open.Calls.Count == 0);
            });
        foreach (var cached in new[] { false, true })
            check($"水晶批量改价忽略低利润及价格保护，后续普通物品继续委托出售（{(cached ? "缓存" : "新查价")}）", () =>
            {
                var crystal = Item(2, 0) with { IsCrystal = true, Quantity = 3000 };
                using var b = new Batch(crystal, Item(5000, 1));
                b.Market.Config.Rule(crystal.Key).Minimum = 100;
                if (cached)
                {
                    CacheSaleChecks.Cache(b.Market, 2, 10); CacheSaleChecks.Cache(b.Market, 5000, 10);
                    b.Market.Ipc.Search.Calls.Clear();
                }
                b.ReplyWhenSelected(id => b.Market.Respond(id, 10));
                var requests = b.Market.Native.NativeRequests;
                b.Start(); b.Run();
                Assert(!b.Failed && b.Completions == 1 && b.Writes.SequenceEqual([(0, 9u)]));
                Assert(b.Dispositions.Count == 1 && b.Dispositions[0].Item.Key.Id == 5000 && b.Dispositions[0].Decision.Action == RuleAction.Vendor);
                Assert(b.Market.Native.NativeRequests == requests + (cached ? 0 : 2));
                if (cached) Assert(b.Market.Ipc.Search.Calls.Count == 0);
            });
        check("水晶已是目标低价时保留市场商品，继续下一件", () =>
        {
            using var b = new Batch(Item(2, 0, price: 1) with { IsCrystal = true }, Item(5000, 1));
            b.ReplyWhenSelected(id => b.Market.Respond(id, id == 2 ? 1u : 800u));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Dispositions.Count == 0 && b.Listings[0].Price == 1 && b.Writes.SequenceEqual([(1, 799u)]));
        });
        check("水晶手动改低价走市场写价，不触发税后处分", () =>
        {
            using var b = new Batch(Item(2, 0) with { IsCrystal = true });
            b.Market.Config.Rule(new(2, false)).Minimum = 100;
            b.Start(1); b.Run();
            Assert(!b.Failed && b.Dispositions.Count == 0 && b.Writes.SequenceEqual([(0, 1u)]));
            Assert(b.Market.Native.NativeRequests == 0);
        });
        check("无在售时按最近成交改价，后续同物品 NQ/HQ 共用该缓存再继续下一件", () =>
        {
            using var b = new Batch(Item(10, 0), Item(10, 1, true), Item(11, 2));
            b.ReplyWhenSelected(id =>
            {
                if (id == 10)
                {
                    b.Market.RespondEmpty(id, history: false);
                    var now = DateTime.UtcNow;
                    b.Market.Packets.HistoryRows(id, new(false, 800, false, now.AddDays(-1)), new(true, 12345, false, now));
                }
                else b.Market.Respond(id, 800, history: false);
            });
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(0, 19999u), (1, 19999u), (2, 799u)]));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([10u, 11u]) && b.Market.Native.NativeRequests == 2);
            Assert(b.Messages.Count(x => x.Contains("最近成交单价")) == 1);
        });
        check("历史回退缺少回包时跳过当前件并继续，不能用零价出售", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.Market.Native.RequestResult = () =>
            {
                if (b.Market.Native.ItemId == 10) b.Market.RespondEmpty(10, history: false);
                return true;
            };
            b.ReplyWhenSelected(id => { if (id == 11) b.Market.Respond(id, 800, history: false); });
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(1, 799u)]) && b.Dispositions.Count == 0);
            Assert(b.Messages.Any(x => x.Contains("未收到本服成交历史")));
        });
        check("跨服后批量改价不会因原服低价缓存直接委托出售", () =>
        {
            using var b = new Batch(Item(10, 0));
            CacheSaleChecks.Cache(b.Market, 10, 12); b.Market.World = 200;
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800, history: false));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Dispositions.Count == 0 && b.Writes.SequenceEqual([(0, 799u)]));
            Assert(b.Market.Native.NativeRequests == 2 && b.Market.Data.Get(10)?.WorldId == 200);
        });
        check("在售商品缓存满足出售条件时不切换 DR、不查价、不写价", () =>
        {
            using var b = new Batch(Item(10, 0));
            CacheSaleChecks.Cache(b.Market, 10, 12);
            CacheSaleChecks.Cache(b.Market, 11, 800);
            Assert(b.Market.Data.NeedsBoardSearch(10));
            b.Market.Ipc.Search.Calls.Clear(); b.Market.Ipc.Open.Calls.Clear();
            var requests = b.Market.Native.NativeRequests; var started = b.Market.Time;
            b.Start(); b.Run();
            Assert(!b.Failed && b.Dispositions.Count == 1 && b.Dispositions[0].Decision.Action == RuleAction.Vendor);
            Assert(b.Writes.Count == 0 && b.Market.Ipc.Search.Calls.Count == 0 && b.Market.Ipc.Open.Calls.Count == 0);
            Assert(b.Market.Native.NativeRequests == requests && b.Market.Time - started < 1000);
        });
        check("缓存直售等待结果后才查询下一件，保持游戏出售顺序", () =>
        {
            using var b = new Batch(Item(10, 7), Item(11, 0));
            CacheSaleChecks.Cache(b.Market, 10, 12);
            b.Market.Ipc.Search.Calls.Clear();
            var completed = false;
            b.DispositionSteps = (item, _) => [new("等待缓存直售结果", () =>
            {
                Assert(b.Market.Ipc.Search.Calls.Count == 0 && b.Writes.Count == 0);
                if (b.Market.Time < 4000) return false;
                completed = true; b.Listings.Remove(item.Slot); return true;
            })];
            b.ReplyWhenSelected(id => { Assert(completed && id == 11); b.Market.Respond(id, 800); });
            b.Start(); b.Run();
            Assert(!b.Failed && completed && b.Writes.SequenceEqual([(0, 799u)]) && b.Market.Ipc.Search.Calls.SequenceEqual([11u]));
        });
        check("过期低价缓存不用于直接出售，新行情高价时正常改价", () =>
        {
            using var b = new Batch(Item(10, 0));
            CacheSaleChecks.Cache(b.Market, 10, 12); b.Market.UtcNow = b.Market.UtcNow.AddMinutes(10);
            b.Market.Ipc.Search.Calls.Clear();
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Dispositions.Count == 0 && b.Writes.SequenceEqual([(0, 799u)]));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([10u]));
        });
        check("正常改价也复用缓存，不因 DR 选中其他物品而重查", () =>
        {
            using var b = new Batch(Item(10, 0));
            CacheSaleChecks.Cache(b.Market, 10, 800); CacheSaleChecks.Cache(b.Market, 11, 900);
            b.Market.Ipc.Search.Calls.Clear();
            b.ReplyWhenSelected(id => b.Market.Respond(id, 700));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Dispositions.Count == 0 && b.Writes.SequenceEqual([(0, 799u)]));
            Assert(b.Market.Ipc.Search.Calls.Count == 0);
        });
        check("手动指定高价不会被缓存中的低价直接出售条件覆盖", () =>
        {
            using var b = new Batch(Item(10, 0)); CacheSaleChecks.Cache(b.Market, 10, 12);
            b.Market.Ipc.Search.Calls.Clear();
            b.Start(800); b.Run();
            Assert(!b.Failed && b.Dispositions.Count == 0 && b.Writes.SequenceEqual([(0, 800u)]));
            Assert(b.Market.Ipc.Search.Calls.Count == 0);
        });
        check("低差额在售商品不写价，等待收回出售步骤完成后继续下一件", () =>
        {
            using var b = new Batch(Item(10, 7, price: 11), Item(11, 0));
            var completed = false;
            b.ReplyWhenSelected(id => b.Market.Respond(id, id == 10 ? 12u : 800u));
            b.DispositionSteps = (item, decision) => [new("模拟等待收回出售回执", () =>
            {
                Assert(b.Writes.Count == 0 && !b.FirstListingChecks.ContainsKey(0));
                if (b.Market.Time < 4000) return false;
                completed = true; b.Listings.Remove(item.Slot); return true;
            })];
            b.Start(); b.Run();
            Assert(!b.Failed && completed && b.Dispositions.Count == 1);
            Assert(b.Dispositions[0].Item.Slot == 7 && b.Dispositions[0].Decision.Action == RuleAction.Vendor);
            Assert(b.Writes.SequenceEqual([(0, 799u)]) && b.Market.Ipc.Search.Calls.SequenceEqual([10u, 11u]));
        });
        check("低差额按单价决定，与在售数量 1、99、3000 无关", () =>
        {
            using var b = new Batch(Item(10, 0) with { Quantity = 1 }, Item(10, 1) with { Quantity = 99 }, Item(10, 2) with { Quantity = 3000 });
            b.ReplyWhenSelected(id => b.Market.Respond(id, 12));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.Count == 0 && b.Dispositions.Count == 3);
            Assert(b.Dispositions.All(x => x.Decision.Action == RuleAction.Vendor && x.Decision.LowProfit?.AfterTaxUnitPrice == 10.45m));
            Assert(b.Dispositions.Select(x => x.Item.Quantity).SequenceEqual([1, 99, 3000]));
        });
        check("不可出售的低差额物品走收回保留，后面的正常物品继续改价", () =>
        {
            using var b = new Batch(Item(10, 0) with { VendorPrice = 0 }, Item(11, 1));
            b.ReplyWhenSelected(id => b.Market.Respond(id, id == 10 ? 11u : 800u));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Dispositions.Count == 1 && b.Dispositions[0].Decision.Action == RuleAction.ReturnToPlayer);
            Assert(b.Writes.SequenceEqual([(1, 799u)]));
        });
        check("收回出售失败时不改下一件，不把失败当作普通查价跳过", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.ReplyWhenSelected(id => b.Market.Respond(id, 12));
            b.DispositionSteps = (_, _) => [new("系统出售回执失败", () => throw new InvalidOperationException("出售失败"))];
            b.Start(); b.Run();
            Assert(b.Failed && b.Writes.Count == 0 && b.Dispositions.Count == 1 && b.Completions == 0);
            Assert(!b.FirstListingChecks.ContainsKey(1));
        });
        check("关闭低差额功能后低价商品仍按原规则改价", () =>
        {
            using var b = new Batch(Item(10, 0)); b.Market.Config.AutoVendorLowProfit = false;
            b.ReplyWhenSelected(id => b.Market.Respond(id, 12));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Dispositions.Count == 0 && b.Writes.SequenceEqual([(0, 11u)]));
        });
        check("游戏显示顺序贯穿 DR 查询及逐槽改价，中途重排也不重复或漏改", () =>
        {
            MarketItem[] inventory = [Item(10, 0), Item(11, 2), Item(10, 7, true), Item(12, 19)];
            AgentRetainer.SellListEntry[] rows = [NativeRetainerOrderChecks.Row(inventory[3]), NativeRetainerOrderChecks.Row(inventory[2]),
                NativeRetainerOrderChecks.Row(inventory[0]), NativeRetainerOrderChecks.Row(inventory[1])];
            Assert(NativeRetainerListingOrder.TryOrder(inventory, rows, rows.Length, out var ordered));
            using var b = new Batch(ordered);
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800 + id));
            b.AfterTick = () => { if (b.Writes.Count == 1) Array.Reverse(rows); };
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(19, 811u), (7, 809u), (0, 809u), (2, 810u)]));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([12u, 10u, 11u]));
            Assert(b.Messages.Count == 3);
        });
        check("游戏第一行无在售时继续第二行，不跳回内部最低槽位", () =>
        {
            MarketItem[] inventory = [Item(10, 0), Item(11, 2), Item(12, 19)];
            AgentRetainer.SellListEntry[] rows = [NativeRetainerOrderChecks.Row(inventory[2]), NativeRetainerOrderChecks.Row(inventory[1]),
                NativeRetainerOrderChecks.Row(inventory[0])];
            Assert(NativeRetainerListingOrder.TryOrder(inventory, rows, rows.Length, out var ordered));
            using var b = new Batch(ordered);
            b.ReplyWhenSelected(id => { if (id == 12) b.Market.RespondEmpty(id); else b.Market.Respond(id, 800 + id); });
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(2, 810u), (0, 809u)]));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([12u, 11u, 10u]));
        });
        check("截图原生标志贯穿逐件改价：1498 降回 799，已有 799 保持并继续下一件", () =>
        {
            using var b = new Batch(Item(27768, 0, price: 1498), Item(27768, 1, true, price: 799), Item(11, 2));
            b.ReplyWhenSelected(id =>
            {
                if (id == 27768)
                    b.Market.Native.State = new(id, 10, true,
                        [NativeListingChecks.Listing(800, true), NativeListingChecks.Listing(1499, false), NativeListingChecks.Listing(1500, false)]);
                else b.Market.Respond(id, 500);
            });
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(0, 799u), (2, 499u)]));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([27768u, 11u]));
        });
        check("逐件改价：第一件无在售时跳过，第二件在 DR 查价并改价", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.ReplyWhenSelected(id => { if (id == 10) b.Market.RespondEmpty(10); else b.Market.Respond(id, 800, history: false); });
            b.Start(); b.Run();
            Assert(!b.Failed && b.Completions == 1);
            Assert(b.Writes.SequenceEqual([(1, 799u)]));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([10u, 11u]));
            Assert(b.Messages.Any(x => x.Contains("没有可用在售报价")));
        });
        check("未收到完整行情跳过当前件，继续剩余物品和下一雇员任务", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            var nextRetainer = false;
            b.ReplyWhenSelected(id => { if (id == 11) b.Market.Respond(id, 900, history: false); });
            b.Start(null, new WorkStep("下一个雇员", () => { nextRetainer = true; return true; })); b.Run();
            Assert(!b.Failed && nextRetainer && b.Completions == 1);
            Assert(b.Writes.SequenceEqual([(1, 899u)]));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([10u, 11u]));
            Assert(b.Messages.Any(x => x.Contains("未收到物品 10 的完整本服行情") && x.Contains("继续下一件")));
        });
        check("本服在售回包无需等待历史即可连续改价", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1), Item(12, 2));
            b.Market.Config.UseHistory = true;
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800 + id, history: false));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(0, 809u), (1, 810u), (2, 811u)]));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([10u, 11u, 12u]));
        });
        check("DR 已有本服价格但无插件通知：连续两件分别定位并按 NQ/HQ 最低价减 1", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1, true));
            b.ReplyWhenSelected(id => b.Market.Native.State = new(id, 10, true,
                [new(id, false, 900 + id, 1, 90, false), new(id, true, 500 + id, 1, 91, false)]));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Completions == 1 && b.Writes.SequenceEqual([(0, 509u), (1, 510u)]));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([10u, 11u]));
            Assert(b.Market.Native.NativeRequests == 2 && !b.Messages.Any(x => x.Contains("跳过")));
        });
        check("逐件复现截图：游戏计数为十，七条和四条在售都正常写价并切换 DR", () =>
        {
            using var b = new Batch(Item(24260, 0), Item(27771, 1, true));
            b.ReplyWhenSelected(id => b.Market.Native.State = new(id, 10, true,
                Enumerable.Range(0, id == 24260 ? 7 : 4).Select(i => new MarketOffer(id, i % 2 == 0,
                    (id == 24260 ? 120u : 445u) + (uint)(i * 100), 1, (ulong)(90 + i), false)).ToArray()));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Completions == 1 && b.Writes.SequenceEqual([(0, 119u), (1, 444u)]));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([24260u, 27771u]) && b.Market.Native.NativeRequests == 2);
        });
        check("DR 请求被服务器拒绝时跳过而不判定无在售，并继续读取下一件原生报价", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.Market.Native.RequestResult = () =>
            {
                if (b.Market.Native.ItemId == 10) b.Market.RespondEmpty(10, errorCode: 21);
                return true;
            };
            b.ReplyWhenSelected(id =>
            {
                if (id == 11) b.Market.Native.State = new(id, 1, true, [new(id, false, 800, 1, 90, false)]);
            });
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(1, 799u)]));
            Assert(b.Messages.Any(x => x.Contains("未收到物品 10 的完整本服行情")));
            Assert(!b.Messages.Any(x => x.Contains("没有可用在售报价")));
        });
        check("同一物品 NQ/HQ 连续逐件修改且共用 DR 行情", () =>
        {
            using var b = new Batch(Item(10, 0), Item(10, 1, true));
            b.ReplyWhenSelected(id =>
            {
                b.Market.Native.State = new(id, 2, true, [new(id, false, 900, 1, 90, false), new(id, true, 500, 1, 91, false)]);
                b.Market.Packets.Offers(id);
            });
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(0, 499u), (1, 499u)]));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([10u]));
            Assert(b.Messages.Count == 1 && b.Messages[0].Contains("499"));
        });
        check("非相邻同物品即使原价或品质不同，相同目标价也仅提示一次", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1), Item(10, 2, true, 1200));
            b.ReplyWhenSelected(id => b.Market.Respond(id, id == 10 ? 800u : 900u));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(0, 799u), (1, 899u), (2, 799u)]));
            Assert(b.Messages.Count == 2 && b.Messages.Count(x => x.StartsWith("物品10")) == 1);
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([10u, 11u]));
        });
        check("同物品重复跳过合并提示，另一种处理原因仍单独提示", () =>
        {
            using var b = new Batch(Item(10, 0, price: 799), Item(10, 1, price: 799), Item(10, 2, true, 799));
            b.Market.Config.Rule(new(10, true)).Enabled = false;
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.Count == 0 && b.Messages.Count == 2);
            Assert(b.Messages.All(x => x.StartsWith("跳过")));
        });
        check("同物品目标价实际变化时重新提示，不能隐藏新的改价结果", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1), Item(10, 2));
            b.Market.Config.CacheMinutes = 0;
            var sameItemQueries = 0;
            b.ReplyWhenSelected(id => b.Market.Respond(id, id == 10 && ++sameItemQueries > 1 ? 500u : 800u));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(0, 799u), (1, 799u), (2, 499u)]));
            Assert(b.Messages.Count(x => x.StartsWith("物品10")) == 2);
        });
        check("同物品首次改价成功后另一槽未确认，仍保留警告并继续下一件", () =>
        {
            using var b = new Batch(Item(10, 0), Item(10, 1), Item(11, 2));
            b.Unacknowledged.Add(1);
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.Count == 3);
            Assert(b.Messages.Count(x => x.StartsWith("物品10") && x.Contains("→")) == 1);
            Assert(b.Messages.Count(x => x.Contains("未收到报价更新确认")) == 1);
        });
        check("重复提示仅限当前批次，下一批相同结果仍正常提示", () =>
        {
            using var b = new Batch(Item(10, 0), Item(10, 1));
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800));
            b.Start(); b.Run();
            b.Writes.Clear();
            b.Listings[0] = Item(10, 0); b.Listings[1] = Item(10, 1);
            b.Start(); b.Run();
            Assert(!b.Failed && b.Completions == 2 && b.Writes.Count == 2 && b.Messages.Count == 2);
        });
        check("手动同类改价无需查询且每个槽位写入，相同目标只提示一次", () =>
        {
            using var b = new Batch(Item(10, 0), Item(10, 1, true, 1200));
            b.Start(600); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(0, 600u), (1, 600u)]));
            Assert(b.Market.Ipc.Search.Calls.Count == 0 && b.Messages.Count == 1 && b.Messages[0].Contains("手动价格"));
        });
        check("观察到报价确认的同一帧处理下一件，同物品缓存命中立即写价", () =>
        {
            using var b = new Batch(Item(10, 0), Item(10, 1)) { FrameMs = 16, QueueIntervalMs = 350 };
            b.Unacknowledged.Add(0);
            long acknowledgedAt = -1;
            b.AfterTick = () =>
            {
                if (acknowledgedAt >= 0 || b.Writes.Count == 0) return;
                Assert(b.Writes.Count == 1 && !b.FirstListingChecks.ContainsKey(1));
                if (b.Market.Time < b.WriteTimes[0] + 160) return;
                b.Listings[0] = b.Listings[0] with { Price = 799 };
                acknowledgedAt = b.Market.Time;
            };
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(0, 799u), (1, 799u)]));
            Assert(acknowledgedAt >= 0 && b.FirstListingChecks[1] == acknowledgedAt + b.FrameMs);
            Assert(b.WriteTimes[1] == acknowledgedAt + b.FrameMs);
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([10u]) && b.Messages.Count == 1);
        });
        check("20 件不同物品以 2 秒间隔查价，首尾请求间隔为 38 秒", () =>
        {
            using var b = new Batch(Enumerable.Range(0, 20).Select(i => Item((uint)(10 + i), (ushort)i)).ToArray())
                { FrameMs = 10, QueueIntervalMs = 350 };
            var queryTimes = new List<long>();
            b.ReplyWhenSelected(id => { queryTimes.Add(b.Market.Time); b.Market.Respond(id, 800); });
            b.Start(); b.Run();
            Assert(!b.Failed && b.Completions == 1 && b.Writes.Count == 20);
            Assert(queryTimes.SequenceEqual(Enumerable.Range(0, 20).Select(i => (long)i * 2000)));
        });
        check("20 个同物品堆叠复用行情，每帧至多提交一笔改价", () =>
        {
            using var b = new Batch(Enumerable.Range(0, 20).Select(i => Item(10, (ushort)i, i % 2 == 1)).ToArray())
                { FrameMs = 16, QueueIntervalMs = 350 };
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800));
            b.Start(); b.Run();
            Assert(!b.Failed && b.Completions == 1 && b.Writes.Count == 20);
            Assert(b.WriteTimes.Zip(b.WriteTimes.Skip(1)).All(pair => pair.Second - pair.First == b.FrameMs));
            Assert(b.Market.Ipc.Search.Calls.SequenceEqual([10u]) && b.Messages.Count == 1);
        });
        check("缓存可用且价格立即确认时，停止仍能阻止下一槽位写入", () =>
        {
            using var b = new Batch(Item(10, 0), Item(10, 1)) { FrameMs = 16 };
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800));
            b.AfterTick = () => { if (b.Writes.Count > 0) { b.Queue.Cancel(); b.Market.Data.Cancel(); } };
            b.Start(); b.Run();
            Assert(b.Writes.SequenceEqual([(0, 799u)]) && !b.FirstListingChecks.ContainsKey(1));
        });
        check("快速切换不同物品仍遵守服务器查价间隔，间隔结束即请求", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1)) { FrameMs = 16, QueueIntervalMs = 350 };
            var queryTimes = new List<long>();
            b.ReplyWhenSelected(id => { queryTimes.Add(b.Market.Time); b.Market.Respond(id, 800); });
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.Count == 2 && queryTimes.Count == 2);
            Assert(queryTimes[1] - queryTimes[0] >= b.Market.Config.SearchIntervalMs);
            Assert(queryTimes[1] - queryTimes[0] < b.Market.Config.SearchIntervalMs + b.FrameMs);
        });
        check("第一件报价未确认时不并行处理下一件且超时后继续", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.Unacknowledged.Add(0);
            long firstWriteTime = -1;
            long secondQueryTime = -1;
            b.AfterTick = () => { if (firstWriteTime < 0 && b.Writes.Count > 0) firstWriteTime = b.Market.Time; };
            b.ReplyWhenSelected(id => { if (id == 11) secondQueryTime = b.Market.Time; b.Market.Respond(id, 800, history: false); });
            b.Start(); b.Run();
            Assert(!b.Failed && b.Writes.SequenceEqual([(0, 799u), (1, 799u)]));
            Assert(secondQueryTime >= firstWriteTime + 5000);
            Assert(b.Messages.Any(x => x.Contains("未收到报价更新确认")));
            Assert(!b.Messages.Any(x => x.Contains("物品10：1,000 →")));
        });
        check("查价失败跳过时不能误用该物品的旧缓存", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.Market.Data.Request(10); b.Market.Respond(10, 1); b.Market.Time = 600; b.Market.Data.Finish(10);
            b.Market.Native.State = new(99, 0, true, []);
            b.ReplyWhenSelected(id => { if (id == 11) b.Market.Respond(id, 800, history: false); });
            b.Start(); b.Run(); Assert(!b.Failed && b.Writes.SequenceEqual([(1, 799u)]));
        });
        check("价格已经相同或最低价为 1 都不会阻断后续改价", () =>
        {
            using var b = new Batch(Item(10, 0, price: 799), Item(11, 1), Item(12, 2));
            b.ReplyWhenSelected(id => b.Market.Respond(id, id == 11 ? 1u : 800u, history: false));
            b.Start(); b.Run(); Assert(!b.Failed && b.Writes.SequenceEqual([(2, 799u)]));
        });
        check("排除自己后无报价使用成交价并继续下一件", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.ReplyWhenSelected(id =>
            {
                b.Market.Respond(id, 800);
                if (id == 10) b.Market.Native.State = new(id, 1, true, [new(id, false, 800, 1, 1, false)]);
            });
            b.Start(); b.Run(); Assert(!b.Failed && b.Writes.SequenceEqual([(0, 999u), (1, 799u)]));
        });
        check("逐件流程尊重停止命令，取消后不再查询或写下一件", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800, history: false));
            b.AfterTick = () => { if (b.Writes.Count > 0) { b.Queue.Cancel(); b.Market.Data.Cancel(); } };
            b.Start(); b.Run(); Assert(b.Writes.Count == 1 && b.Market.Ipc.Search.Calls.SequenceEqual([10u]));
        });
        check("雇员或槽位变化仍停止整批，不能作为查价失败跳过", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.ReplyWhenSelected(id => { b.Market.Respond(id); b.Valid = false; });
            b.Start(); b.Run(); Assert(b.Failed && b.Writes.Count == 0 && b.Market.Ipc.Search.Calls.SequenceEqual([10u]));
        });
        check("等待报价确认时雇员变化不会误判为可跳过超时", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.Unacknowledged.Add(0);
            b.ReplyWhenSelected(id => b.Market.Respond(id, history: false));
            b.AfterTick = () => { if (b.Writes.Count > 0) b.Valid = false; };
            b.Start(); b.Run(); Assert(b.Failed && b.Writes.Count == 1 && b.Market.Ipc.Search.Calls.SequenceEqual([10u]));
        });
        check("所有物品无在售时正常完成一次而非停止报错", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.ReplyWhenSelected(id => b.Market.RespondEmpty(id));
            b.Start(); b.Run(); Assert(!b.Failed && b.Completions == 1 && b.Writes.Count == 0);
        });
        check("请求阶段超时仅跳过当前件，保留后续步骤", () =>
        {
            using var b = new Batch(Item(10, 0), Item(11, 1));
            b.Market.Native.Available = false;
            b.AfterTick = () => { if (b.Messages.Any(x => x.Contains("等待超时"))) b.Market.Native.Available = true; };
            b.ReplyWhenSelected(id => b.Market.Respond(id, 800, history: false));
            b.Start(); b.Run(); Assert(!b.Failed && b.Writes.SequenceEqual([(1, 799u)]));
        });
        check("队列恢复处理抛出状态异常时终止后续写入", () =>
        {
            var queue = new WorkQueue(() => 0) { IntervalMs = 0 }; var wrote = false; var failed = false;
            queue.Failed += _ => failed = true;
            queue.Add(new("request", () => throw new MarketQueryException("missing"), Recover: _ => throw new InvalidOperationException("retainer changed")),
                new("write", () => { wrote = true; return true; }));
            queue.Tick(); queue.Tick(); Assert(failed && !wrote && !queue.Busy);
        });
        check("恢复回调取消并启动新任务时不恢复旧队列", () =>
        {
            var queue = new WorkQueue(() => 0) { IntervalMs = 0 }; var result = "";
            queue.Add(new("old", () => throw new MarketQueryException("missing"), Recover: _ =>
            {
                queue.Cancel(); queue.Add(new WorkStep("new", () => { result += "N"; return true; })); return true;
            }, ContinueImmediately: true), new("old next", () => { result += "O"; return true; }));
            queue.Tick(); queue.Tick(); Assert(result == "N");
        });
    }
}
