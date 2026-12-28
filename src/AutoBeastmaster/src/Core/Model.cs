using System.Numerics;

namespace AutoBeastmaster.Core;

internal enum Mode
{
    Together, Level, Collect, Duty, Jars, Exchange
}
internal enum Verb
{
    Wait, Stop, Move, Teleport, Sync, Skill, Item, Mount, Land, Summon, Recall, Gear, Exchange
}

[Serializable]
public sealed class Options
{
    public bool Fates = true;
    public bool Scout;
    public bool Ride = true;
    public bool Horn = true;
    public bool SmartRotation = true;
    public bool PartingBlow;
    public bool RecallPet = true;
    public bool Gear;
    public bool Fly = true;
    public bool Teleport = true;
    public bool UseJars;
    public bool Hunts = true;
    public bool SpecialFates = true;
    public bool Overlay = true;
    public int CaptureHp = 15;
    public int ReserveGil = 3000;
    public int MaxTransfers = 60;
    public int RecoveryHp = 65;
    public int CaptureAttempts = 6;
    public int Patrols = 2;
    public int TargetLevel = 50;
    public void Normalize()
    {
        CaptureHp = Math.Clamp(CaptureHp, 5, 80);
        RecoveryHp = Math.Clamp(RecoveryHp, 30, 100);
        ReserveGil = Math.Clamp(ReserveGil, 0, 10000000);
        MaxTransfers = Math.Clamp(MaxTransfers, 0, 200);
        CaptureAttempts = Math.Clamp(CaptureAttempts, 1, 20);
        Patrols = Math.Clamp(Patrols, 1, 4);
        TargetLevel = Math.Clamp(TargetLevel, 2, 50);
    }
}
internal readonly record struct Crystal(uint Zone, uint Id, uint Cost);
internal sealed record Mob(ulong Id, uint NameId, string Name, int Level, Vector3 Position, float Radius,
    uint Hp, uint MaxHp, bool Free, bool Aggro, bool Fighting, bool Ordinary, ushort Fate,
    bool Melee, bool Reach, bool Marked)
{
    public double Percent => 100d * Hp / Math.Max(1, MaxHp);
}
internal sealed record Event(ushort Id, string Name, int Level, int Max, int Left, int Progress, Vector3 Position,
    float Radius, bool Boss, bool Normal);
internal sealed record World
{
    public long Now
    {
        get; init;
    }
    public ulong Owner
    {
        get; init;
    }
    public uint Job
    {
        get; init;
    }
    public uint Zone
    {
        get; init;
    }
    public int Level
    {
        get; init;
    }
    public int Effective
    {
        get; init;
    }
    public int Exp
    {
        get; init;
    }
    public int Hp
    {
        get; init;
    }
    public int EmptySlots { get; init; } = 99;
    public uint Gil
    {
        get; init;
    }
    public Vector3 Position
    {
        get; init;
    }
    public bool Loading, Busy, Casting, Dead, Blocked, Duty, Mounted, Flying, CanFly, Combat;
    public Vector3? AirGround;
    public bool AirProbeMissing;
    public bool BookReady, Pet;
    public byte ActiveHorn;
    public byte[] HornPets = [];
    public byte HornPet(int slot) => slot is >= 1 and <= 3 && slot <= HornPets.Length &&
        HornPets[slot - 1] is >= 1 and <= 50 ? HornPets[slot - 1] : (byte)0;
    public float GcdRemaining;
    public ulong Known, OwnedJars, Selected, CanTrade;
    public int Low, High;
    public ushort Inside, Synced;
    public uint Combo;
    public BeastGauge Gauge = new();
    public Crystal[] Crystals = [];
    public List<Mob> Enemies = [];
    public List<Event> Events = [];
    public bool Has(Beast b) => (Known & b.Bit) != 0;
    public int Count => BitOperations.PopCount(Known & Catalog.All);
    public float Distance(Mob m) => Vector3.Distance(Position, m.Position);
}
internal readonly record struct Order(Verb Verb, string Status, ulong Target = 0, uint Id = 0, Vector3 Point = default,
    bool Project = false, bool Fly = false, string Key = "", uint[]? Extras = null,
    bool RescueMount = false, bool RescueFly = false)
{
    public static Order Wait(string s) => new(Verb.Wait, s);
    public static Order End(string s) => new(Verb.Stop, s);
}
internal static partial class Skill
{
    public static uint Combo(int level, uint previous) => previous switch
    {
        Smash when level >= 2 => Bite,
        Bite when level >= 12 => Split,
        _ => Smash
    };
    // The mark belongs to the player. A sent action alone does not imply a pact.
    public static bool NeedMark(Mob m, int effective, int threshold, double lastMarkedHp)
        => m.Level <= effective && (!m.Marked || m.Percent > threshold || lastMarkedHp > threshold);
}
