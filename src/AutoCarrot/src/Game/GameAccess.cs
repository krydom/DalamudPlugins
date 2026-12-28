using System.Numerics;
using AutoCarrot.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace AutoCarrot.Game;

internal sealed unsafe class GameAccess : IGameActions
{
    private static readonly InventoryType[] Bags = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];
    private Vector3? lastPosition;
    private long lastMoved;
    public CarrotUseFeedback LastCarrotUseFeedback { get; private set; }

    public WorldSnapshot Read(bool undergroundLease = false)
    {
        var player = Services.Objects.LocalPlayer;
        if (!Services.ClientState.IsLoggedIn || player == null)
        {
            lastPosition = null;
            // Preserve the island/character identity through a return's loading
            // screen, while keeping ordinary missing-player snapshots inactive.
            var loading = Flag(ConditionFlag.BetweenAreas) || Flag(ConditionFlag.BetweenAreas51);
            return new()
            {
                LoggedIn = Services.ClientState.IsLoggedIn && loading,
                Territory = Services.ClientState.TerritoryType,
                CharacterId = Services.PlayerState.ContentId,
                BetweenAreas = loading
            };
        }
        var position = player.Position;
        var now = Environment.TickCount64;
        if (lastPosition == null || Vector3.DistanceSquared(position, lastPosition.Value) > .0004f) lastMoved = now;
        lastPosition = position;
        var inventory = ReadInventory();
        List<WorldObject> objects = [];
        if (Services.ClientState.TerritoryType == Ids.Territory && !Flag(ConditionFlag.BetweenAreas) && !Flag(ConditionFlag.BetweenAreas51))
        {
            foreach (var obj in Services.Objects)
            {
                if (obj.ObjectKind != ObjectKind.EventObj || obj.BaseId is not (Ids.Carrot or Ids.BunnyChest) ||
                    obj.IsDead || !obj.IsValid()) continue;
                var native = (NativeObject*)obj.Address;
                if (native == null || !native->IsReadyToDraw()) continue;
                objects.Add(new(obj.GameObjectId, obj.BaseId, obj.Position, obj.IsTargetable));
            }
        }
        return new()
        {
            LoggedIn = true, Territory = Services.ClientState.TerritoryType,
            CharacterId = Services.PlayerState.ContentId, Position = position,
            Dead = player.IsDead || Flag(ConditionFlag.Unconscious),
            BetweenAreas = Flag(ConditionFlag.BetweenAreas) || Flag(ConditionFlag.BetweenAreas51),
            InCombat = Flag(ConditionFlag.InCombat),
            Casting = player.IsCasting || Flag(ConditionFlag.Casting) || Flag(ConditionFlag.Casting87),
            CastingActionId = player.IsCasting ? player.CastActionId : 0,
            Mounted = Flag(ConditionFlag.Mounted), Moving = now - lastMoved < 500,
            Busy = Flag(ConditionFlag.OccupiedInCutSceneEvent) || Flag(ConditionFlag.WatchingCutscene) ||
                   Flag(ConditionFlag.WatchingCutscene78) || Flag(ConditionFlag.OccupiedInQuestEvent) ||
                   Flag(ConditionFlag.TradeOpen) || Flag(ConditionFlag.LoggingOut) ||
                   Flag(ConditionFlag.MountOrOrnamentTransition),
            MovementRestricted = !undergroundLease &&
                   (Flag(ConditionFlag.Jumping) || Flag(ConditionFlag.Jumping61) || Flag(ConditionFlag.InFlight) || Flag(ConditionFlag.Diving)),
            InventoryReady = inventory.Ready, Carrots = inventory.Count, FreeSlots = inventory.FreeSlots,
            Objects = objects
        };
    }
    private static bool Flag(ConditionFlag flag) => Services.Condition[flag];
    private static (bool Ready, int Count, int FreeSlots) ReadInventory()
    {
        var manager = InventoryManager.Instance();
        if (manager == null) return (false, 0, 0);
        var count = 0; var free = 0;
        foreach (var bag in Bags)
        {
            var container = manager->GetInventoryContainer(bag);
            if (container == null || !container->IsLoaded) return (false, 0, 0);
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null) continue;
                if (slot->ItemId == 0) free++;
                else if (slot->GetBaseItemId() == Ids.FortuneCarrot) count += (int)slot->Quantity;
            }
        }
        return (true, count, free);
    }
    private static bool CanAct() => Services.ClientState.IsLoggedIn && Services.ClientState.TerritoryType == Ids.Territory &&
        Services.Objects.LocalPlayer is { IsDead: false, IsCasting: false } &&
        !Flag(ConditionFlag.InCombat) && !Flag(ConditionFlag.BetweenAreas) && !Flag(ConditionFlag.BetweenAreas51);

    public bool IsCarrotReady(out string reason)
    {
        reason = "角色尚未落地或不可操作";
        if (!CanAct() || Services.ClientState.TerritoryType != Ids.Territory || Flag(ConditionFlag.Mounted) ||
            Flag(ConditionFlag.Jumping) || Flag(ConditionFlag.Jumping61) || Flag(ConditionFlag.InFlight) || Flag(ConditionFlag.Diving) ||
            Flag(ConditionFlag.MountOrOrnamentTransition)) return false;
        var actions = ActionManager.Instance();
        if (actions == null) { reason = "动作管理器未就绪"; return false; }
        var state = ObserveItemAction(actions);
        if (!state.Idle) { reason = "等待动作后摇、读条或排队动作结束"; return false; }
        var status = actions->GetActionStatus(ActionType.Item, Ids.FortuneCarrot);
        if (status != 0) { reason = $"游戏状态 {status}"; return false; }
        reason = "";
        return true;
    }

    private static ItemActionObservation ObserveItemAction(ActionManager* actions) => new(
        actions->LastUsedActionSequence, actions->ActionQueued,
        actions->CastTimeTotal > actions->CastTimeElapsed || Services.Objects.LocalPlayer?.IsCasting == true ||
        Flag(ConditionFlag.Casting) || Flag(ConditionFlag.Casting87), actions->AnimationLock);

    public bool UseCarrot()
    {
        LastCarrotUseFeedback = default;
        if (!IsCarrotReady(out var reason))
        { LastCarrotUseFeedback = new(true, $"调用动作前暂不可用：{reason}"); return false; }
        var manager = InventoryManager.Instance();
        if (manager == null) return false;
        foreach (var bag in Bags)
        {
            var container = manager->GetInventoryContainer(bag);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null || slot->GetBaseItemId() != Ids.FortuneCarrot || slot->Quantity == 0) continue;
                var actions = ActionManager.Instance();
                if (actions == null) return false;
                var before = ObserveItemAction(actions);
                // Use the native item action directly, with the hotbar's
                // unspecified inventory slot. Macro mode does not queue it.
                var accepted = actions->UseAction(ActionType.Item, Ids.FortuneCarrot,
                    extraParam: 0xFFFF, mode: ActionManager.UseActionMode.Macro);
                LastCarrotUseFeedback = CarrotUseFeedback.FromAction(accepted, before, ObserveItemAction(actions));
                return accepted;
            }
        }
        return false;
    }
    public bool Interact(ulong id)
    {
        if (!CanAct() || Flag(ConditionFlag.Mounted)) return false;
        // Re-resolve the live object immediately; never retain native pointers.
        var obj = Services.Objects.FirstOrDefault(o => o.GameObjectId == id && o.ObjectKind == ObjectKind.EventObj && o.BaseId == Ids.BunnyChest);
        var player = Services.Objects.LocalPlayer;
        var target = TargetSystem.Instance();
        if (obj == null || player == null || target == null || !obj.IsValid() || !obj.IsTargetable || Vector3.Distance(player.Position, obj.Position) > 2.5f) return false;
        target->InteractWithObject((NativeObject*)obj.Address, false);
        return true;
    }
    public bool Mount(uint mountId)
    {
        if (!CanAct() || Flag(ConditionFlag.Mounted)) return false;
        var actions = ActionManager.Instance();
        if (actions == null) return false;
        return mountId == 0 ? actions->UseAction(ActionType.GeneralAction, 9) : actions->UseAction(ActionType.Mount, mountId);
    }
    public bool Dismount()
    {
        if (!CanAct() || !Flag(ConditionFlag.Mounted)) return false;
        var actions = ActionManager.Instance();
        return actions != null && actions->UseAction(ActionType.GeneralAction, 23);
    }
    public bool CanDemiReturn()
    {
        if (!CanAct() || Flag(ConditionFlag.Mounted)) return false;
        var actions = ActionManager.Instance();
        return actions != null && actions->GetActionStatus(ActionType.Action, Ids.DemiReturn) == 0;
    }
    public bool DemiReturn()
    {
        if (!CanDemiReturn()) return false;
        return ActionManager.Instance()->UseAction(ActionType.Action, Ids.DemiReturn);
    }
}
