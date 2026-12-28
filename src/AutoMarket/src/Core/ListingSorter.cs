namespace AutoMarket.Core;

public enum EquipmentPart { MainHand, OffHand, Head, Body, Hands, Legs, Feet, Ears, Neck, Wrists, Ring, None }
public sealed record EquipmentSortInfo(string GroupKey, string GroupName, EquipmentPart Part);

internal static class ListingSorter
{
    public static MarketItem[] Order(IEnumerable<MarketItem> listings, ListingSort sort, Func<uint, EquipmentSortInfo?> equipment)
    {
        return sort switch
        {
            ListingSort.ItemId => listings.OrderBy(x => x.Key.Id).ThenBy(x => x.Slot).ToArray(),
            ListingSort.Category => listings.OrderBy(x => x.Category).ThenBy(x => x.Slot).ToArray(),
            ListingSort.EquipmentSet => listings.Select(x => (Item: x, Gear: equipment(x.Key.Id)))
                .OrderBy(x => x.Gear == null ? 1 : 0)
                .ThenBy(x => x.Gear?.GroupKey ?? $"{x.Item.Category:D10}", StringComparer.Ordinal)
                .ThenBy(x => x.Gear?.Part ?? EquipmentPart.None)
                .ThenBy(x => x.Item.Key.Id).ThenBy(x => x.Item.Key.Hq).ThenBy(x => x.Item.Slot)
                .Select(x => x.Item).ToArray(),
            _ => listings.OrderBy(x => x.Slot).ToArray()
        };
    }

    public static string PartName(EquipmentPart part) => part switch
    {
        EquipmentPart.MainHand => "主手", EquipmentPart.OffHand => "副手", EquipmentPart.Head => "头部",
        EquipmentPart.Body => "身体", EquipmentPart.Hands => "手部", EquipmentPart.Legs => "腿部",
        EquipmentPart.Feet => "脚部", EquipmentPart.Ears => "耳饰", EquipmentPart.Neck => "项链",
        EquipmentPart.Wrists => "手镯", EquipmentPart.Ring => "戒指", _ => "其他"
    };
}
