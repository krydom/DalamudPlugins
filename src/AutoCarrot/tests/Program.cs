using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text.Json;
using AutoCarrot.Core;
using AutoCarrot.Game;

var passed = new List<string>();
var skipped = new List<string>();
var assertions = 0;
void Check(bool value, string message)
{
    assertions++;
    if (!value) throw new Exception(message);
}
void Run(string name, Action action)
{
    action(); passed.Add(name); Console.WriteLine($"PASS {name}");
}

Run("concurrent game clients preserve separate diagnostic logs and reload appends", () =>
{
    static string[] ReadLog(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
    }
    var directory = Path.Combine(Path.GetTempPath(), "autocarrot-log-check-" + Guid.NewGuid());
    try
    {
        using var first = AutoCarrot.Diagnostics.DiagnosticLog.Open(directory, 101, out var firstPath);
        first.WriteLine("first client before");
        string secondPath;
        using (var second = AutoCarrot.Diagnostics.DiagnosticLog.Open(directory, 202, out secondPath))
        {
            second.WriteLine("second client landing failure");
            first.WriteLine("first client after");
            Check(firstPath != secondPath && ReadLog(secondPath).SequenceEqual(new[] { "second client landing failure" }),
                "a busy shared log must not discard the other client's failure");
            Check(ReadLog(firstPath).SequenceEqual(new[] { "first client before", "first client after" }),
                "the first client's records are not overwritten");
        }
        using var reloaded = AutoCarrot.Diagnostics.DiagnosticLog.Open(directory, 202, out var reloadPath);
        reloaded.WriteLine("second client reloaded");
        Check(reloadPath == secondPath && ReadLog(reloadPath).Length == 2, "hot reload preserves existing process records");
    }
    finally { Directory.Delete(directory, recursive: true); }
});

Run("last carrot opens its chest before Demi Return", () =>
{
    var f = new Fixture(1); f.Start(); f.IssueItem();
    Check(f.Game.Uses == 1, "one use request");
    f.World = f.World with { Carrots = 0, Objects = [] };
    f.Tick();
    Check(f.Engine.Running && f.Engine.Phase == HuntPhase.WaitingChest, "zero must wait for chest");
    f.Tick(20000);
    Check(f.Engine.Running && f.Game.Interacts == 0 && f.Game.Returns == 0, "wait for delayed spawn before returning");
    f.OpenSpawnedChest();
    Check(f.Engine.Running && f.Engine.Phase == HuntPhase.Returning && f.Game.Returns == 0, "finish chest before preparing return");
    f.FinishReturn();
    Check(!f.Engine.Running && f.Engine.Phase == HuntPhase.Completed && f.Game.Returns == 1, "complete after actual return");
    Check(f.Engine.Opened == 1 && f.Engine.Used == 1 && f.Game.Interacts == 1, "one completed transaction");
});
Run("consecutive carrots continue until zero", () =>
{
    var f = new Fixture(2); f.Start(); f.IssueItem();
    f.World = f.World with { Carrots = 1, Objects = [] }; f.Tick(); f.OpenSpawnedChest();
    Check(f.Engine.Running && f.Engine.Opened == 1 && f.Game.Returns == 0, "continue after first chest without returning");
    f.IssueItem(11); f.World = f.World with { Carrots = 0, Objects = [] }; f.Tick(); f.OpenSpawnedChest(21);
    f.FinishReturn();
    Check(f.Engine.Phase == HuntPhase.Completed && f.Game.Uses == 2 && f.Engine.Opened == 2, "drain exactly two");
});
Run("native success and casting alone never prove consumption", () =>
{
    var f = new Fixture(2); f.Start(); f.IssueItem();
    f.World = f.World with { Casting = true }; f.Tick(11000);
    Check(f.Game.Uses == 1 && f.Engine.Used == 0, "casting must not trigger duplicate or count use");
    f.World = f.World with { Casting = false }; f.Tick();
    f.Tick(1100);
    Check(f.Game.Uses == 2 && f.Engine.Used == 0, "retry after no consumption");
    f.Tick(11000); f.Tick(1100); f.Tick(11000); f.Tick(1100);
    Check(f.Game.Uses == 3 && f.Engine.Skipped == 1 && f.Engine.Running, "three bounded attempts");
});
Run("failed native return still waits for actual server result", () =>
{
    var f = new Fixture(1); f.Game.UseResult = false; f.Start(); f.IssueItem();
    f.Tick(3000); Check(f.Game.Uses == 1, "no immediate retry after failure return");
    f.World = f.World with { Carrots = 0, Objects = [] }; f.Tick(); f.OpenSpawnedChest();
    Check(f.Engine.Opened == 1 && f.Engine.Used == 1, "delayed server consumption is handled");
});
Run("ground carrot disappearance before use does not spend an item", () =>
{
    var f = new Fixture(); f.Start(); f.ShowCarrot(); f.Tick();
    f.World = f.World with { Objects = [] }; f.Tick(1000);
    Check(f.Game.Uses == 0 && f.Engine.Running, "no item for vanished ground object");
});
Run("empty points are scanned and revisited", () =>
{
    var f = new Fixture(); f.World = f.World with { Position = new(10, 0, 0) }; f.Start();
    f.Tick(1);
    Check(f.Engine.Phase == HuntPhase.WaitingRespawn && f.Engine.Rounds == 1 && f.Game.Uses == 0, "finish empty pass");
    f.Tick(6000);
    Check(f.Engine.Rounds == 2 && f.Engine.Running, "repeat fixed route as soon as the configured wait ends");
});
Run("empty waypoint queues the next segment in the same tick", () =>
{
    var f = new Fixture(); f.World = f.World with { Position = new(10, 0, 0) };
    f.Start([new(1, new(10, 0, 0), 1), new(2, new(100, 0, 0), 1)]);
    f.Tick(1);
    Check(f.Engine.RouteIndex == 1 && f.Engine.Phase == HuntPhase.Traveling, "no inspecting phase or 2.5-second dwell");
    Check(f.Nav.IsBusy && f.Nav.Moves == 1 && f.Nav.Destination == new Vector3(100, 0, 0), "next request is already queued after one millisecond");
    Check(f.Game.Uses == 0 && f.Engine.Skipped == 0, "an empty point is a normal inspection, not an error");
});
Run("adjacent empty waypoints do not each add a stopped frame", () =>
{
    var f = new Fixture(); f.World = f.World with { Position = new(10, 0, 0) };
    f.Start([new(1, new(10, 0, 0), 1), new(2, new(12, 0, 0), 1), new(3, new(14, 0, 0), 1), new(4, new(100, 0, 0), 1)]);
    f.Tick(1);
    Check(f.Engine.RouteIndex == 3 && f.Nav.Destination == new Vector3(100, 0, 0) && f.Nav.Moves == 1,
        "skip all already-visible empty candidates and queue the first distant segment immediately");
});
Run("live and newly loaded carrots still interrupt continuous patrol", () =>
{
    var f = new Fixture(); f.World = f.World with { Position = new(10, 0, 0), Objects = [new(10, Ids.Carrot, new(12, 0, 0), false)] };
    var points = new Waypoint[] { new(1, new(10, 0, 0), 1), new(2, new(100, 0, 0), 1) };
    f.Start(points); f.Tick(1);
    Check(f.Engine.RouteIndex == 0 && f.Engine.Phase == HuntPhase.ApproachingCarrot, "visible carrot takes priority over advancing the route");
    var late = new Fixture(); late.World = late.World with { Position = new(10, 0, 0) };
    late.Start(points); late.Tick(1);
    late.World = late.World with { Objects = [new(20, Ids.Carrot, new(12, 0, 0), false)] }; late.Tick(16);
    Check(late.Engine.Phase == HuntPhase.ApproachingCarrot && !late.Nav.IsBusy, "a carrot loading after departure is found on the next frame");
    Check(late.Game.Uses == 0, "detection does not bypass approach and item confirmation");
});
Run("continuous rounds queue the first waypoint immediately after the last", () =>
{
    var f = new Fixture(); f.Options.RespawnWaitSeconds = 0;
    f.Start([new(1, Vector3.Zero, 1), new(2, new(100, 0, 0), 1)]); f.Tick(1);
    f.World = f.World with { Position = new(100, 0, 0) }; f.Tick(1);
    Check(f.Engine.Rounds == 1 && f.Engine.RouteIndex == 0 && f.Engine.Phase == HuntPhase.Traveling, "zero round wait wraps without idling");
    Check(f.Nav.IsBusy && f.Nav.Destination == Vector3.Zero && f.Nav.Moves == 2, "return segment is queued in the arrival tick");
});
Run("explicit round wait remains respected and expiry queues travel immediately", () =>
{
    var f = new Fixture();
    f.Start([new(1, Vector3.Zero, 1), new(2, new(100, 0, 0), 1)]); f.Tick(1);
    f.World = f.World with { Position = new(100, 0, 0) }; f.Tick(1);
    f.Tick(4999);
    Check(f.Engine.Phase == HuntPhase.WaitingRespawn && !f.Nav.IsBusy && f.Nav.Moves == 1, "configured five-second delay is respected");
    f.Tick(1);
    Check(f.Engine.Phase == HuntPhase.Traveling && f.Nav.IsBusy && f.Nav.Moves == 2, "no extra idle tick when the configured wait expires");
});
Run("continuous coincident points stay bounded and do not flood logs", () =>
{
    var f = new Fixture(); f.Options.RespawnWaitSeconds = 0;
    f.Start([new(1, Vector3.Zero, 1), new(2, Vector3.Zero, 1), new(3, Vector3.Zero, 1)]);
    var initialLogs = f.Logs.Count;
    for (var i = 0; i < 100; i++) f.Tick(16);
    Check(f.Engine.Running && f.Engine.Rounds <= 100 && f.Game.Uses == 0, "at most one complete coincident pass per frame");
    Check(f.Nav.Moves == 0 && f.Logs.Count <= initialLogs + 1, "stationary checking causes no redundant movement or log spam");
});
Run("underground waypoint handoff keeps moving without exceeding DR frame speed", () =>
{
    var f = new UnderFixture(); f.Start([new(1, new(10, 75, 0), 1), new(2, new(100, 75, 0), 1)]);
    var withinBudget = true;
    for (var i = 0; i < 20 && f.Engine.RouteIndex == 0; i++)
    {
        var position = f.Runtime.Position; var moves = f.Runtime.Moves;
        f.Tick();
        withinBudget &= UndergroundMotion.HorizontalDistance(position, f.Runtime.Position) <= 1.20001f && f.Runtime.Moves - moves <= 1;
    }
    Check(f.Engine.RouteIndex == 1 && f.Nav.IsBusy && f.Runtime.Leased, "handoff queues the next point with no release or dwell");
    var before = f.Runtime.Position; f.Tick();
    Check(UndergroundMotion.HorizontalDistance(before, f.Runtime.Position) > 1.19f && withinBudget,
        "the very next frame advances at normal DR foot speed, with no second step in a frame");
    Check(f.Runtime.SurfaceQueries == 0 && f.Runtime.Releases == 0, "empty waypoint handoff does not surface");
});
Run("coordinate proximity alone cannot use a carrot", () =>
{
    var f = new Fixture(); f.World = f.World with { Position = new(10, 0, 0), Objects = [new(50, 999, new(10, 0, 0), true)] };
    f.Start(); f.Tick(); f.Tick(3000);
    Check(f.Game.Uses == 0, "unrelated objects are ignored");
});
Run("last consumed carrot without chest stops at the location", () =>
{
    var f = new Fixture(1); f.Start(); f.IssueItem();
    f.World = f.World with { Carrots = 0, Objects = [] }; f.Tick(); f.Tick(26000);
    Check(f.Engine.Phase == HuntPhase.Error && f.Engine.Opened == 0, "missing chest not successful completion");
    Check(f.Game.Uses == 1 && !f.Nav.IsBusy && f.Game.Returns == 0, "no extra item, travel or return before missing chest is recovered");
});
Run("unrelated or distant chest cannot satisfy pending reveal", () =>
{
    var f = new Fixture(1); f.Start(); f.IssueItem();
    f.World = f.World with { Carrots = 0, Objects = [new(30, Ids.BunnyChest, new(100, 0, 0), true), new(31, 999, Vector3.Zero, true)] };
    f.Tick(); f.Tick(1000);
    Check(f.Engine.Phase == HuntPhase.WaitingChest && f.Game.Interacts == 0, "only nearby bunny chest");
});
Run("manual pause preserves last-carrot transaction and timers", () =>
{
    var f = new Fixture(1); f.Start(); f.IssueItem(); f.Engine.SetPaused(true);
    f.World = f.World with { Carrots = 0, Objects = [] }; f.Tick(60000);
    Check(f.Engine.Phase == HuntPhase.ConfirmingItem && f.Engine.Used == 0 && f.Game.Uses == 1, "no actions during pause");
    f.Engine.SetPaused(false); f.Tick(); f.OpenSpawnedChest();
    f.FinishReturn();
    Check(f.Engine.Phase == HuntPhase.Completed, "pending reveal survives pause");
});
Run("combat pauses navigation and resumes after combat", () =>
{
    var f = new Fixture(); f.Start(); f.Tick(); Check(f.Nav.IsBusy, "started navigating");
    f.World = f.World with { InCombat = true }; f.Tick(60000);
    Check(!f.Nav.IsBusy && f.Engine.Running, "combat stopped owned path");
    f.World = f.World with { InCombat = false }; f.Tick();
    Check(f.Engine.Running && f.Nav.IsBusy, "continue without timeout counting combat");
});
Run("death logout zone change and character switch stop all actions", () =>
{
    foreach (var change in new Func<WorldSnapshot, WorldSnapshot>[] {
        s => s with { Dead = true }, s => s with { LoggedIn = false }, s => s with { Territory = 999 },
        s => s with { BetweenAreas = true }, s => s with { CharacterId = 9 } })
    {
        var f = new Fixture(); f.Start(); f.Tick(); f.World = change(f.World); f.Tick();
        Check(!f.Engine.Running && !f.Nav.IsBusy && f.Game.Uses == 0, "hard stop condition");
    }
});
Run("unloaded inventory is not mistaken for zero", () =>
{
    var f = new Fixture(); f.Start(); f.Tick();
    f.World = f.World with { InventoryReady = false, Carrots = 0 }; f.Tick(90000);
    Check(f.Engine.Running && !f.Nav.IsBusy, "inventory read pause");
    f.World = f.World with { InventoryReady = true, Carrots = 2 }; f.Tick();
    Check(f.Engine.Running, "inventory restored");
});
Run("full bags stop new consumption but final pending chest remains", () =>
{
    var f = new Fixture(); f.Start(); f.World = f.World with { FreeSlots = 0 }; f.Tick();
    Check(f.Engine.Phase == HuntPhase.Error && f.Game.Uses == 0, "full bag protection");
    var g = new Fixture(1); g.Start(); g.IssueItem();
    g.World = g.World with { FreeSlots = 0, Carrots = 0, Objects = [] }; g.Tick();
    Check(g.Engine.Phase == HuntPhase.WaitingChest, "pending chest is not abandoned");
});
Run("zero inventory can recover an existing nearby bunny chest", () =>
{
    var f = new Fixture(0); f.World = f.World with { Objects = [Fixture.Chest(20)] };
    f.Start(); f.Tick(); f.Tick(500);
    Check(f.Game.Interacts == 1 && f.Game.Uses == 0, "recover chest without an item");
    f.World = f.World with { Objects = [] }; f.Tick(); f.Tick(1600);
    f.FinishReturn();
    Check(f.Engine.Phase == HuntPhase.Completed && f.Engine.Opened == 1, "recovery completes");
});
Run("mounted player dismounts before using item", () =>
{
    var f = new Fixture(); f.World = f.World with { Mounted = true }; f.Start(); f.ShowCarrot(); f.Tick(); f.Tick(500);
    Check(f.Game.Dismounts == 1 && f.Game.Uses == 0, "dismount request precedes use");
    f.World = f.World with { Mounted = false }; f.Tick(2000);
    Check(f.Game.Uses == 1, "use on foot");
});
Run("mounted airborne arrival at an ordinary carrot can dismount before waiting for landing", () =>
{
    var position = new Vector3(-439.0463f, 115.82392f, 184.4665f);
    var f = new Fixture(); f.Nav.UsesUnderground = true;
    f.World = f.World with { Position = position, Mounted = true, Objects = [new(100, Ids.Carrot, position, false)] };
    f.Start([new(2, position, 1)]); f.Tick();
    f.World = f.World with { MovementRestricted = true, Moving = true };
    f.Tick(); f.Tick(500);
    Check(f.Game.Dismounts == 1 && f.Game.Uses == 0 && f.Engine.Phase == HuntPhase.PreparingItem,
        "a mounted landing flag must not block the action needed to remove it");
    f.Tick(100);
    Check(f.Game.Dismounts == 1, "retain the existing dismount request interval");
    f.World = f.World with { Mounted = false, Moving = false }; f.Tick(5000);
    Check(f.Game.Uses == 0 && f.Game.Interacts == 0, "being unmounted does not bypass an unfinished landing");
    f.World = f.World with { MovementRestricted = false }; f.Tick(); f.Tick(1500);
    Check(f.Game.Uses == 1 && f.Engine.Phase == HuntPhase.ConfirmingItem, "resume normal item use once landed");
    Check(f.Logs.Any(x => x.Contains("尝试下坐骑")), "recovery attempt is visible in the existing run log");
});
Run("mounted landing recovery still respects occupied combat casting inventory and manual pause", () =>
{
    foreach (var blocked in new Func<WorldSnapshot, WorldSnapshot>[] {
        s => s with { Busy = true }, s => s with { InCombat = true },
        s => s with { Casting = true }, s => s with { InventoryReady = false } })
    {
        var f = new Fixture(); f.Nav.UsesUnderground = true; f.Start(); f.ShowCarrot();
        f.World = blocked(f.World with { Mounted = true, MovementRestricted = true }); f.Tick(5000);
        Check(f.Game.Dismounts == 0 && f.Game.Uses == 0 && f.Game.Interacts == 0, "do not treat real occupied states as a landing-only condition");
        f.World = f.World with { Busy = false, InCombat = false, Casting = false, InventoryReady = true };
        f.Tick(); f.Tick(500);
        Check(f.Game.Dismounts == 1 && f.Game.Uses == 0, "dismount becomes possible after the actual blocking condition ends");
    }
    var paused = new Fixture(); paused.Nav.UsesUnderground = true; paused.Start(); paused.ShowCarrot();
    paused.Engine.SetPaused(true); paused.World = paused.World with { Mounted = true, MovementRestricted = true }; paused.Tick(10000);
    Check(paused.Game.Dismounts == 0 && paused.Game.Uses == 0, "manual pause still prevents the recovery action");
});
Run("landing recovery is limited to nearby underground interactions", () =>
{
    var patrol = new Fixture(); patrol.Nav.UsesUnderground = true; patrol.Start();
    patrol.World = patrol.World with { Mounted = true, MovementRestricted = true }; patrol.Tick(5000);
    Check(patrol.Game.Dismounts == 0 && patrol.Nav.Moves == 0, "do not dismount or move during an unrelated airborne patrol pause");
    var far = new Fixture(); far.Nav.UsesUnderground = true; far.Start(); far.ShowCarrot();
    far.World = far.World with { Position = new(50, 0, 0), Mounted = true, MovementRestricted = true }; far.Tick(5000);
    Check(far.Game.Dismounts == 0 && far.Game.Uses == 0 && far.Nav.Moves == 0, "do not change movement or dismount far from the bound object");
    var ground = new Fixture(); ground.Start(); ground.ShowCarrot();
    ground.World = ground.World with { Mounted = true, MovementRestricted = true }; ground.Tick(5000);
    Check(ground.Game.Dismounts == 0 && ground.Game.Uses == 0, "ground navigation retains the existing movement-state pause");
});
Run("final chest can dismount a mounted arrival and still waits for landing before interaction", () =>
{
    var f = new Fixture(1); f.Nav.UsesUnderground = true; f.Start(); f.IssueItem();
    f.World = f.World with { Carrots = 0, Objects = [Fixture.Chest(20)] }; f.Tick();
    f.World = f.World with { Mounted = true, MovementRestricted = true, Moving = true }; f.Tick(); f.Tick(500);
    Check(f.Game.Dismounts == 1 && f.Game.Interacts == 0 && f.Engine.Running, "recover mounted chest arrival without treating zero inventory as completion");
    f.World = f.World with { Mounted = false, Moving = false }; f.Tick(5000);
    Check(f.Game.Interacts == 0 && f.Engine.Opened == 0, "do not interact while the landing flag remains");
    f.World = f.World with { MovementRestricted = false }; f.Tick(); f.Tick(1600);
    Check(f.Game.Interacts == 1 && f.Game.Uses == 1, "normal chest interaction resumes after landing without another item");
    f.World = f.World with { Objects = [] }; f.Tick(); f.Tick(1600);
    f.FinishReturn();
    Check(f.Engine.Phase == HuntPhase.Completed && f.Engine.Opened == 1, "final chest confirmation and completion remain intact");
});
Run("chest completion remounts before a nearby low-altitude waypoint can tunnel", () =>
{
    var f = new Fixture(); f.Options.AutoMount = true; f.Nav.UsesUnderground = true;
    f.Start(); f.IssueItem(); f.World = f.World with { Carrots = 1, Objects = [] }; f.Tick(); f.OpenSpawnedChest();
    var cursor = f.Engine.CurrentPoint;
    f.Tick();
    Check(f.Game.Mounts == 1 && !f.Nav.IsBusy && f.Nav.Moves == 0,
        "open chest must wait for remount even when the current survey destination is less than 35 meters away");
    f.Tick(500);
    Check(f.Game.Mounts == 1 && f.Nav.Moves == 0, "native mount acceptance is not mounted-state confirmation");
    f.World = f.World with { Mounted = true }; f.Tick(1);
    Check(f.Nav.IsBusy && f.Nav.Moves == 1 && f.Engine.CurrentPoint == cursor, "confirmed remount resumes the original route immediately");
});
Run("moving flag after chest cannot cause navigation to skip the remount attempt", () =>
{
    var f = new Fixture(); f.Options.AutoMount = true; f.Nav.UsesUnderground = true;
    f.Start(); f.IssueItem(); f.World = f.World with { Carrots = 1, Objects = [] }; f.Tick(); f.OpenSpawnedChest();
    f.World = f.World with { Moving = true }; f.Tick(); f.Tick(400);
    Check(f.Game.Mounts == 0 && f.Nav.Moves == 0, "wait for the existing movement debounce while still on the surface");
    f.World = f.World with { Moving = false }; f.Tick(100);
    Check(f.Game.Mounts == 1 && f.Nav.Moves == 0, "mount request precedes further patrol movement");
});
Run("temporarily rejected remount is retried and casting prevents premature departure", () =>
{
    var f = new Fixture(); f.Options.AutoMount = true; f.Options.MountId = 123; f.Nav.UsesUnderground = true;
    f.Start(); f.IssueItem(); f.World = f.World with { Carrots = 1, Objects = [] }; f.Tick(); f.OpenSpawnedChest();
    f.Game.MountResult = false; f.Tick();
    f.Tick(1499);
    Check(f.Game.Mounts == 1 && f.Nav.Moves == 0, "a rejection waits before retrying and never starts a foot segment immediately");
    f.Game.MountResult = true; f.Tick(1);
    Check(f.Game.Mounts == 2 && f.Game.LastMountId == 123 && f.Nav.Moves == 0, "retry preserves the configured mount");
    f.World = f.World with { Casting = true }; f.Tick(4000);
    Check(f.Game.Mounts == 2 && f.Nav.Moves == 0, "mount cast is not interrupted by navigation or another request");
    f.World = f.World with { Casting = false, Mounted = true }; f.Tick(1);
    Check(f.Nav.IsBusy && f.Game.Mounts == 2, "mounted state ends the wait without waiting out the full timeout");
});
Run("accepted but unconfirmed mount retries are bounded and walking fallback is reported", () =>
{
    var f = new Fixture(); f.Options.AutoMount = true;
    f.Start([new(1, new(100, 0, 0), 1)]); f.Tick();
    f.Tick(6999);
    Check(f.Game.Mounts == 1 && f.Nav.Moves == 0, "wait for confirmation rather than treating action success as completion");
    f.Tick(1); f.Tick(7000);
    Check(f.Game.Mounts == 3 && f.Nav.Moves == 0, "unconfirmed requests get at most three attempts");
    f.Tick(7000);
    Check(f.Nav.IsBusy && f.Engine.Running && f.Engine.Skipped == 0 && f.Game.Mounts == 3,
        "exhausted mounting retains the existing ability to patrol on foot without a false stuck failure");
    Check(f.Logs.Any(x => x.Contains("上坐骑") && x.Contains("步行")), "walking fallback is explicit in the run log");
    f.Tick(1);
    Check(f.Game.Mounts == 3, "no repeated requests after the attempt limit for this segment");
});
Run("mounting is never inserted into item use final completion or disabled auto-mount", () =>
{
    var final = new Fixture(1); final.Options.AutoMount = true; final.Nav.UsesUnderground = true;
    final.Start(); final.IssueItem(); final.World = final.World with { Carrots = 0, Objects = [] }; final.Tick();
    Check(final.Game.Mounts == 0 && final.Engine.Phase == HuntPhase.WaitingChest, "stay on foot while waiting for the final chest");
    final.OpenSpawnedChest(); final.Tick(10000);
    final.FinishReturn();
    Check(final.Engine.Phase == HuntPhase.Completed && final.Game.Mounts == 0, "zero-inventory return performs no unnecessary remount");
    var disabled = new Fixture(); disabled.Nav.UsesUnderground = true;
    disabled.Start(); disabled.IssueItem(); disabled.World = disabled.World with { Carrots = 1, Objects = [] }; disabled.Tick(); disabled.OpenSpawnedChest(); disabled.Tick();
    Check(disabled.Nav.IsBusy && disabled.Game.Mounts == 0, "disabled auto-mount keeps the original immediate on-foot behavior");
});
Run("pending remount honors pauses and retains nearby-carrot priority", () =>
{
    var f = new Fixture(); f.Options.AutoMount = true; f.Nav.UsesUnderground = true;
    f.Start(); f.IssueItem(); f.World = f.World with { Carrots = 1, Objects = [] }; f.Tick(); f.OpenSpawnedChest();
    f.Engine.SetPaused(true); f.Tick(60000);
    Check(f.Game.Mounts == 0 && f.Nav.Moves == 0, "manual pause prevents remount and movement");
    f.Engine.SetPaused(false); f.World = f.World with { Busy = true }; f.Tick(60000);
    Check(f.Game.Mounts == 0 && f.Nav.Moves == 0, "post-chest occupied state must end before mounting");
    f.World = f.World with { Busy = false }; f.Tick();
    Check(f.Game.Mounts == 1 && f.Nav.Moves == 0, "pending remount survives both pauses");
    f.World = f.World with { Objects = [new(11, Ids.Carrot, new(1, 0, 0), false)] }; f.Tick();
    Check(f.Engine.Phase == HuntPhase.ApproachingCarrot && f.Game.Mounts == 1 && f.Game.Uses == 1,
        "a new nearby carrot still takes priority without losing the route cursor");
});
Run("moving startup waits for mounting instead of starting a never-ending foot leg", () =>
{
    var f = new Fixture(); f.Options.AutoMount = true;
    f.World = f.World with { Moving = true }; f.Start([new(1, new(100, 0, 0), 1)]); f.Tick();
    Check(f.Nav.Moves == 0 && f.Game.Mounts == 0, "stop and wait for stationary state before mounting on a long leg");
    f.World = f.World with { Moving = false }; f.Tick();
    Check(f.Game.Mounts == 1 && f.Nav.Moves == 0, "request mount before the long leg");
    f.World = f.World with { Mounted = true }; f.Tick(1);
    Check(f.Nav.IsBusy && f.Game.Mounts == 1, "move as soon as riding is confirmed");
});
Run("moving or casting player never repeats chest interaction", () =>
{
    var f = new Fixture(0); f.World = f.World with { Objects = [Fixture.Chest(20)] }; f.Start(); f.Tick();
    f.World = f.World with { Moving = true }; f.Tick(1000);
    Check(f.Game.Interacts == 0, "stationary interaction required");
    f.World = f.World with { Moving = false }; f.Tick(1000);
    f.World = f.World with { Casting = true }; f.Tick(5000);
    Check(f.Game.Interacts == 1, "do not restart cast");
});
Run("non-targetable chest waits and disappearance before interaction is not success", () =>
{
    var f = new Fixture(0); f.World = f.World with { Objects = [Fixture.Chest(20) with { Targetable = false }] };
    f.Start(); f.Tick(); f.Tick(1000); Check(f.Game.Interacts == 0, "wait until targetable");
    f.World = f.World with { Objects = [] }; f.Tick(2000); f.Tick(45000);
    Check(f.Engine.Phase == HuntPhase.Error && f.Engine.Opened == 0, "never count unopened vanished chest");
});
Run("temporary chest culling cannot finish while far away", () =>
{
    var f = new Fixture(0); f.World = f.World with { Objects = [Fixture.Chest(20)] }; f.Start(); f.Tick(); f.Tick(500);
    f.World = f.World with { Position = new(100, 0, 0), Objects = [] }; f.Tick(3000); f.Tick(3000);
    Check(f.Engine.Opened == 0 && f.Engine.Running, "culling is not opening");
});
Run("unreachable whole route has bounded retries and explicit failure", () =>
{
    var f = new Fixture(); f.Start(); f.Tick();
    f.Tick(21000); f.Tick(1600); f.Tick(21000);
    Check(f.Engine.Phase == HuntPhase.Error && f.Engine.Skipped == 1 && f.Game.Uses == 0, "do not loop a wholly broken route forever");
});
Run("restarting after a long run resets all action deadlines", () =>
{
    var f = new Fixture(); f.Start(); f.Tick(100000); f.ShowCarrot();
    f.Engine.Stop(); f.Start(); f.IssueItem();
    Check(f.Game.Uses == 1 && f.Engine.Phase == HuntPhase.ConfirmingItem, "new run must not inherit old clock deadlines");
    f.Engine.Stop(); var uses = f.Game.Uses; f.Tick(100000);
    Check(!f.Engine.Running && f.Game.Uses == uses && f.Game.Interacts == 0, "stop detaches the current transaction");
});
Run("start prerequisites do not mutate game state", () =>
{
    foreach (var change in new Func<WorldSnapshot, WorldSnapshot>[] {
        s => s with { Carrots = 0 }, s => s with { Territory = 100 }, s => s with { LoggedIn = false },
        s => s with { InCombat = true }, s => s with { Dead = true }, s => s with { InventoryReady = false }, s => s with { FreeSlots = 0 },
        s => s with { MovementRestricted = true } })
    {
        var f = new Fixture(); f.World = change(f.World);
        Check(!f.Engine.Start(f.World, f.Points, f.Options), "invalid start rejected");
        Check(f.Game.Uses == 0 && f.Nav.Moves == 0, "rejection performs no actions");
    }
    var g = new Fixture(); g.Nav.IsReady = false;
    Check(!g.Engine.Start(g.World, g.Points, g.Options), "missing nav rejected");
    g.Nav.IsReady = true; g.Nav.IsAvailable = false;
    Check(!g.Engine.Start(g.World, g.Points, g.Options), "external nav rejected");
});
Run("Demi Return waits for availability without navigation inventory or bag-space dependencies", () =>
{
    var f = Fixture.AfterFinalChest(); f.Game.DemiReturnReady = false;
    f.Nav.IsReady = f.Nav.IsAvailable = false;
    f.World = f.World with { InventoryReady = false, FreeSlots = 0 };
    f.Tick(30000);
    Check(f.Engine.Running && f.Game.Returns == 0 && !f.Nav.IsBusy, "wait for return cooldown with movement already released");
    f.Game.DemiReturnReady = true; f.FinishReturn();
    Check(f.Engine.Phase == HuntPhase.Completed && f.Game.Returns == 1 && f.Game.Uses == 1, "native return needs no movement interface or additional items");
});
Run("Demi Return dismounts an airborne mount then waits until stationary", () =>
{
    var f = Fixture.AfterFinalChest();
    f.World = f.World with { Mounted = true, MovementRestricted = true, Moving = true }; f.Tick(500);
    Check(f.Game.Dismounts == 1 && f.Game.Returns == 0, "mounted flight flags cannot deadlock return dismount");
    f.Tick(100); Check(f.Game.Dismounts == 1, "dismount requests remain throttled");
    f.World = f.World with { Mounted = false, MovementRestricted = false }; f.Tick(2000);
    Check(f.Game.Returns == 0 && !f.Nav.IsBusy, "residual movement blocks the return cast");
    f.World = f.World with { Moving = false }; f.FinishReturn();
    Check(f.Engine.Phase == HuntPhase.Completed && f.Game.Mounts == 0, "return completes on foot");
});
Run("unrelated casts and vertical position changes cannot confirm Demi Return", () =>
{
    var f = Fixture.AfterFinalChest(); f.Tick(500);
    Check(f.Engine.Phase == HuntPhase.Returning && f.Game.Returns == 1, "request acceptance alone is not completion");
    f.World = f.World with { Casting = true, CastingActionId = 999 }; f.Tick();
    f.World = f.World with { Casting = false, Position = new(100, 0, 0) }; f.Tick();
    Check(f.Engine.Phase == HuntPhase.Returning, "unrelated casting plus movement is not the requested return");
    f.World = f.World with { Casting = true, CastingActionId = Ids.DemiReturn }; f.Tick();
    f.World = f.World with { Casting = false, Position = new(0, 100, 0) }; f.Tick();
    Check(f.Engine.Phase == HuntPhase.Returning, "surfacing is not a camp transfer");
    f.World = f.World with { Position = new(100, 0, 0) }; f.Tick();
    Check(f.Engine.Phase == HuntPhase.Completed && f.Game.Returns == 1, "observed return plus horizontal transfer completes exactly once");
    f.Tick(60000); Check(f.Game.Returns == 1, "completed task never recasts");
});
Run("Demi Return never repeats during casting and retries an interrupted cast", () =>
{
    var f = Fixture.AfterFinalChest(); f.Tick(500);
    f.World = f.World with { Casting = true, CastingActionId = Ids.DemiReturn }; f.Tick(); f.Tick(20000);
    Check(f.Game.Returns == 1 && f.Engine.Running, "a long cast is neither repeated nor treated as completion");
    f.World = f.World with { Casting = false, CastingActionId = 0 }; f.Tick(500);
    Check(f.Game.Returns == 1, "brief post-cast grace avoids a premature retry");
    f.Tick(1500);
    Check(f.Game.Returns == 2 && f.Engine.Phase == HuntPhase.Returning, "interruption at the original position retries");
    f.FinishReturn(); Check(f.Engine.Phase == HuntPhase.Completed && f.Game.Returns == 2, "successful retry is confirmed");
});
Run("rejected Demi Return requests are throttled and retried", () =>
{
    var f = Fixture.AfterFinalChest(); f.Game.ReturnResult = false; f.Tick(500);
    f.Tick(100); Check(f.Game.Returns == 1 && f.Engine.Running, "rejection does not cause per-frame requests");
    f.Game.ReturnResult = true; f.Tick(1500);
    Check(f.Game.Returns == 2, "retry after the rejection delay");
    f.FinishReturn(); Check(f.Engine.Phase == HuntPhase.Completed, "retry can finish normally");
});
Run("Demi Return retries are bounded and restarting resets their state", () =>
{
    var f = Fixture.AfterFinalChest(); f.Tick(500); f.Tick(15000); f.Tick(15000); f.Tick(15000);
    Check(f.Game.Returns == 3 && f.Engine.Phase == HuntPhase.Error && !f.Nav.IsBusy, "accepted requests without a transfer stop after three attempts");
    Check(f.Engine.Status.Contains("亚返回") && f.Engine.Status.Contains("3 次"), "failure names the ending action");
    f.World = f.World with { Carrots = 1 }; f.Start(); f.IssueItem();
    f.World = f.World with { Carrots = 0, Objects = [] }; f.Tick(); f.OpenSpawnedChest(); f.FinishReturn();
    Check(f.Engine.Phase == HuntPhase.Completed && f.Game.Returns == 4, "a new hunt has a fresh return budget");
});
Run("own return loading survives transient inventory and player-object unloading", () =>
{
    var f = Fixture.AfterFinalChest(); f.Tick(500);
    // Match GameAccess's missing-player snapshot while BetweenAreas is set.
    f.World = new() { LoggedIn = true, CharacterId = 1, Territory = Ids.Territory, BetweenAreas = true };
    f.Tick(5000);
    Check(f.Engine.Running && f.Engine.Phase == HuntPhase.Returning && f.Game.Returns == 1, "expected return loading does not trigger the ordinary zone stop");
    f.World = f.World with { BetweenAreas = false, Position = new(100, 0, 0), Moving = true }; f.Tick();
    Check(f.Engine.Phase == HuntPhase.Completed && f.Game.Returns == 1, "finish after loading and transfer even before inventory refresh");
});
Run("unrelated loading and hard stops cancel return without later actions", () =>
{
    var unrelated = Fixture.AfterFinalChest(); unrelated.World = unrelated.World with { BetweenAreas = true }; unrelated.Tick();
    Check(!unrelated.Engine.Running && unrelated.Game.Returns == 0, "no requested return means loading retains the existing stop rule");
    foreach (var change in new Func<WorldSnapshot, WorldSnapshot>[] {
        s => s with { LoggedIn = false }, s => s with { Dead = true },
        s => s with { Territory = 999, BetweenAreas = true }, s => s with { CharacterId = 9 } })
    {
        var f = Fixture.AfterFinalChest(); f.Tick(500); f.World = change(f.World); f.Tick(); f.Tick(60000);
        Check(!f.Engine.Running && f.Engine.Phase == HuntPhase.Idle && f.Game.Returns == 1, "return must not outlive its character or island");
    }
});
Run("combat occupied states and manual pause block return without spending its timeout", () =>
{
    foreach (var change in new Func<WorldSnapshot, WorldSnapshot>[] {
        s => s with { InCombat = true }, s => s with { Busy = true } })
    {
        var f = Fixture.AfterFinalChest(); var original = f.World; f.World = change(original); f.Tick(180000);
        Check(f.Engine.Running && f.Game.Returns == 0, "no action while blocked");
        f.World = original; f.Tick(); f.FinishReturn();
        Check(f.Engine.Phase == HuntPhase.Completed && f.Game.Returns == 1, "resume the ending action after blocking condition clears");
    }
    var paused = Fixture.AfterFinalChest(); paused.Engine.SetPaused(true); paused.Tick(180000);
    Check(paused.Engine.Running && paused.Game.Returns == 0, "manual pause prevents the first request");
    paused.Engine.SetPaused(false); paused.FinishReturn();
    Check(paused.Engine.Phase == HuntPhase.Completed, "manual resume retains completion progress");
});
Run("manual stop never starts or retries a pending return", () =>
{
    var f = Fixture.AfterFinalChest(); f.Engine.Stop(); f.Tick(180000);
    Check(f.Game.Returns == 0 && f.Engine.Phase == HuntPhase.Idle, "stopping before casting cancels the ending action");
    var requested = Fixture.AfterFinalChest(); requested.Tick(500); requested.Engine.Stop(); requested.Tick(180000);
    Check(requested.Game.Returns == 1 && requested.Engine.Phase == HuntPhase.Idle, "stop cannot queue later retries");
    var empty = new Fixture(0);
    Check(!empty.Engine.Start(empty.World, empty.Points, empty.Options) && empty.Game.Returns == 0, "starting with no carrots and no chest does not cast return");
});
Run("unavailable return and endless loading have a bounded completion wait", () =>
{
    var unavailable = Fixture.AfterFinalChest(); unavailable.Game.DemiReturnReady = false; unavailable.Tick(120001);
    Check(unavailable.Engine.Phase == HuntPhase.Error && unavailable.Game.Returns == 0, "an unavailable action eventually reports failure");
    var loading = Fixture.AfterFinalChest(); loading.Tick(500);
    loading.World = loading.World with { BetweenAreas = true }; loading.Tick(120001);
    Check(loading.Engine.Phase == HuntPhase.Error && loading.Game.Returns == 1, "loading does not wait or retry forever");
});
Run("zero detected during patrol releases the path before returning once", () =>
{
    var f = new Fixture(1); f.Start(); f.Tick(); Check(f.Nav.IsBusy, "patrol has an active path");
    f.World = f.World with { Carrots = 0 }; f.Tick();
    Check(f.Engine.Phase == HuntPhase.Returning && !f.Nav.IsBusy && f.Game.Returns == 0, "cancel the path before the ending action");
    var moves = f.Nav.Moves; f.FinishReturn(); f.Tick(60000);
    Check(f.Engine.Phase == HuntPhase.Completed && f.Game.Returns == 1 && f.Nav.Moves == moves, "never restart a route after depletion");
});

Run("public dataset and fixed cyclic route stay complete", () =>
{
    var points = RouteCatalog.Load();
    Check(points.Count == 25 && points.Select(p => p.Id).Distinct().Count() == 25, "25 unique source points");
    foreach (var p in points)
    {
        var rotated = RouteCatalog.RotateToNearest(points, p.Position);
        Check(rotated[0] == p && rotated.Count == 25, "start at nearest point");
        Check(rotated.Select(x => x.Id).ToHashSet().SetEquals(points.Select(x => x.Id)), "no dropped or duplicated point");
    }
    var filtered = points.Where(p => p.Id % 2 == 0).ToArray();
    Check(RouteCatalog.RotateToNearest(filtered, Vector3.Zero).Count == 12, "disabled points stay excluded");
});
Run("embedded optimal cycle matches the offline bound and includes the closing edge", () =>
{
    var points = RouteCatalog.Load();
    using var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoCarrot.route.json")!;
    using var report = JsonDocument.Parse(stream);
    var data = report.RootElement;
    Check(data.GetProperty("closed_cycle").GetBoolean() && data.GetProperty("solver").GetProperty("status").GetInt32() == 0 &&
        data.GetProperty("solver").GetProperty("relative_gap").GetDouble() == 0, "offline solver finished optimally");
    var length = RouteCatalog.CycleLength(points);
    Check(Math.Abs(length - 8113.125508541796) < 1e-6 &&
        Math.Abs(length - data.GetProperty("solver").GetProperty("lower_bound").GetDouble()) < 1e-6, "production route has the reported optimal length");
    var byId = points.ToDictionary(p => p.Id);
    var old = data.GetProperty("previous_1_1_4").GetProperty("order").EnumerateArray().Select(id => byId[id.GetInt32()]).ToArray();
    Check(RouteCatalog.CycleLength(old) - length > 106.26, "new cycle saves the reported distance over 1.1.4");
    var open = 0.0;
    for (var i = 0; i < points.Count - 1; i++)
        open += Math.Sqrt(Math.Pow((double)points[i].Position.X - points[i + 1].Position.X, 2) + Math.Pow((double)points[i].Position.Z - points[i + 1].Position.Z, 2));
    var closing = Math.Sqrt(Math.Pow((double)points[^1].Position.X - points[0].Position.X, 2) + Math.Pow((double)points[^1].Position.Z - points[0].Position.Z, 2));
    Check(closing > 500 && Math.Abs(open + closing - length) < 1e-6, "last-to-first distance is part of the optimization");
});
Run("every full-route entry preserves the solved cyclic order", () =>
{
    var points = RouteCatalog.Load();
    for (var start = 0; start < points.Count; start++)
    {
        var p = points[start].Position;
        var route = RouteCatalog.CreateRoute(points, new(p.X, -20, p.Z), true);
        Check(route.Select(x => x.Id).SequenceEqual(Enumerable.Range(0, 25).Select(i => points[(start + i) % 25].Id)), "rotation cannot replace optimal edges");
        Check(Math.Abs(RouteCatalog.CycleLength(route) - 8113.125508541796) < 1e-6, "every entry has the same closed length");
    }
});
Run("underground entry ignores surface height while ground entry retains it", () =>
{
    Waypoint[] points = [new(1, new(10, 300, 0), 1), new(2, new(30, -20, 0), 1)];
    var underground = new UnderFixture(); underground.Runtime.Position = new(0, -20, 0); underground.Start(points);
    Check(underground.Engine.CurrentPoint!.Id == 1, "high surface point is still horizontally nearest underground");
    var ground = new Fixture(); ground.World = ground.World with { Position = new(0, -20, 0) }; ground.Start(points);
    Check(ground.Engine.CurrentPoint!.Id == 2, "ground fallback still considers height for entry");
});
Run("disabled subsets stay complete deterministic and no longer than filtering alone", () =>
{
    var points = RouteCatalog.Load();
    var original = points.Select(p => p.Id).ToArray();
    var random = new Random(91527);
    var subsets = Enumerable.Range(1, 25).Select(id => points.Where(p => p.Id != id).ToArray()).ToList();
    subsets.AddRange(Enumerable.Range(0, 32).Select(_ => points.Where(_ => random.Next(2) == 0).ToArray()));
    subsets.Add([]); subsets.Add([points[0]]); subsets.Add([points[0], points[1]]);
    foreach (var subset in subsets)
    {
        var originalSubset = subset.Select(p => p.Id).ToArray();
        var optimized = RouteCatalog.CreateRoute(subset, new(0, -20, 0), true);
        Check(optimized.Count == subset.Length && optimized.Select(p => p.Id).Distinct().Count() == subset.Length &&
            optimized.Select(p => p.Id).ToHashSet().SetEquals(originalSubset), "no disabled, duplicated or lost point");
        Check(RouteCatalog.CycleLength(optimized) <= RouteCatalog.CycleLength(subset) + 1e-6, "subset optimization cannot worsen filtered cycle");
        Check(optimized.SequenceEqual(RouteCatalog.CreateRoute(subset, new(0, -20, 0), true)) &&
            subset.Select(p => p.Id).SequenceEqual(originalSubset), "stable result without mutating source points");
    }
    Check(points.Select(p => p.Id).SequenceEqual(original), "full route unchanged after subset planning");
});
Run("subset optimization agrees with exhaustive search on a small crossed route", () =>
{
    Waypoint[] points = [new(1, new(0, 9, 0), 1), new(2, new(70, 20, 60), 1), new(3, new(10, -5, 70), 1),
        new(4, new(90, 2, 0), 1), new(5, new(50, 0, 35), 1), new(6, new(15, 5, 40), 1), new(7, new(100, 3, 100), 1)];
    double Distance(int a, int b) => Math.Sqrt(Math.Pow((double)points[a].Position.X - points[b].Position.X, 2) +
        Math.Pow((double)points[a].Position.Z - points[b].Position.Z, 2));
    var optimal = double.PositiveInfinity;
    void Search(int last, int visited, double length)
    {
        if (visited == (1 << points.Length) - 1) { optimal = Math.Min(optimal, length + Distance(last, 0)); return; }
        for (var i = 1; i < points.Length; i++)
            if ((visited & (1 << i)) == 0) Search(i, visited | (1 << i), length + Distance(last, i));
    }
    Search(0, 1, 0);
    var result = RouteCatalog.CreateRoute(points, new(0, -20, 0), true);
    Check(Math.Abs(RouteCatalog.CycleLength(result) - optimal) < 1e-6, "small known case matches all possible tours");
    Check(RouteCatalog.CycleLength(result) < RouteCatalog.CycleLength(points) - 50, "crossed candidate order is improved substantially");
});
Run("state machine follows the entire solved route and closes consecutive rounds", () =>
{
    var f = new Fixture(); f.Options.RespawnWaitSeconds = 0; f.Nav.UsesUnderground = true;
    var points = RouteCatalog.Load();
    f.World = f.World with { Position = f.Nav.SurveyDestination(points[6].Position) };
    f.Start(points);
    var route = f.Engine.PatrolRoute;
    for (var i = 0; i < 50; i++)
    {
        f.World = f.World with { Position = f.Nav.SurveyDestination(route[i % 25].Position) };
        f.Tick(1);
        var next = route[(i + 1) % 25];
        Check(f.Engine.CurrentPoint == next && f.Nav.IsBusy && f.Nav.Destination == f.Nav.SurveyDestination(next.Position),
            "every empty arrival queues the prescribed successor, including the closing edge");
    }
    Check(f.Engine.Rounds == 2 && f.Engine.Running && f.Game.Uses == 0, "two complete ordered rounds without inventory or idle side effects");
    Check(Math.Abs(f.Engine.RouteLength - 8113.125508541796) < 1e-6, "displayed active length matches the actual route");
});
Run("carrot detour and chest completion return to the same optimized route cursor", () =>
{
    var f = new Fixture(); f.Start(RouteCatalog.Load());
    var route = f.Engine.PatrolRoute;
    for (var i = 0; i < 2; i++) { f.World = f.World with { Position = route[i].Position }; f.Tick(); }
    var next = f.Engine.CurrentPoint;
    f.World = f.World with { Objects = [new(100, Ids.Carrot, f.World.Position, false)] };
    f.Tick(); f.Tick(); f.Tick(500);
    Check(f.Game.Uses == 1 && f.Engine.HasPendingChest, "detected carrot is processed before further patrol");
    f.World = f.World with { Carrots = 1, Objects = [new(200, Ids.BunnyChest, f.World.Position, true)] };
    f.Tick(); f.Tick(); f.Tick(500);
    f.World = f.World with { Objects = [] }; f.Tick(); f.Tick(1600); f.Tick();
    Check(f.Engine.Running && f.Engine.Opened == 1 && f.Engine.CurrentPoint == next && f.Nav.Destination == next!.Position,
        "resume original next point after the detour, without restarting or replanning");
    Check(ReferenceEquals(route, f.Engine.PatrolRoute), "patrol order remains fixed during the run");
});
Run("real underground controller completes the optimized circuit within DR speed budget", () =>
{
    var points = RouteCatalog.Load();
    var f = new UnderFixture(); f.Runtime.Position = new(points[0].Position.X, -20, points[0].Position.Z); f.Start(points);
    var budgetRespected = true;
    for (var i = 0; i < 16000 && f.Engine.Running && f.Engine.Rounds < 2; i++)
    {
        var before = f.Runtime.Position; var moves = f.Runtime.Moves;
        f.Tick();
        budgetRespected &= UndergroundMotion.HorizontalDistance(before, f.Runtime.Position) <= 1.20015f && f.Runtime.Moves - moves <= 1;
    }
    Check(f.Engine.Running && f.Engine.Rounds == 2 && f.Engine.Skipped == 0, "optimized circuit runs continuously through production movement logic");
    Check(budgetRespected && f.Runtime.SurfaceQueries == 0 && f.Game.Uses == 0, "same per-frame speed budget, no ray gates or unnecessary item use");
});
Run("stopped asynchronous path cannot restart movement", () =>
{
    var p = new FakePathService(); var nav = new NavigationController(p);
    nav.MoveTo(Vector3.Zero, Vector3.One);
    var old = p.Completion; var token = p.LastToken;
    nav.Stop(); old.SetResult([Vector3.One]); nav.Update();
    Check(p.Follows == 0 && token.IsCancellationRequested, "late completion detached and cancelled");
    nav.MoveTo(Vector3.Zero, new(2, 0, 0)); p.Completion.SetResult([new(2, 0, 0)]); nav.Update();
    Check(p.Follows == 1 && nav.IsBusy, "fresh request follows");
    nav.Stop(); Check(p.Stops == 1 && !nav.IsBusy, "stop owned movement once");
});
Run("failed empty partial and external paths never trigger movement", () =>
{
    var p = new FakePathService(); var nav = new NavigationController(p);
    nav.MoveTo(Vector3.Zero, new(100, 0, 0)); p.Completion.SetResult([]); nav.Update();
    Check(nav.Error != null && p.Follows == 0, "empty path rejected");
    nav.MoveTo(Vector3.Zero, new(100, 0, 0)); p.Completion.SetResult([new(1, 0, 0)]); nav.Update();
    Check(nav.Error != null && p.Follows == 0, "partial path rejected");
    nav.MoveTo(Vector3.Zero, Vector3.One); p.Completion.SetException(new Exception("no path")); nav.Update();
    Check(nav.Error == "no path", "failed task observed");
    nav.MoveTo(Vector3.Zero, Vector3.One); p.Running = true; p.Completion.SetResult([Vector3.One]); nav.Update();
    Check(nav.Error != null && p.Follows == 0, "other plugin ownership respected");
    nav.Stop(); Check(p.Stops == 0 && p.Running, "stop does not cancel someone else's path");
});

Run("ground ray accepts a valid hit point without requiring optional normal data", () =>
{
    var probe = new GroundSurfaceProbe();
    var rays = new List<Vector3>();
    bool Raycast(Vector3 origin, float distance, out Vector3 hit)
    { rays.Add(origin); hit = new(origin.X, 75, origin.Z); return true; }
    Check(probe.TrySurface(new(15, 75, 25), Raycast, out var surface), "a ray hit is sufficient without a surface normal");
    Check(surface == new Vector3(15, 75.1f, 25) && probe.Error == null, "keep exact horizontal position");
    Check(rays.Count == 1 && rays[0].Y == 77, "query the player's current floor first");
});
Run("nearby floor is preferred over an overhead roof", () =>
{
    var probe = new GroundSurfaceProbe();
    bool Raycast(Vector3 origin, float distance, out Vector3 hit)
    { hit = new(origin.X, origin.Y > 150 ? 150 : 75, origin.Z); return true; }
    Check(probe.TrySurface(new(0, 75, 0), Raycast, out var surface) && surface.Y == 75.1f,
        "standing below a roof must not select the roof for recovery");
    Check(probe.TrySurface(new(1, -20, 0), Raycast, out surface) && surface.Y == 75.1f,
        "underground steps continue using the last verified floor as a reference");
});
Run("surface probe falls back for elevation changes and remembers the new height", () =>
{
    var probe = new GroundSurfaceProbe(); var rays = new List<Vector3>();
    bool Raycast(Vector3 origin, float distance, out Vector3 hit)
    { rays.Add(origin); hit = new(origin.X, 201, origin.Z); return origin.Y >= 201; }
    Check(probe.TrySurface(new(0, 75, 0), Raycast, out var surface) && surface.Y == 201.1f, "higher ground found by fallback");
    Check(rays.Count == 2 && rays[0].Y == 77 && rays[1].Y == 1024, "near ray precedes fallback");
    Check(probe.TrySurface(new(1, -20, 0), Raycast, out _) && rays.Count == 3 && Math.Abs(rays[2].Y - 203.1f) < .001f,
        "new elevation becomes the next local reference");
});
Run("surface misses and invalid intersection positions retain diagnostics", () =>
{
    foreach (var invalid in new[] { new Vector3(float.NaN, 0, 0), new(0, -20, 0), new(5, 75, 0), new(0, 2000, 0) })
    {
        var probe = new GroundSurfaceProbe();
        bool Raycast(Vector3 origin, float distance, out Vector3 hit) { hit = invalid; return true; }
        Check(!probe.TrySurface(new(0, 75, 0), Raycast, out _) && probe.Error!.Contains("返回位置无效"),
            "successful native return with an invalid point is not accepted");
    }
    var missing = new GroundSurfaceProbe();
    bool Miss(Vector3 origin, float distance, out Vector3 hit) { hit = default; return false; }
    Check(!missing.TrySurface(new(0, 75, 0), Miss, out _) && missing.Error!.Contains("射线未命中") && missing.Error.Contains("近处探测") && missing.Error.Contains("高空探测"),
        "report actual miss and both attempted probes");
});
Run("surface height cache is reset between movement contexts", () =>
{
    var probe = new GroundSurfaceProbe(); var rays = new List<Vector3>();
    bool Raycast(Vector3 origin, float distance, out Vector3 hit)
    { rays.Add(origin); hit = new(origin.X, 75, origin.Z); return true; }
    Check(probe.TrySurface(new(0, 75, 0), Raycast, out _), "prime old height");
    probe.Reset(); rays.Clear();
    Check(probe.TrySurface(new(0, -20, 0), Raycast, out _) && rays.Count == 1 && rays[0].Y == 1024,
        "a new context cannot reuse an old surface height");
});
Run("underground hunt queries ground only when ending the session", () =>
{
    var f = new UnderFixture();
    bool Raycast(Vector3 origin, float distance, out Vector3 hit)
    { hit = new(origin.X, 75, origin.Z); return true; }
    f.Runtime.SurfaceRaycast = Raycast;
    f.Start(RouteCatalog.Load());
    for (var i = 0; i < 20; i++) f.Tick();
    Check(f.Engine.Running && f.Runtime.Moves > 0 && f.Runtime.Position.Y == -20 && f.Runtime.SurfaceQueries == 0,
        "startup and all movement steps are independent of surface rays");
    Check(f.Engine.Skipped == 0 && f.Engine.RouteIndex == 0 && f.Game.Uses == 0, "valid terrain never discards all candidates");
    f.Engine.Stop();
    Check(!f.Runtime.Leased && f.Runtime.Position.Y == 75.1f && f.Runtime.SurfaceQueries == 1, "probe the current position only on stop");
});
Run("underground starts and continues when every terrain ray would miss", () =>
{
    var f = new UnderFixture();
    bool Miss(Vector3 origin, float distance, out Vector3 hit) { hit = default; return false; }
    f.Runtime.SurfaceRaycast = Miss; f.Start(RouteCatalog.Load());
    for (var i = 0; i < 100; i++) f.Tick();
    Check(f.Engine.Running && f.Engine.Phase != HuntPhase.Error && f.Engine.Skipped == 0,
        "missing collision data does not stop the route");
    Check(f.Runtime.SurfaceQueries == 0 && f.Nav.Error == null, "no mandatory terrain queries");
    Check(f.Runtime.Moves > 0 && f.Runtime.Leased && f.Game.Uses == 0, "normal underground patrol continues");
});
Run("underground native movement failure still stops with its actual cause", () =>
{
    var f = new UnderFixture(); f.Start(); f.Tick(); f.Tick();
    var before = f.Runtime.Position; f.Runtime.FailMove = true; f.Tick();
    Check(f.Engine.Phase == HuntPhase.Error && !f.Engine.Running && f.Engine.Skipped == 0, "stop immediately for a movement failure");
    Check(f.Engine.Status.Contains("move failed") && !f.Engine.Status.Contains("vnavmesh"), "keep native errors distinct from optional terrain queries");
    Check(!f.Runtime.Leased && f.Runtime.Position == new Vector3(before.X, 75, before.Z), "restore vertically before stopping");
});
Run("underground stalled native movement does not discard a whole route", () =>
{
    var f = new UnderFixture(); f.Runtime.IgnoreMovement = true; f.Start(RouteCatalog.Load()); f.Tick();
    f.Tick(21000); f.Tick(1600); f.Tick(21000);
    Check(f.Engine.Phase == HuntPhase.Error && !f.Engine.Running && f.Engine.Skipped == 0, "bounded retry stops at the first point");
    Check(f.Engine.Status.Contains("长时间未移动") && f.Engine.Status.Contains("当前位置") && !f.Engine.Status.Contains("vnavmesh"),
        "report missing position progress and its coordinates");
    Check(!f.Runtime.Leased, "stalled movement releases its input lock");
});
Run("underground motion uses DR altitude and speed without frame hitch jumps", () =>
{
    var onFoot = UndergroundMotion.Step(new(0, 80, 0), new(100, -20, 0), false, .1f);
    var mounted = UndergroundMotion.Step(new(0, 80, 0), new(100, -20, 0), true, .1f);
    Check(Math.Abs(onFoot.X - 1.2f) < .001f && onFoot.Y == -20, "12 units per second underground");
    Check(Math.Abs(mounted.X - 2.4f) < .001f && mounted.Y == -20, "24 mounted");
    Check(UndergroundMotion.Step(Vector3.Zero, new(100, -20, 0), true, 60).X <= 2.401f, "hitch is clamped");
    Check(UndergroundMotion.Step(new(10, -20, 10), new(10, 201, 10), false, .1f) == new Vector3(10, 201, 10), "same XZ can surface at exact carrot height");
});
Run("DR speed stays constant across frame rates and diagonal headings", () =>
{
    foreach (var mounted in new[] { false, true })
    foreach (var fps in new[] { 10, 15, 30, 60, 144, 240 })
    {
        var runtime = new FakeUndergroundRuntime { Mounted = mounted };
        using var nav = new UndergroundNavigation(runtime);
        var start = runtime.Position;
        nav.MoveTo(start, new(600, -20, 800));
        var maxStep = 0f;
        for (var i = 0; i < fps * 2; i++)
        {
            var previous = runtime.Position;
            runtime.AdvanceFrame(1f / fps); nav.Update();
            maxStep = Math.Max(maxStep, UndergroundMotion.HorizontalDistance(previous, runtime.Position));
        }
        Check(Math.Abs(UndergroundMotion.HorizontalDistance(start, runtime.Position) - (mounted ? 48 : 24)) < .002f,
            $"two game seconds cover the DR distance at {fps} FPS, mounted={mounted}");
        Check(maxStep <= (mounted ? 24f : 12f) / fps + .00002f && runtime.Moves == fps * 2,
            "diagonal travel uses one scalar speed budget per frame");
    }
});
Run("same game frame cannot move twice across retarget stop and reacquire", () =>
{
    var runtime = new FakeUndergroundRuntime { Mounted = true, Frame = new(123, 1f / 60) };
    using var nav = new UndergroundNavigation(runtime);
    var target = new Vector3(100, -20, 0);
    nav.MoveTo(runtime.Position, target); nav.Update();
    for (var i = 0; i < 10; i++) nav.Update();
    nav.Stop(); nav.MoveTo(runtime.Position, target); nav.Update();
    nav.EndSession(); nav.MoveTo(runtime.Position, target); nav.Update();
    Check(runtime.Moves == 1 && Math.Abs(runtime.Position.X - .4f) < .00001f, "one budget survives all same-frame restarts");
    runtime.AdvanceFrame(1f / 60); nav.Update();
    Check(runtime.Moves == 2 && Math.Abs(runtime.Position.X - .8f) < .00001f, "next frame grants exactly one new budget");
});
Run("skipped and wrapped game frame counters never accumulate movement", () =>
{
    var runtime = new FakeUndergroundRuntime { Mounted = true, Frame = new(uint.MaxValue, 1f / 60) };
    using var nav = new UndergroundNavigation(runtime);
    nav.MoveTo(runtime.Position, new(100, -20, 0)); nav.Update();
    runtime.AdvanceFrame(1f / 60); nav.Update();
    Check(runtime.Frame.Index == 0 && Math.Abs(runtime.Position.X - .8f) < .00001f, "counter wrap continues normally");
    runtime.Frame = new(10000, 1f / 60); nav.Update(); nav.Update();
    Check(runtime.Moves == 3 && Math.Abs(runtime.Position.X - 1.2f) < .00001f, "missed frames are discarded");
});
Run("hitch budget is discarded instead of repaid on later frames", () =>
{
    var runtime = new FakeUndergroundRuntime { Mounted = true };
    using var nav = new UndergroundNavigation(runtime);
    nav.MoveTo(runtime.Position, new(100, -20, 0));
    runtime.AdvanceFrame(10); nav.Update();
    Check(Math.Abs(runtime.Position.X - 2.4f) < .00001f, "ten-second hitch has at most 100ms of travel");
    runtime.AdvanceFrame(1f / 60); nav.Update();
    Check(Math.Abs(runtime.Position.X - 2.8f) < .00001f && runtime.Moves == 2, "normal next frame has no debt");
});
Run("game frame time controls travel independently from engine wall time", () =>
{
    var f = new UnderFixture(); f.Start(); f.Tick();
    var before = f.Runtime.Position;
    f.Tick(5000, 1f / 60);
    Check(Math.Abs(UndergroundMotion.HorizontalDistance(before, f.Runtime.Position) - .2f) < .00001f,
        "five wall seconds with one 60-FPS game frame use the DR foot step");
    var position = f.Runtime.Position; var moves = f.Runtime.Moves;
    f.Tick(5000, 0);
    Check(f.Runtime.Position == position && f.Runtime.Moves == moves && f.Engine.Running, "zero game time does not send movement");
});
Run("mounted speed changes immediately when dismounting", () =>
{
    var runtime = new FakeUndergroundRuntime { Mounted = true };
    using var nav = new UndergroundNavigation(runtime);
    nav.MoveTo(runtime.Position, new(100, -20, 0));
    runtime.AdvanceFrame(1f / 60); nav.Update();
    runtime.Mounted = false; runtime.AdvanceFrame(1f / 60); nav.Update();
    Check(Math.Abs(runtime.Position.X - .6f) < .00001f, "0.4 mounted plus 0.2 on foot, with no stale mount speed");
    runtime.Mounted = true; runtime.AdvanceFrame(1f / 60); nav.Update();
    Check(Math.Abs(runtime.Position.X - 1f) < .00001f, "remount restores DR speed");
});
Run("close targets cannot bypass the frame budget or surface early", () =>
{
    var runtime = new FakeUndergroundRuntime();
    using var nav = new UndergroundNavigation(runtime);
    var target = new Vector3(.03f, 120, 0);
    nav.MoveTo(runtime.Position, target);
    runtime.AdvanceFrame(.001f); nav.Update();
    Check(Math.Abs(runtime.Position.X - .012f) < .000001f && runtime.Position.Y == -20 && nav.IsBusy,
        "a target inside the former snap tolerance still requires several frames");
    runtime.AdvanceFrame(.001f); nav.Update();
    Check(Math.Abs(runtime.Position.X - .024f) < .000001f && runtime.Leased, "second frame remains within budget");
    runtime.AdvanceFrame(.001f); nav.Update();
    Check(runtime.Position == target && !nav.IsBusy && !runtime.Leased, "final fractional step arrives exactly without overshoot");
});
Run("zero game delta neither tunnels nor sends unchanged positions", () =>
{
    var runtime = new FakeUndergroundRuntime();
    using var nav = new UndergroundNavigation(runtime);
    var start = runtime.Position;
    nav.MoveTo(start, new(.03f, -20, 0));
    for (var i = 0; i < 5; i++) { runtime.AdvanceFrame(0); nav.Update(); }
    Check(runtime.Position == start && runtime.Moves == 0 && nav.Error == null, "paused game frames emit no movement");
    runtime.AdvanceFrame(.001f); nav.Update();
    Check(Math.Abs(runtime.Position.X - .012f) < .000001f && runtime.Moves == 1, "resumption uses only its current frame");
});
Run("invalid game frame time stops movement and releases controls", () =>
{
    foreach (var seconds in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, -.1f })
    {
        var runtime = new FakeUndergroundRuntime();
        using var nav = new UndergroundNavigation(runtime);
        nav.MoveTo(runtime.Position, new(100, -20, 0)); runtime.AdvanceFrame(); nav.Update();
        var previous = runtime.Position;
        runtime.AdvanceFrame(seconds); nav.Update();
        Check(nav.Error != null && !nav.IsBusy && !runtime.Leased && runtime.Moves == 1, "invalid timing cannot reach the native writer");
        Check(runtime.Position.X == previous.X && runtime.Position.Z == previous.Z && runtime.Position.Y == 75,
            "cleanup restores only the verified ground height");
    }
});
Run("underground survey stays below while stopped and returns vertically on pause", () =>
{
    var runtime = new FakeUndergroundRuntime(); var nav = new UndergroundNavigation(runtime);
    var goal = nav.SurveyDestination(new(100, 75, 0)); nav.MoveTo(runtime.Position, goal);
    runtime.AdvanceFrame(); nav.Update(); var below = runtime.Position;
    Check(below.Y == -20 && runtime.Leased && runtime.Moves == 1, "underground lease active");
    nav.Stop(); runtime.AdvanceFrame(1); nav.Update();
    Check(runtime.Position == below && runtime.Leased, "survey dwell keeps collision controlled");
    nav.EndSession();
    Check(!runtime.Leased && runtime.Position.Y == 75 && runtime.Position.X == below.X, "same XZ restoration");
    var moves = runtime.Moves; runtime.AdvanceFrame(100); nav.Update();
    Check(runtime.Moves == moves && runtime.Releases == 1, "no late movement after release");
});
Run("surface interaction releases movement locks before item actions", () =>
{
    var runtime = new FakeUndergroundRuntime(); var nav = new UndergroundNavigation(runtime);
    nav.MoveTo(runtime.Position, new(2, 120, 0));
    runtime.AdvanceFrame(); nav.Update(); Check(runtime.Position.Y == -20 && runtime.Leased, "approach below ground");
    runtime.AdvanceFrame(); nav.Update();
    Check(runtime.Position == new Vector3(2, 120, 0) && !runtime.Leased && !nav.IsBusy, "rise to exact target and unlock");
    Check(runtime.RestoredSurfaces.Count == 0, "successful surface arrival is not overwritten by terrain lookup");
});
Run("reported underground position can be crossed without any ground hits", () =>
{
    var runtime = new FakeUndergroundRuntime { Position = new(730, 75, 342.6806f), SurfaceAvailable = false };
    using var nav = new UndergroundNavigation(runtime);
    var target = new Vector3(850, -20, 342.6806f);
    nav.MoveTo(runtime.Position, target);
    for (var i = 0; i < 101; i++) { runtime.AdvanceFrame(); nav.Update(); }
    Check(nav.Error == null && runtime.Position == target && runtime.Leased, "cross x=733.5172 and finish the route without a surface check");
    Check(runtime.SurfaceQueries == 0, "zero raycasts along the full route");
    nav.EndSession();
    Check(!runtime.Leased && runtime.Position == target && runtime.RestoredSurfaces.Count == 0,
        "a missed exit probe never jumps back to the old starting coordinates");
});
Run("ground query exceptions cannot block movement or cleanup", () =>
{
    var runtime = new FakeUndergroundRuntime { FailSurface = true };
    using var nav = new UndergroundNavigation(runtime);
    nav.MoveTo(runtime.Position, new(100, -20, 0));
    for (var i = 0; i < 10; i++) { runtime.AdvanceFrame(); nav.Update(); }
    var position = runtime.Position;
    Check(nav.Error == null && runtime.Moves == 10 && runtime.SurfaceQueries == 0, "no query can throw while moving");
    nav.EndSession();
    Check(!runtime.Leased && runtime.Releases == 1 && runtime.Position == position, "failed recovery still releases every control");
});
Run("stop uses current-position terrain instead of an old surface height", () =>
{
    var runtime = new FakeUndergroundRuntime();
    using var nav = new UndergroundNavigation(runtime);
    nav.MoveTo(runtime.Position, new(100, -20, 0));
    for (var i = 0; i < 10; i++) { runtime.AdvanceFrame(); nav.Update(); }
    bool Raycast(Vector3 origin, float distance, out Vector3 hit)
    { hit = new(origin.X, 201, origin.Z); return true; }
    runtime.SurfaceRaycast = Raycast;
    var position = runtime.Position; nav.EndSession();
    Check(runtime.Position == new Vector3(position.X, 201.1f, position.Z), "use the new surface at current X/Z, not starting Y=75");
    Check(!runtime.Leased && runtime.SurfaceQueries == 1, "single recovery operation");
});
Run("known start height can recover only at the same horizontal position", () =>
{
    var runtime = new FakeUndergroundRuntime { SurfaceAvailable = false };
    using var nav = new UndergroundNavigation(runtime);
    nav.MoveTo(runtime.Position, new(0, -20, 0)); runtime.AdvanceFrame(); nav.Update();
    nav.EndSession();
    Check(runtime.Position == new Vector3(0, 75, 0) && !runtime.Leased, "exact same-position start is a valid fallback");
});
Run("restart underground without terrain data can still reach a live object height", () =>
{
    var runtime = new FakeUndergroundRuntime { Position = new(733.5172f, -20, 342.6806f), SurfaceAvailable = false };
    using var nav = new UndergroundNavigation(runtime);
    var target = new Vector3(740, 100, 342.6806f);
    nav.MoveTo(runtime.Position, target);
    for (var i = 0; i < 10; i++) { runtime.AdvanceFrame(); nav.Update(); }
    Check(runtime.Position == target && !runtime.Leased && !nav.IsBusy && nav.Error == null,
        "target object's own coordinates suffice to surface");
    Check(runtime.SurfaceQueries == 0, "interaction arrival does not depend on a ray");
});
Run("invalid target coordinates are rejected before acquiring control", () =>
{
    var runtime = new FakeUndergroundRuntime();
    using var nav = new UndergroundNavigation(runtime);
    nav.MoveTo(runtime.Position, new(float.NaN, -20, 0)); nav.Update();
    Check(nav.Error != null && !runtime.Leased && runtime.Moves == 0, "removing ray gates does not remove coordinate validation");
});
Run("failed underground acquire cannot emit movement or retain a lease", () =>
{
    var runtime = new FakeUndergroundRuntime { FailAcquire = true }; var nav = new UndergroundNavigation(runtime);
    nav.MoveTo(runtime.Position, new(100, -20, 0)); nav.Update();
    Check(nav.Error != null && !runtime.Leased && runtime.Moves == 0, "failed acquire is bounded");
});
Run("underground native movement failure still releases controls", () =>
{
    var runtime = new FakeUndergroundRuntime { FailMove = true }; var nav = new UndergroundNavigation(runtime);
    nav.MoveTo(runtime.Position, new(100, -20, 0)); runtime.AdvanceFrame(); nav.Update();
    Check(nav.Error != null && !runtime.Leased && !nav.IsBusy, "movement error cleanup");
});
Run("DR removal while underground stops and returns to verified ground", () =>
{
    var runtime = new FakeUndergroundRuntime(); var nav = new UndergroundNavigation(runtime);
    nav.MoveTo(runtime.Position, new(100, -20, 0)); runtime.AdvanceFrame(); nav.Update();
    runtime.Ready = false; runtime.AdvanceFrame(); nav.Update();
    Check(nav.Error != null && !runtime.Leased && runtime.Position.Y == 75, "dependency loss cleanup");
});
Run("underground is preferred with ground navigation as a startup fallback", () =>
{
    var runtime = new FakeUndergroundRuntime(); var under = new UndergroundNavigation(runtime);
    var ground = new FakeNav(); var nav = new PreferredNavigation(under, ground);
    nav.Configure(true, "unavailable");
    Check(nav.UsesUnderground && nav.SurveyDestination(new(1, 200, 2)).Y == -20, "prefer DR");
    runtime.Ready = false; nav.Configure(true, "DR disabled");
    Check(!nav.UsesUnderground && nav.Description.Contains("DR disabled") && nav.IsReady, "visible fallback");
    runtime.Ready = true; nav.Configure(false, "");
    Check(!nav.UsesUnderground && nav.SurveyDestination(new(1, 200, 2)).Y == 200, "explicit ground choice respected");
    nav.Configure(true, ""); ground.IsAvailable = false;
    Check(!nav.IsAvailable, "existing vnav task is not overwritten");
});
Run("underground search sees carrots far above the tunnel", () =>
{
    var f = new UnderFixture(); f.Start();
    f.Runtime.Position = new(0, -20, 0);
    f.Objects = [new(10, Ids.Carrot, new(1, 201, 0), false)]; f.Tick();
    Check(f.Engine.Phase == HuntPhase.ApproachingCarrot, "horizontal visibility across 221m height gap");
    Check(f.Game.Uses == 0, "detection cannot use underground");
});
Run("underground last carrot surfaces uses and opens before completion", () =>
{
    var f = new UnderFixture(); f.Runtime.SurfaceAvailable = false; f.Start();
    f.Tick(); f.Tick();
    Check(f.Runtime.Leased && f.Runtime.Position.Y == -20, "travel underground");
    f.Objects = [new(10, Ids.Carrot, new(4, 75, 0), false)];
    for (var i = 0; i < 30 && f.Game.Uses == 0; i++) f.Tick();
    Check(f.Game.Uses == 1 && f.Runtime.Position.Y == 75 && !f.Runtime.Leased, "item only after surfacing/unlocking");
    f.Carrots = 0; f.Objects = []; f.Tick();
    Check(f.Engine.Running && f.Engine.Phase == HuntPhase.WaitingChest, "last carrot still waits");
    f.Objects = [new(20, Ids.BunnyChest, new(4, 75, 0), true)];
    for (var i = 0; i < 15 && f.Game.Interacts == 0; i++) f.Tick();
    Check(f.Game.Interacts == 1, "opened surfaced chest");
    f.Objects = []; f.Tick(); f.Tick(1600);
    Check(f.Engine.Phase == HuntPhase.Returning && f.Engine.Opened == 1 && !f.Runtime.Leased, "release underground control before returning");
    f.Tick(500);
    Check(f.Game.Returns == 1 && !f.Runtime.Leased, "native return starts only after final chest and movement release");
    f.ReturnCasting = true; f.Tick();
    f.ReturnCasting = false; f.Runtime.Position += new Vector3(100, 0, 0); f.Tick();
    Check(f.Engine.Phase == HuntPhase.Completed && !f.Runtime.Leased, "complete after return transfer");
    Check(f.Runtime.SurfaceQueries == 0, "the complete carrot transaction needs no terrain ray");
});
Run("engine pause and stop release underground leases and do not resume old moves", () =>
{
    foreach (var pause in new[] { false, true })
    {
        var f = new UnderFixture(); f.Start(); f.Tick(); f.Tick();
        if (pause) f.Engine.SetPaused(true); else f.Engine.Stop();
        var moves = f.Runtime.Moves; f.Tick(60000);
        Check(!f.Runtime.Leased && f.Runtime.Position.Y == 75 && f.Runtime.Moves == moves, "end session restored ground");
        if (pause)
        {
            f.Engine.SetPaused(false); f.Tick(); f.Tick();
            Check(f.Runtime.Leased && f.Runtime.Position.Y == -20, "resume acquires a fresh lease");
        }
    }
});
Run("combat and territory changes release underground control", () =>
{
    var f = new UnderFixture(); f.Start(); f.Tick(); f.Tick(); f.Combat = true; f.Tick();
    Check(!f.Runtime.Leased && f.Engine.Running, "combat pauses and surfaces");
    f.Combat = false; f.Tick(); f.Tick();
    Check(f.Runtime.Leased, "resume underground after combat");
    f.Territory = 999; f.Runtime.ContextValid = false; var position = f.Runtime.Position; var queries = f.Runtime.SurfaceQueries; f.Tick();
    Check(!f.Runtime.Leased && !f.Engine.Running && f.Runtime.Position == position, "never restore an old coordinate into a new zone");
    Check(f.Runtime.SurfaceQueries == queries, "never probe terrain in a changed movement context");
});

Run("ordinary carrot recovers persistent airborne state after dismount without using items early", () =>
{
    var point = new Vector3(-439.0463f, 115.82392f, 184.4665f);
    var f = new Fixture(); f.Nav.UsesUnderground = true;
    f.World = f.World with { Position = point, Mounted = true, Objects = [new(100, Ids.Carrot, point, false)] };
    f.Start([new(2, point, 1)]); f.Tick();
    f.World = f.World with { MovementRestricted = true, Moving = true }; f.Tick(); f.Tick(500);
    Check(f.Game.Dismounts == 1 && f.Nav.LandingRecoveries == 0, "dismount precedes any landing correction");
    f.World = f.World with { Mounted = false }; f.Tick(); f.Tick(1999);
    Check(f.Nav.LandingRecoveries == 0, "allow a normal landing before attempting recovery");
    f.Tick(1);
    Check(f.Nav.LandingRecoveries == 1 && f.Game.Uses == 0 && !f.Nav.IsBusy, "correct the stuck landing with movement released");
    f.Tick(500); Check(f.Game.Uses == 0 && f.Nav.LandingRecoveries == 1, "request acceptance is not landing confirmation");
    f.World = f.World with { MovementRestricted = false, Moving = false }; f.Tick(); f.Tick(1600);
    Check(f.Game.Uses == 1 && f.Engine.Phase == HuntPhase.ConfirmingItem, "continue original item flow only after game confirms landing");
    Check(f.Logs.Any(l => l.Contains("下坐骑后仍无法落地")), "recovery is logged with a reason");
});
Run("ordinary landing with zero configured delay adds no correction or extra wait", () =>
{
    var f = new Fixture(); f.Nav.UsesUnderground = true; f.Start(); f.ShowCarrot(); f.Tick();
    f.World = f.World with { MovementRestricted = true }; f.Tick(); f.Tick(500);
    f.World = f.World with { MovementRestricted = false }; f.Tick(); f.Tick(500);
    Check(f.Nav.LandingRecoveries == 0 && f.Game.Uses == 1, "normal landing resumes immediately under existing action timing");
});
Run("unconfirmed landing recovery has a bounded retry count even while the hunt clock is paused", () =>
{
    foreach (var accepted in new[] { true, false })
    {
        var f = new Fixture(); f.Nav.UsesUnderground = true; f.Nav.LandingResult = accepted; f.Start(); f.ShowCarrot(); f.Tick();
        f.World = f.World with { MovementRestricted = true }; f.Tick();
        for (var i = 0; i < 4; i++) f.Tick(2000);
        Check(f.Nav.LandingRecoveries == 3 && f.Engine.Phase == HuntPhase.Error && !f.Nav.IsBusy, "never correct every frame or wait forever");
        Check(f.Game.Uses == 0 && f.Game.Interacts == 0 && f.Game.Returns == 0, "failed landing cannot spend a carrot or abandon it via return");
    }
});
Run("landing recovery honors combat busy casting missing inventory and manual pause", () =>
{
    foreach (var block in new Func<WorldSnapshot, WorldSnapshot>[] {
        s => s with { InCombat = true }, s => s with { Busy = true },
        s => s with { Casting = true }, s => s with { InventoryReady = false } })
    {
        var f = new Fixture(); f.Nav.UsesUnderground = true; f.Start(); f.ShowCarrot(); f.Tick();
        f.World = f.World with { MovementRestricted = true }; f.Tick(); var waiting = f.World;
        f.World = block(waiting); f.Tick(60000);
        Check(f.Nav.LandingRecoveries == 0 && f.Engine.Running, "other blocking conditions prevent a correction");
        f.World = waiting; f.Tick(); f.Tick(2000);
        Check(f.Nav.LandingRecoveries == 1, "resume recovery with a fresh wait after other blockers end");
    }
    var paused = new Fixture(); paused.Nav.UsesUnderground = true; paused.Start(); paused.ShowCarrot(); paused.Tick();
    paused.World = paused.World with { MovementRestricted = true }; paused.Tick(); paused.Engine.SetPaused(true); paused.Tick(60000);
    Check(paused.Nav.LandingRecoveries == 0, "manual pause cannot reposition the character");
    paused.Engine.SetPaused(false); paused.Tick(); paused.Tick(2000);
    Check(paused.Nav.LandingRecoveries == 1, "manual resume retains the interaction but resets recovery timing");
});
Run("landing recovery cannot run far away in ground mode after stop or across a zone change", () =>
{
    foreach (var change in new Func<WorldSnapshot, WorldSnapshot>[] {
        s => s with { Position = new(10, 0, 0) }, s => s with { Position = new(1, -20, 0) },
        s => s with { Objects = [] }, s => s with { BetweenAreas = true }, s => s with { Territory = 999 } })
    {
        var f = new Fixture(); f.Nav.UsesUnderground = true; f.Start(); f.ShowCarrot(); f.Tick();
        f.World = change(f.World with { MovementRestricted = true }); f.Tick(); f.Tick(5000);
        Check(f.Nav.LandingRecoveries == 0, "no recovery outside the live nearby interaction");
    }
    var ground = new Fixture(); ground.Start(); ground.ShowCarrot(); ground.Tick();
    ground.World = ground.World with { MovementRestricted = true }; ground.Tick(); ground.Tick(5000);
    Check(ground.Nav.LandingRecoveries == 0, "ground navigation is unchanged");
    var stopped = new Fixture(); stopped.Nav.UsesUnderground = true; stopped.Start(); stopped.ShowCarrot(); stopped.Tick();
    stopped.World = stopped.World with { MovementRestricted = true }; stopped.Tick(); stopped.Engine.Stop(); stopped.Tick(5000);
    Check(stopped.Nav.LandingRecoveries == 0, "stop cancels pending landing recovery");
});
Run("missing target during landing recovery stops without moving to stale coordinates", () =>
{
    var f = new Fixture(); f.Nav.UsesUnderground = true; f.Start(); f.ShowCarrot(); f.Tick();
    f.World = f.World with { MovementRestricted = true }; f.Tick();
    f.World = f.World with { Objects = [] }; f.Tick(2000);
    Check(f.Nav.LandingRecoveries == 0 && f.Engine.Phase == HuntPhase.Error, "a vanished target cannot authorize correction");
});
Run("final chest landing recovery still requires normal interaction and disappearance before return", () =>
{
    var f = new Fixture(1); f.Nav.UsesUnderground = true; f.Start(); f.IssueItem();
    f.World = f.World with { Carrots = 0, Objects = [Fixture.Chest(20)] }; f.Tick(); f.Tick();
    f.World = f.World with { MovementRestricted = true }; f.Tick(); f.Tick(2000);
    Check(f.Nav.LandingRecoveries == 1 && f.Game.Interacts == 0 && f.Game.Returns == 0, "final chest is retained during landing recovery");
    f.World = f.World with { MovementRestricted = false }; f.Tick(); f.Tick(500);
    Check(f.Game.Interacts == 1 && f.Engine.Opened == 0, "normal chest interaction resumes after landing");
    f.World = f.World with { Objects = [] }; f.Tick(); f.Tick(1600); f.FinishReturn();
    Check(f.Engine.Opened == 1 && f.Engine.Phase == HuntPhase.Completed && f.Game.Returns == 1, "finish the chest and only then return");
});
Run("reported stuck coordinate moves to a different nearby floor without reacquiring collision or input control", () =>
{
    var target = new Vector3(-400.528f, 2.999999f, -518.3032f);
    var runtime = new FakeUndergroundRuntime { Position = target + new Vector3(1, 0, 0) };
    runtime.SurfaceRaycast = (Vector3 origin, float distance, out Vector3 hit) => { hit = new(origin.X, 3.2f, origin.Z); return true; };
    var nav = new UndergroundNavigation(runtime); nav.MoveTo(runtime.Position, target); runtime.AdvanceFrame(); nav.Update();
    Check(!runtime.Leased && runtime.SurfaceQueries == 0, "normal surface arrival still needs no raycast");
    runtime.Position = target - new Vector3(0, .1f, 0);
    var moves = runtime.Moves;
    Check(nav.TryRecoverLanding(target, out _), "nearby verified floor permits recovery");
    Check(runtime.LandingCorrections == 0 && nav.IsRecoveringLanding, "planning cannot grant an immediate position jump");
    nav.Update(); Check(runtime.LandingCorrections == 0, "the last tunnel step already used this frame's movement budget");
    for (var i = 0; i < 40 && nav.IsRecoveringLanding; i++) { runtime.AdvanceFrame(1f / 60); nav.Update(); }
    Check(UndergroundMotion.HorizontalDistance(runtime.Position, target) > 1 && Math.Abs(runtime.Position.Y - 3.45f) < .001f,
        "leave the original stuck XZ coordinate, unlike repeated vertical correction");
    Check(Vector3.Distance(runtime.Position, target) < 2, "resuming approach must not drive back into the stuck center");
    Check(!runtime.Leased && !nav.IsBusy && runtime.Moves == moves && runtime.LandingCorrections > 1, "recovery is bounded frame stepping with normal collision and input");
});
Run("landing correction rejects unknown or distant surfaces and changed runtime contexts", () =>
{
    var target = new Vector3(1, 75, 0);
    foreach (var kind in new[] { "miss", "ceiling", "down-normal", "steep", "bad-normal", "blocked", "foreign-xz", "nan", "unloaded", "changed-zone", "mounted", "leased", "probe-throws" })
    {
        var runtime = new FakeUndergroundRuntime { Position = target };
        var nav = new UndergroundNavigation(runtime);
        switch (kind)
        {
            case "miss": runtime.SurfaceAvailable = false; break;
            case "ceiling": runtime.SurfaceRaycast = (Vector3 o, float d, out Vector3 h) => { h = new(o.X, 200, o.Z); return true; }; break;
            case "down-normal": runtime.LandingNormal = -Vector3.UnitY; break;
            case "steep": runtime.LandingNormal = Vector3.UnitX; break;
            case "bad-normal": runtime.LandingNormal = new(float.NaN); break;
            case "blocked": runtime.ClearLandingPath = false; break;
            case "foreign-xz": runtime.SurfaceRaycast = (Vector3 o, float d, out Vector3 h) => { h = new(o.X + 50, 75, o.Z); return true; }; break;
            case "nan": runtime.SurfaceRaycast = (Vector3 o, float d, out Vector3 h) => { h = new(float.NaN); return true; }; break;
            case "unloaded": runtime.Ready = false; break;
            case "changed-zone": runtime.ContextValid = false; break;
            case "mounted": runtime.Mounted = true; break;
            case "leased": nav.MoveTo(target, target + new Vector3(100, 0, 0)); break;
            case "probe-throws": runtime.FailSurface = true; break;
        }
        Check(!nav.TryRecoverLanding(target, out var detail) && detail.Length > 0 && runtime.Position == target && runtime.LandingCorrections == 0,
            "reject " + kind + " without a native position write");
    }
});

Run("colliders without a normal use a supported floor footprint instead of rejecting every landing point", () =>
{
    var runtime = new FakeUndergroundRuntime { LandingNormal = Vector3.Zero }; var nav = new UndergroundNavigation(runtime);
    Check(nav.TryRecoverLanding(runtime.Position, out _), "zero native normal can be verified with adjacent downward hits");
    runtime.AdvanceFrame(); nav.Update(); runtime.AdvanceFrame(); nav.Update();
    Check(!nav.IsRecoveringLanding && runtime.LandingCorrections > 0 && runtime.SurfaceQueries >= 5, "verify support before changing position");
    bool Edge(Vector3 p, out LandingSurface h) { h = new(p, Vector3.Zero); return p.X <= 0; }
    Check(!LandingRecovery.TryFloor(Vector3.Zero, Edge, out _), "missing support on one side cannot establish a floor");
    bool Cliff(Vector3 p, out LandingSurface h) { h = new(new(p.X, p.X > 0 ? 1 : 0, p.Z), Vector3.Zero); return true; }
    Check(!LandingRecovery.TryFloor(Vector3.Zero, Cliff, out _), "a discontinuous ledge is not a flat landing footprint");
});
Run("unconfirmed landing retries use distinct nearby positions instead of repeating the same lift", () =>
{
    var runtime = new FakeUndergroundRuntime(); var nav = new UndergroundNavigation(runtime); var target = runtime.Position;
    var attempted = new List<Vector3>();
    for (var attempt = 0; attempt < 3; attempt++)
    {
        Check(nav.TryRecoverLanding(target, out _), "another nearby floor can be tried");
        for (var frame = 0; frame < 40 && nav.IsRecoveringLanding; frame++) { runtime.AdvanceFrame(1f / 60); nav.Update(); }
        Check(!nav.IsRecoveringLanding && nav.Error == null, "bounded movement reaches each chosen floor");
        Check(attempted.All(p => UndergroundMotion.HorizontalDistance(p, runtime.Position) >= .75f), "retry never repeats the previous landing coordinate");
        attempted.Add(runtime.Position);
    }
});
Run("landing recovery obeys per-game-frame speed at normal FPS and across frame hitches", () =>
{
    foreach (var seconds in new[] { 1f / 144, 1f / 60, .1f, 3f, 0f })
    {
        var runtime = new FakeUndergroundRuntime(); var nav = new UndergroundNavigation(runtime);
        Check(nav.TryRecoverLanding(runtime.Position, out _), "begin local recovery");
        var before = runtime.Position; runtime.AdvanceFrame(seconds); nav.Update(); var after = runtime.Position;
        Check(UndergroundMotion.HorizontalDistance(before, after) <= 12 * Math.Min(seconds, .1f) + .0001f, "use DR foot speed with no hitch catch-up");
        nav.Update(); Check(runtime.Position == after, "a repeated update cannot spend the same frame twice");
        if (seconds == 0) Check(runtime.LandingCorrections == 0, "zero game delta cannot move");
    }
});
Run("landing recovery cancels immediately when the local ground path or context changes", () =>
{
    foreach (var change in new Action<FakeUndergroundRuntime>[] {
        r => r.SurfaceAvailable = false, r => r.ClearLandingPath = false, r => r.Mounted = true,
        r => r.ContextValid = false, r => r.Ready = false, r => r.Position += new Vector3(20, 0, 0) })
    {
        var runtime = new FakeUndergroundRuntime(); var nav = new UndergroundNavigation(runtime);
        Check(nav.TryRecoverLanding(runtime.Position, out _), "plan an initially valid recovery");
        change(runtime); var before = runtime.Position; runtime.AdvanceFrame(); nav.Update();
        Check(!nav.IsRecoveringLanding && nav.Error != null && runtime.Position == before && runtime.LandingCorrections == 0,
            "do not execute a previously valid plan after conditions change");
    }
});
Run("stopping a planned landing recovery cannot execute a delayed move", () =>
{
    foreach (var stop in new Action<UndergroundNavigation>[] { n => n.Stop(), n => n.EndSession(), n => n.CancelLandingRecovery() })
    {
        var runtime = new FakeUndergroundRuntime(); var nav = new UndergroundNavigation(runtime);
        nav.TryRecoverLanding(runtime.Position, out _); stop(nav); runtime.AdvanceFrame(); nav.Update();
        Check(!nav.IsRecoveringLanding && runtime.LandingCorrections == 0 && !runtime.Leased, "stop cancels the movement and holds no input or collision lease");
    }
});
Run("ordinary landing recovery resumes item use without navigating back to the initial position", () =>
{
    var f = new UnderFixture(); var target = f.Runtime.Position;
    f.Runtime.Position = target;
    f.Runtime.SurfaceRaycast = (Vector3 o, float d, out Vector3 h) => { h = new(o.X, target.Y, o.Z); return true; };
    f.Objects = [new(10, Ids.Carrot, target, true)]; f.Start([new(1, target, 1)]); f.Tick(); f.Tick();
    // A deterministic reproduction of the ineffective old correction: a
    // local collision pocket keeps the character airborne at the original XZ.
    // This is a model of the reported failure, not an in-game physics test.
    f.Airborne = () => UndergroundMotion.HorizontalDistance(f.Runtime.Position, target) < .8f;
    f.Tick(); f.Tick(2000);
    for (var i = 0; i < 40; i++) f.Tick(17, 1f / 60);
    f.Tick(1500);
    Check(f.Game.Uses == 1 && f.Engine.Phase == HuntPhase.ConfirmingItem, "use resumes after leaving the stuck area and finishing the short move");
    Check(f.Runtime.Moves == 0 && !f.Runtime.Leased && Vector3.Distance(f.Runtime.Position, target) < 2,
        "do not reacquire tunneling or route back to the bad center when the airborne flag clears mid-step");
});
Run("an airborne flag that never clears still stops after three distinct landing positions", () =>
{
    var f = new UnderFixture(); var target = f.Runtime.Position;
    f.Objects = [new(10, Ids.Carrot, target, true)]; f.Start([new(1, target, 1)]); f.Tick(); f.Tick(); f.Airborne = () => true;
    for (var i = 0; i < 650; i++) f.Tick(17, 1f / 60);
    Check(f.Engine.Phase == HuntPhase.Error && !f.Nav.IsRecoveringLanding && !f.Runtime.Leased, "bounded retries release all movement");
    Check(f.Game.Uses == 0 && f.Game.Returns == 0, "position changes never masquerade as confirmed landing");
});
Run("a canceled recovery step cannot leave a stale navigation error after the game lands naturally", () =>
{
    var f = new UnderFixture(); var target = f.Runtime.Position;
    f.Objects = [new(10, Ids.Carrot, target, true)]; f.Start([new(1, target, 1)]); f.Tick(); f.Tick(); f.Airborne = () => true;
    f.Tick(); f.Tick(2000); f.Tick(17, 1f / 60);
    f.Runtime.ClearLandingPath = false; f.Tick(17, 1f / 60);
    Check(!f.Nav.IsRecoveringLanding && f.Nav.Error != null && f.Game.Uses == 0, "a blocked step is recorded while still airborne");
    f.Airborne = () => false; f.Tick(); f.Tick(1500);
    Check(f.Game.Uses == 1 && f.Engine.Running && f.Nav.Error == null, "a real landing resumes the original interaction without a stale recovery error");
});
Run("engine cancels an in-progress landing move for combat casting pause or a vanished target", () =>
{
    foreach (var kind in new[] { "combat", "casting", "pause", "missing", "zone", "stop" })
    {
        var f = new UnderFixture(); var target = f.Runtime.Position;
        f.Objects = [new(10, Ids.Carrot, target, true)]; f.Start([new(1, target, 1)]); f.Tick(); f.Tick(); f.Airborne = () => true;
        f.Tick(); f.Tick(2000); Check(f.Nav.IsRecoveringLanding, "a recovery is actually pending before interruption");
        switch (kind)
        {
            case "combat": f.Combat = true; break;
            case "casting": f.ReturnCasting = true; break;
            case "pause": f.Engine.SetPaused(true); break;
            case "missing": f.Objects = []; break;
            case "zone": f.Territory = 999; break;
            case "stop": f.Engine.Stop(); break;
        }
        var before = f.Runtime.Position; f.Tick();
        Check(!f.Nav.IsRecoveringLanding && f.Runtime.Position == before && f.Runtime.LandingCorrections == 0 && f.Game.Uses == 0,
            "pending local movement must not outlive " + kind);
    }
});

Run("legacy DR controller binding remains compatible", () =>
{
    using var context = new DrInspectionContext("legacy");
    var omen = context.Define("OmenTools", "OmenTools.Interop.Game.Models.Native");
    var binding = DrControllerBinding.Resolve(omen);
    Check(binding.Instance.DeclaringType!.Assembly == omen, "old DR uses its own OmenTools controller");
    Check(binding.InputLockOffset == 0x134 && binding.StateOffset == 0x580, "retain the verified native layout");
});
Run("DR 2.2.3 controller migration resolves its already loaded expansion", () =>
{
    using var context = new DrInspectionContext("migrated");
    var omen = context.Define("OmenTools");
    var expansion = context.Define("FFXIVClientStructs.Expansion", "FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control");
    Check(omen.GetType("OmenTools.Interop.Game.Models.Native.PlayerController") == null, "reproduce the reported old-type lookup failure");
    var binding = DrControllerBinding.Resolve(omen);
    Check(binding.Instance.DeclaringType!.Assembly == expansion, "use the moved type from the owning DR context");
    Check(binding.InputLockOffset == 0x134 && binding.StateOffset == 0x580, "migration does not change offsets");
});
Run("controller binding never borrows another plugin's expansion or loads one itself", () =>
{
    using var owner = new DrInspectionContext("owner-without-expansion");
    using var foreign = new DrInspectionContext("foreign-expansion");
    var omen = owner.Define("OmenTools");
    foreign.Define("FFXIVClientStructs.Expansion", "FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control");
    var before = owner.Assemblies.Count();
    var rejected = false;
    try { DrControllerBinding.Resolve(omen); }
    catch (TypeLoadException ex) { rejected = ex.Message.Contains("FFXIVClientStructs.Expansion"); }
    Check(rejected, "missing same-context dependency gives an explicit compatibility failure");
    Check(owner.Assemblies.Count() == before, "binding cannot initialize an extra native runtime");
});
Run("duplicate expansion assemblies remain scoped to each DR instance", () =>
{
    using var first = new DrInspectionContext("first");
    using var second = new DrInspectionContext("second");
    var firstOmen = first.Define("OmenTools");
    var firstExpansion = first.Define("FFXIVClientStructs.Expansion", "FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control");
    var secondOmen = second.Define("OmenTools");
    var secondExpansion = second.Define("FFXIVClientStructs.Expansion", "FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control");
    Check(DrControllerBinding.Resolve(firstOmen).Instance.DeclaringType!.Assembly == firstExpansion, "first context keeps its own controller");
    Check(DrControllerBinding.Resolve(secondOmen).Instance.DeclaringType!.Assembly == secondExpansion, "second context does not reuse a stale controller");
});
Run("unverified controller layouts and pointer signatures are rejected before native access", () =>
{
    foreach (var change in new[] { (0x125, 0x580, true), (0x124, 0x584, true), (0x124, 0x580, false) })
    {
        using var context = new DrInspectionContext("changed-layout");
        var omen = context.Define("OmenTools", "OmenTools.Interop.Game.Models.Native", change.Item1, change.Item2, change.Item3);
        var rejected = false;
        try { DrControllerBinding.Resolve(omen); }
        catch (InvalidOperationException ex) { rejected = ex.Message.Contains("布局不匹配"); }
        Check(rejected, "unknown offsets or a non-pointer Instance must not reach native reads/writes");
    }
});
Run("legacy controller stays selected if an expansion is also present", () =>
{
    using var context = new DrInspectionContext("legacy-and-expansion");
    var omen = context.Define("OmenTools", "OmenTools.Interop.Game.Models.Native");
    context.Define("FFXIVClientStructs.Expansion", "FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control");
    Check(DrControllerBinding.Resolve(omen).Instance.DeclaringType!.Assembly == omen, "keep the controller used by the old movement manager");
});
TreasureChecks.RunAll(Run, Check);
CarrotLandingChecks.RunAll(Run, Check);
CarrotDetourChecks.RunAll(Run, Check);
GroundDetourChecks.RunAll(Run, Check);
CarrotReadinessChecks.RunAll(Run, Check);
EntryTreasureChecks.RunAll(Run, Check);
AetheryteApproachChecks.RunAll(Run, Check);
if (args.Length >= 3)
{
    using var moduleProbe = new DrInspectionContext("installed-dr-module-probe", args[1], args[2]);
    var publishedModules = moduleProbe.LoadFromAssemblyPath(Path.Combine(args[1], "DailyRoutines.ModulesPublic.dll"));
    // Newer releases no longer expose the original module type name in disk
    // metadata. Do not report an uninspectable private contract as passed.
    if (publishedModules.GetType("DailyRoutines.ModulesPublic.Duty.OccultCrescentHelper", false) == null)
    {
        const string reason = "North DR private-module metadata contract not verified: installed release does not expose OccultCrescentHelper by its original type name. Runtime north behavior is not tested.";
        skipped.Add(reason); Console.WriteLine($"NOT VERIFIED {reason}");
    }
    else
    Run("installed DR exposes the north route, teleport and completion inspection contracts", () =>
    {
        using var context = new DrInspectionContext("installed-dr-entry", args[1], args[2]);
        var dr = context.LoadFromAssemblyPath(Path.Combine(args[1], "DailyRoutines.dll"));
        var pub = context.LoadFromAssemblyPath(Path.Combine(args[1], "DailyRoutines.ModulesPublic.dll"));
        var omen = context.LoadFromAssemblyPath(Path.Combine(args[1], "OmenTools.dll"));
        const BindingFlags inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy;
        var manager = dr.GetType("DailyRoutines.Manager.ModuleManager", true)!;
        Check(manager.GetMethod("Instance", stat, Type.EmptyTypes) != null && manager.GetMethod("GetModuleByName", inst, [typeof(string)]) != null &&
            manager.GetMethod("IsModuleEnabled", inst, [typeof(string)]) != null, "loaded module lookup");
        var module = pub.GetType("DailyRoutines.ModulesPublic.Duty.OccultCrescentHelper", true)!;
        var treasure = module.GetField("treasureModule", inst)!.FieldType;
        var aetheryte = module.GetField("aetheryteModule", inst)!.FieldType;
        var config = module.GetField("config", inst)!.FieldType;
        Check(config.GetField("IsEnabledAutoOpenTreasure", inst)?.FieldType == typeof(bool), "scoped auto-open flag");
        foreach (var typeAndField in new[] { (treasure, "treasureTaskHelper"), (aetheryte, "moveTaskHelper") })
            Check(typeAndField.Item1.GetField(typeAndField.Item2, inst)!.FieldType.GetProperty("IsBusy", inst)?.PropertyType == typeof(bool), "helper busy status");
        Check(treasure.GetMethod("EnqueueAutoTreasureHunt", inst, [typeof(List<Vector3>)]) != null &&
            treasure.GetMethod("StopAutoTreasureHunt", inst, Type.EmptyTypes) != null, "route start and owned cancellation");
        Check(typeof(System.Collections.ICollection).IsAssignableFrom(treasure.GetField("queuedGatheringList", inst)!.FieldType) &&
            typeof(System.Collections.ICollection).IsAssignableFrom(treasure.GetField("currentRoute", inst)!.FieldType), "queue and completion observation");
        var route = treasure.GetField("Routes", stat)!.FieldType.GetElementType()!;
        Check(route.GetProperty("Name")?.PropertyType == typeof(string) && route.GetProperty("TerritoryType") != null &&
            route.GetProperty("Points")?.PropertyType == typeof(List<Vector3>), "localized per-territory routes");
        var crystal = omen.GetType("OmenTools.Info.Game.CrescentAetheryte", true)!;
        Check(crystal.GetProperty("MolderingOutskirts", stat) != null && crystal.GetProperty("UnhallowedHamlet", stat) != null &&
            crystal.GetProperty("DataID")?.PropertyType == typeof(uint) && crystal.GetProperty("Position")?.PropertyType == typeof(Vector3), "crystal identity and arrival positions");
        Check(aetheryte.GetMethod("TryUseAetheryte", inst, [crystal])?.ReturnType == typeof(bool) &&
            aetheryte.GetMethod("StopPathfinding", inst, Type.EmptyTypes) != null, "teleport acceptance and cleanup");
        var movement = omen.GetType("OmenTools.OmenService.MovementManager", true)!;
        Check(movement.GetMethod("Instance", stat, Type.EmptyTypes) != null && movement.GetProperty("IsManagerBusy", inst)?.PropertyType == typeof(bool), "movement ownership check");
    });
    Run("installed DR assemblies satisfy the migrated controller and existing movement contracts", () =>
    {
        // Load metadata in a separate test process only. Do not call native
        // Instance(), initialize services, or send any movement packets.
        using var context = new DrInspectionContext("installed-dr", args[1], args[2]);
        var omen = context.LoadFromAssemblyPath(Path.Combine(args[1], "OmenTools.dll"));
        var expansionPath = Path.Combine(args[1], "FFXIVClientStructs.Expansion.dll");
        if (File.Exists(expansionPath)) context.LoadFromAssemblyPath(expansionPath);
        var binding = DrControllerBinding.Resolve(omen);
        Check(binding.InputLockOffset == 0x134 && binding.StateOffset == 0x580, "installed native layout is verified");
        var movement = omen.GetType("OmenTools.OmenService.MovementManager", true)!;
        var packets = omen.GetType("OmenTools.OmenService.GamePacketManager", true)!;
        var packet = omen.GetType("OmenTools.Info.Game.Packets.Upstream.PositionUpdateInstancePacket", true)!;
        var moveEnum = packet.GetNestedType("MoveType")!;
        Check(movement.GetMethod("GetInstanceMoveType", [moveEnum])?.ReturnType == moveEnum && Enum.IsDefined(moveEnum, "NormalMove0"), "movement-state encoder remains compatible");
        Check(packet.GetConstructor([typeof(float), typeof(Vector3), moveEnum]) != null && packet.GetMethod("Send", Type.EmptyTypes)?.ReturnType == typeof(void), "instance packet sender remains compatible");
        var treasurePacket = omen.GetType("OmenTools.Info.Game.Packets.Upstream.TreasureOpenPacket", true)!;
        Check(treasurePacket.GetConstructor([typeof(ulong)]) != null && treasurePacket.GetMethod("Send", Type.EmptyTypes)?.ReturnType == typeof(void), "installed DR treasure open sender is compatible");
        Check(omen.GetType("OmenTools.Info.Game.Packets.Upstream.UpstreamOpcode", true)!.GetProperty("TreasureOpenOpcode")?.PropertyType == typeof(int), "treasure opcode remains resolved by DR");
        var filter = packets.GetNestedType("PreSendPacketDelegate")!;
        Check(filter.GetMethod("Invoke")!.GetParameters().Select(p => p.ParameterType).SequenceEqual(
            new[] { typeof(bool).MakeByRefType(), typeof(int), typeof(nint).MakeByRefType(), typeof(bool).MakeByRefType() }), "pre-send callback signature is unchanged");
        Check(packets.GetMethod("RegPreSendPacket", [filter, filter.MakeArrayType()])?.ReturnType == typeof(bool) &&
              packets.GetMethod("Unreg", [filter.MakeArrayType()])?.ReturnType == typeof(bool), "packet callback registration remains compatible");
        Check(movement.GetProperty("IsManagerBusy")?.PropertyType == typeof(bool) &&
              movement.GetMethod("Instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy) != null &&
              packets.GetMethod("Instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy) != null, "existing service accessors remain available");
        Check(omen.GetType("OmenTools.Info.Game.Packets.Upstream.UpstreamOpcode", true)!.GetProperty("PositionUpdateInstanceOpcode")?.PropertyType == typeof(int), "opcode stays owned by DR");
        Check(movement.GetMethod("TPPlayerAddress", [typeof(Vector3)])?.ReturnType == typeof(bool), "DR provides its native-aware position correction helper");
        var rays = omen.GetType("OmenTools.Interop.Game.Helpers.RaycastHelper", true)!;
        var rayOptions = rays.GetNestedType("RaycastOptions")!;
        var hit = rays.GetMethods().Single(m => m.Name == "TryGetGroundHit" && m.GetParameters().Length == 5);
        var hitType = hit.GetParameters()[1].ParameterType.GetElementType()!;
        Check(hit.ReturnType == typeof(bool) && hit.GetParameters()[1].IsOut &&
              hit.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(Vector3), hitType.MakeByRefType(), typeof(float), typeof(float), rayOptions }),
            "installed downward ground query matches the recovery contract");
        Check(hitType.GetField("Point")?.FieldType == typeof(Vector3) && hitType.GetField("Normal")?.FieldType == typeof(Vector3), "retain contact normal as well as position");
        Check(rays.GetMethod("HasLineOfSight", [typeof(Vector3), typeof(Vector3), rayOptions])?.ReturnType == typeof(bool), "installed clearance query matches the recovery contract");
        Console.WriteLine($"Inspected controller: {binding.Instance.DeclaringType!.Assembly.GetName().Name} / {binding.Instance.DeclaringType.FullName}");
    });
    Run("installed client exposes item readiness direct dispatch and action receipt observations", () =>
    {
        using var context = new DrInspectionContext("installed-item-actions", args[1], args[2]);
        var client = context.LoadFromAssemblyPath(Path.Combine(args[2], "FFXIVClientStructs.dll"));
        var manager = client.GetType("FFXIVClientStructs.FFXIV.Client.Game.ActionManager", true)!;
        Check(manager.GetMethod("GetActionStatus")?.ReturnType == typeof(uint), "native item availability check");
        Check(manager.GetMethod("UseAction")?.ReturnType == typeof(bool) &&
            manager.GetMethod("UseAction")!.GetParameters()[3].ParameterType == typeof(uint), "direct item action and extra inventory-slot parameter");
        Check(Enum.IsDefined(manager.GetNestedType("UseActionMode")!, "Macro"), "explicit non-queueing action mode");
        foreach (var field in new[] { ("LastUsedActionSequence", typeof(ushort)), ("ActionQueued", typeof(bool)),
            ("AnimationLock", typeof(float)), ("CastTimeTotal", typeof(float)), ("CastTimeElapsed", typeof(float)) })
            Check(manager.GetField(field.Item1)?.FieldType == field.Item2, "installed observation field " + field.Item1);
    });
}

var result = new { passed = true, scenarios = passed.Count, assertions, checks = passed, skipped_checks = skipped, game_tested = false, utc = DateTime.UtcNow };
if (args.Length > 0) File.WriteAllText(args[0], JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{passed.Count} scenarios, {assertions} assertions passed.");
if (skipped.Count > 0) Console.WriteLine($"{skipped.Count} external metadata check(s) not verified; see skipped_checks.");

sealed class DrInspectionContext(string name, params string[] directories) : AssemblyLoadContext(name, isCollectible: true), IDisposable
{
    protected override Assembly? Load(AssemblyName name)
    {
        foreach (var directory in directories)
        {
            var file = Path.Combine(directory, name.Name + ".dll");
            if (File.Exists(file)) return LoadFromAssemblyPath(file);
        }
        return null;
    }
    public Assembly Define(string assemblyName, string? prefix = null, int inputOffset = 0x124, int stateOffset = 0x580, bool nativePointer = true)
    {
        using var scope = EnterContextualReflection();
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new(assemblyName), AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule(assemblyName);
        if (prefix == null) return module.DefineType("AssemblyMarker", TypeAttributes.Public).CreateType()!.Assembly;
        var attributes = TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.ExplicitLayout;
        var walk = module.DefineType(prefix + ".PlayerMoveControllerWalk", attributes, typeof(ValueType), PackingSize.Unspecified, 0x140);
        walk.DefineField("IsMovementInputLocked", typeof(bool), FieldAttributes.Public).SetOffset(inputOffset);
        var walkType = walk.CreateType()!;
        var controller = module.DefineType(prefix + ".PlayerController", attributes, typeof(ValueType), PackingSize.Unspecified, 0x590);
        controller.DefineField("MoveControllerWalk", walkType, FieldAttributes.Public).SetOffset(0x10);
        controller.DefineField("ControlStateBitmask", typeof(uint), FieldAttributes.Public).SetOffset(stateOffset);
        var instance = controller.DefineMethod("Instance", MethodAttributes.Public | MethodAttributes.Static,
            nativePointer ? controller.MakePointerType() : typeof(nint), Type.EmptyTypes);
        var il = instance.GetILGenerator();
        il.Emit(OpCodes.Ldstr, "Metadata binding must never invoke the native pointer accessor");
        il.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor([typeof(string)])!);
        il.Emit(OpCodes.Throw);
        return controller.CreateType()!.Assembly;
    }
    public void Dispose() => Unload();
}

sealed class Fixture
{
    public long Clock;
    public readonly FakeGame Game = new();
    public readonly FakeNav Nav = new();
    public readonly FakeNav Ground = new();
    public readonly FakeConduits Conduits = new();
    public readonly HuntEngine Engine;
    public readonly List<string> Logs = [];
    public readonly Waypoint[] Points = [new(1, new(10, 0, 0), 1)];
    // Legacy scenarios isolate their existing transaction/movement timings.
    // The default landing delay and interruptions are covered in CarrotLandingChecks.
    public readonly HuntOptions Options = new() { AutoMount = false, RespawnWaitSeconds = 5, CarrotGroundWaitMilliseconds = 0 };
    public WorldSnapshot World;
    public Fixture(int carrots = 2, INavigation? groundNavigation = null)
    {
        World = new() { LoggedIn = true, Territory = Ids.Territory, CharacterId = 1, InventoryReady = true, Carrots = carrots, FreeSlots = 10 };
        Engine = new(Game, Nav, groundNavigation ?? Ground, Conduits, () => Clock, Logs.Add);
    }
    public void Start(IReadOnlyList<Waypoint>? points = null) { if (!Engine.Start(World, points ?? Points, Options)) throw new Exception(Engine.Status); }
    public void Tick(long ms = 100) { Clock += ms; Engine.Tick(World); }
    public void ShowCarrot(ulong id = 10) { World = World with { Objects = [new(id, Ids.Carrot, new(1, 0, 0), false)] }; Tick(); }
    public void IssueItem(ulong id = 10) { ShowCarrot(id); Tick(); Tick(500); }
    public static WorldObject Chest(ulong id) => new(id, Ids.BunnyChest, new(1, 0, 0), true);
    public void OpenSpawnedChest(ulong id = 20)
    {
        World = World with { Objects = [Chest(id)] }; Tick(); Tick(); Tick(500);
        World = World with { Objects = [] }; Tick(); Tick(1600);
    }
    public void FinishReturn()
    {
        Tick(500);
        if (Game.Returns == 0) throw new Exception("Demi Return was not requested");
        World = World with { Casting = true, CastingActionId = Ids.DemiReturn }; Tick();
        World = World with { Casting = false, CastingActionId = 0, Position = World.Position + new Vector3(100, 0, 0) }; Tick();
    }
    public static Fixture AfterFinalChest()
    {
        var f = new Fixture(1); f.Start(); f.IssueItem();
        f.World = f.World with { Carrots = 0, Objects = [] }; f.Tick(); f.OpenSpawnedChest();
        if (f.Engine.Phase != HuntPhase.Returning || f.Engine.Opened != 1) throw new Exception("Final chest must finish before returning");
        return f;
    }
}
sealed class FakeGame : IGameActions
{
    public int Uses, Interacts, Dismounts, Mounts, Returns;
    public bool UseResult = true;
    public bool CarrotReady = true;
    public string CarrotReadyReason = "动作尚未就绪";
    public CarrotUseFeedback LastCarrotUseFeedback { get; set; }
    public bool IsCarrotReady(out string reason) { reason = CarrotReady ? "" : CarrotReadyReason; return CarrotReady; }
    public bool MountResult = true;
    public bool DemiReturnReady = true, ReturnResult = true;
    public uint LastMountId;
    public bool UseCarrot() { Uses++; return UseResult; }
    public bool Interact(ulong id) { Interacts++; return true; }
    public bool Mount(uint id) { Mounts++; LastMountId = id; return MountResult; }
    public bool Dismount() { Dismounts++; return true; }
    public bool CanDemiReturn() => DemiReturnReady;
    public bool DemiReturn() { Returns++; return ReturnResult; }
}
sealed class FakeNav : INavigation
{
    public bool IsReady { get; set; } = true;
    public bool IsAvailable { get; set; } = true;
    public bool IsBusy { get; set; }
    public bool UsesUnderground { get; set; }
    public string? Error { get; set; }
    public int Moves, LandingRecoveries;
    public bool LandingResult = true;
    public Vector3 Destination;
    public Vector3 SurveyDestination(Vector3 point) => UsesUnderground ? new(point.X, UndergroundMotion.Depth, point.Z) : point;
    public void MoveTo(Vector3 from, Vector3 to) { Moves++; IsBusy = true; Destination = to; }
    public void Update() { }
    public void Stop() { IsBusy = false; Error = null; }
    public bool TryRecoverLanding(Vector3 target, out string detail)
    { LandingRecoveries++; detail = LandingResult ? "已请求落地校正" : "射线未命中"; return LandingResult; }
}
sealed class FakePathService : IPathService
{
    public bool Ready => true;
    public bool Running { get; set; }
    public bool ExternalRequest => false;
    public bool MovementAllowed => true;
    public TaskCompletionSource<List<Vector3>> Completion = new();
    public CancellationToken LastToken;
    public int Follows, Stops;
    public Task<List<Vector3>> FindPath(Vector3 from, Vector3 to, CancellationToken cancel)
    { LastToken = cancel; Completion = new(); return Completion.Task; }
    public void Follow(List<Vector3> path) { Follows++; Running = true; }
    public void Stop() { Stops++; Running = false; }
}
sealed class FakeUndergroundRuntime : IUndergroundRuntime
{
    private readonly GroundSurfaceProbe surfaceProbe = new();
    public GroundRaycast? SurfaceRaycast;
    public Vector3 LandingNormal = Vector3.UnitY;
    public bool ClearLandingPath = true;
    public string? SurfaceError => surfaceProbe.Error;
    public bool Ready { get; set; } = true;
    public bool Occupied { get; set; }
    public bool Available => Ready && !Occupied;
    public bool CanRestore => ContextValid;
    public Vector3 Position { get; set; } = new(0, 75, 0);
    public bool Mounted { get; set; }
    public MovementFrame Frame { get; set; } = new(0, .1f);
    public void AdvanceFrame(float seconds = .1f) => Frame = new(unchecked(Frame.Index + 1), seconds);
    public bool Leased, SurfaceAvailable = true, FailAcquire, FailMove, FailSurface, IgnoreMovement, ContextValid = true;
    public int Moves, Releases, SurfaceQueries, LandingCorrections;
    public List<Vector3> RestoredSurfaces = [];
    public void Acquire() { if (FailAcquire) throw new Exception("acquire failed"); Leased = true; }
    public bool TrySurface(Vector3 position, out Vector3 surface)
    {
        SurfaceQueries++;
        if (FailSurface) throw new Exception("surface query failed");
        if (SurfaceRaycast != null) return surfaceProbe.TrySurface(position, SurfaceRaycast, out surface);
        surface = new(position.X, 75, position.Z); return SurfaceAvailable;
    }
    public bool TryLandingSurface(Vector3 position, out LandingSurface surface)
    {
        SurfaceQueries++;
        if (FailSurface) throw new Exception("surface query failed");
        surface = default;
        if (!SurfaceAvailable) return false;
        var point = new Vector3(position.X, 75, position.Z);
        if (SurfaceRaycast != null && !SurfaceRaycast(position + Vector3.UnitY * 2, 4, out point)) return false;
        surface = new(point, LandingNormal); return true;
    }
    public bool LandingPathClear(Vector3 from, Vector3 to) => ClearLandingPath;
    public void Move(Vector3 position) { if (FailMove) throw new Exception("move failed"); if (!IgnoreMovement) Position = position; Moves++; }
    public void Release(Vector3? surface)
    {
        if (ContextValid && surface is { } value) { Position = new(Position.X, value.Y, Position.Z); RestoredSurfaces.Add(value); }
        Leased = false; Releases++;
    }
    public void PlaceOnGround(Vector3 position)
    {
        if (Leased || !Ready || !ContextValid || Mounted) throw new Exception("invalid landing correction context");
        Position = position; LandingCorrections++;
    }
}
sealed class UnderFixture
{
    public long Clock;
    public readonly FakeUndergroundRuntime Runtime = new();
    public readonly FakeGame Game = new();
    public readonly UndergroundNavigation Nav;
    public readonly FakeNav Ground = new();
    public readonly HuntEngine Engine;
    public IReadOnlyList<WorldObject> Objects = [];
    public int Carrots = 1;
    public bool Combat, ReturnCasting, Busy, BetweenAreas;
    public Func<bool>? Airborne;
    public uint Territory = Ids.Territory;
    public readonly HuntOptions Options = new() { AutoMount = false, CarrotGroundWaitMilliseconds = 0 };
    public UnderFixture()
    {
        Nav = new(Runtime);
        var patrol = new PreferredNavigation(Nav, Ground);
        patrol.Configure(true, "");
        Engine = new(Game, patrol, Ground, new FakeConduits(), () => Clock, _ => { });
    }
    private WorldSnapshot Snapshot => new() { LoggedIn = true, CharacterId = 1, Territory = Territory, Position = Runtime.Position,
        InventoryReady = true, FreeSlots = 10, Carrots = Carrots, Objects = Objects, InCombat = Combat,
        Mounted = Runtime.Mounted, Busy = Busy, BetweenAreas = BetweenAreas,
        Casting = ReturnCasting, CastingActionId = ReturnCasting ? Ids.DemiReturn : 0, MovementRestricted = Airborne?.Invoke() ?? false };
    public void Start(IReadOnlyList<Waypoint>? points = null)
    { if (!Engine.Start(Snapshot, points ?? [new(1, new(100, 75, 0), 1)], Options)) throw new Exception(Engine.Status); }
    public void Tick(long ms = 100, float gameSeconds = .1f) { Clock += ms; Runtime.AdvanceFrame(gameSeconds); Engine.Tick(Snapshot); }
}
