using System.Collections.Concurrent;
using AutoRetainerCollect.Core;
using AutoRetainerCollect.Game;
using AutoRetainerCollect.UI;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace AutoRetainerCollect;

public sealed class Plugin : IDalamudPlugin
{
    internal Configuration Config { get; }
    internal CollectEngine Engine { get; }
    internal GameFrame Frame { get; private set; } = new();
    internal List<string> History { get; } = [];
    internal static string Version => typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "unknown";
    private readonly GameAccess game;
    private readonly MainWindow window;
    private readonly ConcurrentQueue<Action> requests = new();
    private readonly string logPath;
    private bool fileLogUnavailable;
    private long nextRead;
    private string lastDialogState = "";
    private volatile bool disposed;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        pluginInterface.Create<Services>();
        Config = pluginInterface.GetPluginConfig() as Configuration ?? new();
        var previousConfigVersion = Config.Version;
        Config.Normalize();
        if (Config.Version != previousConfigVersion) pluginInterface.SavePluginConfig(Config);
        logPath = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "AutoRetainerCollect.log");
        game = new();
        Engine = new(game, Config.Options, () => Environment.TickCount64, WriteLog);
        window = new(this);
        foreach (var command in new[] { "/arcollect", "/autoretainercollect" })
            Services.Commands.AddHandler(command, new CommandInfo(OnCommand)
            { HelpMessage = "自动收放雇员面板。start：收放一次；auto on/off：自动收放；stop：停止；status：查看状态。" });
        Services.Framework.Update += Update;
        pluginInterface.UiBuilder.Draw += Draw;
        pluginInterface.UiBuilder.OpenMainUi += Open;
        pluginInterface.UiBuilder.OpenConfigUi += Open;
        WriteLog($"AutoRetainerCollect v{Version} 已加载；额外操作间隔 {Config.Options.ActionDelayMs} 毫秒");
    }

    private void Open() => window.IsOpen = true;
    private void Draw() => window.Draw();
    internal void Request(Action action) { if (!disposed) requests.Enqueue(action); }
    internal void Start() => Request(() => Engine.Start(Frame));
    internal void Stop() => Request(() =>
    {
        Config.Options.Automatic = false;
        Engine.Stop();
        Save();
    });
    internal void SetAutomatic(bool value) => Request(() =>
    {
        Config.Options.Automatic = value;
        if (value) { Engine.ResumeAutomatic(); WriteLog("自动收放已开启；在传唤铃列表等待即可"); }
        else Engine.Stop("自动收放已关闭");
        Save();
    });
    internal void Save() { Config.Normalize(); Services.PluginInterface.SavePluginConfig(Config); }

    private void OnCommand(string command, string arguments)
    {
        switch (arguments.Trim().ToLowerInvariant())
        {
            case "start": Start(); break;
            case "stop": Stop(); break;
            case "auto on": SetAutomatic(true); break;
            case "auto off": SetAutomatic(false); break;
            case "status": Request(() => Services.Chat.Print($"[AutoRetainerCollect] {Engine.Status}；本轮完成 {Engine.Completed} 名")); break;
            default: Open(); break;
        }
    }

    private void Update(IFramework framework)
    {
        if (disposed) return;
        var now = Environment.TickCount64;
        // Active work observes readiness each framework frame, like DR's task queue.
        // Keep the idle overlay refresh at 100 ms.
        if (!Engine.Busy && now < nextRead && requests.IsEmpty) return;
        nextRead = now + 100;
        try
        {
            Frame = game.Read();
            // UI and commands enqueue requests; all native actions run here.
            for (var i = 0; i < 32 && requests.TryDequeue(out var action); i++) action();
            LogDialogState();
            Engine.Tick(Frame);
        }
        catch (Exception e)
        {
            Frame = new();
            if (!Engine.Suspended) Engine.Stop("读取游戏状态失败：" + e.Message);
            Services.Log.Error(e, "AutoRetainerCollect update failed");
        }
    }

    private void LogDialogState()
    {
        if (Engine.Stage is not (CollectStage.WaitResult or CollectStage.WaitAsk))
        { lastDialogState = ""; return; }
        var f = Frame;
        var state = $"stage={Engine.Stage}, active={f.ActiveRetainerId:X}, list={f.ListReady}, " +
            $"result={f.ResultReady}, resultMode={f.ResultMode}, resultTask={f.ResultVentureId}, reassign={f.ResultReassignEnabled}, " +
            $"ask={f.AskReady}, askTask={f.AskVentureId}, assign={f.AskAssignEnabled}";
        if (state == lastDialogState) return;
        lastDialogState = state;
        RecordLog("[诊断] " + state, false);
    }

    private void WriteLog(string text) => RecordLog(text, true);

    private void RecordLog(string text, bool notify)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {text}";
        lock (History)
        {
            History.Add(line);
            if (History.Count > 250) History.RemoveAt(0);
        }
        Services.Log.Information("{Message}", text);
        if (notify && Config.ChatNotifications) Services.Chat.Print($"[AutoRetainerCollect] {text}");
        if (fileLogUnavailable) return;
        try
        {
            if (File.Exists(logPath) && new FileInfo(logPath).Length > 2 * 1024 * 1024)
                File.Move(logPath, logPath + ".previous", true);
            File.AppendAllText(logPath, line + Environment.NewLine);
        }
        catch (Exception e) { fileLogUnavailable = true; Services.Log.Warning(e, "Could not write AutoRetainerCollect log"); }
    }

    public void Dispose()
    {
        disposed = true;
        Services.Framework.Update -= Update;
        Services.PluginInterface.UiBuilder.Draw -= Draw;
        Services.PluginInterface.UiBuilder.OpenMainUi -= Open;
        Services.PluginInterface.UiBuilder.OpenConfigUi -= Open;
        Services.Commands.RemoveHandler("/arcollect");
        Services.Commands.RemoveHandler("/autoretainercollect");
        requests.Clear();
        Engine.Stop("AutoRetainerCollect 已卸载，待执行操作已取消");
        Save();
    }
}
