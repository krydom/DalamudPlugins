using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace AutoMarket.Game;

internal static class NativeRetainerListingOrder
{
    public static bool TryOrder(IReadOnlyList<MarketItem> inventory, ReadOnlySpan<AgentRetainer.SellListEntry> entries,
        int entryCount, out MarketItem[] ordered)
    {
        ordered = [];
        if (entryCount < 0 || entryCount > 20 || entryCount > entries.Length || entryCount != inventory.Count) return false;
        var remaining = new Dictionary<ushort, MarketItem>();
        foreach (var item in inventory)
            if (item.Slot >= 20 || !remaining.TryAdd(item.Slot, item)) return false;

        var result = new MarketItem[entryCount];
        for (var i = 0; i < entryCount; i++)
        {
            // SellListEntries uses the game's visible row order; InventorySlot is the
            // stable identity used for writing prices, including duplicate NQ/HQ stacks.
            ref readonly var entry = ref entries[i];
            if (!remaining.Remove(entry.InventorySlot, out var item) ||
                entry.ItemId % 1_000_000 != item.Key.Id || entry.Quantity != item.Quantity) return false;
            result[i] = item;
        }
        ordered = result;
        return true;
    }
}
