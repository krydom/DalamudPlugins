using System.Numerics;
using AutoCarrot.Core;

internal static class CarrotDetourChecks
{
    private static readonly WorldObject A = new(101, Ids.Carrot, new(60, 0, 0), false);
    private static readonly WorldObject B = new(102, Ids.Carrot, new(20, 0, 0), false);
    private static readonly WorldObject C = new(103, Ids.Carrot, new(5, 0, 0), false);
    private static readonly Waypoint[] Points = [new(1, new(100, 0, 0), 1), new(2, new(200, 0, 100), 1), new(3, new(300, 0, 0), 1)];

    public static void RunAll(Action<string, Action> run, Action<bool, string> check)
    {
        run("nearer carrot detour finishes both carrots then resumes the original TSP cursor", () =>
        {
            var f = Approaching(A); var route = f.Engine.PatrolRoute; var cursor = f.Engine.CurrentPoint;
            f.World = f.World with { Objects = [A, B] }; f.Tick();
            check(!f.Nav.IsBusy && f.Game.Uses == 0, "stop the old leg before changing destination");
            f.Tick(); check(f.Nav.Destination == B.Position, "new nearer carrot has priority");
            Finish(f, B, A); f.Tick();
            check(f.Engine.Opened == 1 && f.Nav.Destination == A.Position, "resume unfinished carrot after the new chest completes");
            Finish(f, A); f.Tick();
            check(f.Game.Uses == 2 && f.Engine.Opened == 2 && f.Nav.Destination == cursor!.Position &&
                f.Engine.CurrentPoint == cursor && ReferenceEquals(route, f.Engine.PatrolRoute), "keep exact route cursor and order");
        });
        run("nested nearer discoveries resume in order without oscillating between deferred targets", () =>
        {
            var f = Approaching(A); f.World = f.World with { Objects = [A, B] }; f.Tick(); f.Tick();
            f.World = f.World with { Objects = [A, B, C] }; f.Tick(); f.Tick();
            check(f.Nav.Destination == C.Position, "new closest target interrupts B");
            f.World = f.World with { Position = A.Position }; f.Tick();
            check(f.Nav.Destination == C.Position, "being closer to a deferred target cannot switch back before C completes");
            Finish(f, C, A, B); f.Tick(); check(f.Nav.Destination == B.Position, "C resumes B first");
            Finish(f, B, A); f.Tick(); check(f.Nav.Destination == A.Position, "B resumes A next");
            Finish(f, A); check(f.Engine.Opened == 3 && f.Game.Uses == 3 && f.Engine.Phase == HuntPhase.Traveling, "all nested work completes once");
        });
        run("farther nearly tied and already reached carrots do not cause route churn", () =>
        {
            foreach (var distance in new[] { 70f, 60f, 59.5f, 100f })
            {
                var f = Approaching(A);
                f.World = f.World with { Objects = [A, B with { Position = new(distance, 0, 0) }] }; f.Tick(); f.Tick();
                check(f.Nav.Destination == A.Position && f.Nav.IsBusy, "require a visible target with meaningful distance advantage");
            }
            var arrived = Approaching(A);
            arrived.World = arrived.World with { Position = A.Position - Vector3.UnitX, Objects = [A, B with { Position = A.Position - Vector3.UnitX }] };
            arrived.Tick(); arrived.Tick(500);
            check(arrived.Engine.Phase == HuntPhase.ConfirmingItem && arrived.Game.Uses == 1,
                "finish the item already within interaction range");
        });
        run("a consumed carrot still visible in the object table cannot interrupt resumed travel", () =>
        {
            var f = Approaching(A); f.World = f.World with { Objects = [A, B] }; f.Tick();
            Finish(f, B, A, B); f.Tick(); f.Tick();
            check(f.Nav.Destination == A.Position && f.Game.Uses == 1, "keep the consumed object ignored throughout resumption");
        });
        run("an unloaded original target is revisited underground and rediscovered before surfacing", () =>
        {
            var a = A with { Position = new(70, 0, 0) }; var b = B with { Position = new(-20, 0, 0) };
            var f = Approaching(a, underground: true); f.World = f.World with { Objects = [a, b] }; f.Tick();
            Finish(f, b); f.Tick();
            check(f.Nav.Destination == new Vector3(a.Position.X, UndergroundMotion.Depth, a.Position.Z) && f.Game.Uses == 1,
                "unloaded is not assumed gone and remembered coordinates cannot consume an item");
            f.World = f.World with { Position = new(40, -20, 0), Objects = [a] }; f.Tick();
            check(f.Nav.Destination == a.Position && f.Game.Uses == 1, "live rediscovery replaces the survey leg immediately");
            Finish(f, a); check(f.Engine.Opened == 2, "rediscovered original target completes normally");
        });
        run("a vanished deferred carrot is checked once without using an item at remembered coordinates", () =>
        {
            var f = Approaching(A, underground: true); f.World = f.World with { Objects = [A, B] }; f.Tick();
            var cursor = f.Engine.CurrentPoint; Finish(f, B); f.Tick();
            f.World = f.World with { Position = f.Nav.SurveyDestination(A.Position), Objects = [] }; f.Tick(); f.Tick();
            check(f.Engine.Phase == HuntPhase.Traveling && f.Engine.CurrentPoint == cursor && f.Game.Uses == 1 &&
                f.Nav.Destination == f.Nav.SurveyDestination(cursor!.Position), "skip the empty remembered area and continue the same route point");
        });
        run("final detour carrot completes its own chest then returns without revisiting deferred targets", () =>
        {
            var f = Approaching(A, carrots: 1); f.World = f.World with { Objects = [A, B] }; f.Tick();
            Finish(f, B, A);
            check(f.Engine.Phase == HuntPhase.Returning && f.Engine.Opened == 1 && f.Game.Uses == 1 && f.Game.Returns == 0,
                "complete the final transaction before abandoning deferred travel");
            f.FinishReturn(); check(f.Engine.Phase == HuntPhase.Completed && f.Game.Returns == 1, "only then return");
        });
        run("pending use retries and spawned chests cannot be interrupted by another carrot", () =>
        {
            var f = Approaching(A); f.World = f.World with { Objects = [A, B] }; f.Tick();
            f.World = f.World with { Position = B.Position }; f.Tick(); f.Tick(500);
            check(f.Game.Uses == 1, "B item request issued");
            var tempting = C with { Position = B.Position + new Vector3(4, 0, 0) };
            f.World = f.World with { Objects = [A, B, tempting] }; f.Tick(10000);
            f.World = f.World with { Position = tempting.Position }; f.Tick(); f.Tick();
            check(f.Nav.Destination == B.Position && f.Engine.HasPendingChest && f.Game.Uses == 1,
                "even retry approach is locked to its unconfirmed item request");
            f.World = f.World with { Carrots = f.World.Carrots - 1, Objects = [A, tempting] }; f.Tick();
            check(f.Engine.Phase == HuntPhase.WaitingChest && f.Game.Uses == 1, "late debit still waits at the original item target");
            var chest = new WorldObject(1002, Ids.BunnyChest, B.Position, true);
            f.World = f.World with { Objects = [A, tempting, chest] }; f.Tick(); f.Tick();
            check(f.Engine.Phase == HuntPhase.ApproachingChest && f.Nav.Destination == B.Position, "a closer carrot cannot interrupt chest approach");
        });
        run("pause preserves deferred carrots while stop and restart discard them", () =>
        {
            var f = Approaching(A); f.World = f.World with { Objects = [A, B] }; f.Tick();
            f.Engine.SetPaused(true); f.Tick(60000); check(f.Game.Uses == 0 && !f.Nav.IsBusy, "pause performs no detour work");
            f.Engine.SetPaused(false); Finish(f, B, A); f.Tick(); check(f.Nav.Destination == A.Position, "pause retained original target");
            f.Engine.Stop(); f.World = f.World with { Position = Vector3.Zero, Objects = [] }; f.Start(Points); f.Tick();
            check(f.Engine.Phase == HuntPhase.Traveling && f.Nav.Destination == f.Engine.CurrentPoint!.Position,
                "new run cannot revive targets from a stopped run");
        });
        run("returning to a distant deferred carrot honors the chest remount request", () =>
        {
            var f = Approaching(A); f.Options.AutoMount = true; f.World = f.World with { Objects = [A, C] }; f.Tick();
            Finish(f, C, A); f.Tick();
            check(f.Game.Mounts == 1 && !f.Nav.IsBusy, "remount before the long resumed leg");
            f.World = f.World with { Mounted = true }; f.Tick();
            check(f.Nav.IsBusy && f.Nav.Destination == A.Position, "confirmed mount continues the same original target");
        });
        run("retargeting cancels pending ground paths and late completion cannot restart them", () =>
        {
            var service = new FakePathService(); using var nav = new NavigationController(service);
            long clock = 0; var game = new FakeGame(); var engine = new HuntEngine(game, nav, nav, new FakeConduits(), () => clock, _ => { });
            var world = new Fixture(4).World with { Objects = [A] };
            void Tick() { clock += 100; engine.Tick(world); }
            check(engine.Start(world, Points, new() { AutoMount = false }), "ground hunt starts"); Tick(); Tick();
            var old = service.Completion; var token = service.LastToken;
            world = world with { Objects = [A, B] }; Tick();
            check(token.IsCancellationRequested && service.Follows == 0, "old path detached on detour");
            old.SetResult([Vector3.Zero, A.Position]); Tick();
            check(service.Follows == 0, "late old result cannot move");
            service.Completion.SetResult([Vector3.Zero, B.Position]); Tick();
            check(service.Follows == 1 && engine.Phase == HuntPhase.ApproachingCarrot, "only the replacement path is followed");
        });
        run("real underground detour and resumption keep the one-frame DR movement budget", () =>
        {
            var a = A with { Position = new(60, 75, 0) }; var b = B with { Position = new(20, 75, 0) };
            var f = new UnderFixture { Carrots = 3 }; f.Objects = [a]; f.Start();
            void Step()
            {
                var before = f.Runtime.Position; var moves = f.Runtime.Moves;
                f.Tick(17, 1f / 60);
                check(f.Runtime.Moves - moves <= 1 && UndergroundMotion.HorizontalDistance(before, f.Runtime.Position) <= .2001f,
                    "retargeting and resumption cannot gain another frame's movement allowance");
            }
            for (var i = 0; i < 10; i++) Step();
            f.Objects = [a, b];
            for (var i = 0; i < 300 && f.Game.Uses == 0; i++) Step();
            check(f.Game.Uses == 1 && Vector3.Distance(f.Runtime.Position, b.Position) <= 2 && !f.Runtime.Leased,
                "nearer carrot is used only after surfacing and releasing controls");
            f.Carrots = 2; f.Objects = [a, new(1002, Ids.BunnyChest, b.Position, true)];
            for (var i = 0; i < 100 && f.Game.Interacts == 0; i++) Step();
            f.Objects = [a];
            for (var i = 0; i < 120 && f.Engine.Opened == 0; i++) Step();
            check(f.Engine.Opened == 1, "detour chest finishes before resumption");
            for (var i = 0; i < 400 && f.Game.Uses < 2; i++) Step();
            check(f.Game.Uses == 2 && Vector3.Distance(f.Runtime.Position, a.Position) <= 2 && !f.Runtime.Leased,
                "original target is reached using the same speed and surface rules");
        });
    }

    private static Fixture Approaching(WorldObject target, bool underground = false, int carrots = 4)
    {
        var f = new Fixture(carrots); f.Nav.UsesUnderground = underground;
        f.Start(Points); f.World = f.World with { Objects = [target] }; f.Tick(); f.Tick();
        if (f.Nav.Destination != target.Position) throw new Exception("Expected an active approach to the original carrot");
        return f;
    }

    private static void Finish(Fixture f, WorldObject carrot, params WorldObject[] visibleAfter)
    {
        var uses = f.Game.Uses; var opened = f.Engine.Opened;
        f.World = f.World with { Position = carrot.Position, Mounted = false, Objects = [carrot, .. visibleAfter] };
        for (var i = 0; i < 10 && f.Game.Uses == uses; i++) f.Tick(500);
        if (f.Game.Uses != uses + 1) throw new Exception("Detour did not request its item");
        var chest = new WorldObject(carrot.Id + 1000, Ids.BunnyChest, carrot.Position, true);
        f.World = f.World with { Carrots = f.World.Carrots - 1, Objects = [chest, .. visibleAfter] };
        var interactions = f.Game.Interacts;
        for (var i = 0; i < 10 && f.Game.Interacts == interactions; i++) f.Tick(500);
        if (f.Game.Interacts == interactions) throw new Exception("Detour did not open its chest");
        f.World = f.World with { Objects = visibleAfter }; f.Tick(); f.Tick(1600);
        if (f.Engine.Opened != opened + 1) throw new Exception("Detour chest did not finish");
    }
}
