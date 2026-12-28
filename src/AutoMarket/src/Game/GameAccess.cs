using AutoMarket.Core;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace AutoMarket.Game;

internal static unsafe class GameAccess
{
    internal static bool ListingSortPending { get; set; }
    private static readonly string[] SellMenu = ["玩家所持物品", "Sell items in your inventory", "プレイヤー所持品から", "플레이어 소지품에서", "Gegenstände aus dem eigenen Inventar", "Mettre en vente un objet de votre inventaire"];

    public static bool AtBell => Services.ClientState.IsLoggedIn && Services.Condition[ConditionFlag.OccupiedSummoningBell];
    public static AtkUnitBase* Addon(string name) => (AtkUnitBase*)Services.GameGui.GetAddonByName(name).Address;
    public static bool Ready(string name) { var p = Addon(name); return p != null && p->IsVisible && p->IsReady && p->RootNode != null; }
    public static ulong ActiveRetainer
    {
        get { if (!AtBell) return 0; var m = RetainerManager.Instance(); var r = m == null ? null : m->GetActiveRetainer(); return r == null ? 0 : r->RetainerId; }
    }
    public static string ItemName(uint id) => Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id)?.Name.ToString() ?? $"物品 {id}";
    public static uint VendorPrice(ItemKey key)
    {
        return VendorPrice(Services.Data.GetExcelSheet<Item>().GetRowOrDefault(key.Id), key.Hq);
    }
    private static uint VendorPrice(Item? row, bool hq, int materiaCount = 0) => row.HasValue
        ? VendorPricing.UnitPrice(row.Value.PriceLow, hq, row.Value.FilterGroup, materiaCount) : 0;
    public static List<RetainerInfo> Retainers()
    {
        List<RetainerInfo> result = [];
        if (!AtBell) return result;
        var m = RetainerManager.Instance();
        if (m == null || !m->IsReady) return result;
        for (uint i = 0; i < m->GetRetainerCount(); i++)
        {
            var r = m->GetRetainerBySortedIndex(i);
            if (r != null && r->Available) result.Add(new(i, r->RetainerId, r->NameString, r->MarketItemCount, r->Gil));
        }
        return result;
    }
    public static bool MarketLoaded => AtBell && ActiveRetainer != 0 && Ready("RetainerSellList") && Loaded(InventoryType.RetainerMarket);
    private static bool Loaded(InventoryType type)
    {
        var m = InventoryManager.Instance();
        var c = m == null ? null : m->GetInventoryContainer(type);
        return c != null && c->IsLoaded;
    }
    public static List<MarketItem> Listings()
    {
        List<MarketItem> result = [];
        if (!MarketLoaded) return result;
        var m = InventoryManager.Instance();
        var c = m->GetInventoryContainer(InventoryType.RetainerMarket);
        for (ushort i = 0; i < Math.Min(c->Size, 20); i++)
        {
            var slot = c->GetInventorySlot(i);
            if (slot == null || slot->ItemId == 0) continue;
            var key = new ItemKey(slot->GetBaseItemId(), slot->IsHighQuality());
            var row = Services.Data.GetExcelSheet<Item>().GetRowOrDefault(key.Id);
            result.Add(new(ActiveRetainer, i, key, ItemName(key.Id), slot->Quantity,
                (uint)m->GetRetainerMarketPrice((short)i), VendorPrice(row, key.Hq, slot->GetMateriaCount()), row?.ItemUICategory.RowId ?? 0,
                key.Id is >= 2 and <= 19, row?.StackSize ?? 1));
        }
        return result;
    }
    public static bool TryOrderListings(IReadOnlyList<MarketItem> selected, out MarketItem[] ordered)
    {
        ordered = [];
        if (selected.Count == 0) return true;
        if (ListingSortPending) return false;
        RequireRetainer(selected[0].RetainerId);
        if (!MarketLoaded) throw new InvalidOperationException("出售品列表已关闭");
        var inventory = Listings();
        foreach (var item in selected)
        {
            RequireRetainer(item.RetainerId);
            var current = inventory.FirstOrDefault(x => x.Slot == item.Slot);
            if (current == null || current.Key != item.Key || current.Quantity != item.Quantity)
                throw new InvalidOperationException("出售槽位中的物品已变化");
        }
        var agent = AgentRetainer.Instance();
        if (agent == null || !NativeRetainerListingOrder.TryOrder(inventory, agent->SellListEntries,
                agent->SellListEntryCount, out var all)) return false;
        if (NativeRetainerSellListValues.TryOrder(inventory, Addon("RetainerSellList")->AtkValuesSpan, out var visible)) all = visible;
        var selectedSlots = selected.Select(x => x.Slot).ToHashSet();
        ordered = all.Where(x => selectedSlots.Contains(x.Slot)).ToArray();
        return true;
    }
    public static List<BagItem> Bags(bool retainer = false) => ReadBags(NativeInventorySources.Bags(retainer));
    public static List<BagItem> BagsForSaleSource(BagItem item) => ReadBags(NativeInventorySources.ForSaleSource((InventoryType)item.Container));
    public static IReadOnlyList<InventoryType> PlayerReturnContainers(uint itemId)
    {
        var row = Services.Data.GetExcelSheet<Item>().GetRowOrDefault(itemId);
        var part = row.HasValue ? EquipmentSetCatalog.Part(row.Value.EquipSlotCategory.Value) : EquipmentPart.None;
        return NativeInventorySources.ForPlayerReturn(part);
    }
    public static bool TryReadReturnInventory(IReadOnlyList<InventoryType> containers, out List<BagItem> inventory)
    {
        inventory = [];
        // Capture a complete baseline before withdrawing. A previously unloaded
        // armoury container must not make old equipment look newly returned.
        if (!AtBell || containers.Any(x => !Loaded(x))) return false;
        inventory = ReadBags(containers);
        return true;
    }
    private static List<BagItem> ReadBags(IEnumerable<InventoryType> containers)
    {
        List<BagItem> result = [];
        if (!AtBell) return result;
        var m = InventoryManager.Instance();
        if (m == null) return result;
        foreach (var type in containers)
        {
            var c = m->GetInventoryContainer(type);
            if (c == null || !c->IsLoaded) continue;
            for (ushort i = 0; i < c->Size; i++)
            {
                var item = BagItemFromSlot(type, i, c->GetInventorySlot(i));
                if (item != null) result.Add(item);
            }
        }
        return result;
    }
    private static BagItem? ReadBagItem(InventoryType type, ushort slot)
    {
        if (!AtBell) return null;
        var m = InventoryManager.Instance();
        var c = m == null ? null : m->GetInventoryContainer(type);
        if (c == null || !c->IsLoaded || slot >= c->Size) return null;
        return BagItemFromSlot(type, slot, c->GetInventorySlot(slot));
    }
    private static BagItem? BagItemFromSlot(InventoryType type, ushort slot, InventoryItem* item)
    {
        if (item == null || item->ItemId == 0 || item->Quantity < 1) return null;
        var key = new ItemKey(item->GetBaseItemId(), item->IsHighQuality());
        var row = Services.Data.GetExcelSheet<Item>().GetRowOrDefault(key.Id);
        var marketable = row.HasValue && !row.Value.IsUntradable && row.Value.ItemSearchCategory.RowId != 0 &&
            item->SpiritbondOrCollectability == 0 && (item->Flags & InventoryItem.ItemFlags.Collectable) == 0;
        return new((uint)type, slot, key, row?.Name.ToString() ?? $"物品 {key.Id}", item->Quantity,
            VendorPrice(row, key.Hq, item->GetMateriaCount()), marketable,
            type is InventoryType.Crystals or InventoryType.RetainerCrystals, row?.StackSize ?? 1);
    }
    public static void MergeStacks(BagItem from, BagItem into)
    {
        var actualFrom = ReadBagItem((InventoryType)from.Container, from.Slot);
        var actualInto = ReadBagItem((InventoryType)into.Container, into.Slot);
        if (!MarketLoaded || Ready("RetainerSell") || actualFrom != from || actualInto != into ||
            from.Key != into.Key || from.IsCrystal || !from.Marketable || !into.Marketable ||
            (from.Container == into.Container && from.Slot == into.Slot) || into.Quantity >= into.StackCapacity)
            throw new InvalidOperationException("合并来源、目标或界面已改变");
        InventoryManager.Instance()->MoveItemSlot((InventoryType)from.Container, from.Slot, (InventoryType)into.Container, into.Slot);
    }
    public static bool Matches(BagItem item, int quantity)
    {
        if (!AtBell || !Loaded((InventoryType)item.Container)) return false;
        var s = InventoryManager.Instance()->GetInventorySlot((InventoryType)item.Container, item.Slot);
        return s != null && s->GetBaseItemId() == item.Key.Id && s->IsHighQuality() == item.Key.Hq && s->Quantity >= quantity;
    }
    public static void RequireRetainer(ulong id)
    {
        if (id == 0 || ActiveRetainer != id) throw new InvalidOperationException("当前雇员已改变，任务已停止");
    }
    public static MarketItem RequireListing(MarketItem expected)
    {
        RequireRetainer(expected.RetainerId);
        if (!MarketLoaded) throw new InvalidOperationException("出售品列表已关闭");
        var current = Listings().FirstOrDefault(x => x.Slot == expected.Slot);
        if (current == null || current.Key != expected.Key || current.Quantity != expected.Quantity)
            throw new InvalidOperationException("出售槽位中的物品已变化");
        return current;
    }
    public static void Callback(AtkUnitBase* addon, params int[] args)
    {
        if (addon == null || !addon->IsReady) throw new InvalidOperationException("游戏界面尚未准备好");
        var values = stackalloc AtkValue[args.Length];
        for (var i = 0; i < args.Length; i++) values[i] = new AtkValue { Type = AtkValueType.Int, Int = args[i] };
        addon->FireCallback((uint)args.Length, values, true);
    }
    public static bool EnterRetainer(RetainerInfo expected)
    {
        if (!Ready("RetainerList")) return false;
        var actual = Retainers().FirstOrDefault(x => x.Id == expected.Id);
        if (actual == null) throw new InvalidOperationException("雇员已不可用");
        Callback(Addon("RetainerList"), 2, (int)actual.Index, 0, 0);
        return true;
    }
    public static bool OpenSellMenu() => SelectMenu("SelectString", SellMenu);
    public static bool SelectMenu(string addonName, params string[] texts)
    {
        if (!Ready(addonName)) return false;
        var a = Addon(addonName);
        var offset = addonName == "ContextMenu" ? 8 : 7;
        var count = addonName == "ContextMenu" ? (int)a->AtkValues[0].UInt : ((AddonSelectString*)a)->PopupMenu.PopupMenu.EntryCount;
        for (var i = 0; i < count && i + offset < a->AtkValuesCount; i++)
        {
            var value = a->AtkValues[i + offset];
            if (value.Type is not (AtkValueType.String or AtkValueType.ManagedString) || !value.String.HasValue) continue;
            var label = value.String.ToString();
            if (!texts.Any(x => !string.IsNullOrEmpty(x) && label.Contains(x, StringComparison.OrdinalIgnoreCase))) continue;
            if (addonName == "ContextMenu") Callback(a, 0, i, 0, 0, 0); else Callback(a, i);
            return true;
        }
        return false;
    }
    public static void SetPrice(MarketItem item, uint price)
    {
        RequireListing(item);
        if (price is < 1 or > 999_999_999) throw new InvalidOperationException("价格超出范围");
        InventoryManager.Instance()->SetRetainerMarketPrice((short)item.Slot, price);
        RaptureAtkModule.Instance()->AgentUpdateFlag |= RaptureAtkModule.AgentUpdateFlags.RetainerMarketInventoryUpdate;
    }
    public static void ReturnItem(MarketItem item, bool player)
    {
        RequireListing(item);
        var m = InventoryManager.Instance();
        if (player && m->GetEmptySlotsInBag() == 0)
            throw new InvalidOperationException("玩家背包没有空格，请整理后重试");
        if (player) m->MoveFromRetainerMarketToPlayerInventory(InventoryType.RetainerMarket, item.Slot, (uint)item.Quantity);
        else m->MoveFromRetainerMarketToRetainerInventory(InventoryType.RetainerMarket, item.Slot, (uint)item.Quantity);
    }
    public static bool ListingGone(MarketItem item)
    {
        RequireRetainer(item.RetainerId);
        if (!MarketLoaded) return false;
        var s = Listings().FirstOrDefault(x => x.Slot == item.Slot);
        return s == null || s.Key != item.Key;
    }
    public static void OpenNew(BagItem item)
    {
        if (!MarketLoaded || !item.Marketable || !Matches(item, 1)) throw new InvalidOperationException("物品不可上架或背包槽位已变化");
        if (Listings().Count >= 20) throw new InvalidOperationException("雇员出售品已满");
        AgentRetainer.Instance()->OpenRetainerSell((InventoryType)item.Container, item.Slot);
    }
    public static SellDialogKey? SellDialog()
    {
        if (!AtBell || !Ready("RetainerSell")) return null;
        var agent = AgentRetainer.Instance();
        var manager = InventoryManager.Instance();
        if (agent == null || manager == null || !Loaded(agent->SellItemInventoryType)) return null;
        var retainer = ActiveRetainer;
        if (retainer == 0) return null;
        var sourceSlot = NativeSaleDialog.SourceSlot(agent);
        var slot = manager->GetInventorySlot(agent->SellItemInventoryType, sourceSlot);
        return slot == null || slot->ItemId == 0 ? null : new(retainer, (uint)agent->SellItemInventoryType,
            sourceSlot, new(slot->GetBaseItemId(), slot->IsHighQuality()));
    }
    public static BagItem? NewDialogItem()
    {
        if (!AtBell || !Ready("RetainerSell")) return null;
        var a = AgentRetainer.Instance();
        if (a == null || a->SellItemInventoryType == InventoryType.RetainerMarket) return null;
        return NativeSaleDialog.ReadNewItem(a, ReadBagItem);
    }
    public static bool DialogMatches(BagItem item)
    {
        var actual = NewDialogItem();
        return actual != null && actual.Container == item.Container && actual.Slot == item.Slot && actual.Key == item.Key;
    }
    public static SaleDialogValues ReadSaleDialog() => NativeSaleDialog.Read(AgentRetainer.Instance(), (AddonRetainerSell*)Addon("RetainerSell"));
    public static void FillDialog(BagItem item, uint price, int quantity)
    {
        if (!DialogMatches(item) || !Matches(item, quantity)) throw new InvalidOperationException("上架窗口或物品数量已变化");
        var a = (AddonRetainerSell*)Addon("RetainerSell");
        if (a->AskingPrice == null || a->Quantity == null) throw new InvalidOperationException("无法取得上架输入框");
        var values = ReadSaleDialog();
        // An already synchronized field needs no new UI event. Check the agent too:
        // matching text alone does not mean the native sale value has been updated.
        if (values.AgentQuantity != quantity || values.InputQuantity != quantity)
            a->Quantity->InnerSetValue(quantity, true, false);
        if (values.AgentPrice != price || values.InputPrice != price)
            a->AskingPrice->InnerSetValue((int)price, true, false);
    }
}
