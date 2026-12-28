using System.Numerics;

namespace AutoCarrot.Core;

internal readonly record struct LandingSurface(Vector3 Position, Vector3 Normal);
internal delegate bool LandingRaycast(Vector3 position, out LandingSurface surface);

internal static class LandingRecovery
{
    // Repeated Jumping failures at this live-object coordinate on Nov 8/16.
    // Its center and the two eastern recovery positions have already failed.
    private static readonly Vector3 ReportedPoint = new(-400.528f, 2.999999f, -518.3032f);
    public static bool NeedsAlternateSurface(Vector3 target) => Vector3.DistanceSquared(target, ReportedPoint) <= .25f;
    public static bool IsWithinRecoveryArea(Vector3 position, Vector3 target) =>
        float.IsFinite(position.LengthSquared()) && float.IsFinite(target.LengthSquared()) &&
        UndergroundMotion.HorizontalDistance(position, target) <= 3.5f && Math.Abs(position.Y - target.Y) <= 3;
    public static bool IsNearTarget(Vector3 position, Vector3 target) =>
        float.IsFinite(position.LengthSquared()) && float.IsFinite(target.LengthSquared()) &&
        UndergroundMotion.HorizontalDistance(position, target) <= 2 && Math.Abs(position.Y - target.Y) <= 3;

    public static IEnumerable<Vector3> SurfaceCandidates(Vector3 target) =>
        (NeedsAlternateSurface(target) ? new[] { 4, 3, 5, 2, 6 } : Enumerable.Range(0, 8))
            .Select(i => target + new Vector3(MathF.Cos(i * MathF.PI / 4), 0, MathF.Sin(i * MathF.PI / 4)) * 1.25f);

    public static IEnumerable<Vector3> Candidates(Vector3 position, Vector3 target, IReadOnlyList<Vector3> tried) =>
        SurfaceCandidates(target)
            .Where(p => UndergroundMotion.HorizontalDistance(position, p) >= .5f &&
                        tried.All(previous => UndergroundMotion.HorizontalDistance(previous, p) >= .75f))
            .OrderBy(p => UndergroundMotion.HorizontalDistance(position, p));

    public static bool TryFloor(Vector3 probe, LandingRaycast raycast, out LandingSurface surface, bool verifyFootprint = false)
    {
        if (!raycast(probe, out surface) || !ValidHit(probe, surface)) return false;
        if (surface.Normal.LengthSquared() >= .01f && !verifyFootprint) return true;
        if (surface.Normal.LengthSquared() >= .01f && Vector3.Normalize(surface.Normal).Y < .7f) return false;
        // Some game collider types leave Normal empty. Verify neighboring
        // downward hits instead of reintroducing the old normal-only failure.
        Vector3[] offsets = [new(.25f, 0, 0), new(-.25f, 0, 0), new(0, 0, .25f), new(0, 0, -.25f)];
        var heights = new float[4];
        for (var i = 0; i < offsets.Length; i++)
        {
            var adjacent = probe + offsets[i];
            if (!raycast(adjacent, out var hit) || !ValidHit(adjacent, hit) ||
                Math.Abs(hit.Position.Y - surface.Position.Y) > .25f ||
                (hit.Normal.LengthSquared() >= .01f && Vector3.Normalize(hit.Normal).Y < .7f)) return false;
            heights[i] = hit.Position.Y;
        }
        surface = surface with { Normal = Vector3.Normalize(new(-(heights[0] - heights[1]) / .5f, 1, -(heights[2] - heights[3]) / .5f)) };
        return true;
    }

    private static bool ValidHit(Vector3 probe, LandingSurface surface) =>
        float.IsFinite(surface.Position.LengthSquared()) && float.IsFinite(surface.Normal.LengthSquared()) &&
        UndergroundMotion.HorizontalDistance(probe, surface.Position) <= .1f && Math.Abs(probe.Y - surface.Position.Y) <= 2.01f;

    public static bool TryPosition(Vector3 position, Vector3 target, Vector3 probe, LandingSurface hit, out Vector3 corrected,
        bool allowApproachFromOutside = false)
    {
        corrected = default;
        var surface = hit.Position;
        if (!IsWithinRecoveryArea(position, target) || !float.IsFinite(surface.LengthSquared()) ||
            !float.IsFinite(hit.Normal.LengthSquared()) || hit.Normal.LengthSquared() < .01f ||
            Vector3.Normalize(hit.Normal).Y < .7f ||
            UndergroundMotion.HorizontalDistance(probe, surface) > .1f ||
            surface.Y <= UndergroundMotion.Depth + 1 || Math.Abs(surface.Y - target.Y) > 1f)
            return false;
        // A downward hit with an upward normal is required here: the nearest
        // vertical hit used for emergency surfacing can also be a ceiling.
        corrected = new(probe.X, surface.Y + .25f, probe.Z);
        // Stay inside the existing approach radius so resuming cannot steer
        // straight back into the original stuck coordinate.
        var returningFromDrift = allowApproachFromOutside && IsWithinRecoveryArea(corrected, target) &&
            UndergroundMotion.HorizontalDistance(corrected, target) < UndergroundMotion.HorizontalDistance(position, target) - .001f;
        if (Math.Abs(corrected.Y - position.Y) > 3 || Vector3.Distance(corrected, target) > 1.9f && !returningFromDrift)
        { corrected = default; return false; }
        return true;
    }

    public static Vector3 Step(Vector3 position, Vector3 destination, float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (seconds == 0) return position;
        var distance = UndergroundMotion.HorizontalDistance(position, destination);
        var budget = UndergroundMotion.FootSpeed * Math.Min(seconds, UndergroundMotion.MaxFrameSeconds);
        return distance <= budget ? destination : Vector3.Lerp(position, destination, budget / distance);
    }
}
