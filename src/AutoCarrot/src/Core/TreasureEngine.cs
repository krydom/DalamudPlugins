using System.Numerics;

namespace AutoCarrot.Core;

// Independent of the carrot transaction engine: silver/bronze coffers can be
// opened through DR while mounted underground, without using carrot items.
internal sealed class TreasureEngine(ITreasureActions treasure, IGameActions game, INavigation nav,
    Func<long> clock, Action<string> log)
{
    public TreasurePhase Phase { get; private set; }
    public bool Running => Phase is not (TreasurePhase.Idle or TreasurePhase.Completed or TreasurePhase.Error);
    public bool Paused { get; private set; }
    public string Status { get; private set; } = "等待开始南岛跑刀或检查宝箱";
    public TreasureCount? Survey { get; private set; }
    public int OpenedSilver { get; private set; }
    public int OpenedBronze { get; private set; }
    public int Skipped { get; private set; }
    public int RouteIndex { get; private set; }
    public IReadOnlyList<TreasurePoint> Route { get; private set; } = [];
    private IReadOnlyList<TreasurePoint> cycle = [];
    private readonly HashSet<uint> handled = [];
    private HuntOptions options = new();
    private ulong character;
    private uint territory;
    private bool surveyOnly;
    private long lastTick, now, phaseSince, nextAction, surveyRevision, requestAt, lastProgress;
    private int actionAttempts, sightAttempts, samuraiAttempts, openAttempts, returnAttempts;
    private bool blocked, issuedSight, returnIssued, returnObserved, returningLoad;
    private LiveCoffer? target;
    private Vector3 returnOrigin, progressPosition;
    private Vector3? destination;

    public bool Start(TreasureSnapshot snapshot, IReadOnlyList<TreasurePoint> points, HuntOptions settings,
        TreasureStartMode mode = TreasureStartMode.CheckFullness)
    {
        if (Running) return false;
        var s = snapshot.World;
        if (!s.LoggedIn || (s.Territory != Ids.Territory && !(mode == TreasureStartMode.SurveyOnly && s.Territory == Ids.NorthTerritory)) || s.CharacterId == 0 || s.BetweenAreas || s.Dead)
        { Status = "银铜箱跑刀只能在南征之章入场完成后启动"; return false; }
        if (mode != TreasureStartMode.SurveyOnly && points.Count == 0) { Status = "南岛银铜箱点位为空"; return false; }
        if (mode == TreasureStartMode.DirectPatrol && (!nav.IsReady || !nav.UsesUnderground || !nav.IsAvailable))
        { Status = "DR 遁地接口不可用或被占用，未开始南岛跑刀"; return false; }
        options = settings; character = s.CharacterId; cycle = points;
        territory = s.Territory; surveyOnly = mode == TreasureStartMode.SurveyOnly;
        Route = []; RouteIndex = OpenedSilver = OpenedBronze = Skipped = 0;
        handled.Clear(); Survey = null; target = null; destination = null;
        Paused = blocked = issuedSight = returnIssued = returnObserved = returningLoad = false;
        actionAttempts = sightAttempts = samuraiAttempts = openAttempts = returnAttempts = 0;
        now = phaseSince = nextAction = requestAt = lastProgress = 0; lastTick = clock();
        surveyRevision = snapshot.SurveyRevision;
        if (mode == TreasureStartMode.DirectPatrol) BeginPatrol(s, "手动直接出发");
        else Enter(TreasurePhase.Preparing, "入场检查：准备切换自由人并使用探宝技能");
        return true;
    }
    public void Stop(string reason = "银铜箱跑刀已停止")
    {
        if (Running) nav.EndSession();
        Phase = TreasurePhase.Idle; Paused = false; destination = null;
        SetStatus(reason);
    }
    public void SetPaused(bool value)
    {
        if (!Running || Paused == value) return;
        Paused = value;
        if (value) { nav.EndSession(); destination = null; }
        SetStatus(value ? "银铜箱跑刀已暂停" : "继续银铜箱跑刀");
    }
    public void Tick(TreasureSnapshot snapshot)
    {
        if (!Running) return;
        var s = snapshot.World;
        var tick = clock(); var elapsed = Math.Max(0, tick - lastTick); lastTick = tick;
        if (!s.LoggedIn || s.CharacterId != character || s.Territory != territory || s.Dead)
        { Fail("角色离岛、断线、切换或倒地，银铜箱跑刀已停止"); return; }
        // Observe server movement BEFORE any position writes; never pull a
        // successfully returned player back to the underground cast location.
        if (Phase == TreasurePhase.Returning && returnIssued)
        {
            if (s.CastingActionId == Ids.DemiReturn || s.BetweenAreas) returnObserved = true;
            if (s.BetweenAreas)
            {
                if (!returningLoad) { nav.EndSession(); destination = null; returningLoad = true; }
            }
            else if (returnObserved && Distance(s.Position, returnOrigin) >= 50)
            { Complete($"银铜箱跑刀完成，亚返回已确认；银箱 {OpenedSilver}，铜箱 {OpenedBronze}，未确认 {Skipped}"); return; }
            else if (Distance(s.Position, returnOrigin) >= 50)
            { Fail("返回期间位置发生大幅变化但未收到读条或加载确认；已停止并释放控制"); return; }
        }
        var wait = Paused || s.InCombat || s.BetweenAreas || s.Busy || !s.InventoryReady;
        if (wait)
        {
            if (!blocked) { nav.EndSession(); destination = null; blocked = true; }
            if (!Paused) Status = s.InCombat ? "战斗中，银铜箱跑刀暂停" : "等待角色与区域就绪";
            return;
        }
        if (blocked) { blocked = false; lastProgress = now; progressPosition = s.Position; }
        now += elapsed;
        if (s.FreeSlots <= 0) { Fail("背包已满，银铜箱跑刀停止"); return; }
        if (Phase is TreasurePhase.Preparing or TreasurePhase.Surveying)
        { Prepare(snapshot); return; }
        if (Phase == TreasurePhase.RestoringSamurai) { RestoreSamurai(snapshot); return; }
        if (!nav.IsReady || !nav.UsesUnderground) { Fail("DR 遁地接口未就绪，银铜箱跑刀停止"); return; }
        if (!nav.IsAvailable) { Fail("DR 移动控制被其他任务占用，银铜箱跑刀停止"); return; }
        if (Phase == TreasurePhase.Returning) { Return(s); return; }
        if (s.Casting) return;
        if (Phase == TreasurePhase.Mounting) { Mount(s); return; }
        if (options.AutoMount && !s.Mounted)
        {
            nav.Stop(); destination = null; actionAttempts = 0; nextAction = now;
            Enter(TreasurePhase.Mounting, "银铜箱跑刀：重新上坐骑");
            return;
        }
        if (Phase == TreasurePhase.Opening) { Open(snapshot); return; }
        Travel(snapshot);
    }

    private void Prepare(TreasureSnapshot snapshot)
    {
        var s = snapshot.World;
        if (now - phaseSince > 180_000) { Fail("自由人切换或探宝技能等待超时，未开始跑刀"); return; }
        if (!snapshot.JobReady || s.Casting) return;
        if (!snapshot.SightUnlocked) { Fail("自由人的探宝技能尚未解锁，未开始跑刀"); return; }
        if (s.Mounted)
        {
            Status = "检查宝箱：等待下坐骑";
            if (now >= nextAction)
            {
                if (++actionAttempts > 3) { Fail("检查宝箱前无法下坐骑"); return; }
                game.Dismount(); nextAction = now + 2000;
            }
            return;
        }
        if (s.MovementRestricted || s.Moving) { Status = "检查宝箱：等待角色落地并站稳"; return; }
        if (snapshot.Job != 0)
        {
            Status = "检查宝箱：切换自由人";
            if (now >= nextAction)
            {
                treasure.ChangeToFreelancer(); nextAction = now + 2000;
            }
            return;
        }
        if (issuedSight)
        {
            if (snapshot.SurveyRevision > surveyRevision && snapshot.Count is { Valid: true } count)
            {
                Survey = count; log($"本次自由人探宝结果：{count}");
                actionAttempts = samuraiAttempts = 0; nextAction = now;
                Enter(TreasurePhase.RestoringSamurai, $"{count}，检查完成，准备切回辅助武士");
                RestoreSamurai(snapshot);
                return;
            }
            if (now - requestAt < 15_000) { Status = "已请求探宝，等待本次技能回执"; return; }
            if (sightAttempts >= 3) { Fail("未收到本次探宝结果，未开始跑刀"); return; }
            issuedSight = false;
        }
        if (!snapshot.SightReady) { Status = "自由人已就绪，等待探宝技能冷却"; return; }
        if (now < nextAction) return;
        surveyRevision = snapshot.SurveyRevision; requestAt = now;
        issuedSight = true; sightAttempts++; nextAction = now + 1500;
        // Even a rejected native return can have a delayed server response.
        // Only a fresh count receipt may pass the fullness gate.
        treasure.UseSight();
        Phase = TreasurePhase.Surveying;
        SetStatus($"使用自由人探宝技能（第 {sightAttempts} 次），等待游戏结果");
    }
    private void RestoreSamurai(TreasureSnapshot snapshot)
    {
        // Keep the check running until the server reports the requested support
        // job. In particular, a non-full result must not release the pot early.
        var s = snapshot.World;
        if (snapshot.JobReady && snapshot.Job == Ids.SupportSamurai)
        {
            log("已确认切回辅助武士，继续宝箱检查后的流程");
            var count = Survey!.Value;
            if (surveyOnly) { Complete($"宝箱检查完成，已切回辅助武士：{count}"); return; }
            if (!count.Full) { Complete($"{count}，均未满；已切回辅助武士，本次不跑刀"); return; }
            if (!nav.IsReady || !nav.UsesUnderground || !nav.IsAvailable)
            { Fail("已切回辅助武士，宝箱已满，但 DR 遁地接口不可用或被占用，未开始移动"); return; }
            BeginPatrol(s, count.ToString());
            return;
        }
        if (now - phaseSince >= 30_000)
        { Fail("宝箱检查完成，但 30 秒内未确认切回辅助武士，已停止后续流程"); return; }
        if (!snapshot.JobReady) { Status = "宝箱检查完成：等待辅助职业信息"; return; }
        if (!snapshot.SamuraiUnlocked) { Fail("宝箱检查完成，但辅助武士尚未解锁，已停止后续流程"); return; }
        if (s.Casting) return;
        if (s.Mounted)
        {
            Status = "切回辅助武士：等待下坐骑";
            if (now >= nextAction)
            {
                if (++actionAttempts > 3) { Fail("切回辅助武士前无法下坐骑，已停止后续流程"); return; }
                game.Dismount(); nextAction = now + 2000;
            }
            return;
        }
        if (s.MovementRestricted || s.Moving) { Status = "切回辅助武士：等待角色落地并站稳"; return; }
        if (now < nextAction) return;
        samuraiAttempts++; nextAction = now + 2000;
        treasure.ChangeToSamurai();
        SetStatus($"检查宝箱后切回辅助武士（第 {samuraiAttempts} 次），等待游戏确认");
    }
    private void BeginPatrol(WorldSnapshot s, string reason)
    {
        Route = TreasureRoute.From(cycle, s.Position);
        actionAttempts = 0; nextAction = now; progressPosition = s.Position; lastProgress = now;
        Enter(TreasurePhase.Mounting, $"{reason}，开始南岛 {Route.Count} 点银铜箱跑刀");
    }
    private void Mount(WorldSnapshot s)
    {
        if (!options.AutoMount || s.Mounted)
        {
            nextAction = now; destination = null; progressPosition = s.Position; lastProgress = now;
            Enter(target == null ? TreasurePhase.Traveling : TreasurePhase.Opening, "按南岛优化路线巡查银铜箱");
            return;
        }
        if (s.MovementRestricted) { if (now - phaseSince > 15_000) Fail("角色未落地，无法上坐骑开始跑刀"); return; }
        if (now < nextAction) return;
        if (++actionAttempts > 3) { Fail("上坐骑失败，银铜箱跑刀已停止"); return; }
        var accepted = game.Mount(options.MountId); nextAction = now + (accepted ? 7000 : 2000);
        Status = $"银铜箱跑刀：等待上坐骑（{actionAttempts}/3）";
    }
    private void Travel(TreasureSnapshot snapshot)
    {
        var s = snapshot.World;
        var nearby = snapshot.Coffers.Where(c => !c.Opened && !handled.Contains(c.EntityId) && Distance(c.Position, s.Position) <= 75)
            .MinBy(c => Distance(c.Position, s.Position));
        if (nearby != null)
        {
            target = nearby; openAttempts = 0; nextAction = now;
            Enter(TreasurePhase.Opening, $"发现{Kind(nearby.Kind)}箱，遁地靠近并开箱");
            Open(snapshot); return;
        }
        // Empty points do not introduce per-point timers or stopped frames.
        while (RouteIndex < Route.Count && Distance(s.Position, Route[RouteIndex].Position) <= 20)
        { RouteIndex++; destination = null; lastProgress = now; phaseSince = now; progressPosition = s.Position; }
        if (RouteIndex >= Route.Count) { BeginReturn(s); return; }
        Status = $"银铜箱巡查 {RouteIndex + 1}/{Route.Count}，银 {OpenedSilver} / 铜 {OpenedBronze}";
        Move(s, Route[RouteIndex].Position);
    }
    private void Open(TreasureSnapshot snapshot)
    {
        var s = snapshot.World;
        if (target == null) { Enter(TreasurePhase.Traveling, "继续银铜箱巡查"); return; }
        var live = snapshot.Coffers.FirstOrDefault(c => c.EntityId == target.EntityId);
        if (live is { Opened: true })
        {
            if (openAttempts > 0)
            {
                if (target.Kind == CofferKind.Silver) OpenedSilver++; else OpenedBronze++;
                log($"已确认{Kind(target.Kind)}箱开启：{target.Position}");
            }
            FinishTarget(); Travel(snapshot); return;
        }
        if (live == null)
        {
            // Disappearance is not proof of successful opening; streaming and
            // another player can also remove an object.
            if (openAttempts > 0 && now - nextAction < 1500) return;
            if (openAttempts > 0) { Skipped++; log($"{Kind(target.Kind)}箱消失但未确认开启：{target.Position}"); }
            FinishTarget(); Travel(snapshot); return;
        }
        target = live;
        if (Distance(s.Position, live.Position) > .001f || Math.Abs(s.Position.Y - UndergroundMotion.Depth) > .1f)
        { Move(s, live.Position); return; }
        Hold(s.Position);
        if (!Running) return;
        if (now - phaseSince > 30_000 && openAttempts > 0 || openAttempts >= 5 && now >= nextAction)
        { Skipped++; log($"{Kind(live.Kind)}箱开箱未确认，跳过：{live.Position}"); FinishTarget(); Travel(snapshot); return; }
        if (now < nextAction || s.Casting) return;
        if (!treasure.OpenCoffer(live.EntityId))
        { openAttempts++; nextAction = now + 2000; return; }
        openAttempts++; nextAction = now + 2000;
        Status = $"正在开启{Kind(live.Kind)}箱，等待游戏确认（{openAttempts}/5）";
    }
    private void FinishTarget()
    {
        if (target != null) handled.Add(target.EntityId);
        target = null; destination = null; lastProgress = now;
        Enter(TreasurePhase.Traveling, "继续银铜箱巡查");
    }
    private void Move(WorldSnapshot s, Vector3 point)
    {
        var next = nav.SurveyDestination(point);
        if (destination != next || !nav.IsBusy)
        { nav.MoveTo(s.Position, next); destination = next; }
        nav.Update();
        if (nav.Error is { } error) { Fail($"银铜箱遁地移动失败：{error}"); return; }
        if (Distance(s.Position, progressPosition) > .5)
        { progressPosition = s.Position; lastProgress = now; }
        if (now - lastProgress > options.StuckSeconds * 1000L || now - phaseSince > options.TravelTimeoutSeconds * 1000L)
            Fail($"银铜箱移动持续无进展，已停止；当前位置 {s.Position}，目标 {next}");
    }
    private void Hold(Vector3 position)
    {
        if (destination != position || !nav.IsBusy) { nav.HoldPosition(position); destination = position; }
        nav.Update();
        if (nav.Error is { } error) Fail($"DR 保持位置失败：{error}");
    }
    private void BeginReturn(WorldSnapshot s)
    {
        returnOrigin = s.Position; returnIssued = returnObserved = returningLoad = false;
        returnAttempts = actionAttempts = 0; nextAction = now; destination = null;
        Enter(TreasurePhase.Returning, "银铜箱路线巡查完成，准备亚返回");
    }
    private void Return(WorldSnapshot s)
    {
        if (now - phaseSince > 120_000) { Fail("银铜箱巡查结束，但亚返回未确认，已释放移动控制"); return; }
        if (returningLoad) return; // Await the post-loading server position.
        Hold(returnOrigin);
        if (!Running || s.Casting) return;
        if (s.Mounted)
        {
            if (now < nextAction) return;
            if (++actionAttempts > 3) { Fail("亚返回前下坐骑失败，已停止"); return; }
            game.Dismount(); nextAction = now + 2000; return;
        }
        if (now < nextAction || !game.CanDemiReturn()) return;
        if (returnAttempts >= 3) { Fail("亚返回重试后仍未确认，已停止"); return; }
        returnAttempts++; returnIssued = true; nextAction = now + 20_000;
        game.DemiReturn(); Status = "银铜箱巡查结束，等待亚返回读条及实际位置转移";
    }
    private void Complete(string message)
    { nav.EndSession(); destination = null; Phase = TreasurePhase.Completed; SetStatus(message); }
    private void Fail(string message)
    { nav.EndSession(); destination = null; Phase = TreasurePhase.Error; SetStatus(message); }
    private void Enter(TreasurePhase phase, string message)
    { Phase = phase; phaseSince = now; SetStatus(message); }
    private void SetStatus(string message) { Status = message; log(message); }
    private static double Distance(Vector3 a, Vector3 b) => TreasureRoute.Distance(a, b);
    private static string Kind(CofferKind kind) => kind == CofferKind.Silver ? "银" : "铜";
}
