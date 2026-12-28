using AutoMarket.Core;
using AutoMarket.Game;
using FFXIVClientStructs.FFXIV.Client.Game;

internal static class ReturnInventoryChecks
{
    private static void Assert(bool value) { if (!value) throw new Exception("Assertion failed"); }
    private static void Reject(Action action)
    {
        try { action(); } catch (InvalidOperationException) { return; }
        throw new Exception("Expected inventory validation failure");
    }
    private static BagItem Item(InventoryType container, ushort slot, bool hq = false, int quantity = 1) =>
        new((uint)container, slot, new(10, hq), "收回装备", quantity, 100, true, false, 1);
    private static BagItem[] Read(EquipmentPart part, params BagItem[] stock)
    {
        var sources = NativeInventorySources.ForPlayerReturn(part);
        return stock.Where(x => sources.Contains((InventoryType)x.Container)).ToArray();
    }

    public static void Run(Action<string, Action> check)
    {
        foreach (var (part, container) in new[]
        {
            (EquipmentPart.MainHand, InventoryType.ArmoryMainHand), (EquipmentPart.OffHand, InventoryType.ArmoryOffHand),
            (EquipmentPart.Head, InventoryType.ArmoryHead), (EquipmentPart.Body, InventoryType.ArmoryBody),
            (EquipmentPart.Hands, InventoryType.ArmoryHands), (EquipmentPart.Legs, InventoryType.ArmoryLegs),
            (EquipmentPart.Feet, InventoryType.ArmoryFeets), (EquipmentPart.Ears, InventoryType.ArmoryEar),
            (EquipmentPart.Neck, InventoryType.ArmoryNeck), (EquipmentPart.Wrists, InventoryType.ArmoryWrist),
            (EquipmentPart.Ring, InventoryType.ArmoryRings),
        })
            check($"收回 {part} 后同时查普通背包和 {container}，只解析本次新增槽位", () =>
            {
                var old = Item(container, 2); var returned = Item(container, 5);
                var player = Item(InventoryType.Inventory1, 3); var retainer = Item(InventoryType.RetainerPage1, 4);
                var equipped = Item(InventoryType.EquippedItems, 0);
                var before = Read(part, old, player, retainer, equipped);
                Assert(before.SequenceEqual([old, player]));
                var receipt = new ReturnedItemReceipt(before, returned.Key, 1);
                Assert(!receipt.TryResolve(before, out _));
                Assert(receipt.TryResolve(Read(part, old, player, retainer, equipped, returned), out var parts));
                Assert(parts.Count == 1 && parts[0] == (returned, 1));
                Assert(NativeInventorySources.ForSaleSource(container).Contains(container));
                Assert(!NativeInventorySources.Bags().Contains(container));
            });
        check("复现戒指进入兵装库：旧查询无背包增量，新回执识别 ArmoryRings 真实槽位", () =>
        {
            var ring = Item(InventoryType.ArmoryRings, 18);
            Assert(!NativeInventorySources.Bags().Contains((InventoryType)ring.Container));
            Assert(new ReturnedItemReceipt([], ring.Key, 1).TryResolve(Read(EquipmentPart.Ring, ring), out var parts));
            Assert(parts.Single() == (ring, 1));
        });
        check("兵装库已满而游戏收回至普通背包时，同一核对路径继续识别", () =>
        {
            var stored = Item(InventoryType.ArmoryRings, 0); var returned = Item(InventoryType.Inventory3, 12);
            var receipt = new ReturnedItemReceipt(Read(EquipmentPart.Ring, stored), returned.Key, 1);
            Assert(receipt.TryResolve(Read(EquipmentPart.Ring, stored, returned), out var parts) && parts.Single() == (returned, 1));
        });
        check("HQ 戒指只匹配 HQ 增量，新增 NQ 不能代替收到 HQ", () =>
        {
            var old = Item(InventoryType.ArmoryRings, 0, true);
            var nq = Item(InventoryType.ArmoryRings, 2); var hq = Item(InventoryType.ArmoryRings, 3, true);
            var receipt = new ReturnedItemReceipt([old], hq.Key, 1);
            Assert(!receipt.TryResolve([old, nq], out _));
            Assert(receipt.TryResolve([old, nq, hq], out var parts) && parts.Single() == (hq, 1));
        });
        check("货架先消失或库存分次到账时等待足额增量，不把原有装备当作已收回", () =>
        {
            var old = Item(InventoryType.ArmoryRings, 0);
            var first = Item(InventoryType.Inventory1, 1); var second = Item(InventoryType.ArmoryRings, 2);
            var receipt = new ReturnedItemReceipt([old], first.Key, 2);
            Assert(!receipt.TryResolve([old], out _));
            Assert(!receipt.TryResolve([old, first], out _));
            Assert(receipt.TryResolve([old, first, second], out var parts));
            Assert(parts.Count == 2 && parts.Sum(x => x.Quantity) == 2 && parts.All(x => x.Item != old));
        });
        check("普通堆叠收回合并旧库存仍只出售增量，不出售原有数量", () =>
        {
            var old = Item(InventoryType.Inventory1, 1, quantity: 90) with { StackCapacity = 99 };
            var merged = old with { Quantity = 99 }; var rest = old with { Slot = 2, Quantity = 11 };
            var receipt = new ReturnedItemReceipt([old], old.Key, 20);
            Assert(!receipt.TryResolve([merged], out _));
            Assert(receipt.TryResolve([merged, rest], out var parts) && parts.SequenceEqual(new[] { (merged, 9), (rest, 11) }));
        });
        check("原有装备移位、消失、换品质或属性改变时停止，避免误认成新收回物品", () =>
        {
            var old = Item(InventoryType.ArmoryRings, 2); var returned = Item(InventoryType.ArmoryRings, 3);
            var receipt = new ReturnedItemReceipt([old], old.Key, 1);
            foreach (var changed in new[] { old with { Slot = 5 }, old with { Key = new(10, true) },
                old with { Marketable = false }, old with { VendorPrice = 0 } })
                Reject(() => receipt.TryResolve([changed, returned], out _));
            Reject(() => receipt.TryResolve([returned], out _));
        });
        check("同品质意外多出装备时拒绝出售，不能计入本次收回", () =>
        {
            var first = Item(InventoryType.ArmoryRings, 1); var second = Item(InventoryType.ArmoryRings, 2);
            var receipt = new ReturnedItemReceipt([], first.Key, 1);
            Reject(() => receipt.TryResolve([first, second], out _));
        });
        check("其他兵装栏、雇员库存和已装备物品不属于戒指收回候选范围", () =>
        {
            var ring = Item(InventoryType.ArmoryRings, 1);
            BagItem[] stock = [ring with { Container = (uint)InventoryType.ArmoryBody },
                ring with { Container = (uint)InventoryType.RetainerPage1 }, ring with { Container = (uint)InventoryType.EquippedItems }];
            Assert(Read(EquipmentPart.Ring, stock).Length == 0);
            Assert(NativeInventorySources.ForPlayerReturn(EquipmentPart.None).SequenceEqual(NativeInventorySources.Bags()));
        });
        check("不可出售的装备进入兵装库也能确认收回，低利润规则仍选择保留", () =>
        {
            var ring = Item(InventoryType.ArmoryRings, 1) with { VendorPrice = 0 };
            Assert(new LowProfitPolicy(10, 5).Evaluate(1, ring.VendorPrice)?.Action == RuleAction.ReturnToPlayer);
            Assert(new ReturnedItemReceipt([], ring.Key, 1).TryResolve([ring], out var parts) && parts.Single().Item == ring);
        });
    }
}
