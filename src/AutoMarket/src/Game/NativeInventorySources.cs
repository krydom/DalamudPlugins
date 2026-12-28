using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AutoMarket.Game;

internal static class NativeInventorySources
{
    private static readonly InventoryType[] PlayerBags = [InventoryType.Inventory1, InventoryType.Inventory2,
        InventoryType.Inventory3, InventoryType.Inventory4, InventoryType.Crystals];
    private static readonly InventoryType[] RetainerBags = [InventoryType.RetainerPage1, InventoryType.RetainerPage2,
        InventoryType.RetainerPage3, InventoryType.RetainerPage4, InventoryType.RetainerPage5,
        InventoryType.RetainerPage6, InventoryType.RetainerPage7, InventoryType.RetainerCrystals];

    public static IReadOnlyList<InventoryType> Bags(bool retainer = false) => retainer ? RetainerBags : PlayerBags;

    public static IReadOnlyList<InventoryType> ForPlayerReturn(EquipmentPart part)
    {
        InventoryType? armory = part switch
        {
            EquipmentPart.MainHand => InventoryType.ArmoryMainHand,
            EquipmentPart.OffHand => InventoryType.ArmoryOffHand,
            EquipmentPart.Head => InventoryType.ArmoryHead,
            EquipmentPart.Body => InventoryType.ArmoryBody,
            EquipmentPart.Hands => InventoryType.ArmoryHands,
            EquipmentPart.Legs => InventoryType.ArmoryLegs,
            EquipmentPart.Feet => InventoryType.ArmoryFeets,
            EquipmentPart.Ears => InventoryType.ArmoryEar,
            EquipmentPart.Neck => InventoryType.ArmoryNeck,
            EquipmentPart.Wrists => InventoryType.ArmoryWrist,
            EquipmentPart.Ring => InventoryType.ArmoryRings,
            _ => null,
        };
        // Observe only possible player destinations. This does not expand bulk-sale
        // sources to stored or equipped gear, retainer inventory, or the saddlebag.
        return armory.HasValue ? [.. PlayerBags, armory.Value] : PlayerBags;
    }

    public static IReadOnlyList<InventoryType> ForSaleSource(InventoryType source)
    {
        if (source == InventoryType.RetainerMarket) return [];
        // A game-opened sale can originate in the armoury chest. Missing from the
        // normal player bags does not mean it belongs to the retainer. Include the
        // actual source in quantity/keep planning without expanding bulk auto-list.
        var bags = RetainerBags.Contains(source) ? RetainerBags : PlayerBags;
        return bags.Contains(source) ? bags : [.. bags, source];
    }
}
