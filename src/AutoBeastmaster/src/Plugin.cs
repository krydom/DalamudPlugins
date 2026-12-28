using AutoBeastmaster.Core;
using AutoBeastmaster.Game;
using AutoBeastmaster.UI;
using Dalamud.Configuration;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace AutoBeastmaster;

[Serializable]
internal sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public Options Options { get; set; } = new();
    public HashSet<int> Skip { get; set; } = [];
    public Dictionary<ulong, ulong> CaptureOnlyByCharacter { get; set; } = [];
    public ulong Selection => Catalog.All & ~Skip.Where(i => i is >= 1 and <= 50).Aggregate(0UL, (bits, i) => bits | (1UL << i));
}

public sealed class Plugin : IDalamudPlugin
{
    internal static string DisplayVersion { get; } = typeof(Plugin).Assembly.GetName().Version!.ToString(3);
    internal Configuration Config
    {
        get;
    }
    internal Runner? Task
    {
        get; private set;
    }
    internal World Frame { get; private set; } = new();
    internal bool Paused
    {
        get; private set;
    }
    internal string Status { get; private set; } = "就绪 · 选择运行方式";
    internal List<string> History { get; } = [];
    internal bool MovingReady => nav.IsReady;
    internal string LastSkill => actions.LastSkill;
    internal bool Running => Task != null || pending.HasValue;
    internal string Detail { get; private set; } = "";
    private readonly Panel panel;
    private readonly Client client = new();
    private readonly Navigator nav;
    private readonly Actions actions = new();
    private readonly Vnavmesh path;
    private long nextTick, lastSync;
    private Landing? landing;
    private uint lastZone;
    private ulong runOwner;
    private bool disposed;
    private (Mode mode, ulong mask, ulong spend, ulong owner)? pending;
    private KornagoShop? shop;
    private readonly List<string> commands = [];
    public Plugin(IDalamudPluginInterface pi)
    {
        pi.Create<S>();
        Catalog.Validate();
        Config = pi.GetPluginConfig() as Configuration ?? new();
        Config.Options ??= new();
        if (Config.Version < 2)
        {
            // The old default controlled the last refresh, not the first mark.
            if (Config.Options.CaptureHp == 15)
                Config.Options.CaptureHp = Options.DefaultCaptureHp;
            Config.Version = 2;
        }
        Config.Options.Normalize();
        Config.Skip ??= [];
        Config.CaptureOnlyByCharacter ??= [];
        path = new(pi);
        nav = new(path, Actions.TryJump, Log, Actions.TryMount);
        panel = new(this);
        foreach (var cmd in new[] { "/autobeastmaster", "/abm" })
            if (S.Commands.AddHandler(cmd, new CommandInfo(Command)
            {
                HelpMessage = "驯兽师面板 · start 联动 / level 练级 / catch [编号] 补图鉴 / duty 副本辅助 / pause / resume / stop / status"
            }))
                commands.Add(cmd);
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenMainUi += Open;
        pi.UiBuilder.OpenConfigUi += Open;
        S.Framework.Update += Update;
        S.Client.TerritoryChanged += ChangeArea;
        Log($"AutoBeastmaster {DisplayVersion} · {Catalog.Book.Length} 种魔兽 · {Catalog.Camps.Length} 个练级候选点");
    }
    private void Open() => panel.Open = true;
    private void Draw()
    {
        try
        {
            panel.Draw();
        }
        catch (Exception ex) { panel.Open = false; Error(ex); }
    }
    private void ChangeArea(uint _)
    {
        if (!Running)
            return;
        CancelMovement();
        actions.Reset();
    }
    private void Command(string command, string arg)
    {
        var parts = arg.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (parts.FirstOrDefault())
        {
            case null:
            case "ui":
                panel.Open = !panel.Open;
                break;
            case "start":
            case "auto":
                Start(Mode.Together);
                break;
            case "level":
                Start(Mode.Level);
                break;
            case "catch":
            case "book":
                if (parts.Length == 1)
                    Start(Mode.Collect);
                else if (parts.Length == 2 && int.TryParse(parts[1], out int n) && n is >= 1 and <= 50)
                    Start(Mode.Collect, n);
                else
                    S.Chat.PrintError("[AutoBeastmaster] 用法 /abm catch 或 /abm catch 1-50 中的一个编号");
                break;
            case "duty":
                Start(Mode.Duty);
                break;
            case "pause":
                Pause(true);
                break;
            case "resume":
                Pause(false);
                break;
            case "stop":
                ManualStop();
                break;
            case "status":
                S.Chat.Print($"[AutoBeastmaster] {Status}  {Detail}");
                break;
            default:
                S.Chat.Print("[AutoBeastmaster] /abm start | level | catch [编号] | duty | pause | resume | stop | status");
                break;
        }
    }
    internal void Save()
    {
        Config.Options.Normalize();
        S.Pi.SavePluginConfig(Config);
    }
    internal void SaveCaptureOnly(ulong character, ulong mask)
    {
        if (character == 0 || Config.CaptureOnlyByCharacter.GetValueOrDefault(character) == mask)
            return;
        if (mask == 0)
            Config.CaptureOnlyByCharacter.Remove(character);
        else
            Config.CaptureOnlyByCharacter[character] = mask;
        Save();
    }
    internal void Start(Mode mode, int specific = 0)
    {
        if (Running)
        {
            S.Chat.PrintError("[AutoBeastmaster] 请先停止当前任务");
            return;
        }
        pending = (mode, specific > 0 ? 1UL << specific : Config.Selection, 0, Frame.Owner);
        Status = "正在检查角色和运行条件";
        nextTick = 0;
    }
    internal void RequestExchange(ulong mask, bool after)
    {
        if (Running || mask == 0 || !Frame.BookReady || Frame.Owner == 0)
            return;
        pending = (after ? Mode.Together : Mode.Exchange, after ? Config.Selection : mask, mask, Frame.Owner);
        Status = "核对单次兑换范围";
        nextTick = 0;
    }
    private void Begin(World w, Mode mode, ulong mask, ulong spend, ulong owner)
    {
        pending = null;
        if (w.Loading || w.Owner == 0 || w.Job != 43)
        {
            Stop("请在登录并切换到驯兽师后启动");
            return;
        }
        if (w.Dead || w.Blocked || w.Busy || w.Casting)
        {
            Stop("请在存活、结束交互和读条后启动");
            return;
        }
        if (w.Duty != (mode == Mode.Duty))
        {
            Stop("野外模式需在副本外启动，副本辅助请入场后开启");
            return;
        }
        if (mode != Mode.Level && mask == 0)
        {
            Stop("请先在图鉴勾选至少一种魔兽");
            return;
        }
        if (spend != 0 && (owner != w.Owner || Exchange.Eligible(w, mask & spend, true) != spend || !Exchange.Funded(w, spend)))
        {
            Stop("兑换条件或余额变化，请重新核对清单");
            return;
        }
        Client.Verify();
        if (mode is Mode.Level or Mode.Together or Mode.Collect or Mode.Exchange)
        {
            try
            {
                if (path.Running || path.Pending || !path.Allowed)
                {
                    Stop("vnavmesh 正忙或已关闭移动。若确认是残留路径，可用 /vnav stop 后重新启动");
                    return;
                }
            }
            catch (Exception) { Stop("野外模式需要安装并启用 vnavmesh"); return; }
        }
        Save();
        actions.ClearSkill();
        Task = new(mode, Config.Options, w, mask, Log, spend, Config.CaptureOnlyByCharacter.GetValueOrDefault(w.Owner));
        Paused = false;
        if (spend != 0)
            Log($"本次允许兑换 {string.Join("、", Catalog.Book.Where(b => (spend & b.Bit) != 0).Select(b => b.Name))}");
        lastSync = 0;
        lastZone = w.Zone;
        runOwner = w.Owner;
        Status = $"已开始 · {Task.Purpose}";
        Log($"{Status} · Lv.{w.Level} · {Count}");
    }
    internal string Count => Frame.BookReady ? $"{Frame.Count}/50" : "图鉴待加载";
    internal void Pause(bool on)
    {
        if (Task == null || Paused == on)
            return;
        if (shop != null)
        {
            Stop("已中止兑换，请核对游戏弹窗及背包");
            return;
        }
        Paused = on;
        CancelMovement();
        actions.Reset();
        if (!on)
        {
            Task.Resume(Environment.TickCount64);
            lastSync = 0;
        }
        Status = on ? "已暂停 · 不再发起移动或技能" : "继续运行";
        Detail = "";
        Log(Status);
    }
    private void CancelMovement()
    {
        landing = null;
        try
        {
            nav.Stop();
        }
        catch (Exception ex) { S.Log.Warning(ex, "停止自己的 vnavmesh 路径失败"); }
    }
    internal void ManualStop()
    {
        bool active = Running || nav.Settling;
        Stop(active ? "已手动停止" : "本插件当前无任务。若确认存在残留寻路，可使用 /vnav stop");
    }
    internal void Stop(string why, bool print = true)
    {
        Task = null;
        shop = null;
        pending = null;
        Paused = false;
        Status = why;
        Detail = "";
        CancelMovement();
        actions.Reset();
        Log(why);
        if (print)
            S.Chat.Print($"[AutoBeastmaster] {why}");
    }
    private void Update(IFramework _)
    {
        try
        {
            long now = Environment.TickCount64;
            if (disposed)
                return;
            // vnavmesh may finish an automatic retry after stop/pause or after
            // we switched to combat. Observe that one result even with UI closed.
            if (nav.Settling)
                nav.PollStop(now, S.Client.TerritoryType);
            if (now < nextTick || (!Running && !panel.Open))
                return;
            nextTick = now + (Running && !Paused ? 160 : 950);
            Frame = client.Read(Running && !Paused, Task?.WatchedTarget ?? 0);
            if (pending is { } p)
                Begin(Frame, p.mode, p.mask, p.spend, p.owner);
            var run = Task;
            if (run == null)
                return;
            if (Paused)
            {
                if (!Frame.Loading && (Frame.Dead || Frame.Owner == 0 || Frame.Owner != runOwner || Frame.Job != 43 || Frame.Blocked || Frame.Zone != lastZone))
                    Stop("暂停期间角色或区域变化，已停止");
                return;
            }
            if (!Frame.Loading)
                lastZone = Frame.Zone;
            if (shop != null)
            {
                shop.Tick(Frame);
                Status = shop.Request.Status;
                Detail = shop.Status;
                if (shop.Error != null)
                {
                    Stop(shop.Error);
                    return;
                }
                if (shop.Complete)
                {
                    run.Accepted(Frame, shop.Request);
                    client.RefreshBag();
                    shop = null;
                }
                return;
            }
            var a = run.Decide(Frame);
            SaveCaptureOnly(runOwner, run.CaptureOnly);
            Status = a.Status;
            Detail = "";
            if (a.Verb == Verb.Stop)
            {
                Stop(a.Status);
                return;
            }
            if (landing != null && !landing.Applies(Frame, a))
                landing = null;
            if (Frame.Synced != 0 || Frame.Inside == 0)
                lastSync = 0;
            if (a.Verb is Verb.Move or Verb.Land)
            {
                actions.Reset();
                if (a.Verb == Verb.Land)
                    landing ??= new(Frame, a, nav, path, Actions.TryDismount, Log, run.Mode != Mode.Jars);
                if (landing != null)
                    Status = "降落并下坐骑";
                var state = landing?.Tick(Frame) ?? nav.Move(Frame, a);
                Detail = landing?.Detail ?? nav.Detail;
                if (state == NavState.Halt)
                    Stop(Detail);
                else if (state == NavState.RetryOther)
                {
                    landing = null;
                    run.Failed(Frame, a with { Verb = Verb.Move }, Detail);
                }
                return;
            }
            if (a.Verb == Verb.Wait && nav.WaitingForMount(Frame))
            {
                Detail = nav.Detail;
                return;
            }
            nav.Stop();
            if (a.Verb == Verb.Wait)
            {
                actions.Reset();
                return;
            }
            if (a.Verb == Verb.Exchange && run.Spending)
            {
                actions.Reset();
                client.RefreshBag();
                shop = new(a, Frame);
                return;
            }
            if (a.Verb == Verb.Sync)
            {
                if (lastSync == 0)
                    lastSync = now;
                if (now - lastSync > 12000)
                {
                    Stop("临危受命等级同步未生效");
                    return;
                }
            }
            actions.Poll(Frame, a, run, out var error);
            Detail = actions.LastReason;
            if (error != null)
                Stop(error);
        }
        catch (Exception ex) { Error(ex); }
    }
    private void Error(Exception ex)
    {
        S.Log.Error(ex, "AutoBeastmaster 执行失败");
        Stop($"异常停止 · {ex.Message}", Running);
        nextTick = Environment.TickCount64 + 3000;
    }
    private void Log(string msg)
    {
        History.Add($"[{DateTime.Now:HH:mm:ss}] {msg}");
        if (History.Count > 220)
            History.RemoveAt(0);
        S.Log.Information("{Message}", msg);
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        S.Framework.Update -= Update;
        S.Client.TerritoryChanged -= ChangeArea;
        S.Pi.UiBuilder.Draw -= Draw;
        S.Pi.UiBuilder.OpenMainUi -= Open;
        S.Pi.UiBuilder.OpenConfigUi -= Open;
        foreach (var cmd in commands)
            S.Commands.RemoveHandler(cmd);
        Stop("已卸载", false);
    }
}
