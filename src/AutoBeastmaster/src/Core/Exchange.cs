using System.Numerics;

namespace AutoBeastmaster.Core;

internal readonly record struct Offer(uint Item, uint Count, uint Currency, uint Amount, bool Extra);
internal readonly record struct Purchase(int Species, uint Jar, uint Currency, int Cost, int Row, int Before)
{
    public bool Matches(Offer o) => !o.Extra && o.Item == Jar && o.Count == 1 && o.Currency == Currency && o.Amount == Cost;
    public bool CanConfirm(int selected, int quantity, uint expectedDialog, uint actualDialog, Offer current)
        => Row >= 0 && selected == Row && quantity == 1 && expectedDialog != 0 && expectedDialog == actualDialog && Matches(current);
    public bool Received(int balance, int jars) => balance == Before - Cost && jars == 1;
}
internal static class Exchange
{
    public const uint Zone = 148, Merchant = 1059408;
    public static readonly Vector3 Position = new(21.3157f, -6.00594f, 59.8646f);
    public static ulong Eligible(World w, ulong selected, bool hunts = false)
    {
        if (!w.BookReady || w.Duty || w.Job != 43)
            return 0;
        // By default, no exchange for a creature that has a permanent field source.
        return Catalog.Book.Where(b => b.Cost > 0 && (b.Sites.Length == 0 || hunts && b.Hunt) && !w.Has(b) &&
            (w.OwnedJars & b.Bit) == 0 && (w.CanTrade & selected & b.Bit) != 0).Aggregate(0UL, (s, b) => s | b.Bit);
    }
    public static int Total(ulong mask, uint crystal) => Catalog.Book.Where(b => b.Crystal == crystal && (b.Bit & mask) != 0).Sum(b => b.Cost);
    public static bool Funded(World w, ulong mask) => mask != 0 && w.Low >= Total(mask, 51734) && w.High >= Total(mask, 51735);
    public static int Row(Beast b, IReadOnlyList<Offer> list)
    {
        var p = new Purchase(b.Id, b.Jar, b.Crystal, b.Cost, 0, 0);
        int found = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Item != b.Jar)
                continue;
            if (found >= 0 || !p.Matches(list[i]))
                return -1;
            found = i;
        }
        return found;
    }
}

internal sealed partial class Runner
{
    private readonly ulong budget;
    private ulong submitted;
    public bool Spending => budget != 0;
    private Order? Merchant(World w)
    {
        if (budget == 0)
            return null;
        var need = Exchange.Eligible(w, budget, true) & ~submitted;
        if (need == 0)
            return null;
        if (!Exchange.Funded(w, need))
            return Order.End("兽核晶数量不足，未继续兑换");
        if (w.EmptySlots <= 0)
            return Order.End("请先腾出背包空间");
        if (w.Combat || w.Duty)
            return Order.End("当前状态不能兑换");
        if (w.Zone != Exchange.Zone)
        {
            if (!Accessible(w, Exchange.Zone))
                return Order.End("前往商人需要弯枝牧场传送点及足够金币");
            return Travel(w, Exchange.Zone, "科纳格流派商人");
        }
        if (Site.Distance(w.Position, Exchange.Position) > 2.7 || Math.Abs(w.Position.Y - Exchange.Position.Y) > 4)
            return Go(w, Exchange.Position, "merchant", "前往科纳格流派商人");
        if (w.Mounted)
            return Land(Exchange.Position, "merchant");
        var b = Catalog.Book.First(b => (need & b.Bit) != 0);
        return new(Verb.Exchange, $"兑换 {b.Name} · {b.Price}", (ulong)b.Id, b.Jar);
    }
}
