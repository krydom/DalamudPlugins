using AutoRetainerCollect.Core;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using NativeFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace AutoRetainerCollect.Game;

internal sealed unsafe class GameAccess : IRetainerActions
{
    private static readonly InventoryType[] Bags = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];
    private static readonly string[] ForeignDialogs = ["SelectYesno", "InputNumeric", "ContextMenu", "RetainerSell", "RetainerSellList", "RetainerTaskList", "RetainerTaskSupply", "RetainerItemTransferList"];
    private static readonly string[] CompleteTexts = ["结束", "結束", "Complete", "完了", "완료", "Abgeschlossen", "Terminée"];
    private readonly Dictionary<uint, (string Name, int Cost)> taskCache = [];
    private readonly string reportText = Services.Data.GetExcelSheet<Addon>().GetRowOrDefault(2385)?.Text.ToString() ?? "";

    private static AtkUnitBase* AddonByName(string name) => (AtkUnitBase*)Services.GameGui.GetAddonByName(name).Address;
    private static bool Ready(AtkUnitBase* p) => p != null && p->IsReady && p->IsVisible && p->RootNode != null;
    private static bool Ready(string name) => Ready(AddonByName(name));
    private static bool Flag(ConditionFlag flag) => Services.Condition[flag];

    public GameFrame Read()
    {
        if (!Services.ClientState.IsLoggedIn) return new();
        var frame = new GameFrame
        {
            LoggedIn = true,
            CharacterId = Services.PlayerState.ContentId,
            WorldId = Services.PlayerState.CurrentWorld.RowId,
            Territory = Services.ClientState.TerritoryType,
            AtBell = Flag(ConditionFlag.OccupiedSummoningBell),
            Unavailable = Flag(ConditionFlag.InCombat) || Flag(ConditionFlag.Unconscious) ||
                Flag(ConditionFlag.BetweenAreas) || Flag(ConditionFlag.BetweenAreas51) || Flag(ConditionFlag.LoggingOut)
        };
        if (!frame.AtBell || frame.Unavailable) return frame;

        var manager = RetainerManager.Instance();
        var loaded = manager != null && manager->IsReady;
        List<RetainerInfo> retainers = [];
        if (loaded)
        {
            for (uint i = 0; i < Math.Min(10, (int)manager->GetRetainerCount()); i++)
            {
                var r = manager->GetRetainerBySortedIndex(i);
                if (r == null || r->RetainerId == 0) continue;
                var task = TaskInfo(r->VentureId);
                retainers.Add(new(i, r->RetainerId, r->NameString, r->Available, r->Level,
                    r->VentureId, r->VentureComplete, task.Cost) { VentureName = task.Name });
            }
        }
        var active = loaded ? manager->GetActiveRetainer() : null;
        var result = (AddonRetainerTaskResult*)AddonByName("RetainerTaskResult");
        var ask = (AddonRetainerTaskAsk*)AddonByName("RetainerTaskAsk");
        var taskAgent = AgentRetainerTask.Instance();
        var taskLoaded = taskAgent != null && taskAgent->IsAgentActive() && !taskAgent->IsLoading;
        var resultReady = Ready((AtkUnitBase*)result);
        var askReady = Ready((AtkUnitBase*)ask);
        var inventory = ReadInventory();
        return frame with
        {
            ServerTime = NativeFramework.GetServerTime(),
            RetainersReady = loaded,
            Retainers = retainers,
            ActiveRetainerId = active == null ? 0 : active->RetainerId,
            ListReady = Ready("RetainerList"),
            MenuReady = Ready("SelectString"),
            HasCompletedEntry = CompletedEntry() >= 0,
            TalkReady = Ready("Talk"),
            ResultReady = resultReady,
            ResultReassignEnabled = resultReady && result->ReassignButton != null && result->ReassignButton->IsEnabled,
            ResultMode = resultReady ? result->ResultMode : 0,
            ResultVentureId = resultReady && taskLoaded ? taskAgent->RetainerData.RewardRetainerTaskId : 0U,
            AskReady = askReady,
            AskAssignEnabled = askReady && ask->AssignButton != null && ask->AssignButton->IsEnabled,
            AskVentureId = askReady && taskLoaded ? taskAgent->RetainerTaskId : 0,
            BlockingDialog = ForeignDialogs.FirstOrDefault(Ready) ?? "",
            InventoryReady = inventory.Ready, FreeSlots = inventory.Free, Ventures = inventory.Ventures
        };
    }

    private (string Name, int Cost) TaskInfo(uint id)
    {
        if (id == 0) return ("未派遣", 0);
        if (taskCache.TryGetValue(id, out var value)) return value;
        var task = Services.Data.GetExcelSheet<RetainerTask>().GetRowOrDefault(id);
        if (task == null) return ($"探险 {id}", 0);
        var t = task.Value;
        var name = t.IsRandom
            ? Services.Data.GetExcelSheet<RetainerTaskRandom>().GetRowOrDefault(t.Task.RowId)?.Name.ToString()
            : Services.Data.GetExcelSheet<RetainerTaskNormal>().GetRowOrDefault(t.Task.RowId)?.Item.Value.Name.ToString();
        return taskCache[id] = (string.IsNullOrWhiteSpace(name) ? $"探险 {id}" : name, t.VentureCost);
    }

    private static (bool Ready, int Free, int Ventures) ReadInventory()
    {
        var manager = InventoryManager.Instance();
        if (manager == null) return default;
        var free = 0;
        foreach (var type in Bags)
        {
            var bag = manager->GetInventoryContainer(type);
            if (bag == null || !bag->IsLoaded) return default;
            for (var i = 0; i < bag->Size; i++)
            {
                var slot = bag->GetInventorySlot(i);
                if (slot != null && slot->ItemId == 0) free++;
            }
        }
        var currency = manager->GetInventoryContainer(InventoryType.Currency);
        if (currency == null || !currency->IsLoaded) return default;
        return (true, free, manager->GetInventoryItemCount(21072));
    }

    private int CompletedEntry()
    {
        var addon = AddonByName("SelectString");
        if (!Ready(addon) || addon->AtkValues == null) return -1;
        var count = Math.Min((int)((AddonSelectString*)addon)->PopupMenu.PopupMenu.EntryCount, addon->AtkValuesCount - 7);
        for (var i = 0; i < count; i++)
        {
            var value = addon->AtkValues[7 + i];
            if (value.Type is not (AtkValueType.String or AtkValueType.ManagedString) || !value.String.HasValue) continue;
            var text = value.String.ToString();
            if ((!string.IsNullOrWhiteSpace(reportText) && text.Contains(reportText, StringComparison.OrdinalIgnoreCase)) ||
                CompleteTexts.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase))) return i;
        }
        return -1;
    }

    public bool EnterRetainer(RetainerInfo expected)
    {
        var frame = Read();
        if (!frame.CanStart) return false;
        // Resolve the current sorted index from the ID immediately before sending.
        var live = frame.Retainers.FirstOrDefault(r => r.Id == expected.Id);
        if (live == null || live.VentureId != expected.VentureId || live.CompleteAt != expected.CompleteAt || !live.IsComplete(frame.ServerTime))
            throw new InvalidOperationException("待收放的雇员或探险已变化");
        Callback(AddonByName("RetainerList"), 2, (int)live.Index, 0, 0);
        return true;
    }

    private GameFrame Owned(ulong expected)
    {
        var frame = Read();
        if (!frame.LoggedIn || !frame.AtBell || frame.Unavailable || expected == 0 ||
            frame.ActiveRetainerId != expected || frame.BlockingDialog.Length != 0)
            throw new InvalidOperationException("雇员交互状态已变化，取消本次点击");
        return frame;
    }

    public bool OpenReport(RetainerInfo expected)
    {
        var frame = Owned(expected.Id);
        if (frame.ListReady || !frame.MenuReady) return false;
        var live = frame.Retainers.FirstOrDefault(r => r.Id == expected.Id);
        if (live == null || live.VentureId != expected.VentureId || live.CompleteAt != expected.CompleteAt || !live.IsComplete(frame.ServerTime))
            throw new InvalidOperationException("雇员已不再处于本次待领取状态");
        var index = CompletedEntry();
        if (index < 0) return false;
        Callback(AddonByName("SelectString"), index);
        return true;
    }

    public bool Reassign(RetainerInfo expected)
    {
        var frame = Owned(expected.Id);
        if (frame.ListReady || !frame.ResultReady || !frame.ResultReassignEnabled) return false;
        if (frame.ResultVentureId != expected.VentureId)
            throw new InvalidOperationException("探险报告不属于预期任务");
        Callback(AddonByName("RetainerTaskResult"), 14);
        return true;
    }

    public bool ConfirmAssignment(RetainerInfo expected)
    {
        var frame = Owned(expected.Id);
        if (frame.ListReady || !frame.AskReady || !frame.AskAssignEnabled) return false;
        if (frame.AskVentureId != expected.VentureId) throw new InvalidOperationException("派遣任务已变化");
        Callback(AddonByName("RetainerTaskAsk"), 12);
        return true;
    }

    public bool LeaveRetainer(ulong expectedId)
    {
        var frame = Owned(expectedId);
        if (frame.ListReady || !frame.MenuReady || frame.ResultReady || frame.AskReady) return false;
        Callback(AddonByName("SelectString"), -1);
        return true;
    }

    public bool AdvanceTalk(ulong expectedId)
    {
        var frame = Owned(expectedId);
        if (frame.ListReady || !frame.TalkReady || frame.ResultReady || frame.AskReady) return false;
        var addon = AddonByName("Talk");
        var stage = AtkStage.Instance();
        if (stage == null) return false;
        var evt = new AtkEvent { Listener = (AtkEventListener*)addon,
            State = new() { StateFlags = (AtkEventStateFlags)132 }, Target = &stage->AtkEventTarget };
        var data = new AtkEventData();
        addon->ReceiveEvent(AtkEventType.MouseClick, 0, &evt, &data);
        return true;
    }

    private static void Callback(AtkUnitBase* addon, params int[] args)
    {
        if (!Ready(addon)) throw new InvalidOperationException("游戏窗口尚未就绪");
        var values = stackalloc AtkValue[args.Length];
        for (var i = 0; i < args.Length; i++) values[i] = new() { Type = AtkValueType.Int, Int = args[i] };
        addon->FireCallback((uint)args.Length, values, true);
    }
}
