using System.Numerics;

namespace AutoCarrot.Core;

internal enum EntryPhase { Idle, Waiting, South, SouthRoute, Survey, TeleportOuter, Outer, TeleportInner, Inner, Completed, Failed, Cancelled }
internal readonly record struct EntryWork(bool Running, bool Completed, string Status, TreasureCount? Count, bool RouteStarted = false)
{
    // A route is assigned only after the survey and confirmed Samurai switch.
    // Keep this evidence through completion/error so a delayed poll cannot
    // mistake a finished patrol for a still-pending entry check.
    public static EntryWork From(TreasureEngine engine) => new(engine.Running,
        engine.Phase == TreasurePhase.Completed, engine.Status, engine.Survey, engine.Route.Count > 0);
}
internal readonly record struct DrRouteState(bool Busy, int Remaining, int RoutePoints);
internal interface IEntryTreasureActions
{
    bool OtherRunning { get; }
    bool BeginCheck(bool north);
    EntryWork CheckState { get; }
    void PrepareNorth();
    bool Teleport(uint placeNameId, WorldSnapshot world);
    void UpdateTeleport(WorldSnapshot world);
    bool TeleportBusy { get; }
    bool StartRoute(bool outer);
    DrRouteState RouteState { get; }
    void StopOwned();
}

// The pot plugin asks for ownership first and stops its navigation before the
// next Tick. All navigation remains on the framework thread. A heartbeat loss
// cancels only work started by this coordinator.
internal sealed class EntryTreasureCoordinator(IEntryTreasureActions actions, Func<long> clock, Action<string> log)
{
    public const uint OuterCrystal = 5574, InnerCrystal = 5575;
    public static readonly Vector3 OuterPosition = new(-386.6f, 39.2f, -437.6f);
    public static readonly Vector3 InnerPosition = new(-15.7f, 2.1f, -44.5f);
    public static readonly Vector3 NorthBase = new(881.1f, 258.5f, 882.2f);
    public bool Enabled { get; private set; }
    public bool Busy => Phase is >= EntryPhase.Waiting and <= EntryPhase.Inner;
    public EntryPhase Phase { get; private set; }
    public string Status { get; private set; } = "进岛宝箱联动未启动";
    private uint territory, sessionTerritory;
    private ulong character;
    private bool pending, issued, sawBusy, sawReturn;
    private long heartbeat, phaseAt, totalAt, nextAttempt, lastProgress;
    private int attempts, previousRemaining;
    private Vector3 previousPosition;

    public void TerritoryChanged(uint next)
    {
        if (next == territory) return; // In-island teleports never arm another check.
        if (Busy) Cancel("角色离岛，已取消进岛跑刀");
        territory = next;
        pending = Enabled && Ids.IsIsland(next);
    }

    // 0: no ownership; 1: pot must yield; 2: completed; 3: failed; 4: interrupted.
    public int Pulse(bool enabled, bool canStart, WorldSnapshot world)
    {
        heartbeat = clock();
        if (!enabled)
        {
            if (Enabled || Busy) Cancel("撒娇罐已停止，进岛跑刀已停止");
            Enabled = pending = false; Phase = EntryPhase.Idle;
            territory = world.Territory;
            return 0;
        }
        if (!Enabled)
        {
            Enabled = true; territory = world.Territory;
            pending = Ids.IsIsland(territory); Phase = EntryPhase.Idle;
        }
        if (!world.BetweenAreas) TerritoryChanged(world.Territory);
        if (Phase == EntryPhase.Failed) return 3;
        if (Phase is EntryPhase.Completed or EntryPhase.Cancelled)
        {
            var result = Phase == EntryPhase.Completed ? 2 : 4;
            Phase = EntryPhase.Idle;
            return result;
        }
        if (Busy) return 1;
        if (!pending || !canStart || !Ready(world) || world.Dead || !Ids.IsIsland(world.Territory)) return 0;
        pending = false; sessionTerritory = world.Territory; character = world.CharacterId;
        totalAt = clock();
        Enter(EntryPhase.Waiting, sessionTerritory == Ids.NorthTerritory ? "北岛入场：检查银铜宝箱" : "南岛入场：AutoCarrot 检查银铜宝箱");
        return 1;
    }

    public void Tick(WorldSnapshot world)
    {
        if (!Busy) return;
        var now = clock();
        try
        {
            if (now - heartbeat > 3000) { Cancel("撒娇罐联动连接中断，已释放控制"); Enabled = false; return; }
            if (world.Dead) { Cancel("角色倒地，已将控制交还撒娇罐处理返回"); return; }
            if ((!world.LoggedIn || world.CharacterId != character || world.Territory != sessionTerritory) && !world.BetweenAreas)
            { Cancel("角色离岛、断线或切换，进岛跑刀已停止"); return; }
            if (now - totalAt > 25 * 60_000) { Fail("进岛跑刀总时限已到，已停止"); return; }
            if (world.InventoryReady && world.FreeSlots <= 0) { Fail("背包已满，进岛跑刀停止"); return; }
            if (Phase is EntryPhase.Outer or EntryPhase.Inner) { TickRoute(world); return; }
            if (Phase is EntryPhase.TeleportOuter or EntryPhase.TeleportInner) { TickTeleport(world); return; }
            var result = Phase is EntryPhase.South or EntryPhase.SouthRoute or EntryPhase.Survey ? actions.CheckState : default;
            if (Phase == EntryPhase.South && result.RouteStarted)
                Enter(EntryPhase.SouthRoute, "南岛检查及辅助武士切换已完成，开始跑刀；等待整轮完成并亚返回");
            // The four-minute budget covers setup, not the whole 68-point sweep.
            // TreasureEngine owns movement/open/return timeouts; totalAt still
            // bounds the full session, including combat and manual pauses.
            if (Phase != EntryPhase.SouthRoute && now - phaseAt > 240_000)
            { Fail("进岛检查等待角色、技能或其他任务超时"); return; }
            if (!Ready(world)) return;
            switch (Phase)
            {
                case EntryPhase.Waiting:
                    if (actions.OtherRunning) { Status = "进岛检查：等待 AutoCarrot 当前任务结束"; return; }
                    if (!actions.BeginCheck(sessionTerritory == Ids.NorthTerritory))
                    { Fail("进岛宝箱检查未能启动：" + actions.CheckState.Status); return; }
                    Enter(sessionTerritory == Ids.NorthTerritory ? EntryPhase.Survey : EntryPhase.South, "正在检查入场宝箱");
                    break;
                case EntryPhase.South:
                case EntryPhase.SouthRoute:
                case EntryPhase.Survey:
                    Status = result.Status;
                    if (result.Running) return;
                    if (!result.Completed || result.Count is not { Valid: true } count)
                    { Fail("宝箱检查或跑刀未完成：" + result.Status); return; }
                    if (Phase != EntryPhase.Survey || !count.Full)
                    { Complete(Phase != EntryPhase.Survey ? result.Status : $"北岛{count}，未满箱，继续撒娇罐"); return; }
                    actions.PrepareNorth();
                    Enter(EntryPhase.TeleportOuter, $"北岛{count}，先传送腐坏的街道前跑外环");
                    break;
            }
        }
        catch (Exception ex) { Fail("进岛宝箱联动异常：" + (ex.InnerException ?? ex).Message); }
    }

    private void TickTeleport(WorldSnapshot world)
    {
        var outer = Phase == EntryPhase.TeleportOuter;
        var now = clock();
        if (now - phaseAt > 90_000) { Fail("未确认到达" + (outer ? "腐坏的街道前" : "妖火渔村") + "，未启动跑刀"); return; }
        actions.UpdateTeleport(world);
        if (!Ready(world) || world.Casting || world.MovementRestricted) return;
        if (Near(world.Position, outer ? OuterPosition : InnerPosition, 25) && !world.Casting && !actions.TeleportBusy)
        {
            if (!actions.StartRoute(outer)) { Fail("DailyRoutines 未接受" + (outer ? "外环" : "内环") + "跑刀任务"); return; }
            Enter(outer ? EntryPhase.Outer : EntryPhase.Inner, "DailyRoutines 正在跑北岛" + (outer ? "外环" : "内环"));
            previousPosition = world.Position;
            previousRemaining = int.MaxValue; lastProgress = now;
            return;
        }
        if (issued || now < nextAttempt || actions.TeleportBusy) return;
        if (++attempts > 3) { Fail("北岛水晶传送请求失败，已停止"); return; }
        issued = actions.Teleport(outer ? OuterCrystal : InnerCrystal, world);
        nextAttempt = now + 3000;
        // Accepted teleport requests are never resent blindly.
    }

    private void TickRoute(WorldSnapshot world)
    {
        var now = clock();
        var route = actions.RouteState;
        sawBusy |= route.Busy;
        var newReturnEvidence = !sawReturn && route.Remaining == 0 && (world.CastingActionId == Ids.DemiReturn || world.BetweenAreas);
        if (newReturnEvidence) sawReturn = true;
        if (route.Remaining != previousRemaining || Vector3.DistanceSquared(previousPosition, world.Position) > 4 ||
            newReturnEvidence)
        { lastProgress = now; previousPosition = world.Position; previousRemaining = route.Remaining; }
        if (now - phaseAt > 12 * 60_000 || now - lastProgress > 90_000)
        { Fail("DailyRoutines 跑刀长时间无进展，已停止并释放控制"); return; }
        if (route.Busy) return;
        if (!Ready(world)) return;
        // A cleared task queue alone may be a cancellation/timeout. Require the
        // entire route drained AND its real Demi Return back to the north camp.
        if (!sawBusy || !sawReturn || route.Remaining != 0 || route.RoutePoints != 0 || !Near(world.Position, NorthBase, 50))
        { Fail("DailyRoutines 跑刀中断，未确认整环完成和亚返回；已停止后续步骤"); return; }
        if (Phase == EntryPhase.Outer)
            Enter(EntryPhase.TeleportInner, "北岛外环已完成，传送妖火渔村后跑内环");
        else Complete("北岛外环、内环均已完成，恢复撒娇罐");
    }

    public void Fail(string reason) { Finish(EntryPhase.Failed, reason); }
    public void Cancel(string reason) { Finish(EntryPhase.Cancelled, reason); }
    private void Complete(string reason) { Finish(EntryPhase.Completed, reason); }
    private void Finish(EntryPhase phase, string reason)
    {
        try { actions.StopOwned(); }
        catch (Exception ex) { reason += "；释放控制异常：" + (ex.InnerException ?? ex).Message; phase = EntryPhase.Failed; }
        Enter(phase, reason);
    }
    private void Enter(EntryPhase phase, string message)
    {
        Phase = phase; Status = message; phaseAt = clock(); issued = sawBusy = sawReturn = false;
        attempts = 0; nextAttempt = 0; log("[撒娇罐联动] " + message);
    }
    private static bool Ready(WorldSnapshot world) => world.LoggedIn && world.CharacterId != 0 && !world.BetweenAreas &&
        !world.Busy && !world.InCombat && world.InventoryReady;
    private static bool Near(Vector3 a, Vector3 b, float distance) => Vector3.DistanceSquared(a, b) <= distance * distance;
}
