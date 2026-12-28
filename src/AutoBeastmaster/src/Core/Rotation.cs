namespace AutoBeastmaster.Core;

// A snapshot of the BST gauge, fully resolved before we choose an action.
internal readonly record struct BeastGauge(int TP, int PetTP, int Affinity, bool Attuned,
    uint Borrowed, uint Release, int Hearts, int PetHearts);

internal static partial class Skill
{
    public static uint NextAxe(int level, int affinity, int tp)
    {
        if (level < 4 || tp < 100)
            return 0;
        // At 250 TP use the two non-dashing transformations only.
        if (level >= 50 && tp == 250)
            return affinity == 5 ? Calamity : Risen;
        return affinity switch
        {
            2 when level >= 8 => Mistral, // 猛 → 坚
            3 when level >= 14 => Spin,   // 坚 → 魔
            4 when level >= 16 => Gale,   // 魔 → 翔
            _ => Avalanche                // 翔 → 猛 or first learned axe
        };
    }

    // Keep the ordinary combo available every GCD. Independent skills are tried
    // during its cooldown and may be skipped without making the combo time out.
    public static IEnumerable<uint> Supplements(World w, Mob m, bool parting, bool protect = false)
    {
        if (!w.Combat || w.Duty || w.Mounted || !m.Melee || !(m.Aggro || m.Fighting) || m.Marked)
            yield break;
        int lv = w.Effective;
        var g = w.Gauge;
        bool nearby = false, safe = !protect;
        foreach (var other in w.Enemies)
        {
            if (other.Id == m.Id || other.Hp == 0)
                continue;
            float range = Math.Min(w.Distance(other), Site.Distance(m.Position, other.Position)) - other.Radius;
            if (range <= 12 && (!other.Aggro || other.Marked))
                safe = false;
            if (range <= 6 && other.Aggro)
                nearby = true;
        }
        uint axe = NextAxe(lv, g.Affinity, g.TP);
        bool trick = w.Pet && lv >= 8 && g.PetTP >= 100 && safe;
        bool openWithPet = trick && g.Affinity == 0;
        if (openWithPet)
            yield return Trick;
        if (axe != 0 && (safe || axe is not (Risen or Calamity)))
            yield return axe;
        if (trick && !openWithPet)
            yield return Trick;
        if (lv >= 28 && g.TP < 100 && g.TP + 40 + g.Hearts * 70 >= 100)
            yield return Rally;
        if (lv >= 40 && w.Pet && g.PetTP < 100 && g.PetTP + 30 + g.PetHearts * 70 >= 100)
            yield return Cheer;
        if (lv >= 22 && (g.Borrowed is Beastskin or Vileskin or Scaleskin or SoulCrush ||
            (g.Borrowed == Seeds && safe && nearby)))
            yield return g.Borrowed;
        if (w.Pet && g.Attuned)
        {
            if (lv >= 22 && g.Borrowed is 0 or BeastMode)
                yield return Borrow;
            if (lv >= 18 && safe && g.Release is Release or HostileRelease)
                yield return g.Release;
        }
        if (parting && lv >= 6 && w.Pet && safe && (nearby || lv < 8))
            yield return Parting;
    }

    public static uint Select(Order order, bool gcdCooling, float remaining, Func<uint, bool> ready)
    {
        if (!gcdCooling)
        {
            if (ready(order.Id))
                return order.Id;
            if (order.Id is Bite or Split && ready(Smash))
                return Smash;
        }
        if (order.Id == Capture || order.Extras == null || (gcdCooling && remaining < .72f))
            return 0;
        foreach (uint id in order.Extras)
            if (ready(id))
                return id;
        return 0;
    }
}
