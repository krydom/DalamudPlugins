using AutoMarket.Core;
using AutoMarket.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

internal static class SaleConfirmationChecks
{
    private static readonly SellDialogKey Owner = new(1, 0, 3, new(100, false));
    private static readonly SaleDialogValues Correct = new(799, 3000, 799, 3000);
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static void Throws(Action action)
    {
        try { action(); } catch (InvalidOperationException) { return; }
        throw new Exception("Expected refusal");
    }
    private static SaleConfirmation Ready()
    {
        var confirmation = new SaleConfirmation(Owner, 1);
        confirmation.Applied(799, 3000, 0);
        Assert(!confirmation.Observe(Owner, 1, Correct, 1));
        Assert(confirmation.Observe(Owner, 1, Correct, 2));
        return confirmation;
    }

    public static unsafe void Run(Action<string, Action> check)
    {
        check("复现 109 个黑星石原石：以 99 个核对并确认，剩余 10 个时正确完成", () =>
        {
            BagItem item = new(0, 3, new(44006, false), "黑星石原石", 109, 1, true);
            var owner = new SellDialogKey(1, item.Container, item.Slot, item.Key);
            var quantity = InventoryPlanner.ListQuantity(new(), item, [item]);
            Assert(quantity == 99);
            var c = new SaleConfirmation(owner, 1); c.Applied(86, quantity, 0);
            var values = new SaleDialogValues(86, 99, 86, 99);
            Assert(!c.Observe(owner, 1, values, 1)); Assert(c.Observe(owner, 1, values, 2));
            var sent = false; c.Submit(owner, 1, values, () => sent = true); Assert(sent);
            var receipt = new SaleReceipt(item, 109, quantity, 86, []);
            Assert(receipt.Acknowledged(10, [new(1, 0, item.Key, item.Name, 99, 86, 1, 0)]));
            Assert(!receipt.Acknowledged(0, [new(1, 0, item.Key, item.Name, 99, 86, 1, 0)]));
        });
        check("数量达到 99 也必须等待正确单价写入，不能以旧价提前出售", () =>
        {
            var c = new SaleConfirmation(Owner, 1); c.Applied(86, 99, 0);
            foreach (var values in new[] { new SaleDialogValues(1, 99, 86, 99), new SaleDialogValues(86, 99, 1, 99) })
            {
                Assert(!c.Observe(Owner, 1, values, 1)); Assert(!c.Observe(Owner, 1, values, 2));
                Throws(() => c.Submit(Owner, 1, values, () => throw new Exception("Must not sell at old price")));
            }
        });
        check("查价或填价尚未完成，即使窗口残留目标值也不能提前出售", () =>
        {
            var c = new SaleConfirmation(Owner, 1); var sends = 0;
            Assert(!c.Observe(Owner, 1, Correct, 1) && !c.Observe(Owner, 1, Correct, 2));
            Throws(() => c.Submit(Owner, 1, Correct, () => sends++));
            Assert(!c.AllowsCallback(Owner, 1, Correct) && sends == 0);
        });
        check("填价后需跨两帧核对，同一帧多次读取不会提前确认", () =>
        {
            var c = new SaleConfirmation(Owner, 1); c.Applied(799, 3000, 10);
            for (var i = 0; i < 5; i++) Assert(!c.Observe(Owner, 1, Correct, 10));
            Assert(!c.Observe(Owner, 1, Correct, 11));
            Assert(!c.Observe(Owner, 1, Correct, 11));
            Assert(c.Observe(Owner, 1, Correct, 12));
        });
        check("内部单价已更新但输入框仍为旧价时绝不提交", () =>
        {
            var c = new SaleConfirmation(Owner, 1); c.Applied(799, 3000, 0);
            var stale = Correct with { InputPrice = 20 };
            for (var frame = 1; frame < 20; frame++) Assert(!c.Observe(Owner, 1, stale, frame));
            Throws(() => c.Submit(Owner, 1, stale, () => throw new Exception("Must not send")));
            Assert(!c.Submitted);
        });
        check("输入框已改价但内部待提交单价仍为旧价时绝不提交", () =>
        {
            var c = new SaleConfirmation(Owner, 1); c.Applied(799, 3000, 0);
            var stale = Correct with { AgentPrice = 20 };
            Assert(!c.Observe(Owner, 1, stale, 1) && !c.Observe(Owner, 1, stale, 2));
            Throws(() => c.Submit(Owner, 1, stale, () => throw new Exception("Must not send")));
        });
        check("水晶数量尚未从 9999 更新为 3000 时阻止确认", () =>
        {
            foreach (var values in new[] { Correct with { InputQuantity = 9999 }, Correct with { AgentQuantity = 9999 } })
            {
                var c = new SaleConfirmation(Owner, 1); c.Applied(799, 3000, 0);
                Assert(!c.Observe(Owner, 1, values, 1) && !c.Observe(Owner, 1, values, 2));
            }
        });
        check("价格短暂匹配后又被改写会重置连续核对次数", () =>
        {
            var c = new SaleConfirmation(Owner, 1); c.Applied(799, 3000, 0);
            Assert(!c.Observe(Owner, 1, Correct, 1));
            Assert(!c.Observe(Owner, 1, Correct with { InputPrice = 999_999_999 }, 2));
            Assert(!c.Observe(Owner, 1, Correct, 3));
            Assert(c.Observe(Owner, 1, Correct, 4));
        });
        check("核对完成到实际确认之间价格被改写时再次拒绝提交", () =>
        {
            var c = Ready(); var sends = 0;
            Throws(() => c.Submit(Owner, 1, Correct with { AgentPrice = 100 }, () => sends++));
            Assert(sends == 0 && !c.Submitted);
        });
        check("换雇员、槽位、物品或品质后旧确认不可复用", () =>
        {
            foreach (var other in new[] { Owner with { RetainerId = 2 }, Owner with { Slot = 4 },
                Owner with { Item = new(101, false) }, Owner with { Item = new(100, true) } })
            {
                var c = Ready(); Throws(() => c.Observe(other, 1, Correct, 3));
                Throws(() => c.Submit(other, 1, Correct, () => throw new Exception("Must not send")));
            }
        });
        check("关闭后重开相同物品窗口仍使旧许可失效", () =>
        {
            var c = Ready(); Throws(() => c.RequireWindow(Owner, 2));
            Throws(() => c.Observe(Owner, 2, Correct, 3));
            Throws(() => c.Submit(Owner, 2, Correct, () => throw new Exception("Must not send")));
        });
        check("确认回调只在本次提交调用期间放行，前后均拦截重复提交", () =>
        {
            var c = Ready(); var sends = 0;
            Assert(!c.AllowsCallback(Owner, 1, Correct));
            c.Submit(Owner, 1, Correct, () =>
            {
                sends++; Assert(c.AllowsCallback(Owner, 1, Correct));
                Assert(!c.AllowsCallback(Owner, 1, Correct with { InputPrice = 1 }));
                Assert(!c.AllowsCallback(Owner with { Slot = 4 }, 1, Correct));
                Assert(!c.AllowsCallback(Owner, 2, Correct));
            });
            Assert(c.Submitted && sends == 1 && !c.AllowsCallback(Owner, 1, Correct));
            Throws(() => c.Submit(Owner, 1, Correct, () => sends++)); Assert(sends == 1);
        });
        check("确认回调重入或抛异常也不会发送第二笔上架", () =>
        {
            var c = Ready(); var sends = 0;
            Throws(() => c.Submit(Owner, 1, Correct, () =>
            {
                sends++;
                Throws(() => c.Submit(Owner, 1, Correct, () => sends++));
                throw new InvalidOperationException("native failure");
            }));
            Assert(sends == 1 && !c.AllowsCallback(Owner, 1, Correct));
            Throws(() => c.Submit(Owner, 1, Correct, () => sends++)); Assert(sends == 1);
        });
        check("输入框始终保留旧价时队列超时结束且没有发出出售", () =>
        {
            var c = new SaleConfirmation(Owner, 1); c.Applied(799, 3000, 0);
            long now = 0; var q = new WorkQueue(() => now); var sends = 0; var failed = false;
            q.Failed += _ => failed = true;
            q.Add(new WorkStep("verify", () =>
            {
                var values = Correct with { InputPrice = 20 };
                if (!c.Observe(Owner, 1, values, now)) return false;
                c.Submit(Owner, 1, values, () => sends++); return true;
            }, TimeoutMs: 100, IntervalMs: 0));
            for (now = 1; now < 150 && q.Busy; now++) q.Tick();
            Assert(failed && sends == 0 && !c.Submitted);
        });
        check("新上架无在售时等成交价并核对 19999 后才确认，99 个数量仍适用", () =>
        {
            using var f = new AutoMarket.MarketFixture();
            var c = new SaleConfirmation(Owner, 1); var q = new WorkQueue(() => f.Time) { IntervalMs = 0 };
            var values = new SaleDialogValues(20, 99, 20, 99); var sends = 0; long writtenAt = -1;
            q.Add(f.Data.QuerySteps(100, "物品", 30000).ToArray());
            q.Add(new WorkStep("fill", () =>
            {
                var quote = PricingEngine.Quote(f.Data.Get(100)!, Owner.Item, f.OwnRetainers);
                var d = PricingEngine.DecideNewListing(new(), 20, quote, 1, true, f.Config.GetLowProfitPolicy());
                Assert(d.Price == 19999);
                values = new((int)d.Price, 99, (int)d.Price, 99); writtenAt = f.Time; c.Applied(d.Price, 99, f.Time); return true;
            }, IntervalMs: 0), new("confirm", () =>
            {
                if (!c.Observe(Owner, 1, values, f.Time)) return false;
                c.Submit(Owner, 1, values, () => { Assert(c.AllowsCallback(Owner, 1, values)); sends++; }); return true;
            }, IntervalMs: 0));
            for (f.Time = 0; f.Time < 2000 && q.Busy; f.Time += 16)
            {
                Assert(!c.AllowsCallback(Owner, 1, values));
                if (f.Time == 160) f.RespondEmpty(100, history: false);
                if (f.Time == 800) f.Packets.HistoryRows(100, [new(false, 12345, false, DateTime.UtcNow)]);
                q.Tick();
                if (f.Time <= writtenAt || f.Time < 800) Assert(sends == 0);
            }
            Assert(!q.Busy && sends == 1 && writtenAt >= 800 && values.AgentPrice == 19999);
        });
        check("真实查价与确认状态机组合：查询期间及填价前的提前回调均被拒绝", () =>
        {
            using var f = new AutoMarket.MarketFixture();
            var c = new SaleConfirmation(Owner, 1); var q = new WorkQueue(() => f.Time) { IntervalMs = 0 };
            var values = new SaleDialogValues(20, 3000, 20, 3000); var sends = 0; long writtenAt = -1;
            q.Add(f.Data.QuerySteps(100, "物品", 30000).ToArray());
            q.Add(new WorkStep("fill", () =>
            {
                var quote = PricingEngine.Quote(f.Data.Get(100)!, Owner.Item, new HashSet<ulong>());
                var decision = PricingEngine.DecideAutomatic(new(), 0, quote, 1);
                Assert(decision.Price == 799);
                values = Correct; writtenAt = f.Time; c.Applied(decision.Price, 3000, f.Time); return true;
            }, IntervalMs: 0), new("confirm", () =>
            {
                if (!c.Observe(Owner, 1, values, f.Time)) return false;
                c.Submit(Owner, 1, values, () => { Assert(c.AllowsCallback(Owner, 1, values)); sends++; }); return true;
            }, IntervalMs: 0));
            for (f.Time = 0; f.Time < 2000 && q.Busy; f.Time += 16)
            {
                Assert(!c.AllowsCallback(Owner, 1, values));
                if (f.Time == 160) f.Respond(100, 800);
                q.Tick();
                if (f.Time <= writtenAt) Assert(sends == 0);
            }
            Assert(!q.Busy && sends == 1 && writtenAt >= 500);
        });
        check("核对期间取消队列后不会确认出售", () =>
        {
            var c = new SaleConfirmation(Owner, 1); c.Applied(799, 3000, 0);
            long frame = 1; var q = new WorkQueue(() => frame) { IntervalMs = 0 }; var sends = 0;
            q.Add(new WorkStep("confirm", () =>
            {
                if (!c.Observe(Owner, 1, Correct, frame)) return false;
                c.Submit(Owner, 1, Correct, () => sends++); return true;
            }));
            q.Tick(); q.Cancel(); frame++; q.Tick(); Assert(sends == 0 && !c.Submitted);
        });
        check("原生单价和输入框分别读取，不能把内部值误作显示值", () =>
        {
            var agent = new AgentRetainer { SellItemUnitPrice = 799, SellItemQuantity = 3000 };
            var price = new AtkComponentNumericInput { Value = 20 }; var quantity = new AtkComponentNumericInput { Value = 9999 };
            var addon = new AddonRetainerSell { AskingPrice = &price, Quantity = &quantity };
            Assert(NativeSaleDialog.Read(&agent, &addon) == new SaleDialogValues(799, 3000, 20, 9999));
            price.Value = 799; quantity.Value = 3000;
            Assert(NativeSaleDialog.Read(&agent, &addon).Matches(799, 3000));
        });
        check("原生确认识别不影响取消、数量输入和其他回调", () =>
        {
            var value = new AtkValue { Type = AtkValueType.Int, Int = 0 };
            Assert(NativeSaleDialog.IsConfirmation(1, &value));
            value.Type = AtkValueType.UInt; Assert(NativeSaleDialog.IsConfirmation(1, &value));
            value.Type = AtkValueType.Int; value.Int = -1; Assert(!NativeSaleDialog.IsConfirmation(1, &value));
            value.Int = 2; Assert(!NativeSaleDialog.IsConfirmation(1, &value));
            value.Int = 0; Assert(!NativeSaleDialog.IsConfirmation(2, &value));
            Assert(!NativeSaleDialog.IsConfirmation(0, null));
        });
        check("游戏输入框未就绪时拒绝生成确认依据", () =>
        {
            var refused = false; var agent = new AgentRetainer(); var addon = new AddonRetainerSell();
            try { NativeSaleDialog.Read(&agent, &addon); } catch (InvalidOperationException) { refused = true; }
            Assert(refused);
        });

        var source = new BagItem(0, 3, Owner.Item, "水晶", 5000, 1, true, true);
        MarketItem Listed(ushort slot, int count, uint price) => new(1, slot, Owner.Item, "水晶", count, price, 1, 0);
        check("库存减少和上架数量正确但最终单价错误时不能报告完成", () =>
        {
            var receipt = new SaleReceipt(source, 5000, 3000, 799, []);
            Assert(!receipt.Acknowledged(2000, [Listed(0, 3000, 20)]));
            Assert(!receipt.Acknowledged(2000, [Listed(0, 3000, 999_999_999)]));
            Assert(receipt.Acknowledged(2000, [Listed(0, 3000, 799)]));
        });
        check("已有同物品目标价不能替代新上架槽位的价格确认", () =>
        {
            var old = Listed(0, 3000, 799); var receipt = new SaleReceipt(source, 5000, 3000, 799, [old]);
            Assert(!receipt.Acknowledged(2000, [old, Listed(1, 3000, 20)]));
            Assert(receipt.Acknowledged(2000, [old, Listed(1, 3000, 799)]));
        });
        check("最终价格正确但来源库存或新增数量不符仍需等待", () =>
        {
            var receipt = new SaleReceipt(source, 5000, 3000, 799, []);
            Assert(!receipt.Acknowledged(5000, [Listed(0, 3000, 799)]));
            Assert(!receipt.Acknowledged(2000, [Listed(0, 2999, 799)]));
            Assert(!receipt.Acknowledged(2000, []));
        });
    }
}
