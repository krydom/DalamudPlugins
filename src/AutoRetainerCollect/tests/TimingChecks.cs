using System.Text.Json;
using AutoRetainerCollect;
using AutoRetainerCollect.Core;

internal static class TimingChecks
{
    public static void Run(Action<string, Action> test, Action<bool, string> check)
    {
        test("ready windows advance on successive frames without a fixed 350 ms delay", () =>
        {
            var h = new Harness(); h.Engine.Start(h.Frame); h.Tick(0);
            check(h.Options.ActionDelayMs == 0 && h.Calls("enter") == 1, "default starts without artificial delay");
            h.Menu(); h.Tick(16);
            check(h.Calls("report") == 1, "ready menu handled on next frame");
            h.Result(); h.Tick(16);
            check(h.Calls("reassign") == 1, "ready report handled on next frame");
            h.Ask(); h.Tick(16);
            check(h.Calls("assign") == 1, "ready confirmation handled on next frame");
            h.ReturnMenu(); h.Tick(16);
            check(h.Calls("leave") == 1, "ready return menu handled on next frame");
            h.List(); h.UpdateTimer(5000); h.Tick(16); h.Tick(16);
            check(h.Engine.Completed == 1 && !h.Engine.Busy && h.Now == 96, "receipt and finish add no fixed interval");
            check(h.Game.Calls.SequenceEqual(new[] { "enter:10", "report:10", "reassign:10", "assign:10", "leave:10" }), "each transaction sent once");
        });

        test("fast polling still waits for button, task data and dispatch acknowledgement", () =>
        {
            var h = new Harness(); h.Start(); h.Menu(); h.Tick(16); h.Result();
            h.Frame = h.Frame with { ResultVentureId = 0, ResultReassignEnabled = false };
            for (var i = 0; i < 120; i++) h.Tick(16);
            check(h.Calls("reassign") == 0 && h.Engine.Busy, "unready button and task are not bypassed");
            h.Frame = h.Frame with { ResultVentureId = 395, ResultReassignEnabled = true }; h.Tick(16);
            for (var i = 0; i < 120; i++) h.Tick(16);
            check(h.Calls("reassign") == 1 && h.Calls("assign") == 0, "old report cannot cause duplicate reassign");
            h.Ask(); h.Frame = h.Frame with { AskVentureId = 0 }; h.Tick(16);
            check(h.Calls("assign") == 0, "confirmation waits for matching task");
            h.Frame = h.Frame with { AskVentureId = 395 }; h.Tick(16);
            for (var i = 0; i < 120; i++) h.Tick(16);
            check(h.Calls("assign") == 1 && h.Calls("leave") == 0, "lingering confirmation is not submitted twice");
            h.ReturnMenu(); h.Tick(16); h.List();
            for (var i = 0; i < 120; i++) h.Tick(16);
            check(h.Calls("leave") == 1 && h.Engine.Completed == 0, "list alone is not a receipt");
            h.UpdateTimer(5000); h.Tick(16); h.Tick(16);
            check(h.Engine.Completed == 1 && !h.Engine.Busy, "server timer completes the faster cycle");
        });

        test("Talk retries every 100 ms but a ready menu does not inherit that cooldown", () =>
        {
            var h = new Harness(); h.Start();
            h.Frame = h.Frame with { ListReady = false, TalkReady = true, ActiveRetainerId = 10 }; h.Tick(16);
            check(h.Calls("talk") == 1, "first owned dialogue click has no 350 ms wait");
            h.Tick(99);
            check(h.Calls("talk") == 1, "same dialogue cannot be spammed per frame");
            h.Tick(1);
            check(h.Calls("talk") == 2, "next dialogue click allowed at 100 ms");
            h.Menu(); h.Tick(16);
            check(h.Calls("report") == 1, "ready menu proceeds before Talk retry expires");
        });

        test("retainer entry retries use the DR 100 ms throttle", () =>
        {
            var h = new Harness(); h.Game.BlockOn = "enter"; h.Engine.Start(h.Frame); h.Tick(0);
            h.Game.BlockOn = ""; h.Tick(99);
            check(h.Calls("enter") == 0, "failed entry readiness probe is throttled");
            h.Tick(1);
            check(h.Calls("enter") == 1, "entry retried after 100 ms");
            for (var i = 0; i < 120; i++) h.Tick(16);
            check(h.Calls("enter") == 1, "sent entry waits for response without duplicate callbacks");
        });

        test("custom pacing applies after clicks but is not added again after a receipt", () =>
        {
            var h = new Harness(); h.Options.ActionDelayMs = 500;
            h.Frame = h.Frame with { Retainers = [Harness.Retainer(), Harness.Retainer(20, 1)] };
            h.Engine.Start(h.Frame); h.Tick(0); h.Menu(); h.Tick(499);
            check(h.Calls("report") == 0, "custom delay retained");
            h.Tick(1); h.Result(); h.Tick(500); h.Ask(); h.Tick(500);
            h.ReturnMenu(); h.Tick(500); h.List(); h.UpdateTimer(5000); h.Tick(500);
            check(h.Engine.Completed == 1 && h.Calls("enter") == 1, "first retainer acknowledged");
            h.Tick(1);
            check(h.Calls("enter") == 2 && h.Game.Selected == 20, "receipt-only transition does not add another 500 ms");
        });

        test("zero-delay mode still cancels immediately before the next ready callback", () =>
        {
            foreach (var stop in new[] { true, false })
            {
                var h = new Harness(); h.Start(); h.Menu(); h.Tick(16); h.Result();
                if (stop) h.Engine.Stop();
                else h.Frame = h.Frame with { CharacterId = 2 };
                h.Tick(1);
                check(h.Engine.Suspended && !h.Engine.Busy && h.Calls("reassign") == 0, "stop and character changes win over readiness");
            }
        });

        test("old default migrates to zero once and preserves other preferences", () =>
        {
            var config = JsonSerializer.Deserialize<Configuration>("""
                { "Version": 1, "ShowOverlay": false, "ChatNotifications": false,
                  "Options": { "Automatic": true, "ActionDelayMs": 350, "StepTimeoutSeconds": 45,
                               "MinimumFreeSlots": 4, "ExcludedRetainers": [10, 20] } }
                """)!;
            config.Normalize();
            check(config.Version == 2 && config.Options.ActionDelayMs == 0, "old default migrated");
            check(config.Options.Automatic && !config.ShowOverlay && !config.ChatNotifications &&
                config.Options.StepTimeoutSeconds == 45 && config.Options.MinimumFreeSlots == 4 &&
                config.Options.ExcludedRetainers.SetEquals([10UL, 20UL]), "unrelated preferences preserved");
            config.Options.ActionDelayMs = 350;
            var loaded = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config))!;
            loaded.Normalize();
            check(loaded.Version == 2 && loaded.Options.ActionDelayMs == 350, "new explicit 350 ms setting is not migrated repeatedly");
        });

        test("custom old delays, missing options and zero-delay bounds normalize correctly", () =>
        {
            foreach (var delay in new[] { 0, 100, 250, 500, 2000 })
            {
                var config = new Configuration { Version = 1, Options = new() { ActionDelayMs = delay } };
                config.Normalize();
                check(config.Version == 2 && config.Options.ActionDelayMs == delay, "custom pacing preserved");
            }
            var defaults = new Configuration { Options = null! }; defaults.Normalize();
            check(defaults.Options.ActionDelayMs == 0 && defaults.Version == 2, "missing options use ready-driven default");
            var options = new CollectOptions { ActionDelayMs = int.MaxValue }; options.Normalize();
            check(options.ActionDelayMs == 2000, "upper bound retained");
        });
    }
}
