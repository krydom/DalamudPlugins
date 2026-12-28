using System.Numerics;

namespace AutoCarrot.Core;

// All decisions run on Dalamud's framework thread. The clock and game ports
// are injected so delayed inventory/object updates can be regression tested.
internal sealed partial class HuntEngine(IGameActions game, INavigation patrolNavigation, INavigation groundNavigation,
    ISouthConduitActions conduits, Func<long> clock, Action<string> log)
{
    public bool OnGroundDetour { get; private set; }
    // The patrol still owns movement during the in-place return. Only the
    // confirmed arrival at camp hands control to ground navigation.
    public bool UsingGroundNavigation => OnGroundDetour && Phase != HuntPhase.ReturningForCarrot;
    private INavigation Navigation => UsingGroundNavigation ? groundNavigation : patrolNavigation;
    private bool HoldingForReturn => Phase == HuntPhase.ReturningForCarrot && patrolNavigation.UsesUnderground && patrolNavigation.IsBusy;
    private bool IsReturning => Phase is HuntPhase.Returning or HuntPhase.ReturningForCarrot;
    private bool ReturnRequested => IsReturning && (OnGroundDetour ? returnIssued : returnAttempts > 0);
    private HuntOptions options = new();
    private IReadOnlyList<Waypoint> route = [];
    private readonly Dictionary<ulong, long> ignored = [];
    private readonly Stack<WorldObject> interruptedCarrots = [];
    private bool returningToRememberedCarrot;
    private ulong character;
    private long wallTime, now, phaseSince, nextAction, progressAt, nextPath, absentSince = -1;
    private Vector3 progressPosition, targetPosition;
    private ulong carrotId, chestId;
    private int countAtUse, useAttempts, interactAttempts, pathFailures, reachedThisRound, mountAttempts;
    private bool useCounted, mountFinished, remountAfterChest, interactionIssued, autoPaused;
    private long mountWaitUntil;
    private long lastRoundLog;
    private string? travelFailure;
    private Vector3 returnOrigin;
    private int returnAttempts;
    private bool returnCastSeen, returnLoadingSeen, returnIssued;
    private long landingWaitSince = -1, nextLandingRecovery;
    private int landingAttempts;
    private Vector3? interactionDestination;
    private long groundedSince = -1;
    private Vector3 groundedPosition;
    private long nextDismount;
    private int itemConfirmationWait = 10000;
    private string? itemReadyReason;

    public HuntPhase Phase { get; private set; }
    public bool Running { get; private set; }
    public bool Paused { get; private set; }
    public string Status { get; private set; } = "未开始";
    public int RouteIndex { get; private set; }
    public int RouteCount => route.Count;
    public IReadOnlyList<Waypoint> PatrolRoute => route;
    public double RouteLength { get; private set; }
    public int Rounds { get; private set; }
    public int Used { get; private set; }
    public int Opened { get; private set; }
    public int Skipped { get; private set; }
    public Waypoint? CurrentPoint => RouteIndex < route.Count ? route[RouteIndex] : null;
    public bool HasPendingChest => Phase is HuntPhase.ConfirmingItem or HuntPhase.WaitingChest or HuntPhase.ApproachingChest or HuntPhase.OpeningChest ||
        useAttempts > 0 && !useCounted && Phase is (HuntPhase.PreparingItem or HuntPhase.ApproachingCarrot);

    public bool Start(WorldSnapshot s, IReadOnlyList<Waypoint> points, HuntOptions settings)
    {
        if (Running) return false;
        if (!s.LoggedIn || s.Territory != Ids.Territory || s.BetweenAreas) return Reject("请先进入蜃景幻界新月岛：南征之章");
        if (s.Dead || s.InCombat || s.Busy || s.MovementRestricted || s.Casting) return Reject("请在脱战、存活且可操作时开始");
        if (!s.InventoryReady) return Reject("背包尚未加载");
        if (!Navigation.IsReady) return Reject("移动接口未就绪；地面模式需要 vnavmesh 网格加载完成");
        if (!Navigation.IsAvailable) return Reject("移动控制正被其他任务使用，或移动已禁用");
        var recover = FindChest(s, s.Position, 12);
        if (s.Carrots == 0 && recover == null) return Reject("背包里的好运胡萝卜为 0");
        if (points.Count == 0) return Reject("请至少启用一个路线点位");
        if (s.FreeSlots == 0) return Reject("背包已满，请先腾出空间");
        options = settings;
        options.Normalize();
        route = RouteCatalog.CreateRoute(points, s.Position, Navigation.UsesUnderground);
        RouteLength = RouteCatalog.CycleLength(route);
        character = s.CharacterId;
        wallTime = clock(); now = 0;
        phaseSince = nextAction = progressAt = nextPath = mountWaitUntil = 0;
        nextDismount = 0; itemReadyReason = null; itemConfirmationWait = 10000;
        lastRoundLog = -5000;
        absentSince = -1;
        RouteIndex = Rounds = Used = Opened = Skipped = reachedThisRound = 0;
        ignored.Clear();
        interruptedCarrots.Clear(); returningToRememberedCarrot = false;
        Running = true; Paused = autoPaused = false;
        carrotId = chestId = 0;
        useCounted = false;
        remountAfterChest = false;
        ResetLandingRecovery();
        log($"开始巡查：{route.Count} 个点位，好运胡萝卜 {s.Carrots} 根");
        log($"闭合巡查路线（水平约 {RouteLength:F2} 米）：{string.Join(" → ", route.Select(p => p.Id).Append(route[0].Id))}");
        if (recover != null) BindChest(recover, s);
        else BeginPoint(s);
        return true;
    }

    private bool Reject(string reason) { Status = reason; log(reason); return false; }

    public void Stop(string reason = "已停止")
    {
        groundedSince = -1;
        Navigation.EndSession();
        OnGroundDetour = false;
        interruptedCarrots.Clear(); returningToRememberedCarrot = false;
        Running = Paused = autoPaused = false;
        Phase = HuntPhase.Idle; Status = reason;
        log(reason);
    }

    public void SetPaused(bool value)
    {
        if (!Running || Paused == value) return;
        Paused = value;
        groundedSince = -1;
        ResetLandingRecovery();
        Navigation.EndSession();
        wallTime = clock();
        if (!value) { nextPath = now; progressAt = now; }
        Status = value ? "已暂停；保留当前寻宝进度" : "继续当前寻宝进度";
        log(Status);
    }

    public void Tick(WorldSnapshot s)
    {
        if (!Running) return;
        var wall = clock();
        var elapsed = Math.Max(0, wall - wallTime); wallTime = wall;
        // A later observed cast overrides an earlier local-rejection hint,
        // including casts seen while the occupied-state clock is paused.
        if (HasPendingChest && s.Casting) itemConfirmationWait = 10000;
        if (Phase != HuntPhase.PreparingItem || Paused || s.InCombat || s.Busy || !s.InventoryReady ||
            s.Mounted || s.Moving || s.MovementRestricted || s.Casting || Navigation.IsRecoveringLanding)
            groundedSince = -1;
        var expectsTransfer = ReturnRequested || Phase == HuntPhase.AwaitingConduit;
        var loadingDetour = OnGroundDetour && s.BetweenAreas && expectsTransfer;
        if (!s.LoggedIn || (s.CharacterId != character && !(loadingDetour && s.CharacterId == 0)))
        { Stop("角色已离线或切换，已停止"); return; }
        if ((s.Territory != Ids.Territory && !(loadingDetour && s.Territory == 0)) || (s.BetweenAreas && !expectsTransfer))
        { Stop("区域已改变，已停止"); return; }
        if (s.Dead) { Stop("角色已倒地，已停止"); return; }
        if (ReturnRequested)
        {
            returnCastSeen |= s.Casting && s.CastingActionId == Ids.DemiReturn;
            returnLoadingSeen |= s.BetweenAreas;
        }
        if (Paused) return;
        if (Phase == HuntPhase.AwaitingConduit)
        { now += elapsed; AwaitConduit(s); return; }
        if (IsReturning && s.BetweenAreas)
        { now += elapsed; ReturnToCamp(s); return; }
        var pauseReason = s.InCombat ? "战斗中，暂停；脱战后继续" :
            !s.InventoryReady && !IsReturning && Phase != HuntPhase.SelectingConduit ? "等待背包加载" :
            s.Busy && Phase != HuntPhase.SelectingConduit && !HoldingForReturn ? "等待角色恢复可操作状态" :
            (s.MovementRestricted || Navigation.IsRecoveringLanding) && !CanDismountAtInteraction(s) &&
                Phase != HuntPhase.ReturningForCarrot && !(IsReturning && s.Mounted && !s.Casting)
                ? "等待跳跃或飞行状态结束" : null;
        if (pauseReason != null)
        {
            if (!autoPaused) { Navigation.EndSession(); log(pauseReason); }
            autoPaused = true; Status = pauseReason;
            if (!s.InCombat && s.InventoryReady && !s.Busy && !s.Casting && (s.MovementRestricted || Navigation.IsRecoveringLanding) &&
                (CanRetryCarrotByMount || (!s.Mounted && Navigation.UsesUnderground &&
                    Phase is (HuntPhase.ApproachingCarrot or HuntPhase.PreparingItem or HuntPhase.ApproachingChest or HuntPhase.OpeningChest))))
                RecoverLanding(s, wall);
            else ResetLandingRecovery();
            return;
        }
        if (landingAttempts > 0) log($"游戏已确认落地，继续原目标；位置 {s.Position}，恢复尝试 {landingAttempts} 次");
        ResetLandingRecovery();
        if (autoPaused)
        {
            autoPaused = false; elapsed = 0;
            progressAt = now; progressPosition = s.Position; nextPath = now;
            Status = "继续当前寻宝进度";
        }
        now += elapsed;
        if (IsReturning) { ReturnToCamp(s); return; }
        if (Phase == HuntPhase.SelectingConduit) { SelectCampDestination(s); return; }
        // The final carrot must still produce and finish its chest first.
        if (!HasPendingChest && s.Carrots == 0) { BeginReturn(s); return; }
        if (!Navigation.IsReady)
        {
            if (OnGroundDetour) WaitForGroundMesh();
            else Fail("移动接口已不可用，已停止");
            return;
        }
        if (meshWaitSince >= 0) { meshWaitSince = -1; progressAt = now; nextPath = now; }
        // Check for a newly visible carrot before taking another patrol step.
        // The ground ride likewise checks its mount before starting a path.
        if (Phase is not (HuntPhase.Traveling or HuntPhase.WaitingRespawn or HuntPhase.ApproachingCarrot or HuntPhase.RidingToCarrot)
            && !UpdateNavigation()) return;
        // A delayed debit/chest may arrive during the new stable-ground wait
        // before a retry. Keep that transaction pending, including its last item.
        if (useAttempts > 0 && !useCounted && Phase is (HuntPhase.PreparingItem or HuntPhase.ApproachingCarrot) &&
            (s.Carrots < countAtUse || FindChest(s, targetPosition, 12) != null))
        { ConfirmItem(s); return; }
        foreach (var entry in ignored.Where(x => x.Value <= now).ToArray()) ignored.Remove(entry.Key);

        if (!HasPendingChest && s.FreeSlots == 0) { Fail("背包已满，停止使用道具"); return; }
        switch (Phase)
        {
            case HuntPhase.ApproachingCampConduit:
                ApproachCampConduit(s);
                break;
            case HuntPhase.RidingToCarrot:
                RideToCarrot(s);
                break;
            case HuntPhase.Traveling:
                TravelRoute(s);
                break;
            case HuntPhase.ApproachingCarrot:
                ApproachCarrot(s);
                break;
            case HuntPhase.PreparingItem:
                PrepareItem(s);
                break;
            case HuntPhase.ConfirmingItem:
                ConfirmItem(s);
                break;
            case HuntPhase.WaitingChest:
                var spawned = FindChest(s, targetPosition, 12);
                if (spawned != null) { BindChest(spawned, s); return; }
                if (now - phaseSince > 25000 && !s.Casting)
                    Fail("道具已扣除，但 25 秒内未找到兔子宝箱；已停在原地，请检查");
                break;
            case HuntPhase.ApproachingChest:
                var chest = CurrentChest(s);
                if (chest == null)
                {
                    if (now - phaseSince > 10000) Fail("宝箱在交互前消失，已停在原地");
                    return;
                }
                var chestMove = ApproachInteraction(s, chest.Position);
                if (chestMove == MoveResult.Arrived)
                {
                    SetPhase(HuntPhase.OpeningChest, "正在打开兔子宝箱");
                    interactionIssued = false; interactAttempts = 0; absentSince = -1;
                }
                else if (chestMove == MoveResult.Failed)
                    Fail(Navigation.UsesUnderground ? $"遁地接近宝箱未完成：{travelFailure}" : "无法到达已生成的宝箱，已停在原地");
                break;
            case HuntPhase.OpeningChest:
                OpenChest(s);
                break;
            case HuntPhase.WaitingRespawn:
                var near = FindCarrot(s);
                if (near != null) { BindCarrot(near, s); return; }
                if (now - phaseSince >= options.RespawnWaitSeconds * 1000L)
                {
                    RouteIndex = 0; reachedThisRound = 0; BeginPoint(s); TravelRoute(s);
                }
                break;
        }
    }

    private bool UpdateNavigation()
    {
        Navigation.Update();
        if (!Navigation.UsesUnderground || Navigation.Error is not { } error) return true;
        Fail($"遁地移动失败：{error}");
        return false;
    }

    private void TravelRoute(WorldSnapshot s)
    {
        var live = FindCarrot(s);
        if (live != null) { BindCarrot(live, s); return; }
        if (!UpdateNavigation()) return;
        // The current point can share the chest's X/Z and be less than 35m
        // from the tunnel. Remount on the surface before that short return leg.
        if (remountAfterChest)
        {
            if (options.AutoMount && WaitForMount(s)) return;
            remountAfterChest = false;
        }
        // Inspect an empty point and queue the next segment in this same tick.
        // Never update navigation a second time: the movement budget is still
        // one game frame. Bound coincident / single-point routes to one pass.
        for (var inspected = 0; inspected < route.Count && Running && Phase == HuntPhase.Traveling; inspected++)
        {
            var result = Navigate(s, Navigation.SurveyDestination(CurrentPoint!.Position), 7, true);
            if (result == MoveResult.Moving) return;
            if (result == MoveResult.Arrived)
            {
                reachedThisRound++;
                AdvancePoint(s);
            }
            else if (Navigation.UsesUnderground) { Fail($"遁地移动未完成：{travelFailure}"); return; }
            else SkipPoint(s, "无法到达点位");
        }
    }

    private void ApproachCarrot(WorldSnapshot s)
    {
        var carrot = s.Objects.FirstOrDefault(o => o.Id == carrotId && o.BaseId == Ids.Carrot);
        if (carrot != null)
        {
            if (returningToRememberedCarrot) ResetTravel(s);
            targetPosition = carrot.Position;
            returningToRememberedCarrot = false;
        }
        else if (!returningToRememberedCarrot)
        { SkipCarrot(s, "胡萝卜已消失，继续原寻宝进度"); return; }

        // Never leave an item request awaiting confirmation, even when its
        // inventory debit is delayed and we have re-entered the approach phase.
        if (!OnGroundDetour && useAttempts == 0 && !s.Casting && Vector3.Distance(s.Position, targetPosition) > 2)
        {
            var nearby = FindCarrot(s, carrotId);
            if (nearby != null && CarrotDistance(s.Position, nearby.Position) + 1 < CarrotDistance(s.Position, targetPosition))
            {
                interruptedCarrots.Push(carrot ?? new(carrotId, Ids.Carrot, targetPosition, false));
                log($"途中发现更近的胡萝卜 {nearby.Id:X}，优先处理；已保留原目标 {carrotId:X} 和巡查进度");
                BindCarrot(nearby, s);
                return;
            }
        }

        if (!UpdateNavigation()) return;
        // A deferred target may be a full travel leg away from the chest.
        // Keep the existing remount request without mounting for an adjacent item.
        if (remountAfterChest && CarrotDistance(s.Position, targetPosition) > 35)
        {
            if (options.AutoMount && WaitForMount(s)) return;
            remountAfterChest = false;
        }
        if (returningToRememberedCarrot)
        {
            // The detour can unload the original object. Revisit its area at
            // survey height, but only a live object can authorize surfacing/use.
            var revisit = Navigate(s, Navigation.SurveyDestination(targetPosition), 7, false);
            if (revisit == MoveResult.Arrived) SkipCarrot(s, "已回到原胡萝卜位置，目标已消失，继续原寻宝进度");
            else if (revisit == MoveResult.Failed)
            {
                if (Navigation.UsesUnderground) Fail($"遁地返回原目标失败：{travelFailure}");
                else SkipCarrot(s, "无法返回原胡萝卜位置，继续原寻宝进度");
            }
            return;
        }
        var approach = ApproachInteraction(s, targetPosition);
        if (approach == MoveResult.Arrived)
        {
            SetPhase(HuntPhase.PreparingItem, "已到胡萝卜旁，等待落地站稳后使用道具");
            nextAction = now; // Readiness, not an extra phase timer, gates item use.
            log($"已到胡萝卜地面附近：位置 {s.Position}，目标 {targetPosition}，骑乘={s.Mounted}，跳跃/飞行={s.MovementRestricted}；落地站稳后等待 {options.CarrotGroundWaitMilliseconds} 毫秒");
        }
        else if (approach == MoveResult.Failed)
        {
            if (Navigation.UsesUnderground) Fail($"遁地移动未完成：{travelFailure}");
            else SkipCarrot(s, "胡萝卜无法到达");
        }
    }

    private void PrepareItem(WorldSnapshot s)
    {
        if (!s.Objects.Any(o => o.Id == carrotId && o.BaseId == Ids.Carrot))
        { SkipCarrot(s, "胡萝卜已消失，未使用道具"); return; }
        // A bunny revealed by a preceding attempt always takes priority.
        var chest = FindChest(s, targetPosition, 12);
        if (chest != null) { BindChest(chest, s); return; }
        if (s.FreeSlots == 0) { Fail("背包已满，停止使用道具"); return; }
        if (Vector3.Distance(s.Position, targetPosition) > 2.5f)
        { SetPhase(HuntPhase.ApproachingCarrot, "重新靠近胡萝卜"); ResetTravel(s); return; }
        if (now - phaseSince > 20000)
        {
            if (s.MovementRestricted && CanRetryCarrotByMount) LandingFailed(s, "下坐骑后仍未能落地");
            else SkipCarrot(s, "准备道具超时");
            return;
        }
        var settled = WaitForGroundedItem(s);
        if (!ReadyOnFoot(s) || !settled) return;
        if (!game.IsCarrotReady(out var reason))
        {
            Status = $"等待好运胡萝卜可用：{reason}";
            if (itemReadyReason != reason) log(Status);
            itemReadyReason = reason;
            return;
        }
        itemReadyReason = null;
        if (useAttempts >= 3) { SkipCarrot(s, "道具连续 3 次未确认使用，暂时跳过"); return; }
        countAtUse = s.Carrots;
        useAttempts++;
        var issued = game.UseCarrot();
        var feedback = game.LastCarrotUseFeedback;
        itemConfirmationWait = feedback.RetrySoon ? 500 : 10000;
        // Accepted/unknown requests keep the full receipt window. A verified
        // local rejection can retry soon, but never counts as consumption.
        SetPhase(HuntPhase.ConfirmingItem, $"等待好运胡萝卜使用确认（第 {useAttempts} 次）");
        log($"点位附近使用道具：请求返回 {issued}，使用前数量 {countAtUse}，位置 {s.Position}，距目标 {Vector3.Distance(s.Position, targetPosition):F2} 米，额外落地等待 {options.CarrotGroundWaitMilliseconds} 毫秒；{feedback.Detail ?? "等待游戏回执"}");
    }

    private void ConfirmItem(WorldSnapshot s)
    {
        var chest = FindChest(s, targetPosition, 12);
        if (s.Carrots < countAtUse || chest != null)
        {
            if (!useCounted) { Used++; useCounted = true; }
            if (carrotId != 0) ignored[carrotId] = now + 90000;
            if (chest != null) BindChest(chest, s);
            else SetPhase(HuntPhase.WaitingChest, "道具已扣除，等待兔子宝箱");
            return;
        }
        if (s.Casting) return;
        if (now - phaseSince < itemConfirmationWait) return;
        log(itemConfirmationWait < 10000
            ? "动作接口拒绝了本次道具请求，且未观察到动作发出；已短暂观察回执，准备重试"
            : $"道具请求 10 秒未确认：背包仍为 {s.Carrots}，位置 {s.Position}，移动={s.Moving}，骑乘={s.Mounted}，跳跃/飞行={s.MovementRestricted}；等待站稳后重试");
        // A disappearing ground object is not enough to prove success.
        if (!s.Objects.Any(o => o.Id == carrotId && o.BaseId == Ids.Carrot))
        { SkipCarrot(s, "胡萝卜消失且道具未扣除，继续巡查"); return; }
        SetPhase(HuntPhase.PreparingItem, "道具尚未扣除，准备重试");
        nextAction = now + (itemConfirmationWait < 10000 ? 0 : 1000);
    }

    private void OpenChest(WorldSnapshot s)
    {
        if (now - phaseSince > 45000) { Fail("宝箱交互 45 秒未完成，已停在原地"); return; }
        var chest = CurrentChest(s);
        if (chest == null)
        {
            if (!interactionIssued || s.Casting || Vector3.Distance(s.Position, targetPosition) > 10)
            { absentSince = -1; return; }
            if (absentSince < 0) absentSince = now;
            if (now - absentSince < 1500) return;
            Opened++;
            log($"宝箱已消失，开箱完成；本次已开 {Opened} 个，剩余好运胡萝卜 {s.Carrots} 根");
            if (s.Carrots == 0) BeginReturn(s);
            else
            {
                ResumeInterruptedTravel(s);
                remountAfterChest = options.AutoMount;
            }
            return;
        }
        absentSince = -1;
        if (Vector3.Distance(s.Position, chest.Position) > 2.5f)
        { SetPhase(HuntPhase.ApproachingChest, "重新靠近宝箱"); ResetTravel(s); return; }
        if (!ReadyOnFoot(s) || !chest.Targetable) return;
        if (interactAttempts >= 8) return; // Await the existing interaction until timeout.
        interactionIssued |= game.Interact(chest.Id);
        interactAttempts++;
        nextAction = now + 2000;
    }

    private bool WaitForGroundedItem(WorldSnapshot s)
    {
        if (s.Mounted || s.Moving || s.MovementRestricted || s.Casting || s.Busy || s.InCombat || Navigation.IsRecoveringLanding)
        { groundedSince = -1; return false; }
        if (groundedSince < 0 || Vector3.DistanceSquared(s.Position, groundedPosition) > .0004f)
        {
            if (groundedSince < 0 && options.CarrotGroundWaitMilliseconds > 0)
                log($"角色已落地并停止移动，开始用道具前稳定等待 {options.CarrotGroundWaitMilliseconds} 毫秒；位置 {s.Position}");
            groundedSince = now;
            groundedPosition = s.Position;
        }
        var remaining = options.CarrotGroundWaitMilliseconds - (now - groundedSince);
        if (remaining <= 0) return true;
        Status = $"已落地，等待站稳 {remaining / 1000f:F1} 秒后使用好运胡萝卜";
        return false;
    }

    private bool ReadyOnFoot(WorldSnapshot s)
    {
        Navigation.Stop();
        if (s.Casting || (s.Moving && !CanDismountAtInteraction(s)) || now < nextAction) return false;
        if (s.Mounted)
        {
            if (now < nextDismount) return false;
            var issued = game.Dismount();
            if (s.MovementRestricted) log($"目标附近仍处于跳跃或飞行状态，尝试下坐骑：请求返回 {issued}");
            nextDismount = now + 1500;
            return false;
        }
        nextDismount = 0;
        return !s.MovementRestricted;
    }

    // A mounted arrival can still have a jump/flight flag. Allow the nearby
    // dismount through that pause; item/chest use still waits for landing.
    private bool CanDismountAtInteraction(WorldSnapshot s) =>
        (Navigation.UsesUnderground || OnGroundDetour) && s.Mounted && !s.Casting &&
        Phase is (HuntPhase.RidingToCarrot or HuntPhase.ApproachingCarrot or HuntPhase.PreparingItem or HuntPhase.ApproachingChest or HuntPhase.OpeningChest) &&
        s.MovementRestricted && Vector3.DistanceSquared(s.Position, targetPosition) <= 4;

    private void ResetLandingRecovery()
    { landingWaitSince = -1; landingAttempts = 0; nextLandingRecovery = 0; Navigation.CancelLandingRecovery(); }

    // A pending item or rabbit chest must be resolved in place. Never leave it
    // behind or issue a second item after teleporting.
    private bool CanRetryCarrotByMount => !OnGroundDetour && !returningToRememberedCarrot && useAttempts == 0 &&
        Phase is (HuntPhase.ApproachingCarrot or HuntPhase.PreparingItem);

    private void LandingFailed(WorldSnapshot s, string reason)
    {
        var detail = $"{reason}，位置 {s.Position}，目标 {targetPosition}，已尝试落地 {landingAttempts} 次";
        if (!CanRetryCarrotByMount) { Fail($"{detail}，已停在原地"); return; }
        ResetLandingRecovery();
        if (s.Carrots == 0) { BeginReturn(s); return; }
        log($"{detail}，改为亚返回后骑乘取宝");
        BeginReturn(s, forCarrot: true);
    }

    private void RecoverLanding(WorldSnapshot s, long wall)
    {
        var opening = Phase is HuntPhase.ApproachingChest or HuntPhase.OpeningChest;
        var target = s.Objects.FirstOrDefault(o => o.Id == (opening ? chestId : carrotId) && o.BaseId == (opening ? Ids.BunnyChest : Ids.Carrot));
        if (landingWaitSince < 0)
        {
            // A fall may already have carried the player below the target's
            // floor on the first frame. Never move locally without support.
            if (!LandingRecovery.IsNearTarget(s.Position, targetPosition) &&
                !(CanRetryCarrotByMount && (Phase == HuntPhase.PreparingItem ||
                    UndergroundMotion.HorizontalDistance(s.Position, targetPosition) <= 2))) return;
            if (target == null && !CanRetryCarrotByMount) return;
            landingWaitSince = wall;
            nextLandingRecovery = wall + 2000;
        }
        if (target == null || !LandingRecovery.IsWithinRecoveryArea(s.Position, target.Position))
        {
            Navigation.CancelLandingRecovery();
            if (landingAttempts > 0 || wall - landingWaitSince >= 2000)
                LandingFailed(s, target == null ? "落地期间目标暂不可见" : "持续坠落，已离开可校正范围");
            return;
        }
        if (wall - landingWaitSince >= 10000)
        { LandingFailed(s, "附近落地恢复超时"); return; }
        if (!Navigation.UsesUnderground || s.Mounted)
        {
            if (wall - landingWaitSince >= 8000) LandingFailed(s, "目标附近持续无法落地");
            return;
        }
        if (Navigation.IsRecoveringLanding)
        {
            Navigation.Update();
            if (Navigation.Error is { } error) log($"本次落脚点恢复中断：{error}");
            return;
        }
        // This wait uses wall time because the normal hunt clock is paused by
        // the airborne flag. Ordinary landing never incurs an added delay.
        if (wall < nextLandingRecovery) return;
        if (landingAttempts >= 3)
        { LandingFailed(s, "目标附近持续无法落地"); return; }
        landingAttempts++;
        var issued = Navigation.TryRecoverLanding(target.Position, out var detail);
        nextLandingRecovery = wall + 2000;
        Status = $"等待落地恢复确认（第 {landingAttempts}/3 次）";
        log($"目标附近下坐骑后仍无法落地：第 {landingAttempts}/3 次，校正 {issued}；{detail}");
    }

    private enum MoveResult { Moving, Arrived, Failed }
    private MoveResult ApproachInteraction(WorldSnapshot s, Vector3 target)
    {
        if (Vector3.Distance(s.Position, target) <= 2) { Navigation.Stop(); return MoveResult.Arrived; }
        if (interactionDestination == null)
        {
            if (!Navigation.TryGetInteractionDestination(target, out var destination, out var detail))
            { travelFailure = detail; return MoveResult.Failed; }
            interactionDestination = destination;
            if (!string.IsNullOrWhiteSpace(detail)) log(detail);
        }
        return Navigate(s, interactionDestination.Value, interactionDestination.Value == target ? 2 : .35f, false);
    }
    private MoveResult Navigate(WorldSnapshot s, Vector3 destination, float radius, bool allowMount)
    {
        if (Vector3.Distance(s.Position, destination) <= radius)
        { Navigation.Stop(); return MoveResult.Arrived; }
        if (s.Casting) return MoveResult.Moving;
        if (now - phaseSince > options.TravelTimeoutSeconds * 1000L)
        { travelFailure = $"移动超过 {options.TravelTimeoutSeconds} 秒，当前位置 {s.Position}，目标 {destination}"; return MoveResult.Failed; }
        if (Vector3.Distance(s.Position, progressPosition) >= 1.5f)
        { progressPosition = s.Position; progressAt = now; }
        if (allowMount && options.AutoMount && Vector3.Distance(s.Position, destination) > 35 && WaitForMount(s))
            return MoveResult.Moving;
        if (Navigation.Error != null || now - progressAt > options.StuckSeconds * 1000L)
        {
            var error = Navigation.Error ?? "长时间未移动";
            travelFailure = $"{error}，当前位置 {s.Position}，目标 {destination}";
            Navigation.Stop(); pathFailures++;
            log($"{(Navigation.UsesUnderground ? "遁地移动" : "寻路")}失败：{travelFailure}（{pathFailures}/2）");
            if (pathFailures >= 2) return MoveResult.Failed;
            progressAt = now; nextPath = now + 1500;
        }
        if (!Navigation.IsBusy && now >= nextPath)
        {
            Navigation.MoveTo(s.Position, destination);
            nextPath = now + 2500;
        }
        return MoveResult.Moving;
    }

    private bool WaitForMount(WorldSnapshot s)
    {
        if (s.Mounted)
        {
            if (!mountFinished)
            {
                if (mountAttempts > 0) log("上坐骑已确认，继续巡查");
                Status = $"巡查 {RouteIndex + 1}/{route.Count}：点位 #{CurrentPoint!.Id}";
            }
            mountFinished = true;
            return false;
        }
        if (mountFinished) return false;
        if (RequestMountWhileStopped(s)) return true;
        mountFinished = true;
        Status = "上坐骑连续 3 次未确认，本段暂用步行巡查";
        log(Status);
        return false;
    }

    // Called on foot. False means all requests and their confirmation windows
    // are exhausted; the caller decides whether the leg can continue on foot.
    private bool RequestMountWhileStopped(WorldSnapshot s)
    {
        // Stop before checking the movement debounce; otherwise a new path
        // keeps Moving true and the mount condition can never become ready.
        Navigation.Stop();
        progressAt = now; progressPosition = s.Position;
        Status = s.Moving ? "等待站稳后上坐骑" : "等待上坐骑确认";
        if (s.Casting || s.Moving || now < mountWaitUntil) return true;
        if (mountAttempts >= 3) return false;
        var issued = game.Mount(options.MountId);
        mountAttempts++;
        // A native return is only request acceptance. Wait for Mounted, and
        // retry a transient rejection or an accepted-but-interrupted cast.
        mountWaitUntil = now + (issued ? 7000 : 1500);
        log($"请求上坐骑：第 {mountAttempts}/3 次，请求返回 {issued}");
        return true;
    }

    private float CarrotDistance(Vector3 from, Vector3 to) =>
        Navigation.UsesUnderground ? UndergroundMotion.HorizontalDistance(from, to) : Vector3.Distance(from, to);
    private WorldObject? FindCarrot(WorldSnapshot s, ulong exclude = 0) => s.Objects
        .Where(o => o.BaseId == Ids.Carrot && o.Id != exclude && !ignored.ContainsKey(o.Id) &&
            !interruptedCarrots.Any(previous => previous.Id == o.Id) && CarrotDistance(s.Position, o.Position) <= 75)
        .MinBy(o => CarrotDistance(s.Position, o.Position));
    private static WorldObject? FindChest(WorldSnapshot s, Vector3 anchor, float radius) => s.Objects
        .Where(o => o.BaseId == Ids.BunnyChest && Vector3.Distance(anchor, o.Position) <= radius)
        .MinBy(o => Vector3.DistanceSquared(anchor, o.Position));
    private WorldObject? CurrentChest(WorldSnapshot s) => s.Objects.FirstOrDefault(o => o.Id == chestId && o.BaseId == Ids.BunnyChest);

    private void BindCarrot(WorldObject carrot, WorldSnapshot s, bool rememberedOnly = false)
    {
        carrotId = carrot.Id; targetPosition = carrot.Position;
        returningToRememberedCarrot = rememberedOnly;
        itemReadyReason = null;
        useAttempts = 0; useCounted = false;
        if (!rememberedOnly) log($"发现地面胡萝卜 {carrot.Id:X}，坐标 {carrot.Position}");
        if (LandingRecovery.NeedsAlternateSurface(carrot.Position))
        {
            BeginReturn(s, forCarrot: true);
            return;
        }
        SetPhase(HuntPhase.ApproachingCarrot, "发现胡萝卜，正在靠近"); ResetTravel(s);
    }
    private void BindChest(WorldObject chest, WorldSnapshot s)
    {
        Navigation.Stop(); chestId = chest.Id; targetPosition = chest.Position;
        SetPhase(HuntPhase.ApproachingChest, "兔子宝箱已出现，正在靠近"); ResetTravel(s);
        log($"发现兔子宝箱 {chest.Id:X}");
    }
    private void BeginPoint(WorldSnapshot s)
    {
        if (RouteIndex >= route.Count)
        {
            SetPhase(HuntPhase.WaitingRespawn, $"本轮结束，等待 {options.RespawnWaitSeconds} 秒后重巡");
            return;
        }
        SetPhase(HuntPhase.Traveling, $"巡查 {RouteIndex + 1}/{route.Count}：点位 #{CurrentPoint!.Id}");
        ResetTravel(s);
    }
    private void AdvancePoint(WorldSnapshot s)
    {
        Navigation.Stop(); RouteIndex++;
        if (RouteIndex >= route.Count)
        {
            Rounds++;
            if (reachedThisRound == 0)
            {
                Fail(Navigation.UsesUnderground ? "遁地巡查未完成任何点位，请查看具体移动错误" : "本轮所有点位均无法到达，请检查 vnavmesh 和路线");
                return;
            }
            // A single enabled point can be within range every frame. Do not
            // turn continuous inspection there into synchronous log spam.
            if (now - lastRoundLog >= 5000)
            {
                log($"第 {Rounds} 轮巡查结束，{(options.RespawnWaitSeconds == 0 ? "直接继续巡查" : "等待重刷")}");
                lastRoundLog = now;
            }
            if (options.RespawnWaitSeconds == 0) { RouteIndex = 0; reachedThisRound = 0; }
        }
        BeginPoint(s);
    }
    private void SkipPoint(WorldSnapshot s, string reason)
    { Skipped++; log($"点位 #{CurrentPoint?.Id}：{reason}"); AdvancePoint(s); }
    private void SkipCarrot(WorldSnapshot s, string reason)
    {
        Navigation.Stop(); Skipped++;
        ignored[carrotId] = now + 90000;
        log(reason); ResumeInterruptedTravel(s);
    }
    private void ResumeInterruptedTravel(WorldSnapshot s)
    {
        if (OnGroundDetour)
        {
            Navigation.EndSession();
            OnGroundDetour = false;
        }
        while (interruptedCarrots.TryPop(out var remembered))
        {
            if (ignored.ContainsKey(remembered.Id)) continue;
            var live = s.Objects.FirstOrDefault(o => o.Id == remembered.Id && o.BaseId == Ids.Carrot);
            BindCarrot(live ?? remembered, s, rememberedOnly: live == null);
            Status = returningToRememberedCarrot ? "返回此前胡萝卜位置，重新检查目标" : "继续此前未完成的胡萝卜目标";
            log($"{Status}：{remembered.Id:X}，坐标 {targetPosition}；巡查进度保持不变");
            return;
        }
        returningToRememberedCarrot = false;
        if (CurrentPoint is { } point) log($"继续原巡查路线：点位 #{point.Id}（{RouteIndex + 1}/{route.Count}）");
        BeginPoint(s);
    }
    private void ResetTravel(WorldSnapshot s)
    {
        interactionDestination = null;
        Navigation.Stop(); pathFailures = 0; mountFinished = false; mountAttempts = 0; mountWaitUntil = 0;
        travelFailure = null;
        progressAt = now; progressPosition = s.Position; nextPath = now;
    }
    private void SetPhase(HuntPhase phase, string status)
    { groundedSince = -1; Phase = phase; Status = status; phaseSince = now; nextAction = Math.Max(nextAction, now + 350); }
    private void BeginReturn(WorldSnapshot s, bool forCarrot = false)
    {
        if (forCarrot) Navigation.StopForReturn();
        else Navigation.EndSession();
        OnGroundDetour = forCarrot;
        if (!forCarrot) interruptedCarrots.Clear();
        returningToRememberedCarrot = false;
        remountAfterChest = false;
        returnOrigin = s.Position;
        returnAttempts = 0;
        returnIssued = returnCastSeen = returnLoadingSeen = false;
        meshWaitSince = -1;
        if (forCarrot)
        {
            var point = route.FirstOrDefault(p => Vector3.DistanceSquared(p.Position, targetPosition) <= 4);
            detourLabel = LandingRecovery.NeedsAlternateSurface(targetPosition) ? "15 号点" :
                point != null ? $"{point.Id} 号点" : "胡萝卜目标点";
            SetPhase(HuntPhase.ReturningForCarrot, $"{detourLabel}准备原地亚返回调查队营地，当前位置 {s.Position}，目标 {targetPosition}");
        }
        else SetPhase(HuntPhase.Returning, "好运胡萝卜已归零，准备亚返回");
        nextAction = forCarrot ? now : now + 350;
        if (forCarrot) nextDismount = now;
        log(Status);
    }
    private void ReturnToCamp(WorldSnapshot s)
    {
        var displaced = UndergroundMotion.HorizontalDistance(returnOrigin, s.Position) >= 50;
        var observed = ReturnRequested && (returnCastSeen || returnLoadingSeen);
        // Check for the server transfer before updating the hold, including
        // returns where the framework never sees a loading-screen frame.
        if (HoldingForReturn && (s.BetweenAreas || displaced))
        {
            Navigation.EndSession(restoreSurface: false);
            if (!observed) { Fail($"{detourLabel}原地返回时位置突变，未确认亚返回，已释放移动控制"); return; }
        }
        if (observed && !s.BetweenAreas && !s.Casting && displaced)
        {
            if (OnGroundDetour) ArriveAtCamp(s);
            else Complete();
            return;
        }
        var purpose = OnGroundDetour ? $"{detourLabel}绕行" : "好运胡萝卜已归零";
        if (now - phaseSince > 120000)
        { Fail($"{purpose}，但亚返回 120 秒内未完成，请手动检查"); return; }
        if (s.BetweenAreas || (OnGroundDetour && returnLoadingSeen)) { Status = "亚返回正在传送，等待加载完成"; return; }
        if (HoldingForReturn && !UpdateNavigation()) return;
        // The mount transition is briefly busy. Stay in place through it,
        // and wait for the game to allow actions before requesting return.
        if (s.Busy) { Status = "等待角色恢复可操作状态"; return; }
        if (s.Casting)
        {
            Status = s.CastingActionId == Ids.DemiReturn ? "亚返回读条中" : "等待当前读条结束后亚返回";
            nextAction = Math.Max(nextAction, now + 1500);
            return;
        }
        if (s.Mounted)
        {
            Status = "准备亚返回，等待下坐骑";
            if (now >= nextAction && (!OnGroundDetour || now >= nextDismount))
            {
                game.Dismount();
                if (OnGroundDetour) nextDismount = now + 1500;
                else nextAction = now + 1500;
            }
            return;
        }
        // A failed landing can leave the jump flag set. Let the game decide
        // when the in-place return action is usable.
        if (!OnGroundDetour && (s.Moving || s.MovementRestricted)) { Status = "等待落地、站稳后亚返回"; return; }
        if (now < nextAction) return;
        if (returnAttempts >= 3)
        { Fail($"{purpose}，但亚返回连续 3 次未完成，请手动检查"); return; }
        if (!game.CanDemiReturn()) { Status = "等待亚返回可用"; return; }
        returnOrigin = s.Position;
        returnCastSeen = returnLoadingSeen = false;
        returnIssued = game.DemiReturn();
        returnAttempts++;
        nextAction = now + (returnIssued ? 15000 : 1500);
        Status = $"等待亚返回确认（第 {returnAttempts}/3 次）";
        log($"请求亚返回：第 {returnAttempts}/3 次，请求返回 {returnIssued}" +
            (OnGroundDetour ? $"，位置 {s.Position}，地下原地保持={HoldingForReturn}" : ""));
    }
    private void Complete()
    {
        Navigation.EndSession(); Running = Paused = false; Phase = HuntPhase.Completed;
        Status = $"好运胡萝卜已归零，亚返回完成；使用 {Used} 根，开箱 {Opened} 个";
        log(Status);
    }
    private void Fail(string reason)
    {
        Navigation.EndSession(); Running = Paused = false; Phase = HuntPhase.Error;
        OnGroundDetour = false;
        interruptedCarrots.Clear(); returningToRememberedCarrot = false;
        Status = reason; log(reason);
    }
}
