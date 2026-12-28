using AutoMarket;
using AutoMarket.Core;

internal static class MarketRegressionChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    public static void Run(Action<string, Action> check)
    {
        check("本机行情：EntryCount 为 10 而实际仅 4 条报价时可完成查询", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(27771);
            f.Native.State = new(27771, 10, true,
                [new(27771, false, 445, 1, 90, false), new(27771, false, 450, 1, 91, false),
                 new(27771, false, 490, 1, 92, false), new(27771, false, 500, 1, 93, false)]);
            f.Time = 600; Assert(!f.Data.Finish(27771));
            f.Time = 1000; Assert(f.Data.Finish(27771));
            Assert(PricingEngine.DecideAutomatic(f.Config.Rule(new(27771, false)), 0,
                PricingEngine.Quote(f.Data.Get(27771)!, new(27771, false), new HashSet<ulong>()), 1).Price == 444);
        });
        check("不足十条的单页报价在有行情事件和服务器条数时同样完成", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(24260);
            f.Native.State = new(24260, 10, true,
                Enumerable.Range(0, 7).Select(i => new MarketOffer(24260, i % 2 == 0, (uint)(120 + i * 100), 2, (ulong)(90 + i), false)).ToArray(),
                new(24260, 7, 0));
            f.Packets.Offers(24260); f.Time = 600;
            Assert(f.Data.Finish(24260)); Assert(f.Data.Get(24260)!.Offers.Count == 7);
        });
        check("大于十条的查询仍等待首个完整页，空页不因 EntryCount 为十而完成", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Native.State = new(10, 10, true, []); f.Packets.History(10);
            f.Time = 600; Assert(!f.Data.Finish(10));
            var rows = Enumerable.Range(0, 10).Select(i => new MarketOffer(10, false, (uint)(500 + i), 1, (ulong)(90 + i), false)).ToArray();
            f.Native.State = new(10, 30, true, rows[..9]); f.Packets.Offers(10);
            f.Time = 1000; Assert(!f.Data.Finish(10));
            f.Native.State = f.Native.State with { Offers = rows };
            Assert(f.Data.Finish(10)); Assert(f.Data.Get(10)!.Offers.Count == 10);
        });
        check("DR 本服列表已有报价但插件通知缺失时仍能完成查价", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10);
            f.Native.State = new(10, 2, true, [new(10, false, 900, 1, 90, false), new(10, true, 500, 1, 91, false)]);
            f.Time = 600; f.Data.Finish(10);
            f.Time = 1000; Assert(f.Data.Finish(10));
            Assert(PricingEngine.DecideAutomatic(f.Config.Rule(new(10, false)), 0,
                PricingEngine.Quote(f.Data.Get(10)!, new(10, false), new HashSet<ulong>()), 1).Price == 499);
        });
        check("服务器确认两条时等待完整且稳定的 NQ/HQ 报价，再取最低价", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10);
            f.Native.State = new(10, 10, true, [new(10, false, 900, 1, 90, false)], new(10, 2, 0));
            f.Time = 600; Assert(!f.Data.Finish(10));
            f.Time = 1000; Assert(!f.Data.Finish(10));
            f.Native.State = f.Native.State with { Offers = [new(10, false, 900, 1, 90, false), new(10, true, 500, 1, 91, false)] };
            Assert(!f.Data.Finish(10));
            f.Time = 1199; Assert(!f.Data.Finish(10));
            f.Time = 1200; Assert(f.Data.Finish(10));
            Assert(PricingEngine.Quote(f.Data.Get(10)!, new(10, true), new HashSet<ulong>())!.Price == 500);
        });
        check("报价恰在重试边界到达时不会被清空重查", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10);
            f.Native.State = new(10, 1, true, [new(10, false, 700, 1, 90, false)]);
            f.Time = 5000; Assert(!f.Data.Finish(10)); Assert(f.Native.NativeRequests == 1);
            f.Time = 5300; Assert(f.Data.Finish(10)); Assert(f.Native.NativeRequests == 1);
        });
        check("成交历史先到不能误判无人出售，后续原生在售报价仍被接收", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Packets.History(10, 1);
            f.Time = 1200; Assert(!f.Data.Finish(10)); Assert(f.Data.Get(10) == null);
            f.Native.State = new(10, 1, true, [new(10, true, 500, 1, 90, false)]);
            f.Time = 1800; Assert(!f.Data.Finish(10));
            f.Time = 2100; Assert(f.Data.Finish(10));
            Assert(PricingEngine.Quote(f.Data.Get(10)!, new(10, false), new HashSet<ulong>())!.Price == 500);
        });
        check("服务器确认零条在售后等待历史回包，空历史才完成无行情结果", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.RespondEmpty(10, history: false);
            f.Time = 600; Assert(!f.Data.Finish(10)); Assert(f.Data.Get(10) == null);
            f.Packets.HistoryRows(10); Assert(f.Data.Finish(10));
            Assert(f.Data.Get(10)!.Offers.Count == 0 && f.Data.Get(10)!.History.Count == 0);
        });
        check("服务器拒绝请求不是无人出售，重试后的正常报价仍可读取", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.RespondEmpty(10, errorCode: 21); f.Packets.History(10);
            f.Time = 1200; Assert(!f.Data.Finish(10)); Assert(f.Data.Get(10) == null);
            f.Time = 5000; Assert(!f.Data.Finish(10)); Assert(f.Native.NativeRequests == 2);
            Assert(f.Native.State!.Response == null);
            f.Native.State = new(10, 1, true, [new(10, false, 600, 1, 90, false)]);
            f.Time = 5600; Assert(!f.Data.Finish(10));
            f.Time = 5900; Assert(f.Data.Finish(10)); Assert(f.Data.Get(10)!.Offers[0].Price == 600);
        });
        check("同物品未清除的旧报价和单独变化的计数都不能作为新行情", () =>
        {
            using var f = new MarketFixture();
            f.Native.ClearOnPrepare = false;
            f.Native.State = new(10, 0, true, [new(10, false, 1, 1, 90, false)]);
            f.Data.Request(10); f.Time = 600; Assert(!f.Data.Finish(10));
            f.Native.State = f.Native.State! with { EntryCount = 1, Response = new(10, 1, 0) };
            f.Time = 1200; Assert(!f.Data.Finish(10));
            f.Time = 1600; Assert(!f.Data.Finish(10)); Assert(f.Data.Get(10) == null);
            f.Native.State = new(10, 1, true, [new(10, false, 700, 1, 90, false)]);
            Assert(!f.Data.Finish(10)); f.Time = 1900; Assert(f.Data.Finish(10));
            Assert(f.Data.Get(10)!.Offers[0].Price == 700);
        });
        check("上一物品的原生报价或零条确认不能完成当前查询", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Native.State = new(11, 1, true, [new(11, false, 1, 1, 90, false)]);
            f.Time = 600; Assert(!f.Data.Finish(10));
            f.Time = 1000; Assert(!f.Data.Finish(10));
            f.Native.State = new(10, 0, true, [], new(11, 0, 0));
            f.Time = 1500; Assert(!f.Data.Finish(10)); Assert(f.Data.Get(10) == null);
        });
        check("服务器确认的数量和状态与原生报价矛盾时不使用报价", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Respond(10);
            foreach (var response in new AutoMarket.Game.MarketSearchResponse[] { new(10, 2, 0), new(10, 0, 0), new(10, 1, 21), new(11, 1, 0) })
            {
                f.Native.State = f.Native.State! with { Response = response };
                f.Time += 600; Assert(!f.Data.Finish(10));
            }
            Assert(f.Data.Get(10) == null);
        });
        check("旧 WaitingForListings 标志不阻挡新物品查询或完整行情", () =>
        {
            using var f = new MarketFixture();
            Assert(f.Data.Request(10)); Assert(f.Ipc.Search.Calls.SequenceEqual([10u]));
            f.Respond(10); f.Time = 600;
            Assert(f.Data.Finish(10)); Assert(f.Data.Get(10)!.Offers.Single().Price == 800);
        });
        check("关闭旧窗口后新物品会更新 DR 且拒绝上一物品回包", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Data.Cancel(); f.Time = 3000;
            Assert(f.Data.Request(11)); Assert(f.Ipc.Search.Calls.SequenceEqual([10u, 11u]));
            f.Respond(10, 1); f.Time = 3600;
            Assert(!f.Data.Finish(11)); Assert(f.Data.Get(11) == null);
            f.Respond(11, 800); Assert(f.Data.Finish(11));
            Assert(PricingEngine.DecideAutomatic(f.Config.Rule(new(11, false)), 0,
                PricingEngine.Quote(f.Data.Get(11)!, new(11, false), new HashSet<ulong>()), 1).Price == 799);
        });
        check("DR 仅选中但未发出本服请求时限次原生重试", () =>
        {
            using var f = new MarketFixture();
            f.Ipc.Search.Callback = _ => true;
            Assert(f.Data.Request(10)); Assert(f.Native.NativeRequests == 0);
            f.Time = 4999; Assert(!f.Data.Finish(10)); Assert(f.Native.NativeRequests == 0);
            f.Time = 5000; Assert(!f.Data.Finish(10)); Assert(f.Native.NativeRequests == 1);
            Assert(f.Ipc.Search.Calls.Count == 1);
            f.Respond(10); f.Time = 5600; Assert(f.Data.Finish(10));
        });
        check("DR 已发出请求时不重复原生发送", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); Assert(f.Native.NativeRequests == 1);
            f.Respond(10); f.Time = 600; Assert(f.Data.Finish(10));
            Assert(f.Native.NativeRequests == 1);
        });
        check("DR 在发请求后抛错不会同帧重复发送", () =>
        {
            using var f = new MarketFixture();
            f.Ipc.Search.Callback = _ => { f.Native.Request(); throw new InvalidOperationException("after send"); };
            f.Data.Request(10); Assert(f.Native.NativeRequests == 1);
            f.Respond(10); f.Time = 600; Assert(f.Data.Finish(10));
        });
        check("查询被切换后节流重选目标物品而非立即停止", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Respond(99, 1);
            f.Time = 1000; Assert(!f.Data.Finish(10)); Assert(f.Ipc.Search.Calls.Count == 1);
            f.Time = 3000; Assert(!f.Data.Finish(10)); Assert(f.Ipc.Search.Calls.SequenceEqual([10u, 10u]));
            f.Respond(10); f.Time = 3600; Assert(f.Data.Finish(10));
        });
        check("DR 缺失时原生查询可在拒绝一次后恢复", () =>
        {
            using var f = new MarketFixture();
            f.Ipc.Search.HasFunction = false;
            f.Native.RequestResult = () => false;
            Assert(f.Data.Request(10)); Assert(f.Native.NativeRequests == 1);
            f.Native.RequestResult = () => true;
            f.Time = 5000; Assert(!f.Data.Finish(10)); Assert(f.Native.NativeRequests == 2);
            f.Respond(10); f.Time = 5600; Assert(f.Data.Finish(10));
        });
        check("有在售报价时不等待历史包，旧配置关闭历史也不影响", () =>
        {
            using var f = new MarketFixture();
            f.Config.UseHistory = false; f.Data.Request(10); f.Respond(10, history: false);
            f.Time = 600; Assert(f.Data.Finish(10));
        });
        check("旧配置启用历史回退也不阻塞已有在售行情", () =>
        {
            using var f = new MarketFixture();
            f.Config.UseHistory = true;
            f.Data.Request(10); f.Respond(10, history: false); f.Time = 600;
            Assert(f.Data.Finish(10)); Assert(f.Data.Get(10)!.History.Count == 0);
        });
        check("原生条目计数为零也接收已有匹配回包的在售条目", () =>
        {
            using var f = new MarketFixture();
            f.Config.UseHistory = true; f.Data.Request(10); f.Respond(10, history: false);
            f.Native.State = f.Native.State! with { EntryCount = 0 }; f.Time = 600;
            Assert(f.Data.Finish(10)); Assert(f.Data.Get(10)!.Offers[0].Price == 800);
        });
        check("空列表不能仅凭清空后的计数判定查价完成", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Time = 1200; Assert(!f.Data.Finish(10));
            f.Packets.History(10); Assert(!f.Data.Finish(10));
            f.RespondEmpty(10, history: false); Assert(f.Data.Finish(10)); Assert(f.Data.Get(10)!.Offers.Count == 0);
        });
        check("不完整和混入其他物品的列表不能进入价格缓存", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Respond(10); f.Time = 600;
            f.Native.State = f.Native.State! with { EntryCount = 10, Response = new(10, 2, 0) };
            Assert(!f.Data.Finish(10));
            f.Native.State = f.Native.State with { Offers = [new(10, false, 800, 1, 90, false), new(11, false, 1, 1, 90, false)] };
            Assert(!f.Data.Finish(10)); Assert(f.Data.Get(10) == null);
        });
        check("取消后同物品重查不消费旧查询缓冲包", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Respond(10); f.Data.Cancel(); Assert(f.Native.Ended.Contains(10));
            f.Time = 3000; f.Data.Request(10);
            f.Native.State = new(10, 1, true, [new(10, false, 1, 1, 90, false)]);
            f.Time = 3600; Assert(!f.Data.Finish(10)); Assert(f.Data.Get(10) == null);
            f.Respond(10, 700); Assert(f.Data.Finish(10)); Assert(f.Data.Get(10)!.Offers[0].Price == 700);
        });
        check("取消任务不会结束其他物品的市场请求", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Native.State = new(99, 0, true, []); f.Data.Cancel();
            Assert(f.Native.Ended.Count == 0); Assert(f.Data.Pending == 0);
        });
        check("新物品查询遵守冷却并在到期后继续", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Data.Cancel(); f.Time = f.Config.SearchIntervalMs - 1;
            Assert(!f.Data.Request(11)); Assert(f.Ipc.Search.Calls.Count == 1);
            f.Time = f.Config.SearchIntervalMs; Assert(f.Data.Request(11)); Assert(f.Ipc.Search.Calls.Last() == 11);
        });
        check("连续无响应重试两次后停止且下一物品仍可查询", () =>
        {
            using var f = new MarketFixture();
            var queue = new WorkQueue(() => f.Time) { IntervalMs = 0 };
            var failed = false; var written = false;
            queue.Failed += _ => { failed = true; f.Data.Cancel(); };
            queue.Add(new("请求", () => f.Data.Request(10)), new("行情", () => f.Data.Finish(10)), new("写价", () => { written = true; return true; }));
            queue.Tick();
            foreach (var time in new[] { 5000, 10000, 15000 }) { f.Time = time; queue.Tick(); }
            Assert(failed && !written && !queue.Busy && f.Data.Pending == 0);
            Assert(f.Native.NativeRequests == 3); Assert(f.Data.Request(11));
            f.Respond(11); f.Time += 600; Assert(f.Data.Finish(11));
        });
        check("主动预览仍能识别 DR 当前展示物品是否需要切换", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); f.Respond(10); f.Time = 600; f.Data.Finish(10);
            Assert(f.Data.HasFresh(10)); Assert(!f.Data.NeedsBoardSearch(10));
            f.Native.State = new(11, 0, true, []); Assert(f.Data.NeedsBoardSearch(10));
        });
        check("离开雇员界面后不重发行情请求", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); AutoMarket.Game.GameAccess.AtBell = false; f.Time = 5000;
            try { f.Data.Finish(10); } catch (InvalidOperationException) { Assert(f.Native.NativeRequests == 1); return; }
            throw new Exception("Expected cancellation");
        });
        check("卸载解除行情订阅并结束本任务请求", () =>
        {
            using var f = new MarketFixture();
            f.Data.Request(10); Assert(f.Packets.Subscribers == 2); f.Data.Dispose();
            Assert(f.Packets.Subscribers == 0); Assert(f.Data.Pending == 0); Assert(f.Native.Ended.Count == 1);
            f.Data.Dispose(); Assert(f.Native.Disposals == 1);
        });

        var a = new SellDialogKey(1, 0, 1, new(10, false));
        var b = new SellDialogKey(1, 0, 2, new(11, false));
        check("出售窗口处理暂忙时保留新物品事件直到接收", () =>
        {
            long now = 0; var tracker = new SellDialogTracker(() => now); tracker.Observe(a);
            now = 250; tracker.TryHandle(_ => false); Assert(tracker.Pending);
            var calls = 0; tracker.TryHandle(x => { Assert(x == a); calls++; return true; });
            tracker.TryHandle(_ => { calls++; return true; }); Assert(calls == 1 && !tracker.Pending);
        });
        check("快速更换出售物品只处理最新窗口", () =>
        {
            long now = 0; var tracker = new SellDialogTracker(() => now); tracker.Observe(a);
            now = 100; tracker.Observe(b); now = 350;
            tracker.TryHandle(x => { Assert(x == b); return true; }); Assert(!tracker.Pending);
        });
        check("关闭出售窗口不继续执行等待中的查价入口", () =>
        {
            long now = 0; var tracker = new SellDialogTracker(() => now); tracker.Observe(a); tracker.Observe(null);
            now = 1000; tracker.TryHandle(_ => throw new Exception("Closed window handled")); Assert(!tracker.Pending);
        });
        check("同物品关闭重开可再次自动查价", () =>
        {
            long now = 0; var tracker = new SellDialogTracker(() => now); var count = 0;
            tracker.Observe(a); now = 250; tracker.TryHandle(_ => { count++; return true; });
            tracker.Reset(); tracker.Observe(a); now = 500; tracker.TryHandle(_ => { count++; return true; });
            Assert(count == 2);
        });
        check("同一出售窗口逐帧观察不会重复发出查价", () =>
        {
            long now = 0; var tracker = new SellDialogTracker(() => now); var count = 0;
            tracker.Observe(a); now = 250; tracker.TryHandle(_ => { count++; return true; });
            for (var i = 0; i < 100; i++) { now++; tracker.Observe(a); tracker.TryHandle(_ => { count++; return true; }); }
            Assert(count == 1);
        });
        check("同一 addon 切换槽位品质或雇员也识别为新出售窗口", () =>
        {
            long now = 0; var tracker = new SellDialogTracker(() => now); var count = 0;
            foreach (var key in new[] { a, a with { Slot = 2 }, a with { Item = new(10, true) }, a with { RetainerId = 2 } })
            {
                Assert(tracker.Observe(key)); now += 250; tracker.TryHandle(_ => { count++; return true; });
            }
            Assert(count == 4);
        });
    }
}
