using System.Numerics;

namespace AutoCarrot.Core;

// The native RaycastHit.Normal is not populated for every collider. Like DR's
// RaycastHelper, use a successful ray's hit point, not an optional normal.
internal delegate bool GroundRaycast(Vector3 origin, float distance, out Vector3 point);

internal sealed class GroundSurfaceProbe
{
    private float? lastHeight;
    public string? Error { get; private set; }
    public void Reset() { lastHeight = null; Error = null; }

    public bool TrySurface(Vector3 position, GroundRaycast raycast, out Vector3 surface)
    {
        surface = default; Error = null;
        if (!float.IsFinite(position.LengthSquared()))
        { Error = "探测坐标无效"; return false; }

        // Start near the player / last verified surface first. A ray from
        // Y=1024 alone can select an overhead roof instead of the current floor.
        var referenceHeight = position.Y > UndergroundMotion.Depth + 1 ? position.Y : lastHeight;
        string? nearError = null;
        if (referenceHeight is { } height)
        {
            var origin = new Vector3(position.X, height + 2, position.Z);
            if (TryDown(origin, 32, raycast, out surface, out nearError)) return Remember(surface);
        }

        var upperOrigin = new Vector3(position.X, 1024, position.Z);
        if (TryDown(upperOrigin, 1100, raycast, out surface, out var upperError)) return Remember(surface);
        Error = $"位置 {position}；近处探测：{nearError ?? "无参考高度"}；高空探测：{upperError}";
        return false;
    }

    private bool Remember(Vector3 surface)
    { lastHeight = surface.Y; return true; }

    private static bool TryDown(Vector3 origin, float distance, GroundRaycast raycast,
        out Vector3 surface, out string? error)
    {
        surface = default;
        if (!raycast(origin, distance, out var hit)) { error = "射线未命中"; return false; }
        if (!float.IsFinite(hit.LengthSquared()) || hit.Y <= UndergroundMotion.Depth + 1 ||
            hit.Y > origin.Y + .1f || origin.Y - hit.Y > distance + .1f ||
            UndergroundMotion.HorizontalDistance(origin, hit) > .1f)
        { error = $"返回位置无效 {hit}"; return false; }
        // Preserve X/Z exactly; recovery is strictly vertical.
        surface = new(origin.X, hit.Y + .1f, origin.Z);
        error = null; return true;
    }
}
