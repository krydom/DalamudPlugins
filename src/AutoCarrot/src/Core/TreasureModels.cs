using System.Numerics;

namespace AutoCarrot.Core;

internal enum CofferKind { Bronze, Silver }
internal sealed record TreasurePoint(int Id, uint DataId, Vector3 Position, CofferKind Kind);
internal sealed record LiveCoffer(uint EntityId, uint DataId, Vector3 Position, CofferKind Kind, bool Opened);
internal readonly record struct TreasureCount(int Silver, int Bronze)
{
    public const int SilverCap = 8, BronzeCap = 30;
    public bool Valid => Silver is >= 0 and <= SilverCap && Bronze is >= 0 and <= BronzeCap;
    public bool Full => Valid && (Silver == SilverCap || Bronze == BronzeCap);
    public override string ToString() => $"银箱 {Silver}/{SilverCap}，铜箱 {Bronze}/{BronzeCap}";
}
internal sealed record TreasureSnapshot
{
    public WorldSnapshot World { get; init; } = new();
    public bool JobReady { get; init; }
    public byte Job { get; init; }
    public bool SamuraiUnlocked { get; init; }
    public bool SightUnlocked { get; init; }
    public bool SightReady { get; init; }
    public long SurveyRevision { get; init; }
    public TreasureCount? Count { get; init; }
    public IReadOnlyList<LiveCoffer> Coffers { get; init; } = [];
}
internal interface ITreasureActions
{
    bool ChangeToFreelancer();
    bool ChangeToSamurai();
    bool UseSight();
    bool OpenCoffer(uint entityId);
}
internal enum TreasurePhase { Idle, Preparing, Surveying, RestoringSamurai, Mounting, Traveling, Opening, Returning, Completed, Error }
internal enum TreasureStartMode { CheckFullness, DirectPatrol, SurveyOnly }

// A real zone entry arms one check. Loading screens inside the island (including
// Demi Return), UI redraws and hot reloads inside an existing visit do not.
internal sealed class SouthHornEntryGate(uint initialTerritory, bool initiallyLoggedIn)
{
    private uint territory = initialTerritory;
    private bool loggedIn = initiallyLoggedIn;
    public bool Pending { get; private set; }
    public void TerritoryChanged(uint next)
    {
        if (next != territory)
        {
            Pending = next == Ids.Territory;
            territory = next;
        }
    }
    public void Cancel() => Pending = false;
    public bool Consume(WorldSnapshot world, bool enabled, bool occupied)
    {
        if (!world.LoggedIn && !world.BetweenAreas)
        { territory = 0; loggedIn = false; Pending = false; return false; }
        if (world.LoggedIn)
        {
            if (!loggedIn && world.Territory == Ids.Territory) Pending = true;
            loggedIn = true;
            TerritoryChanged(world.Territory);
        }
        if (!enabled) { Pending = false; return false; }
        if (!Pending || occupied || !world.LoggedIn || world.Territory != Ids.Territory ||
            world.CharacterId == 0 || world.BetweenAreas || world.Dead || world.Busy || world.InCombat ||
            !world.InventoryReady) return false;
        Pending = false;
        return true;
    }
}
