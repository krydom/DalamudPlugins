using System.Numerics;

namespace AutoCarrot.Core;

internal static class Ids
{
    public const uint Territory = 1252;
    public const uint NorthTerritory = 1346;
    public static bool IsIsland(uint territory) => territory is Territory or NorthTerritory;
    // MKDSupportJob row 5 is 辅助武士 in the installed CN game data.
    public const byte SupportSamurai = 5;
    public const uint FortuneCarrot = 48096;
    public const uint Carrot = 2010139;
    public const uint BunnyChest = 2012936;
    public const uint DemiReturn = 41343;
}

internal sealed record Waypoint(int Id, Vector3 Position, int Level);
internal sealed record WorldObject(ulong Id, uint BaseId, Vector3 Position, bool Targetable);

internal sealed record WorldSnapshot
{
    public bool LoggedIn { get; init; }
    public uint Territory { get; init; }
    public ulong CharacterId { get; init; }
    public Vector3 Position { get; init; }
    public bool Dead { get; init; }
    public bool BetweenAreas { get; init; }
    public bool InCombat { get; init; }
    public bool Busy { get; init; }
    // Jumping / flight / diving after movement control is released. Keep this
    // separate from occupied states so a nearby mounted player can dismount.
    public bool MovementRestricted { get; init; }
    public bool Casting { get; init; }
    public uint CastingActionId { get; init; }
    public bool Moving { get; init; }
    public bool Mounted { get; init; }
    public bool InventoryReady { get; init; }
    public int Carrots { get; init; }
    public int FreeSlots { get; init; }
    public IReadOnlyList<WorldObject> Objects { get; init; } = [];
}

internal interface IGameActions
{
    bool IsCarrotReady(out string reason) { reason = ""; return true; }
    CarrotUseFeedback LastCarrotUseFeedback => default;
    bool UseCarrot();
    bool Interact(ulong id);
    bool Mount(uint mountId);
    bool Dismount();
    bool CanDemiReturn();
    bool DemiReturn();
}

internal interface INavigation
{
    bool IsReady { get; }
    bool IsBusy { get; }
    bool IsAvailable { get; }
    string? Error { get; }
    void MoveTo(Vector3 from, Vector3 destination);
    void Update();
    void Stop();
    void HoldPosition(Vector3 position) => MoveTo(position, position);
    void StopForReturn() => EndSession();
    void EndSession(bool restoreSurface = true) => Stop();
    Vector3 SurveyDestination(Vector3 point) => point;
    bool UsesUnderground => false;
    bool IsRecoveringLanding => false;
    bool TryGetInteractionDestination(Vector3 target, out Vector3 destination, out string detail)
    { destination = target; detail = ""; return true; }
    void CancelLandingRecovery() { }
    bool TryRecoverLanding(Vector3 target, out string detail)
    { detail = "当前导航不支持落地恢复"; return false; }
}

internal sealed class HuntOptions
{
    public bool PreferUnderground { get; set; } = true;
    public bool AutoMount { get; set; } = true;
    public uint MountId { get; set; }
    public int RespawnWaitSeconds { get; set; } = 0;
    public int TravelTimeoutSeconds { get; set; } = 180;
    public int StuckSeconds { get; set; } = 20;
    public int CarrotGroundWaitMilliseconds { get; set; } = 0;
    public void Normalize()
    {
        RespawnWaitSeconds = Math.Clamp(RespawnWaitSeconds, 0, 300);
        TravelTimeoutSeconds = Math.Clamp(TravelTimeoutSeconds, 30, 600);
        StuckSeconds = Math.Clamp(StuckSeconds, 10, 90);
        CarrotGroundWaitMilliseconds = Math.Clamp(CarrotGroundWaitMilliseconds, 0, 5000);
    }
}

internal enum HuntPhase
{
    Idle, Traveling, ApproachingCarrot, PreparingItem,
    ConfirmingItem, WaitingChest, ApproachingChest, OpeningChest,
    WaitingRespawn, Returning, Completed, Error,
    ReturningForCarrot, ApproachingCampConduit, SelectingConduit, AwaitingConduit, RidingToCarrot
}
