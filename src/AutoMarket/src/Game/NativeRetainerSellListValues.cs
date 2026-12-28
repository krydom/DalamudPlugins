using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AutoMarket.Game;

/// <summary>Validated native display rows: icon, name, quantity, prices and physical inventory slot move together.</summary>
internal static class NativeRetainerSellListValues
{
    internal const int HeaderSize = 10;
    internal const int RowSize = 13;
    internal const int ValueCount = HeaderSize + 20 * RowSize;

    public static bool TryOrder(IReadOnlyList<MarketItem> inventory, ReadOnlySpan<AtkValue> values, out MarketItem[] ordered)
    {
        ordered = [];
        if (values.Length != ValueCount || values[1].Type != AtkValueType.Bool || values[1].Bool ||
            values[9].Type != AtkValueType.Int || values[9].Int != inventory.Count ||
            inventory.Count > 20) return false;
        Dictionary<ushort, MarketItem> remaining = [];
        foreach (var item in inventory)
            if (item.Slot >= 20 || !remaining.TryAdd(item.Slot, item)) return false;
        var result = new MarketItem[inventory.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var row = values.Slice(HeaderSize + RowSize * i, RowSize);
            if (row[0].Type != AtkValueType.Int || row[2].Type != AtkValueType.Int || row[5].Type != AtkValueType.Int ||
                row[5].Int is < 0 or >= 20 || !IsString(row[1]) || !IsString(row[3]) || !IsString(row[4]) ||
                !remaining.Remove((ushort)row[5].Int, out var item) || row[2].Int != item.Quantity) return false;
            result[i] = item;
        }
        ordered = result;
        return true;
    }

    public static bool TryMapSelection(IReadOnlyList<MarketItem> inventory, IReadOnlyList<MarketItem> agentOrder,
        ReadOnlySpan<AtkValue> display, int displayIndex, out int agentIndex)
    {
        agentIndex = -1;
        if (!TryOrder(inventory, display, out var rows) || displayIndex < 0 || displayIndex >= rows.Length ||
            agentOrder.Count != rows.Length) return false;
        var selected = rows[displayIndex];
        for (var i = 0; i < agentOrder.Count; i++)
            if (agentOrder[i] == selected) { agentIndex = i; return true; }
        return false;
    }

    public static bool TryApply(IReadOnlyList<MarketItem> inventory, IReadOnlyList<MarketItem> requested,
        Span<AtkValue> values, out bool changed)
    {
        changed = false;
        if (!TryOrder(inventory, values, out var current) || requested.Count != current.Length) return false;
        var indexes = current.Select((item, index) => (item.Slot, index)).ToDictionary(x => x.Slot, x => x.index);
        var permutation = new int[requested.Count];
        HashSet<ushort> seen = [];
        for (var i = 0; i < permutation.Length; i++)
        {
            var item = requested[i];
            if (!seen.Add(item.Slot) || !indexes.TryGetValue(item.Slot, out var source) || current[source] != item) return false;
            permutation[i] = source;
        }
        if (!permutation.Where((source, target) => source != target).Any()) return true;
        // This is a bijective move, not a string copy: every owned AtkValue remains
        // present exactly once. Do not destroy the temporary non-owning snapshots.
        var snapshot = values.Slice(HeaderSize, RowSize * current.Length).ToArray();
        for (var target = 0; target < permutation.Length; target++)
            snapshot.AsSpan(permutation[target] * RowSize, RowSize).CopyTo(values.Slice(HeaderSize + target * RowSize, RowSize));
        changed = true;
        return true;
    }

    private static bool IsString(AtkValue value) => value.Type is AtkValueType.String or AtkValueType.ManagedString;
}
