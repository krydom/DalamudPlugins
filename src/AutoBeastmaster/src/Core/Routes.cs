using System.Numerics;

namespace AutoBeastmaster.Core;

internal sealed partial class Runner
{
    private Beast? goal;
    private int siteIndex, campIndex, emptyCamps;
    private string movingTo = "", mountedFor = "";
    private long atSite, atCamp, inEventSince, noTargetSince;
    private Camp? camp;
    private uint lastEmptyZone;
    private ushort fightEvent;
    private int eventProgress, scouts;
    private long lastScout;
    private readonly HashSet<uint> cold = [];
    private static bool Usable(World w, Crystal c, Options o) =>
        c.Id != 0 && c.Cost <= w.Gil && w.Gil - c.Cost >= o.ReserveGil;
    private bool Accessible(World w, uint z) => !excluded.Contains(z) && (z == w.Zone ||
        (o.Teleport && Transfers < o.MaxTransfers && w.Crystals.Any(c => c.Zone == z && Usable(w, c, o))));
    private Order Travel(World w, uint z, string what)
    {
        if (w.Mounted)
            return Land(w.Position, "", true);
        if (!Accessible(w, z))
        {
            Exclude(z, "未解锁、传送次数或金币不足");
            return Order.Wait("重新规划");
        }
        var c = w.Crystals.Where(c => c.Zone == z && Usable(w, c, o)).MinBy(c => c.Cost);
        return new(Verb.Teleport, $"传送至{Catalog.Place(z)} · {what} · 最多 {c.Cost} 金币", z, c.Id);
    }
    private Order Go(World w, Vector3 p, string key, string text, bool map = false, ulong targetId = 0)
    {
        if (badPaths >= 14)
            return Order.End("多次寻路失败，请检查 vnavmesh 网格及可达性");
        var far = Site.Distance(w.Position, p) > 42;
        if (w.Mounted)
            mountFailures = 0;
        // A roaming target crossing the travel threshold must neither interrupt a
        // healthy walk nor cancel the flight we already mounted for.
        bool ride = o.Ride && !w.Combat && mountFailures < 2;
        if (ride && far && movingTo != key && !w.Mounted && w.Now - mountAt > 2400)
            return new(Verb.Mount, "骑乘随机坐骑", Key: key);
        movingTo = key;
        bool fly = w.Flying || (w.Mounted && !w.Combat && o.Fly && w.CanFly &&
            (far || (mountedFor == key && w.Now - mountAt < 10000)));
        return new(Verb.Move, text, targetId, Point: p, Project: map, Fly: fly, Key: key,
            RescueMount: ride, RescueFly: o.Fly);
    }
    private Beast? SelectGoal(World w, bool early)
    {
        var b = Catalog.Book.Where(b => Need(w, b) && b.Sites.Length > 0 && b.Level <= w.Effective && (!b.Hunt || o.Hunts) &&
            !deferred.ContainsKey(b.Id) && Accessible(w, b.Zone) &&
            (!early || (b.Zone == w.Zone && b.Level >= w.Level - 6) || (w.Level <= 16 && b.Level >= w.Level - 3 && b.Id is 2 or 3 or 13)))
            .OrderBy(b => b.Hunt).ThenBy(b => b.Zone != w.Zone).ThenBy(b => b.Zone == w.Zone ? Site.Distance(w.Position, b.Sites[0].World) : b.Level).FirstOrDefault();
        if (b == null && !early && o.SpecialFates)
            b = Catalog.Book.FirstOrDefault(b => b.Fates.Length > 0 && Need(w, b) && b.Level <= w.Level && Accessible(w, b.Zone) &&
                !deferred.ContainsKey(b.Id) && !visitedEvents.Contains(b.Id));
        if (b != null)
            log($"目标 {b.Title} · {Catalog.Place(b.Zone)} · {b.Target}");
        return b;
    }
    private void ClearGoal()
    {
        goal = null;
        siteIndex = 0;
        atSite = 0;
    }
    private void ClearCamp()
    {
        camp = null;
        atCamp = 0;
        campIndex = 0;
        emptyCamps = 0;
        cold.Clear();
    }
    private void ResetPatrol()
    {
        camp = null;
        atCamp = atSite = noTargetSince = 0;
        fightEvent = 0;
    }
    private void AdvanceSite()
    {
        atSite = 0;
        ++siteIndex;
        if (goal != null && siteIndex >= goal.Sites.Length * o.Patrols)
            Defer(goal, "巡回后仍未找到可捕获目标，本次跳过");
    }
    private Order Pursue(World w, Beast b)
    {
        if (w.Zone != b.Zone)
            return Travel(w, b.Zone, b.Title);
        if (b.Fates.Length != 0)
        {
            if (w.Now - arrivedAt < 7000)
                return Order.Wait($"检查 {b.Name} 的临危受命");
            visitedEvents.Add(b.Id);
            Defer(b, "当前没有可参与的对应临危受命，可稍后重试或用壶");
            return Order.Wait("检查下一个目标");
        }
        var mob = FindNearby(w, b);
        if (mob != null)
        {
            atSite = 0;
            return Engage(w, mob, b);
        }
        int idx = siteIndex % b.Sites.Length;
        var spot = b.Sites[idx];
        var status = $"{b.Title} · {b.Target} · 搜索 {idx + 1}/{b.Sites.Length} ({spot.X:F1}, {spot.Y:F1})";
        if (Site.Distance(w.Position, spot.World) > 9)
        {
            atSite = 0;
            return Go(w, spot.World, $"b{b.Id}-{idx}", status, true);
        }
        if (w.Mounted)
            return Land(spot.World, $"b{b.Id}-{idx}", true);
        if (atSite == 0)
            atSite = w.Now;
        if (w.Now - atSite > (b.Sites.Length == 1 ? 18000 : b.Hunt ? 2100 : 4500))
            AdvanceSite();
        return Order.Wait(status);
    }
    private Camp? PickCamp(World w)
    {
        var all = Catalog.Routes[w.Level].Where(p => Accessible(w, p.Zone)).ToArray();
        if (all.Length == 0)
            return null;
        var available = all.Where(c => !cold.Contains(c.Zone)).ToArray();
        if (available.Length == 0)
        {
            cold.Clear();
            available = all;
        }
        var here = available.Where(c => c.Zone == w.Zone).ToArray();
        var pool = here.Length > 0 ? here : available.Where(c => c.Zone == available[0].Zone).ToArray();
        return pool[campIndex % pool.Length];
    }
    private void NextCamp(World w)
    {
        if (lastEmptyZone != w.Zone)
        {
            emptyCamps = 0;
            lastEmptyZone = w.Zone;
        }
        ++campIndex;
        ++emptyCamps;
        if (emptyCamps >= Math.Clamp(Catalog.Routes[w.Level].Count(c => c.Zone == w.Zone), 2, 4))
        {
            cold.Add(w.Zone);
            emptyCamps = 0;
        }
        camp = null;
        atCamp = 0;
    }
    private Order Grind(World w)
    {
        if (camp == null || camp.Level != w.Level || !Accessible(w, camp.Zone))
            camp = PickCamp(w);
        if (camp == null)
            return Order.End($"Lv.{w.Level} 无可用练级地图，请检查水晶、金币保留和传送上限");
        if (camp.Zone != w.Zone)
            return Travel(w, camp.Zone, $"Lv.{w.Level} 练级");
        if (o.Scout && o.Fates && !w.Mounted && !w.Combat && scouts < 6 && w.Now - arrivedAt >= 16000 &&
            w.Now - lastScout >= 300000 && Transfers + 5 < o.MaxTransfers && w.Now - Started > 45000)
        {
            var alternative = Catalog.Routes[w.Level].FirstOrDefault(p => p.Zone != w.Zone && !cold.Contains(p.Zone) && Accessible(w, p.Zone));
            if (alternative != null)
            {
                lastScout = w.Now;
                scouts++;
                camp = alternative;
                return Travel(w, alternative.Zone, "寻找适级临危受命");
            }
        }
        var near = w.Enemies.Where(m => m.Free && m.Ordinary && m.Fate == 0 && m.Level <= w.Effective &&
            m.Level >= Math.Max(1, w.Effective - 3) && Available(w, m) && Site.Distance(m.Position, camp.World) < 135 && w.Distance(m) < 70)
            .MinBy(m => w.Distance(m) + 4 * (w.Effective - m.Level));
        if (near != null)
        {
            atCamp = 0;
            emptyCamps = 0;
            return Engage(w, near, Species(w, near));
        }
        string text = $"Lv.{w.Level} 练级 · {Catalog.Place(w.Zone)} ({camp.X:F1}, {camp.Y:F1})";
        if (Site.Distance(w.Position, camp.World) > 10)
        {
            atCamp = 0;
            return Go(w, camp.World, $"c{camp.Level}-{campIndex}", text, true);
        }
        if (w.Mounted)
            return Land(camp.World, $"c{camp.Level}-{campIndex}", true);
        if (atCamp == 0)
            atCamp = w.Now;
        if (w.Now - atCamp > 6500)
            NextCamp(w);
        return Order.Wait(text + " · 等待刷新");
    }
    [Flags]
    private enum FateFilter { None = 0, Type = 1, Time = 2, Complete = 4, Level = 8, Skipped = 16, Boss = 32 }
    private (uint Zone, int Level, FateFilter Reasons) lastFateMiss;
    private Event? ChooseEvent(World w)
    {
        var reasons = FateFilter.None;
        int minLevel = Math.Max(1, w.Level - 4);
        bool Eligible(Event e)
        {
            var reason = !e.Normal ? FateFilter.Type :
                e.Left <= (e.Id == fightEvent ? 2 : 35) ? FateFilter.Time :
                e.Progress >= 100 ? FateFilter.Complete :
                e.Level > w.Level || e.Level < minLevel ? FateFilter.Level :
                skippedFates.GetValueOrDefault(e.Id) > w.Now ? FateFilter.Skipped :
                e.Boss && e.Progress <= 0 ? FateFilter.Boss : FateFilter.None;
            reasons |= reason;
            return reason == FateFilter.None;
        }
        var chosen = w.Events.Where(Eligible)
            .MinBy(e => e.Id == fightEvent ? -1 : Site.Distance(w.Position, e.Position) + 50 * (w.Level - e.Level) + (e.Boss ? 200 : 0));
        if (chosen == null && lastFateMiss != (w.Zone, w.Level, reasons))
        {
            lastFateMiss = (w.Zone, w.Level, reasons);
            List<string> why = [];
            if (reasons.HasFlag(FateFilter.Type)) why.Add("非练级类型");
            if (reasons.HasFlag(FateFilter.Level)) why.Add($"等级不符，需 Lv.{minLevel}～{w.Level}");
            if (reasons.HasFlag(FateFilter.Time)) why.Add("剩余时间不足");
            if (reasons.HasFlag(FateFilter.Complete)) why.Add("已完成");
            if (reasons.HasFlag(FateFilter.Boss)) why.Add("首领进度为零");
            if (reasons.HasFlag(FateFilter.Skipped)) why.Add("临时跳过");
            string detail = why.Count == 0 ? "未读到本图进行中的场次" : $"无符合条件的场次（{string.Join("、", why)}）";
            log($"临危受命 · {Catalog.Place(w.Zone)} Lv.{w.Level} · {detail}");
        }
        return chosen;
    }
    private Event? ChooseSpecial(World w) => w.Events.FirstOrDefault(e => Catalog.Special.TryGetValue(e.Id, out var b) &&
        b.Zone == w.Zone && Need(w, b) && !deferred.ContainsKey(b.Id) && b.Level <= w.Level &&
        skippedFates.GetValueOrDefault(e.Id) <= w.Now && e.Left > 2 && e.Progress < 100);
    private void FinishEvent()
    {
        fightEvent = 0;
        noTargetSince = inEventSince = 0;
        atSite = atCamp = 0;
    }
    private void SkipEvent(World w)
    {
        skippedFates[fightEvent] = w.Now + 180000;
        log($"临危受命 {fightEvent} 暂不可用，3 分钟内跳过");
        FinishEvent();
    }
    private Order DoEvent(World w, Event e)
    {
        lastFateMiss = default;
        if (fightEvent != e.Id)
        {
            fightEvent = e.Id;
            inEventSince = w.Now;
            noTargetSince = 0;
            eventProgress = e.Progress;
            log($"参加临危受命 · {e.Name}");
        }
        if (e.Progress != eventProgress)
        {
            eventProgress = e.Progress;
            inEventSince = w.Now;
        }
        if (w.Now - inEventSince > 130000)
        {
            SkipEvent(w);
            return Order.Wait("临危受命无进度，重新选择");
        }
        string text = $"临危受命 · {e.Name} {e.Progress}%";
        bool special = Catalog.Special.TryGetValue(e.Id, out var b);
        // The edge of a FATE can be above a gorge, well before the route's end.
        if (w.Mounted && (Site.Distance(w.Position, e.Position) > 6 ||
            (!w.Flying && Math.Abs(w.Position.Y - e.Position.Y) > 5)))
            return Go(w, e.Position, $"e{e.Id}", text);
        if (w.Inside != e.Id)
        {
            if (Site.Distance(w.Position, e.Position) < 4)
            {
                if (w.Mounted)
                    return Land(e.Position, $"e{e.Id}");
                if (noTargetSince == 0)
                    noTargetSince = w.Now;
                if (w.Now - noTargetSince > 8000)
                    SkipEvent(w);
                return Order.Wait("等待进入范围");
            }
            return Go(w, e.Position, $"e{e.Id}", text);
        }
        if (w.Mounted)
            return Land(e.Position, $"e{e.Id}");
        if (w.Level > e.Max && w.Synced != e.Id)
            return new(Verb.Sync, text + " · 等级同步", Id: e.Id);
        var enemy = w.Enemies.Where(m => m.Fate == e.Id && Available(w, m) &&
            (!special || (b!.NameIds.Contains(m.NameId) && m.Level <= w.Effective && (m.Fighting || m.Aggro))) &&
            Site.Distance(m.Position, e.Position) < e.Radius + 10 && m.Level <= w.Effective + 2)
            .MinBy(m => w.Distance(m) + (m.Fighting ? 0 : 10));
        if (enemy != null)
        {
            noTargetSince = 0;
            return Engage(w, enemy, special ? b : null);
        }
        if (noTargetSince == 0)
            noTargetSince = w.Now;
        if (w.Now - noTargetSince > (special ? 45000 : 16000))
            SkipEvent(w);
        else if (Site.Distance(w.Position, e.Position) > 12)
            return Go(w, e.Position, $"e{e.Id}", text);
        return Order.Wait(text + " · 等待目标");
    }
}
