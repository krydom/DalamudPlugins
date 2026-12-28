using AutoMarket.Core;

namespace AutoMarket.Game;

internal sealed unsafe partial class MarketAutomation : IRepriceOperations
{
    private readonly Configuration config;
    private readonly MarketData data;
    private readonly Action<string> log;
    private readonly Action<string> dispositionLog;
    private readonly Action<string>? diagnostic;
    private bool highlightCompletion;
    private long frame;
    public WorkQueue Queue { get; } = new(() => Environment.TickCount64);
    public bool Busy => Queue.Busy;
    public string Status => Queue.Status;
    public MarketAutomation(Configuration config, MarketData data, Action<string> log, Action<string> dispositionLog, Action<string>? diagnostic = null)
    {
        this.config = config; this.data = data; this.log = log; this.dispositionLog = dispositionLog;
        this.diagnostic = diagnostic;
        Queue.Failed += message => { CancelWork(); log("已停止：" + message); };
        Queue.Completed += () =>
        {
            ResetSaleState();
            // Reuse the automatic-sale color while respecting ordinary notification preferences.
            var completionLog = highlightCompletion && config.Notify ? dispositionLog : log;
            highlightCompletion = false;
            completionLog("本次任务完成");
        };
    }
    private WorkStep Step(string name, Func<bool> tick) => new(name, tick, config.TimeoutSeconds * 1000);
    private WorkStep Once(string name, Action action) => Step(name, () => { action(); return true; });
    private bool Begin(bool automaticReprice = false)
    {
        if (Busy) { log("当前任务尚未结束"); return false; }
        if (!GameAccess.AtBell) { log("请先在传唤铃打开雇员界面"); return false; }
        highlightCompletion = automaticReprice;
        scriptedDialog = null;
        singleBatchSalePlans.Clear();
        Queue.IntervalMs = config.ActionDelayMs;
        return true;
    }
    private void CancelWork()
    {
        highlightCompletion = false;
        Queue.Cancel(); data.Cancel(); ResetSaleState();
    }
    public void Stop(string reason = "已停止") { suppressNewDialog = true; CancelWork(); log(reason); }
    public void Update()
    {
        frame++;
        if (!Busy) return;
        if (!GameAccess.AtBell) { Stop("已离开雇员界面，停止任务"); return; }
        Queue.Tick();
    }
    private IEnumerable<WorkStep> Query(uint itemId, bool preview = false) =>
        data.QuerySteps(itemId, GameAccess.ItemName(itemId), config.TimeoutSeconds * 1000, preview);
}
