// Only external IPC/logging boundaries are doubled. The production bridge is compiled unchanged.
namespace Dalamud.Plugin.Ipc
{
    internal interface ICallGateSubscriber<T, TResult>
    {
        bool HasFunction { get; }
        TResult InvokeFunc(T arg);
    }
}

namespace AutoMarket
{
    internal static class Services
    {
        public static FakeIpc PluginInterface { get; set; } = new();
        public static FakeLog Log { get; } = new();
        public static FakeMarketBoard MarketBoard { get; set; } = new();
    }
    internal sealed class FakeLog
    {
        public void Debug(Exception exception, string message) { }
        public void Debug(string message) { }
        public void Warning(string message) { }
    }
    internal sealed class FakeGate<T> : Dalamud.Plugin.Ipc.ICallGateSubscriber<T, bool>
    {
        public bool HasFunction { get; set; } = true;
        public List<T> Calls { get; } = [];
        public Func<T, bool> Callback { get; set; } = _ => true;
        public bool InvokeFunc(T arg) { Calls.Add(arg); return Callback(arg); }
    }
    internal sealed class FakeIpc
    {
        public FakeGate<uint> Search { get; } = new();
        public FakeGate<bool?> Open { get; } = new();
        public Dalamud.Plugin.Ipc.ICallGateSubscriber<T, TResult> GetIpcSubscriber<T, TResult>(string name)
        {
            object gate = name switch
            {
                "DailyRoutines.Modules.BetterMarketBoard.SearchItem" => Search,
                "DailyRoutines.Modules.BetterMarketBoard.ToggleOverlay" => Open,
                _ => throw new InvalidOperationException("Unexpected IPC name: " + name)
            };
            return (Dalamud.Plugin.Ipc.ICallGateSubscriber<T, TResult>)gate;
        }
    }
}
