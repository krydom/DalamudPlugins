using AutoCarrot.Core;

internal static class CarrotReadinessChecks
{
    public static void RunAll(Action<string, Action> run, Action<bool, string> check)
    {
        run("ordinary grounded arrival uses a ready carrot on the next tick without a fixed settle delay", () =>
        {
            var f = AtCarrot(); f.Tick(1);
            check(f.Game.Uses == 1 && f.Engine.Phase == HuntPhase.ConfirmingItem, "no extra 350ms or 1500ms wait after confirmed readiness");
        });
        run("confirmed dismount waits only for real action readiness rather than its retry timer", () =>
        {
            var f = AtCarrot(); f.World = f.World with { Mounted = true }; f.Tick(1);
            check(f.Game.Dismounts == 1 && f.Game.Uses == 0, "request dismount first");
            f.World = f.World with { Mounted = false }; f.Game.CarrotReady = false; f.Tick(100); f.Tick(200);
            check(f.Game.Uses == 0, "dismount flags alone cannot bypass the action lock");
            f.Game.CarrotReady = true; f.Tick(1);
            check(f.Game.Uses == 1 && f.Game.Dismounts == 1, "act as soon as ready, before the old 1500ms deadline");
        });
        run("unconfirmed dismount remains throttled and motion airborne casting and busy states still block items", () =>
        {
            var f = AtCarrot(); f.World = f.World with { Mounted = true }; f.Tick(1); f.Tick(1499);
            check(f.Game.Dismounts == 1, "do not spam dismount while its result is pending");
            f.Tick(1); check(f.Game.Dismounts == 2, "retry a missing dismount result at its existing interval");
            var ready = f.World with { Mounted = false };
            foreach (var blocked in new[] { ready with { Moving = true }, ready with { MovementRestricted = true },
                ready with { Casting = true }, ready with { Busy = true } })
            { f.World = blocked; f.Tick(2000); check(f.Game.Uses == 0, "zero extra wait is not permission to act while blocked"); }
            f.World = ready; f.Tick(1); check(f.Game.Uses == 1, "resume when the actual blockers end");
        });
        run("readiness polling does not spend attempts or restart a completed custom ground wait", () =>
        {
            var f = AtCarrot(); f.Options.CarrotGroundWaitMilliseconds = 1500; f.Game.CarrotReady = false;
            f.Tick(1); f.Tick(1499); check(f.Game.Uses == 0, "explicit custom ground wait still applies");
            f.Tick(1); for (var i = 0; i < 10; i++) f.Tick(100);
            check(f.Game.Uses == 0 && f.Logs.Count(l => l.Contains("等待好运胡萝卜可用")) == 1,
                "wait for actual readiness without repeated native requests or log spam");
            f.Game.CarrotReady = true; f.Tick(1);
            check(f.Game.Uses == 1, "readiness does not start another full settling timer");
        });
        run("only a rejected direct action with unchanged idle observations permits an early retry", () =>
        {
            var idle = new ItemActionObservation(65535, false, false, 0);
            check(CarrotUseFeedback.FromAction(false, idle, idle).RetrySoon, "direct rejection left no action activity");
            check(!CarrotUseFeedback.FromAction(true, idle, idle).RetrySoon, "acceptance remains pending even before its sequence is visible");
            foreach (var active in new[] { idle with { Sequence = 0 }, idle with { Queued = true }, idle with { Casting = true },
                idle with { AnimationLock = .1f }, idle with { AnimationLock = float.NaN }, idle with { AnimationLock = float.PositiveInfinity } })
            {
                check(!CarrotUseFeedback.FromAction(false, idle, active).RetrySoon, "any post-call activity/uncertainty retains full receipt window");
                check(!CarrotUseFeedback.FromAction(false, active, idle).RetrySoon, "pre-existing activity cannot prove no dispatch");
            }
            check(!default(CarrotUseFeedback).RetrySoon, "legacy/unknown failure return alone is never fast-retried");
        });
        run("verified local rejection retries after 500ms with the existing three-request limit", () =>
        {
            var f = AtCarrot(); f.Game.UseResult = false; f.Game.LastCarrotUseFeedback = new(true, "local rejection"); f.Tick(1);
            f.Tick(499); check(f.Game.Uses == 1, "give even a rejected request a short receipt window");
            f.Tick(1); f.Tick(1); check(f.Game.Uses == 2, "no ten-second penalty for a local rejection");
            f.Tick(500); f.Tick(1); f.Tick(500); f.Tick(1);
            check(f.Game.Uses == 3 && f.Engine.Used == 0 && f.Engine.Skipped == 1, "bounded retries never count consumption");
        });
        run("a late debit during quick retry preparation wins before another item or return", () =>
        {
            var f = AtCarrot(1); f.Game.UseResult = false; f.Game.LastCarrotUseFeedback = new(true, "local rejection"); f.Tick(1); f.Tick(500);
            f.World = f.World with { Carrots = 0, Objects = [] }; f.Tick(1);
            check(f.Game.Uses == 1 && f.Engine.Phase == HuntPhase.WaitingChest && f.Game.Returns == 0, "authoritative receipt always takes priority");
            f.OpenSpawnedChest(); f.FinishReturn();
            check(f.Engine.Opened == 1 && f.Game.Uses == 1 && f.Game.Returns == 1, "last item still completes its chest exactly once");
        });
        run("later casting during occupation cancels the quick-retry hint", () =>
        {
            var f = AtCarrot(); f.Game.UseResult = false; f.Game.LastCarrotUseFeedback = new(true, "local rejection"); f.Tick(1);
            f.World = f.World with { Casting = true, Busy = true }; f.Tick(100); f.Tick(3000);
            f.World = f.World with { Casting = false, Busy = false }; f.Tick(1); f.Tick(700);
            check(f.Engine.Phase == HuntPhase.ConfirmingItem && f.Game.Uses == 1,
                "unexpected cast evidence restores the full receipt window, even while paused");
            f.World = f.World with { Carrots = 3, Objects = [] }; f.Tick();
            check(f.Engine.Used == 1 && f.Game.Uses == 1, "the late result remains associated with the first request");
        });
    }

    private static Fixture AtCarrot(int count = 4)
    {
        var f = new Fixture(count); f.Options.CarrotGroundWaitMilliseconds = new HuntOptions().CarrotGroundWaitMilliseconds;
        f.Start(); f.ShowCarrot(); f.Tick();
        if (f.Engine.Phase != HuntPhase.PreparingItem) throw new Exception("Expected a grounded carrot preparation phase");
        return f;
    }
}
