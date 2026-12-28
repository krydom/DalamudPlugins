using System.Numerics;

namespace AutoCarrot.Core;

internal sealed record SouthConduit(ushort PlaceNameId, string Name, Vector3 Position)
{
    public static readonly SouthConduit Camp = new(4927, "调查队营地", new(834, 73, -694.6f));
    private static readonly SouthConduit[] Destinations =
    [
        new(4928, "放浪神圣域遗迹", new(-169, 6.5f, -609.1f)),
        new(4929, "水晶洞窟", new(-354.4f, 100, -120.2f)),
        new(4930, "古树湿原", new(302.9f, 103, 305.4f)),
        new(4947, "石塔水沼", new(-384.9f, 97.4f, 277.1f))
    ];

    public bool Near(Vector3 position, float radius) =>
        Vector3.DistanceSquared(Position, position) <= radius * radius;

    // The game menu can omit, reorder or lock destinations for this character.
    // The chosen index belongs to the current menu, never to the static catalog.
    public static SouthConduit? NearestAvailable(Vector3 target, IReadOnlyDictionary<ushort, byte> available) =>
        Destinations.Where(c => available.ContainsKey(c.PlaceNameId))
            .MinBy(c => Vector3.DistanceSquared(target, c.Position));
}

internal interface ISouthConduitActions
{
    WorldObject? FindCampSource();
    bool OpenCampSource(ulong id);
    // Null while the menu is opening. Once populated, select an available row
    // or report why there is no valid destination.
    SouthConduit? SelectNearest(WorldObject source, Vector3 target);
}
