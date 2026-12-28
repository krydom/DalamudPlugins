using AutoMarket;
using AutoMarket.Core;

internal static class NewListingChecks
{
    private static void Assert(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
    private static BagItem Item(int quantity, bool crystal = false, ushort slot = 0) =>
        new(0, slot, new(100, false), crystal ? "火之碎晶" : "物品", quantity, 1, true, crystal);

    public static void Run(Action<string, Action> check)
    {
        check("新配置默认自动定价并确认上架，普通物品最多 99", () =>
        {
            var config = new Configuration(); config.Normalize(); var item = Item(99);
            Assert(config.AutoPriceNew && config.AutoConfirmNew);
            Assert(InventoryPlanner.ListQuantity(config.Rule(item.Key), item, [item]) == 99);
        });
        check("旧配置自动启用上架确认并保留查价间隔和已有物品规则", () =>
        {
            var rule = new ItemRule { ItemId = 100, KeepQuantity = 15, Minimum = 500 };
            var config = new Configuration { Version = 2, AutoConfirmNew = false, SearchIntervalMs = 2000,
                Rules = new() { [rule.Key.ToString()] = rule } };
            config.Normalize();
            Assert(config.Version == 5 && config.AutoConfirmNew && config.AutoPriceNew && config.SearchIntervalMs == 2000);
            Assert(config.Rule(rule.Key).KeepQuantity == 15 && config.Rule(rule.Key).Minimum == 500);
        });
        check("迁移后关闭自动确认的选择在重新加载时保留", () =>
        {
            var config = new Configuration { Version = 2, AutoConfirmNew = false }; config.Normalize();
            config.AutoConfirmNew = false; config.Normalize();
            var json = System.Text.Json.JsonSerializer.Serialize(config);
            var restored = System.Text.Json.JsonSerializer.Deserialize<Configuration>(json)!; restored.Normalize();
            Assert(restored.Version == 5 && !restored.AutoConfirmNew);
        });
        check("最大上架数量按当前来源堆叠计算，不合并其他背包槽位", () =>
        {
            var item = Item(37);
            Assert(InventoryPlanner.ListQuantity(new(), item, [item, Item(99, slot: 1)]) == 37);
        });
        check("碎晶水晶晶簇上架最多 3000，低于 3000 使用实际库存", () =>
        {
            foreach (var quantity in new[] { 1, 50, 2999, 3000, 3001, 9999 })
            {
                var item = Item(quantity, crystal: true);
                Assert(InventoryPlanner.ListQuantity(new(), item, [item]) == Math.Min(quantity, 3000));
            }
        });
        check("水晶即使规则允许整组 9999，单次上架也不超过 3000", () =>
        {
            var item = Item(9999, crystal: true);
            Assert(InventoryPlanner.ListQuantity(new() { StackSize = 9999 }, item, [item]) == 3000);
        });
        check("水晶保留量高于可售差额时减量上架，不消耗保留库存", () =>
        {
            var item = Item(3500, crystal: true);
            Assert(InventoryPlanner.ListQuantity(new() { KeepQuantity = 1000 }, item, [item]) == 2500);
            Assert(InventoryPlanner.ListQuantity(new() { KeepQuantity = 3500 }, item, [item]) == 0);
        });
        check("名称带水晶的普通道具不会误用元素水晶数量限制", () =>
        {
            var item = Item(5000) with { Name = "普通水晶道具" };
            Assert(InventoryPlanner.ListQuantity(new(), item, [item]) == 99);
        });
        check("配置了更小单次上架数的物品继续遵守明确上限", () =>
        {
            foreach (var crystal in new[] { false, true })
            {
                var item = Item(9999, crystal);
                Assert(InventoryPlanner.ListQuantity(new() { StackSize = 50 }, item, [item]) == 50);
            }
        });
        check("来源没有库存时普通道具和水晶都不生成零数量上架", () =>
        {
            foreach (var crystal in new[] { false, true })
            {
                var item = Item(0, crystal);
                Assert(InventoryPlanner.ListQuantity(new(), item, [item]) == 0);
            }
        });
        check("普通堆叠超过 99 时只计划 99，不被 109 或 9999 个库存阻挡", () =>
        {
            foreach (var quantity in new[] { 1, 50, 98, 99, 100, 109, 9999 })
            {
                var item = Item(quantity);
                Assert(InventoryPlanner.ListQuantity(new(), item, [item]) == Math.Min(quantity, 99));
                Assert(InventoryPlanner.ListQuantity(new() { StackSize = 9999 }, item, [item]) == Math.Min(quantity, 99));
            }
        });
        check("99 个上架仍尊重保留量，不把玩家需要保留的物品一起卖出", () =>
        {
            var item = Item(109);
            Assert(InventoryPlanner.ListQuantity(new() { KeepQuantity = 20 }, item, [item]) == 89);
            Assert(InventoryPlanner.ListQuantity(new() { KeepQuantity = 109 }, item, [item]) == 0);
        });
    }
}
