namespace AutoBeastmaster.Core;

internal sealed partial class Runner
{
    private ulong target;
    private uint lastHp;
    private Beast? prey;
    private long lastHit, missingSince, unknownCombat;
    private int pendingMarks;
    private long lastAttackAt;
    private bool comboBeforeLowMark, defeatedEarly, markedAtOne;
    private int strikeLevel, strikeExp;
    private readonly HashSet<int> earlyMark = [];
    private double lastMarkHp;
    private bool attacked;
    private long skipRecallUntil, lostRangeAt, nextStepAt, lostEnemyAt;
    private bool closing;

    private bool Available(World w, Mob m) => m.Hp > 0 && m.MaxHp > 0 && ignored.GetValueOrDefault(m.Id) <= w.Now;
    private Beast? Species(World w, Mob m)
    {
        if (!Capturing || !w.BookReady || m.Level > w.Effective)
            return null;
        Beast? b;
        if (w.Duty)
            b = Catalog.Duty.GetValueOrDefault((w.Zone, m.NameId));
        else if (m.Fate != 0)
        {
            b = Catalog.Special.GetValueOrDefault(m.Fate);
            if (b?.Zone != w.Zone || !b.NameIds.Contains(m.NameId))
                return null;
        }
        else
            b = Catalog.Wild.GetValueOrDefault((w.Zone, m.NameId));
        if (b == null || !Need(w, b) || deferred.ContainsKey(b.Id) || (b.Hunt && !o.Hunts && !w.Duty))
            return null;
        return b;
    }
    private Mob? FindNearby(World w, Beast? match = null) => w.Enemies
        .Where(m => m.Fate == 0 && m.Free && Available(w, m) && w.Distance(m) < 92 &&
            Species(w, m) is { } b && (match == null || match == b))
        .MinBy(m => w.Distance(m));
    private void ResetTarget()
    {
        target = 0;
        prey = null;
        pendingMarks = 0;
        lastAttackAt = 0;
        comboBeforeLowMark = defeatedEarly = markedAtOne = false;
        attacked = false;
        lastMarkHp = 101;
        lastHp = 0;
        missingSince = lastHit = lostRangeAt = nextStepAt = lostEnemyAt = 0;
        closing = false;
    }

    private void ObserveDefeat(World w)
    {
        if (!comboBeforeLowMark || defeatedEarly || w.Now - lastAttackAt > 4000)
            return;
        // When a corpse despawns between frames, accept an experience gain
        // only after the target is gone and the fight has ended.
        defeatedEarly = w.DefeatedTarget == target ||
            (!w.Busy && !w.Casting && !w.Combat && (w.Level > strikeLevel || w.Exp > strikeExp) &&
             !w.Enemies.Any(m => m.Id == target && m.Hp > 0));
    }

    private Order? ContinueFight(World w)
    {
        var current = target == 0 ? null : w.Enemies.Find(m => m.Id == target && m.Hp > 0);
        if (current == null && target != 0 && attacked && w.Combat && !w.Enemies.Any(m => m.Aggro && Available(w, m)))
        {
            if (lostEnemyAt == 0)
                lostEnemyAt = w.Now;
            if (w.Now - lostEnemyAt < (comboBeforeLowMark && !defeatedEarly ? 2200 : 600))
                return Order.Wait("等待当前目标状态刷新");
        }
        else
            lostEnemyAt = 0;
        if (current != null && w.Combat && !current.Aggro && !attacked &&
            w.Enemies.Any(m => m.Aggro && Available(w, m) && (current.Free || m.Melee)))
        {
            ResetTarget();
            current = null;
        }
        if (current != null)
        {
            missingSince = 0;
            if (comboBeforeLowMark)
            {
                // A living target rules out rewards from other kills.
                defeatedEarly = false;
                strikeLevel = w.Level;
                strikeExp = w.Exp;
            }
            // On the first hit, Free can clear before the hate list or the
            // player's combat flag arrives. Keep the pet recalled in that gap.
            if (prey != null && attacked && current.Fate == 0 && !current.Aggro && !current.Free &&
                w.Now - lastAttackAt < 2200 && !w.Enemies.Any(m => m.Aggro && Available(w, m)))
                return Order.Wait($"等待接战确认 · {current.Name}");
            // Do not chase someone else's tag, an expired FATE or a mob which was
            // replaced mid-path. Retaliation only targets actual threats.
            if (current.Aggro || (current.Fate == 0 ? current.Free || (attacked && w.Combat && !current.Fighting) :
               current.Fate == w.Inside && w.Events.Any(e => e.Id == current.Fate && e.Progress < 100)))
            {
                if (prey != null && Species(w, current) != prey && !current.Aggro)
                    ResetTarget();
                else
                    return Engage(w, current, prey);
            }
            else
                ResetTarget();
        }
        if (target != 0 && current == null)
        {
            if (attacked && prey != null && !w.Has(prey))
            {
                if (missingSince == 0)
                    missingSince = w.Now;
                if (w.Now - missingSince < 2600 && !w.Combat)
                    return Order.Wait($"等待图鉴确认 · {prey.Name}");
                if (defeatedEarly && (CaptureOnly & prey.Bit) == 0)
                {
                    CaptureOnly |= prey.Bit;
                    log($"{prey.Title} 基础连击后提前倒下，后续同种只用捕获压至 1 点生命");
                }
                else if (!defeatedEarly && lastMarkHp > 100 && earlyMark.Add(prey.Id))
                    log($"{prey.Title} 未及标记就消失，本轮后续目标将提前标记");
                var n = tries[prey.Id] = tries.GetValueOrDefault(prey.Id) + 1;
                if (n >= o.CaptureAttempts)
                    Defer(prey, $"{n} 次接战后仍未确认解锁");
                else
                    log($"{prey.Title} 暂未解锁，继续寻找 ({n}/{o.CaptureAttempts})");
            }
            ResetTarget();
        }
        if (w.Combat)
        {
            var hostile = w.Enemies.Where(m => m.Aggro && Available(w, m) && w.Distance(m) < 65)
                .MinBy(m => w.Distance(m));
            if (hostile != null)
            {
                unknownCombat = 0;
                return Engage(w, hostile, Species(w, hostile));
            }
        }
        return null;
    }

    // One failed range/LoS sample is not a reason to cancel the combo. While
    // holding our position, Actions still faces the target and rechecks the
    // selected action against the live client before issuing it.
    private bool NeedsApproach(World w, Mob m, bool marking)
    {
        if (marking ? m.Reach : m.Melee)
        {
            lostRangeAt = 0;
            closing = false;
            return false;
        }
        if (closing)
            return true;
        bool nearby = w.Distance(m) - m.Radius <= (marking ? 11.5f : 4.5f);
        if (nearby && (w.Combat || attacked || m.Aggro))
        {
            if (lostRangeAt == 0)
                lostRangeAt = w.Now;
            long blocked = w.Now - lostRangeAt;
            if (blocked < 850 || w.Now < nextStepAt || (w.GcdRemaining > .35f && blocked < 2400))
                return false;
        }
        closing = true;
        nextStepAt = w.Now + 2400;
        return true;
    }

    private enum Stage { Fight, Damage, Basic, PreMark, Mark, CaptureOnly, Finish }
    private Stage CaptureStage(World w, Mob m, Beast b)
    {
        // A previous combo skipped the low-HP window. Even if our mark
        // is already visible, no lethal action until we reapply it at 1 HP.
        if ((CaptureOnly & b.Bit) != 0)
            return m.Hp == 1 && markedAtOne && m.Marked ? Stage.Finish : Stage.CaptureOnly;
        if (m.Percent <= o.CaptureHp)
            return m.Marked && lastMarkHp <= o.CaptureHp ? Stage.Finish : Stage.Mark;

        // A large level gap or other players attacking a rare FATE boss can
        // leave no low-HP window. Place one early mark, then use the combo.
        if (m.Marked)
            return Stage.Basic;
        if (w.Effective - m.Level >= 4 || m.Fate != 0 || earlyMark.Contains(b.Id) || lastMarkHp <= 100)
            return Stage.PreMark;
        return m.Percent <= Options.StopBurstHp ? Stage.Basic : Stage.Damage;
    }

    private Order Engage(World w, Mob m, Beast? b)
    {
        if (target != m.Id)
        {
            ResetTarget();
            target = m.Id;
            prey = b;
            lastHit = w.Now;
            lastHp = m.Hp;
            if (b != null)
                log($"尝试捕获 {b.Title} · {m.Name} Lv.{m.Level}");
            else if (m.Fate == 0)
                log($"{(m.Aggro ? "还击" : "野外练级")} · {m.Name} Lv.{m.Level}");
        }
        if (lastHp != m.Hp)
        {
            lastHp = m.Hp;
            lastHit = w.Now;
            badPaths = localFailures = 0;
        }
        if (w.Now - lastHit > (w.Mounted ? 42000 : 31000))
        {
            if (w.Combat && m.Aggro)
                return Order.End($"对 {m.Name} 无伤害进展，请检查技能、视线及装备");
            ignored[m.Id] = w.Now + 90000;
            ResetTarget();
            return Order.Wait($"无法接近 {m.Name}，暂时跳过");
        }
        if (b != null && !w.BookReady)
            return Order.Wait("等待图鉴恢复后继续捕获");
        var stage = b != null && Need(w, b) && m.Level <= w.Effective ? CaptureStage(w, m, b) : Stage.Fight;
        bool capture = stage != Stage.Fight;
        bool mark = stage is Stage.Mark or Stage.PreMark or Stage.CaptureOnly;
        if (m.Marked)
            pendingMarks = 0;
        else if (mark && pendingMarks > 0)
        {
            // Only a status from this character confirms a mark. Rejected or
            // delayed requests must never turn into a lethal combo.
            if (w.Now - lastAttackAt < 2200)
                return Order.Wait($"等待本人捕获标记 · {m.Name}");
            if (pendingMarks >= 3)
                return Order.End($"连续 3 次未确认本人捕获标记 · {m.Name}，已停止攻击");
        }
        string phase = stage switch
        {
            Stage.Damage => "正常压血",
            Stage.Basic => "基础连击压血",
            Stage.PreMark => "提前标记",
            Stage.Mark => "低血量捕获",
            Stage.CaptureOnly => m.Hp == 1 ? "1 点生命补标" : "连续捕获压血",
            Stage.Finish => "标记已确认 · 收尾",
            _ => "战斗"
        };
        string status = $"{phase} · {m.Name} Lv.{m.Level} · {m.Percent:F0}%";
        if (w.Mounted)
        {
            if ((w.Distance(m) <= m.Radius + 9 && (w.Flying || Math.Abs(m.Position.Y - w.Position.Y) <= 5)) ||
                (w.Flying && Site.Distance(w.Position, m.Position) < 3))
            {
                lastHit = w.Now;
                return Land(m.Position, $"m{m.Id}", targetId: m.Id);
            }
            return Go(w, m.Position, $"m{m.Id}", status, targetId: m.Id);
        }
        if (capture && o.RecallPet && w.Pet && !w.Combat && !attacked && returnHorn == 0 &&
            w.Now >= skipRecallUntil && w.HornPet(w.ActiveHorn) != 0 && (m.Reach || w.Distance(m) <= 10 + m.Radius))
        {
            if (w.Now < companionReadyAt)
                return Order.Wait("同行魔兽已返回，准备下一次捕获");
            return new(Verb.Recall, "捕获前尝试回收同行魔兽", m.Id, Skill.HornAction(w.ActiveHorn));
        }
        if (!capture && o.Horn && Training(w) && !w.Pet && returnHorn == 0 && hornAt <= w.Now && w.Distance(m) < 24 && !w.Combat)
            return new(Verb.Summon, "吹奏一号兽笛", Id: Skill.Horn);
        if (NeedsApproach(w, m, mark))
            return Go(w, m.Position, $"m{m.Id}", status, targetId: m.Id);
        uint action = mark ? Skill.Capture : Skill.Combo(w.Effective, w.Combo);
        uint[]? extras = null;
        if (stage is (Stage.Fight or Stage.Damage) && o.SmartRotation && w.Combat && m.Melee)
        {
            bool protect = Capturing && (!w.BookReady || w.Enemies.Any(other => other.Id != m.Id &&
                Site.Distance(m.Position, other.Position) < 16 + other.Radius && Species(w, other) != null));
            extras = Skill.Supplements(w, m, o.PartingBlow && o.Horn, protect).ToArray();
        }
        return new(Verb.Skill, status, m.Id, action, Extras: extras);
    }
    private void OnSkill(World w, Order a)
    {
        if (a.Target != target)
            return;
        if (!Skill.OnSelf(a.Id))
        {
            attacked = true;
            lastAttackAt = w.Now;
            comboBeforeLowMark = prey != null && !w.Duty && lastMarkHp > o.CaptureHp &&
                a.Id is (Skill.Smash or Skill.Bite or Skill.Split) &&
                w.Enemies.Any(m => m.Id == target && m.Fate == 0 && m.Percent > o.CaptureHp);
            if (comboBeforeLowMark)
            {
                strikeLevel = w.Level;
                strikeExp = w.Exp;
            }
            lostRangeAt = 0;
            closing = false;
        }
        if (a.Id == Skill.Capture)
        {
            pendingMarks++;
            var enemy = w.Enemies.Find(m => m.Id == target);
            markedAtOne = enemy?.Hp == 1;
            lastMarkHp = enemy?.Percent ?? 101;
            string hp = markedAtOne ? "1 点生命" : $"{lastMarkHp:F0}%";
            log($"已请求捕获 · {prey?.Name} · 剩余 {hp}");
        }
    }

    // No movement or opener in duties. Only an engaged encounter on the
    // exact territory/BNpcName pair may receive a mark.
    private Order Assist(World w)
    {
        if (!w.BookReady)
            return Order.Wait("等待魔兽图鉴");
        var pending = Catalog.Book.Where(b => Need(w, b) && b.Duties.Any(d => d.Zone == w.Zone)).ToList();
        if (pending.Count == 0)
            return Order.End($"当前副本没有待捕获的已知目标 · {w.Count}/50");
        var m = w.Enemies.Where(m => m.Reach && (m.Fighting || m.Aggro) && Species(w, m) != null)
            .OrderByDescending(m => m.Id == w.Selected).ThenBy(m => m.Percent).FirstOrDefault();
        if (m == null)
            return Order.Wait($"副本辅助 · 靠近已接战的 {string.Join("、", pending.Select(b => b.Name))} 至捕获距离");
        if (target != m.Id)
        {
            ResetTarget();
            target = m.Id;
            prey = Species(w, m);
        }
        if (m.Marked && !(m.Percent <= o.CaptureHp && lastMarkHp > o.CaptureHp))
            return Order.Wait($"已标记 {m.Name}，等待低血量或图鉴更新");
        return new(Verb.Skill, $"副本辅助 · 捕获 {m.Name} {m.Percent:F0}%", m.Id, Skill.Capture);
    }
}
