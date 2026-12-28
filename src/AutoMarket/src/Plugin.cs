using AutoMarket.Core;
using AutoMarket.Game;
using AutoMarket.UI;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Text;

namespace AutoMarket;

public sealed unsafe class Plugin : IDalamudPlugin
{
    internal Configuration Config { get; }
    internal MarketData Data { get; }
    internal MarketAutomation Automation { get; }
    internal EquipmentSetCatalog EquipmentSets { get; } = new();
    internal List<string> History { get; } = [];
    private readonly MainWindow window;
    private readonly DiagnosticLog diagnostic;
    private readonly NativeSaleGuard saleGuard;
    private readonly NativeListingSort listingSort;
    private long nextDiagnostic;
    private string lastDiagnostic = "";
    private readonly SellDialogTracker dialogs = new(() => Environment.TickCount64);
    private bool openMarketBoard;
    private ulong character;
    private uint world;
    private bool wasAtBell;
    private bool disposed;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        pluginInterface.Create<Services>();
        diagnostic = new(Path.Combine(pluginInterface.AssemblyLocation.DirectoryName!, "AutoMarket.diagnostic.log"));
        diagnostic.Write($"Loaded {pluginInterface.AssemblyLocation.FullName}; Dalamud={typeof(IDalamudPluginInterface).Assembly.GetName().Version}; structs={typeof(AgentRetainer).Assembly.GetName().Version}");
        Config = pluginInterface.GetPluginConfig() as Configuration ?? new();
        var configVersion = Config.Version;
        Config.Normalize();
        if (Config.Version != configVersion) pluginInterface.SavePluginConfig(Config);
        diagnostic.Write($"Timing: queryIntervalMs={Config.SearchIntervalMs}, actionDelayMs={Config.ActionDelayMs}, configVersion={Config.Version}, autoPriceNew={Config.AutoPriceNew}, autoConfirmNew={Config.AutoConfirmNew}, ordinaryListingLimit=99, crystalListingLimit=3000");
        diagnostic.Write($"Low profit: enabled={Config.AutoVendorLowProfit}, threshold={Config.VendorProfitThreshold}, sellingTaxPercent={Config.SellingTaxPercent}");
        Data = new(Config, new DailyRoutinesMarketBoard(WriteLog), new NativeMarketSearch(), () => Environment.TickCount64,
            () => Services.PlayerState.CurrentWorld.RowId, () => GameAccess.Retainers().Select(x => x.Id).ToHashSet(), diagnostic.Write);
        Data.Initialize();
        Automation = new(Config, Data, WriteLog, WriteDispositionLog, diagnostic.Write);
        saleGuard = new(Automation.BlockPrematureSale);
        Automation.SaleGuardAvailable = saleGuard.Available;
        diagnostic.Write($"Sale confirmation guard: available={saleGuard.Available}");
        listingSort = new(Config, EquipmentSets, diagnostic.Write);
        window = new(this);
        Services.Commands.AddHandler("/automarket", new CommandInfo(OnCommand) { HelpMessage = "打开 AutoMarket。子命令：current / all / full / list / stop / clear" });
        Services.Framework.Update += Update;
        Services.PluginInterface.UiBuilder.Draw += Draw;
        Services.PluginInterface.UiBuilder.OpenMainUi += Open;
        Services.PluginInterface.UiBuilder.OpenConfigUi += Open;
        Services.Addons.RegisterListener(AddonEvent.PreSetup, "RetainerSell", OnSellDialog);
        Services.Addons.RegisterListener(AddonEvent.PostSetup, "RetainerSell", OnSellDialog);
        Services.Addons.RegisterListener(AddonEvent.PreFinalize, "RetainerSell", OnSellDialog);
        Services.Addons.RegisterListener(AddonEvent.PostSetup, "RetainerSellList", OnSellList);
        openMarketBoard = GameAccess.AtBell && GameAccess.Ready("RetainerSellList");
        Services.ContextMenu.OnMenuOpened += OnMenu;
    }
    internal void Save() { Config.Normalize(); Services.PluginInterface.SavePluginConfig(Config); }
    internal void WriteLog(string text)
    {
        RecordLog(text);
        if (Config.Notify) Services.Chat.Print($"[AutoMarket] {text}");
    }
    private void WriteDispositionLog(string text)
    {
        RecordLog(text);
        // A custom bright violet distinguishes disposition notices from ordinary
        // system messages. Restore the previous color after the complete message.
        Services.Chat.Print(new SeStringBuilder().PushColorRgba(0xE6, 0x6C, 0xFF, 0xFF)
            .Append($"[AutoMarket] {text}").PopColor().ToArray());
    }
    private void RecordLog(string text)
    {
        History.Add($"{DateTime.Now:HH:mm:ss} {text}");
        diagnostic.Write(text);
        if (History.Count > 300) History.RemoveAt(0);
        Services.Log.Information("{Message}", text);
    }
    private void Open() => window.IsOpen = true;
    private void Draw() => window.Draw();
    private void OnCommand(string command, string arguments)
    {
        switch (arguments.Trim().ToLowerInvariant())
        {
            case "stop": Automation.Stop(); break;
            case "current": Automation.Reprice(GameAccess.Listings()); break;
            case "all": Automation.AllRetainers(); break;
            case "full": Automation.AllRetainers(true); break;
            case "list": Automation.AutoList(); break;
            case "clear": if (!Automation.Busy) { Data.Clear(); WriteLog("已清除行情缓存"); } break;
            case "diag": WriteLog($"v{DiagnosticLog.Version}: {Data.DiagnosticSummary(GameAccess.Retainers().Select(x => x.Id).ToHashSet())}"); break;
            default: Open(); break;
        }
    }
    private void Update(IFramework framework)
    {
        if (disposed) return;
        try
        {
            var cid = Services.PlayerState.ContentId;
            var currentWorld = Services.PlayerState.CurrentWorld.RowId;
            if (character != cid || world != currentWorld)
            {
                if (Automation.Busy) Automation.Stop("角色或服务器已改变");
                Data.Clear(); dialogs.Reset(); character = cid; world = currentWorld;
            }
            var atBell = GameAccess.AtBell;
            if (Services.ClientState.IsLoggedIn && (atBell || lastDiagnostic.Length == 0) && Environment.TickCount64 >= nextDiagnostic)
            {
                nextDiagnostic = Environment.TickCount64 + 1000;
                var own = atBell ? GameAccess.Retainers().Select(x => x.Id).ToHashSet() : null;
                var state = $"atBell={atBell}, world={currentWorld}, {Data.DiagnosticSummary(own)}";
                if (state != lastDiagnostic) { lastDiagnostic = state; diagnostic.Write("State: " + state); }
            }
            if (wasAtBell && !atBell) { dialogs.Reset(); openMarketBoard = false; Data.Cancel(); }
            wasAtBell = atBell;
            var currentDialog = GameAccess.SellDialog();
            listingSort.Update();
            if (dialogs.Observe(currentDialog) && currentDialog != null) Automation.NewDialogOpened();
            Automation.ObserveDialog(currentDialog);
            dialogs.TryHandle(Automation.OnNewDialog);
            var processingTransaction = Automation.Busy;
            Automation.Update();
            // Active workflows own the board decision: cached prices do not need
            // it, while a fresh query/explicit preview opens it exactly once.
            if (openMarketBoard && atBell && !dialogs.Pending &&
                (GameAccess.Ready("RetainerSellList") || GameAccess.Ready("RetainerSell")))
            {
                openMarketBoard = false;
                if (!processingTransaction) Data.OpenBoard();
            }
        }
        catch (Exception e) { Automation.Stop("游戏状态检查失败：" + e.Message); Services.Log.Error(e, "AutoMarket update failed"); }
    }
    private void OnSellDialog(AddonEvent type, AddonArgs args)
    {
        if (type != AddonEvent.PostSetup) Automation.DialogLifecycleChanged(type == AddonEvent.PreFinalize);
        // Clear a previous Stop before other PostSetup listeners can auto-confirm.
        // Normal/preview queries open DR after the cache decision. Opening it here
        // would race ahead of the new-dialog handler and flash it even for direct sales.
        if (type is AddonEvent.PreSetup or AddonEvent.PostSetup) Automation.NewDialogOpened();
        // Do not drop a new window merely because a previous query is still running.
        // Polling also catches item/slot changes that reuse the same native addon.
        dialogs.Reset();
    }
    private void OnSellList(AddonEvent type, AddonArgs args) => openMarketBoard = true;
    private void OnMenu(IMenuOpenedArgs args)
    {
        if (!GameAccess.AtBell || Automation.Busy) return;
        if (args.AddonName == "RetainerSellList")
        {
            var agent = AgentRetainer.Instance();
            if (agent == null || agent->ContextMenuIndex < 0 || agent->ContextMenuIndex >= Math.Min(20, agent->SellListEntryCount)) return;
            var slot = agent->SellListEntries[agent->ContextMenuIndex].InventorySlot;
            var selected = GameAccess.Listings().FirstOrDefault(x => x.Slot == slot);
            if (selected == null) return;
            Add("自动修改价格", () => Automation.Reprice([selected]));
            Add("自动修改同类价格（含 NQ/HQ）", () => Automation.Reprice(GameAccess.Listings().Where(x => x.Key.Id == selected.Key.Id)));
            Add("手动修改同类价格", () => window.ManualPrice(selected.Key, selected.Price));
            Add("编辑物品价格规则", () => window.EditRule(selected.Key));
        }
        else if (args.Target is MenuTargetInventory inventory && inventory.TargetItem is { } item && item.BaseItemId != 0)
        {
            var key = new ItemKey(item.BaseItemId, item.IsHq);
            Add("编辑 AutoMarket 规则", () => window.EditRule(key));
        }
        return;
        void Add(string name, System.Action clicked) => args.AddMenuItem(new MenuItem { Name = $"AutoMarket · {name}", UseDefaultPrefix = true, OnClicked = _ => clicked() });
    }
    public void Dispose()
    {
        diagnostic.Write("Unloading");
        disposed = true;
        Services.Framework.Update -= Update;
        Services.PluginInterface.UiBuilder.Draw -= Draw;
        Services.PluginInterface.UiBuilder.OpenMainUi -= Open;
        Services.PluginInterface.UiBuilder.OpenConfigUi -= Open;
        Services.ContextMenu.OnMenuOpened -= OnMenu;
        Services.Addons.UnregisterListener(OnSellDialog);
        Services.Addons.UnregisterListener(OnSellList);
        Services.Commands.RemoveHandler("/automarket");
        Automation.Queue.Cancel();
        listingSort.Dispose();
        saleGuard.Dispose();
        Data.Dispose();
        // Every configuration edit is saved when it occurs. Saving the same data
        // again during simultaneous client reloads can contend on Dalamud's database.
    }
}
