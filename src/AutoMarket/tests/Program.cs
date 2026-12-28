using AutoMarket.Core;

var passed = new List<string>();
void Check(string name, Action body)
{
    try { body(); passed.Add(name); Console.WriteLine($"PASS {name}"); }
    catch (Exception e) { Console.Error.WriteLine($"FAIL {name}: {e}"); Environment.Exit(1); }
}
void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}"); }
void Assert(bool value) { if (!value) throw new Exception("Assertion failed"); }
void Throws(Action action) { try { action(); } catch { return; } throw new Exception("Expected an exception"); }
ItemRule Rule() => new() { ItemId = 10, Maximum = 999_999_999, Minimum = 1 };
PriceDecision Price(ItemRule r, uint old, uint market, uint vendor = 1, uint? force = null) => PricingEngine.Decide(r, old, market, vendor, force);

Check("新配置默认查询间隔为 2 秒", () => { var c = new AutoMarket.Configuration(); c.Normalize(); Equal(2000, c.SearchIntervalMs); });
Check("旧默认查询间隔升级为 2 秒且保留其他设置", () =>
{
    var c = new AutoMarket.Configuration { Version = 1, SearchIntervalMs = 3000, ActionDelayMs = 700, Notify = false };
    c.Normalize(); Equal(5, c.Version); Equal(2000, c.SearchIntervalMs); Equal(700, c.ActionDelayMs); Assert(!c.Notify);
});
Check("升级保留自定义查询间隔", () =>
{
    foreach (var interval in new[] { 1500, 2500, 5000, 15000 })
    {
        var c = new AutoMarket.Configuration { Version = 1, SearchIntervalMs = interval };
        c.Normalize(); Equal(5, c.Version); Equal(interval, c.SearchIntervalMs);
    }
});
Check("查询间隔只迁移一次，之后重新设为 3 秒可正常保存", () =>
{
    var c = new AutoMarket.Configuration { Version = 1, SearchIntervalMs = 3000 }; c.Normalize();
    c.SearchIntervalMs = 3000; c.Normalize();
    var saved = System.Text.Json.JsonSerializer.Serialize(c);
    var loaded = System.Text.Json.JsonSerializer.Deserialize<AutoMarket.Configuration>(saved)!;
    loaded.Normalize(); Equal(5, loaded.Version); Equal(3000, loaded.SearchIntervalMs);
});

Check("固定金币正常压价", () => Equal(999u, Price(Rule(), 1200, 1000).Price));
Check("百分比 10% 使用小数除法", () => { var r = Rule(); r.Mode = ReductionMode.Percentage; r.Percentage = 10; Equal(900u, Price(r, 1200, 1000).Price); });
Check("小数百分比向下取整", () => { var r = Rule(); r.Mode = ReductionMode.Percentage; r.Percentage = 2.5m; Equal(984u, Price(r, 1200, 1010).Price); });
Check("零降幅跟随行情", () => { var r = Rule(); r.Reduction = 0; Equal(1000u, Price(r, 1200, 1000).Price); });
Check("降价超过行情不会无符号溢出", () => { var r = Rule(); r.Reduction = 999; Assert(!Price(r, 100, 5).SetsPrice); });
Check("最低 1 金币再压价则跳过", () => Assert(!Price(Rule(), 100, 1).SetsPrice));
Check("100% 降幅不会产生零金币上架", () => { var r = Rule(); r.Mode = ReductionMode.Percentage; r.Percentage = 100; Assert(!Price(r, 1000, 900).SetsPrice); });
Check("没有行情保持现状", () => Assert(!Price(Rule(), 1000, 0).SetsPrice));
Check("现价已是目标值则跳过", () => Assert(!Price(Rule(), 999, 1000).SetsPrice));
Check("停用规则不自动改价", () => { var r = Rule(); r.Enabled = false; Assert(!Price(r, 1200, 1000).SetsPrice); });
Check("手动价格无需行情", () => Equal(600u, Price(Rule(), 1000, 0, force: 600).Price));
Check("手动价格可用于停用自动规则", () => { var r = Rule(); r.Enabled = false; Equal(800u, Price(r, 1000, 0, force: 800).Price); });
Check("拒绝非法手动价格", () => Assert(!Price(Rule(), 1000, 0, force: 1_000_000_000).SetsPrice));
Check("没有特殊规则仍执行价格下限", () => { var r = Rule(); r.Minimum = 500; Equal(500u, Price(r, 1000, 50).Price); });
Check("没有特殊规则仍执行价格上限", () => { var r = Rule(); r.Maximum = 500; Equal(500u, Price(r, 1000, 10000).Price); });
Check("涨价不误判为降价过大", () => { var r = Rule(); r.MaxReduction = 10; r.Guards.Add(new() { Conditions = PriceCondition.ExcessiveReduction, Action = RuleAction.Vendor }); Equal(999u, Price(r, 100, 1000).Price); });
Check("降价过大执行收回而不写价格", () => { var r = Rule(); r.MaxReduction = 10; r.Guards.Add(new() { Conditions = PriceCondition.ExcessiveReduction, Action = RuleAction.ReturnToPlayer }); var d = Price(r, 1000, 100); Equal(RuleAction.ReturnToPlayer, d.Action); Assert(!d.SetsPrice); });
Check("首次上架没有原价不触发降价阈值", () => { var r = Rule(); r.MaxReduction = 1; r.Guards.Add(new() { Conditions = PriceCondition.ExcessiveReduction, Action = RuleAction.Skip }); Equal(99u, Price(r, 0, 100).Price); });
Check("通用规则用实际物品收购价", () => { var r = Rule(); r.ItemId = 0; r.Guards.Add(new() { Conditions = PriceCondition.BelowVendor, Action = RuleAction.Vendor }); Equal(RuleAction.Vendor, Price(r, 1000, 90, 100).Action); });
Check("异常规则按预定优先级执行", () => { var r = Rule(); r.Maximum = 500; r.Expected = 300; r.Guards.Add(new() { Conditions = PriceCondition.AboveExpected, Action = RuleAction.ReturnToPlayer }); r.Guards.Add(new() { Conditions = PriceCondition.AboveMaximum, Action = RuleAction.Maximum }); Equal(500u, Price(r, 1000, 900).Price); });
Check("异常组合条件为 OR", () => { var r = Rule(); r.Minimum = 100; r.Guards.Add(new() { Conditions = PriceCondition.BelowMinimum | PriceCondition.BelowVendor, Action = RuleAction.ReturnToRetainer }); Equal(RuleAction.ReturnToRetainer, Price(r, 1000, 80, 1).Action); });
Check("预期价格回退", () => { var r = Rule(); r.Expected = 777; r.Minimum = 100; r.Guards.Add(new() { Conditions = PriceCondition.BelowMinimum, Action = RuleAction.Expected }); Equal(777u, Price(r, 1000, 80).Price); });
Check("非法配置归一化", () => { var r = Rule(); r.Minimum = 0; r.Maximum = uint.MaxValue; r.Percentage = -3; r.Reduction = -2; r.StackSize = -1; r.MaxListings = 50; r.Normalize(); Equal(1u, r.Minimum); Equal(999_999_999u, r.Maximum); Equal(0m, r.Percentage); Equal(0, r.Reduction); Equal(0, r.StackSize); Equal(20, r.MaxListings); });
Check("通用规则不能批量上架整个背包", () => { var r = Rule(); r.ItemId = 0; r.AutoList = true; r.Normalize(); Assert(!r.AutoList); });

MarketSnapshot Snapshot(params MarketOffer[] offers) => new(10, DateTimeOffset.UtcNow, offers, []);
MarketOffer Offer(uint price, bool hq = false, ulong retainer = 90, bool sellingAsSet = false) => new(10, hq, price, 1, retainer, sellingAsSet);
Check("排除自己所有雇员的市场报价", () => { var s = Snapshot(Offer(1, retainer: 1), Offer(2, retainer: 2), Offer(700)); Equal(700u, PricingEngine.Quote(s, new(10, false), new HashSet<ulong> { 1, 2 })!.Price); });
Check("排除成套出售的衣装报价", () => Equal(500u, PricingEngine.Quote(Snapshot(Offer(1, sellingAsSet: true), Offer(500)), new(10, false), new HashSet<ulong>())!.Price));
Check("HQ 可直接使用 NQ 在售价", () => Equal(100u, PricingEngine.Quote(Snapshot(Offer(100)), new(10, true), new HashSet<ulong>())!.Price));
Check("NQ 可直接使用 HQ 在售价", () => Equal(100u, PricingEngine.Quote(Snapshot(Offer(100, true)), new(10, false), new HashSet<ulong>())!.Price));
Check("HQ/NQ 都使用两种品质最低价", () => { var s = Snapshot(Offer(100), Offer(200, true)); foreach (var hq in new[] { false, true }) Equal(100u, PricingEngine.Quote(s, new(10, hq), new HashSet<ulong>())!.Price); });
Check("只有历史没有在售报价时取最近成交", () => { var now = DateTime.UtcNow; var s = new MarketSnapshot(10, DateTimeOffset.UtcNow, [], [new(10, false, 100, false, now.AddDays(-1)), new(10, true, 200, false, now)]); var q = PricingEngine.Quote(s, new(10, false), new HashSet<ulong>()); Equal(MarketQuoteKind.LastSale, q!.Kind); Equal(299u, PricingEngine.DecideAutomatic(Rule(), 1000, q, 1).Price); });
Check("历史低价不影响当前在售参考价", () => { var s = Snapshot(Offer(800)) with { History = [new(10, false, 1, false)] }; Equal(800u, PricingEngine.Quote(s, new(10, false), new HashSet<ulong>())!.Price); });
Check("错误物品行情不串用", () => Assert(PricingEngine.Quote(Snapshot(Offer(100)), new(11, false), new HashSet<ulong>()) == null));
Check("仅自己在售不会自我压价", () => Assert(PricingEngine.Quote(Snapshot(Offer(100, retainer: 1)), new(10, false), new HashSet<ulong> { 1 }) == null));
Check("新行情可高于旧行情", () => { var old = Snapshot(Offer(100)); var next = Snapshot(Offer(900)); Equal(900u, PricingEngine.Quote(next, new(10, false), new HashSet<ulong>())!.Price); });
Check("自动定价固定减 1 不沿用旧百分比", () => { var r = Rule(); r.Mode = ReductionMode.Percentage; r.Percentage = 50; r.Reduction = 200; Equal(799u, PricingEngine.DecideAutomatic(r, 1000, new(800, "test"), 1).Price); });
Check("自动定价没有报价不会触发系统出售", () => { var r = Rule(); r.Guards.Add(new() { Conditions = PriceCondition.BelowVendor, Action = RuleAction.Vendor }); Equal(RuleAction.Skip, PricingEngine.DecideAutomatic(r, 1000, null, 100).Action); });
Check("最低报价为 1 时跳过且不会生成零价", () => Assert(!PricingEngine.DecideAutomatic(Rule(), 1000, new(1, "test"), 1).SetsPrice));
Check("自动价格保护不替换为其他品质的不同目标", () => { var r = Rule(); r.Minimum = 900; Assert(!PricingEngine.DecideAutomatic(r, 1000, new(800, "test"), 1).SetsPrice); });
Check("自动定价尊重停用规则", () => { var r = Rule(); r.Enabled = false; Assert(!PricingEngine.DecideAutomatic(r, 1000, new(800, "test"), 1).SetsPrice); });

BagItem Bag(ushort slot, int qty, bool hq = false) => new(0, slot, new(10, hq), "Test", qty, 1, true);
Check("自动上架遵守堆叠上限", () => { var r = Rule(); r.StackSize = 3; Equal(3, InventoryPlanner.ListQuantity(r, Bag(1, 9), [Bag(1, 9)])); });
Check("保留数量跨同品质堆叠计算", () => { var r = Rule(); r.KeepQuantity = 12; Equal(8, InventoryPlanner.ListQuantity(r, Bag(1, 10), [Bag(1, 10), Bag(2, 10)])); });
Check("保留数量不消耗 HQ 库存额度", () => { var r = Rule(); r.KeepQuantity = 8; Equal(2, InventoryPlanner.ListQuantity(r, Bag(1, 10), [Bag(1, 10), Bag(2, 100, true)])); });
Check("库存不足保留量则不上架", () => { var r = Rule(); r.KeepQuantity = 30; Equal(0, InventoryPlanner.ListQuantity(r, Bag(1, 10), [Bag(1, 10)])); });
Check("归还至空槽只卖归还数量", () => { var r = InventoryPlanner.ReturnedItems([Bag(1, 5)], [Bag(1, 5), Bag(2, 3)], new(10, false), 3); Equal(1, r.Count); Equal((ushort)2, r[0].Item.Slot); Equal(3, r[0].Quantity); });
Check("归还合并已有堆叠不卖原库存", () => { var r = InventoryPlanner.ReturnedItems([Bag(1, 50)], [Bag(1, 53)], new(10, false), 3); Equal(3, r[0].Quantity); });
Check("归还拆入多个堆叠核对数量", () => { var r = InventoryPlanner.ReturnedItems([Bag(1, 98)], [Bag(1, 99), Bag(2, 5)], new(10, false), 6); Equal(2, r.Count); Equal(6, r.Sum(x => x.Quantity)); });
Check("不确定归还来源时拒绝出售", () => Throws(() => InventoryPlanner.ReturnedItems([Bag(1, 50)], [Bag(1, 54)], new(10, false), 3)));
Check("系统出售归还数量区分 HQ", () => Throws(() => InventoryPlanner.ReturnedItems([Bag(1, 50)], [Bag(1, 50), Bag(2, 3, true)], new(10, false), 3)));

Check("规则导出导入保持字段和异常行为", () => { var r = Rule(); r.Hq = true; r.Percentage = 2.5m; r.Guards.Add(new() { Conditions = PriceCondition.BelowVendor, Action = RuleAction.Vendor }); var copy = RuleSerializer.Import(RuleSerializer.Export(r)); Equal(r.Key, copy.Key); Equal(2.5m, copy.Percentage); Equal(RuleAction.Vendor, copy.Guards[0].Action); });
Check("复制规则后可独立修改", () => { var r = Rule(); r.Guards.Add(new() { Conditions = PriceCondition.BelowMinimum }); var copy = RuleSerializer.Clone(r); copy.Guards[0].Action = RuleAction.Vendor; Equal(RuleAction.Skip, r.Guards[0].Action); });
Check("导入 Daily Routines 数字枚举规则", () => { var r = RuleSerializer.Import("""{"ItemID":10,"IsHQ":true,"AdjustBehavior":1,"AdjustValues":{"0":2,"1":7},"PriceMinimum":3,"PriceMaximum":999,"PriceExpected":80,"AbortLogic":{"10":3}}"""); Equal(ReductionMode.Percentage, r.Mode); Equal(7m, r.Percentage); Equal(PriceCondition.BelowMinimum | PriceCondition.BelowVendor, r.Guards[0].Conditions); Equal(RuleAction.Vendor, r.Guards[0].Action); });
Check("导入 Daily Routines 中文枚举规则", () => { var r = RuleSerializer.Import("""{"ItemID":10,"IsHQ":false,"AdjustBehavior":"百分比","AdjustValues":{"固定值":1,"百分比":2.5},"AbortLogic":{"低于最小值, 低于收购价":"改价至最小值"}}"""); Equal(2.5m, r.Percentage); Equal(RuleAction.Minimum, r.Guards[0].Action); });
Check("拒绝过大剪贴板", () => Throws(() => RuleSerializer.Import(new string('a', 65537))));
Check("拒绝无物品 ID 的规则", () => Throws(() => RuleSerializer.Import("{}")));
Check("拒绝数组规则", () => Throws(() => RuleSerializer.Import("[]")));
Check("拒绝无效 JSON", () => Throws(() => RuleSerializer.Import("not JSON")));

Check("队列单次 tick 只执行一步", () => { long now = 0; var q = new WorkQueue(() => now); var n = 0; q.Add(new WorkStep("a", () => { n++; return true; }), new("b", () => { n++; return true; })); q.Tick(); Equal(1, n); q.Tick(); Equal(1, n); now = 350; q.Tick(); Equal(2, n); });
Check("未就绪状态按间隔轮询", () => { long now = 0; var q = new WorkQueue(() => now); var n = 0; q.Add(new WorkStep("wait", () => { n++; return false; })); q.Tick(); q.Tick(); Equal(1, n); now = 350; q.Tick(); Equal(2, n); });
Check("逐帧步骤只在下一 tick 继续，后续普通操作仍保留默认间隔", () =>
{
    long now = 0; var q = new WorkQueue(() => now); var order = "";
    q.Add(new("fast", () => { order += "A"; return true; }, IntervalMs: 0),
        new("normal", () => { order += "B"; return true; }), new("last", () => { order += "C"; return true; }));
    q.Tick(); Equal("A", order); q.Tick(); Equal("AB", order); q.Tick(); Equal("AB", order);
    now = 350; q.Tick(); Equal("ABC", order);
});
Check("逐帧等待恢复后不额外延迟且不会提前执行下一步骤", () =>
{
    long now = 0; var q = new WorkQueue(() => now); var recovered = false; var wrote = false;
    q.Add(new("wait", () => false, 100, _ => { recovered = true; return true; }, IntervalMs: 0),
        new("next", () => { wrote = true; return true; }));
    q.Tick(); now = 99; q.Tick(); Assert(!recovered && !wrote);
    now = 100; q.Tick(); Assert(recovered && !wrote); q.Tick(); Assert(wrote && !q.Busy);
});
Check("显式就绪检查同帧继续，但提交修改后必须等下一帧确认", () =>
{
    var q = new WorkQueue(() => 0); var order = "";
    q.Add(new("check", () => { order += "C"; return true; }, IntervalMs: 0, ContinueImmediately: true),
        new("cache", () => { order += "R"; return true; }, IntervalMs: 0, ContinueImmediately: true),
        new("write", () => { order += "W"; return true; }, IntervalMs: 0),
        new("ack", () => { order += "A"; return true; }, IntervalMs: 0, ContinueImmediately: true));
    q.Tick(); Equal("CRW", order); Assert(q.Busy);
    q.Tick(); Equal("CRWA", order); Assert(!q.Busy);
});
Check("同帧继续遇到未就绪只检查一次，不忙循环或提前写价", () =>
{
    var q = new WorkQueue(() => 0); var polls = 0; var ready = false; var wrote = false;
    q.Add(new("check", () => true, IntervalMs: 0, ContinueImmediately: true),
        new("wait", () => { polls++; return ready; }, IntervalMs: 0, ContinueImmediately: true),
        new("write", () => { wrote = true; return true; }, IntervalMs: 0));
    q.Tick(); Equal(1, polls); Assert(!wrote);
    ready = true; q.Tick(); Equal(2, polls); Assert(wrote && !q.Busy);
});
Check("同帧继续标志不能绕过正数操作间隔", () =>
{
    long now = 0; var q = new WorkQueue(() => now); var wrote = false;
    q.Add(new("normal", () => true, ContinueImmediately: true), new("next", () => { wrote = true; return true; }));
    q.Tick(); now = 349; q.Tick(); Assert(!wrote);
    now = 350; q.Tick(); Assert(wrote);
});
Check("动态插入的连续步骤按序处理，单帧工作量有上限", () =>
{
    var q = new WorkQueue(() => 0); var n = 0;
    WorkStep Again() => new("chain", () => { n++; q.Prepend([Again()]); return true; }, IntervalMs: 0, ContinueImmediately: true);
    q.Add(Again()); q.Tick(); Assert(n > 0 && n <= 32 && q.Busy);
    var firstFrame = n; q.Tick(); Assert(n > firstFrame && n <= firstFrame + 32);
    q.Cancel();
});
Check("同帧继续仍保留动态子步骤优先级", () =>
{
    var q = new WorkQueue(() => 0); var order = "";
    q.Add(new("first", () =>
    {
        order += "A"; q.Prepend([new("child", () => { order += "B"; return true; }, IntervalMs: 0, ContinueImmediately: true)]);
        return true;
    }, IntervalMs: 0, ContinueImmediately: true), new("last", () => { order += "C"; return true; }));
    q.Tick(); Equal("ABC", order); Assert(!q.Busy);
});
Check("连续步骤取消后不会同帧执行新队列或旧队列剩余操作", () =>
{
    var q = new WorkQueue(() => 0); var result = "";
    q.Add(new("old", () =>
    {
        q.Cancel(); q.Add(new WorkStep("new", () => { result += "N"; return true; })); return true;
    }, IntervalMs: 0, ContinueImmediately: true), new("old next", () => { result += "O"; return true; }));
    q.Tick(); Equal("", result); q.Tick(); Equal("N", result);
});
Check("显式连续等待超时恢复后立即继续且只通知完成一次", () =>
{
    long now = 0; var q = new WorkQueue(() => now); var recovered = false; var wrote = false; var completions = 0;
    q.Completed += () => completions++;
    q.Add(new("wait", () => false, 100, _ => { recovered = true; return true; }, IntervalMs: 0, ContinueImmediately: true),
        new("next", () => { wrote = true; return true; }, IntervalMs: 0, ContinueImmediately: true));
    q.Tick(); Assert(!recovered && !wrote);
    now = 100; q.Tick(); Assert(recovered && wrote && !q.Busy); q.Tick(); Equal(1, completions);
});
Check("取消后排队操作不执行", () => { long now = 0; var q = new WorkQueue(() => now); var n = 0; q.Add(new WorkStep("x", () => { n++; return true; })); q.Cancel(); q.Tick(); Equal(0, n); Assert(!q.Busy); });
Check("超时会清除后续任务", () => { long now = 0; var q = new WorkQueue(() => now); var failed = 0; var n = 0; q.Failed += _ => failed++; q.Add(new WorkStep("wait", () => false, 500), new("mutate", () => { n++; return true; })); q.Tick(); now = 501; q.Tick(); Equal(1, failed); Equal(0, n); Assert(!q.Busy); });
Check("异常会取消后续交易", () => { var q = new WorkQueue(() => 0); var n = 0; q.Add(new WorkStep("error", () => throw new Exception("native state changed")), new("next", () => { n++; return true; })); q.Tick(); Equal(0, n); Assert(!q.Busy); });
Check("动态子步骤先于下一雇员", () => { long now = 0; var q = new WorkQueue(() => now); var order = ""; q.Add(new WorkStep("first", () => { order += "A"; q.Prepend([new("child", () => { order += "B"; return true; })]); return true; }), new("last", () => { order += "C"; return true; })); for (var i = 0; i < 3; i++) { q.Tick(); now += 350; } Equal("ABC", order); });
Check("立即取消再启动不会恢复旧操作", () => { long now = 0; var q = new WorkQueue(() => now); var order = ""; q.Add(new WorkStep("old", () => { q.Cancel(); q.Add(new WorkStep("new", () => { order += "N"; return true; })); return true; })); q.Tick(); q.Tick(); Equal("N", order); Assert(!q.Busy); });
Check("步骤超时从实际开始时计时", () => { long now = 0; var q = new WorkQueue(() => now); var complete = false; q.Add(new WorkStep("a", () => true), new("b", () => { complete = true; return true; }, 100)); q.Tick(); now = 10000; q.Tick(); Assert(complete); });
Check("完成通知只触发一次", () => { long now = 0; var q = new WorkQueue(() => now); var count = 0; q.Completed += () => count++; q.Add(new WorkStep("x", () => true)); q.Tick(); now = 1000; q.Tick(); Equal(1, count); });
Check("价格随机边界性质 10000 组", () =>
{
    var rng = new Random(10);
    for (var i = 0; i < 10000; i++)
    {
        var r = Rule(); r.Minimum = (uint)rng.Next(1, 10000); r.Maximum = (uint)rng.Next((int)r.Minimum, 1_000_000);
        r.Reduction = rng.Next(0, 5000); r.Percentage = rng.Next(0, 10000) / 100m; r.Mode = (ReductionMode)(i % 2);
        var d = Price(r, (uint)rng.Next(0, 1_000_000), (uint)rng.Next(0, 1_000_000));
        Assert(!d.SetsPrice || d.Price >= r.Minimum && d.Price <= r.Maximum && d.Price <= 999_999_999);
    }
});

(AutoMarket.Game.DailyRoutinesMarketBoard Board, AutoMarket.FakeIpc Ipc, List<string> Messages) Bridge()
{
    var ipc = new AutoMarket.FakeIpc();
    AutoMarket.Services.PluginInterface = ipc;
    var messages = new List<string>();
    return (new AutoMarket.Game.DailyRoutinesMarketBoard(messages.Add), ipc, messages);
}
Check("DR 多次打开出售窗口不会反向关闭布告板", () => { var (b, ipc, _) = Bridge(); b.Open(); b.Open(); Equal(2, ipc.Open.Calls.Count); Assert(ipc.Open.Calls.All(x => x == true)); Equal(0, ipc.Search.Calls.Count); });
Check("DR 搜索定位物品并打开面板", () => { var (b, ipc, _) = Bridge(); Assert(b.Search(5333)); Equal(5333u, ipc.Search.Calls.Single()); Equal(5333u, b.SelectedItemId); Equal((bool?)true, ipc.Open.Calls.Single()); });
Check("DR 缺失模块只提示一次且允许原生查价回退", () => { var (b, ipc, messages) = Bridge(); ipc.Open.HasFunction = false; ipc.Search.HasFunction = false; b.Open(); Assert(!b.Search(10)); b.Open(); Assert(!b.Available); Equal(1, messages.Count); Equal(0, ipc.Search.Calls.Count); });
Check("DR 搜索异常不向交易队列传播", () => { var (b, ipc, messages) = Bridge(); ipc.Search.Callback = _ => throw new InvalidOperationException("unloaded"); Assert(!b.Search(10)); Equal(0u, b.SelectedItemId); Equal(1, messages.Count); });
Check("DR 窗口失败不重复发送已发出的物品查询", () => { var (b, ipc, messages) = Bridge(); ipc.Open.Callback = _ => throw new InvalidOperationException("window unavailable"); Assert(b.Search(10)); Equal(1, ipc.Search.Calls.Count); Equal(1, messages.Count); });
Check("DR 模块重新启用后可恢复联动", () => { var (b, ipc, _) = Bridge(); ipc.Search.HasFunction = false; Assert(!b.Search(10)); ipc.Search.HasFunction = true; Assert(b.Search(11)); Equal(11u, b.SelectedItemId); });
Check("DR 搜索被拒绝时允许原生回退", () => { var (b, ipc, _) = Bridge(); ipc.Search.Callback = _ => false; Assert(!b.Search(10)); Equal(0u, b.SelectedItemId); });
Check("DR 切换角色后不沿用旧显示物品", () => { var (b, _, _) = Bridge(); b.Search(10); b.Reset(); Equal(0u, b.SelectedItemId); Assert(!b.Search(0)); });

NativeListingChecks.Run(Check);
NativeRetainerOrderChecks.Run(Check);
ListingSortChecks.Run(Check);
NewListingChecks.Run(Check);
NewSaleEntryChecks.Run(Check);
ReturnInventoryChecks.Run(Check);
StackSaleChecks.Run(Check);
QualitySaleChecks.Run(Check);
RoseGoldSaleChecks.Run(Check);
SingleBatchMaterialChecks.Run(Check);
ConsolidateSaleChecks.Run(Check);
MoneyboxChecks.Run(Check);
InventorySaleChecks.Run(Check);
LowProfitChecks.Run(Check);
VendorPricingChecks.Run(Check);
CrystalPricingChecks.Run(Check);
CacheSaleChecks.Run(Check);
CacheReuseChecks.Run(Check);
HistoryPricingChecks.Run(Check);
HistorySelectionChecks.Run(Check);
WorldCacheChecks.Run(Check);
SaleConfirmationChecks.Run(Check);
MarketRegressionChecks.Run(Check);
BatchRepriceChecks.Run(Check);

Console.WriteLine($"\n{passed.Count} checks passed; 10000 randomized pricing cases passed.");
if (args.Length > 0)
    File.WriteAllText(args[0], System.Text.Json.JsonSerializer.Serialize(new
    {
        checked_at_utc = DateTimeOffset.UtcNow, passed = passed.Count, randomized_pricing_cases = 10000, checks = passed,
        scope = "Production Core (including ConsolidationPlanner quantity-group checks with empty inventory, ReturnedItemReceipt, paired NQ/HQ planning, multi-stack planning, cached physical-stack dispositions, StackSaleWorkflow, RepriceWorkflow, InventorySaleWorkflow entry consolidation, moneybox n*99+r grouping and ConsolidateSaleWorkflow), Configuration, MarketData (shared cached-pricing and explicit-preview query paths), DailyRoutinesMarketBoard, NativeMarketListing, NativeRetainerListingOrder, NativeRetainerSellListValues, NativeInventorySources and NativeSaleDialog sources compiled directly. Listing conversion, ordering, sale source routing and input verification use installed FFXIVClientStructs value types without native calls. IPC, packets, inventory moves, withdrawals, queries and confirmation dispatch are doubled; native hooks, GameAccess mutations and live game/native UI are not executed by this suite."
    }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
