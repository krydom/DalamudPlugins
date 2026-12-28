using AutoCarrot.Core;
using AutoCarrot.Game;
using AutoCarrot.UI;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Plugin.Ipc;

namespace AutoCarrot;

public sealed class Plugin : IDalamudPlugin
{
    internal Configuration Config { get; }
    internal IReadOnlyList<Waypoint> Points { get; }
    internal HuntEngine Engine { get; }
    internal bool Running => Engine.Running;
    internal bool Paused => Engine.Paused;
    internal string Status => Engine.Status;
    internal WorldSnapshot Snapshot { get; private set; } = new();
    internal bool NavReady => Engine.UsingGroundNavigation ? groundNavigation.IsReady : navigation.IsReady;
    internal string MovementDescription => Engine.UsingGroundNavigation ? "魔路传送后 vnavmesh 骑乘取宝" : navigation.Description;
    internal List<string> History { get; } = [];
    private readonly GameAccess game = new();
    private readonly NavigationController groundNavigation;
    private readonly UndergroundNavigation underground;
    private readonly DailyRoutinesMovement movementRuntime;
    private readonly PreferredNavigation navigation;
    // Older callers poll these endpoints whenever this plugin is loaded.
    // Reply idle so they keep control without starting a task or changing settings.
    private readonly ICallGateProvider<bool, bool, int> entryPulse;
    private readonly ICallGateProvider<string> entryStatus;
    private readonly MainWindow window;
    private readonly StreamWriter? diagnostic;
    private long nextUpdate;
    private bool disposed;
    private bool idleLandingDiagnosticWritten;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        pluginInterface.Create<Services>();
        Config = pluginInterface.GetPluginConfig() as Configuration ?? new();
        var oldConfigVersion = Config.Version;
        Config.Normalize();
        if (Config.Version != oldConfigVersion) pluginInterface.SavePluginConfig(Config);
        Points = RouteCatalog.Load();
        groundNavigation = new(new VnavmeshService(pluginInterface));
        movementRuntime = new();
        underground = new(movementRuntime);
        navigation = new(underground, groundNavigation);
        try
        {
            diagnostic = Diagnostics.DiagnosticLog.Open(pluginInterface.GetPluginConfigDirectory(), Environment.ProcessId, out var path);
            Services.Log.Information("AutoCarrot 诊断日志：{Path}，进程 {ProcessId}", path, Environment.ProcessId);
        }
        catch (Exception ex) { Services.Log.Warning(ex, "无法创建诊断日志"); }
        Engine = new(game, navigation, groundNavigation, new SouthConduitMenu(), () => Environment.TickCount64, WriteLog);
        entryPulse = pluginInterface.GetIpcProvider<bool, bool, int>("AutoCarrot.PotEntry.Pulse.v1");
        entryStatus = pluginInterface.GetIpcProvider<string>("AutoCarrot.PotEntry.Status.v1");
        entryPulse.RegisterFunc(static (_, _) => 0);
        entryStatus.RegisterFunc(static () => "AutoCarrot 仅提供自动胡萝卜巡查");
        window = new(this);
        Services.Commands.AddHandler("/autocarrot", new CommandInfo(OnCommand)
        { HelpMessage = "自动胡萝卜巡查  start 开始 / pause 暂停 / resume 继续 / stop 停止 / status 状态" });
        Services.Framework.Update += OnUpdate;
        Services.ClientState.TerritoryChanged += OnTerritoryChanged;
        pluginInterface.UiBuilder.Draw += window.Draw;
        pluginInterface.UiBuilder.OpenMainUi += OpenUi;
        pluginInterface.UiBuilder.OpenConfigUi += OpenUi;
        WriteLog($"AutoCarrot 1.3.12 已加载，进程 {Environment.ProcessId}。胡萝卜额外落地等待 {Config.Options.CarrotGroundWaitMilliseconds} 毫秒。15 号点固定原地亚返回，其他点落地失败后经魔路传送并骑乘取宝。");
    }
    private void OpenUi() => window.IsOpen = true;
    internal void Save() { Config.Normalize(); Services.PluginInterface.SavePluginConfig(Config); }
    internal void Start()
    {
        if (Running) return;
        try
        {
            if (Config.Options.PreferUnderground) movementRuntime.Prepare();
            navigation.Configure(Config.Options.PreferUnderground, movementRuntime.UnavailableReason);
            WriteLog($"移动方式：{navigation.Description}");
            WriteLog($"空点立即切换；每轮结束等待 {Config.Options.RespawnWaitSeconds} 秒");
            if (navigation.UsesUnderground)
                WriteLog("遁地速度：骑乘 24 / 步行 12，按 DR 游戏帧时间移动；每帧最多步进一次，卡顿不补移；沿途不检查地面射线");
            Snapshot = game.Read(movementRuntime.HasLease);
            if (!Engine.Start(Snapshot, Points.Where(p => !Config.DisabledPoints.Contains(p.Id)).ToArray(), Config.Options))
                Services.Chat.PrintError($"[AutoCarrot] {Engine.Status}");
        }
        catch (Exception ex) { HandleError(ex); }
    }
    internal void Stop() => Engine.Stop();
    internal void SetPaused(bool value) => Engine.SetPaused(value);
    private void OnTerritoryChanged(uint territory)
    {
        if (territory == Ids.Territory)
        {
            OpenUi();
            WriteLog("进入南岛，已自动打开插件界面");
        }
    }
    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "start": Start(); break;
            case "stop": Stop(); break;
            case "pause": SetPaused(true); break;
            case "resume": SetPaused(false); break;
            case "status": Services.Chat.Print($"[AutoCarrot] {Engine.Status}，剩余好运胡萝卜 {Snapshot.Carrots} 根"); break;
            default: window.IsOpen = !window.IsOpen; break;
        }
    }
    private void OnUpdate(IFramework framework)
    {
        if (disposed || Environment.TickCount64 < nextUpdate) return;
        nextUpdate = Environment.TickCount64 + (Running ? 0 : 100);
        try
        {
            Snapshot = game.Read(movementRuntime.HasLease);
            if (!idleLandingDiagnosticWritten && !Running && Snapshot.LoggedIn && Snapshot.Territory == Ids.Territory &&
                Snapshot.MovementRestricted && LandingRecovery.IsWithinRecoveryArea(Snapshot.Position, new(-400.528f, 2.999999f, -518.3032f)))
            {
                idleLandingDiagnosticWritten = true;
                try
                {
                    if (movementRuntime.Ready || movementRuntime.Prepare())
                        WriteLog("[停止后落地诊断] " + movementRuntime.LandingState);
                }
                catch (Exception ex) { Services.Log.Warning(ex, "读取停止后落地诊断失败"); }
            }
            var wasRunning = Engine.Running;
            Engine.Tick(Snapshot);
            if (wasRunning && !Engine.Running) Services.Chat.Print($"[AutoCarrot] {Engine.Status}");
        }
        catch (Exception ex) { HandleError(ex); nextUpdate = Environment.TickCount64 + 3000; }
    }
    private void HandleError(Exception ex)
    {
        Services.Log.Error(ex, "AutoCarrot 执行失败");
        try { Engine.Stop($"异常停止：{ex.Message}"); } catch { /* Keep event handler contained. */ }
        Services.Chat.PrintError($"[AutoCarrot] 已停止：{ex.Message}");
    }
    internal void WriteLog(string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
        History.Add(line);
        if (History.Count > 250) History.RemoveAt(0);
        Services.Log.Information("{Message}", message);
        try { diagnostic?.WriteLine(line); } catch { /* File logging cannot interrupt a hunt. */ }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Services.Framework.Update -= OnUpdate;
        Services.ClientState.TerritoryChanged -= OnTerritoryChanged;
        Services.PluginInterface.UiBuilder.Draw -= window.Draw;
        Services.PluginInterface.UiBuilder.OpenMainUi -= OpenUi;
        Services.PluginInterface.UiBuilder.OpenConfigUi -= OpenUi;
        Services.Commands.RemoveHandler("/autocarrot");
        entryPulse.UnregisterFunc(); entryStatus.UnregisterFunc();
        try { Engine.Stop("插件已卸载"); }
        finally
        {
            try { underground.Dispose(); }
            finally
            {
                try { movementRuntime.Dispose(); }
                finally { groundNavigation.Dispose(); diagnostic?.Dispose(); }
            }
        }
    }
}
