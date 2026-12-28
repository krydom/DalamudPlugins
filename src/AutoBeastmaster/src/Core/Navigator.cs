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
    Vector3? End
    {
        get;
    }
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
internal sealed class Navigator(IPathApi api)
{
    private CancellationTokenSource? cancel;
    private Task<List<Vector3>>? job;
    private string key = "";
    private uint zone;
    private bool owns, airborne;
    private Vector3 last, requested, endpoint;
    private long progress, began, waiting, retryAt;
    private int retries;
    private bool Mine => api.End is { } tip && Vector3.DistanceSquared(tip, endpoint) < 1.0f;
    public bool IsReady
    {
        get
        {
            try
            {
                return api.Ready;
            }
            catch { return false; }
        }
    }
    public string Detail { get; private set; } = "";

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
        if (!owns)
            return;
        owns = false;
        if (api.Running && Mine)
            api.Stop();
    }
    public void Stop()
    {
        key = "";
        zone = 0;
        waiting = 0;
        retries = 0;
        retryAt = 0;
        Detail = "";
        Release();
    }
    private NavState Trouble(World w, string text)
    {
        Release();
        Detail = text;
        if (++retries >= 3)
        {
            key = "";
            return NavState.RetryOther;
        }
        retryAt = w.Now + 850;
        return NavState.Moving;
    }
    private NavState Conflict(string why)
    {
        Stop();
        Detail = why;
        return NavState.Halt;
    }
    public NavState Move(World w, Order order)
    {
        if (order.Verb != Verb.Move || w.Loading || w.Duty || w.Dead || w.Job != 43)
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
        if (api.Pending || (api.Running && (!owns || !Mine)))
            return Conflict("已有其他导航任务，已让出控制");
        if (zone != w.Zone || key != order.Key)
        {
            Stop();
            zone = w.Zone;
            key = order.Key;
            requested = order.Point;
        }
        if (w.Now < retryAt)
            return NavState.Moving;
        if (owns)
        {
            if (!api.Running)
                return Trouble(w, "路径结束但未到达");
            if (Vector3.DistanceSquared(w.Position, last) > 2.25f)
            {
                last = w.Position;
                progress = w.Now;
            }
            if (w.Now - progress > 9000 || w.Now - began > 165000)
                return Trouble(w, "移动停滞，重新寻路");
            if (order.Target != 0 && w.Now - began > 1500 && Vector3.DistanceSquared(requested, order.Point) > 36)
                Release();
            else
            {
                Detail = airborne ? "飞行" : "地面移动";
                return NavState.Moving;
            }
        }
        if (job != null)
        {
            if (!job.IsCompleted)
            {
                if (w.Now - began >= 26000)
                    return Trouble(w, "路径计算超时");
                return NavState.Moving;
            }
            if (!job.IsCompletedSuccessfully)
                return Trouble(w, "未计算出路径");
            var path = job.Result;
            job = null;
            cancel?.Dispose();
            cancel = null;
            if (path == null || path.Count == 0 || path.Any(v => !float.IsFinite(v.LengthSquared())) ||
                Site.Distance(path[^1], requested) > (order.Target == 0 ? 15 : 5))
                return Trouble(w, "终点不可达");
            if (Vector3.DistanceSquared(last, w.Position) > 225)
                return Trouble(w, "寻路起点已改变");
            endpoint = path[^1];
            last = w.Position;
            progress = w.Now;
            owns = true;
            api.Follow(path, airborne);
            Detail = airborne ? "飞行" : "地面移动";
            return NavState.Moving;
        }
        requested = order.Point;
        float r = 2.5f + retries * 2.4f;
        // Map records contain X/Z only. Don't treat a zero Y as terrain height.
        Vector3? dest = order.Project
            ? api.Floor(new(requested.X, 1024, requested.Z), r) ?? api.Near(requested, r, 1024)
            : api.Near(requested, r, 8 + retries * 5) ?? api.Floor(requested + Vector3.UnitY * 5, r);
        if (dest is not { } p || !float.IsFinite(p.LengthSquared()))
            return Trouble(w, "未找到落脚点");
        airborne = w.Flying || (order.Fly && w.Mounted && retries < 2);
        if (airborne)
            p.Y += 1.2f;
        began = w.Now;
        last = w.Position;
        cancel = new();
        job = api.Find(w.Position, p, airborne, cancel.Token);
        Detail = "计算路线";
        return NavState.Moving;
    }
}
