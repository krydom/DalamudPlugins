using System.Numerics;
using AutoBeastmaster.Core;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Dalamud.Game.ClientState.Objects.Enums;
using Native = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace AutoBeastmaster.Game;

// Only the single transaction explicitly selected by the player is in scope.
// There is no generic yes/no handler, no row-index fallback, and no resend.
internal sealed unsafe class KornagoShop
{
    private enum Stage
    {
        Talk, Menu, Browse, Confirm, Receipt, Leave
    }
    private Stage stage;
    private long started, next;
    private readonly Beast beast;
    private readonly ulong character;
    private ulong npc;
    private readonly string label;
    private ushort storeId;
    private Purchase receipt;
    public Order Request
    {
        get;
    }
    public string Status { get; private set; } = "";
    public bool Complete
    {
        get; private set;
    }
    public string? Error
    {
        get; private set;
    }
    public KornagoShop(Order a, World w)
    {
        Request = a;
        beast = Catalog.Entry((int)a.Target);
        character = w.Owner;
        started = w.Now;
        label = beast.Crystal == 51734 ? "低纯度兽核晶" : "高纯度兽核晶";
    }
    private static AtkUnitBase* Get(string name)
    {
        var ui = RaptureAtkUnitManager.Instance();
        if (ui == null)
            return null;
        var box = ui->GetAddonByName(name, 1);
        return box != null && box->IsVisible && box->IsReady ? box : null;
    }
    private static Offer[]? Read(AgentShop* agent)
    {
        if (agent == null || !agent->IsAgentActive() || agent->ItemReceive == null || agent->ItemCost == null ||
            agent->ItemReceiveCount is < 1 or > 128 || agent->ItemCostCount is < 1 or > 384)
            return null;
        var items = agent->ItemReceiveSpan;
        var costs = agent->ItemCostSpan;
        if (items.Length < 1 || costs.Length % items.Length != 0)
            return null;
        int n = costs.Length / items.Length;
        if (n is < 1 or > 3)
            return null;
        var offers = new Offer[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var price = costs[i * n];
            bool extra = false;
            for (int j = 1; j < n; j++)
                if (costs[i * n + j].ItemId != 0 || costs[i * n + j].ItemCount != 0)
                    extra = true;
            offers[i] = new(item.ItemId, item.ItemCount, price.ItemId, price.ItemCount, extra);
        }
        return offers;
    }
    private static AtkUnitBase* Menu(out PopupMenu* entries)
    {
        entries = null;
        var text = (AddonSelectString*)Get("SelectString");
        if (text != null)
        {
            entries = &text->PopupMenu.PopupMenu;
            return &text->AtkUnitBase;
        }
        var icons = (AddonSelectIconString*)Get("SelectIconString");
        if (icons != null)
        {
            entries = &icons->PopupMenu.PopupMenu;
            return &icons->AtkUnitBase;
        }
        return null;
    }
    private void Advance(Stage s, long now)
    {
        stage = s;
        started = now;
        next = now + 650;
    }
    public void Tick(World w)
    {
        if (w.Loading || w.Owner != character || w.Job != 43 || w.Zone != Exchange.Zone || w.Duty ||
            w.Dead || w.Blocked || w.Mounted || w.Combat || !w.BookReady || w.Has(beast) ||
            (w.CanTrade & beast.Bit) == 0 || Vector3.Distance(w.Position, Exchange.Position) > 4)
        {
            Error = "角色、区域或前置条件已变化，已停止兑换";
            return;
        }
        if (w.Now < next)
            return;
        if (w.Now - started > 12000)
        {
            Error = $"兑换超时 · {Status}。请核对游戏窗口和背包，未自动重试";
            return;
        }
        next = w.Now + 180;
        var inv = InventoryManager.Instance();
        if (inv == null)
            return;
        int balance = inv->GetInventoryItemCount(beast.Crystal), held = inv->GetInventoryItemCount(beast.Jar);
        if (stage is Stage.Confirm or Stage.Receipt && receipt.Received(balance, held))
        {
            Advance(Stage.Leave, w.Now);
            return;
        }
        if (stage != Stage.Leave && stage != Stage.Receipt &&
            (balance < beast.Cost || held != 0 || w.EmptySlots < 1 || (stage == Stage.Confirm && balance != receipt.Before)))
        {
            if (stage == Stage.Confirm)
            {
                Advance(Stage.Receipt, w.Now);
                return;
            }
            Error = "壶、背包或兽核晶数量已变化";
            return;
        }
        if (Get("SelectYesno") != null)
        {
            Error = "存在额外确认窗口，已停止，未代为确认";
            return;
        }
        var shop = Get("ShopExchangeItem");
        var dialog = (AddonShopExchangeItemDialog*)Get("ShopExchangeItemDialog");
        var agent = AgentShop.Instance();
        if (stage != Stage.Talk && stage != Stage.Leave && stage != Stage.Receipt &&
            (S.Targets.Target?.GameObjectId != npc || S.Targets.Target.BaseId != Exchange.Merchant))
        {
            Error = "商人目标已改变";
            return;
        }
        switch (stage)
        {
            case Stage.Talk:
                Status = "等待科纳格流派商人";
                var merchant = S.Objects.FirstOrDefault(m => m.ObjectKind == ObjectKind.EventNpc && m.BaseId == Exchange.Merchant &&
                    m.IsTargetable && m.IsValid() && m.Address != 0 && Vector3.Distance(w.Position, m.Position) < 3.6f);
                var ts = TargetSystem.Instance();
                if (merchant == null || ts == null || w.Busy || w.Casting || shop != null || dialog != null || Menu(out _) != null)
                    return;
                npc = merchant.GameObjectId;
                S.Targets.Target = merchant;
                if (S.Targets.Target?.GameObjectId != npc)
                    return;
                ts->InteractWithObject((Native*)merchant.Address, false);
                Advance(Stage.Menu, w.Now);
                break;
            case Stage.Menu:
                Status = $"等待商人菜单 · {label}";
                if (shop != null)
                {
                    Advance(Stage.Browse, w.Now);
                    return;
                }
                var box = Menu(out var popup);
                if (box == null || popup == null || popup->EntryNames == null || popup->EntryCount is < 1 or > 20)
                    return;
                int match = -1;
                for (int i = 0; i < popup->EntryCount; i++)
                {
                    var title = popup->EntryNames[i].ToString();
                    if (!title.Contains(label, StringComparison.Ordinal))
                        continue;
                    if (match != -1)
                    {
                        Error = "检测到两个相似的兑换选项，未选择";
                        return;
                    }
                    match = i;
                }
                if (match < 0)
                    return;
                box->FireCallbackInt(match);
                Advance(Stage.Browse, w.Now);
                break;
            case Stage.Browse:
                Status = "核对商品、数量和价格";
                if (dialog != null)
                {
                    Error = "兑换前已有弹窗，已停止";
                    return;
                }
                if (shop == null || agent == null || agent->AddonId != shop->Id || !agent->IsAgentActive())
                    return;
                if (agent->ShopName.ToString() != label)
                {
                    Error = "商店名称不符，未兑换";
                    return;
                }
                var offers = Read(agent);
                if (offers == null)
                    return;
                var row = Exchange.Row(beast, offers);
                if (row < 0)
                {
                    Error = "未找到唯一且符合预期价格的科纳格壶，未兑换";
                    return;
                }
                storeId = shop->Id;
                receipt = new(beast.Id, beast.Jar, beast.Crystal, beast.Cost, row, balance);
                AtkValue* args = stackalloc AtkValue[3];
                for (int i = 0; i < 3; i++)
                    args[i] = new AtkValue { Type = AtkValueType.Int, Int = i == 1 ? row : i == 2 ? 1 : 0 };
                Advance(Stage.Confirm, w.Now);
                shop->FireCallback(3, args, true);
                break;
            case Stage.Confirm:
                Status = "核对兑换确认框";
                if (dialog == null || shop == null || agent == null)
                    return;
                var rows = Read(agent);
                if (rows == null || receipt.Row >= rows.Length || shop->Id != storeId || agent->AddonId != storeId ||
                    agent->ShopName.ToString() != label || !receipt.CanConfirm(agent->SelectedItemIndex, agent->SelectedItemStackSize,
                        agent->DialogAddonId, dialog->Id, rows[receipt.Row]))
                {
                    Error = "确认框与本次兑换不符，未确认";
                    return;
                }
                var button = dialog->ExchangeButton;
                if (button == null || !button->IsEnabled || button->OwnerNode == null)
                    return;
                var e = button->OwnerNode->AtkEventManager.Event;
                for (int i = 0; i < 32 && e != null; i++, e = e->NextEvent)
                {
                    if (e->State.EventType != AtkEventType.ButtonClick || e->Listener != (AtkEventListener*)dialog)
                        continue;
                    var click = *e;
                    AtkEventData data = default;
                    Advance(Stage.Receipt, w.Now);
                    click.Listener->ReceiveEvent(AtkEventType.ButtonClick, (int)click.Param, &click, &data);
                    return;
                }
                break;
            case Stage.Receipt:
                Status = "等候背包入账和兽核晶扣除";
                break;
            case Stage.Leave:
                Status = "已确认兑换，等待离开商店";
                if (shop != null && shop->Id == storeId && agent != null && agent->AddonId == storeId && agent->ShopName.ToString() == label)
                {
                    shop->Close(true);
                    next = w.Now + 1000;
                    return;
                }
                var old = Menu(out _);
                if (old != null && S.Targets.Target?.GameObjectId == npc)
                {
                    old->Close(true);
                    next = w.Now + 900;
                    return;
                }
                if (!w.Busy && shop == null && dialog == null && (w.OwnedJars & beast.Bit) != 0)
                    Complete = true;
                break;
        }
    }
}
