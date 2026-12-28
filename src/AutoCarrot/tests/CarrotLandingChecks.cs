using System.Numerics;
using System.Text.Json;
using AutoCarrot.Core;

internal static class CarrotLandingChecks
{
    private static readonly Vector3 ProblemPoint = new(-400.528f, 2.999999f, -518.3032f);

    public static void RunAll(Action<string, Action> run, Action<bool, string> check)
    {
        run("existing options default to no extra carrot ground delay and custom delays are bounded", () =>
        {
            var defaults = JsonSerializer.Deserialize<HuntOptions>("{\"AutoMount\":true}")!;
            check(defaults.CarrotGroundWaitMilliseconds == 0, "old config without a custom value has no extra delay");
            defaults.CarrotGroundWaitMilliseconds = -1; defaults.Normalize();
            check(defaults.CarrotGroundWaitMilliseconds == 0, "zero remains available");
            defaults.CarrotGroundWaitMilliseconds = 99999; defaults.Normalize();
            check(defaults.CarrotGroundWaitMilliseconds == 5000, "cap the requested wait");
        });
        run("carrot use starts after an actual stable on-foot window rather than first arrival", () =>
        {
            var f = AtCarrot(); f.World = f.World with { Mounted = true };
            f.Tick(5000);
            check(f.Game.Dismounts == 1 && f.Game.Uses == 0, "mounted time cannot satisfy landing wait");
            f.World = f.World with { Mounted = false, MovementRestricted = true }; f.Tick(1000);
            f.World = f.World with { MovementRestricted = false, Moving = true }; f.Tick(1000);
            f.World = f.World with { Moving = false }; f.Tick(); f.Tick(1499);
            check(f.Game.Uses == 0, "must remain still for the configured interval");
            f.Tick(1);
            check(f.Game.Uses == 1 && f.Engine.Phase == HuntPhase.ConfirmingItem, "request immediately when stable wait completes");
            check(f.Logs.Any(l => l.Contains("开始用道具前稳定等待")), "actual stable-ground timing is logged");
        });
        run("movement flight combat casting occupation and inventory gaps restart the stable wait", () =>
        {
            foreach (var change in new Func<WorldSnapshot, WorldSnapshot>[] {
                s => s with { Moving = true }, s => s with { MovementRestricted = true },
                s => s with { InCombat = true }, s => s with { Casting = true },
                s => s with { Busy = true }, s => s with { InventoryReady = false }, s => s with { Mounted = true } })
            {
                var f = AtCarrot(); f.Tick(); f.Tick(1000); var ready = f.World;
                f.World = change(ready); f.Tick(5000);
                check(f.Game.Uses == 0, "never use through a blocker");
                f.World = ready; f.Tick(); f.Tick(1499);
                check(f.Game.Uses == 0, "time blocked cannot count toward a fresh stable window");
                f.Tick(1); check(f.Game.Uses == 1, "use after a fresh complete window");
            }
        });
        run("position drift resets the carrot delay even if the moving flag is absent", () =>
        {
            var f = AtCarrot(); f.Tick(); f.Tick(1000);
            f.World = f.World with { Position = f.World.Position + new Vector3(.1f, 0, 0), Moving = false };
            f.Tick(600); f.Tick(1499);
            check(f.Game.Uses == 0, "reported movement is not the only stability signal");
            f.Tick(1); check(f.Game.Uses == 1, "new resting position can finish waiting");
        });
        run("pause stop target disappearance and restart cannot retain a finished carrot delay", () =>
        {
            var f = AtCarrot(); f.Tick(); f.Tick(1000);
            f.Engine.SetPaused(true); f.Tick(60000); f.Engine.SetPaused(false); f.Tick(); f.Tick(1499);
            check(f.Game.Uses == 0, "manual pause restarts waiting");
            f.Tick(1); check(f.Game.Uses == 1, "resumed request after fresh delay");
            f = AtCarrot(); f.Tick(); f.Tick(1000); f.Engine.Stop(); f.Tick(60000);
            check(f.Game.Uses == 0, "stop cannot leave delayed item work");
            f.Start(); f.Tick(); f.Tick(); f.Tick(); f.Tick(1499);
            check(f.Game.Uses == 0, "new run has its own stable window");
            f.World = f.World with { Objects = [] }; f.Tick(1);
            check(f.Game.Uses == 0, "vanished carrot cancels use even at the deadline");
        });
        run("a late final-item debit during retry waiting still opens its chest before returning", () =>
        {
            var f = AtCarrot(1); f.Tick(); f.Tick(1500);
            check(f.Game.Uses == 1, "first request made");
            f.Tick(10000); f.Tick();
            check(f.Engine.Phase == HuntPhase.PreparingItem && f.Game.Uses == 1, "waiting before retry");
            f.World = f.World with { Carrots = 0, Objects = [] }; f.Tick();
            check(f.Engine.Phase == HuntPhase.WaitingChest && f.Engine.Used == 1 && f.Game.Returns == 0,
                "delayed last debit stays a pending chest, never an early return");
            f.Tick(1000); f.OpenSpawnedChest(); f.FinishReturn();
            check(f.Engine.Opened == 1 && f.Game.Uses == 1 && f.Game.Returns == 1, "one complete transaction");
        });
        run("a late chest arriving during stable retry waiting cannot spend another carrot", () =>
        {
            var f = AtCarrot(); f.Tick(); f.Tick(1500); f.Tick(10000); f.Tick();
            f.World = f.World with { Objects = [Fixture.Chest(20)] }; f.Tick(2000);
            check(f.Game.Uses == 1 && f.Engine.Used == 1 && f.Engine.HasPendingChest,
                "late chest takes priority over any second request");
        });
        run("retry waiting preserves full-inventory protection until actual item consumption", () =>
        {
            var f = AtCarrot(); f.Tick(); f.Tick(1500); f.Tick(10000);
            f.World = f.World with { FreeSlots = 0 }; f.Tick(5000);
            check(f.Engine.Phase == HuntPhase.Error && f.Game.Uses == 1, "unconfirmed prior use cannot bypass full bags");
        });
        run("zero wait and carrot-only waiting preserve quick empty-point and chest handling", () =>
        {
            var f = AtCarrot(); f.Options.CarrotGroundWaitMilliseconds = 0; f.Tick(500);
            check(f.Game.Uses == 1, "zero wait keeps the original readiness timing");
            f.Options.CarrotGroundWaitMilliseconds = 5000;
            f.World = f.World with { Carrots = 1 }; f.OpenSpawnedChest();
            check(f.Game.Interacts == 1 && f.Engine.Opened == 1, "carrot delay does not delay opening a chest");
            var patrol = new Fixture(); patrol.Options.CarrotGroundWaitMilliseconds = 5000;
            patrol.World = patrol.World with { Position = new(10, 0, 0) };
            patrol.Start([new(1, new(10, 0, 0), 1), new(2, new(100, 0, 0), 1)]); patrol.Tick(1);
            check(patrol.Engine.RouteIndex == 1 && patrol.Nav.Moves == 1, "empty points still advance immediately");
        });
        run("reported problem point selects supported side ground before surfacing", () =>
        {
            var runtime = FloorRuntime(); var nav = new UndergroundNavigation(runtime);
            check(nav.TryGetInteractionDestination(ProblemPoint, out var landing, out var detail), "verified side point available");
            check(landing.X < ProblemPoint.X - 1 && Vector3.Distance(landing, ProblemPoint) < 1.9f &&
                runtime.SurfaceQueries >= 5 && detail.Contains("旁侧地面"), "avoid center and failed eastern spots while checking a footprint");
            check(runtime.Moves == 0 && !runtime.Leased, "planning itself cannot move or acquire controls");
            var ordinary = ProblemPoint + new Vector3(20, 50, 0); var queries = runtime.SurfaceQueries;
            check(nav.TryGetInteractionDestination(ordinary, out var unchanged, out _) && unchanged == ordinary &&
                runtime.SurfaceQueries == queries, "unaffected points retain their existing arrival");
        });
        run("problem-point surfacing refuses missing support slopes ceilings and blocked headroom", () =>
        {
            foreach (var kind in new[] { "missing", "cliff", "ceiling", "slope", "blocked" })
            {
                var runtime = FloorRuntime(); var nav = new UndergroundNavigation(runtime);
                switch (kind)
                {
                    case "missing": runtime.SurfaceAvailable = false; break;
                    case "cliff": runtime.SurfaceRaycast = (Vector3 p, float d, out Vector3 h) =>
                        { h = new(p.X, ProblemPoint.Y, p.Z); return Math.Abs(p.X - ProblemPoint.X) > .75f && Math.Abs(p.Z - ProblemPoint.Z) < .1f; }; break;
                    case "ceiling": runtime.SurfaceRaycast = (Vector3 p, float d, out Vector3 h) =>
                        { h = new(p.X, ProblemPoint.Y + 5, p.Z); return true; }; break;
                    case "slope": runtime.LandingNormal = Vector3.UnitX; break;
                    case "blocked": runtime.ClearLandingPath = false; break;
                }
                check(!nav.TryGetInteractionDestination(ProblemPoint, out _, out var detail) && detail.Length > 0 &&
                    runtime.Moves == 0 && !runtime.Leased, "no blind center fallback for " + kind);
            }
        });
        run("point 15 holds the discovery position underground through dismount, action readiness and return cast", () =>
        {
            var f = PatrolNearProblemPoint(mounted: true);
            var origin = f.Runtime.Position;
            f.Tick();
            check(f.Engine.Phase == HuntPhase.ReturningForCarrot && f.Runtime.Leased && f.Runtime.Position == origin &&
                origin.Y == UndergroundMotion.Depth, "no last patrol step or rise on discovery");
            f.Tick(1); f.Tick(16);
            check(f.Game.Dismounts == 1 && f.Game.Returns == 0, "dismount immediately without spamming");
            f.Busy = true; f.Runtime.Mounted = false; f.Runtime.Position -= Vector3.UnitY * .2f; f.Tick(50);
            check(f.Runtime.Leased && f.Runtime.Position == origin && f.Game.Returns == 0, "retain the hold during the busy mount transition");
            f.Busy = false; f.Game.DemiReturnReady = false; f.Tick(50);
            check(f.Game.Returns == 0 && f.Runtime.Position == origin, "honor action readiness");
            f.Game.DemiReturnReady = true; f.Tick(1);
            check(f.Game.Returns == 1 && f.Game.Uses == 0, "cast as soon as ready without waiting out the dismount retry");
            f.ReturnCasting = true; f.Tick(3000);
            check(f.Runtime.Leased && f.Runtime.Position == origin && f.Runtime.SurfaceQueries == 0 &&
                f.Runtime.Releases == 0 && f.Ground.Moves == 0, "no surface query, release or ground path during cast");
            var moves = f.Runtime.Moves;
            f.ReturnCasting = false; f.BetweenAreas = true; f.Tick();
            check(!f.Runtime.Leased && f.Runtime.Releases == 1 && f.Runtime.SurfaceQueries == 0 &&
                f.Runtime.RestoredSurfaces.Count == 0 && f.Runtime.Moves == moves, "loading releases control without writing a surface position");
            f.BetweenAreas = false; f.Tick(16000);
            check(f.Game.Returns == 1 && f.Runtime.Moves == moves && f.Ground.Moves == 0, "stale position after loading cannot restart the cast or hold");
            f.Runtime.Position = SouthConduit.Camp.Position + Vector3.UnitX * 13; f.Objects = []; f.Tick(); f.Tick();
            check(f.Engine.Phase == HuntPhase.ApproachingCampConduit && f.Ground.IsBusy && !f.Runtime.Leased &&
                f.Runtime.Moves == moves && f.Runtime.Releases == 1, "hand off to vnavmesh only after camp arrival");
        });
        run("a closer point 15 interrupts an active carrot approach and retries a rejected return from the same spot", () =>
        {
            var f = PatrolNearProblemPoint();
            var special = f.Objects.Single();
            var other = new WorldObject(11, Ids.Carrot, ProblemPoint + Vector3.UnitX * 18, false);
            f.Objects = [other]; f.Tick(); f.Tick(); f.Tick();
            check(f.Engine.Phase == HuntPhase.ApproachingCarrot && f.Nav.IsBusy, "an ordinary approach is in progress");
            var origin = f.Runtime.Position;
            f.Objects = [other, special]; f.Tick();
            f.Game.ReturnResult = false; f.Tick(1); f.Tick(1499);
            check(f.Engine.Phase == HuntPhase.ReturningForCarrot && f.Game.Returns == 1 &&
                f.Runtime.Position == origin && f.Runtime.Leased, "interrupt before the old approach moves again");
            f.Game.ReturnResult = true; f.Tick(1);
            check(f.Game.Returns == 2 && f.Runtime.Position == origin && f.Runtime.SurfaceQueries == 0 &&
                f.Runtime.Releases == 0 && f.Game.Uses == 0, "retry without surfacing or consuming an item");
        });
        run("point 15 never pulls a relocated player back to the cast position when loading frames are missed", () =>
        {
            foreach (var castSeen in new[] { true, false })
            {
                var f = PatrolNearProblemPoint(); f.Tick(); f.Tick(1);
                check(f.Game.Returns == 1 && f.Game.Dismounts == 0, "an unmounted discovery can cast immediately");
                f.ReturnCasting = castSeen; f.Tick();
                var moves = f.Runtime.Moves;
                var camp = SouthConduit.Camp.Position;
                f.Runtime.Position = camp; f.Tick();
                f.ReturnCasting = false; f.Tick();
                check(!f.Runtime.Leased && f.Runtime.Position == camp && f.Runtime.Moves == moves &&
                    f.Runtime.SurfaceQueries == 0, "observe displacement before any position update");
                check(f.Engine.Phase == (castSeen ? HuntPhase.ApproachingCampConduit : HuntPhase.Error),
                    "only confirmed return starts the camp leg");
            }
        });
        run("point 15 cancellation, pause, timeout and movement failure still release underground controls safely", () =>
        {
            foreach (var cancel in new[] { "stop", "pause", "timeout", "failure" })
            {
                var f = PatrolNearProblemPoint(); f.Tick();
                switch (cancel)
                {
                    case "stop": f.Engine.Stop(); break;
                    case "pause": f.Engine.SetPaused(true); break;
                    case "timeout": f.Game.DemiReturnReady = false; f.Tick(120001); break;
                    case "failure": f.Runtime.FailMove = true; f.Tick(); break;
                }
                check(!f.Runtime.Leased && f.Runtime.Releases == 1 && f.Runtime.RestoredSurfaces.Count == 1 &&
                    f.Game.Returns == 0 && (f.Engine.Paused || !f.Engine.Running), "normal recovery on " + cancel);
            }
        });
        run("Nov22 recovery never returns to the side surface where landing first failed", () =>
        {
            var runtime = FloorRuntime(); var nav = new UndergroundNavigation(runtime);
            check(nav.TryGetInteractionDestination(ProblemPoint, out var firstLanding, out _), "select the initial west landing");
            runtime.Position = firstLanding;
            var failedLandings = new List<Vector3> { firstLanding };
            for (var attempt = 0; attempt < 3; attempt++)
            {
                check(nav.TryRecoverLanding(ProblemPoint, out _), "a different recovery surface is available");
                for (var frame = 0; frame < 100 && nav.IsRecoveringLanding; frame++)
                { runtime.AdvanceFrame(1f / 60); nav.Update(); }
                check(!nav.IsRecoveringLanding && nav.Error == null && !runtime.Leased, "recovery completes without claiming landing confirmation");
                check(failedLandings.All(p => UndergroundMotion.HorizontalDistance(p, runtime.Position) >= .75f),
                    "each attempt excludes both the initial failed landing and all failed recovery positions");
                failedLandings.Add(runtime.Position);
            }
            nav.CancelLandingRecovery(); runtime.Position = firstLanding;
            check(nav.TryRecoverLanding(ProblemPoint, out _), "a new session does not retain obsolete failed positions");
        });
        run("reported recovery drift past two meters returns by bounded steps instead of aborting", () =>
        {
            var runtime = FloorRuntime(); var nav = new UndergroundNavigation(runtime);
            check(nav.TryRecoverLanding(ProblemPoint, out _), "first bounded recovery is armed");
            runtime.Position = new(-398.14304f, 3.279363f, -517.4303f);
            for (var i = 0; i < 100 && nav.IsRecoveringLanding; i++)
            {
                var before = runtime.Position; runtime.AdvanceFrame(1f / 60); nav.Update();
                check(UndergroundMotion.HorizontalDistance(before, runtime.Position) <= .2001f, "12 units per second during drift recovery");
            }
            check(nav.Error == null && !nav.IsRecoveringLanding && !runtime.Leased &&
                Vector3.Distance(runtime.Position, ProblemPoint) < 1.9f, "reported 2.54m drift does not prematurely fail");
            runtime = FloorRuntime(); runtime.Position = new(-398.14304f, 3.279363f, -517.4303f); nav = new(runtime);
            check(!nav.TryRecoverLanding(ProblemPoint, out _), "wide recovery area applies only to an existing nearby recovery");
        });
        run("persistent falling at point 15 cannot re-enter the old landing retries or wait forever", () =>
        {
            var f = new UnderFixture(); f.Runtime.Position = ProblemPoint; f.Runtime.SurfaceRaycast = FlatProblemFloor;
            f.Objects = [new(10, Ids.Carrot, ProblemPoint, true)]; f.Start([new(15, ProblemPoint, 1)]); f.Tick();
            f.Airborne = () => true; f.Game.DemiReturnReady = false; f.Tick(2500);
            check(f.Engine.Phase == HuntPhase.ReturningForCarrot && !f.Nav.IsRecoveringLanding && f.Game.Returns == 0 && !f.Runtime.Leased,
                "wait only for the return action from the discovery position");
            f.Game.DemiReturnReady = true; f.Tick();
            check(f.Game.Returns == 1 && f.Game.Uses == 0, "use the game-authorized return even with a lingering falling flag");
            f.Tick(120000);
            check(!f.Engine.Running && f.Engine.Phase == HuntPhase.Error && !f.Runtime.Leased && f.Game.Uses == 0 &&
                f.Runtime.LandingCorrections == 0, "bounded failure without trying a landing or using a carrot");
        });
    }

    private static UnderFixture PatrolNearProblemPoint(bool mounted = false)
    {
        var f = new UnderFixture();
        f.Runtime.Position = ProblemPoint - Vector3.UnitX * 40;
        f.Runtime.Mounted = mounted;
        f.Runtime.SurfaceRaycast = FlatProblemFloor;
        f.Start([new(15, ProblemPoint, 1)]); f.Tick(); f.Tick();
        if (!f.Runtime.Leased || f.Runtime.Position.Y != UndergroundMotion.Depth) throw new Exception("Expected an underground patrol");
        f.Objects = [new(10, Ids.Carrot, ProblemPoint, false)];
        return f;
    }
    private static Fixture AtCarrot(int carrots = 2)
    {
        var f = new Fixture(carrots); f.Options.CarrotGroundWaitMilliseconds = 1500; f.Nav.UsesUnderground = true;
        f.Start(); f.ShowCarrot(); f.Tick();
        if (f.Engine.Phase != HuntPhase.PreparingItem) throw new Exception("Expected to be waiting at a carrot");
        return f;
    }
    private static bool FlatProblemFloor(Vector3 position, float distance, out Vector3 hit)
    { hit = new(position.X, ProblemPoint.Y, position.Z); return true; }
    private static FakeUndergroundRuntime FloorRuntime() => new() { Position = ProblemPoint, SurfaceRaycast = FlatProblemFloor };
}
