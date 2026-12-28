using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AutoMarket.Game;

internal sealed unsafe partial class MarketAutomation
{
    public void Reprice(IEnumerable<MarketItem> items, uint? manual = null)
    {
        var snapshot = items.ToArray();
        if (snapshot.Length == 0 || !Begin(automaticReprice: manual == null)) return;
        Queue.Add(RepriceSteps(snapshot, manual).ToArray());
    }
    private IEnumerable<WorkStep> RepriceSteps(IEnumerable<MarketItem> items, uint? manual = null)
    {
        var selected = items.ToArray();
        yield return new("等待游戏出售列表顺序", () =>
        {
            // Freeze the visible order once per retainer batch. Price updates can rebuild
            // the UI list; queued operations still identify their original inventory slots.
            if (!GameAccess.TryOrderListings(selected, out var ordered)) return false;
            Queue.Prepend(new RepriceWorkflow(this, config.TimeoutSeconds * 1000).Build(ordered, manual));
            return true;
        }, config.TimeoutSeconds * 1000, IntervalMs: 0, ContinueImmediately: true);
    }
    MarketItem IRepriceOperations.RequireListing(MarketItem item) => GameAccess.RequireListing(item);
    IReadOnlyList<ItemKey> IRepriceOperations.TryConsolidate(MarketItem item)
    {
        var operations = new ConsolidateSaleOperations(this, item.RetainerId);
        var plan = ConsolidationPlanner.Create(config.Rule, item, operations.Inventory(), operations.Listings());
        if (plan == null) return [];
        if (!SaleGuardAvailable) throw new InvalidOperationException("自动上架保护不可用，无法执行收回重卖");
        Queue.Prepend(new ConsolidateSaleWorkflow(Queue, operations,
            config.TimeoutSeconds * 1000).Build(item, plan));
        return plan.Keys;
    }
    IEnumerable<WorkStep> IRepriceOperations.Query(uint itemId) => Query(itemId);
    MarketQuote? IRepriceOperations.Quote(ItemKey key) => data.Quote(key);
    ItemRule IRepriceOperations.Rule(ItemKey key) => config.Rule(key);
    LowProfitPolicy? IRepriceOperations.LowProfitPolicy => config.GetLowProfitPolicy();
    void IRepriceOperations.SetPrice(MarketItem item, uint price) => GameAccess.SetPrice(item, price);
    void IRepriceOperations.HandleRuleAction(MarketItem item, PriceDecision decision) =>
        Queue.Prepend(ReturnSteps(item, decision.Action, decision.LowProfit));
    void IRepriceOperations.CancelQuery() => data.Cancel();
    void IRepriceOperations.Log(string message) => log(message);

    private sealed class ConsolidateSaleOperations(MarketAutomation owner, ulong retainer, bool autoPrice = true,
        Action<ItemKey>? skipped = null, Func<BagItem, bool>? includeOther = null) : IInventorySaleOperations
    {
        private uint? fixedPrice;
        private void RequireMarket()
        {
            GameAccess.RequireRetainer(retainer);
            if (!GameAccess.MarketLoaded) throw new InvalidOperationException("雇员出售品列表已关闭");
        }
        public IReadOnlyList<BagItem> Inventory()
        {
            RequireMarket();
            // Missing container data is not an empty inventory. Capture a complete
            // baseline so existing stock cannot be mistaken for a withdrawal receipt.
            if (!GameAccess.TryReadReturnInventory(NativeInventorySources.Bags(), out var inventory))
                throw new InvalidOperationException("玩家背包数据尚未完整，已停止收回重卖，请稍后重试");
            return inventory;
        }
        public IReadOnlyList<MarketItem> Listings() { RequireMarket(); return GameAccess.Listings(); }
        public void Withdraw(MarketItem item) { RequireMarket(); GameAccess.ReturnItem(item, true); }
        public IEnumerable<WorkStep> Relist(BagItem source, IReadOnlyList<ItemKey> qualities) =>
            owner.StackSaleSteps(retainer, source, false, autoPrice, skipped, allMatching: true,
                includeOther: x => qualities.Contains(x.Key), fixedPrice: fixedPrice);
        public IEnumerable<WorkStep> SellInventory(BagItem source, bool dialogOpen) =>
            owner.StackSaleSteps(retainer, source, dialogOpen, autoPrice, skipped, includeOther: includeOther);
        public void PrepareConsolidation(BagItem source, bool dialogOpen)
        {
            RequireMarket();
            if (!owner.SaleGuardAvailable) throw new InvalidOperationException("自动上架保护不可用，无法执行收回重卖");
            if (!dialogOpen) return;
            if (!GameAccess.DialogMatches(source)) throw new InvalidOperationException("待出售的上架窗口已改变");
            if (!autoPrice) fixedPrice = (uint)Math.Max(1, GameAccess.ReadSaleDialog().AgentPrice);
            owner.CloseNewDialog(retainer, source);
        }
        public bool ReadyToConsolidate()
        {
            RequireMarket();
            return !GameAccess.Ready("RetainerSell");
        }
        public void Log(string message) => owner.log(message);
    }
    public void AllRetainers(bool listNew = false)
    {
        if (!Begin(automaticReprice: true)) return;
        if (!GameAccess.Ready("RetainerList")) { log("请先返回传唤铃的雇员列表"); return; }
        foreach (var retainer in GameAccess.Retainers().Where(x => !config.ExcludedRetainers.Contains(x.Id)))
        {
            if (!listNew && retainer.MarketCount == 0) continue;
            Queue.Add(
                Step($"进入雇员 {retainer.Name}", () => GameAccess.EnterRetainer(retainer)),
                Step("等待雇员交互菜单", () =>
                {
                    if (GameAccess.Ready("SelectString") && GameAccess.ActiveRetainer == retainer.Id) return true;
                    AdvanceRetainerTalk(); return false;
                }),
                Step("进入玩家物品出售界面", () => { GameAccess.RequireRetainer(retainer.Id); return GameAccess.OpenSellMenu(); }),
                Step("等待雇员出售品数据", () => GameAccess.ActiveRetainer == retainer.Id && GameAccess.MarketLoaded),
                Once($"处理 {retainer.Name}", () =>
                {
                    var steps = RepriceSteps(GameAccess.Listings()).ToList();
                    if (listNew) steps.Add(Once("开始规则上架", () => AutoListNext(retainer.Id, false, [], 0)));
                    Queue.Prepend(steps);
                }),
                Once("关闭出售品列表", () => { GameAccess.RequireRetainer(retainer.Id); if (GameAccess.Ready("RetainerSellList")) GameAccess.Callback(GameAccess.Addon("RetainerSellList"), -1); }),
                Step("返回雇员列表", () =>
                {
                    if (GameAccess.Ready("RetainerList")) return true;
                    if (GameAccess.Ready("SelectYesno")) throw new InvalidOperationException("出现额外确认窗口，请手动处理");
                    if (GameAccess.Ready("SelectString")) GameAccess.Callback(GameAccess.Addon("SelectString"), -1);
                    else AdvanceRetainerTalk();
                    return false;
                }));
        }
        if (!Busy) log("没有需要处理的雇员");
    }
    private static void AdvanceRetainerTalk()
    {
        if (!GameAccess.AtBell || !GameAccess.Ready("Talk")) return;
        var a = GameAccess.Addon("Talk");
        var evt = new AtkEvent { Listener = (AtkEventListener*)a, State = new() { StateFlags = (AtkEventStateFlags)132 }, Target = &AtkStage.Instance()->AtkEventTarget };
        var eventData = new AtkEventData();
        a->ReceiveEvent(AtkEventType.MouseClick, 0, &evt, &eventData);
    }
    public void InspectPrice(ItemKey key)
    {
        if (!Begin()) return;
        Queue.Add(Query(key.Id, preview: true).Concat([Once("显示参考价", () =>
        {
            var q = data.Quote(key); log($"{GameAccess.ItemName(key.Id)}：{(q == null ? "没有可用行情" : $"{q.Price:N0} 金币，{q.Source}")}");
        })]).ToArray());
    }}
