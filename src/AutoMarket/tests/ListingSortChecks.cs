using System.Runtime.InteropServices;
using AutoMarket;
using AutoMarket.Core;
using AutoMarket.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;

internal static class ListingSortChecks
{
    private static void Assert(bool value) { if (!value) throw new Exception("Assertion failed"); }
    private static MarketItem Item(uint id, ushort slot, bool hq = false, uint category = 34) =>
        new(1, slot, new(id, hq), $"物品{id}", slot + 1, (uint)(1000 + slot), 1, category);
    // Membership verified against the installed Chinese MirageStoreSetItem sheet.
    private static EquipmentSortInfo? Gear(uint id)
    {
        if (id is < 47891 or > 47905) return null;
        var set = (id - 47891) / 5;
        var part = new[] { EquipmentPart.Head, EquipmentPart.Body, EquipmentPart.Hands, EquipmentPart.Legs, EquipmentPart.Feet }[(id - 47891) % 5];
        return new($"0:{48745 + set:D10}", new[] { "里克斯套装", "泰空公主套装", "谢维兹套装" }[set], part);
    }
    private static MarketItem[] Sort(IEnumerable<MarketItem> items) => ListingSorter.Order(items, ListingSort.EquipmentSet, Gear);
    private static AtkValue[] Values(MarketItem[] items)
    {
        var result = new AtkValue[NativeRetainerSellListValues.ValueCount];
        result[0] = new() { Type = AtkValueType.ManagedString, UInt64 = 42 };
        result[1] = new() { Type = AtkValueType.Bool, Bool = false };
        result[9] = new() { Type = AtkValueType.Int, Int = items.Length };
        for (var i = 0; i < items.Length; i++)
        {
            var offset = NativeRetainerSellListValues.HeaderSize + i * NativeRetainerSellListValues.RowSize;
            for (var j = 0; j < NativeRetainerSellListValues.RowSize; j++)
                result[offset + j] = new() { Type = AtkValueType.UInt, UInt64 = (ulong)(100 * (i + 1) + j) };
            result[offset].Type = AtkValueType.Int;
            result[offset + 1].Type = AtkValueType.String;
            result[offset + 2] = new() { Type = AtkValueType.Int, Int = items[i].Quantity };
            result[offset + 3].Type = AtkValueType.ManagedString;
            result[offset + 4].Type = AtkValueType.String;
            result[offset + 5] = new() { Type = AtkValueType.Int, Int = items[i].Slot };
        }
        return result;
    }

    public static void Run(Action<string, Action> check)
    {
        check("三套真实幻化装备先按套装、再头身手腿脚，缺件也保持相邻", () =>
        {
            MarketItem[] items = [Item(47891, 0), Item(47896, 1), Item(47901, 2), Item(47892, 3), Item(47897, 4),
                Item(47902, 5), Item(47893, 6), Item(47903, 7), Item(47894, 8), Item(47899, 9), Item(47904, 10), Item(47895, 11)];
            Assert(Sort(items).Select(x => x.Key.Id).SequenceEqual(new uint[] { 47891, 47892, 47893, 47894, 47895, 47896, 47897, 47899, 47901, 47902, 47903, 47904 }));
            Assert(items[1].Key.Id == 47896);
        });
        check("同套装同部位的重复 NQ/HQ 条目相邻，不合并价格或数量", () =>
        {
            MarketItem[] items = [Item(47892, 3), Item(47891, 6, true), Item(47891, 7), Item(47891, 2)];
            var result = Sort(items);
            Assert(result.Select(x => x.Slot).SequenceEqual(new ushort[] { 2, 7, 6, 3 }));
            Assert(result.All(x => ReferenceEquals(x, items.Single(y => y.Slot == x.Slot))));
        });
        check("普通材料在装备之后，相同分类按物品 ID 和真实槽位稳定排列", () =>
        {
            MarketItem[] items = [Item(10, 0, category: 50), Item(20, 1, category: 40), Item(47895, 2), Item(9, 3, category: 50)];
            Assert(Sort(items).Select(x => x.Slot).SequenceEqual(new ushort[] { 2, 1, 3, 0 }));
            Assert(Sort(Sort(items)).SequenceEqual(Sort(items)));
        });
        check("旧的槽位、物品 ID、类型选项保持原有顺序且不读取套装表", () =>
        {
            MarketItem[] items = [Item(20, 0, category: 40), Item(10, 1, category: 50), Item(30, 2, category: 40)];
            EquipmentSortInfo? Reject(uint id) => throw new Exception("Unexpected metadata read");
            Assert(ListingSorter.Order(items, ListingSort.Slot, Reject).Select(x => x.Slot).SequenceEqual(new ushort[] { 0, 1, 2 }));
            Assert(ListingSorter.Order(items, ListingSort.ItemId, Reject).Select(x => x.Slot).SequenceEqual(new ushort[] { 1, 0, 2 }));
            Assert(ListingSorter.Order(items, ListingSort.Category, Reject).Select(x => x.Slot).SequenceEqual(new ushort[] { 0, 2, 1 }));
        });
        check("套装排序迁移默认设置一次，保留自定义排序及后续关闭选择", () =>
        {
            var old = new Configuration { Version = 4, Sort = ListingSort.Slot }; old.Normalize();
            Assert(old.Version == 5 && old.Sort == ListingSort.EquipmentSet && old.SortNativeListings);
            old.Sort = ListingSort.Slot; old.SortNativeListings = false; old.Normalize();
            var saved = System.Text.Json.JsonSerializer.Deserialize<Configuration>(System.Text.Json.JsonSerializer.Serialize(old))!;
            saved.Normalize(); Assert(saved.Sort == ListingSort.Slot && !saved.SortNativeListings);
            foreach (var mode in new[] { ListingSort.ItemId, ListingSort.Category })
            {
                var custom = new Configuration { Version = 4, Sort = mode }; custom.Normalize(); Assert(custom.Sort == mode);
            }
        });
        check("原生列表整行重排，名称指针、单价总价、数量和点击槽位完全对应", () =>
        {
            MarketItem[] items = [Item(47891, 8), Item(47896, 10), Item(47892, 3), Item(47897, 17)];
            var values = Values(items); var before = values.ToArray(); var target = Sort(items);
            Assert(NativeRetainerSellListValues.TryApply(items, target, values, out var changed) && changed);
            Assert(NativeRetainerSellListValues.TryOrder(items, values, out var displayed) && displayed.SequenceEqual(target));
            for (var i = 0; i < target.Length; i++)
            {
                var source = Array.IndexOf(items, target[i]);
                Assert(MemoryMarshal.AsBytes(values.AsSpan(10 + i * 13, 13)).SequenceEqual(MemoryMarshal.AsBytes(before.AsSpan(10 + source * 13, 13))));
            }
            Assert(MemoryMarshal.AsBytes(values.AsSpan(0, 10)).SequenceEqual(MemoryMarshal.AsBytes(before.AsSpan(0, 10))));
            Assert(MemoryMarshal.AsBytes(values.AsSpan(62)).SequenceEqual(MemoryMarshal.AsBytes(before.AsSpan(62))));
            Assert(NativeRetainerSellListValues.TryApply(items, target, values, out changed) && !changed);
        });
        check("原生排序关闭时可按原顺序整行恢复，字符串所有权与内容均无损", () =>
        {
            MarketItem[] items = [Item(47896, 5), Item(47891, 9), Item(47892, 18)];
            var values = Values(items); var original = values.ToArray();
            Assert(NativeRetainerSellListValues.TryApply(items, Sort(items), values, out _));
            Assert(NativeRetainerSellListValues.TryApply(items, items, values, out _));
            Assert(MemoryMarshal.AsBytes(values.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(original.AsSpan())));
        });
        check("原生点击将显示行映射回 Agent 索引，同物品多堆不会点错", () =>
        {
            MarketItem[] items = [Item(47896, 4), Item(47891, 8), Item(47891, 17, true), Item(47891, 19)];
            var values = Values(items); var sorted = Sort(items);
            Assert(NativeRetainerSellListValues.TryApply(items, sorted, values, out _));
            for (var row = 0; row < items.Length; row++)
            {
                Assert(NativeRetainerSellListValues.TryMapSelection(items, items, values, row, out var index));
                Assert(items[index] == sorted[row]);
            }
            Assert(!NativeRetainerSellListValues.TryMapSelection(items, items, values, -1, out _));
            Assert(!NativeRetainerSellListValues.TryMapSelection(items, items, values, 4, out _));
            var changed = items.ToArray(); changed[1] = changed[1] with { Key = new(999, false) };
            Assert(!NativeRetainerSellListValues.TryMapSelection(items, changed, values, 0, out _));
        });
        foreach (var error in new[] { "count", "slot", "quantity", "type", "duplicate", "targetDuplicate", "targetChanged", "short", "mode" })
            check($"原生列表不完整或槽位变化时拒绝重排，完全不写入：{error}", () =>
            {
                MarketItem[] items = [Item(47896, 4), Item(47891, 8)];
                var values = Values(items); var target = Sort(items);
                if (error == "count") values[9].Int = 1;
                if (error == "slot") values[15].Int = 20;
                if (error == "quantity") values[12].Int++;
                if (error == "type") values[11].Type = AtkValueType.Int;
                if (error == "duplicate") values[28].Int = 4;
                if (error == "targetDuplicate") target[1] = target[0];
                if (error == "targetChanged") target[0] = target[0] with { Key = new(999, false) };
                if (error == "short") values = values[..^1];
                if (error == "mode") values[1].Bool = true;
                var before = values.ToArray();
                Assert(!NativeRetainerSellListValues.TryApply(items, target, values, out var changed) && !changed);
                Assert(MemoryMarshal.AsBytes(values.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(before.AsSpan())));
            });
        check("空列表与满二十格原生列表均支持排序，随机重排后无遗漏或重复", () =>
        {
            Assert(NativeRetainerSellListValues.TryApply([], [], Values([]), out var changed) && !changed);
            var random = new Random(20261005);
            var items = Enumerable.Range(0, 20).Select(x => Item((uint)(47891 + x % 15), (ushort)x, x % 2 == 0)).ToArray();
            for (var i = 0; i < 100; i++)
            {
                var order = items.OrderBy(_ => random.Next()).ToArray(); var values = Values(order);
                Assert(NativeRetainerSellListValues.TryApply(items, Sort(items), values, out _));
                Assert(NativeRetainerSellListValues.TryOrder(items, values, out var visible) && visible.SequenceEqual(Sort(items)));
            }
        });
    }
}
