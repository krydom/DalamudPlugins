using System.Numerics;
using AutoCarrot.Core;

internal static class GroundDetourChecks
{
    private static readonly Vector3 Point = new(-400.528f, 2.999999f, -518.3032f);
    private static readonly WorldObject Carrot = new(101, Ids.Carrot, Point, false);
    private static readonly Waypoint[] Route = [new(15, Point, 8), new(2, new(-439, 116, 184), 12)];

    public static void RunAll(Action<string, Action> run, Action<bool, string> check)
    {
        run("visiting an empty point 15 does not request return in either patrol mode", () =>
        {
            foreach (var underground in new[] { false, true })
            {
                var f = new Fixture(); f.Nav.UsesUnderground = underground;
                f.World = f.World with { Position = f.Nav.SurveyDestination(Point) };
                f.Start(Route); f.Tick();
                check(f.Engine.Phase == HuntPhase.Traveling && f.Engine.RouteIndex == 1 && !f.Engine.OnGroundDetour &&
                    f.Game.Returns == 0 && f.Ground.Moves == 0, "only a live carrot triggers the trip");
            }
        });
        run("a point 15 discovery dismounts and awaits actual return to the south camp", () =>
        {
            var f = AtDiscovery();
            var cursor = f.Engine.CurrentPoint;
            f.Tick(500);
            check(f.Game.Dismounts == 1 && f.Game.Returns == 0 && f.Ground.Moves == 0, "dismount before casting");
            f.World = f.World with { Mounted = false, Objects = [] }; f.Tick(1500);
            f.World = f.World with { Casting = true, CastingActionId = Ids.DemiReturn }; f.Tick(800);
            check(f.Game.Returns == 1 && f.Engine.OnGroundDetour && f.Conduits.Opens == 0, "a cast alone is not arrival");
            f.World = f.World with { Casting = false, BetweenAreas = true, CharacterId = 0, Territory = 0, InventoryReady = false, Carrots = 0 };
            f.Tick(5000);
            check(f.Engine.Running && f.Engine.Phase == HuntPhase.ReturningForCarrot && f.Game.Returns == 1, "unloaded carrot, player and bags during our own return");
            PlaceAtCamp(f); f.Tick(); f.Tick();
            check(f.Engine.Phase == HuntPhase.ApproachingCampConduit && f.Engine.CurrentPoint == cursor &&
                f.Conduits.Opens == 0 && f.Ground.IsBusy, "walk from the camp respawn to the conduit before interacting");
        });
        run("a conduit is selected once from available destinations and position confirms transfer", () =>
        {
            var f = AtMenu();
            f.World = f.World with { Busy = true }; f.Conduits.MenuReady = false; f.Tick(5000);
            check(f.Conduits.Selections == 0 && f.Game.Uses == 0, "wait for the actual menu");
            f.Conduits.MenuReady = true; f.Tick();
            check(f.Conduits.Selected?.PlaceNameId == 4928 && f.Engine.Phase == HuntPhase.AwaitingConduit, "choose Wanderer's Haven despite menu occupation");
            var campMoves = f.Ground.Moves;
            f.Tick(7000); f.Tick(7000);
            check(f.Conduits.Selections == 1 && f.Ground.Moves == campMoves, "accepted selection alone never starts the ride or repeats");
            f.World = f.World with { BetweenAreas = true, InventoryReady = false, CharacterId = 0, Territory = 0, Carrots = 0, Objects = [] }; f.Tick();
            f.World = f.World with { BetweenAreas = false, CharacterId = 1, Territory = Ids.Territory, Position = new(-354,100,-120) }; f.Tick();
            check(f.Engine.Phase == HuntPhase.AwaitingConduit && f.Ground.Moves == campMoves && f.Game.Mounts == 0, "wrong crystal is not arrival");
            f.Options.AutoMount = false; f.Options.MountId = 123;
            PlaceAtDestination(f); f.Tick(); f.Tick();
            check(f.Game.Mounts == 1 && f.Game.LastMountId == 123 && f.Ground.Moves == campMoves && !f.Ground.IsBusy,
                "the dedicated leg requests the configured mount before vnavmesh can move");
            f.World = f.World with { Casting = true }; f.Tick(1000);
            check(f.Game.Mounts == 1 && f.Ground.Moves == campMoves, "an accepted request or cast alone cannot start the path");
            f.World = f.World with { Casting = false, Mounted = true }; f.Tick();
            check(f.Engine.Phase == HuntPhase.RidingToCarrot && f.Ground.IsBusy && f.Ground.Destination == Point && f.Nav.Moves == 0,
                "as soon as mounted, ride the ground path to the remembered carrot");
        });
        run("a rejected or unconfirmed mount after teleport cannot start a foot path", () =>
        {
            foreach (var accepted in new[] { false, true })
            {
                var f = AtMenu(); f.Game.MountResult = accepted;
                f.Tick(); PlaceAtDestination(f); f.Tick();
                var campMoves = f.Ground.Moves;
                f.Tick();
                var retryInterval = accepted ? 7000 : 1500;
                f.Tick(retryInterval - 1);
                check(f.Game.Mounts == 1 && f.Ground.Moves == campMoves, "wait for mount confirmation before retrying");
                f.Tick(1); f.Tick(retryInterval); f.Tick(retryInterval);
                check(f.Game.Mounts == 3 && f.Engine.Phase == HuntPhase.Error && f.Engine.Status.Contains("上坐骑") &&
                    f.Ground.Moves == campMoves && !f.Ground.IsBusy && f.Game.Uses == 0, "stop visibly after exhausting retries");
            }
        });
        run("losing the mount cancels even a ready vnavmesh path before it can start on foot", () =>
        {
            var service = new FakePathService();
            using var ground = new NavigationController(service);
            var f = AtMenu(groundNavigation: ground); f.Tick(); PlaceAtDestination(f);
            f.World = f.World with { Mounted = true }; f.Tick(); f.Tick();
            check(ground.IsBusy && f.Game.Mounts == 0, "an already mounted player can start pathfinding immediately");
            var token = service.LastToken;
            service.Completion.SetResult([f.World.Position, Point]);
            f.World = f.World with { Mounted = false, Moving = true }; f.Tick();
            check(token.IsCancellationRequested && service.Follows == 0 && !ground.IsBusy &&
                f.Game.Mounts == 0, "detach the completed path and stop before remounting");
            f.World = f.World with { Moving = false }; f.Tick(); f.Tick();
            check(f.Game.Mounts == 1 && !ground.IsBusy, "request one remount and wait on foot");
            f.World = f.World with { Mounted = true }; f.Tick();
            service.Completion.SetResult([f.World.Position, Point]); f.Tick();
            check(service.Follows == 1 && f.Conduits.Selections == 1 && f.Game.Uses == 0, "resume the ride after confirmation");
            f.World = f.World with { Mounted = false }; f.Tick();
            check(!service.Running && f.Game.Mounts == 2, "losing a confirmed mount also stops an already running path");
        });
        run("menu ordering and locks change the chosen available destination without a fixed index", () =>
        {
            var f = AtMenu();
            f.Conduits.Available = new() { [4947] = 0, [4929] = 4, [4930] = 2 };
            f.Tick();
            check(f.Conduits.Selected?.PlaceNameId == 4929 && f.Conduits.SelectedIndex == 4, "use the closest unlocked station and its current index");
            var unavailable = AtMenu(); unavailable.Conduits.Available.Clear(); unavailable.Tick();
            check(unavailable.Engine.Phase == HuntPhase.Error && unavailable.Game.Uses == 0 &&
                unavailable.Nav.Moves == 0 && !unavailable.Ground.IsBusy, "no travel on an unavailable menu");
        });
        run("ride, dismount, use, open, then resume the original cursor or return after the final chest", () =>
        {
            foreach (var count in new[] { 1, 3 })
            {
                var f = AtRide(count); var plan = f.Engine.PatrolRoute; var point = f.Engine.CurrentPoint;
                var dismounts = f.Game.Dismounts;
                var impostor = Carrot with { Position = Point + new Vector3(18,0,0) };
                var reloaded = Carrot with { Id = 202 };
                f.World = f.World with { Position = Point - new Vector3(10,0,0), Objects = [impostor, reloaded] };
                f.Tick();
                check(f.Game.Uses == 0 && f.Nav.Moves == 0 && f.Game.Mounts == 1 && f.Game.Dismounts == dismounts,
                    "stay mounted as the live carrot comes into view");
                f.World = f.World with { Position = Point, Objects = [reloaded], MovementRestricted = true, Moving = true }; f.Tick(); f.Tick();
                check(f.Engine.Phase == HuntPhase.PreparingItem && !f.Ground.IsBusy && f.Game.Dismounts == dismounts + 1 && f.Game.Uses == 0,
                    "stop in range and request dismount even with a lingering jump flag");
                f.World = f.World with { Mounted = false }; f.Tick(1600);
                check(f.Game.Uses == 0 && f.Game.Mounts == 1, "dismount alone is not permission to use an item in the air");
                f.World = f.World with { MovementRestricted = false, Moving = false }; f.Tick();
                check(f.Engine.Phase == HuntPhase.ConfirmingItem && f.Game.Uses == 1 && f.Game.Returns == 1,
                    "use the reloaded live carrot as soon as grounded and ready");
                var chest = new WorldObject(303, Ids.BunnyChest, Point + new Vector3(4,0,0), true);
                f.World = f.World with { Carrots = count - 1, Objects = [chest] }; f.Tick(); f.Tick();
                check(f.Ground.Destination == chest.Position && f.Ground.IsBusy && f.Nav.Moves == 0,
                    "even a displaced chest is reached using vnavmesh on foot");
                f.World = f.World with { Position = chest.Position }; f.Tick(); f.Tick(500);
                check(f.Game.Interacts == 1 && f.Game.Returns == 1, "finish the chest before any ending return");
                f.World = f.World with { Objects = [] }; f.Tick(); f.Tick(1600);
                check(f.Engine.Opened == 1 && f.Engine.Used == 1 && !f.Engine.OnGroundDetour && !f.Ground.IsBusy, "release the local ground detour after the chest");
                if (count == 1)
                {
                    check(f.Engine.Phase == HuntPhase.Returning, "last carrot now requests the distinct ending return");
                    f.Tick(500);
                    f.World = f.World with { Casting = true, CastingActionId = Ids.DemiReturn }; f.Tick();
                    f.World = f.World with { Casting = false, Position = SouthConduit.Camp.Position }; f.Tick();
                    check(f.Engine.Phase == HuntPhase.Completed && f.Game.Returns == 2 && f.Conduits.Selections == 1, "final return ends the hunt without another teleport");
                }
                else check(f.Engine.Phase == HuntPhase.Traveling && f.Engine.CurrentPoint == point && ReferenceEquals(f.Engine.PatrolRoute, plan),
                    "continue from the same TSP cursor and route");
            }
        });
        run("unloading on the ride is expected but an empty point cannot spend a carrot", () =>
        {
            var f = AtRide(); var cursor = f.Engine.CurrentPoint;
            f.Tick(5000);
            check(f.Engine.Phase == HuntPhase.RidingToCarrot && f.Game.Uses == 0, "keep the remembered goal outside object range");
            f.World = f.World with { Position = Point, Objects = [Carrot with { Position = Point + new Vector3(9,0,0) }] };
            f.Tick(); f.Tick(1999);
            check(f.Engine.Phase == HuntPhase.RidingToCarrot && f.Game.Uses == 0, "a reused ID at another location does not count");
            f.Tick(1);
            check(f.Engine.Phase == HuntPhase.Traveling && f.Engine.CurrentPoint == cursor && f.Engine.Skipped == 1 && !f.Engine.OnGroundDetour &&
                f.Game.Uses == 0, "skip once after observing the empty location");
        });
        run("a point 15 detour keeps a previously interrupted live target through return and teleport", () =>
        {
            var f = new Fixture(); f.Nav.UsesUnderground = true;
            var original = Carrot with { Id = 70, Position = Point + new Vector3(64,0,0) };
            f.World = f.World with { Position = Point + new Vector3(10,0,0), Objects = [original] };
            f.Start(Route); f.Tick(); f.Tick();
            var point = f.Engine.CurrentPoint;
            f.World = f.World with { Objects = [original, Carrot] }; f.Tick();
            check(f.Engine.Phase == HuntPhase.ReturningForCarrot, "a closer live 15 interrupts an ordinary approach");
            ReachMenu(f); f.Tick(); PlaceAtDestination(f); f.Tick();
            f.World = f.World with { Position = Point, Objects = [original] }; f.Tick(); f.Tick(2000);
            f.Tick();
            check(f.Engine.Phase == HuntPhase.ApproachingCarrot && !f.Engine.OnGroundDetour && f.Nav.Destination == original.Position &&
                f.Engine.CurrentPoint == point, "empty 15 resumes the original interrupted carrot first");
        });
        run("failed return, wrong-zone loading, missing menu, and unconfirmed teleport stop before a ground approach", () =>
        {
            var wrongCamp = AtDiscovery(); wrongCamp.World = wrongCamp.World with { Mounted = false }; wrongCamp.Tick(500);
            wrongCamp.World = wrongCamp.World with { BetweenAreas = true }; wrongCamp.Tick();
            wrongCamp.World = wrongCamp.World with { BetweenAreas = false, Position = new(300,30,40) }; wrongCamp.Tick();
            check(!wrongCamp.Engine.Running && wrongCamp.Conduits.Opens == 0, "displacement outside the camp is not a successful fallback");
            var zone = AtMenu(); zone.Tick();
            zone.World = zone.World with { BetweenAreas = true, Territory = Ids.NorthTerritory }; zone.Tick();
            check(!zone.Engine.Running && !zone.Ground.IsBusy, "a different island interrupts even an accepted transfer");
            var unexpected = AtDiscovery(); unexpected.World = unexpected.World with { BetweenAreas = true }; unexpected.Tick();
            check(!unexpected.Engine.Running && unexpected.Game.Returns == 0, "unrelated loading cannot be claimed");
            var noMenu = AtMenu(); noMenu.Conduits.MenuReady = false;
            noMenu.World = noMenu.World with { Busy = true }; noMenu.Tick(16000);
            check(!noMenu.Engine.Running && noMenu.Conduits.Selections == 0, "unrelated occupied UI cannot hang the trip");
            var noTransfer = AtMenu(); noTransfer.Tick(); noTransfer.Tick(45001);
            check(!noTransfer.Engine.Running && noTransfer.Conduits.Selections == 1 && noTransfer.Game.Uses == 0, "unconfirmed teleport ends without another request");
        });
        run("mounted ground travel handles mesh readiness, path failure, pause and stop", () =>
        {
            var f = AtRide(); f.Ground.IsReady = false; f.Tick(); f.Tick(3000);
            check(f.Engine.Running && !f.Ground.IsBusy && f.Nav.Moves == 0, "wait for a newly loading mesh");
            f.Ground.IsReady = true; f.Tick(); check(f.Ground.IsBusy, "ready mesh resumes remembered ride");
            f.Engine.SetPaused(true); var moves = f.Ground.Moves; f.Tick(90000);
            check(!f.Ground.IsBusy && f.Ground.Moves == moves && f.Game.Returns == 1, "pausing cancels the active ride");
            f.Engine.SetPaused(false); f.Tick(); check(f.Ground.IsBusy && f.Conduits.Selections == 1, "resume the ground leg without another teleport");
            f.Engine.Stop(); f.Tick(10000);
            check(!f.Engine.OnGroundDetour && !f.Ground.IsBusy && f.Game.Uses == 0, "stop removes ground ownership");
            var fail = AtRide(); fail.Ground.Error = "incomplete"; fail.Tick();
            fail.Tick(1600); fail.Ground.Error = "incomplete"; fail.Tick();
            check(fail.Engine.Phase == HuntPhase.Error && fail.Nav.Moves == 0 && !fail.Ground.IsBusy, "failed ground route does not fall back to the problem landing");
            var noMesh = AtRide(); noMesh.Ground.IsReady = false; noMesh.Tick(); noMesh.Tick(45000);
            check(noMesh.Engine.Phase == HuntPhase.Error && !noMesh.Engine.OnGroundDetour, "mesh wait is bounded");
        });
    }

    private static Fixture AtDiscovery(int count = 2, INavigation? groundNavigation = null)
    {
        var f = new Fixture(count, groundNavigation); f.Nav.UsesUnderground = true; f.Options.AutoMount = true;
        f.World = f.World with { Position = Point + new Vector3(40,-23,0), Mounted = true, Objects = [Carrot] };
        f.Start(Route); f.Tick();
        if (f.Engine.Phase != HuntPhase.ReturningForCarrot) throw new Exception(f.Engine.Status);
        return f;
    }

    private static void PlaceAtCamp(Fixture f) => f.World = f.World with { LoggedIn = true, CharacterId = 1, Territory = Ids.Territory,
        Position = SouthConduit.Camp.Position + new Vector3(13,0,0), Objects = [], InventoryReady = true, Carrots = Math.Max(1, f.World.Carrots),
        FreeSlots = 5, BetweenAreas = false, Mounted = false, Casting = false, CastingActionId = 0 };

    private static void ReachMenu(Fixture f)
    {
        f.World = f.World with { Mounted = false, Objects = [] }; f.Tick(600);
        f.World = f.World with { BetweenAreas = true }; f.Tick();
        PlaceAtCamp(f); f.Tick(); f.Tick();
        f.World = f.World with { Position = f.Conduits.Source.Position - Vector3.UnitX * 3 }; f.Tick(500);
        if (f.Engine.Phase != HuntPhase.SelectingConduit || f.Conduits.Opens != 1) throw new Exception(f.Engine.Status);
    }
    private static Fixture AtMenu(int count = 2, INavigation? groundNavigation = null)
    { var f = AtDiscovery(count, groundNavigation); ReachMenu(f); return f; }
    private static void PlaceAtDestination(Fixture f) => f.World = f.World with { LoggedIn = true, Territory = Ids.Territory, CharacterId = 1,
        Position = f.Conduits.Selected!.Position, Objects = [], BetweenAreas = false, Busy = false, InventoryReady = true,
        FreeSlots = 5, Carrots = Math.Max(1, f.World.Carrots) };
    private static Fixture AtRide(int count = 2)
    {
        var f = AtMenu(count); f.Tick(); PlaceAtDestination(f); f.Tick(); f.Tick();
        f.World = f.World with { Mounted = true }; f.Tick();
        if (f.Engine.Phase != HuntPhase.RidingToCarrot || !f.Ground.IsBusy || f.Game.Mounts != 1) throw new Exception(f.Engine.Status);
        return f;
    }
}

internal sealed class FakeConduits : ISouthConduitActions
{
    public readonly WorldObject Source = new(550,2014664,SouthConduit.Camp.Position,true);
    public bool MenuReady = true;
    public int Opens, Selections;
    public byte SelectedIndex;
    public Dictionary<ushort,byte> Available = new() { [4930]=1, [4928]=3, [4947]=2, [4929]=4 };
    public SouthConduit? Selected;
    public WorldObject? FindCampSource() => Source;
    public bool OpenCampSource(ulong id) { if (id != Source.Id) return false; Opens++; return true; }
    public SouthConduit? SelectNearest(WorldObject source, Vector3 target)
    {
        if (!MenuReady) return null;
        Selected = SouthConduit.NearestAvailable(target, Available) ?? throw new InvalidOperationException("No available destinations");
        SelectedIndex = Available[Selected.PlaceNameId];
        Selections++;
        return Selected;
    }
}
