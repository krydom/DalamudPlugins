using AutoMarket.Core;
using Lumina.Excel.Sheets;

namespace AutoMarket.Game;

/// <summary>Read the installed game's outfit membership once; cache metadata by base item ID.</summary>
internal sealed class EquipmentSetCatalog
{
    private readonly Dictionary<uint, (uint Id, string Name)> sets = [];
    private readonly Dictionary<uint, EquipmentSortInfo?> items = [];
    private bool initialized;

    public EquipmentSortInfo? Get(uint itemId)
    {
        if (items.TryGetValue(itemId, out var cached)) return cached;
        Initialize();
        EquipmentSortInfo? result = null;
        if (Services.Data.GetExcelSheet<Item>().GetRowOrDefault(itemId) is { } item)
        {
            var part = Part(item.EquipSlotCategory.Value);
            if (part != EquipmentPart.None)
            {
                if (sets.TryGetValue(itemId, out var set))
                    result = new($"0:{set.Id:D10}", set.Name, part);
                else if (item.ModelMain != 0)
                {
                    // Models are reused at different levels/jobs and across weapon,
                    // armour and accessory families; keep those groups distinct.
                    var family = part <= EquipmentPart.OffHand ? 0 : part <= EquipmentPart.Feet ? 1 : 2;
                    result = new($"1:{family}:{item.ModelMain:D20}:{item.LevelItem.RowId:D10}:{item.ClassJobCategory.RowId:D10}:{item.EquipRestriction.RowId:D10}:{item.ItemSeries.RowId:D10}",
                        "同模型装备", part);
                }
                else result = new($"2:{itemId:D10}", item.Name.ToString(), part);
            }
        }
        items[itemId] = result;
        return result;
    }

    private void Initialize()
    {
        if (initialized) return;
        // A piece can occur in more than one outfit. Use the lowest set ID consistently.
        foreach (var set in Services.Data.GetExcelSheet<MirageStoreSetItem>().OrderBy(x => x.RowId))
        {
            var name = GameAccess.ItemName(set.RowId);
            uint[] members = [set.MainHand.RowId, set.OffHand.RowId, set.Head.RowId, set.Body.RowId, set.Hands.RowId,
                set.Legs.RowId, set.Feet.RowId, set.Earrings.RowId, set.Necklace.RowId, set.Bracelets.RowId, set.Ring.RowId];
            foreach (var id in members.Where(x => x != 0)) sets.TryAdd(id, (set.RowId, name));
        }
        initialized = true;
    }

    internal static EquipmentPart Part(EquipSlotCategory slot)
    {
        if (slot.MainHand > 0) return EquipmentPart.MainHand;
        if (slot.OffHand > 0) return EquipmentPart.OffHand;
        if (slot.Head > 0) return EquipmentPart.Head;
        if (slot.Body > 0) return EquipmentPart.Body;
        if (slot.Gloves > 0) return EquipmentPart.Hands;
        if (slot.Legs > 0) return EquipmentPart.Legs;
        if (slot.Feet > 0) return EquipmentPart.Feet;
        if (slot.Ears > 0) return EquipmentPart.Ears;
        if (slot.Neck > 0) return EquipmentPart.Neck;
        if (slot.Wrists > 0) return EquipmentPart.Wrists;
        if (slot.FingerL > 0 || slot.FingerR > 0) return EquipmentPart.Ring;
        return EquipmentPart.None;
    }
}
