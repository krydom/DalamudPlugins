using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoMarket.Core;

public static class RuleSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    { WriteIndented = true, PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };
    public static string Export(ItemRule rule) => JsonSerializer.Serialize(rule, Options);
    public static ItemRule Clone(ItemRule rule) => Import(Export(rule));
    public static ItemRule Import(string json)
    {
        if (json.Length > 64 * 1024) throw new InvalidOperationException("规则文本超过 64 KiB");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("需要一个物品规则 JSON 对象");
        if (!root.TryGetProperty("ItemId", out _) && !root.TryGetProperty("ItemID", out _))
            throw new InvalidOperationException("缺少物品 ID");
        ItemRule rule;
        if (root.TryGetProperty("AdjustValues", out var values))
        {
            uint Get(string name, uint fallback = 0) => root.TryGetProperty(name, out var v) && v.TryGetUInt32(out var n) ? n : fallback;
            rule = new ItemRule { ItemId = Get("ItemID"), Hq = root.TryGetProperty("IsHQ", out var hq) && hq.GetBoolean(),
                Name = root.TryGetProperty("ItemName", out var name) ? name.GetString() ?? "" : "", Minimum = Get("PriceMinimum", 1),
                Maximum = Get("PriceMaximum", 999_999_999), Expected = Get("PriceExpected", 100), MaxReduction = Get("PriceMaxReduction"),
                StackSize = (int)Math.Min(Get("UpshelfCount"), 9999),
                Mode = root.TryGetProperty("AdjustBehavior", out var mode) && mode.ToString() is "1" or "百分比" ? ReductionMode.Percentage : ReductionMode.Fixed };
            foreach (var x in values.EnumerateObject())
                if (x.Name is "0" or "固定值") rule.Reduction = x.Value.GetInt32();
                else if (x.Name is "1" or "百分比") rule.Percentage = x.Value.GetDecimal();
            if (root.TryGetProperty("AbortLogic", out var guards))
                foreach (var x in guards.EnumerateObject())
                {
                    PriceCondition conditions = 0;
                    if (int.TryParse(x.Name, out var n)) conditions = (PriceCondition)((n & 126) >> 1);
                    else
                    {
                        string[] labels = ["低于最小值", "低于预期值", "低于收购价", "大于可接受降价值", "高于预期值", "高于最大值"];
                        for (var i = 0; i < labels.Length; i++) if (x.Name.Contains(labels[i])) conditions |= (PriceCondition)(1 << i);
                    }
                    string[] actions = ["无", "收回至雇员", "收回至背包", "出售至系统商店", "改价至最小值", "改价至预期值", "改价至最高值"];
                    RuleAction[] mapped = [RuleAction.Skip, RuleAction.ReturnToRetainer, RuleAction.ReturnToPlayer, RuleAction.Vendor, RuleAction.Minimum, RuleAction.Expected, RuleAction.Maximum];
                    var index = int.TryParse(x.Value.ToString(), out var val) ? val : Array.IndexOf(actions, x.Value.ToString());
                    if (conditions != 0 && index >= 0 && index < mapped.Length) rule.Guards.Add(new() { Conditions = conditions, Action = mapped[index] });
                }
        }
        else rule = JsonSerializer.Deserialize<ItemRule>(json, Options) ?? throw new InvalidOperationException("无效规则");
        rule.Normalize();
        return rule;
    }
}
