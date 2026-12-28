using System.Numerics;
using AutoCarrot.Core;

internal static class TreasureChecks
{
    public static void RunAll(Action<string, Action> run, Action<bool, string> check)
    {
        run("north survey accepts only a fresh skill receipt and never starts the south route", () =>
        {
            var f = new TreasureFixture(); f.World = f.World with { Territory = Ids.NorthTerritory };
            f.Count = new(8, 30); f.Revision = 100;
            check(!f.Start(mode: TreasureStartMode.DirectPatrol) && !f.Start(), "north cannot launch either south patrol mode");
            check(f.Start([], TreasureStartMode.SurveyOnly), "north survey needs no south route");
            f.Tick(); f.Tick();
            check(f.Actions.Sights == 1 && f.Engine.Running && f.Engine.Survey == null, "old count ignored");
            f.Reply(new(8, 0)); f.Tick();
            check(f.Engine.Phase == TreasurePhase.RestoringSamurai && f.Actions.SamuraiChanges == 1, "north waits for Samurai after receipt");
            f.ConfirmSamurai();
            check(f.Engine.Phase == TreasurePhase.Completed && f.Engine.Survey == new TreasureCount(8, 0), "fresh north result returned");
            check(f.Runtime.Moves == 0 && f.Actions.Opens == 0 && f.Game.Returns == 0, "survey leaves north travel to DR coordinator");
        });
        run("north survey cannot use a result after changing islands", () =>
        {
            var f = new TreasureFixture(); f.World = f.World with { Territory = Ids.NorthTerritory };
            check(f.Start([], TreasureStartMode.SurveyOnly), "survey started"); f.Tick();
            f.World = f.World with { Territory = Ids.Territory }; f.Reply(new(8, 30)); f.Tick();
            check(f.Engine.Phase == TreasurePhase.Error && f.Engine.Survey == null, "cross-island receipt rejected");
        });
        run("treasure route includes every silver and bronze candidate exactly once", () =>
        {
            var cycle = TreasureRoute.Load();
            check(cycle.Count == 68 && cycle.Select(p => p.Id).Distinct().Count() == 68, "complete unique candidate set");
            check(cycle.Count(p => p.Kind == CofferKind.Silver) == 8 && cycle.Count(p => p.Kind == CofferKind.Bronze) == 60, "both types included");
            check(Math.Abs(TreasureRoute.CycleLength(cycle) - 12625.155193700937) < 1e-6, "matches solved optimum");
        });
        run("treasure entry chooses the cheapest break and direction of the fixed cycle", () =>
        {
            var cycle = TreasureRoute.Load();
            foreach (var origin in new[] { Vector3.Zero, new(-700, 200, 400), new(300, -20, -700) })
            {
                var route = TreasureRoute.From(cycle, origin);
                double Cost(IReadOnlyList<TreasurePoint> p) => TreasureRoute.Distance(origin, p[0].Position) +
                    p.Zip(p.Skip(1), (a, b) => TreasureRoute.Distance(a.Position, b.Position)).Sum();
                var cost = Cost(route);
                for (var start = 0; start < cycle.Count; start++)
                    foreach (var direction in new[] { 1, -1 })
                    {
                        var alternative = Enumerable.Range(0, cycle.Count).Select(i => cycle[(start + i * direction + cycle.Count) % cycle.Count]).ToArray();
                        check(cost <= Cost(alternative) + 1e-6, "minimum among all cycle cuts/directions");
                    }
                check(route.Select(p => p.Id).Order().SequenceEqual(cycle.Select(p => p.Id).Order()), "no candidate lost or duplicated");
                check(route.SequenceEqual(TreasureRoute.From(cycle, origin with { Y = -999 })), "height cannot change horizontal entry");
            }
        });
        run("treasure fullness is silver OR bronze and rejects invalid counts", () =>
        {
            check(new TreasureCount(8, 0).Full && new TreasureCount(0, 30).Full, "either cap triggers");
            check(!new TreasureCount(7, 29).Full && !new TreasureCount(0, 0).Full, "neither full");
            check(!new TreasureCount(9, 30).Full && !new TreasureCount(8, -1).Full, "invalid receipts cannot trigger");
        });
        run("south entry waits for loading and triggers once, never on hot reload or Demi Return", () =>
        {
            var s = TreasureFixture.ValidWorld;
            var hot = new SouthHornEntryGate(Ids.Territory, true);
            check(!hot.Consume(s, true, false), "hot reload is not entry");
            var gate = new SouthHornEntryGate(0, true);
            gate.TerritoryChanged(Ids.Territory);
            check(!gate.Consume(s with { BetweenAreas = true }, true, false), "loading waits");
            check(gate.Consume(s, true, false) && !gate.Consume(s, true, false), "exactly one scan");
            gate.TerritoryChanged(Ids.Territory);
            gate.Consume(s with { BetweenAreas = true }, true, false);
            check(!gate.Consume(s, true, false), "same-island loading is not a new run");
            gate.TerritoryChanged(1); gate.TerritoryChanged(Ids.Territory);
            check(gate.Consume(s, true, false), "reentry re-arms");
        });
        run("entry waits for the carrot task and respects stop and disable", () =>
        {
            var s = TreasureFixture.ValidWorld;
            var gate = new SouthHornEntryGate(0, true);
            gate.TerritoryChanged(Ids.Territory);
            check(!gate.Consume(s, true, true) && gate.Pending, "never start a second owner");
            check(gate.Consume(s, true, false), "deferred entry after other task finishes");
            gate.TerritoryChanged(1); gate.TerritoryChanged(Ids.Territory); gate.Cancel();
            check(!gate.Consume(s, true, false), "stop cancels pending start");
            gate.TerritoryChanged(1); gate.TerritoryChanged(Ids.Territory);
            check(!gate.Consume(s, false, false) && !gate.Consume(s, true, false), "disabled visit not replayed");
        });
        run("entry clears old visit on logout and ignores North Horn", () =>
        {
            var gate = new SouthHornEntryGate(Ids.Territory, true);
            gate.Consume(new(), true, false);
            check(gate.Consume(TreasureFixture.ValidWorld, true, false), "login into an island is a new visit");
            gate.TerritoryChanged(1300);
            check(!gate.Consume(TreasureFixture.ValidWorld with { Territory = 1300 }, true, false), "other territory ignored");
            var f = new TreasureFixture(); f.World = f.World with { Territory = 1300 };
            check(!f.Start(), "manual start outside South Horn rejected");
        });
        run("localized treasure toast parser handles parameter order and rejects malformed receipts", () =>
        {
            var cn = new TreasureSightText("发现银宝箱<num(1)>个，铜宝箱<num(2)>个。", "没有发现宝箱。");
            check(cn.Parse("发现银宝箱8个，铜宝箱12个。") == new TreasureCount(8, 12), "Chinese template");
            check(cn.Parse("没有发现宝箱。") == new TreasureCount(0, 0), "empty receipt");
            check(cn.Parse("发现银宝箱9个，铜宝箱30个。") == null && cn.Parse("其他提示8/30") == null, "reject invalid or unrelated text");
            var reverse = new TreasureSightText("Bronze: <num(2)>; Silver: <num(1)>", "None");
            check(reverse.Parse("Bronze: 30; Silver: 1") == new TreasureCount(1, 30), "parameter identity survives localization order");
            check(new TreasureSightText("", "").Parse("") == null, "missing templates cannot match everything");
        });
        run("installed Chinese game log templates preserve local number expressions", () =>
        {
            // Read from this machine's CN SqPack on 2026-10-18 with ToMacroString.
            var parser = new TreasureSightText("在当前区域中感知到了<num(lnum1)>个银宝箱、<num(lnum2)>个铜宝箱……！", "当前区域现在似乎没有宝箱……");
            check(parser.Parse("在当前区域中感知到了8个银宝箱、0个铜宝箱……！") == new TreasureCount(8, 0), "actual silver-full CN text");
            check(parser.Parse("在当前区域中感知到了2个银宝箱、30个铜宝箱……！") == new TreasureCount(2, 30), "actual bronze-full CN text");
            check(parser.Parse("当前区域现在似乎没有宝箱……") == new TreasureCount(0, 0), "actual empty CN text");
        });
        run("direct patrol skips Freelancer and sight regardless of missing or nonfull counts", () =>
        {
            foreach (var count in new TreasureCount?[] { null, new(0, 0), new(7, 29) })
            {
                var f = new TreasureFixture { Job = 2, Unlocked = false, SightReady = false, Count = count };
                var points = TreasureRoute.Load();
                check(f.Start(points, TreasureStartMode.DirectPatrol), "manual start accepted without survey");
                check(f.Engine.Phase == TreasurePhase.Mounting && f.Engine.Survey == null &&
                    f.Engine.Route.SequenceEqual(TreasureRoute.From(points, f.Runtime.Position)), "same complete optimized route, no assumed count");
                f.Tick(); f.Tick();
                check(f.Runtime.Leased && f.Runtime.Moves > 0 && f.Actions.Changes == 0 && f.Actions.Sights == 0 && f.Actions.SamuraiChanges == 0,
                    "starts patrol without waiting for job or skill");
            }
        });
        run("direct patrol retains the current mount or waits for a new mount before moving", () =>
        {
            foreach (var mounted in new[] { false, true })
            {
                var f = new TreasureFixture(); f.Options.AutoMount = true; f.World = f.World with { Mounted = mounted };
                f.Start(mode: TreasureStartMode.DirectPatrol); f.Tick();
                if (!mounted)
                {
                    check(f.Game.Mounts == 1 && f.Runtime.Moves == 0, "mount confirmation required");
                    f.Tick(1000); check(f.Game.Mounts == 1 && !f.Runtime.Leased, "no duplicate mount or early movement");
                    f.World = f.World with { Mounted = true }; f.Tick();
                }
                var before = f.Runtime.Position; f.Tick();
                check(f.Runtime.Leased && TreasureRoute.Distance(before, f.Runtime.Position) <= 2.4001,
                    "mounted movement respects DR frame budget");
                check(f.Game.Dismounts == 0 && f.Game.Mounts == (mounted ? 0 : 1) && f.Actions.Sights == 0,
                    "no unnecessary dismount or scan");
            }
        });
        run("direct patrol refuses invalid location unavailable DR and duplicate starts", () =>
        {
            foreach (var mutate in new Func<WorldSnapshot, WorldSnapshot>[] {
                s => s with { LoggedIn = false }, s => s with { CharacterId = 0 },
                s => s with { Territory = 1300 }, s => s with { BetweenAreas = true }, s => s with { Dead = true } })
            {
                var f = new TreasureFixture(); f.World = mutate(f.World);
                check(!f.Start(mode: TreasureStartMode.DirectPatrol) && !f.Engine.Running && !f.Runtime.Leased,
                    "invalid start cannot control movement");
            }
            foreach (var ready in new[] { false, true })
            {
                var f = new TreasureFixture(); f.Runtime.Ready = ready; f.Runtime.Occupied = true;
                check(!f.Start(mode: TreasureStartMode.DirectPatrol) && !f.Engine.Running && f.Runtime.Moves == 0,
                    "missing or occupied DR rejected");
            }
            var active = new TreasureFixture(); active.Start(mode: TreasureStartMode.DirectPatrol); active.Tick(); active.Tick();
            var route = active.Engine.Route; var moves = active.Runtime.Moves;
            check(!active.Start(mode: TreasureStartMode.DirectPatrol) && active.Engine.Route == route &&
                active.Runtime.Leased && active.Runtime.Moves == moves, "duplicate click cannot reset a running task");
        });
        run("direct patrol preserves combat loading inventory pause and stop protections", () =>
        {
            foreach (var mutate in new Func<WorldSnapshot, WorldSnapshot>[] {
                s => s with { InCombat = true }, s => s with { Busy = true },
                s => s with { InventoryReady = false }, s => s with { Casting = true } })
            {
                var f = new TreasureFixture(); f.Options.AutoMount = true; f.World = mutate(f.World);
                f.Start(mode: TreasureStartMode.DirectPatrol); f.Tick();
                check(f.Game.Mounts == 0 && f.Runtime.Moves == 0 && f.Engine.Running, "blocked state waits without acting");
                f.World = TreasureFixture.ValidWorld with { Mounted = true }; f.Tick(); f.Tick();
                check(f.Runtime.Leased && f.Runtime.Moves > 0, "continues after actual recovery");
                f.Engine.SetPaused(true); f.Tick(); check(!f.Runtime.Leased, "pause releases movement");
                f.Engine.SetPaused(false); f.Tick(); check(f.Runtime.Leased, "resume continues patrol");
                f.Engine.Stop(); f.Tick(); check(!f.Runtime.Leased && !f.Engine.Running && f.Game.Returns == 0, "stop releases without return");
            }
            var full = new TreasureFixture(); full.World = full.World with { FreeSlots = 0 };
            full.Start(mode: TreasureStartMode.DirectPatrol); full.Tick();
            check(full.Engine.Phase == TreasurePhase.Error && full.Runtime.Moves == 0 && full.Game.Mounts == 0,
                "direct start cannot bypass full inventory");
        });
        run("entry dismounts and waits for actual Freelancer before casting", () =>
        {
            var f = new TreasureFixture(); f.World = f.World with { Mounted = true }; f.Job = 2; f.Start(); f.Tick();
            check(f.Game.Dismounts == 1 && f.Actions.Changes == 0 && f.Actions.Sights == 0, "dismount first");
            f.World = f.World with { Mounted = false }; f.Tick(2100);
            check(f.Actions.Changes == 1 && f.Actions.Sights == 0, "request Freelancer but do not assume changed");
            f.Job = 0; f.Tick(2100);
            check(f.Actions.Sights == 1 && f.Runtime.Moves == 0, "cast only on observed Freelancer");
        });
        run("entry refuses locked sight and does not move during cooldown", () =>
        {
            var f = new TreasureFixture(); f.Unlocked = false; f.Start(); f.Tick();
            check(f.Engine.Phase == TreasurePhase.Error && f.Actions.Sights == 0, "unlocked requirement");
            f = new(); f.SightReady = false; f.Start(); f.Tick(90_000);
            check(f.Engine.Running && f.Actions.Sights == 0 && !f.Runtime.Leased, "cooldown waiting is stationary");
            f.SightReady = true; f.Tick(); check(f.Actions.Sights == 1, "cast when ready");
        });
        run("old treasure counts cannot start a new run", () =>
        {
            var f = new TreasureFixture(); f.Count = new(8, 30); f.Revision = 7; f.Start(); f.Tick(); f.Tick();
            check(f.Engine.Phase == TreasurePhase.Surveying && f.Game.Mounts == 0 && !f.Runtime.Leased, "old full receipt ignored");
            check(f.Actions.SamuraiChanges == 0, "old receipt cannot change to Samurai");
            f.Revision++; f.Tick(); f.ConfirmSamurai();
            check(f.Engine.Phase == TreasurePhase.Mounting, "new receipt and confirmed Samurai start run");
        });
        run("unfilled or empty scan ends entry without mounting or moving", () =>
        {
            foreach (var count in new[] { new TreasureCount(7, 29), new TreasureCount(0, 0) })
            {
                var f = new TreasureFixture(); f.Start(); f.Tick(); f.Reply(count); f.Tick(); f.ConfirmSamurai();
                check(f.Engine.Phase == TreasurePhase.Completed && f.Game.Mounts == 0 && f.Runtime.Moves == 0 && f.Game.Returns == 0, "do nothing after nonfull check");
            }
        });
        run("either full treasure type starts only after mounted state is observed", () =>
        {
            foreach (var count in new[] { new TreasureCount(8, 0), new TreasureCount(0, 30) })
            {
                var f = new TreasureFixture(); f.Options.AutoMount = true;
                f.Start(); f.Tick(); f.Reply(count); f.Tick(); f.ConfirmSamurai(); f.Tick();
                check(f.Game.Mounts == 1 && f.Runtime.Moves == 0, "wait mount acknowledgement");
                f.Tick(2000); check(f.Game.Mounts == 1, "do not spam accepted mount request");
                f.World = f.World with { Mounted = true }; f.Tick(); f.Tick();
                check(f.Runtime.Leased && f.Runtime.Moves > 0, "move after mounted flag");
            }
        });
        run("mount failure is bounded and does not fall back to a faster teleport", () =>
        {
            var f = new TreasureFixture(); f.Options.AutoMount = true; f.Game.MountResult = false;
            f.Start(); f.Tick(); f.Reply(new(8, 0)); f.Tick(); f.ConfirmSamurai();
            for (var i = 0; i < 4; i++) f.Tick(2100);
            check(f.Game.Mounts == 3 && f.Engine.Phase == TreasurePhase.Error && f.Runtime.Moves == 0, "bounded mount failure");
        });
        run("sight native failure can still accept a delayed real receipt", () =>
        {
            var f = new TreasureFixture(); f.Actions.SightResult = false; f.Start(); f.Tick(); f.Tick(5000);
            check(f.Actions.Sights == 1 && f.Engine.Phase == TreasurePhase.Surveying, "no early retry");
            f.Reply(new(8, 0)); f.Tick(); f.ConfirmSamurai(); check(f.Engine.Phase == TreasurePhase.Mounting, "real result wins");
        });
        run("missing or invalid sight result never starts movement", () =>
        {
            var f = new TreasureFixture(); f.Start(); f.Tick(); f.Reply(new(99, 30));
            for (var i = 0; i < 4; i++) f.Tick(15_100);
            check(f.Engine.Phase == TreasurePhase.Error && f.Actions.Sights == 3 && f.Runtime.Moves == 0, "bounded retries, no invalid trigger");
        });
        run("both islands wait for confirmed Samurai after every valid fullness result", () =>
        {
            foreach (var territory in new[] { Ids.Territory, Ids.NorthTerritory })
            foreach (var count in new TreasureCount[] { new(0, 0), new(7, 29), new(8, 0), new(0, 30), new(8, 30) })
            {
                var f = new TreasureFixture(); f.World = f.World with { Territory = territory }; f.Options.AutoMount = true;
                f.Start(mode: territory == Ids.NorthTerritory ? TreasureStartMode.SurveyOnly : TreasureStartMode.CheckFullness);
                f.Tick(); f.Reply(count); f.Tick();
                check(f.Engine.Phase == TreasurePhase.RestoringSamurai && f.Engine.Running &&
                    f.Engine.Survey == count && f.Actions.SamuraiChanges == 1, "receipt starts restoration while check remains running");
                f.Tick(1000);
                check(f.Engine.Running && f.Actions.SamuraiChanges == 1 &&
                    f.Game.Mounts == 0 && f.Runtime.Moves == 0 && f.Game.Returns == 0, "native acceptance cannot release pot or start movement");
                f.ConfirmSamurai();
                check(f.Engine.Phase == (territory == Ids.Territory && count.Full ? TreasurePhase.Mounting : TreasurePhase.Completed),
                    "confirmed support Samurai releases the correct continuation");
                check(f.Actions.Sights == 1 && f.Actions.Changes == 0 && f.Actions.SamuraiChanges == 1,
                    "does not recast sight or request Freelancer after restoration");
            }
        });
        run("Samurai restoration keeps the accepted count and accepts delayed server confirmation", () =>
        {
            var f = new TreasureFixture(); f.Actions.SamuraiResult = false;
            f.Start(); f.Tick(); f.Reply(new(8, 0)); f.Tick();
            f.Reply(new(0, 0)); f.Job = 2; f.Tick(2100);
            check(f.Engine.Phase == TreasurePhase.RestoringSamurai && f.Actions.SamuraiChanges == 2 &&
                f.Actions.Changes == 0 && f.Actions.Sights == 1, "retry target job without switching back to Freelancer");
            f.ConfirmSamurai();
            check(f.Engine.Phase == TreasurePhase.Mounting && f.Engine.Survey == new TreasureCount(8, 0),
                "actual job wins over native return and later unrelated count");
        });
        run("unacknowledged Samurai changes are throttled and stop before continuing", () =>
        {
            foreach (var accepted in new[] { false, true })
            {
                var f = new TreasureFixture(); f.Actions.SamuraiResult = accepted;
                f.Start(); f.Tick(); f.Reply(new(8, 30)); f.Tick();
                for (var i = 0; i < 19; i++) f.Tick();
                check(f.Actions.SamuraiChanges == 1 && f.Engine.Running, "requests are not sent every frame");
                f.Tick(); check(f.Actions.SamuraiChanges == 2, "retry after two seconds");
                for (var i = 0; i < 14; i++) f.Tick(2000);
                check(f.Engine.Phase == TreasurePhase.Error && f.Actions.SamuraiChanges == 15 &&
                    f.Game.Mounts == 0 && f.Runtime.Moves == 0 && f.Actions.Sights == 1, "thirty second deadline without false completion");
                var attempts = f.Actions.SamuraiChanges; f.Job = Ids.SupportSamurai; f.Tick();
                check(f.Engine.Phase == TreasurePhase.Error && f.Actions.SamuraiChanges == attempts, "late state cannot restart failed run");
            }
        });
        run("locked Samurai or missing job state cannot falsely finish a check", () =>
        {
            var locked = new TreasureFixture { SamuraiUnlocked = false };
            locked.Start(); locked.Tick(); locked.Reply(new(0, 0)); locked.Tick();
            check(locked.Engine.Phase == TreasurePhase.Error && locked.Actions.SamuraiChanges == 0 &&
                locked.Engine.Status.Contains("尚未解锁"), "locked support job explains failure without invalid request");
            var missing = new TreasureFixture();
            missing.Start(); missing.Tick(); missing.Reply(new(0, 0)); missing.Tick();
            missing.JobReady = false; missing.Job = Ids.SupportSamurai; missing.Tick(1000);
            check(missing.Engine.Phase == TreasurePhase.RestoringSamurai, "unready job state cannot confirm Samurai");
            missing.Tick(29_000);
            check(missing.Engine.Phase == TreasurePhase.Error && missing.Runtime.Moves == 0, "missing state also times out");
        });
        run("restoration respects pause combat loading casting and movement restrictions", () =>
        {
            foreach (var mutate in new Func<WorldSnapshot, WorldSnapshot>[] {
                s => s with { InCombat = true }, s => s with { BetweenAreas = true }, s => s with { Busy = true },
                s => s with { InventoryReady = false }, s => s with { Casting = true },
                s => s with { Moving = true }, s => s with { MovementRestricted = true } })
            {
                var f = new TreasureFixture(); f.Start(); f.Tick(); f.Reply(new(7, 29)); f.Tick();
                f.World = mutate(f.World); f.Tick(2100);
                check(f.Actions.SamuraiChanges == 1 && f.Engine.Running && f.Runtime.Moves == 0, "blocked state sends no switch or movement");
                f.World = TreasureFixture.ValidWorld; f.ConfirmSamurai();
                check(f.Engine.Phase == TreasurePhase.Completed, "actual recovery then confirmation resumes");
            }
            var paused = new TreasureFixture(); paused.Start(); paused.Tick(); paused.Reply(new(0, 0)); paused.Tick();
            paused.Engine.SetPaused(true); paused.Tick(60_000); paused.Job = Ids.SupportSamurai; paused.Tick();
            check(paused.Engine.Phase == TreasurePhase.RestoringSamurai && paused.Actions.SamuraiChanges == 1, "paused check does not release pot");
            paused.Engine.SetPaused(false); paused.Tick();
            check(paused.Engine.Phase == TreasurePhase.Completed, "pause time does not consume active restoration timeout");
        });
        run("restoration dismounts if necessary and waits for the actual support job", () =>
        {
            var f = new TreasureFixture(); f.Start(); f.Tick(); f.Reply(new(8, 0)); f.Tick();
            f.World = f.World with { Mounted = true }; f.Tick(2100);
            check(f.Game.Dismounts == 1 && f.Actions.SamuraiChanges == 1 && f.Game.Mounts == 0, "mounted recovery dismounts before another request");
            f.World = f.World with { Mounted = false }; f.Tick(2100);
            check(f.Actions.SamuraiChanges == 2 && f.Engine.Phase == TreasurePhase.RestoringSamurai, "dismounted retry still needs real job");
            f.ConfirmSamurai(); check(f.Engine.Phase == TreasurePhase.Mounting, "patrol only after job observed");
        });
        run("stopped or invalidated restoration never performs a delayed switch", () =>
        {
            foreach (var mutate in new Func<WorldSnapshot, WorldSnapshot>[] {
                s => s with { Dead = true }, s => s with { LoggedIn = false },
                s => s with { Territory = Ids.NorthTerritory }, s => s with { CharacterId = 2 } })
            {
                var f = new TreasureFixture(); f.Start(); f.Tick(); f.Reply(new(8, 0)); f.Tick();
                f.World = mutate(f.World); f.Tick(2100);
                check(f.Engine.Phase == TreasurePhase.Error && f.Actions.SamuraiChanges == 1 && f.Runtime.Moves == 0, "invalid run releases control");
            }
            var stopped = new TreasureFixture(); stopped.Start(); stopped.Tick(); stopped.Reply(new(0, 0)); stopped.Tick();
            stopped.Engine.Stop(); stopped.Tick(3000);
            check(stopped.Engine.Phase == TreasurePhase.Idle && stopped.Actions.SamuraiChanges == 1, "no background switch after stop");
        });
        run("north job restoration does not require south navigation and south failure still restores first", () =>
        {
            foreach (var territory in new[] { Ids.Territory, Ids.NorthTerritory })
            {
                var f = new TreasureFixture(); f.World = f.World with { Territory = territory }; f.Runtime.Ready = false;
                f.Start(mode: territory == Ids.NorthTerritory ? TreasureStartMode.SurveyOnly : TreasureStartMode.CheckFullness);
                f.Tick(); f.Reply(new(8, 0)); f.Tick(); f.ConfirmSamurai();
                check(f.Engine.Phase == (territory == Ids.NorthTerritory ? TreasurePhase.Completed : TreasurePhase.Error) &&
                    f.Job == Ids.SupportSamurai && f.Runtime.Moves == 0, "restore support job before navigation outcome");
            }
        });
        run("empty treasure points advance in the same frame", () =>
        {
            var f = new TreasureFixture(); f.Begin([P(1, 0), P(2, 5), P(3, 100)]);
            // Entry rotation may start at the other end; put the player at its first two nearby centers.
            var near = f.Engine.Route.Where(p => p.Position.X < 20).ToArray();
            check(near.Length == 2, "fixture contains adjacent points");
            f.Tick();
            check(f.Engine.RouteIndex == 2 && f.Runtime.Moves == 1, "no per-empty-point delay");
        });
        run("coffer opens mounted underground and requires an opened flag", () =>
        {
            var f = new TreasureFixture(); f.World = f.World with { Mounted = true }; f.Options.AutoMount = true;
            // The entry check must occur on foot; mounting follows the reply.
            f.World = f.World with { Mounted = false }; f.Start(); f.Tick(); f.Reply(new(8, 0)); f.Tick(); f.ConfirmSamurai();
            f.World = f.World with { Mounted = true }; f.Tick();
            var chest = C(1, 40, CofferKind.Silver); f.Coffers = [chest];
            f.Until(() => f.Actions.Opens > 0);
            check(f.Runtime.Position.Y == -20 && f.World.Mounted && f.Game.Dismounts == 0, "no surface/dismount interaction");
            check(f.Engine.OpenedSilver == 0 && f.Game.Uses == 0 && f.Game.Interacts == 0, "native request alone does not count and carrot untouched");
            f.Coffers = [chest with { Opened = true }]; f.Tick(); f.Tick();
            check(f.Engine.OpenedSilver == 1 && f.Actions.Opens == 1, "exactly one confirmed open");
        });
        run("coffer disappearance is not claimed as a successful open", () =>
        {
            var f = new TreasureFixture(); f.Begin(); f.Coffers = [C(2, 1, CofferKind.Bronze)];
            f.Until(() => f.Actions.Opens > 0); f.Coffers = []; f.Tick(4000);
            check(f.Engine.OpenedBronze == 0 && f.Engine.Skipped == 1, "unconfirmed disappearance tracked separately");
        });
        run("coffer retries are bounded and handled target cannot cause an infinite detour", () =>
        {
            var f = new TreasureFixture(); f.Begin(); f.Coffers = [C(2, 1, CofferKind.Bronze)];
            f.Until(() => f.Actions.Opens > 0);
            for (var i = 0; i < 5; i++) f.Tick(2100);
            check(f.Actions.Opens == 5 && f.Engine.Skipped == 1 && f.Engine.Phase == TreasurePhase.Traveling, "skip after five attempts");
            f.Tick(); check(f.Actions.Opens == 5, "do not reacquire failed coffer");
        });
        run("a preopened coffer is not opened or counted again", () =>
        {
            var f = new TreasureFixture(); f.Begin(); f.Coffers = [C(2, 1, CofferKind.Bronze) with { Opened = true }]; f.Tick();
            check(f.Actions.Opens == 0 && f.Engine.OpenedBronze == 0, "ignore preopened target");
        });
        run("combat and manual pause release the underground lease and preserve route", () =>
        {
            var f = new TreasureFixture(); f.Begin(); f.Tick(); var index = f.Engine.RouteIndex;
            check(f.Runtime.Leased, "started underground");
            f.World = f.World with { InCombat = true }; f.Tick(); var moves = f.Runtime.Moves; f.Tick(100_000);
            check(!f.Runtime.Leased && f.Runtime.Moves == moves, "combat releases and freezes deadlines");
            f.World = f.World with { InCombat = false }; f.Tick();
            check(f.Engine.Running && f.Runtime.Leased && f.Engine.RouteIndex == index, "resume same progress");
            f.Engine.SetPaused(true); f.Tick(100_000);
            check(!f.Runtime.Leased, "manual pause releases");
            f.Engine.SetPaused(false); f.Tick(); check(f.Runtime.Leased, "manual resume acquires");
        });
        run("coffer resume from a surface position returns underground before opening", () =>
        {
            var f = new TreasureFixture(); f.Begin(); f.Coffers = [C(2, 1, CofferKind.Bronze)];
            f.Until(() => f.Actions.Opens > 0); f.Engine.SetPaused(true);
            check(f.Runtime.Position.Y > -20, "pause surfaced");
            f.Engine.SetPaused(false); f.Tick(2100);
            check(f.Runtime.Position.Y == -20 && f.Runtime.Leased, "reacquire underground before further opens");
        });
        run("stop death logout territory and character changes release treasure controls", () =>
        {
            foreach (var mutate in new Func<WorldSnapshot, WorldSnapshot>[] {
                s => s with { Dead = true }, s => s with { LoggedIn = false },
                s => s with { Territory = 999 }, s => s with { CharacterId = 2 } })
            {
                var f = new TreasureFixture(); f.Begin(); f.Tick(); f.World = mutate(f.World); f.Tick();
                check(!f.Engine.Running && !f.Runtime.Leased && f.Game.Returns == 0, "failure cleans without return");
            }
            var manual = new TreasureFixture(); manual.Begin(); manual.Tick(); manual.Engine.Stop(); manual.Tick();
            check(!manual.Engine.Running && !manual.Runtime.Leased && manual.Game.Returns == 0, "manual stop cleans");
        });
        run("inventory full and DR loss stop treasure movement", () =>
        {
            var f = new TreasureFixture(); f.Begin(); f.Tick(); f.World = f.World with { FreeSlots = 0 }; f.Tick();
            check(!f.Engine.Running && !f.Runtime.Leased, "inventory full");
            f = new(); f.Begin(); f.Tick(); f.Runtime.Ready = false; f.Tick();
            check(!f.Engine.Running && !f.Runtime.Leased, "DR loss");
        });
        run("treasure movement cannot stay stuck forever", () =>
        {
            var f = new TreasureFixture(); f.Begin(); f.Runtime.IgnoreMovement = true; f.Tick(21_000);
            check(f.Engine.Phase == TreasurePhase.Error && !f.Runtime.Leased, "stuck stops and cleans");
        });
        run("treasure hold retains collision ownership and shares the frame movement budget", () =>
        {
            var runtime = new FakeUndergroundRuntime { Position = new(0, -20, 0), Mounted = true };
            var nav = new UndergroundNavigation(runtime);
            nav.HoldPosition(runtime.Position); nav.Update(); var moves = runtime.Moves;
            nav.Update(); check(runtime.Moves == moves && runtime.Leased, "one hold sync per frame");
            nav.MoveTo(runtime.Position, new(100, -20, 0)); nav.Update();
            check(runtime.Position.X == 0, "hold already consumed this frame");
            runtime.AdvanceFrame(); nav.Update();
            check(Math.Abs(runtime.Position.X - 2.4f) < .0001f, "normal mounted budget on next frame");
            nav.EndSession(); check(!runtime.Leased, "hold cleanup");
        });
        run("treasure completes sweep before Demi Return and observes server transfer before any write", () =>
        {
            var f = new TreasureFixture(); f.Begin([P(1, 25)]); f.Until(() => f.Engine.Phase == TreasurePhase.Returning); f.Tick();
            check(f.Game.Returns == 1 && f.Runtime.Leased, "return requested after sweep under collision control");
            f.World = f.World with { Casting = true, CastingActionId = Ids.DemiReturn }; f.Tick();
            f.Runtime.Position += new Vector3(100, 95, 0); var transferred = f.Runtime.Position;
            f.World = f.World with { Casting = false, CastingActionId = 0 }; var moves = f.Runtime.Moves; f.Tick();
            check(f.Engine.Phase == TreasurePhase.Completed && f.Runtime.Position == transferred && f.Runtime.Moves == moves && !f.Runtime.Leased,
                "never snap back after a confirmed return");
        });
        run("treasure return survives loading and never moves while the server position is pending", () =>
        {
            var f = new TreasureFixture(); f.Begin([P(1, 25)]); f.Until(() => f.Engine.Phase == TreasurePhase.Returning); f.Tick();
            f.World = f.World with { BetweenAreas = true }; f.Tick(); var moves = f.Runtime.Moves;
            check(!f.Runtime.Leased, "release during load");
            f.World = f.World with { BetweenAreas = false }; f.Tick();
            check(f.Engine.Running && f.Runtime.Moves == moves, "wait without old-position writes");
            f.Runtime.Position += new Vector3(100, 0, 0); f.Tick();
            check(f.Engine.Phase == TreasurePhase.Completed && f.Runtime.Moves == moves, "post-loading completion");
        });
        run("treasure native return acceptance alone is not completion", () =>
        {
            var f = new TreasureFixture(); f.Begin([P(1, 25)]); f.Until(() => f.Engine.Phase == TreasurePhase.Returning); f.Tick();
            check(f.Engine.Running, "do not finish on boolean");
            f.Tick(20_100); f.Tick(20_100); f.Tick(20_100);
            check(f.Engine.Phase == TreasurePhase.Error && f.Game.Returns == 3 && !f.Runtime.Leased, "bounded return retries");
        });
        run("unconfirmed large displacement during return releases without pulling back", () =>
        {
            var f = new TreasureFixture(); f.Begin([P(1, 25)]); f.Until(() => f.Engine.Phase == TreasurePhase.Returning); f.Tick();
            f.Runtime.Position += new Vector3(100, 95, 0); var position = f.Runtime.Position; var moves = f.Runtime.Moves;
            f.Tick();
            check(f.Engine.Phase == TreasurePhase.Error && !f.Runtime.Leased && f.Runtime.Position == position && f.Runtime.Moves == moves,
                "unconfirmed transfer neither succeeds falsely nor drags player back");
        });
        run("checked and direct patrols open the complete route within DR frame speed then return", () =>
        {
            foreach (var mode in new[] { TreasureStartMode.CheckFullness, TreasureStartMode.DirectPatrol })
            {
                var f = new TreasureFixture();
                if (mode == TreasureStartMode.DirectPatrol)
                { f.Options.AutoMount = true; f.World = f.World with { Mounted = true }; }
                f.Begin(TreasureRoute.Load(), mode);
                var all = TreasureRoute.Load().Select(p => new LiveCoffer((uint)p.Id, p.DataId, p.Position, p.Kind, false)).ToDictionary(c => c.EntityId);
                f.Actions.OnOpen = id => all[id] = all[id] with { Opened = true };
                var iterations = 0;
                while (f.Engine.Running && f.Engine.Phase != TreasurePhase.Returning && iterations++ < 25_000)
                {
                    var before = f.Runtime.Position;
                    f.Coffers = all.Values.Where(c => TreasureRoute.Distance(before, c.Position) < 90).ToArray();
                    f.Tick();
                    if (TreasureRoute.Distance(before, f.Runtime.Position) > (f.World.Mounted ? 2.4001 : 1.2001))
                        throw new Exception("treasure move exceeded DR frame budget");
                }
                check(f.Engine.Phase == TreasurePhase.Returning && f.Engine.RouteIndex == 68, "all candidates covered");
                check(f.Engine.OpenedSilver == 8 && f.Engine.OpenedBronze == 60 && f.Actions.Opens == 68 && f.Engine.Skipped == 0, "every live coffer confirmed exactly once");
                check(f.Game.Uses == 0 && f.Game.Interacts == 0 && f.Runtime.LandingCorrections == 0, "carrot and landing flows untouched");
                check(f.Actions.Changes == 0 && f.Actions.Sights == (mode == TreasureStartMode.CheckFullness ? 1 : 0),
                    "only the checked start uses sight");
                check(f.Actions.SamuraiChanges == (mode == TreasureStartMode.CheckFullness ? 1 : 0), "only checked start restores Samurai");
                f.Tick();
                if (f.World.Mounted) { f.World = f.World with { Mounted = false }; f.Tick(2100); }
                check(f.Game.Returns == 1, "full sweep requests Demi Return");
                f.World = f.World with { Casting = true, CastingActionId = Ids.DemiReturn }; f.Tick();
                f.Runtime.Position += new Vector3(100, 95, 0); var returned = f.Runtime.Position; var moves = f.Runtime.Moves;
                f.World = f.World with { Casting = false, CastingActionId = 0 }; f.Tick();
                check(f.Engine.Phase == TreasurePhase.Completed && !f.Runtime.Leased && f.Runtime.Position == returned && f.Runtime.Moves == moves,
                    "server return is confirmed without pulling back");
            }
        });
    }
    private static TreasurePoint P(int id, float x) => new(id, (uint)(1788 + id), new(x, 75, 0), CofferKind.Bronze);
    private static LiveCoffer C(uint id, float x, CofferKind kind) => new(id, 1789, new(x, 75, 0), kind, false);
}

internal sealed class TreasureFixture
{
    public static WorldSnapshot ValidWorld => new() { LoggedIn = true, CharacterId = 1, Territory = Ids.Territory,
        InventoryReady = true, FreeSlots = 10, Position = new(0, 75, 0) };
    public WorldSnapshot World = ValidWorld;
    public readonly FakeUndergroundRuntime Runtime = new();
    public readonly FakeGame Game = new();
    public readonly FakeTreasureActions Actions = new();
    public readonly UndergroundNavigation Nav;
    public readonly TreasureEngine Engine;
    public readonly HuntOptions Options = new() { AutoMount = false };
    public IReadOnlyList<LiveCoffer> Coffers = [];
    public readonly List<string> Log = [];
    public byte Job;
    public bool JobReady = true, Unlocked = true, SightReady = true, SamuraiUnlocked = true;
    public long Revision, Clock;
    public TreasureCount? Count;
    public TreasureFixture() { Nav = new(Runtime); Engine = new(Actions, Game, Nav, () => Clock, Log.Add); }
    public TreasureSnapshot Snapshot => new() { World = World with { Position = Runtime.Position }, JobReady = JobReady, Job = Job,
        SamuraiUnlocked = SamuraiUnlocked, SightUnlocked = Unlocked, SightReady = SightReady, Count = Count, SurveyRevision = Revision, Coffers = Coffers };
    public bool Start(IReadOnlyList<TreasurePoint>? points = null, TreasureStartMode mode = TreasureStartMode.CheckFullness) => Engine.Start(Snapshot,
        points ?? [new(1, 1789, new(100, 75, 0), CofferKind.Bronze)], Options, mode);
    public void Tick(long ms = 100)
    { Clock += ms; Runtime.Mounted = World.Mounted; Runtime.AdvanceFrame(); Engine.Tick(Snapshot); }
    public void Reply(TreasureCount value) { Count = value; Revision++; }
    public void ConfirmSamurai()
    {
        if (Engine.Phase != TreasurePhase.RestoringSamurai || Actions.SamuraiChanges == 0)
            throw new Exception($"Samurai was not requested: {Engine.Status}");
        Job = Ids.SupportSamurai; Tick();
    }
    public void Begin(IReadOnlyList<TreasurePoint>? points = null, TreasureStartMode mode = TreasureStartMode.CheckFullness)
    {
        if (!Start(points, mode)) throw new Exception(Engine.Status);
        if (mode == TreasureStartMode.CheckFullness) { Tick(); Reply(new(8, 30)); Tick(); ConfirmSamurai(); }
        Tick();
        if (Engine.Phase != TreasurePhase.Traveling) throw new Exception(Engine.Status);
    }
    public void Until(Func<bool> predicate)
    {
        for (var i = 0; i < 2000 && !predicate() && Engine.Running; i++) Tick();
        if (!predicate()) throw new Exception($"Condition not reached: {Engine.Status}");
    }
}
internal sealed class FakeTreasureActions : ITreasureActions
{
    public int Changes, SamuraiChanges, Sights, Opens;
    public bool SightResult = true, SamuraiResult = true;
    public Action<uint>? OnOpen;
    public bool ChangeToFreelancer() { Changes++; return true; }
    public bool ChangeToSamurai() { SamuraiChanges++; return SamuraiResult; }
    public bool UseSight() { Sights++; return SightResult; }
    public bool OpenCoffer(uint entityId) { Opens++; OnOpen?.Invoke(entityId); return true; }
}
