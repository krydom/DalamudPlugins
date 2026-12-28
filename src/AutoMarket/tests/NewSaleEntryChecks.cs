using AutoMarket;
using AutoMarket.Core;
using AutoMarket.Game;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

internal static class NewSaleEntryChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static BagItem Item(InventoryType container = InventoryType.Inventory1, ushort slot = 13) =>
        new((uint)container, slot, new(47892, false), "出售物品", 109, 1, true);
    private static Func<InventoryType, ushort, BagItem?> Slots(params BagItem[] items) =>
        (container, slot) => items.FirstOrDefault(x => x.Container == (uint)container && x.Slot == slot);
    private static IEnumerable<BagItem> SourceBags(BagItem source, params BagItem[] all) =>
        NativeInventorySources.ForSaleSource((InventoryType)source.Container)
            .SelectMany(type => all.Where(x => x.Container == (uint)type));
    private static BagItem[] SaleSources() => [Item(),
        Item(InventoryType.ArmoryHead, 5) with { Key = new(47891, false), Quantity = 1 },
        Item(InventoryType.ArmoryBody, 13) with { Quantity = 1 },
        Item(InventoryType.ArmoryRings, 18) with { Quantity = 1 }];

    public static unsafe void Run(Action<string, Action> check)
    {
        check("复现背包槽位被按 int 比较而漏识别：保留真实 ushort 后能找到物品", () =>
        {
            var item = Item();
            AgentRetainer agent = new() { SellItemInventoryType = InventoryType.Inventory1, SellItemInventorySlot = 0x0001000D };
            Assert(item.Slot != agent.SellItemInventorySlot); // The previous matching expression fails.
            Assert(NativeSaleDialog.SourceSlot(&agent) == 13);
            Assert(NativeSaleDialog.ReadNewItem(&agent, Slots(item)) == item);
        });
        check("真实 FFCS 槽位的相邻两个字节不参与匹配，玩家雇员和水晶背包均适用", () =>
        {
            foreach (var container in new[] { InventoryType.Inventory1, InventoryType.Inventory4,
                InventoryType.RetainerPage1, InventoryType.RetainerPage7, InventoryType.Crystals, InventoryType.RetainerCrystals,
                InventoryType.ArmoryHead, InventoryType.ArmoryBody })
                foreach (var high in new uint[] { 0, 1, 0x8000, 0xffff })
                    foreach (var slot in new ushort[] { 0, 13, 34 })
                    {
                        var item = Item(container, slot);
                        AgentRetainer agent = new() { SellItemInventoryType = container,
                            SellItemInventorySlot = unchecked((int)((high << 16) | slot)) };
                        Assert(NativeSaleDialog.SourceSlot(&agent) == slot);
                        Assert(NativeSaleDialog.ReadNewItem(&agent, Slots(item)) == item);
                    }
        });
        check("槽位修复仍区分背包类型，市场商品不能被当作新上架来源", () =>
        {
            var item = Item();
            AgentRetainer agent = new() { SellItemInventoryType = InventoryType.Inventory2, SellItemInventorySlot = 0x0001000D };
            Assert(NativeSaleDialog.ReadNewItem(&agent, Slots(item)) == null);
            agent.SellItemInventoryType = InventoryType.RetainerMarket;
            Assert(NativeSaleDialog.ReadNewItem(&agent, (_, _) => throw new Exception("Unexpected market source read")) == null);
            Assert(NativeSaleDialog.ReadNewItem(null, (_, _) => throw new Exception("Unexpected null source read")) == null);
        });
        check("真实日志中的兵装库头部 3201:5、身体 3202:13 直接读取对应槽位，出售数量为 1", () =>
        {
            foreach (var item in SaleSources().Skip(1))
            {
                var type = (InventoryType)item.Container;
                AgentRetainer agent = new() { SellItemInventoryType = type, SellItemInventorySlot = item.Slot };
                var player = item with { Container = (uint)InventoryType.Inventory1, Quantity = 99 };
                var retainer = item with { Container = (uint)InventoryType.RetainerPage1, Quantity = 99 };
                BagItem[] inventory = [item, player, retainer];
                var oldContainers = NativeInventorySources.Bags(!NativeInventorySources.Bags().Contains(type));
                Assert(!oldContainers.Contains(type)); // This is the actual 1.0.15 failure, with no high slot bits.
                var reads = 0;
                var actual = NativeSaleDialog.ReadNewItem(&agent, (container, slot) =>
                {
                    reads++; Assert(container == type && slot == item.Slot);
                    return Slots(inventory)(container, slot);
                });
                Assert(actual == item && reads == 1);
                Assert(InventoryPlanner.ListQuantity(new(), item, SourceBags(item, inventory)) == 1);
            }
        });
        check("直接读取仍拒绝空槽位、容器或槽位不匹配，不借用其他背包同位置的物品", () =>
        {
            var item = SaleSources()[1];
            AgentRetainer agent = new() { SellItemInventoryType = InventoryType.ArmoryHead, SellItemInventorySlot = 5 };
            foreach (var wrong in new BagItem?[] { null, item with { Quantity = 0 },
                item with { Container = (uint)InventoryType.RetainerPage1 }, item with { Slot = 6 } })
                Assert(NativeSaleDialog.ReadNewItem(&agent, (_, _) => wrong) == null);
        });
        check("出售数量包含所选兵装库及玩家背包，保留数量不借用雇员或其他兵装栏库存", () =>
        {
            var source = SaleSources()[1];
            var backpack = source with { Container = (uint)InventoryType.Inventory1, Quantity = 2 };
            var other = source with { Container = (uint)InventoryType.ArmoryBody, Quantity = 10 };
            var retainer = source with { Container = (uint)InventoryType.RetainerPage1, Quantity = 99 };
            var bags = SourceBags(source, source, backpack, other, retainer).ToArray();
            Assert(bags.Length == 2 && bags.Contains(source) && bags.Contains(backpack));
            Assert(InventoryPlanner.ListQuantity(new() { KeepQuantity = 2 }, source, bags) == 1);
            Assert(InventoryPlanner.ListQuantity(new() { KeepQuantity = 3 }, source, bags) == 0);
            Assert(InventoryPlanner.ListQuantity(new() { KeepQuantity = 1 }, source, SourceBags(source, source, retainer)) == 0);
        });
        check("所有兵装库容器均计入其自身来源，批量自动上架仍只扫描原有背包范围", () =>
        {
            foreach (var type in Enum.GetValues<InventoryType>().Where(x => x.ToString().StartsWith("Armory")))
            {
                var sources = NativeInventorySources.ForSaleSource(type);
                Assert(sources.Count(x => x == type) == 1 && sources.Distinct().Count() == sources.Count);
                Assert(!sources.Intersect(NativeInventorySources.Bags(true)).Any());
                Assert(!NativeInventorySources.Bags().Contains(type) && !NativeInventorySources.Bags(true).Contains(type));
            }
            Assert(NativeInventorySources.ForSaleSource(InventoryType.RetainerMarket).Count == 0);
        });
        check("玩家与雇员原有各背包不重复计数或跨所属者计数，保留 99 和 3000 上限", () =>
        {
            foreach (var retainer in new[] { false, true })
                foreach (var type in NativeInventorySources.Bags(retainer))
                {
                    var containers = NativeInventorySources.ForSaleSource(type);
                    Assert(containers.SequenceEqual(NativeInventorySources.Bags(retainer)));
                    Assert(!containers.Intersect(NativeInventorySources.Bags(!retainer)).Any());
                    var crystal = type is InventoryType.Crystals or InventoryType.RetainerCrystals;
                    var item = Item(type) with { Quantity = crystal ? 9999 : 109, IsCrystal = crystal };
                    Assert(InventoryPlanner.ListQuantity(new(), item, SourceBags(item, item)) == (crystal ? 3000 : 99));
                }
        });
        check("背包信息暂未到达时保持等待，不创建只查价任务或提前发出完成", () =>
        {
            long time = 0; var item = Item(); var owner = new SellDialogKey(1, item.Container, item.Slot, item.Key);
            BagItem? source = null; var started = 0; var completed = 0;
            var q = new WorkQueue(() => time) { IntervalMs = 0 }; q.Completed += () => completed++;
            q.Add(NewSaleEntry.WaitForSource(owner, () => owner, () => source, _ =>
            {
                started++; q.Prepend([new("实际出售步骤", () => false)]);
            }, 3000));
            for (time = 0; time < 500; time += 16) q.Tick();
            Assert(q.Busy && started == 0 && completed == 0);
            source = item; q.Tick(); Assert(q.Busy && started == 1 && completed == 0);
            q.Tick(); Assert(started == 1); q.Cancel();
        });
        check("来源一直无法读取会明确超时停止，而非提示任务完成", () =>
        {
            long time = 0; var item = Item(); var owner = new SellDialogKey(1, item.Container, item.Slot, item.Key);
            var failed = false; var completed = false;
            var q = new WorkQueue(() => time) { IntervalMs = 0 };
            q.Failed += message => { failed = message.Contains("背包信息"); };
            q.Completed += () => completed = true;
            q.Add(NewSaleEntry.WaitForSource(owner, () => owner, () => null, _ => throw new Exception("Unexpected sale"), 100));
            q.Tick(); time = 100; q.Tick(); Assert(failed && !completed && !q.Busy);
        });
        check("等待来源时换物品、关窗或来源不匹配都停止，不能出售另一个槽位", () =>
        {
            var item = Item(); var owner = new SellDialogKey(1, item.Container, item.Slot, item.Key);
            foreach (var (dialog, source) in new (SellDialogKey?, BagItem?)[]
            {
                (null, item), (owner with { Slot = 14 }, item), (owner, item with { Slot = 14 }),
                (owner, item with { Container = 1 }), (owner, item with { Key = new(47891, false) }),
                (owner, item with { Quantity = 0 })
            })
            {
                var failed = false; var completed = false; var started = false;
                var q = new WorkQueue(() => 0) { IntervalMs = 0 };
                q.Failed += _ => failed = true; q.Completed += () => completed = true;
                q.Add(NewSaleEntry.WaitForSource(owner, () => dialog, () => source, _ => started = true, 3000));
                q.Tick(); Assert(failed && !completed && !started);
            }
        });
        foreach (var item in SaleSources())
        foreach (var fromHistory in new[] { false, true })
            check($"新出售入口贯穿查价填价和回执（{(InventoryType)item.Container}）：{(fromHistory ? "无在售成交 123456 → 129999" : "在售 45555 → 45554")}", () =>
            {
                using var f = new MarketFixture();
                var expectedQuantity = Math.Min(99, item.Quantity);
                AgentRetainer agent = new() { SellItemInventoryType = (InventoryType)item.Container, SellItemInventorySlot = item.Slot };
                var resolved = NativeSaleDialog.ReadNewItem(&agent, Slots(item)); Assert(resolved == item);
                BagItem? source = null;
                var owner = new SellDialogKey(1, item.Container, NativeSaleDialog.SourceSlot(&agent), item.Key);
                var c = new SaleConfirmation(owner, 1); var q = new WorkQueue(() => f.Time) { IntervalMs = 0 };
                var values = new SaleDialogValues(20, 1, 20, 1); var completed = 0; var started = 0; var sent = 0;
                var target = fromHistory ? 129999u : 45554u;
                var listed = new List<MarketItem>(); var remaining = item.Quantity; SaleReceipt? receipt = null;
                q.Completed += () => completed++;
                q.Failed += e => throw new Exception(e);
                q.Add(NewSaleEntry.WaitForSource(owner, () => owner, () => source, actual =>
                {
                    started++;
                    var work = f.Data.QuerySteps(actual.Key.Id, actual.Name, 30000).ToList();
                    work.Add(new("写入目标价", () =>
                    {
                        Assert(sent == 0 && completed == 0);
                        var quote = PricingEngine.Quote(f.Data.Get(actual.Key.Id)!, actual.Key, f.OwnRetainers);
                        var d = PricingEngine.DecideNewListing(new(), 20, quote, actual.VendorPrice, true, f.Config.GetLowProfitPolicy(), actual.IsCrystal);
                        var quantity = InventoryPlanner.ListQuantity(new(), actual, SourceBags(actual, item));
                        Assert(d.Price == target && quantity == expectedQuantity);
                        values = new((int)d.Price, quantity, (int)d.Price, quantity);
                        c.Applied(d.Price, quantity, f.Time);
                        receipt = new(actual, item.Quantity, quantity, d.Price, []); return true;
                    }));
                    work.Add(new("核对后确认", () =>
                    {
                        if (!c.Observe(owner, 1, values, f.Time)) return false;
                        c.Submit(owner, 1, values, () =>
                        {
                            sent++; remaining -= expectedQuantity;
                            listed.Add(new(1, 0, actual.Key, actual.Name, expectedQuantity, target, 1, 0));
                        }); return true;
                    }));
                    work.Add(new("核对上架回执", () => receipt!.Acknowledged(remaining, listed)));
                    q.Prepend(work);
                }, 30000));
                for (f.Time = 0; f.Time < 3000 && q.Busy; f.Time += 16)
                {
                    if (f.Time == 80) source = resolved;
                    if (f.Time == 160)
                    {
                        if (fromHistory) f.RespondEmpty(item.Key.Id, history: false);
                        else f.Respond(item.Key.Id, 45555, history: false);
                    }
                    if (fromHistory && f.Time == 800) f.Packets.History(item.Key.Id, 123456);
                    if (f.Data.Get(item.Key.Id) == null) Assert(!c.AllowsCallback(owner, 1, values) && completed == 0 && sent == 0);
                    q.Tick();
                }
                Assert(!q.Busy && started == 1 && sent == 1 && completed == 1);
                Assert(remaining == item.Quantity - expectedQuantity && listed.Single().Price == target && f.Native.NativeRequests == 1);
            });
        foreach (var source in SaleSources())
        check($"新出售入口命中本服低价缓存时直接排入委托出售（{(InventoryType)source.Container}），不附加查价或上架步骤", () =>
        {
            using var f = new MarketFixture(); var item = source with { VendorPrice = 100 };
            CacheSaleChecks.Cache(f, item.Key.Id, 116); var requests = f.Native.NativeRequests;
            var owner = new SellDialogKey(1, item.Container, item.Slot, item.Key);
            var vendor = 0; var completed = 0; var q = new WorkQueue(() => f.Time) { IntervalMs = 0 };
            q.Completed += () => completed++;
            q.Add(NewSaleEntry.WaitForSource(owner, () => owner, () => item, actual =>
            {
                var d = f.Data.CachedDisposition(actual.Key, actual.VendorPrice, f.OwnRetainers, actual.IsCrystal);
                Assert(d?.Action == RuleAction.Vendor);
                var quantity = InventoryPlanner.ListQuantity(new(), actual, SourceBags(actual, item));
                Assert(quantity == Math.Min(99, item.Quantity));
                q.Prepend([new("委托出售回执", () => { vendor++; return true; })]);
            }, 30000));
            q.Tick(); Assert(!q.Busy && vendor == 1 && completed == 1 && f.Native.NativeRequests == requests);
        });
    }
}
