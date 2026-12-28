using System.Numerics;

namespace AutoCarrot.Core;

internal readonly record struct MovementFrame(uint Index, float Seconds);

internal interface IUndergroundRuntime
{
    bool Ready { get; }
    bool Available { get; }
    Vector3 Position { get; }
    bool Mounted { get; }
    MovementFrame Frame { get; }
    bool CanRestore => Ready;
    string? SurfaceError => null;
    void Acquire();
    bool TrySurface(Vector3 position, out Vector3 surface);
    bool TryLandingSurface(Vector3 position, out LandingSurface surface);
    bool LandingPathClear(Vector3 from, Vector3 to);
    string LandingState => "";
    void Move(Vector3 position);
    void Release(Vector3? recoverySurface);
    void PlaceOnGround(Vector3 position);
}

internal static class UndergroundMotion
{
    public const float Depth = -20f; // Daily Routines South Horn route altitude.
    public const float FootSpeed = 12f;
    public const float MountedSpeed = 24f;
    public const float MaxFrameSeconds = .1f;
    public static float HorizontalDistance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
    public static Vector3 Step(Vector3 current, Vector3 target, bool mounted, float seconds)
    {
        if (!float.IsFinite(current.LengthSquared()) || !float.IsFinite(target.LengthSquared()))
            throw new ArgumentException("移动坐标无效");
        if (!float.IsFinite(seconds) || seconds < 0)
            throw new ArgumentOutOfRangeException(nameof(seconds), "游戏帧时间无效，停止移动");
        if (seconds == 0) return current;
        var distance = HorizontalDistance(current, target);
        // Use DR's speed * game FrameDeltaTime, capped for hitches. Never
        // accumulate wall-clock time or snap a short distance beyond this budget.
        var step = (mounted ? MountedSpeed : FootSpeed) * Math.Min(seconds, MaxFrameSeconds);
        if (distance <= step) return target;
        var t = step / distance;
        return new(current.X + (target.X - current.X) * t, Depth, current.Z + (target.Z - current.Z) * t);
    }
}

internal sealed class UndergroundNavigation(IUndergroundRuntime runtime) : INavigation, IDisposable
{
    private Vector3? destination, recoverySurface;
    private Vector3? landingDestination, landingTarget;
    private readonly List<Vector3> landingTried = [];
    private bool acquired;
    private bool holding;
    // Preserve across route changes, pause and reacquisition: none of those
    // may grant a second horizontal movement budget in the same game frame.
    private uint? lastFrame;
    public bool IsReady => runtime.Ready;
    public bool IsAvailable => runtime.Available;
    public bool IsBusy => destination.HasValue || IsRecoveringLanding;
    public bool IsRecoveringLanding => landingDestination.HasValue;
    public bool UsesUnderground => true;
    public string? Error { get; private set; }
    public Vector3 SurveyDestination(Vector3 point) => new(point.X, UndergroundMotion.Depth, point.Z);
    public void MoveTo(Vector3 from, Vector3 target)
    {
        holding = false;
        CancelLandingRecovery();
        destination = null; Error = null;
        try
        {
            if (!float.IsFinite(from.LengthSquared()) || !float.IsFinite(target.LengthSquared()))
                throw new ArgumentException("移动坐标无效");
            if (!runtime.Ready) throw new InvalidOperationException("DR 遁地接口已不可用");
            if (!acquired)
            {
                if (!runtime.Available) throw new InvalidOperationException("DR 移动控制正被占用");
                // The player's actual starting position is a known surface
                // position when above the tunnel. Never require a ray to move.
                recoverySurface = from.Y > UndergroundMotion.Depth + 1 ? from : null;
                // Acquire is transactional: runtime must undo a partial failure.
                runtime.Acquire(); acquired = true;
            }
            destination = target;
        }
        catch (Exception ex) { Error = ex.Message; }
    }
    public void Update()
    {
        if (IsRecoveringLanding) { UpdateLandingRecovery(); return; }
        if (!acquired || destination is not { } target) return;
        try
        {
            if (!runtime.Ready) throw new InvalidOperationException("DR 遁地接口已不可用");
            var frame = runtime.Frame;
            if (lastFrame == frame.Index) return;
            lastFrame = frame.Index;
            var current = runtime.Position;
            var next = UndergroundMotion.Step(current, target, runtime.Mounted, frame.Seconds);
            // DR's underground route uses TPSmooth directly. Collision rays
            // (which can miss underground) are not a condition for any step.
            if (next != current || holding && frame.Seconds > 0) runtime.Move(next);
            if (next == target && !holding)
            {
                destination = null;
                if (target.Y > UndergroundMotion.Depth + 1) Release(false);
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            destination = null;
            Release(true);
        }
    }
    public void Stop()
    {
        holding = false;
        CancelLandingRecovery();
        destination = null; Error = null;
        // Survey dwell and switching to a nearby carrot must retain the
        // underground lease; otherwise gravity runs before the next step.
        if (acquired && runtime.Position.Y > UndergroundMotion.Depth + 1) Release(false);
    }
    public void StopForReturn()
    {
        Stop();
        // Keep an existing underground lease through dismount and casting.
        // A discovery on foot at the surface must never start a new dive.
        if (!acquired) return;
        destination = runtime.Position;
        holding = true;
    }
    public void EndSession(bool restoreSurface = true)
    {
        holding = false;
        CancelLandingRecovery();
        destination = null;
        Release(restoreSurface);
    }
    public void HoldPosition(Vector3 position)
    {
        MoveTo(position, position);
        holding = Error == null;
    }
    public bool TryGetInteractionDestination(Vector3 target, out Vector3 destination, out string detail)
    {
        destination = target; detail = "";
        if (!LandingRecovery.NeedsAlternateSurface(target)) return true;
        try
        {
            if (!runtime.Ready || !runtime.Available) { detail = "DR 接口尚未就绪或已被占用"; return false; }
            foreach (var candidate in LandingRecovery.SurfaceCandidates(target))
            {
                if (!LandingRecovery.TryFloor(candidate, runtime.TryLandingSurface, out var floor, verifyFootprint: true) ||
                    !LandingRecovery.TryPosition(target, target, candidate, floor, out var landing) ||
                    !runtime.LandingPathClear(landing, landing)) continue;
                destination = landing;
                detail = $"问题点改用旁侧地面：目标 {target}，落脚点 {landing}；已检查脚下支撑和站立空间";
                return true;
            }
            detail = $"问题点附近未找到可靠落脚点，未向中心上浮；目标 {target}";
            return false;
        }
        catch (Exception ex) { detail = $"问题点落脚位置查询失败：{ex.Message}"; return false; }
    }
    public bool TryRecoverLanding(Vector3 target, out string detail)
    {
        detail = "当前位置不满足落地恢复条件";
        if (acquired || !runtime.Ready || !runtime.CanRestore || !runtime.Available || runtime.Mounted ||
            !(landingTarget == target ? LandingRecovery.IsWithinRecoveryArea(runtime.Position, target) :
                LandingRecovery.IsNearTarget(runtime.Position, target))) return false;
        try
        {
            var position = runtime.Position;
            Error = null;
            if (landingTarget != target)
            {
                CancelLandingRecovery();
                // This is already a failed landing, including a preselected
                // side surface. Do not select it again on a later attempt.
                landingTried.Add(position);
            }
            landingTarget = target;
            var state = runtime.LandingState;
            var missed = 0; var invalid = 0; var blocked = 0;
            foreach (var candidate in LandingRecovery.Candidates(position, target, landingTried))
            {
                if (!LandingRecovery.TryFloor(candidate, runtime.TryLandingSurface, out var surface,
                        verifyFootprint: LandingRecovery.NeedsAlternateSurface(target))) { missed++; continue; }
                if (!LandingRecovery.TryPosition(position, target, candidate, surface, out var corrected)) { invalid++; continue; }
                if (!runtime.LandingPathClear(position, corrected)) { blocked++; continue; }
                landingTried.Add(corrected);
                landingDestination = corrected;
                detail = $"由 {position} 移至附近落脚点 {corrected}，按步行帧速移动后等待落地；{state}";
                return true;
            }
            detail = $"未找到新的可用落脚点：射线未命中 {missed}，地面不合适 {invalid}，通路受阻 {blocked}；{state}";
            return false;
        }
        catch (Exception ex) { detail = $"落地恢复失败：{ex.Message}"; return false; }
    }
    public void CancelLandingRecovery()
    {
        if (landingTarget.HasValue) Error = null;
        landingDestination = landingTarget = null; landingTried.Clear();
    }

    private void UpdateLandingRecovery()
    {
        try
        {
            if (acquired || !runtime.Ready || !runtime.CanRestore || !runtime.Available || runtime.Mounted ||
                landingTarget is not { } target || !LandingRecovery.IsWithinRecoveryArea(runtime.Position, target))
                throw new InvalidOperationException("附近落地恢复的角色状态已改变");
            var frame = runtime.Frame;
            if (lastFrame == frame.Index) return;
            lastFrame = frame.Index;
            var current = runtime.Position;
            var next = LandingRecovery.Step(current, landingDestination!.Value, frame.Seconds);
            if (next == current) return;
            // Recheck the floor and clearance for every short step, leaving
            // normal collision/input/packet handling enabled throughout.
            if (!LandingRecovery.TryFloor(next, runtime.TryLandingSurface, out var surface,
                    verifyFootprint: LandingRecovery.NeedsAlternateSurface(target)) ||
                !LandingRecovery.TryPosition(current, target, next, surface, out var corrected, allowApproachFromOutside: true) ||
                !runtime.LandingPathClear(current, corrected))
                throw new InvalidOperationException("附近落脚点的地面或通路已失效");
            runtime.PlaceOnGround(corrected);
            if (UndergroundMotion.HorizontalDistance(runtime.Position, landingDestination.Value) <= .05f)
                landingDestination = null;
        }
        catch (Exception ex) { landingDestination = null; Error = ex.Message; }
    }
    private void Release(bool restore)
    {
        if (!acquired) return;
        try
        {
            Vector3? surface = null;
            // A ray is useful only when trying to surface on stop. A miss
            // cannot prevent releasing the collision/input/packet controls.
            if (restore && runtime.CanRestore && runtime.Position.Y <= UndergroundMotion.Depth + 1)
            {
                var position = runtime.Position;
                try
                {
                    if (runtime.TrySurface(position, out var hit) && IsLocalSurface(position, hit)) surface = hit;
                }
                catch { /* Best-effort recovery must not prevent cleanup. */ }
                if (surface == null && recoverySurface is { } known && IsLocalSurface(position, known)) surface = known;
            }
            runtime.Release(surface);
        }
        finally { acquired = false; recoverySurface = null; }
    }
    private static bool IsLocalSurface(Vector3 current, Vector3 surface) =>
        float.IsFinite(surface.LengthSquared()) && surface.Y > UndergroundMotion.Depth + 1 &&
        UndergroundMotion.HorizontalDistance(current, surface) <= .1f;
    public void Dispose() => EndSession();
}

internal sealed class PreferredNavigation : INavigation
{
    private readonly INavigation underground, ground;
    private INavigation current;
    public PreferredNavigation(INavigation underground, INavigation ground)
    { this.underground = underground; this.ground = ground; current = ground; }
    public string Description { get; private set; } = "待开始时选择移动方式";
    public void Configure(bool preferUnderground, string unavailableReason)
    {
        current.EndSession();
        current = preferUnderground && underground.IsReady ? underground : ground;
        Description = current.UsesUnderground ? "DR 遁地跑刀" :
            preferUnderground ? $"地面寻路（遁地不可用：{unavailableReason}）" : "vnavmesh 地面寻路";
    }
    public bool IsReady => current.IsReady;
    public bool IsBusy => current.IsBusy;
    public bool IsAvailable => current.IsAvailable && (!current.UsesUnderground || !ground.IsReady || ground.IsAvailable);
    public bool UsesUnderground => current.UsesUnderground;
    public bool IsRecoveringLanding => current.IsRecoveringLanding;
    public bool TryGetInteractionDestination(Vector3 target, out Vector3 destination, out string detail) =>
        current.TryGetInteractionDestination(target, out destination, out detail);
    public void CancelLandingRecovery() => current.CancelLandingRecovery();
    public string? Error => current.Error;
    public Vector3 SurveyDestination(Vector3 point) => current.SurveyDestination(point);
    public void MoveTo(Vector3 from, Vector3 destination) => current.MoveTo(from, destination);
    public void Update() => current.Update();
    public void Stop() => current.Stop();
    public void StopForReturn() => current.StopForReturn();
    public void EndSession(bool restoreSurface = true) => current.EndSession(restoreSurface);
    public void HoldPosition(Vector3 position) => current.HoldPosition(position);
    public bool TryRecoverLanding(Vector3 target, out string detail) => current.TryRecoverLanding(target, out detail);
}
