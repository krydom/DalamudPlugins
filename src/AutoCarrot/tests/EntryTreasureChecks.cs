using AutoCarrot.Core;

static class EntryTreasureChecks
{
    public static void RunAll(Action<string, Action> run, Action<bool, string> check)
    {
        run("south full sweep keeps pot held beyond four minutes until actual Demi Return", () =>
        {
            var entry = new EntryFixture(Ids.Territory); entry.Pulse(); entry.Tick();
            var survey = new TreasureFixture();
            void Sync()
            {
                entry.Clock = survey.Clock + 100; entry.World = survey.Snapshot.World;
                entry.Runtime.Work = EntryWork.From(survey.Engine);
                entry.Pulse(); entry.Engine.Tick(entry.World);
            }
            survey.Start(TreasureRoute.Load()); survey.Tick(); survey.Reply(new(3, 30)); survey.Tick(); Sync();
            check(entry.Pulse() == 1 && survey.Engine.Phase == TreasurePhase.RestoringSamurai,
                "full receipt still waits for support Samurai");
            survey.ConfirmSamurai(); survey.Options.AutoMount = true;
            survey.World = survey.World with { Mounted = true }; Sync();
            var coffers = TreasureRoute.Load().Select(p => new LiveCoffer((uint)p.Id, p.DataId, p.Position, p.Kind, false))
                .ToDictionary(c => c.EntityId);
            survey.Actions.OnOpen = id => coffers[id] = coffers[id] with { Opened = true };
            for (var i = 0; i < 15_000 && entry.Engine.Busy && survey.Engine.Running &&
                survey.Engine.Phase != TreasurePhase.Returning; i++)
            {
                survey.Coffers = coffers.Values.Where(c => TreasureRoute.Distance(survey.Runtime.Position, c.Position) < 90).ToArray();
                survey.Tick(); Sync();
            }
            check(entry.Engine.Busy && survey.Clock > 240_000 && survey.Engine.RouteIndex == 68 &&
                survey.Engine.Phase == TreasurePhase.Returning,
                $"active 68-point patrol must survive the entry deadline: {survey.Clock} ms, {entry.Engine.Status}");
            check(survey.Actions.Opens == 68 && survey.Engine.Skipped == 0 && entry.Runtime.Releases == 0,
                "all coffers opened without releasing pot during patrol");
            survey.World = survey.World with { Mounted = false }; survey.Tick(); Sync();
            check(survey.Game.Returns == 1 && entry.Pulse() == 1, "accepted return still holds pot");
            survey.World = survey.World with { Casting = true, CastingActionId = Ids.DemiReturn }; survey.Tick(); Sync();
            survey.World = survey.World with { BetweenAreas = true }; survey.Tick(); Sync();
            check(entry.Pulse() == 1, "loading alone does not finish the route");
            survey.Runtime.Position += new System.Numerics.Vector3(100, 95, 0);
            survey.World = survey.World with { BetweenAreas = false, Casting = false, CastingActionId = 0 };
            survey.Tick(); Sync();
            check(entry.Pulse() == 2 && entry.Pulse() == 0 && entry.Runtime.Releases == 1 &&
                survey.Engine.Phase == TreasurePhase.Completed, "server-confirmed return resumes pot exactly once");
        });
        run("full count alone cannot extend a stalled entry check", () =>
        {
            foreach (var territory in new[] { Ids.Territory, Ids.NorthTerritory })
            {
                var f = new EntryFixture(territory); f.Pulse(); f.Tick();
                f.Runtime.Work = new(true, false, "waiting for Samurai", new(3, 30)); f.Tick(240_001);
                check(f.Pulse() == 3 && f.Runtime.Releases == 1 && f.Runtime.Teleports == 0,
                    "a full receipt does not mean the job switch or check finished");
            }
            var waiting = new EntryFixture(Ids.Territory); waiting.Runtime.OtherRunning = true;
            waiting.Pulse(); waiting.Tick(240_001);
            check(waiting.Pulse() == 3 && waiting.Runtime.Checks == 0, "other-task wait remains bounded");
        });
        run("south route start or completion observed after four minutes is not a check timeout", () =>
        {
            foreach (var completed in new[] { false, true })
            {
                var f = new EntryFixture(Ids.Territory); f.Pulse(); f.Tick();
                f.Runtime.Work = new(!completed, completed, "patrol state", new(3, 30), true);
                f.Tick(240_001);
                check(f.Pulse() == (completed ? 2 : 1) && f.Runtime.Releases == (completed ? 1 : 0),
                    "route evidence is considered before applying the check deadline");
            }
        });
        run("south patrol error after four minutes stops pot with its real cause", () =>
        {
            var f = new EntryFixture(Ids.Territory); f.BeginSouthRoute(); f.Tick(300_000);
            f.Runtime.Work = f.Runtime.Work with { Running = false, Status = "movement stuck" }; f.Tick();
            check(f.Pulse() == 3 && f.Runtime.Releases == 1 && f.Engine.Status.Contains("movement stuck"),
                "patrol failure still propagates instead of being hidden by the entry deadline");
        });
        run("south patrol retains death, disconnect, stop, heartbeat, bag and total-time protections", () =>
        {
            foreach (var reason in new[] { "death", "leave", "stop", "heartbeat", "bag", "total" })
            {
                var f = new EntryFixture(Ids.Territory); f.BeginSouthRoute(); f.Tick(300_000);
                check(f.Pulse() == 1 && f.Runtime.Releases == 0, "normal patrol continues past four minutes");
                switch (reason)
                {
                    case "death": f.World = f.World with { Dead = true }; f.Tick(); break;
                    case "leave": f.World = f.World with { LoggedIn = false }; f.Tick(); break;
                    case "stop": f.Engine.Pulse(false, false, f.World); break;
                    case "heartbeat": f.Clock += 3001; f.Engine.Tick(f.World); break;
                    case "bag": f.World = f.World with { FreeSlots = 0 }; f.Tick(); break;
                    case "total": f.Tick(20 * 60_000); break;
                }
                check(!f.Engine.Busy && f.Runtime.Releases == 1, reason + " releases owned work once");
                if (reason is "bag" or "total") check(f.Pulse() == 3, reason + " is a failure, not a completed route");
                if (reason is "death" or "leave") check(f.Pulse() == 4, reason + " lets pot handle interruption");
            }
        });
        run("pot integration arms on enable and each real entry, not an in-island teleport", () =>
        {
            var f = new EntryFixture(1278);
            check(f.Pulse() == 0 && f.Engine.Enabled, "enabled outside without moving");
            f.World = f.World with { Territory = Ids.Territory };
            f.Engine.TerritoryChanged(Ids.Territory);
            check(f.Pulse() == 1 && f.Runtime.Checks == 0, "handoff precedes any actions");
            f.Tick(); check(f.Runtime.Checks == 1 && !f.Runtime.North, "south AutoCarrot check");
            f.Runtime.Work = new(false, true, "not full", new(7, 29)); f.Tick();
            check(f.Pulse() == 2 && f.Pulse() == 0, "resume exactly once");
            f.World = f.World with { BetweenAreas = true }; f.Pulse(); f.Tick();
            f.Engine.TerritoryChanged(Ids.Territory);
            f.World = f.World with { BetweenAreas = false }; f.Pulse(); f.Tick();
            check(f.Runtime.Checks == 1, "no repeated checks after same-island loading");
            f.Engine.TerritoryChanged(1278); f.Engine.TerritoryChanged(Ids.Territory);
            check(f.Pulse() == 1, "new visit arms again");
        });
        run("pot buff or coin transaction defers the entry check", () =>
        {
            var f = new EntryFixture();
            check(f.Engine.Pulse(true, false, f.World) == 0 && f.Runtime.Checks == 0, "not interrupting existing pot chest");
            check(f.Pulse() == 1, "pending check remains after pot chest clears");
        });
        foreach (var count in new TreasureCount[] { new(8, 0), new(0, 30), new(8, 30) })
        run("north full gate and complete outer/inner ordering " + count, () =>
        {
            var f = new EntryFixture(); f.BeginNorth(count);
            f.Tick();
            check(f.Runtime.Events.SequenceEqual(new[] { "check-north", "prepare", "tp-5574" }), "NW teleport first");
            f.Tick(5000); check(f.Runtime.Teleports == 1, "accepted teleport is not resent");
            f.World = f.World with { Position = EntryTreasureCoordinator.OuterPosition }; f.Tick();
            check(f.Runtime.Events.Last() == "outer", "outer only after NW arrival");
            f.CompleteRing();
            check(f.Engine.Phase == EntryPhase.TeleportInner, "outer real return gates center teleport");
            f.Tick(); check(f.Runtime.Events.Last() == "tp-5575", "center second");
            f.World = f.World with { Position = EntryTreasureCoordinator.InnerPosition }; f.Tick();
            check(f.Runtime.Events.Last() == "inner", "inner only after center arrival");
            f.CompleteRing();
            check(f.Engine.Phase == EntryPhase.Completed && f.Pulse() == 2 && f.Pulse() == 0, "one completed pass");
            check(f.Runtime.Events.SequenceEqual(new[] { "check-north", "prepare", "tp-5574", "outer", "tp-5575", "inner", "release" }), "no duplicate or reordered work");
        });
        run("north below caps never starts DR travel", () =>
        {
            var f = new EntryFixture(); f.BeginNorth(new(7, 29));
            check(f.Engine.Phase == EntryPhase.Completed && f.Runtime.Teleports == 0, "both below caps skips");
        });
        run("north failed or missing survey never implies full", () =>
        {
            var f = new EntryFixture(); f.Pulse(); f.Tick();
            f.Runtime.Work = new(false, false, "missing receipt", null); f.Tick();
            check(f.Pulse() == 3 && f.Runtime.Teleports == 0, "fail closed without receipt");
        });
        run("pot stays held while a counted survey waits for support Samurai confirmation", () =>
        {
            foreach (var territory in new[] { Ids.Territory, Ids.NorthTerritory })
            foreach (var count in new TreasureCount[] { new(0, 0), new(8, 30) })
            {
                var f = new EntryFixture(territory); f.Pulse(); f.Tick();
                var survey = new TreasureFixture(); survey.World = survey.World with { Territory = territory };
                survey.Start(mode: territory == Ids.NorthTerritory ? TreasureStartMode.SurveyOnly : TreasureStartMode.CheckFullness);
                survey.Tick(); survey.Reply(count); survey.Tick();
                f.Runtime.Work = EntryWork.From(survey.Engine);
                f.Tick();
                check(f.Pulse() == 1 && f.Runtime.Teleports == 0 && !f.Runtime.Events.Contains("prepare"),
                    "count alone does not release pot or start north DR");
                survey.ConfirmSamurai();
                f.Runtime.Work = EntryWork.From(survey.Engine);
                f.Tick();
                check(f.Engine.Phase == (!count.Full ? EntryPhase.Completed :
                    territory == Ids.NorthTerritory ? EntryPhase.TeleportOuter : EntryPhase.SouthRoute),
                    "confirmed job allows correct no-run, north teleport or south patrol continuation");
            }
        });
        run("north teleport refuses wrong position and times out without launching a route", () =>
        {
            var f = new EntryFixture(); f.BeginNorth(new(8, 0)); f.Tick();
            f.World = f.World with { Position = EntryTreasureCoordinator.OuterPosition + new System.Numerics.Vector3(0, 60, 0) };
            f.Tick(91_000);
            check(f.Pulse() == 3 && !f.Runtime.Events.Contains("outer"), "wrong height is not arrival");
        });
        run("north teleport keeps pot held and updates approach while combat blocks interaction", () =>
        {
            var f = new EntryFixture(); f.BeginNorth(new(8, 0)); f.Tick();
            var updates = 0; f.Runtime.TravelBusy = true;
            f.Runtime.TeleportUpdate = _ => updates++;
            f.World = f.World with { InCombat = true }; f.Tick();
            check(updates == 1 && f.Pulse() == 1 && f.Runtime.Teleports == 1,
                "approach can stop movement during combat without another request or releasing pot");
            f.World = f.World with { InCombat = false, Position = EntryTreasureCoordinator.OuterPosition }; f.Tick();
            check(!f.Runtime.Events.Contains("outer"), "arrival does not launch a route while teleport owns movement");
            f.Runtime.TravelBusy = false; f.Tick();
            check(f.Engine.Phase == EntryPhase.Outer, "actual arrival and released teleport allow route");
        });
        run("north approach failure releases owned work without launching a ring", () =>
        {
            var f = new EntryFixture(); f.BeginNorth(new(8, 0)); f.Tick();
            f.Runtime.TeleportUpdate = _ => throw new InvalidOperationException("approach timeout");
            f.Tick();
            check(f.Pulse() == 3 && f.Runtime.Releases == 1 && !f.Runtime.Events.Contains("outer"),
                "approach error reaches coordinator cleanup and cannot count as arrival");
        });
        run("aborted DR task does not launch the next ring", () =>
        {
            var f = new EntryFixture(); f.BeginOuter(); f.Tick();
            f.Runtime.Route = new(false, 0, 0); f.Tick();
            check(f.Engine.Phase == EntryPhase.Failed && !f.Runtime.Events.Contains("tp-5575"), "empty queue alone not successful");
        });
        run("fake base arrival without route return evidence does not complete", () =>
        {
            var f = new EntryFixture(); f.BeginOuter(); f.Tick();
            f.Runtime.Route = new(false, 0, 0); f.World = f.World with { Position = EntryTreasureCoordinator.NorthBase }; f.Tick();
            check(f.Pulse() == 3, "must observe real return after queue drained");
        });
        run("north no-progress guard cancels only owned work", () =>
        {
            var f = new EntryFixture(); f.BeginOuter(); f.Tick(); f.Tick(91_000);
            check(f.Pulse() == 3 && f.Runtime.Releases == 1, "bounded route wait and cleanup");
        });
        run("full inventory stops a north route before further collection", () =>
        {
            var f = new EntryFixture(); f.BeginOuter(); f.World = f.World with { FreeSlots = 0 }; f.Tick();
            check(f.Pulse() == 3 && f.Runtime.Releases == 1, "do not keep targeting uncollectable boxes");
        });
        run("a stuck loading screen cannot indefinitely refresh route progress", () =>
        {
            var f = new EntryFixture(); f.BeginOuter();
            f.Runtime.Route = new(true, 0, 37); f.World = f.World with { BetweenAreas = true }; f.Tick(); f.Tick(91_000);
            check(f.Pulse() == 3 && f.Runtime.Releases == 1, "loading evidence is counted once");
        });
        run("death releases route and lets pot perform its existing return logic", () =>
        {
            var f = new EntryFixture(); f.BeginOuter(); f.World = f.World with { Dead = true }; f.Tick();
            check(f.Pulse() == 4 && !f.Engine.Busy && f.Runtime.Releases == 1, "interrupted not failed/stop pot");
            check(f.Pulse() == 0, "no restart while dead");
        });
        run("stop disables entry and cancels current route", () =>
        {
            var f = new EntryFixture(); f.BeginOuter();
            check(f.Engine.Pulse(false, false, f.World) == 0 && !f.Engine.Enabled && f.Runtime.Releases == 1, "stop cleans once");
            f.Tick(); check(f.Runtime.Events.Count(x => x == "inner") == 0, "no continuation after stop");
        });
        run("lost pot heartbeat cancels owned route", () =>
        {
            var f = new EntryFixture(); f.BeginOuter(); f.Clock += 4000; f.Engine.Tick(f.World);
            check(!f.Engine.Busy && !f.Engine.Enabled && f.Runtime.Releases == 1, "unload watchdog");
        });
        run("leaving north cancels before south gets a separate check", () =>
        {
            var f = new EntryFixture(); f.BeginOuter();
            f.Engine.TerritoryChanged(Ids.Territory); f.World = f.World with { Territory = Ids.Territory };
            check(f.Pulse() == 4 && f.Runtime.Releases == 1, "leave cancels");
            check(f.Pulse() == 1, "south pending preserved");
        });
    }
}

sealed class EntryFixture(uint territory = Ids.NorthTerritory)
{
    public long Clock;
    public WorldSnapshot World = new() { LoggedIn = true, CharacterId = 1, Territory = territory, InventoryReady = true,
        FreeSlots = 10, Position = EntryTreasureCoordinator.NorthBase };
    public readonly FakeEntryRuntime Runtime = new();
    private EntryTreasureCoordinator? engine;
    public EntryTreasureCoordinator Engine => engine ??= new(Runtime, () => Clock, _ => { });
    public int Pulse() => Engine.Pulse(true, true, World);
    public void Tick(long ms = 100) { Clock += ms; Pulse(); Engine.Tick(World); }
    public void BeginNorth(TreasureCount count)
    {
        Pulse(); Tick(); Runtime.Work = new(false, true, "survey", count); Tick();
    }
    public void BeginSouthRoute()
    {
        Pulse(); Tick(); Runtime.Work = new(true, false, "south patrol", new(3, 30), true); Tick();
    }
    public void BeginOuter()
    {
        BeginNorth(new(8, 0)); Tick(); World = World with { Position = EntryTreasureCoordinator.OuterPosition }; Tick();
    }
    public void CompleteRing()
    {
        Runtime.Route = new(true, 0, 38); World = World with { CastingActionId = Ids.DemiReturn, Casting = true }; Tick();
        World = World with { BetweenAreas = true }; Tick();
        Runtime.Route = new(false, 0, 0); World = World with { BetweenAreas = false, Casting = false, CastingActionId = 0,
            Position = EntryTreasureCoordinator.NorthBase }; Tick();
    }
}
sealed class FakeEntryRuntime : IEntryTreasureActions
{
    public bool OtherRunning { get; set; }
    public bool North;
    public int Checks, Teleports, Releases;
    public EntryWork Work = new(true, false, "checking", null);
    public DrRouteState Route = new(true, 38, 38);
    public List<string> Events = [];
    public bool BeginCheck(bool north) { North = north; Checks++; Events.Add(north ? "check-north" : "check-south"); return true; }
    public EntryWork CheckState => Work;
    public void PrepareNorth() => Events.Add("prepare");
    public bool Teleport(uint id, WorldSnapshot world) { Events.Add("tp-" + id); Teleports++; return true; }
    public Action<WorldSnapshot>? TeleportUpdate;
    public bool TravelBusy;
    public void UpdateTeleport(WorldSnapshot world) => TeleportUpdate?.Invoke(world);
    public bool TeleportBusy => TravelBusy;
    public bool StartRoute(bool outer) { Events.Add(outer ? "outer" : "inner"); Route = new(true, outer ? 38 : 30, outer ? 38 : 30); return true; }
    public DrRouteState RouteState => Route;
    public void StopOwned() { Releases++; Events.Add("release"); }
}
