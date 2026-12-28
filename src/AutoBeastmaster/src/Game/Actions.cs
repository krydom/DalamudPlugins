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
    public string LastReason { get; private set; } = "";
    public void Reset()
    {
        operation = default;
        next = began = 0;
        LastReason = "";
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
        bool sent = Send(w, a, out var reason);
        if (sent)
        {
            run.Accepted(w, a);
            Reset();
            return true;
        }
        LastReason = reason;
        if (w.Now - began < (a.Verb switch
        {
            Verb.Summon or Verb.Recall => 1800,
            Verb.Skill => 12500,
            Verb.Land => 8000,
            _ => 5500
        }))
            return false;
        if (a.Verb is Verb.Land or Verb.Skill or Verb.Sync)
            halt = $"{a.Status} 超时 · {reason}";
        else
            run.Failed(w, a, reason);
        Reset();
        return false;
    }

    private static bool Send(World w, Order a, out string reason)
    {
        reason = "等待客户端就绪";
        var pc = S.Objects.LocalPlayer;
        var am = ActionManager.Instance();
        if (pc == null || am == null || am->ActionQueued || am->AnimationLock > 0 || pc.IsDead)
            return false;
        if (w.Combat && a.Verb is not (Verb.Skill or Verb.Sync or Verb.Land))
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
            case Verb.Land:
                uint general = a.Verb == Verb.Mount ? 9u : 23u;
                if ((a.Verb == Verb.Land) != w.Mounted)
                    return false;
                reason = general == 9 ? "不能骑乘，改用步行" : "无法降落，请移动到可落地区域";
                return am->GetActionStatus(ActionType.GeneralAction, general) == 0 && am->UseAction(ActionType.GeneralAction, general);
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
                return !w.Mounted && w.Pet && am->GetActionStatus(ActionType.PetAction, 1) == 0 &&
                    am->UseAction(ActionType.PetAction, 1);
            case Verb.Summon:
                reason = "一号兽笛未设置或暂不可用";
                return !w.Mounted && !w.Pet && am->GetActionStatus(ActionType.Action, 44881) == 0 &&
                    am->UseAction(ActionType.Action, 44881);
            case Verb.Skill:
                if (w.Mounted || S.Objects.SearchById(a.Target) is not IBattleNpc m || m.IsDead || !m.IsTargetable ||
                    m.Address == 0 || m.GameObjectId != a.Target || m.CurrentHp == 0)
                    return false;
                if (a.Id == Skill.Capture && (m.Level > w.Effective || !w.BookReady))
                    return false;
                if (a.Id is not (Skill.Capture or Skill.Smash or Skill.Bite or Skill.Split))
                    return false;
                var id = a.Id;
                if (id is Skill.Bite or Skill.Split && !S.Unlocks.IsActionUnlocked(S.Data.GetExcelSheet<JobAction>().GetRow(id)))
                    id = Skill.Smash;
                if (!ActionManager.CanUseActionOnTarget(id, (Native*)m.Address) ||
                    ActionManager.GetActionInRangeOrLoS(id, (Native*)pc.Address, (Native*)m.Address) != 0)
                    return false;
                if (!w.Duty && S.Targets.Target?.GameObjectId != m.GameObjectId)
                    S.Targets.Target = m;
                if (am->IsRecastTimerActive(ActionType.Action, id))
                {
                    reason = "技能冷却中";
                    return false;
                }
                var pos = m.Position;
                am->AutoFaceTargetPosition(&pos, a.Target);
                var code = am->GetActionStatus(ActionType.Action, id, a.Target);
                reason = code != 0 ? $"技能 {id} 暂不可用 ({code})" : "等待发出技能";
                return code == 0 && am->UseAction(ActionType.Action, id, a.Target);
            default:
                return false;
        }
    }
}
