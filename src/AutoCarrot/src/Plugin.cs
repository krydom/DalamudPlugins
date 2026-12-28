using AutoCarrot.Core;
using AutoCarrot.Game;
using AutoCarrot.UI;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Plugin.Ipc;

namespace AutoCarrot;

public sealed class Plugin : IDalamudPlugin, IEntryTreasureActions
{
    internal Configuration Config { get; }
    internal IReadOnlyList<Waypoint> Points { get; }
    internal HuntEngine Engine { get; }
    internal TreasureEngine Treasures { get; }
    internal IReadOnlyList<TreasurePoint> TreasurePoints { get; }
    internal bool Running => Engine.Running || Treasures.Running || entry.Busy;
    internal bool EntryRunning => entry.Busy;
    internal bool Paused => Treasures.Running ? Treasures.Paused : Engine.Paused;
    internal bool ShowingTreasures { get; private set; }
    internal string Status => entry.Busy || entry.Phase == EntryPhase.Failed ? entry.Status : ShowingTreasures ? Treasures.Status : Engine.Status;
    internal WorldSnapshot Snapshot { get; private set; } = new();
    internal bool NavReady => Engine.OnGroundDetour ? groundNavigation.IsReady : navigation.IsReady;
    internal string MovementDescription => Engine.OnGroundDetour ? "15 号点 · 魔路传送后 vnavmesh 骑乘" : navigation.Description;
    internal List<string> History { get; } = [];
    private readonly GameAccess game = new();
    private readonly NavigationController groundNavigation;
    private readonly UndergroundNavigation underground;
    private readonly DailyRoutinesMovement movementRuntime;
    private readonly PreferredNavigation navigation;
    private readonly TreasureGameAccess treasureGame;
    private readonly SouthHornEntryGate entryGate;
    private readonly EntryTreasureCoordinator entry;
    private readonly DailyRoutinesTreasureBridge drTreasures;
    private readonly ICallGateProvider<bool, bool, int> entryPulse;
    private readonly ICallGateProvider<string> entryStatus;
    private bool entryOwnCheck;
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
        TreasurePoints = TreasureRoute.Load();
        treasureGame = new(movementRuntime);
        entryGate = new(Services.ClientState.TerritoryType, Services.ClientState.IsLoggedIn);
        try
        {
            diagnostic = Diagnostics.DiagnosticLog.Open(pluginInterface.GetPluginConfigDirectory(), Environment.ProcessId, out var path);
            Services.Log.Information("AutoCarrot 诊断日志：{Path}，进程 {ProcessId}", path, Environment.ProcessId);
        }
        catch (Exception ex) { Services.Log.Warning(ex, "无法创建诊断日志"); }
        Engine = new(game, navigation, groundNavigation, new SouthConduitMenu(), () => Environment.TickCount64, WriteLog);
        Treasures = new(treasureGame, game, navigation, () => Environment.TickCount64, WriteLog);
        drTreasures = new(() => Services.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "DailyRoutines" && p.IsLoaded),
            groundNavigation, WriteLog);
        entry = new(this, () => Environment.TickCount64, WriteLog);
        entryPulse = pluginInterface.GetIpcProvider<bool, bool, int>("AutoCarrot.PotEntry.Pulse.v1");
        entryStatus = pluginInterface.GetIpcProvider<string>("AutoCarrot.PotEntry.Status.v1");
        entryPulse.RegisterFunc(OnEntryPulse);
        entryStatus.RegisterFunc(() => entry.Status);
        window = new(this);
        Services.Commands.AddHandler("/autocarrot", new CommandInfo(OnCommand)
        { HelpMessage = "新月岛：start 胡萝卜；treasure 检查银铜箱并按满箱条件跑刀；pause / resume / stop / status" });
        Services.Framework.Update += OnUpdate;
        Services.ClientState.TerritoryChanged += OnTerritoryChanged;
        pluginInterface.UiBuilder.Draw += window.Draw;
        pluginInterface.UiBuilder.OpenMainUi += OpenUi;
        pluginInterface.UiBuilder.OpenConfigUi += OpenUi;
        WriteLog($"AutoCarrot 1.3.11 已加载；进程 {Environment.ProcessId}；进入南岛自动打开界面；南岛入场检查{(Config.CheckTreasuresOnEntry ? "已开启" : "已关闭")}；胡萝卜额外落地等待 {Config.Options.CarrotGroundWaitMilliseconds} 毫秒；按游戏动作可用状态使用道具；途中优先处理更近胡萝卜，开箱后恢复原目标与巡查路线；15 号点原地亚返回，经魔路传送后用 vnavmesh 骑乘取宝");
        Services.Framework.RunOnFrameworkThread(() =>
        {
            if (disposed) return;
            try { WriteLog("[联动接口检查] " + drTreasures.Inspect()); }
            catch (Exception ex) { WriteLog("[联动接口检查] " + (ex.InnerException ?? ex).Message); }
        });
    }
    private void OpenUi() => window.IsOpen = true;
    internal void Save() { Config.Normalize(); Services.PluginInterface.SavePluginConfig(Config); }
    internal void Start()
    {
        if (Running) return;
        ShowingTreasures = false;
        entryGate.Cancel();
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
    internal void StartTreasures(TreasureStartMode mode = TreasureStartMode.CheckFullness)
    {
        if (Running) return;
        ShowingTreasures = true;
        entryGate.Cancel();
        try
        {
            if (!movementRuntime.Prepare() || !movementRuntime.TreasureReady)
            {
                var reason = string.IsNullOrWhiteSpace(movementRuntime.UnavailableReason) ? "银铜箱开箱接口尚未就绪" : movementRuntime.UnavailableReason;
                Treasures.Stop($"银铜箱任务未启动：DR {reason}");
                Services.Chat.PrintError($"[AutoCarrot] {Treasures.Status}");
                return;
            }
            navigation.Configure(true, movementRuntime.UnavailableReason);
            Snapshot = game.Read(movementRuntime.HasLease);
            if (!Treasures.Start(treasureGame.Read(Snapshot, false), TreasurePoints, Config.Options, mode))
                Services.Chat.PrintError($"[AutoCarrot] {Treasures.Status}");
        }
        catch (Exception ex) { HandleError(ex); }
    }
    internal void Stop()
    {
        entryGate.Cancel();
        if (entry.Busy) { entry.Fail("用户停止了进岛跑刀，撒娇罐同步停止"); return; }
        if (Treasures.Running) Treasures.Stop();
        else Engine.Stop();
    }
    internal void SetPaused(bool value)
    {
        if (entry.Busy) return; // DR routes are cancellable, not resumable.
        if (Treasures.Running) Treasures.SetPaused(value);
        else Engine.SetPaused(value);
    }
    private void OnTerritoryChanged(uint territory)
    {
        if (territory == Ids.Territory)
        {
            OpenUi();
            WriteLog("进入南岛，已自动打开插件界面");
        }
        entryGate.TerritoryChanged(territory);
        entry.TerritoryChanged(territory);
    }
    private int OnEntryPulse(bool enabled, bool canStart)
    {
        try
        {
            if (!enabled) entryGate.Cancel();
            if (enabled && !entry.Enabled)
            {
                Config.CheckTreasuresOnEntry = true;
                Save();
                entryGate.Cancel();
                WriteLog("撒娇罐已开启：同时开启南岛入场满箱检查；北岛满箱按外环、内环执行");
            }
            return entry.Pulse(enabled, canStart, game.Read(movementRuntime.HasLease));
        }
        catch (Exception ex) { entry.Fail("联动请求失败：" + ex.Message); return 3; }
    }
    bool IEntryTreasureActions.OtherRunning => Engine.Running || Treasures.Running;
    bool IEntryTreasureActions.BeginCheck(bool north)
    {
        if (Engine.Running || Treasures.Running) return false;
        entryGate.Cancel(); ShowingTreasures = true;
        if (!north)
        {
            if (!movementRuntime.Prepare() || !movementRuntime.TreasureReady)
            { Treasures.Stop("DR 银铜宝箱接口未就绪：" + movementRuntime.UnavailableReason); return false; }
            navigation.Configure(true, movementRuntime.UnavailableReason);
        }
        entryOwnCheck = true;
        return Treasures.Start(treasureGame.Read(game.Read(movementRuntime.HasLease), false), TreasurePoints, Config.Options,
            north ? TreasureStartMode.SurveyOnly : TreasureStartMode.CheckFullness);
    }
    EntryWork IEntryTreasureActions.CheckState => EntryWork.From(Treasures);
    void IEntryTreasureActions.PrepareNorth() => drTreasures.Prepare();
    bool IEntryTreasureActions.Teleport(uint placeNameId, WorldSnapshot world) => drTreasures.Teleport(placeNameId, world);
    void IEntryTreasureActions.UpdateTeleport(WorldSnapshot world) => drTreasures.UpdateTeleport(world);
    bool IEntryTreasureActions.TeleportBusy => drTreasures.TeleportBusy;
    bool IEntryTreasureActions.StartRoute(bool outer) => drTreasures.StartRoute(outer);
    DrRouteState IEntryTreasureActions.RouteState => drTreasures.RouteState;
    void IEntryTreasureActions.StopOwned()
    {
        try { if (entryOwnCheck && Treasures.Running) Treasures.Stop("进岛检查或跑刀已停止"); }
        finally { entryOwnCheck = false; drTreasures.Dispose(); }
    }
    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "start": Start(); break;
            case "treasure": StartTreasures(); break;
            case "stop": Stop(); break;
            case "pause": SetPaused(true); break;
            case "resume": SetPaused(false); break;
            case "status": Services.Chat.Print($"[AutoCarrot] 胡萝卜：{Engine.Status}；银铜箱：{Treasures.Status}；撒娇罐联动：{entry.Status}"); break;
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
            if (entry.Enabled) entryGate.Cancel();
            else if (entryGate.Consume(Snapshot, Config.CheckTreasuresOnEntry, Running)) StartTreasures();
            var wasTreasureRunning = Treasures.Running;
            if (wasTreasureRunning)
            {
                Treasures.Tick(treasureGame.Read(Snapshot, Treasures.Phase is TreasurePhase.Traveling or TreasurePhase.Opening));
                if (!Treasures.Running) Services.Chat.Print($"[AutoCarrot] {Treasures.Status}");
            }
            var wasRunning = Engine.Running;
            Engine.Tick(Snapshot);
            if (wasRunning && !Engine.Running) Services.Chat.Print($"[AutoCarrot] {Engine.Status}");
            entry.Tick(Snapshot);
        }
        catch (Exception ex) { HandleError(ex); nextUpdate = Environment.TickCount64 + 3000; }
    }
    private void HandleError(Exception ex)
    {
        Services.Log.Error(ex, "AutoCarrot 执行失败");
        try { Engine.Stop($"异常停止：{ex.Message}"); } catch { /* Keep event handler contained. */ }
        try { Treasures.Stop($"银铜箱异常停止：{ex.Message}"); } catch { /* Release both owners on errors. */ }
        entryGate.Cancel();
        if (entry.Busy) entry.Fail("AutoCarrot 异常停止：" + ex.Message);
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
        entry.Cancel("AutoCarrot 已卸载，已停止联动任务");
        try
        {
            try { treasureGame.Dispose(); }
            finally { Treasures.Stop("银铜箱插件已卸载"); Engine.Stop("插件已卸载"); }
        }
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
