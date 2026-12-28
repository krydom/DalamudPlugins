using System.Numerics;
namespace AutoBeastmaster.Core;

internal interface IPathApi
{
    bool Ready
    {
        get;
    }
    bool Allowed
    {
        get;
    }
    bool Running
    {
        get;
    }
    bool Pending
    {
        get;
    }
    IReadOnlyList<Vector3> Waypoints { get; }
    Vector3? Floor(Vector3 p, float radius);
    Vector3? Near(Vector3 p, float radius, float vertical);
    Task<List<Vector3>> Find(Vector3 from, Vector3 to, bool fly, CancellationToken token);
    void Follow(List<Vector3> path, bool fly);
    void Stop();
}

internal enum NavState
{
    Moving, RetryOther, Halt
}
internal sealed partial class Navigator(IPathApi api, Func<World, bool>? jump = null, Action<string>? log = null,
    Func<World, bool>? mount = null)
{
    private CancellationTokenSource? cancel;
    private Task<List<Vector3>>? job;
    private string key = "";
    private uint zone;
    private bool owns, airborne, detour, jumped;
    private Vector3 last, requested, destination, endpoint, progressAt, obstacle;
    private float bestRemaining;
    private long movedAt, advancedAt, began, waiting, retryAt, pendingAt, clock;
    private int retries, escapes;
    private (Vector3 End, uint Zone, long Until)? late;
    public bool Settling => late.HasValue;
    public bool IsReady
    {
        get
        {
            try { return api.Ready; }
            catch { return false; }
        }
    }
    public string Detail { get; private set; } = "";
    private static bool Matches(IReadOnlyList<Vector3> points, Vector3 end) =>
        points.Count > 0 && Vector3.DistanceSquared(points[^1], end) < 1;

    // SimpleMove can replace a stuck Path.MoveTo with a pending async replan.
    // Path.Stop alone does not cancel that query. Only stop its matching result.
    public void PollStop(long now, uint area)
    {
        if (late is not { } pending)
            return;
        if (area != pending.Zone || now > pending.Until)
        {
            late = null;
            return;
        }
        try
        {
            if (api.Pending)
                return;
            late = null;
            if (api.Running && Matches(api.Waypoints, pending.End))
                api.Stop();
        }
        catch
        {
            late = null;
            throw;
        }
    }
    private void Release()
    {
        var token = cancel;
        var pending = job;
        job = null;
        cancel = null;
        if (token != null)
        {
            token.Cancel();
            if (pending != null)
                _ = pending.ContinueWith(t => { _ = t.Exception; token.Dispose(); },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            else
                token.Dispose();
        }
        pendingAt = 0;
        if (!owns)
            return;
        owns = false;
        bool running = api.Running;
        if (running && !Matches(api.Waypoints, endpoint))
            return;
        if (api.Pending)
            late = (endpoint, zone, clock + 10000);
        if (running)
            api.Stop();
    }
    public void Stop()
    {
        Release();
        key = "";
        zone = 0;
        waiting = retryAt = 0;
        retries = escapes = 0;
        jumped = detour = triedRide = triedLaunch = jumpOnFollow = false;
        transition = Transition.None;
        Detail = "";
    }
    private NavState Trouble(World w, string text)
    {
        Release();
        Detail = text;
        if (++retries >= 3)
            return GiveUp(text);
        retryAt = w.Now + 850;
        return NavState.Moving;
    }
    private NavState GiveUp(string reason)
    {
        Stop();
        Detail = $"{reason}，跳过当前路径";
        return NavState.RetryOther;
    }
    private NavState Conflict(string why)
    {
        Stop();
        Detail = why;
        return NavState.Halt;
    }
    private void Notify(string message)
    {
        Detail = message;
        log?.Invoke(message);
    }
    private static float Remaining(Vector3 at, IReadOnlyList<Vector3> path, bool fly)
    {
        float length = 0;
        for (int i = 0; i < path.Count; ++i)
        {
            length += fly ? Vector3.Distance(at, path[i]) : Site.Distance(at, path[i]);
            at = path[i];
        }
        return length;
    }
    private NavState Escape(World w, Order order, string reason)
    {
        Release();
        if (order.Verb == Verb.Land)
            return GiveUp(reason); // The landing controller will pick a different surface.
        // Alternate offsets are snapped to the mesh and pathfound independently.
        // Never move directly along a blind vector.
        var dir = order.Point - w.Position;
        dir.Y = 0;
        dir = dir.LengthSquared() > .01f ? Vector3.Normalize(dir) : Vector3.UnitZ;
        var side = new Vector3(-dir.Z, 0, dir.X);
        while (escapes < 2)
        {
            ++escapes;
            var candidate = w.Position + side * (escapes == 1 ? 3.8f : -5.2f) - dir * 1.8f;
            Vector3? offset = w.Flying ? candidate + Vector3.UnitY * 2 : api.Near(candidate, 1.8f, 2.5f);
            if (offset is not { } p || !float.IsFinite(p.LengthSquared()) ||
                Math.Abs(p.Y - w.Position.Y) > 2.6f || Site.Distance(p, w.Position) is < 2 or > 8)
                continue;
            Notify($"{reason} · 脱困 {escapes}/2 · 侧后方绕行");
            return Start(w, p, w.Flying, true);
        }
        return GiveUp("已尝试两侧绕行，仍无法前进");
    }
    private NavState Start(World w, Vector3 p, bool fly, bool offset)
    {
        detour = offset;
        airborne = fly;
        destination = p;
        began = w.Now;
        last = w.Position;
        cancel = new();
        job = api.Find(w.Position, p, airborne, cancel.Token);
        if (!detour)
            Detail = "计算路线";
        return NavState.Moving;
    }
    public NavState Move(World w, Order order)
    {
        clock = w.Now;
        bool landing = order.Verb == Verb.Land;
        if ((landing ? !w.Mounted || !w.Flying : order.Verb != Verb.Move) ||
            w.Loading || w.Duty || w.Dead || w.Job != 43 || w.Blocked || w.Busy || w.Casting)
            return Conflict("当前状态不允许移动");
        if (!api.Ready)
        {
            Release();
            Detail = "等待 vnavmesh 加载地图";
            if (waiting == 0)
                waiting = w.Now;
            return w.Now - waiting >= 90000 ? Conflict("vnavmesh 地图加载超时") : NavState.Moving;
        }
        waiting = 0;
        if (!api.Allowed)
            return Conflict("vnavmesh 已禁用移动");
        if (zone != w.Zone || key != order.Key)
        {
            Stop();
            zone = w.Zone;
            key = order.Key;
            requested = order.Point;
        }
        PollStop(w.Now, w.Zone);
        if (Settling)
        {
            Detail = "等待上条路径结束";
            return NavState.Moving;
        }
        if (api.Pending)
        {
            if (!owns)
                return Conflict("已有其他导航任务，已让出控制");
            if (pendingAt == 0)
                pendingAt = w.Now;
            Detail = "等待 vnavmesh 重算，核对路线终点";
            return w.Now - pendingAt > 5000 ? Conflict("vnavmesh 重算超时") : NavState.Moving;
        }
        pendingAt = 0;
        var points = api.Running ? api.Waypoints : null;
        if (points != null && (!owns || !Matches(points, endpoint)))
            return Conflict("其他导航已接管路线，已让出控制");
        if (w.Now < retryAt)
            return NavState.Moving;
        if (transition != Transition.None && AdvanceTransition(w, order) is { } transit)
            return transit;
        if (!landing && (owns || job != null) && airborne != w.Flying)
        {
            Release();
            detour = false;
        }
        if (owns)
        {
            float toEnd = airborne ? Vector3.Distance(w.Position, endpoint) : Site.Distance(w.Position, endpoint);
            if (detour && (toEnd < 1.3f || points == null && toEnd < 2))
            {
                Release();
                detour = false;
                Notify("已绕开障碍，恢复原路线");
            }
            else if (!detour && order.Target != 0 && (points == null || points.Count <= 1) &&
                Vector3.DistanceSquared(w.Position, endpoint) < 2.25f && Vector3.DistanceSquared(requested, order.Point) > 4)
            {
                // Finish the old approach first. A running enemy must not reset
                // the stall clock every time it changes position.
                Release();
            }
            else if (landing && points == null)
                return GiveUp("未抵达预定落点");
            else
            {
                if ((airborne ? Vector3.Distance(w.Position, last) : Site.Distance(w.Position, last)) > .8f)
                {
                    last = w.Position;
                    movedAt = w.Now;
                }
                if (!detour && jumped && Site.Distance(obstacle, w.Position) > 9)
                {
                    jumped = triedRide = triedLaunch = false;
                    escapes = 0;
                }
                if (points != null)
                {
                    float remaining = Remaining(w.Position, points, airborne);
                    if (remaining + 1 < bestRemaining || Vector3.DistanceSquared(w.Position, progressAt) > 64)
                    {
                        bestRemaining = remaining;
                        advancedAt = w.Now;
                        progressAt = w.Position;
                    }
                }
                // A finished or momentarily missing path isn't evidence of a stall.
                // Give the runner time to notice arrival, combat range or a new goal.
                bool stuck = w.Now - movedAt >= 2800 ||
                    (w.Now - advancedAt >= 8000 && Vector3.DistanceSquared(w.Position, progressAt) <= 64);
                if (stuck)
                    return Recover(w, order);
                Detail = points == null ? "确认是否抵达" : detour ? $"脱困绕行 {escapes}/2" : airborne ? "飞行" : "地面移动";
                return NavState.Moving;
            }
        }
        NavState Unreachable(string reason) => landing ? GiveUp(reason) : Trouble(w, reason);
        if (job != null)
        {
            if (!job.IsCompleted)
            {
                if (w.Now - began >= (detour ? 4000 : 26000))
                    return detour ? Escape(w, order, "绕行路线超时") : Trouble(w, "路径计算超时");
                return NavState.Moving;
            }
            if (!job.IsCompletedSuccessfully)
                return detour ? Escape(w, order, "绕行不可达") : Unreachable("未计算出路径");
            var path = job.Result;
            job = null;
            cancel?.Dispose();
            cancel = null;
            if (path == null || path.Count == 0 || path.Any(v => !float.IsFinite(v.LengthSquared())) ||
                (landing && Vector3.Distance(path[^1], destination) > 1.4f) ||
                Site.Distance(path[^1], destination) > (detour ? 1.6f : 3) ||
                detour && (Remaining(w.Position, path, airborne) > 14 ||
                    path.Any(p => Math.Abs(p.Y - w.Position.Y) > 3.5f)))
                return detour ? Escape(w, order, "绕行跨度过大") : Unreachable("终点不可达");
            if (Vector3.DistanceSquared(last, w.Position) > 225)
                return Trouble(w, "寻路起点已改变");
            endpoint = path[^1];
            progressAt = last = w.Position;
            began = advancedAt = movedAt = w.Now;
            bestRemaining = Remaining(last, path, airborne);
            owns = true;
            api.Follow(path, airborne);
            if (jumpOnFollow)
            {
                jumpOnFollow = false;
                if (w.Mounted && !w.Combat && !w.Flying && !w.CanFly && order.RescueFly && jump?.Invoke(w) == true)
                    Notify("骑乘脱困 · 沿地面路线跳跃");
            }
            Detail = detour ? $"脱困绕行 {escapes}/2" : airborne ? "飞行" : "地面移动";
            return NavState.Moving;
        }
        requested = order.Point;
        // Never snap an already checked landing surface to a different floor.
        if (landing)
            return Start(w, requested, true, false);
        if (order.Fly && w.Mounted && !w.Flying && !w.Combat && !triedLaunch && w.CanFly && jump != null)
            return BeginLaunch(w, false);
        float r = 2.5f + retries * 2.4f;
        Vector3? dest = order.Project
            ? api.Floor(new(requested.X, 1024, requested.Z), r) ?? api.Near(requested, r, 1024)
            : api.Near(requested, r, 8 + retries * 5) ?? api.Floor(requested + Vector3.UnitY * 5, r);
        if (dest is not { } p || !float.IsFinite(p.LengthSquared()) ||
            Site.Distance(requested, p) > (order.Target == 0 ? 10 : 5))
            return Trouble(w, "未找到落脚点");
        if (w.Flying)
            p.Y += 1.2f;
        return Start(w, p, w.Flying, false);
    }
}
