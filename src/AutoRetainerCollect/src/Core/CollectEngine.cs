namespace AutoRetainerCollect.Core;

/// <summary>Framework-thread state machine. Every transaction callback is sent once;
/// UI transitions and the new server-side venture timer provide acknowledgement.</summary>
public sealed class CollectEngine(IRetainerActions game, CollectOptions options, Func<long> clock, Action<string> log)
{
    private readonly HashSet<ulong> handled = [];
    private RetainerInfo? current;
    private ulong character;
    private uint world;
    private uint territory;
    private long deadline;
    private long nextAction;
    private long nextEnter;
    private long nextTalk;
    private long nextScan;
    private string reason = "请打开传唤铃的雇员列表";

    public CollectStage Stage { get; private set; }
    public bool Busy => Stage != CollectStage.Idle;
    public bool Suspended { get; private set; }
    public int Completed { get; private set; }
    public string CurrentName => current?.Name ?? "";
    public string Status => Stage switch
    {
        CollectStage.SelectNext => "检查已完成的雇员探险",
        CollectStage.WaitMenu => $"{CurrentName}：等待交互菜单",
        CollectStage.WaitResult => $"{CurrentName}：等待探险报告中的“重新委托”按钮",
        CollectStage.WaitAsk => $"{CurrentName}：等待重新派遣确认",
        CollectStage.WaitReturn => $"{CurrentName}：等待派遣回执并返回",
        CollectStage.WaitList => $"{CurrentName}：等待雇员列表和新的探险时间",
        _ when Suspended => reason,
        _ when options.Automatic => "自动收放已开启：停留在传唤铃列表时每 5 秒检查",
        _ => reason
    };

    public bool Start(GameFrame frame)
    {
        if (Busy) return false;
        if (!frame.CanStart)
        {
            reason = "请先打开传唤铃的雇员列表，关闭其他操作窗口，并等待列表加载";
            log(reason);
            return false;
        }
        Begin(frame);
        log("开始收放已完成的雇员，重新派遣原有探险任务");
        return true;
    }

    private void Begin(GameFrame frame)
    {
        options.Normalize();
        Suspended = false;
        Completed = 0;
        handled.Clear();
        current = null;
        character = frame.CharacterId;
        world = frame.WorldId;
        territory = frame.Territory;
        MoveTo(CollectStage.SelectNext);
        nextAction = clock();
        nextEnter = nextTalk = 0;
    }

    public void ResumeAutomatic()
    {
        Suspended = false;
        nextScan = 0;
    }

    public void Stop(string message = "已停止；点击收放一次或重新开启自动收放后继续")
    {
        Stage = CollectStage.Idle;
        current = null;
        handled.Clear();
        Suspended = true;
        reason = message;
        log(message);
    }

    public void Tick(GameFrame frame)
    {
        try { TickCore(frame); }
        catch (Exception e)
        {
            Stop($"已停止：{e.Message}");
            ResetEndedSession(frame);
        }
    }

    private void TickCore(GameFrame frame)
    {
        if (!Busy)
        {
            // Finished rounds still belong to the bell interaction and character
            // that produced them, even when automatic collection is disabled.
            ResetEndedSession(frame);
            if (!options.Automatic || Suspended || !frame.CanStart || clock() < nextScan) return;
            nextScan = clock() + 5000;
            if (!frame.Retainers.Any(r => Eligible(r, frame.ServerTime))) return;
            Begin(frame);
            log("检测到已完成的雇员，开始自动收放");
        }

        if (!frame.LoggedIn || !frame.AtBell || frame.Unavailable || frame.CharacterId != character ||
            frame.WorldId != world || frame.Territory != territory)
            throw new InvalidOperationException("传唤铃已关闭，或角色、区域、服务器状态已改变");
        if (frame.BlockingDialog.Length != 0)
            throw new InvalidOperationException($"出现其他操作窗口（{frame.BlockingDialog}），请手动处理后重新开始");
        if (current != null && !frame.ListReady && frame.ActiveRetainerId != 0 &&
            frame.ActiveRetainerId != current.Id)
            throw new InvalidOperationException("当前雇员已改变");
        if (clock() >= deadline) throw new TimeoutException($"{Status}超时；请检查背包、探险币及游戏提示");
        if (clock() < nextAction) return;

        switch (Stage)
        {
            case CollectStage.SelectNext:
                if (!frame.ListReady || frame.MenuReady || frame.TalkReady || frame.ResultReady || frame.AskReady)
                    throw new InvalidOperationException("雇员列表被其他操作接管");
                if (!frame.RetainersReady) return;
                var candidate = frame.Retainers.FirstOrDefault(r => Eligible(r, frame.ServerTime) && !handled.Contains(r.Id));
                if (candidate == null) { Finish(); return; }
                if (!CheckResources(frame, candidate, true)) return;
                // Match DR's entry throttle without delaying every following task.
                if (clock() < nextEnter) return;
                nextEnter = clock() + 100;
                if (!game.EnterRetainer(candidate)) return;
                current = candidate;
                handled.Add(candidate.Id);
                log($"{candidate.Name}：打开已完成的探险（任务 {candidate.VentureId}）");
                MoveTo(CollectStage.WaitMenu, actionSent: true);
                break;
            case CollectStage.WaitMenu:
                if (frame.ListReady) return;
                if (!frame.MenuReady) { Talk(frame); return; }
                if (!Owns(frame)) return;
                if (!frame.HasCompletedEntry) throw new InvalidOperationException("未找到已完成的探险报告菜单，请核对雇员状态");
                var live = frame.Retainers.FirstOrDefault(r => r.Id == current!.Id);
                if (!frame.RetainersReady || live == null) return;
                if (live.VentureId != current!.VentureId || live.CompleteAt != current.CompleteAt || !live.IsComplete(frame.ServerTime))
                    throw new InvalidOperationException("雇员探险任务已被其他操作改变");
                if (game.OpenReport(current)) MoveTo(CollectStage.WaitResult, actionSent: true);
                break;
            case CollectStage.WaitResult:
                if (!Owns(frame)) return;
                if (!frame.ResultReady) { Talk(frame); return; }
                // A completed CN report has ResultMode=2 too. The completed venture
                // selected above, matching report and enabled button establish ownership.
                ValidateTask(frame.ResultVentureId);
                if (frame.ResultVentureId == 0 || !frame.ResultReassignEnabled || !CheckResources(frame, current!, true)) return;
                if (game.Reassign(current!))
                {
                    log($"{CurrentName}：已点击“重新委托”");
                    MoveTo(CollectStage.WaitAsk, actionSent: true);
                }
                break;
            case CollectStage.WaitAsk:
                if (!Owns(frame)) return;
                if (!frame.AskReady) { Talk(frame); return; }
                ValidateTask(frame.AskVentureId);
                if (frame.AskVentureId == 0 || !CheckResources(frame, current!, false) || !frame.AskAssignEnabled) return;
                if (game.ConfirmAssignment(current!)) MoveTo(CollectStage.WaitReturn, actionSent: true);
                break;
            case CollectStage.WaitReturn:
                if (frame.AskReady || frame.ResultReady) return;
                if (frame.ListReady) { MoveTo(CollectStage.WaitList); return; }
                if (!Owns(frame)) return;
                if (frame.MenuReady && game.LeaveRetainer(current!.Id)) MoveTo(CollectStage.WaitList, actionSent: true);
                else if (!frame.MenuReady) Talk(frame);
                break;
            case CollectStage.WaitList:
                if (!frame.ListReady) { Talk(frame); return; }
                if (!frame.RetainersReady || frame.AskReady || frame.ResultReady || frame.MenuReady || frame.TalkReady) return;
                var updated = frame.Retainers.FirstOrDefault(r => r.Id == current!.Id);
                if (updated == null) throw new InvalidOperationException("雇员已从列表中移除");
                if (updated.VentureId != 0 && updated.VentureId != current!.VentureId)
                    throw new InvalidOperationException("重新派遣的任务与原任务不一致");
                if (updated.VentureId != current!.VentureId || updated.CompleteAt <= current.CompleteAt ||
                    updated.CompleteAt <= frame.ServerTime) return;
                Completed++;
                log($"{current.Name}：已领取并重新派遣，预计 {Math.Max(1, (updated.CompleteAt - frame.ServerTime + 59) / 60)} 分钟后完成");
                current = null;
                MoveTo(CollectStage.SelectNext);
                break;
        }
    }

    private void ResetEndedSession(GameFrame frame)
    {
        // ListReady also disappears when entering an individual retainer. Only
        // leaving the bell or changing identity/location ends this session.
        if (character == 0 || (frame.LoggedIn && frame.AtBell && frame.CharacterId == character &&
            frame.WorldId == world && frame.Territory == territory)) return;

        Completed = 0;
        current = null;
        handled.Clear();
        character = 0;
        world = territory = 0;
        deadline = nextAction = nextEnter = nextTalk = nextScan = 0;
        // Clearing an old summary must not resume a manual stop or failed action.
        if (!Suspended) reason = "等待收放";
    }

    private bool Eligible(RetainerInfo r, long serverTime) => r.IsComplete(serverTime) && !options.ExcludedRetainers.Contains(r.Id);
    private bool Owns(GameFrame frame) => !frame.ListReady && current != null && frame.ActiveRetainerId == current.Id;
    private bool Talk(GameFrame frame)
    {
        if (!frame.TalkReady || !Owns(frame) || clock() < nextTalk) return false;
        if (!game.AdvanceTalk(current!.Id)) return false;
        // Throttle repeated Talk clicks independently: a ready menu/report does
        // not have to wait for the previous dialogue click's retry interval.
        nextTalk = clock() + 100;
        nextAction = clock() + options.ActionDelayMs;
        return true;
    }
    private void ValidateTask(uint task)
    {
        if (task != 0 && task != current!.VentureId)
            throw new InvalidOperationException("报告或派遣窗口对应的探险任务已改变");
    }
    private bool CheckResources(GameFrame frame, RetainerInfo r, bool needSpace)
    {
        if (!frame.InventoryReady) return false;
        if (needSpace && frame.FreeSlots < options.MinimumFreeSlots)
            throw new InvalidOperationException($"背包空格不足（{frame.FreeSlots}/{options.MinimumFreeSlots}），请整理后重新开始");
        if (r.VentureCost < 1) throw new InvalidOperationException($"无法读取任务 {r.VentureId} 的探险币消耗");
        if (frame.Ventures < r.VentureCost)
            throw new InvalidOperationException($"探险币不足（现有 {frame.Ventures}，需要 {r.VentureCost}），请补充后重新开始");
        return true;
    }
    private void MoveTo(CollectStage stage, bool actionSent = false)
    {
        Stage = stage;
        deadline = clock() + options.StepTimeoutSeconds * 1000L;
        // Receipt-only transitions must not add a second configured delay.
        if (actionSent) nextAction = clock() + options.ActionDelayMs;
    }
    private void Finish()
    {
        Stage = CollectStage.Idle;
        current = null;
        nextScan = clock() + 5000;
        reason = Completed == 0 ? "没有已完成且参与收放的雇员" : $"本轮完成：已收放 {Completed} 名雇员";
        log(reason);
    }
}
