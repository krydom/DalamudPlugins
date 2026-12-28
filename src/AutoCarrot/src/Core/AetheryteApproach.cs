using System.Numerics;

namespace AutoCarrot.Core;

// Stay outside the camp crystal's collision while remaining in interaction range.
internal static class AetheryteApproach
{
    private const float InteractionDistance = 3.5f;
    private const float StandOff = 3f;

    public static bool InRange(Vector3 player, Vector3 source) =>
        Vector3.DistanceSquared(player, source) <= InteractionDistance * InteractionDistance;

    public static Vector3 Destination(Vector3 player, Vector3 source)
    {
        var direction = new Vector3(player.X - source.X, 0, player.Z - source.Z);
        if (!float.IsFinite(direction.LengthSquared()) || direction.LengthSquared() < .01f)
            throw new InvalidOperationException("角色与水晶高度不符，无法确定可达的交互位置");
        var point = source + Vector3.Normalize(direction) * StandOff;
        // Object origins can be above the ground. Let the ground navmesh find
        // the floor at this offset, rather than targeting the elevated origin.
        return new(point.X, player.Y, point.Z);
    }
}
