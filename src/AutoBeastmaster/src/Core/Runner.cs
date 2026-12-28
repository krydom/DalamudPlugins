using System.Numerics;

namespace AutoBeastmaster.Core;

// Each tick produces at most one command. Only Accepted() acknowledges a
// successful IPC / game request. Decisions contain no pointers or Dalamud types.
internal sealed partial class Runner
{
    private readonly Options o;
    private readonly ulong owner;
    private readonly ulong wanted;
    private readonly Action<string> log;
    public Mode Mode
    {
        get;
    }
    public int Transfers
    {
        get; private set;
    }
    public int InitialLevel
    {
        get;
    }
    public int InitialCount
    {
        get;
    }
    public int Added
    {
        get; private set;
    }
    public long Started
    {
        get;
    }
    public int Focus => goal?.Id ?? prey?.Id ?? 0;
    public ulong CaptureOnly { get; private set; }
    public ulong WatchedTarget => comboBeforeLowMark ? target : 0;
    public string Purpose => Mode switch { Mode.Together => "练级 + 图鉴", Mode.Level => "练级", Mode.Collect => "补图鉴", Mode.Duty => "副本辅助", Mode.Exchange => "兑换并用壶", _ => "使用科纳格壶" };
    private int limit => Mode == Mode.Together ? 50 : o.TargetLevel;
    private bool Capturing => Mode != Mode.Level;
    private bool Training(World w) => (Mode == Mode.Together || Mode == Mode.Level) && w.Level < limit;
    private bool Need(World w, Beast b) => Capturing && w.BookReady && (wanted & b.Bit) != 0 && !w.Has(b);
    private readonly Dictionary<int, string> deferred = [];
    private readonly Dictionary<int, int> tries = [];
    private readonly HashSet<uint> excluded = [];
    private readonly HashSet<int> visitedEvents = [];
    private readonly HashSet<int> attemptedJars = [];
    private readonly Dictionary<ulong, long> ignored = [];
    private readonly Dictionary<ushort, long> skippedFates = [];
    private int level, exp, badPaths, localFailures;
    private Vector3 failurePosition;
    private bool merchantBlocked;
    private uint zone, transferTo;
    private long lastProgress, busySince, arrivedAt, nextAction, teleportAt, loadAt, jarAt, bookWait, recoverySince;
    private Beast? jar;
    private ulong observed;
    private bool initialized;
    private int mountFailures;
    private long mountAt, hornAt;
    private int gearLevel;
    public Runner(Mode mode, Options settings, World w, ulong mask, Action<string> output, ulong exchangeMask = 0,
        ulong captureOnly = 0)
    {
        Mode = mode;
        o = settings;
        o.Normalize();
        owner = w.Owner;
        wanted = mask & Catalog.All;
        CaptureOnly = captureOnly & Catalog.All;
        log = output;
        budget = Exchange.Eligible(w, exchangeMask & wanted, true);
        Started = lastProgress = arrivedAt = w.Now;
        InitialLevel = level = w.Level;
        zone = w.Zone;
        exp = w.Exp;
        InitialCount = w.Count;
        initialized = w.BookReady;
        observed = w.Known;
    }

    public void Resume(long now)
    {
        lastProgress = now;
        busySince = bookWait = recoverySince = loadAt = returnSince = 0;
        ResetTarget();
        ResetPatrol();
        movingTo = mountedFor = "";
        mountFailures = localFailures = 0;
    }
    public Order Decide(World w)
    {
        var now = w.Now;
        if (w.Loading)
        {
            if (loadAt == 0)
                loadAt = now;
            return now - loadAt > 90000 ? Order.End("切图超时，已停止") : Order.Wait("切图中");
        }
        loadAt = 0;
        if (w.Owner == 0 || w.Owner != owner || w.Job != 43)
            return Order.End("已退出、切换角色或离开驯兽师");
        if (w.Dead || w.Hp <= 0)
            return Order.End("角色倒地，复活后可重新启动");
        if (w.Blocked || w.Duty != (Mode == Mode.Duty))
            return Order.End("区域或状态变化，已停止。副本内请单独启动捕获辅助");
        if (w.Level is < 1 or > 50 || w.Effective is < 1 or > 50)
            return Order.End("驯兽师等级不可用");
        if (zone != w.Zone)
        {
            if (transferTo != 0 && w.Zone != transferTo)
                return Order.End("到达了计划外区域，已停止");
            zone = w.Zone;
            arrivedAt = now;
            transferTo = 0;
            mountFailures = 0;
            movingTo = mountedFor = "";
            badPaths = localFailures = 0;
            ResetTarget();
            ResetPatrol();
            fightEvent = 0;
            log($"抵达 {Catalog.Place(zone)}");
        }
        // Save short-lived evidence before busy/action cooldowns skip this tick.
        ObserveDefeat(w);
        if (w.Combat || w.Mounted)
            returnSince = 0;
        if (w.Busy || w.Casting)
        {
            if (busySince == 0)
                busySince = now;
            return now - busySince > 90000 ? Order.End("持续处于忙碌状态") : Order.Wait("等待读条、交互或过场结束");
        }
        busySince = 0;
        if (merchantBlocked)
            return Order.End("无法到达商人，已取消本轮兑换");
        if (localFailures >= 3 && !w.Combat)
            return Order.End("附近多条路线均无法通过，请检查地形后再启动");
        if (transferTo != 0)
        {
            if (w.Combat)
                transferTo = 0;
            else if (now - teleportAt < 20000)
                return Order.Wait($"等待传送至{Catalog.Place(transferTo)}");
            else
            {
                Exclude(transferTo, "传送未到达");
                transferTo = 0;
            }
        }
        if (w.Level != level || w.Exp != exp)
        {
            lastProgress = now;
            if (w.Level != level)
            {
                log($"等级变化  {level} → {w.Level}");
                level = w.Level;
                ClearCamp();
                if (Mode == Mode.Together && level == 50)
                    log("已到 50 级，接下来补齐图鉴");
            }
            exp = w.Exp;
        }
        if (w.BookReady)
        {
            bookWait = 0;
            if (initialized && (w.Known & observed) != observed && Capturing)
                return Order.End("图鉴解锁数回退，已停止。请重新打开魔兽图鉴后重试");
            if (initialized && observed != w.Known)
                foreach (var b in Catalog.Book.Where(b => w.Has(b) && (observed & b.Bit) == 0))
                {
                    ++Added;
                    lastProgress = now;
                    deferred.Remove(b.Id);
                    log($"图鉴确认  {b.Title}  ·  {w.Count}/50");
                }
            CaptureOnly &= ~w.Known;
            observed = w.Known;
            initialized = true;
        }
        if (Capturing && !w.BookReady && !w.Combat)
        {
            if (bookWait == 0)
                bookWait = now;
            return now - bookWait >= 30000 ? Order.End("图鉴未就绪，请手动打开一次魔兽图鉴后重试") : Order.Wait("等待服务器图鉴，请打开一次魔兽图鉴");
        }
        if (now < nextAction)
            return Order.Wait(lastRequest);
        if (Mode == Mode.Duty)
            return Assist(w);
        if (Mode != Mode.Jars)
        {
            var ongoing = ContinueFight(w);
            if (ongoing.HasValue)
                return ongoing.Value;
            if (w.Combat)
            {
                if (unknownCombat == 0)
                    unknownCombat = now;
                return now - unknownCombat > 30000 ? Order.End("战斗中找不到可确认的敌人，请检查仇恨或视线") : Order.Wait("等待仇恨列表或脱战");
            }
            unknownCombat = 0;
            if (RestoreCompanion(w) is { } summon)
                return summon;
        }
        if (Mode == Mode.Level && w.Level >= limit)
            return Order.End($"已达到练级目标 Lv.{limit}");
        if (Capturing && w.BookReady && (wanted & ~w.Known) == 0 && !Training(w))
            return Order.End(w.Count == 50 ? "已集齐 50/50，图鉴确认完成" : $"已集齐所选目标，全图鉴 {w.Count}/50");
        if (now - lastProgress > 900000 && Mode != Mode.Jars)
            return Order.End("15 分钟无经验或图鉴进展，已停止，请检查装备、导航或区域");
        if (w.Hp < o.RecoveryHp)
        {
            if (recoverySince == 0)
                recoverySince = now;
            return now - recoverySince > 75000 ? Order.End("生命值恢复超时") : Order.Wait($"脱战恢复  {w.Hp}%");
        }
        recoverySince = 0;
        if (Capturing && (o.UseJars || Mode == Mode.Jars || budget != 0))
        {
            if (w.Combat)
                return Order.End("战斗中无法使用科纳格壶");
            if (jar != null)
            {
                if (!w.Has(jar) && now - jarAt < 8500)
                    return Order.Wait($"等待 {jar.Title} 的图鉴确认");
                if (!w.Has(jar))
                    log($"未确认 {jar.Title}，本轮不再消耗该壶");
                jar = null;
            }
            var b = Catalog.Book.FirstOrDefault(b => Need(w, b) && (o.UseJars || Mode == Mode.Jars || (submitted & b.Bit) != 0) && b.Jar > 0 && (w.OwnedJars & b.Bit) != 0 && !attemptedJars.Contains(b.Id));
            if (b != null)
                return w.Mounted ? Land(w.Position, "", true) : new(Verb.Item, $"使用科纳格壶 · {b.Name}", (ulong)b.Id, b.Jar);
            if (Mode == Mode.Jars)
                return Order.End($"没有更多可用的已持有科纳格壶，图鉴 {w.Count}/50");
        }
        if (Mode == Mode.Exchange)
            return Merchant(w) ?? Order.End($"兑换结束，图鉴 {w.Count}/50，未确认的请查看记录");
        if (w.EmptySlots == 0)
            return Order.End("背包已满，请清理后再启动");
        if (Training(w) && o.Gear && gearLevel != w.Level && !w.Mounted && !w.Flying && !w.Combat && !w.Duty && w.Effective == w.Level)
            return new(Verb.Gear, "检查当前职业推荐装备");
        if (goal != null && (!Need(w, goal) || deferred.ContainsKey(goal.Id) || excluded.Contains(goal.Zone)))
            ClearGoal();
        if (Capturing && o.SpecialFates && ChooseSpecial(w) is { } special)
            return DoEvent(w, special);
        if (Training(w))
        {
            if (o.Fates && ChooseEvent(w) is { } active)
                return DoEvent(w, active);
            if (fightEvent != 0)
                FinishEvent();
            if (Mode == Mode.Together)
            {
                var near = FindNearby(w);
                if (near != null)
                    return Engage(w, near, Species(w, near));
                // Collect local entries while leveling. Early first catches pay for the detour.
                goal ??= SelectGoal(w, true);
                if (goal != null)
                    return Pursue(w, goal);
            }
            return Grind(w);
        }
        if (fightEvent != 0)
            FinishEvent();
        goal ??= SelectGoal(w, false);
        if (goal != null)
            return Pursue(w, goal);
        return Merchant(w) ?? Pending(w);
    }
    private Order Pending(World w)
    {
        var missing = Catalog.Book.Where(b => Need(w, b)).ToList();
        foreach (var b in missing)
        {
            var why = deferred.GetValueOrDefault(b.Id) ?? (b.Level > w.Level ? $"需要 Lv.{b.Level}" :
                b.Sites.Length == 0 ? b.Source : b.Hunt && !o.Hunts ? "未启用 B 级狩猎" : "暂无可达传送点或已到传送上限");
            log($"{b.Title} 待补 · {why}" + (b.Cost == 0 ? "" : $" · 可兑换 {b.Price}"));
        }
        return Order.End($"图鉴 {w.Count}/50，仍缺所选 {missing.Count} 种。请查看「图鉴」和「记录」");
    }
    private readonly HashSet<uint> seenSkills = [];
    private string lastRequest = "";
    public void Accepted(World w, Order a)
    {
        movingTo = mountedFor = "";
        lastRequest = a.Status;
        nextAction = w.Now + (a.Verb switch
        {
            Verb.Mount => 2200,
            Verb.Item => 1500,
            Verb.Sync => 1000,
            _ => 360
        });
        switch (a.Verb)
        {
            case Verb.Teleport:
                transferTo = (uint)a.Target;
                teleportAt = w.Now;
                ++Transfers;
                log(a.Status);
                break;
            case Verb.Skill:
                OnSkill(w, a);
                if (seenSkills.Add(a.Id) && Skill.Book.TryGetValue(a.Id, out var skill))
                    log($"本轮首次发出 {skill.Name} · Lv.{w.Effective} · 技力 {w.Gauge.TP} / 魔兽 {w.Gauge.PetTP}");
                break;
            case Verb.Exchange:
                submitted |= 1UL << (int)a.Target;
                lastProgress = w.Now;
                log(a.Status + " · 已核对入包和扣除数量");
                break;
            case Verb.Item:
                jar = Catalog.Entry((int)a.Target);
                attemptedJars.Add(jar.Id);
                jarAt = w.Now;
                log(a.Status);
                break;
            case Verb.Gear:
                gearLevel = w.Level;
                nextAction = w.Now + 1600;
                log("已请求穿戴推荐装备");
                break;
            case Verb.Recall:
                RememberCompanion(w);
                nextAction = w.Now + 1100;
                break;
            case Verb.Summon:
                if (a.Target != 0)
                {
                    ++returnAttempts;
                    log($"已请求召回 {Catalog.Entry((int)a.Target).Name} · {Skill.HornName(a.Id)}");
                }
                hornAt = w.Now + 15000;
                nextAction = w.Now + 1700;
                break;
            case Verb.Mount:
                mountedFor = a.Key;
                mountAt = w.Now;
                ++mountFailures;
                break;
            case Verb.Sync:
                log(a.Status);
                break;
        }
    }
    public void Failed(World w, Order a, string reason)
    {
        log($"{a.Status} · {reason}");
        switch (a.Verb)
        {
            case Verb.Teleport:
                Exclude((uint)a.Target, reason);
                break;
            case Verb.Item:
                attemptedJars.Add((int)a.Target);
                break;
            case Verb.Gear:
                gearLevel = w.Level;
                break;
            case Verb.Recall:
                skipRecallUntil = w.Now + 60000;
                break;
            case Verb.Summon:
                if (a.Target != 0)
                {
                    ++returnAttempts;
                    nextAction = w.Now + 800;
                    lastRequest = "等待兽笛就绪";
                }
                hornAt = w.Now + 60000;
                break;
            case Verb.Mount:
                mountFailures = 2;
                break;
            case Verb.Move:
                movingTo = mountedFor = "";
                if (localFailures == 0 || Site.Distance(failurePosition, w.Position) > 12)
                {
                    localFailures = 0;
                    failurePosition = w.Position;
                }
                ++localFailures;
                if (a.Target != 0)
                {
                    ignored[a.Target] = w.Now + 25000;
                    ResetTarget();
                }
                else if (a.Key == "merchant")
                    merchantBlocked = true;
                else if (fightEvent != 0)
                    SkipEvent(w);
                else if (goal != null)
                    AdvanceSite();
                else
                    NextCamp(w);
                ++badPaths;
                break;
        }
    }
    private void Exclude(uint z, string why)
    {
        excluded.Add(z);
        log($"{Catalog.Place(z)} 本轮跳过 · {why}");
        ClearCamp();
        ClearGoal();
    }
    private void Defer(Beast b, string why)
    {
        deferred[b.Id] = why;
        log($"{b.Title} · {why}");
        if (goal == b)
            ClearGoal();
    }
    private static Order Land(Vector3 point, string key, bool map = false, ulong targetId = 0)
        => new(Verb.Land, "降落并下坐骑", targetId, Point: point, Key: key, Project: map);
}
