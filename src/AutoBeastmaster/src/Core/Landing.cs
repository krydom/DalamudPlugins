using System.Numerics;
namespace AutoBeastmaster.Core;

// A landing can outlive one runner decision. A detour may leave the original
// arrival radius, and an accepted dismount may leave the player still flying.
internal sealed class Landing(World start, Order request, Navigator nav, IPathApi api,
    Func<World, bool> dismount, Action<string> log, bool allowMovement = true)
{
    private const int MaxSpots = 5;
    private static readonly Vector3[] Sides = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ];
    private static readonly int[] Directions = [0, 4, 2, 6, 1, 5, 3, 7];
    private readonly List<Vector3> tried = [];
    private Vector3? spot;
    private long flightAt, settledAt, nextTry, groundedAt;
    private int probe;
    private bool approaching, retry;
    public string Detail { get; private set; } = "";

    public bool Applies(World w, Order a) => w.Mounted && !w.Loading && w.Zone == start.Zone && w.Owner == start.Owner &&
        (((a.Verb is Verb.Land or Verb.Move) && a.Key == request.Key && a.Target == request.Target) ||
         (a.Verb == Verb.Wait && (w.Busy || w.Casting)));

    // PointOnFloor excludes unlandable polygons. A narrow probe and four
    // supporting points avoid snapping across a cliff or down under a bridge.
    private Vector3? Floor(Vector3 p, float height)
    {
        var result = api.Floor(p + Vector3.UnitY * height, .45f);
        return result is { } f && float.IsFinite(f.LengthSquared()) && Site.Distance(p, f) <= .55f ? f : null;
    }
    private Vector3? NextSpot(Vector3 current)
    {
        var center = request.Point;
        if (request.Project)
            center.Y = start.Position.Y;
        // Search the center, then eight directions on each wider ring.
        for (; probe < 25; ++probe)
        {
            // Alternate opposing directions before spending more attempts on the same bank.
            float angle = probe == 0 ? 0 : Directions[(probe - 1) % 8] * MathF.PI / 4;
            float radius = probe == 0 ? 0 : probe <= 8 ? 4 : probe <= 16 ? 8 : 13;
            var p = center + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * radius;
            if (Floor(p, 5) is not { } floor || (!request.Project && Math.Abs(floor.Y - center.Y) > 5) ||
                (Site.Distance(current, floor) < 2 && Math.Abs(current.Y - floor.Y - 1.2f) < 1.6f) ||
                start.Position.Y - floor.Y > 90 || tried.Any(t => Site.Distance(t, floor) < 2.5f) ||
                Sides.Any(d => Floor(floor + d, 1.2f) is not { } edge || Math.Abs(edge.Y - floor.Y) > .8f))
                continue;
            ++probe;
            return floor;
        }
        return null;
    }
    private NavState Finish(string why, bool skip = false)
    {
        nav.Stop();
        Detail = why;
        return skip && request.Key.Length > 0 ? NavState.RetryOther : NavState.Halt;
    }
    private NavState Relocate(World w, string why)
    {
        nav.Stop();
        if (!allowMovement)
            return Finish("请在可降落处使用科纳格壶");
        retry = true;
        if (!api.Ready || nav.Settling)
        {
            Detail = "等待导航就绪后查找落点";
            return NavState.Moving;
        }
        if (tried.Count >= MaxSpots || NextSpot(w.Position) is not { } floor)
            return Finish("附近未找到可用落点", true);
        retry = false;
        tried.Add(floor);
        spot = floor;
        flightAt = w.Now;
        settledAt = nextTry = 0;
        approaching = true;
        Detail = $"{why} · 改飞附近落点 {tried.Count}/{MaxSpots}";
        log(Detail);
        return Approach(w, floor);
    }
    private NavState Approach(World w, Vector3 floor)
    {
        var move = new Order(Verb.Land, "靠近落点", Point: floor + Vector3.UnitY * 1.2f, Key: $"land-{tried.Count}");
        var state = nav.Move(w, move);
        Detail = $"靠近落点 {tried.Count}/{MaxSpots} · {nav.Detail}";
        if (state != NavState.RetryOther)
            return state;
        retry = true;
        return NavState.Moving;
    }
    private bool CanLand(World w)
    {
        if (w.AirGround is not { } floor || !float.IsFinite(floor.LengthSquared()) ||
            Site.Distance(w.Position, floor) > 1.5f || w.Position.Y - floor.Y is < -0.5f or > 4)
            return false;
        return spot is { } chosen ? Site.Distance(floor, chosen) <= 2 && Math.Abs(floor.Y - chosen.Y) <= 1.6f :
            request.Project || Math.Abs(floor.Y - request.Point.Y) <= 5;
    }
    public NavState Tick(World w)
    {
        if (!w.Mounted || w.Job != 43 || w.Loading || w.Dead || w.Blocked || w.Busy || w.Casting ||
            w.Duty || w.Owner != start.Owner || w.Zone != start.Zone)
            return Finish("角色状态改变，已取消降落");
        if (w.Flying)
        {
            if (w.AirProbeMissing)
                return Finish("客户端降落检测不可用，请检查卫月版本");
            if (w.Now - start.Now >= 26000)
                return Finish("尝试多个落点仍无法降落", true);
            if (retry)
                return Relocate(w, "上个落点不可达");
            if (approaching && spot is { } p)
            {
                if (Site.Distance(w.Position, p) > 1.25f || Math.Abs(w.Position.Y - p.Y - 1.2f) > 1.6f)
                    return w.Now - flightAt >= 6000 ? Relocate(w, "落点不可达") : Approach(w, p);
                approaching = false;
            }
        }
        else if (groundedAt == 0)
        {
            groundedAt = w.Now;
            nextTry = 0;
        }
        nav.Stop();
        if (nav.Settling)
        {
            Detail = "等待先前的寻路结束";
            return NavState.Moving;
        }
        if (allowMovement && (api.Pending || api.Running))
            return Finish("其他导航已接管路线，已取消降落");
        if (settledAt == 0)
            settledAt = w.Now;
        if (w.Flying && w.Now - settledAt < 320)
        {
            Detail = "确认脚下落点";
            return NavState.Moving;
        }
        if (w.Now < nextTry)
            return NavState.Moving;
        if (w.Flying && (!CanLand(w) || w.Now - settledAt >= 2500))
            return Relocate(w, "当前位置无法降落");
        if (!w.Flying && w.Now - groundedAt >= 8000)
            return Finish("已在地面，仍无法下坐骑，请检查角色状态");
        bool sent = dismount(w);
        nextTry = w.Now + (sent ? 1100 : 500);
        Detail = sent ? "已请求下坐骑，等待角色状态确认" : "等待下坐骑动作就绪";
        return NavState.Moving;
    }
}
