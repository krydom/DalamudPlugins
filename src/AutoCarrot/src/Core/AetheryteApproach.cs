using System.Numerics;

namespace AutoCarrot.Core;

// DR accepts a conduit within 4 units in 3D. Its ground approach instead waits
// for the object's centre, which is inside the north camp crystal's collision.
// Stop short of the object and hand off only after verifying interaction range.
internal sealed class AetheryteApproach(INavigation navigation, Func<long> clock)
{
    public const float InteractionDistance = 3.5f;
    private const float StandOff = 3f;
    public bool Active { get; private set; }
    public ulong SourceId { get; private set; }
    private ulong character;
    private uint territory;
    private long started, nextMove;
    private int attempts;
    private bool ownsNavigation;

    public bool Begin(WorldSnapshot world, WorldObject source)
    {
        if (Active || !world.LoggedIn || world.CharacterId == 0 || world.Territory != Ids.NorthTerritory ||
            world.Dead || !Valid(source) || !float.IsFinite(world.Position.LengthSquared()) ||
            Vector3.DistanceSquared(world.Position, source.Position) > 100 * 100) return false;
        if (!InRange(world.Position, source.Position) && (!navigation.IsReady || !navigation.IsAvailable)) return false;
        character = world.CharacterId; territory = world.Territory; SourceId = source.Id;
        started = clock(); nextMove = 0; attempts = 0; Active = true;
        return true;
    }

    // true is a one-shot handoff to DR, never merely "the path ended".
    public bool Tick(WorldSnapshot world, WorldObject? source)
    {
        if (!Active) return false;
        try
        {
            if (clock() - started > 30_000) throw new InvalidOperationException("靠近北岛水晶超过 30 秒，已停止传送");
            if (world.Dead || (!world.BetweenAreas && (!world.LoggedIn || world.CharacterId != character || world.Territory != territory)))
                throw new InvalidOperationException("角色状态或区域变化，已取消靠近水晶");
            if (world.BetweenAreas || world.Busy || world.InCombat || world.Casting || world.MovementRestricted || !world.InventoryReady)
            { StopNavigation(); return false; }
            if (source == null || source.Id != SourceId || !Valid(source) || !float.IsFinite(world.Position.LengthSquared()))
                throw new InvalidOperationException("北岛传送水晶已不可交互，已停止导航");
            // Check proximity before consuming a path or waiting for navigation
            // completion. A collision-blocked path must not prevent interaction.
            if (InRange(world.Position, source.Position)) { Stop(); return true; }
            if (ownsNavigation)
            {
                navigation.Update();
                if (navigation.Error is { } error) throw new InvalidOperationException("靠近北岛水晶失败：" + error);
                if (navigation.IsBusy) return false;
            }
            if (clock() < nextMove || !navigation.IsReady || !navigation.IsAvailable) return false;
            if (++attempts > 3) throw new InvalidOperationException("未能到达北岛水晶的交互范围，已停止导航");
            ownsNavigation = true;
            navigation.MoveTo(world.Position, Destination(world.Position, source.Position));
            nextMove = clock() + 1000;
            return false;
        }
        catch { Stop(); throw; }
    }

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
    private static bool Valid(WorldObject source) => source.Id != 0 && source.Targetable && float.IsFinite(source.Position.LengthSquared());
    private void StopNavigation()
    {
        var owned = ownsNavigation; ownsNavigation = false;
        if (owned) navigation.Stop();
    }
    public void Stop() { Active = false; StopNavigation(); }
}
