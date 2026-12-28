using System.Numerics;
using AutoCarrot.Core;

static class AetheryteApproachChecks
{
    // Coordinates from the 2026-10-22 incident: the player could not reach the
    // elevated crystal centre and DR kept sending another 0.1-unit path.
    private static readonly Vector3 Crystal = new(880.0015f, 259.7396f, 880.0587f);
    private static readonly Vector3 Returned = new(906.7626f, 259.99268f, 907.2258f);
    private static readonly Vector3 Blocked = new(881.6483f, 258.49997f, 881.7058f);
    public static void RunAll(Action<string, Action> run, Action<bool, string> check)
    {
        run("north return approaches a stand-off point and interacts before a blocked path ends", () =>
        {
            var f = new ApproachFixture(Returned, Crystal);
            check(f.Start(), "accept returned position");
            check(!f.Tick() && f.Paths.Follows == 0, "path computation precedes movement");
            check(Vector2.Distance(new(f.Paths.Target.X, f.Paths.Target.Z), new(Crystal.X, Crystal.Z)) > 2.9f,
                "navigation endpoint stays outside crystal collision");
            f.CompletePath(); f.Tick();
            check(f.Paths.Running, "approach is moving");
            f.World = f.World with { Position = Blocked };
            check(f.Tick() && !f.Paths.Running && f.Paths.Stops == 1, "in-range handoff stops a still-running path");
            check(!f.Tick() && f.Paths.Follows == 1, "handoff happens once without another centre path");
        });
        run("north crystal stand-off stays outside collision from every approach direction", () =>
        {
            for (var i = 0; i < 16; i++)
            {
                var angle = i * MathF.PI / 8;
                var player = Crystal + new Vector3(MathF.Cos(angle) * 35, -1.24f, MathF.Sin(angle) * 35);
                var goal = AetheryteApproach.Destination(player, Crystal);
                check(Math.Abs(Vector2.Distance(new(goal.X, goal.Z), new(Crystal.X, Crystal.Z)) - 3) < .001f,
                    "three-unit horizontal clearance");
                check(goal.Y == player.Y && AetheryteApproach.InRange(goal, Crystal), "ground-level endpoint is in 3D interaction range");
            }
        });
        run("already beside north crystal teleports without starting navigation", () =>
        {
            var f = new ApproachFixture(Blocked, Crystal);
            check(f.Start() && f.Tick(), "already in range");
            check(f.Paths.Requests == 0 && f.Paths.Stops == 0 && !f.Tick(), "no movement or repeated handoff");
        });
        run("north crystal range counts height and never treats the wrong floor as arrival", () =>
        {
            check(!AetheryteApproach.InRange(Crystal + new Vector3(1, 4, 0), Crystal), "horizontal proximity alone is insufficient");
            var f = new ApproachFixture(Crystal + new Vector3(0, 6, 0), Crystal); f.Start();
            check(Throws(f.Tick) && !f.Engine.Active && f.Paths.Requests == 0, "vertical overlap cannot create a centre endpoint");
        });
        run("arriving while path calculation is pending cancels its late result", () =>
        {
            var f = new ApproachFixture(Returned, Crystal); f.Start(); f.Tick();
            var token = f.Paths.Token;
            f.World = f.World with { Position = Blocked };
            check(f.Tick() && token.IsCancellationRequested, "cancel pending path before interaction");
            f.CompletePath(); f.Navigation.Update();
            check(f.Paths.Follows == 0, "late path cannot resume walking into crystal");
        });
        run("north crystal cancellation does not stop unrelated movement", () =>
        {
            var f = new ApproachFixture(Returned, Crystal); f.Paths.Running = true;
            check(!f.Start(), "busy navigation is not acquired");
            f.Engine.Stop();
            check(f.Paths.Running && f.Paths.Stops == 0, "unowned movement remains untouched");
        });
        run("north crystal cancellation detaches owned pending navigation", () =>
        {
            var f = new ApproachFixture(Returned, Crystal); f.Start(); f.Tick();
            f.Engine.Stop(); f.CompletePath(); f.Navigation.Update();
            check(!f.Engine.Active && f.Paths.Token.IsCancellationRequested && f.Paths.Follows == 0, "stop/unload cannot be undone by a late path");
        });
        run("north crystal missing object or changed identity cancels owned motion", () =>
        {
            foreach (var source in new WorldObject?[] { null, new(99, 2014664, Crystal, true), new(12, 2014664, Crystal, false), new(12, 2014664, new(float.NaN, 0, 0), true) })
            {
                var f = new ApproachFixture(Returned, Crystal); f.Start(); f.Tick(); f.CompletePath(); f.Tick();
                f.Source = source;
                check(Throws(f.Tick) && !f.Engine.Active && !f.Paths.Running, "invalid source stops without interaction");
            }
        });
        run("north crystal combat, casting, loading and busy states stop approach before handoff", () =>
        {
            foreach (var block in new Func<WorldSnapshot, WorldSnapshot>[] { w => w with { InCombat = true },
                w => w with { Casting = true }, w => w with { BetweenAreas = true }, w => w with { Busy = true },
                w => w with { MovementRestricted = true }, w => w with { InventoryReady = false } })
            {
                var f = new ApproachFixture(Returned, Crystal); f.Start(); f.Tick(); f.CompletePath(); f.Tick();
                var unblocked = f.World with { Position = Blocked }; f.World = block(unblocked);
                check(!f.Tick() && !f.Paths.Running && f.Engine.Active, "temporary restriction pauses rather than teleports");
                f.World = unblocked;
                check(f.Tick(), "handoff after restriction clears");
            }
        });
        run("north crystal death, logout and identity changes release movement", () =>
        {
            foreach (var change in new Func<WorldSnapshot, WorldSnapshot>[] { w => w with { Dead = true },
                w => w with { LoggedIn = false }, w => w with { Territory = Ids.Territory }, w => w with { CharacterId = 2 } })
            {
                var f = new ApproachFixture(Returned, Crystal); f.Start(); f.Tick(); f.CompletePath(); f.Tick();
                f.World = change(f.World);
                check(Throws(f.Tick) && !f.Paths.Running && !f.Engine.Active, "context change cancels before any handoff");
            }
        });
        run("north crystal stalled navigation ends after thirty seconds", () =>
        {
            var f = new ApproachFixture(Returned, Crystal); f.Start(); f.Tick(); f.CompletePath(); f.Tick();
            f.Clock = 30_001;
            check(Throws(f.Tick) && !f.Paths.Running && !f.Engine.Active, "bounded failure releases movement");
        });
        run("north crystal incomplete paths cannot trigger interaction and retries are bounded", () =>
        {
            var f = new ApproachFixture(Returned, Crystal); f.Start();
            for (var i = 0; i < 3; i++)
            {
                f.Tick(); f.CompletePath(); f.Tick();
                f.Paths.Running = false; f.Clock += 1100;
            }
            check(Throws(f.Tick) && f.Paths.Requests == 3 && !f.Engine.Active, "path ended outside range is not arrival");
        });
        run("north crystal path failure stops without a teleport handoff", () =>
        {
            var f = new ApproachFixture(Returned, Crystal); f.Start(); f.Tick();
            f.Paths.Completion.SetException(new InvalidOperationException("path unavailable"));
            check(Throws(f.Tick) && !f.Engine.Active && f.Paths.Follows == 0, "failed path does not invoke DR");
        });
    }
    private static bool Throws(Func<bool> action)
    {
        try { action(); return false; } catch (InvalidOperationException) { return true; }
    }
}

sealed class ApproachFixture(Vector3 player, Vector3 crystal)
{
    public long Clock;
    public WorldSnapshot World = new() { LoggedIn = true, CharacterId = 1, Territory = Ids.NorthTerritory,
        InventoryReady = true, FreeSlots = 10, Position = player };
    public WorldObject? Source = new(12, 2014664, crystal, true);
    public readonly ApproachPathService Paths = new();
    private NavigationController? navigation;
    private AetheryteApproach? engine;
    public NavigationController Navigation => navigation ??= new(Paths);
    public AetheryteApproach Engine => engine ??= new(Navigation, () => Clock);
    public bool Start() => Engine.Begin(World, Source!);
    public bool Tick() => Engine.Tick(World, Source);
    public void CompletePath() => Paths.Completion.SetResult([Paths.Target]);
}
sealed class ApproachPathService : IPathService
{
    public bool Ready => true;
    public bool Running { get; set; }
    public bool ExternalRequest => false;
    public bool MovementAllowed => true;
    public int Requests, Follows, Stops;
    public Vector3 Target;
    public CancellationToken Token;
    public TaskCompletionSource<List<Vector3>> Completion = new();
    public Task<List<Vector3>> FindPath(Vector3 from, Vector3 target, CancellationToken cancel)
    { Requests++; Target = target; Token = cancel; Completion = new(); return Completion.Task; }
    public void Follow(List<Vector3> path) { Follows++; Running = true; }
    public void Stop() { Stops++; Running = false; }
}
