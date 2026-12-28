using AutoMarket.Core;
using AutoMarket.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

internal static class NativeRetainerOrderChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static MarketItem Item(uint id, ushort slot, bool hq = false) => new(1, slot, new(id, hq), $"物品{id}", 3, 1000, 1, 0);
    internal static AgentRetainer.SellListEntry Row(MarketItem item) => new()
    {
        InventorySlot = item.Slot, ItemId = item.Key.Id + (item.Key.Hq ? 1_000_000u : 0), Quantity = item.Quantity
    };

    public static void Run(Action<string, Action> check)
    {
        check("原生出售列表显示顺序优先于物品 ID 和货架槽位编号", () =>
        {
            MarketItem[] inventory = [Item(10, 0), Item(20, 7), Item(30, 19)];
            AgentRetainer.SellListEntry[] rows = [Row(inventory[2]), Row(inventory[0]), Row(inventory[1])];
            Assert(NativeRetainerListingOrder.TryOrder(inventory, rows, 3, out var ordered));
            Assert(ordered.Select(x => x.Slot).SequenceEqual(new ushort[] { 19, 0, 7 }));
            Assert(ReferenceEquals(ordered[0], inventory[2]));
        });
        check("同物品多个 NQ/HQ 堆叠以真实槽位区分，不会按物品合并或错配", () =>
        {
            MarketItem[] inventory = [Item(10, 0), Item(10, 3, true), Item(10, 8)];
            AgentRetainer.SellListEntry[] rows = [Row(inventory[1]), Row(inventory[2]), Row(inventory[0])];
            Assert(NativeRetainerListingOrder.TryOrder(inventory, rows, 3, out var ordered));
            Assert(ordered.Select(x => x.Slot).SequenceEqual(new ushort[] { 3, 8, 0 }) && ordered[0].Key.Hq);
            rows[0].ItemId = 10;
            Assert(NativeRetainerListingOrder.TryOrder(inventory, rows, 3, out ordered));
            Assert(ordered[0].Key.Hq && ordered[0].Slot == 3);
        });
        check("出售列表只使用有效行数，忽略二十行缓冲区内残留行", () =>
        {
            MarketItem[] inventory = [Item(10, 0), Item(11, 2)];
            var rows = new AgentRetainer.SellListEntry[20];
            rows[0] = Row(inventory[1]); rows[1] = Row(inventory[0]); rows[2] = Row(inventory[1]);
            Assert(NativeRetainerListingOrder.TryOrder(inventory, rows, 2, out var ordered));
            Assert(ordered.Select(x => x.Slot).SequenceEqual(new ushort[] { 2, 0 }));
        });
        check("列表尚未收齐或行数越界时不退回槽位顺序，不返回部分结果", () =>
        {
            MarketItem[] inventory = [Item(10, 0), Item(11, 2)];
            AgentRetainer.SellListEntry[] rows = [Row(inventory[0]), Row(inventory[1])];
            foreach (var count in new[] { -1, 0, 1, 3, 21 })
            {
                Assert(!NativeRetainerListingOrder.TryOrder(inventory, rows, count, out var ordered));
                Assert(ordered.Length == 0);
            }
            Assert(NativeRetainerListingOrder.TryOrder([], rows, 0, out var empty) && empty.Length == 0);
        });
        check("重复或无效槽位以及旧物品数量不匹配时等待新列表", () =>
        {
            MarketItem[] inventory = [Item(10, 0), Item(11, 2)];
            var original = Row(inventory[1]);
            foreach (var defect in new[] { "duplicate", "invalid", "item", "quantity" })
            {
                var row = original;
                if (defect == "duplicate") row.InventorySlot = 0;
                if (defect == "invalid") row.InventorySlot = 20;
                if (defect == "item") row.ItemId = 99;
                if (defect == "quantity") row.Quantity = 4;
                Assert(!NativeRetainerListingOrder.TryOrder(inventory, [Row(inventory[0]), row], 2, out var ordered));
                Assert(ordered.Length == 0);
            }
        });
        check("本批顺序不受原生列表重排影响，下一批读取最新顺序", () =>
        {
            MarketItem[] inventory = [Item(10, 0), Item(11, 2)];
            AgentRetainer.SellListEntry[] rows = [Row(inventory[1]), Row(inventory[0])];
            Assert(NativeRetainerListingOrder.TryOrder(inventory, rows, 2, out var first));
            (rows[0], rows[1]) = (rows[1], rows[0]);
            Assert(NativeRetainerListingOrder.TryOrder(inventory, rows, 2, out var next));
            Assert(first.Select(x => x.Slot).SequenceEqual(new ushort[] { 2, 0 }));
            Assert(next.Select(x => x.Slot).SequenceEqual(new ushort[] { 0, 2 }));
        });
    }
}
