namespace AutoRetainerCollect.Core;

public sealed record RetainerInfo(uint Index, ulong Id, string Name, bool Available,
    byte Level, uint VentureId, long CompleteAt, int VentureCost)
{
    public string VentureName { get; init; } = "";
    // Match DR's one-second grace, using game server time, never the PC clock.
    public bool IsComplete(long serverTime) => Available && Id != 0 && VentureId != 0 &&
        CompleteAt > 0 && serverTime > CompleteAt;
}

public sealed record GameFrame
{
    public bool LoggedIn { get; init; }
    public bool AtBell { get; init; }
    public bool Unavailable { get; init; }
    public ulong CharacterId { get; init; }
    public uint WorldId { get; init; }
    public uint Territory { get; init; }
    public long ServerTime { get; init; }
    public bool RetainersReady { get; init; }
    public IReadOnlyList<RetainerInfo> Retainers { get; init; } = [];
    // The native manager retains the LAST selected ID even while the list is open.
    public ulong ActiveRetainerId { get; init; }
    public bool ListReady { get; init; }
    public bool MenuReady { get; init; }
    public bool HasCompletedEntry { get; init; }
    public bool TalkReady { get; init; }
    public bool ResultReady { get; init; }
    public bool ResultReassignEnabled { get; init; }
    // Diagnostic only: CN completed reports also use 2. It is not a recall flag.
    public int ResultMode { get; init; }
    public uint ResultVentureId { get; init; }
    public bool AskReady { get; init; }
    public bool AskAssignEnabled { get; init; }
    public uint AskVentureId { get; init; }
    public string BlockingDialog { get; init; } = "";
    public bool InventoryReady { get; init; }
    public int FreeSlots { get; init; }
    public int Ventures { get; init; }

    public bool CanStart => LoggedIn && CharacterId != 0 && AtBell && !Unavailable &&
        RetainersReady && ListReady && !MenuReady && !TalkReady && !ResultReady && !AskReady &&
        BlockingDialog.Length == 0 && ServerTime > 0;
}

public sealed class CollectOptions
{
    public bool Automatic { get; set; }
    // Optional delay after a sent action. Readiness and receipts gate the default flow.
    public int ActionDelayMs { get; set; }
    public int StepTimeoutSeconds { get; set; } = 30;
    public int MinimumFreeSlots { get; set; } = 2;
    public HashSet<ulong> ExcludedRetainers { get; set; } = [];

    public void Normalize()
    {
        ActionDelayMs = Math.Clamp(ActionDelayMs, 0, 2000);
        StepTimeoutSeconds = Math.Clamp(StepTimeoutSeconds, 10, 120);
        MinimumFreeSlots = Math.Clamp(MinimumFreeSlots, 1, 20);
        ExcludedRetainers ??= [];
    }
}

public interface IRetainerActions
{
    bool EnterRetainer(RetainerInfo expected);
    bool OpenReport(RetainerInfo expected);
    bool Reassign(RetainerInfo expected);
    bool ConfirmAssignment(RetainerInfo expected);
    bool LeaveRetainer(ulong expectedId);
    bool AdvanceTalk(ulong expectedId);
}

public enum CollectStage { Idle, SelectNext, WaitMenu, WaitResult, WaitAsk, WaitReturn, WaitList }
