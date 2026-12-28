using AutoMarket.Core;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AutoMarket.Game;

internal static unsafe class NativeSaleDialog
{
    // The client/DR store a ushort at this position. The installed FFCS exposes
    // an int that also reads the following two bytes. Never compare that raw int
    // to a bag slot or pass the extra bits back to an inventory lookup.
    public static ushort SourceSlot(AgentRetainer* agent) => unchecked((ushort)agent->SellItemInventorySlot);

    public static BagItem? ReadNewItem(AgentRetainer* agent, Func<InventoryType, ushort, BagItem?> readSlot)
    {
        if (agent == null || agent->SellItemInventoryType == InventoryType.RetainerMarket) return null;
        var container = agent->SellItemInventoryType;
        var slot = SourceSlot(agent);
        var item = readSlot(container, slot);
        return item != null && item.Container == (uint)container && item.Slot == slot && item.Quantity > 0 ? item : null;
    }

    public static bool IsConfirmation(uint count, AtkValue* values) => count == 1 && values != null &&
        ((values->Type == AtkValueType.Int && values->Int == 0) || (values->Type == AtkValueType.UInt && values->UInt == 0));

    public static SaleDialogValues Read(AgentRetainer* agent, AddonRetainerSell* addon)
    {
        if (agent == null || addon == null || addon->AskingPrice == null || addon->Quantity == null)
            throw new InvalidOperationException("无法核对上架输入框，已阻止确认");
        return new(agent->SellItemUnitPrice, agent->SellItemQuantity, addon->AskingPrice->Value, addon->Quantity->Value);
    }
}
