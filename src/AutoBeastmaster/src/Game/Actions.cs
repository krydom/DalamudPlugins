using AutoBeastmaster.Core;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Native = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using JobAction = Lumina.Excel.Sheets.Action;

namespace AutoBeastmaster.Game;

internal sealed unsafe class Actions
{
    private long next, began;
    private (Verb, ulong, uint) operation;
    public string LastSkill { get; private set; } = "";
    public void ClearSkill() => LastSkill = "";
    public string LastReason { get; private set; } = "";
    public void Reset()
    {
        operation = default;
        next = began = 0;
        LastReason = "";
    }

    public static bool TryJump(World w) => MovementAction(w, 2);
    public static bool TryMount(World w) => !w.Mounted && MovementAction(w, 9);

    private static bool MovementAction(World w, uint id)
    {
        var am = ActionManager.Instance();
        if (am == null || w.Combat || w.Flying || w.Busy || w.Casting || w.Blocked || w.Loading || Client.Loading ||
            w.Duty || w.Dead || S.Player.ContentId != w.Owner || S.Client.TerritoryType != w.Zone ||
            S.Player.ClassJob.RowId != 43 || am->ActionQueued)
            return false;
        // The second jump for manual takeoff has to be sent during the first jump.
        if (id == 2 && w.Mounted)
            return am->UseAction(ActionType.GeneralAction, id);
        return am->AnimationLock <= 0 && am->GetActionStatus(ActionType.GeneralAction, id) == 0 &&
            am->UseAction(ActionType.GeneralAction, id);
    }

    // Landing owns retries. A successful UseAction only acknowledges the request.
    public static bool TryDismount(World w)
    {
        var am = ActionManager.Instance();
        if (am == null || !w.Mounted || (w.Flying && w.AirGround == null) ||
            w.Busy || w.Casting || w.Blocked || w.Loading || w.Duty || w.Dead || Client.Loading ||
            S.Player.ContentId != w.Owner || S.Client.TerritoryType != w.Zone || S.Player.ClassJob.RowId != 43 ||
            am->ActionQueued || am->AnimationLock > 0)
            return false;
        return am->GetActionStatus(ActionType.GeneralAction, 23) == 0 && am->UseAction(ActionType.GeneralAction, 23);
    }

    public bool Poll(World w, Order a, Runner run, out string? halt)
    {
        halt = null;
        if (operation != (a.Verb, a.Target, a.Id))
        {
            Reset();
            operation = (a.Verb, a.Target, a.Id);
            began = w.Now;
        }
        if (w.Now < next)
            return false;
        next = w.Now + 220;
        if (S.Player.ContentId != w.Owner || S.Player.ClassJob.RowId != 43 || S.Client.TerritoryType != w.Zone ||
            Client.Loading || w.Dead || w.Casting || w.Blocked || w.Busy)
        {
            halt = "角色状态改变，已终止操作";
            return false;
        }
        bool sent = Send(w, a, out var reason, out uint used);
        if (sent)
        {
            if (a.Verb == Verb.Skill)
            {
                LastSkill = Skill.Book[used].Name;
                a = a with { Id = used, Status = $"{a.Status} · {LastSkill}" };
            }
            run.Accepted(w, a);
            Reset();
            return true;
        }
        LastReason = reason;
        if (w.Now - began < (a.Verb switch
        {
            Verb.Summon or Verb.Recall => 1800,
            Verb.Skill => 12500,
            _ => 5500
        }))
            return false;
        if (a.Verb is Verb.Skill or Verb.Sync)
            halt = $"{a.Status} 超时 · {reason}";
        else
            run.Failed(w, a, reason);
        Reset();
        return false;
    }

    private static bool Send(World w, Order a, out string reason, out uint used)
    {
        used = 0;
        reason = "等待客户端就绪";
        var pc = S.Objects.LocalPlayer;
        var am = ActionManager.Instance();
        if (pc == null || am == null || am->ActionQueued || am->AnimationLock > 0 || pc.IsDead)
            return false;
        if (w.Combat && a.Verb is not (Verb.Skill or Verb.Sync))
            return false;
        if (w.Duty && (a.Verb != Verb.Skill || a.Id != Skill.Capture))
            return false;
        switch (a.Verb)
        {
            case Verb.Gear:
                var gear = RecommendEquipModule.Instance();
                if (gear == null || gear->IsUpdating || w.Effective != w.Level || w.Mounted ||
                    !gear->SetupForClassJob(43) || gear->IsSetupForDifferentClassJob || gear->ClassJob != 43)
                    return false;
                gear->EquipRecommendedGear();
                return true;
            case Verb.Teleport:
                var tp = Telepo.Instance();
                if (tp == null || !S.Aetherytes.Any(c => c.AetheryteId == a.Id && c.TerritoryId == a.Target &&
                    c.SubIndex == 0 && c.GilCost <= w.Gil && c.GilCost == w.Crystals.FirstOrDefault(q => q.Id == c.AetheryteId).Cost))
                    return false;
                reason = "传送不可用";
                return tp->Teleport(a.Id, 0);
            case Verb.Mount:
                reason = "不能骑乘，改用步行";
                return TryMount(w);
            case Verb.Sync:
                var fm = FateManager.Instance();
                if (fm == null || fm->CurrentFate == null || fm->CurrentFate->FateId != a.Id || fm->SyncedFateId == a.Id ||
                    w.Level <= fm->CurrentFate->MaxLevel)
                    return false;
                fm->LevelSync();
                return true;
            case Verb.Item:
                var b = Catalog.Entry((int)a.Target);
                var inv = InventoryManager.Instance();
                var book = XBMManager.Instance();
                if (w.Mounted || !w.BookReady || book == null || book->State != XBMManager.DataState.Received ||
                    book->IsPetUnlocked((uint)b.Id) || b.Jar != a.Id || b.Jar == 0 || inv == null ||
                    inv->GetInventoryItemCount(a.Id) < 1)
                    return false;
                reason = "持有的壶暂不可使用";
                return am->GetActionStatus(ActionType.Item, a.Id, pc.GameObjectId) == 0 &&
                    am->UseAction(ActionType.Item, a.Id, pc.GameObjectId, 0xFFFF, ActionManager.UseActionMode.Macro);
            case Verb.Recall:
                reason = "回收指令不可用，继续捕获";
                return !w.Mounted && !w.Flying && w.Pet && w.HornPet(w.ActiveHorn) != 0 &&
                    Skill.HornAction(w.ActiveHorn) == a.Id && am->BeastmasterPets[w.ActiveHorn - 1] == w.HornPet(w.ActiveHorn) &&
                    am->GetActionStatus(ActionType.PetAction, 1) == 0 && am->UseAction(ActionType.PetAction, 1);
            case Verb.Summon:
                int slot = Skill.HornSlot(a.Id);
                reason = $"{Skill.HornName(a.Id)}未设置或暂不可用";
                if (w.Mounted || w.Flying || w.Pet || slot == 0 || (slot == 2 && w.Effective < 10) ||
                    (slot == 3 && w.Effective < 20) || (a.Target != 0 && am->BeastmasterPets[slot - 1] != a.Target))
                    return false;
                return am->GetActionStatus(ActionType.Action, a.Id) == 0 && am->UseAction(ActionType.Action, a.Id);
            case Verb.Skill:
                if (w.Mounted || S.Objects.SearchById(a.Target) is not IBattleNpc m || m.IsDead || !m.IsTargetable ||
                    m.Address == 0 || m.GameObjectId != a.Target || m.CurrentHp == 0)
                    return false;
                if (a.Id == Skill.Capture && (m.Level > w.Effective || !w.BookReady))
                    return false;
                if (a.Id is not (Skill.Capture or Skill.Smash or Skill.Bite or Skill.Split))
                    return false;
                if (!w.Duty && S.Targets.Target?.GameObjectId != m.GameObjectId)
                    S.Targets.Target = m;
                bool cooling = am->IsRecastTimerActive(ActionType.Action, Skill.Smash);
                float remaining = cooling ? am->GetRecastTime(ActionType.Action, Skill.Smash)
                    - am->GetRecastTimeElapsed(ActionType.Action, Skill.Smash) : 0;
                // Some checks require that the player already faces the target.
                if (!cooling || (remaining >= .72f && a.Extras is { Length: > 0 }) ||
                    (w.Combat && remaining <= .45f))
                {
                    var pos = m.Position;
                    am->AutoFaceTargetPosition(&pos, a.Target);
                }
                uint blocked = 0;
                bool Ready(uint id)
                {
                    if (!Skill.Book.TryGetValue(id, out var entry) || entry.Level > w.Effective)
                        return false;
                    uint baseId = Skill.Button(id);
                    // Check the resolved skill again immediately before use. A 250 TP
                    // axe must not silently become a dash or an unsafe area attack.
                    if (am->GetAdjustedActionId(baseId) != id ||
                        !S.Data.GetExcelSheet<JobAction>().TryGetRow(id, out var row) || row.IsPvP ||
                        row.ClassJobLevel > w.Effective ||
                        (row.UnlockLink.RowId != 0 && !S.Unlocks.IsActionUnlocked(row)))
                        return false;
                    bool self = Skill.OnSelf(id);
                    if (!self && (!ActionManager.CanUseActionOnTarget(id, (Native*)m.Address) ||
                        ActionManager.GetActionInRangeOrLoS(id, (Native*)pc.Address, (Native*)m.Address) != 0))
                        return false;
                    uint code = am->GetActionStatus(ActionType.Action, id, self ? pc.GameObjectId : m.GameObjectId);
                    if (id == a.Id)
                        blocked = code;
                    return code == 0;
                }
                used = Skill.Select(a, cooling, remaining, Ready);
                if (used == 0)
                {
                    reason = cooling ? $"连击冷却 · {remaining:F1} 秒" :
                        blocked != 0 ? $"{Skill.Book[a.Id].Name} 暂不可用 ({blocked})" : "等待距离、视线或技能就绪";
                    return false;
                }
                bool onSelf = Skill.OnSelf(used);
                reason = $"等待发出 {Skill.Book[used].Name}";
                return am->UseAction(ActionType.Action, used, onSelf ? pc.GameObjectId : m.GameObjectId);
            default:
                return false;
        }
    }
}
