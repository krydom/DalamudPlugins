namespace AutoMarket.Core;

internal interface IStackSaleOperations
{
    IReadOnlyList<BagItem> Inventory();
    bool CanSell(int quantity);
    PriceDecision? CachedDisposition();
    IEnumerable<WorkStep> DisposeStock(BagItem item, int quantity, PriceDecision decision, Action acknowledged, Action validateInventory);
    IEnumerable<WorkStep> CloseDialog(BagItem item);
    void Merge(BagItem from, BagItem into);
    IEnumerable<WorkStep> Sell(BagItem item, int quantity, bool dialogOpen, Action acknowledged, Action validateInventory);
    void Log(string message);
}

/// <summary>Freeze one item's inventory, prepare each quantity, then wait for its sale receipt.</summary>
internal sealed class StackSaleWorkflow(WorkQueue queue, IStackSaleOperations operations, int timeoutMs)
{
    private sealed class Plan(BagItem anchor, BagItem[] sources, int[] batches, bool dialogOpen, bool allMatching)
    {
        public readonly BagItem Anchor = anchor;
        public Dictionary<(uint, ushort), BagItem> Expected = sources.ToDictionary(Key);
        public readonly int[] Batches = batches;
        public readonly int Total = batches.Sum();
        public int Completed;
        public int Index;
        public BagItem? OpenDialog = dialogOpen ? anchor : null;
        public readonly bool AllMatching = allMatching;
    }

    private static (uint, ushort) Key(BagItem item) => (item.Container, item.Slot);

    public IEnumerable<WorkStep> Build(BagItem source, IReadOnlyList<BagItem> inventory, IReadOnlyList<int> quantities, bool dialogOpen,
        bool allMatching = false)
    {
        var sources = InventoryPlanner.SaleSources(source, inventory, allMatching);
        var batches = quantities.ToArray();
        if (batches.Length == 0) return dialogOpen ? operations.CloseDialog(source) : [];
        if (batches.Any(x => x <= 0 || x > source.StackCapacity) || batches.Sum(x => (long)x) > sources.Sum(x => (long)x.Quantity))
            throw new InvalidOperationException("拆分出售数量无效");
        return Next(new(source, sources, batches, dialogOpen, allMatching));
    }

    private Dictionary<(uint, ushort), BagItem> Read(Plan plan) =>
        InventoryPlanner.SaleSources(plan.Anchor, operations.Inventory(), plan.AllMatching).ToDictionary(Key);

    private static bool Matches(IReadOnlyDictionary<(uint, ushort), BagItem> expected, IReadOnlyDictionary<(uint, ushort), BagItem> actual) =>
        expected.Count == actual.Count && expected.All(x => actual.TryGetValue(x.Key, out var item) &&
            item.Key == x.Value.Key && item.Quantity == x.Value.Quantity && item.StackCapacity == x.Value.StackCapacity);

    private void RequireInventory(Plan plan)
    {
        if (!Matches(plan.Expected, Read(plan)))
            throw new InvalidOperationException("拆分出售的背包物品或数量已改变，停止后续组");
    }

    private IEnumerable<WorkStep> Close(Plan plan)
    {
        var open = plan.OpenDialog;
        if (open == null) return [];
        plan.OpenDialog = null;
        return operations.CloseDialog(open);
    }

    private IEnumerable<WorkStep> Next(Plan plan)
    {
        yield return new($"准备 {plan.Anchor.Name} 第 {plan.Index + 1}/{plan.Batches.Length} 组（{plan.Batches[plan.Index]} 个）", () =>
        {
            RequireInventory(plan);
            // A shop sale consumes physical stacks directly. It needs neither a
            // market slot nor 99-unit preparation, even when inventory is scattered.
            if (operations.CachedDisposition() is { } disposition)
            {
                var source = plan.Expected.Values.OrderByDescending(x =>
                    plan.OpenDialog != null && Key(x) == Key(plan.OpenDialog)).ThenByDescending(x => x.Quantity).First();
                var remaining = plan.Batches.Skip(plan.Index).Sum();
                var amount = disposition.Action == RuleAction.Vendor ? Math.Min(source.Quantity, remaining) : remaining;
                queue.Prepend(Submit(plan, source, amount, disposition));
                return true;
            }
            var quantity = plan.Batches[plan.Index];
            if (!operations.CanSell(quantity)) { queue.Prepend(Close(plan)); return true; }
            var ready = plan.Expected.Values.Where(x => x.Quantity >= quantity)
                .OrderByDescending(x => plan.OpenDialog != null && Key(x) == Key(plan.OpenDialog))
                .ThenBy(x => x.Quantity).FirstOrDefault();
            if (ready != null)
            {
                queue.Prepend(Submit(plan, ready, quantity));
                return true;
            }

            // No single slot can supply this listing. Move compatible stacks together;
            // normal MoveItemSlot merges up to the item's real inventory stack capacity.
            var into = plan.Expected.Values.OrderByDescending(x => x.Quantity).FirstOrDefault();
            var from = plan.Expected.Values.Where(x => into != null && Key(x) != Key(into)).OrderBy(x => x.Quantity).FirstOrDefault();
            if (into == null || from == null || into.IsCrystal || into.StackCapacity <= into.Quantity)
                throw new InvalidOperationException("无法合并出本组所需数量，停止后续出售");
            var moved = (int)Math.Min(from.Quantity, (long)into.StackCapacity - into.Quantity);
            var after = new Dictionary<(uint, ushort), BagItem>(plan.Expected);
            SetQuantity(after, from, from.Quantity - moved);
            SetQuantity(after, into, into.Quantity + moved);
            var merge = Close(plan).ToList();
            merge.Add(new("合并同物品同品质的堆叠", () =>
            {
                RequireInventory(plan);
                operations.Merge(from, into);
                return true;
            }, IntervalMs: 0));
            merge.Add(new("等待堆叠合并完成", () =>
            {
                var current = Read(plan);
                if (!Matches(after, current)) return false;
                plan.Expected = after;
                queue.Prepend(Next(plan));
                return true;
            }, Math.Min(timeoutMs, 5000), IntervalMs: 0, ContinueImmediately: true));
            queue.Prepend(merge);
            return true;
        }, IntervalMs: 0, ContinueImmediately: true);
    }

    private IEnumerable<WorkStep> Submit(Plan plan, BagItem source, int quantity, PriceDecision? disposition = null)
    {
        var useOpen = disposition == null && plan.OpenDialog != null && Key(source) == Key(plan.OpenDialog);
        if (!useOpen) foreach (var step in Close(plan)) yield return step;
        var acknowledged = false;
        void Validate() => RequireInventory(plan);
        void Acknowledge() => acknowledged = true;
        var work = disposition == null
            ? operations.Sell(source, quantity, useOpen, Acknowledge, Validate)
            : operations.DisposeStock(source, quantity, disposition, Acknowledge, Validate);
        foreach (var step in work) yield return step;
        yield return new("继续处理剩余库存", () =>
        {
            if (!acknowledged) return true;
            SetQuantity(plan.Expected, source, source.Quantity - quantity);
            RequireInventory(plan);
            plan.OpenDialog = null;
            plan.Completed++;
            // Direct shop sales may consume several planned market batches at once.
            var consumed = quantity;
            while (plan.Index < plan.Batches.Length && consumed >= plan.Batches[plan.Index])
                consumed -= plan.Batches[plan.Index++];
            if (consumed > 0) plan.Batches[plan.Index] -= consumed;
            if (plan.Index < plan.Batches.Length) queue.Prepend(Next(plan));
            else if (plan.Completed > 1) operations.Log($"{source.Name}：出售完成，共 {plan.Completed} 次、{plan.Total} 个");
            return true;
        }, IntervalMs: 0, ContinueImmediately: true);
    }

    private static void SetQuantity(Dictionary<(uint, ushort), BagItem> inventory, BagItem item, int quantity)
    {
        if (quantity == 0) inventory.Remove(Key(item));
        else inventory[Key(item)] = item with { Quantity = quantity };
    }
}
