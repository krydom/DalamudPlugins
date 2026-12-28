namespace AutoBeastmaster.Core;

internal sealed partial class Runner
{
    // Only an accepted recall creates a return request. Keep it across target
    // changes and additional aggro, but never across a stopped task.
    private byte returnHorn, returnPet;
    private int returnAttempts;
    private long returnSince, companionReadyAt;

    private void RememberCompanion(World w)
    {
        returnPet = w.HornPet(w.ActiveHorn);
        if (returnPet == 0)
            return;
        returnHorn = w.ActiveHorn;
        returnAttempts = 0;
        returnSince = 0;
        log($"捕获前已请求回收 {Catalog.Entry(returnPet).Name} · {Skill.HornName(Skill.HornAction(returnHorn))}");
    }

    // Called after combat and before completing the run or starting another hunt.
    private Order? RestoreCompanion(World w)
    {
        if (returnHorn == 0 || w.Combat || w.Mounted || w.Flying || w.Duty)
            return null;
        string name = Catalog.Entry(returnPet).Name;
        if (w.Pet)
        {
            if (w.HornPet(w.ActiveHorn) == returnPet)
            {
                log($"已确认 {name} 同行");
                companionReadyAt = w.Now + 1200;
            }
            else
            {
                log("已有其他同行魔兽，不替换");
                skipRecallUntil = w.Now + 20000;
            }
            returnHorn = returnPet = 0;
            return null;
        }
        if (returnSince == 0)
            returnSince = w.Now;
        int slot = w.HornPet(returnHorn) == returnPet ? returnHorn : Array.IndexOf(w.HornPets, returnPet) + 1;
        if (slot is < 1 or > 3 || returnAttempts >= 3 || w.Now - returnSince >= 10000)
        {
            if (slot == 0 && w.Now - returnSince < 1400)
                return Order.Wait($"确认 {name} 所在兽笛");
            log(slot == 0 ? $"{name} 已不在当前兽笛上，跳过召回" : $"未确认 {name} 返回，停止重试");
            hornAt = w.Now + 60000;
            returnHorn = returnPet = 0;
            return null;
        }
        uint id = Skill.HornAction(slot);
        return new(Verb.Summon, $"脱战后召回 {name} · {Skill.HornName(id)}", returnPet, id);
    }
}
