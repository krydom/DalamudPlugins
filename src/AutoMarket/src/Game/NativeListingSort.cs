using AutoMarket.Core;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AutoMarket.Game;

/// <summary>Reorder complete display rows during native refresh; never move inventory or agent entries.</summary>
internal sealed unsafe class NativeListingSort : IDisposable
{
    private readonly Configuration config;
    private readonly EquipmentSetCatalog equipment;
    private readonly Action<string> diagnostic;
    private bool lastEnabled;
    private bool warned;
    private Hook<AtkUnitBase.Delegates.FireCallback>? callback;
    private int inputDepth;
    private bool displaySorted;
    private ushort[]? verifySlots;
    private long nextCheck;
    private bool Enabled => config.Sort == ListingSort.EquipmentSet && config.SortNativeListings && callback is { IsEnabled: true };

    public NativeListingSort(Configuration config, EquipmentSetCatalog equipment, Action<string> diagnostic)
    {
        this.config = config; this.equipment = equipment; this.diagnostic = diagnostic;
        try
        {
            callback = Services.Interop.HookFromAddress<AtkUnitBase.Delegates.FireCallback>(AtkUnitBase.Addresses.FireCallback.Value, OnCallback);
            callback.Enable();
        }
        catch (Exception e) { callback?.Dispose(); callback = null; Services.Log.Error(e, "AutoMarket native sorting input mapping unavailable"); }
        Services.Addons.RegisterListener(AddonEvent.PreRefresh, "RetainerSellList", OnRefresh);
        Services.Addons.RegisterListener(AddonEvent.PostRefresh, "RetainerSellList", OnRefreshed);
        Services.Addons.RegisterListener(AddonEvent.PreReceiveEvent, "RetainerSellList", OnInput);
        Services.Addons.RegisterListener(AddonEvent.PostReceiveEvent, "RetainerSellList", OnInput);
        diagnostic($"Native set sort: inputMappingAvailable={callback is { IsEnabled: true }}; enabled={Enabled}");
    }

    private static bool OtherWindowOpen => GameAccess.Ready("ContextMenu") || GameAccess.Ready("RetainerSell") ||
        GameAccess.Ready("InputNumeric") || GameAccess.Ready("SelectYesno");

    public void Update()
    {
        if (!GameAccess.MarketLoaded) { GameAccess.ListingSortPending = false; displaySorted = false; lastEnabled = Enabled; return; }
        if (OtherWindowOpen) return;
        var changed = Enabled != lastEnabled;
        lastEnabled = Enabled;
        if (changed && !Enabled) { RequestRefresh(); return; }
        if (!Enabled || Environment.TickCount64 < nextCheck) return;
        nextCheck = Environment.TickCount64 + 200;
        var inventory = GameAccess.Listings();
        var addon = GameAccess.Addon("RetainerSellList");
        if (!NativeRetainerSellListValues.TryOrder(inventory, addon->AtkValuesSpan, out var visible)) return;
        var sorted = ListingSorter.Order(inventory, ListingSort.EquipmentSet, equipment.Get);
        if (!visible.Select(x => x.Slot).SequenceEqual(sorted.Select(x => x.Slot))) RequestRefresh();
    }

    private static void RequestRefresh()
    {
        GameAccess.ListingSortPending = true;
        RaptureAtkModule.Instance()->AgentUpdateFlag |= RaptureAtkModule.AgentUpdateFlags.RetainerMarketInventoryUpdate;
    }

    private void OnRefresh(AddonEvent type, AddonArgs args)
    {
        GameAccess.ListingSortPending = false;
        displaySorted = false;
        verifySlots = null;
        if (!Enabled || OtherWindowOpen || !GameAccess.MarketLoaded || args is not AddonRefreshArgs refresh) return;
        try
        {
            var inventory = GameAccess.Listings();
            var agent = AgentRetainer.Instance();
            if (agent == null || !NativeRetainerListingOrder.TryOrder(inventory, agent->SellListEntries,
                    agent->SellListEntryCount, out var original)) return;
            var sorted = ListingSorter.Order(inventory, ListingSort.EquipmentSet, equipment.Get);
            if (refresh.AtkValueCount != NativeRetainerSellListValues.ValueCount || refresh.AtkValues == 0 ||
                !NativeRetainerSellListValues.TryApply(inventory, sorted,
                    new Span<AtkValue>((void*)refresh.AtkValues, (int)refresh.AtkValueCount), out var changed))
            {
                if (!warned) diagnostic("Native set sort: display data not ready or layout differs; retained the game's order.");
                warned = true;
                return;
            }
            warned = false;
            displaySorted = !original.Select(x => x.Slot).SequenceEqual(sorted.Select(x => x.Slot));
            if (changed) verifySlots = sorted.Select(x => x.Slot).ToArray();
            if (changed) diagnostic($"Native set sort: retainer={GameAccess.ActiveRetainer}; slots=[{string.Join(',', sorted.Select(x => x.Slot))}]; items=[{string.Join(',', sorted.Select(x => x.Key.Id))}]");
        }
        catch (Exception e)
        {
            if (!warned) Services.Log.Error(e, "AutoMarket native set sort failed");
            warned = true;
        }
    }

    private void OnRefreshed(AddonEvent type, AddonArgs args)
    {
        if (verifySlots is not { } expected || !GameAccess.MarketLoaded) return;
        verifySlots = null;
        var addon = GameAccess.Addon("RetainerSellList");
        var valid = NativeRetainerSellListValues.TryOrder(GameAccess.Listings(), addon->AtkValuesSpan, out var visible) &&
            visible.Select(x => x.Slot).SequenceEqual(expected);
        diagnostic($"Native set sort: refreshedDisplayVerified={valid}");
    }

    private void OnInput(AddonEvent type, AddonArgs args)
    {
        if (type == AddonEvent.PreReceiveEvent) inputDepth++;
        else inputDepth = Math.Max(0, inputDepth - 1);
    }

    private bool OnCallback(AtkUnitBase* addon, uint count, AtkValue* values, bool updateState)
    {
        // The standard sale-list callback sends a visible row index, not a slot.
        // Map only native user input; callbacks issued by other plugins retain
        // the agent's original index convention. Tooltips already use the row's slot.
        if (inputDepth == 0 || addon != GameAccess.Addon("RetainerSellList") || count != 3 || values == null ||
            values[0].Type != AtkValueType.Int || values[0].Int != 0 || values[1].Type != AtkValueType.Int ||
            values[2].Type != AtkValueType.Int || values[2].Int is < 0 or > 2 || !displaySorted)
            return callback!.Original(addon, count, values, updateState);
        try
        {
            var inventory = GameAccess.Listings();
            var agent = AgentRetainer.Instance();
            if (agent == null || !NativeRetainerListingOrder.TryOrder(inventory, agent->SellListEntries,
                    agent->SellListEntryCount, out var original) ||
                !NativeRetainerSellListValues.TryMapSelection(inventory, original, addon->AtkValuesSpan, values[1].Int, out var index))
            {
                diagnostic("Native set sort: ignored a click while listing data was changing.");
                return false;
            }
            var displayIndex = values[1].Int;
            values[1].Int = index;
            try
            {
                var result = callback!.Original(addon, count, values, updateState);
                diagnostic($"Native set selection: displayRow={displayIndex}, agentRow={index}, slot={original[index].Slot}, item={original[index].Key.Id}");
                return result;
            }
            finally { values[1].Int = displayIndex; }
        }
        catch (Exception e) { Services.Log.Error(e, "AutoMarket ignored an invalid sorted-list selection"); return false; }
    }

    public void Dispose()
    {
        Services.Addons.UnregisterListener(OnRefresh);
        Services.Addons.UnregisterListener(OnRefreshed);
        Services.Addons.UnregisterListener(OnInput);
        GameAccess.ListingSortPending = false;
        if (lastEnabled && GameAccess.MarketLoaded)
            RaptureAtkModule.Instance()->AgentUpdateFlag |= RaptureAtkModule.AgentUpdateFlags.RetainerMarketInventoryUpdate;
        callback?.Dispose(); callback = null;
    }
}
