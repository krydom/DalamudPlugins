using System.Text.Json;
using AutoRetainerCollect.Core;

var tests = new List<(string Name, Action Test)>();
var passed = new List<string>();
var assertions = 0;
void Check(bool value, string message)
{
    assertions++;
    if (!value) throw new Exception(message);
}
void Test(string name, Action test) => tests.Add((name, test));

Test("server clock, one-second grace, unassigned, unavailable and large timestamps", () =>
{
    var r = Harness.Retainer();
    Check(!r.IsComplete(999) && !r.IsComplete(1000) && r.IsComplete(1001), "completion uses server time plus grace");
    Check(!(r with { Available = false }).IsComplete(1001), "unavailable retainer");
    Check(!(r with { VentureId = 0 }).IsComplete(1001), "unassigned venture");
    Check(!(r with { CompleteAt = 0 }).IsComplete(1001), "missing timer");
    Check(!(r with { Id = 0 }).IsComplete(1001), "missing ID");
    Check(!(r with { CompleteAt = uint.MaxValue }).IsComplete(uint.MaxValue), "timestamp does not overflow");
});

Test("full collection cycle requires new server timer before counting", () =>
{
    var h = new Harness(); h.Start(); h.ToAsk();
    Check(h.Calls("reassign") == 1 && h.Engine.Completed == 0, "claim is not completion");
    h.Tick();
    Check(h.Calls("assign") == 1, "assignment sent once");
    h.Repeat(12);
    Check(h.Calls("assign") == 1 && h.Engine.Completed == 0, "delayed assignment never repeats");
    h.ReturnMenu(); h.Tick(); h.List(); h.Tick();
    Check(h.Engine.Completed == 0, "closed windows do not acknowledge dispatch");
    h.UpdateTimer(5000); h.Tick();
    Check(h.Engine.Completed == 1, "new timer confirms success");
    h.Tick();
    Check(!h.Engine.Busy && !h.Engine.Suspended, "cycle finishes at list");
    Check(h.Game.Calls.SequenceEqual(new[] { "enter:10", "report:10", "reassign:10", "assign:10", "leave:10" }), "exact transaction sequence");
});

Test("completed summary lasts only until the bell closes, including reopening on the same character", () =>
{
    var h = new Harness(); h.Start(); h.Cycle(); h.Tick();
    var summary = h.Engine.Status;
    Check(h.Engine.Completed == 1 && summary.Contains("本轮完成"), "completed summary shown in this bell session");
    h.Tick(10_000);
    Check(h.Engine.Completed == 1 && h.Engine.Status == summary, "summary retained while bell stays open");
    var logCount = h.Logs.Count; var calls = h.Game.Calls.Count;
    h.Frame = h.Frame with { AtBell = false, ListReady = false }; h.Tick();
    Check(h.Engine.Completed == 0 && h.Engine.Status == "等待收放", "closing bell clears count and text without starting another round");
    h.Frame = h.Frame with { AtBell = true, ListReady = true }; h.Tick();
    Check(h.Engine.Completed == 0 && h.Engine.Status == "等待收放" && !h.Engine.Busy, "reopened bell has no old summary");
    Check(h.Logs.Count == logCount && h.Game.Calls.Count == calls, "reset neither repeats notifications nor sends callbacks");
});

foreach (var change in new[] { "character", "logout", "world", "territory" })
{
    Test($"idle {change} change clears the completed summary without requiring a new run", () =>
    {
        var h = new Harness(); h.Start(); h.Cycle(); h.Tick();
        Check(h.Engine.Completed == 1, "old round completed");
        var before = h.Game.Calls.Count;
        h.Frame = change switch
        {
            "character" => h.Frame with { CharacterId = 2 },
            "logout" => h.Frame with { LoggedIn = false, CharacterId = 0 },
            "world" => h.Frame with { WorldId = 20 },
            _ => h.Frame with { Territory = 30 }
        };
        h.Tick(1);
        Check(h.Engine.Completed == 0 && !h.Engine.Status.Contains("本轮完成"), "idle state observes the changed context immediately");
        h.Frame = h.Frame with { LoggedIn = true, CharacterId = 2 }; h.Tick();
        Check(h.Engine.Completed == 0 && !h.Engine.Busy && h.Game.Calls.Count == before, "new character does not inherit or replay the old result");
    });
}

Test("opening individual retainer menus within the same bell preserves completed summary", () =>
{
    var h = new Harness(); h.Start(); h.Cycle(); h.Tick();
    var summary = h.Engine.Status;
    h.Menu(); h.Tick();
    Check(h.Engine.Completed == 1 && h.Engine.Status == summary, "temporary list closure is not a bell close");
    h.List(); h.Frame = h.Frame with { RetainersReady = false }; h.Tick();
    Check(h.Engine.Completed == 1 && h.Engine.Status == summary, "list data refresh is not a session change");
});

Test("automatic mode clears old counts and scans the new character without the old delay", () =>
{
    var h = new Harness(); h.Options.Automatic = true; h.Options.ExcludedRetainers.Add(99);
    h.Start(); h.Cycle(); h.Tick();
    Check(h.Engine.Completed == 1 && !h.Engine.Busy, "automatic round finished");
    h.Frame = h.Frame with { AtBell = false, ListReady = false }; h.Tick(1);
    Check(h.Engine.Completed == 0 && h.Options.Automatic && !h.Engine.Suspended, "automatic preference survives closing a successful session");
    h.Frame = h.Frame with { AtBell = true, ListReady = true, CharacterId = 2,
        Retainers = [Harness.Retainer(99), Harness.Retainer(20, 1)] };
    h.Tick(1);
    Check(h.Engine.Busy && h.Game.Selected == 20 && h.Engine.Completed == 0, "fresh scan selects only the new character's eligible retainer");
    Check(h.Options.ExcludedRetainers.SetEquals([99]), "participation preferences retained");
    h.Cycle(); h.Tick();
    Check(h.Engine.Completed == 1 && !h.Engine.Busy, "new round counts independently");
});

Test("session reset clears partial counts after cancellation without resuming automation", () =>
{
    var h = new Harness(); h.Options.Automatic = true;
    h.Frame = h.Frame with { Retainers = [Harness.Retainer(), Harness.Retainer(20, 1)] };
    h.Start(); h.Cycle(); h.Tick(); h.ToAsk();
    Check(h.Engine.Completed == 1 && h.Engine.Busy, "second retainer is still pending");
    var before = h.Game.Calls.Count;
    h.Frame = h.Frame with { AtBell = false, ListReady = false }; h.Tick(1);
    Check(h.Engine.Completed == 0 && h.Engine.Suspended && !h.Engine.Busy, "leaving cancels and clears the old count in the same tick");
    var stop = h.Engine.Status;
    h.List(); h.Frame = h.Frame with { AtBell = true, CharacterId = 2 }; h.Tick(10_000);
    Check(h.Engine.Completed == 0 && h.Engine.Status == stop && h.Game.Calls.Count == before, "stop remains effective after context reset");
});

Test("empty completed run also drops its old status on bell close", () =>
{
    var h = new Harness(); h.Frame = h.Frame with { Retainers = [] }; h.Start();
    Check(h.Engine.Status.Contains("没有已完成"), "empty round has a result");
    h.Frame = h.Frame with { AtBell = false, ListReady = false }; h.Tick();
    Check(h.Engine.Status == "等待收放" && h.Engine.Completed == 0, "clearing does not depend on a nonzero completed count");
});

Test("multiple retainers, exclusions and newly completed venture during the cycle", () =>
{
    var h = new Harness();
    h.Options.ExcludedRetainers.Add(20);
    h.Frame = h.Frame with { Retainers = [Harness.Retainer(30, 2), Harness.Retainer(20, 1), Harness.Retainer(10, 0), Harness.Retainer(40, 3) with { CompleteAt = 2000 }] };
    h.Start(); h.Cycle();
    Check(h.Game.Calls[0] == "enter:30", "display order respected");
    h.Tick(); h.Cycle();
    h.Frame = h.Frame with { ServerTime = 2001 };
    h.Tick(); h.Cycle(); h.Tick();
    Check(h.Engine.Completed == 3 && !h.Engine.Busy, "rescans after every acknowledgement");
    Check(!h.Game.Calls.Any(c => c.EndsWith(":20")), "excluded retainer untouched");
    Check(h.Game.Calls.Count(c => c.StartsWith("enter")) == 3, "each retainer visited once");
});

Test("future and unassigned retainers are never entered", () =>
{
    var h = new Harness();
    h.Frame = h.Frame with { Retainers = [Harness.Retainer() with { CompleteAt = 1100 }, Harness.Retainer(20) with { VentureId = 0 }, Harness.Retainer(30) with { Available = false }] };
    h.Start();
    Check(!h.Engine.Busy && h.Game.Calls.Count == 0, "no eligible work");
});

foreach (var step in new[] { CollectStage.WaitMenu, CollectStage.WaitResult, CollectStage.WaitAsk, CollectStage.WaitReturn, CollectStage.WaitList })
{
    var target = step;
    Test($"timeout in {target} cancels without duplicate callbacks", () =>
    {
        var h = new Harness(); h.Start(); h.Reach(target);
        var calls = h.Game.Calls.ToArray();
        h.Tick(31_000);
        Check(h.Engine.Suspended && !h.Engine.Busy, "timed out and suspended");
        Check(h.Game.Calls.SequenceEqual(calls), "no callback on timeout");
        h.Tick(60_000);
        Check(h.Game.Calls.SequenceEqual(calls), "no delayed work after timeout");
    });
}

Test("bag and currency not loaded waits without treating counts as zero", () =>
{
    var h = new Harness(); h.Frame = h.Frame with { InventoryReady = false, FreeSlots = 0, Ventures = 0 };
    h.Start(); h.Repeat(10);
    Check(h.Engine.Busy && h.Game.Calls.Count == 0, "wait for data");
    h.Frame = h.Frame with { InventoryReady = true, FreeSlots = 5, Ventures = 2 }; h.Tick();
    Check(h.Calls("enter") == 1 && !h.Engine.Suspended, "continues once data ready");
});

foreach (var kind in new[] { "space", "currency", "unknownCost" })
{
    Test($"insufficient {kind} stops before opening a retainer", () =>
    {
        var h = new Harness();
        if (kind == "space") h.Frame = h.Frame with { FreeSlots = 1 };
        if (kind == "currency") h.Frame = h.Frame with { Ventures = 1 };
        if (kind == "unknownCost") h.Frame = h.Frame with { Retainers = [Harness.Retainer() with { VentureCost = 0 }] };
        h.Start();
        Check(h.Engine.Suspended && h.Game.Calls.Count == 0, "resource gate");
    });
}

Test("currency disappearing before confirmation stops without assignment", () =>
{
    var h = new Harness(); h.Start(); h.ToAsk();
    h.Frame = h.Frame with { Ventures = 0 }; h.Tick();
    Check(h.Engine.Suspended && h.Calls("assign") == 0, "currency rechecked at confirmation");
});

Test("space is rechecked before collection but not after rewards filled the bag", () =>
{
    var h = new Harness(); h.Start(); h.Reach(CollectStage.WaitResult); h.Result();
    h.Frame = h.Frame with { FreeSlots = 0 }; h.Tick();
    Check(h.Engine.Suspended && h.Calls("reassign") == 0, "space rechecked before claim");
    h = new Harness(); h.Start(); h.ToAsk(); h.Frame = h.Frame with { FreeSlots = 0 }; h.Tick();
    Check(h.Calls("assign") == 1 && !h.Engine.Suspended, "can send again after collection filled bag");
});

Test("disabled native buttons and missing task metadata wait", () =>
{
    var h = new Harness(); h.Start(); h.Reach(CollectStage.WaitResult); h.Result();
    h.Frame = h.Frame with { ResultReassignEnabled = false }; h.Repeat(6);
    Check(h.Calls("reassign") == 0 && h.Engine.Busy, "disabled reassign");
    h.Frame = h.Frame with { ResultReassignEnabled = true, ResultVentureId = 0 }; h.Tick();
    Check(h.Calls("reassign") == 0, "unidentified report");
    h.Frame = h.Frame with { ResultVentureId = 395 }; h.Tick(); h.Ask();
    h.Frame = h.Frame with { AskAssignEnabled = false }; h.Repeat(6);
    Check(h.Calls("assign") == 0 && h.Engine.Busy, "disabled assign");
    h.Frame = h.Frame with { AskAssignEnabled = true, AskVentureId = 0 }; h.Tick();
    Check(h.Calls("assign") == 0, "unidentified task");
    h.Frame = h.Frame with { AskVentureId = 395 }; h.Tick();
    Check(h.Calls("assign") == 1, "buttons and metadata ready");
});

foreach (var kind in new[] { "retainer", "character", "world", "territory", "logout", "bellClosed", "unavailable", "foreignDialog" })
{
    Test($"{kind} change cancels before the throttle expires", () =>
    {
        var h = new Harness(); h.Start(); h.ToAsk();
        var before = h.Game.Calls.Count;
        h.Frame = kind switch
        {
            "retainer" => h.Frame with { ActiveRetainerId = 999 },
            "character" => h.Frame with { CharacterId = 999 },
            "world" => h.Frame with { WorldId = 999 },
            "territory" => h.Frame with { Territory = 999 },
            "logout" => h.Frame with { LoggedIn = false },
            "bellClosed" => h.Frame with { AtBell = false },
            "unavailable" => h.Frame with { Unavailable = true },
            _ => h.Frame with { BlockingDialog = "SelectYesno" }
        };
        h.Tick(1);
        Check(h.Engine.Suspended && !h.Engine.Busy && h.Game.Calls.Count == before, "cancel before any mutation");
    });
}

Test("stop and unload cancellation cannot leave deferred callbacks", () =>
{
    var h = new Harness(); h.Options.Automatic = true; h.Start(); h.ToAsk();
    h.Engine.Stop(); var before = h.Game.Calls.Count; h.Repeat(40);
    Check(h.Game.Calls.Count == before && h.Engine.Suspended, "pending assignment cancelled");
    h.List(); h.Tick(60_000);
    Check(h.Game.Calls.Count == before, "auto suspended after stop");
    h.Engine.ResumeAutomatic(); h.Tick();
    Check(h.Calls("enter") == 2, "explicit resume restarts");
});

Test("automatic scanning uses a five-second interval and does not start outside list", () =>
{
    var h = new Harness(); h.Options.Automatic = true;
    h.Frame = h.Frame with { Retainers = [Harness.Retainer() with { CompleteAt = 2000 }] };
    h.Tick(); h.Frame = h.Frame with { ServerTime = 2100 }; h.Tick(1000);
    Check(h.Game.Calls.Count == 0, "scan interval respected");
    h.Frame = h.Frame with { ListReady = false, MenuReady = true }; h.Tick(5000);
    Check(h.Game.Calls.Count == 0, "manual menu not taken over");
    h.List(); h.Tick();
    Check(h.Calls("enter") == 1, "scans when list ready");
});

Test("automatic completion continues on the next cycle", () =>
{
    var h = new Harness(); h.Options.Automatic = true; h.Tick(); h.Cycle(); h.Tick();
    Check(!h.Engine.Busy, "first cycle finished");
    h.Frame = h.Frame with { ServerTime = 6000 }; h.Tick(1000);
    Check(h.Calls("enter") == 1, "no early rescan");
    h.Tick(5000);
    Check(h.Calls("enter") == 2 && h.Engine.Busy, "newly completed venture starts next cycle");
});

foreach (var kind in new[] { "reportTask", "askTask", "missingMenu", "changedVenture" })
{
    Test($"unexpected {kind} never confirmed", () =>
    {
        var h = new Harness(); h.Start();
        if (kind is "missingMenu" or "changedVenture")
        {
            h.Menu();
            if (kind == "missingMenu") h.Frame = h.Frame with { HasCompletedEntry = false };
            else h.Frame = h.Frame with { Retainers = [Harness.Retainer() with { VentureId = 12 }] };
        }
        else if (kind == "askTask") { h.ToAsk(); h.Frame = h.Frame with { AskVentureId = 999 }; }
        else
        {
            h.Reach(CollectStage.WaitResult); h.Result();
            h.Frame = h.Frame with { ResultVentureId = 999 };
        }
        h.Tick();
        Check(h.Engine.Suspended && h.Calls("assign") == 0, "unexpected task state stopped");
    });
}

Test("CN screenshot: completed quick exploration with mode 2 clicks Reassign once", () =>
{
    var h = new Harness(); h.Start(); h.Reach(CollectStage.WaitResult); h.Result();
    h.Frame = h.Frame with { ResultMode = 2, ResultVentureId = 395, Ventures = 2253, FreeSlots = 123 };
    h.Tick();
    Check(h.Calls("reassign") == 1 && h.Engine.Stage == CollectStage.WaitAsk, "mode 2 is a completed report on this CN client");
    Check(!h.Engine.Suspended, "completed report not misclassified as recall");
    Check(h.Logs.Any(s => s.Contains("已点击“重新委托”")), "reassign action visible in log");
    h.Repeat(12);
    Check(h.Calls("reassign") == 1, "slow response does not send another claim");
    h.Ask(); h.Tick(); h.ReturnMenu(); h.Tick(); h.List(); h.UpdateTimer(5000); h.Tick(); h.Tick();
    Check(h.Engine.Completed == 1 && !h.Engine.Busy, "completed report reaches verified dispatch");
});

Test("mode 2 still requires an enabled Reassign button and matching report", () =>
{
    var h = new Harness(); h.Start(); h.Reach(CollectStage.WaitResult); h.Result();
    h.Frame = h.Frame with { ResultMode = 2, ResultReassignEnabled = false }; h.Repeat(5);
    Check(h.Calls("reassign") == 0 && h.Engine.Busy, "disabled button still waits");
    h.Frame = h.Frame with { ResultReassignEnabled = true, ResultVentureId = 999 }; h.Tick();
    Check(h.Calls("reassign") == 0 && h.Engine.Suspended, "wrong task still stops");
});

Test("a manually opened mode 2 report cannot start or adopt an unfinished venture", () =>
{
    var h = new Harness(); h.Options.Automatic = true;
    h.Frame = h.Frame with { ListReady = false, ActiveRetainerId = 10, ResultReady = true,
        ResultMode = 2, ResultVentureId = 395, ResultReassignEnabled = true,
        Retainers = [Harness.Retainer() with { CompleteAt = 5000 }] };
    Check(!h.Engine.Start(h.Frame), "report cannot bypass the completed-venture selection");
    h.Repeat(15);
    Check(h.Game.Calls.Count == 0 && !h.Engine.Busy, "no automatic click without owning a completed venture");
});

Test("retainer identity is not inferred from last selected ID while list is open", () =>
{
    var h = new Harness(); h.Frame = h.Frame with { ActiveRetainerId = 999 };
    h.Start(); h.Repeat(3);
    Check(h.Calls("enter") == 1 && !h.Engine.Suspended, "stale last-selected ID ignored at list");
    h.Cycle(); h.Tick();
    Check(h.Engine.Completed == 1, "selected ID resolves after list closes");
});

Test("talk advances only while owning an active interaction", () =>
{
    var h = new Harness(); h.Start();
    h.Frame = h.Frame with { ListReady = false, TalkReady = true, ActiveRetainerId = 0 }; h.Tick();
    Check(h.Calls("talk") == 0, "unknown speaker not clicked");
    h.Frame = h.Frame with { ActiveRetainerId = 10 }; h.Tick(); h.Tick(1);
    Check(h.Calls("talk") == 1, "talk throttled");
    h.Menu(); h.Tick(); h.Result(); h.Tick(); h.Ask(); h.Tick();
    h.Frame = h.Frame with { AskReady = false, TalkReady = true }; h.Tick();
    Check(h.Calls("talk") == 2, "post-assignment talk advanced");
    h.ReturnMenu(); h.Tick(); h.Frame = h.Frame with { MenuReady = false, TalkReady = true }; h.Tick();
    Check(h.Calls("talk") == 3, "farewell advanced");
    h.List(); h.UpdateTimer(5000); h.Tick(); h.Tick();
    Check(h.Engine.Completed == 1, "talk cycle finished");
});

Test("direct return to list is still checked for a successful assignment", () =>
{
    var h = new Harness(); h.Start(); h.ToAsk(); h.Tick(); h.List(); h.Tick(); h.Tick();
    Check(h.Engine.Completed == 0, "automatic dialogue skipper is not a receipt");
    h.UpdateTimer(5000); h.Tick(); h.Tick();
    Check(h.Engine.Completed == 1 && h.Calls("leave") == 0, "already returned list acknowledged");
});

Test("ready transaction windows take priority over lingering Talk during animation", () =>
{
    var h = new Harness(); h.Start(); h.Menu();
    h.Frame = h.Frame with { TalkReady = true }; h.Tick();
    Check(h.Calls("report") == 1 && h.Calls("talk") == 0, "ready menu takes priority");
    h.Result(); h.Frame = h.Frame with { TalkReady = true }; h.Tick();
    Check(h.Calls("reassign") == 1 && h.Calls("talk") == 0, "ready report takes priority");
    h.Ask(); h.Frame = h.Frame with { TalkReady = true }; h.Tick();
    Check(h.Calls("assign") == 1 && h.Calls("talk") == 0, "ready confirmation takes priority");
    h.ReturnMenu(); h.Frame = h.Frame with { TalkReady = true }; h.Tick();
    Check(h.Calls("leave") == 1 && h.Calls("talk") == 0, "ready return menu takes priority");
});

Test("new timer for the wrong venture and disappeared retainer stop", () =>
{
    foreach (var removed in new[] { false, true })
    {
        var h = new Harness(); h.Start(); h.Reach(CollectStage.WaitList); h.List();
        h.Frame = h.Frame with { Retainers = removed ? [] : [Harness.Retainer() with { VentureId = 999, CompleteAt = 5000 }] };
        h.Tick();
        Check(h.Engine.Suspended && h.Engine.Completed == 0, "not our assignment");
    }
});

Test("unacknowledged selection and report callbacks are each sent only once", () =>
{
    var h = new Harness(); h.Start(); h.Repeat(12);
    Check(h.Calls("enter") == 1 && h.Calls("report") == 0, "selection waits");
    h.Menu(); h.Tick(); h.Repeat(12);
    Check(h.Calls("report") == 1 && h.Calls("reassign") == 0, "report waits");
});

Test("action exception cancels all remaining work and suspends auto", () =>
{
    var h = new Harness(); h.Options.Automatic = true; h.Start(); h.ToAsk();
    h.Game.ThrowOn = "assign"; h.Tick();
    Check(h.Engine.Suspended && h.Engine.Status.Contains("simulated"), "native failure recorded");
    var count = h.Game.Calls.Count; h.Repeat(20);
    Check(count == h.Game.Calls.Count, "no later mutation");
});

Test("action not ready retries polling without advancing the stage", () =>
{
    var h = new Harness(); h.Game.BlockOn = "enter"; h.Start(); h.Repeat(2);
    Check(h.Engine.Stage == CollectStage.SelectNext && h.Game.Calls.Count == 0, "not sent");
    h.Game.BlockOn = ""; h.Tick();
    Check(h.Calls("enter") == 1, "sent when ready");
});

Test("invalid configuration is bounded", () =>
{
    var o = new CollectOptions { ActionDelayMs = -1, StepTimeoutSeconds = int.MaxValue, MinimumFreeSlots = 0, ExcludedRetainers = null! };
    o.Normalize();
    Check(o.ActionDelayMs == 0 && o.StepTimeoutSeconds == 120 && o.MinimumFreeSlots == 1 && o.ExcludedRetainers != null, "config normalization");
});

Test("manual start refuses foreign windows, unloaded retainers, or missing identity", () =>
{
    foreach (var kind in new[] { "yesno", "menu", "result", "loading", "cid", "server" })
    {
        var h = new Harness();
        h.Frame = kind switch
        {
            "yesno" => h.Frame with { BlockingDialog = "SelectYesno" },
            "menu" => h.Frame with { MenuReady = true },
            "result" => h.Frame with { ResultReady = true },
            "loading" => h.Frame with { RetainersReady = false },
            "cid" => h.Frame with { CharacterId = 0 },
            _ => h.Frame with { ServerTime = 0 }
        };
        Check(!h.Engine.Start(h.Frame) && h.Game.Calls.Count == 0, "invalid start rejected");
    }
});

TimingChecks.Run(Test, Check);

foreach (var (name, test) in tests)
{
    try { test(); passed.Add(name); Console.WriteLine("PASS " + name); }
    catch (Exception e) { Console.Error.WriteLine($"FAIL {name}: {e}"); Environment.Exit(1); }
}
var report = new { tested_at_utc = DateTimeOffset.UtcNow, scenarios = passed.Count, assertions,
    game_tested = false, tests = passed };
if (args.Length > 0) File.WriteAllText(args[0], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Passed {passed.Count} scenarios; {assertions} assertions.");

sealed class FakeGame : IRetainerActions
{
    public List<string> Calls { get; } = [];
    public string ThrowOn = "";
    public string BlockOn = "";
    public ulong Selected;
    private bool Send(string action, ulong id)
    {
        if (BlockOn == action) return false;
        if (ThrowOn == action) throw new Exception("simulated native failure");
        Calls.Add($"{action}:{id}"); return true;
    }
    public bool EnterRetainer(RetainerInfo r) { if (!Send("enter", r.Id)) return false; Selected = r.Id; return true; }
    public bool OpenReport(RetainerInfo r) => Send("report", r.Id);
    public bool Reassign(RetainerInfo r) => Send("reassign", r.Id);
    public bool ConfirmAssignment(RetainerInfo r) => Send("assign", r.Id);
    public bool LeaveRetainer(ulong id) => Send("leave", id);
    public bool AdvanceTalk(ulong id) => Send("talk", id);
}

sealed class Harness
{
    public static RetainerInfo Retainer(ulong id = 10, uint index = 0) => new(index, id, $"Retainer{id}", true, 100, 395, 1000, 2);
    public GameFrame Frame = new()
    {
        LoggedIn = true, AtBell = true, CharacterId = 1, WorldId = 2, Territory = 3, ServerTime = 1100,
        RetainersReady = true, Retainers = [Retainer()], ListReady = true, InventoryReady = true, FreeSlots = 10, Ventures = 100
    };
    public readonly FakeGame Game = new();
    public readonly CollectOptions Options = new();
    public readonly List<string> Logs = [];
    public readonly CollectEngine Engine;
    public long Now;
    public Harness() => Engine = new(Game, Options, () => Now, Logs.Add);
    public int Calls(string action) => Game.Calls.Count(c => c.StartsWith(action + ":", StringComparison.Ordinal));
    public void Tick(long elapsed = 400) { Now += elapsed; Engine.Tick(Frame); }
    public void Repeat(int count) { for (var i = 0; i < count; i++) Tick(); }
    public void Start() { Engine.Start(Frame); Tick(); }
    public void Menu() => Frame = Frame with { ListReady = false, TalkReady = false, MenuReady = true, HasCompletedEntry = true, ActiveRetainerId = Game.Selected, ResultReady = false, AskReady = false };
    public void Result() => Frame = Frame with { MenuReady = false, TalkReady = false, ResultReady = true, ResultVentureId = 395, ResultReassignEnabled = true };
    public void Ask() => Frame = Frame with { ResultReady = false, MenuReady = false, TalkReady = false, AskReady = true, AskVentureId = 395, AskAssignEnabled = true };
    public void ReturnMenu() => Frame = Frame with { AskReady = false, ResultReady = false, TalkReady = false, MenuReady = true, HasCompletedEntry = false };
    public void List() => Frame = Frame with { ListReady = true, MenuReady = false, TalkReady = false, ResultReady = false, AskReady = false };
    public void UpdateTimer(long time) => Frame = Frame with
    { Retainers = Frame.Retainers.Select(r => r.Id == Game.Selected ? r with { CompleteAt = time } : r).ToArray() };
    public void ToAsk() { Reach(CollectStage.WaitAsk); Ask(); }
    public void Reach(CollectStage stage)
    {
        if (stage == CollectStage.WaitMenu) return;
        Menu(); Tick();
        if (stage == CollectStage.WaitResult) return;
        Result(); Tick();
        if (stage == CollectStage.WaitAsk) return;
        Ask(); Tick();
        if (stage == CollectStage.WaitReturn) return;
        ReturnMenu(); Tick();
    }
    public void Cycle()
    {
        ToAsk(); Tick(); ReturnMenu(); Tick(); List(); UpdateTimer(5000); Tick();
    }
}
