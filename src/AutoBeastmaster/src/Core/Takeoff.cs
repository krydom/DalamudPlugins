namespace AutoBeastmaster.Core;

internal sealed partial class Navigator
{
    private enum Transition { None, Mounting, TakingOff }
    private Transition transition;
    private bool triedRide, triedLaunch, mountSent, jumpOnFollow;
    private long transitionAt, nextPress;
    private int presses;

    // Cast/occupation snapshots produce Wait orders. The previous path was
    // already released; keep only the bounded mount attempt through those waits.
    public bool WaitingForMount(World w) => transition != Transition.None && w.Zone == zone &&
        !w.Loading && !w.Dead && !w.Blocked && !w.Combat && (w.Casting || w.Busy) &&
        w.Now - transitionAt < 6500;

    private NavState Recover(World w, Order order)
    {
        if (!detour && order.Verb == Verb.Move && !w.Combat && !w.Flying)
        {
            if (!jumped)
            {
                jumped = true;
                obstacle = w.Position;
                bool groundMount = w.Mounted && !w.CanFly && order.RescueFly;
                if ((!w.Mounted || groundMount) && jump?.Invoke(w) == true)
                {
                    // Keep forward movement while jumping, including on a ground mount.
                    triedLaunch |= groundMount;
                    movedAt = advancedAt = w.Now - 1200;
                    Notify(groundMount ? "骑乘停滞 · 尝试跳跃越障" : "移动停滞 · 尝试跳跃越障");
                    return NavState.Moving;
                }
            }
            if (w.Mounted && order.RescueFly && !triedLaunch && jump != null)
                return BeginLaunch(w, true);
            if (!w.Mounted && order.RescueMount && !triedRide && mount != null)
            {
                Release();
                triedRide = true;
                mountSent = false;
                transition = Transition.Mounting;
                transitionAt = w.Now;
                nextPress = w.Now + 250;
                Notify("仍未前进 · 停下尝试骑乘脱困");
                return NavState.Moving;
            }
        }
        return Escape(w, order, "路线无进展");
    }

    private NavState BeginLaunch(World w, bool rescue)
    {
        Release();
        triedLaunch = true;
        transition = Transition.TakingOff;
        transitionAt = nextPress = w.Now;
        presses = 0;
        Notify(rescue ? "骑乘脱困 · 准备跳跃或起飞" : "长途骑乘 · 准备起飞");
        return NavState.Moving;
    }

    // Null resumes ordinary path planning from the newly observed position.
    private NavState? AdvanceTransition(World w, Order order)
    {
        if (w.Flying)
        {
            transition = Transition.None;
            Notify("已确认起飞 · 计算飞行路线");
            return null;
        }
        if (w.Combat || order.Verb != Verb.Move)
        {
            transition = Transition.None;
            return null;
        }
        long elapsed = w.Now - transitionAt;
        if (transition == Transition.Mounting)
        {
            if (w.Mounted)
            {
                transition = Transition.None;
                if (order.RescueFly && jump != null)
                    return BeginLaunch(w, true);
                Notify("已上坐骑 · 继续地面寻路");
                return null;
            }
            if (!order.RescueMount || elapsed >= (mountSent ? 5500 : 2000))
            {
                transition = Transition.None;
                return Escape(w, order, "无法骑乘");
            }
            if (!mountSent && w.Now >= nextPress)
            {
                mountSent = mount?.Invoke(w) == true;
                nextPress = w.Now + 500;
                Detail = mountSent ? "等待骑乘完成" : "等待坐骑就绪";
            }
            return NavState.Moving;
        }
        if (!w.Mounted || (!order.RescueFly && !order.Fly) || elapsed >= 2400)
        {
            transition = Transition.None;
            Notify("未确认起飞 · 改走地面路线");
            return null;
        }
        // Some clients require pressing jump again while the mount is rising.
        // No air route is submitted until the client confirms actual flight.
        if (!w.CanFly && elapsed >= 700 && presses == 0)
        {
            // A newly summoned ground mount needs forward movement for a jump.
            transition = Transition.None;
            jumpOnFollow = true;
            return null;
        }
        if (w.CanFly && w.Now >= nextPress && presses < 3)
        {
            ++presses;
            bool sent = jump?.Invoke(w) == true;
            nextPress = w.Now + (presses == 1 ? 150 : 400);
            Detail = sent ? "坐骑跳跃 · 等待起飞确认" : "等待坐骑跳跃就绪";
        }
        return NavState.Moving;
    }
}
