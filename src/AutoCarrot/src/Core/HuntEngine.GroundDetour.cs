using System.Numerics;

namespace AutoCarrot.Core;

internal sealed partial class HuntEngine
{
    private string detourLabel = "";
    private WorldObject? campSource;
    private SouthConduit? selectedConduit;
    private int conduitInteractions;
    private long meshWaitSince = -1, missingCarrotSince = -1;

    private void WaitForGroundMesh()
    {
        if (meshWaitSince < 0)
        {
            groundNavigation.Stop();
            meshWaitSince = now;
            Status = $"{detourLabel}绕行，等待 vnavmesh 地面网格就绪";
            log(Status);
        }
        if (now - meshWaitSince >= 45000)
            Fail($"{detourLabel}绕行已停止，vnavmesh 地面网格在 45 秒内未就绪");
    }

    private void ArriveAtCamp(WorldSnapshot s)
    {
        if (!SouthConduit.Camp.Near(s.Position, 100))
        {
            Fail($"{detourLabel}绕行已停止，亚返回后的实际位置 {s.Position} 不在南岛调查队营地");
            return;
        }
        campSource = null;
        selectedConduit = null;
        conduitInteractions = 0;
        SetPhase(HuntPhase.ApproachingCampConduit, "亚返回已抵达调查队营地，步行靠近魔路");
        nextAction = now; // The acknowledged return no longer needs its retry delay.
        ResetTravel(s);
        log(Status);
    }

    private void ApproachCampConduit(WorldSnapshot s)
    {
        if (now - phaseSince > 60000) { Fail($"{detourLabel}绕行已停止，未能在营地找到并靠近可交互的魔路"); return; }
        if (s.Mounted) { ReadyOnFoot(s); return; }
        var source = conduits.FindCampSource();
        if (source == null || !AetheryteApproach.InRange(s.Position, source.Position))
        {
            var destination = source == null ? SouthConduit.Camp.Position : AetheryteApproach.Destination(s.Position, source.Position);
            if (Navigate(s, destination, source == null ? 7 : .35f, false) == MoveResult.Failed)
                Fail($"{detourLabel}绕行已停止，vnavmesh 无法到达营地魔路：{travelFailure}");
            return;
        }
        groundNavigation.Stop();
        if (s.Moving || s.Casting || now < nextAction) return;
        if (conduitInteractions >= 3) { Fail($"{detourLabel}绕行已停止，未能打开营地魔路菜单"); return; }
        conduitInteractions++;
        if (!conduits.OpenCampSource(source.Id)) { nextAction = now + 1500; return; }
        campSource = source;
        SetPhase(HuntPhase.SelectingConduit, $"已交互营地魔路，等待选择离{detourLabel}最近的可用目的地");
        log(Status);
    }

    private void SelectCampDestination(WorldSnapshot s)
    {
        if (now - phaseSince > 15000) { Fail($"{detourLabel}绕行已停止，未读到营地魔路的可用目的地菜单"); return; }
        if (s.Mounted || s.Casting || s.Moving || s.MovementRestricted) return;
        try { selectedConduit = conduits.SelectNearest(campSource!, targetPosition); }
        catch (InvalidOperationException ex) { Fail($"{detourLabel}绕行已停止：{ex.Message}"); return; }
        if (selectedConduit == null)
        {
            if (!s.Busy && now - phaseSince >= 8000 && conduitInteractions < 3)
            {
                SetPhase(HuntPhase.ApproachingCampConduit, "营地魔路菜单未打开，重新靠近并交互");
                ResetTravel(s);
            }
            return;
        }
        SetPhase(HuntPhase.AwaitingConduit, $"已选择「{selectedConduit.Name}」，等待确认传送抵达");
        log(Status);
    }

    private void AwaitConduit(WorldSnapshot s)
    {
        if (now - phaseSince > 45000)
        { Fail($"{detourLabel}绕行已停止，未确认抵达「{selectedConduit!.Name}」，当前位置 {s.Position}"); return; }
        if (s.BetweenAreas || s.Casting || !selectedConduit!.Near(s.Position, 25)) return;
        SetPhase(HuntPhase.RidingToCarrot, $"已抵达「{selectedConduit.Name}」，准备上坐骑前往 {detourLabel}");
        ResetTravel(s);
        missingCarrotSince = -1;
        log(Status);
    }

    private void RideToCarrot(WorldSnapshot s)
    {
        if (now - phaseSince > options.TravelTimeoutSeconds * 1000L)
        { Fail($"{detourLabel}绕行已停止，骑乘寻路超时，当前位置 {s.Position}"); return; }
        // Object IDs can change or be reused across transfers. The location
        // captured before the return is authoritative, even off the patrol route.
        var live = s.Objects.Where(o => o.BaseId == Ids.Carrot && Vector3.DistanceSquared(o.Position, targetPosition) <= 1)
            .MinBy(o => Vector3.DistanceSquared(o.Position, targetPosition));
        var destination = live?.Position ?? targetPosition;
        const float interactionRadius = 2;
        if (Vector3.DistanceSquared(s.Position, destination) > interactionRadius * interactionRadius)
        {
            missingCarrotSince = -1;
            if (!s.Mounted)
            {
                nextPath = now;
                if (!RequestMountWhileStopped(s)) Fail($"{detourLabel}绕行已停止，连续 3 次未能确认上坐骑");
                return;
            }
            if (mountAttempts > 0)
            {
                mountAttempts = 0;
                mountWaitUntil = 0;
                log("已确认上坐骑，开始 vnavmesh 骑乘寻路");
            }
            Status = $"正在骑乘前往 {detourLabel}";
            groundNavigation.Update();
            if (Navigate(s, destination, interactionRadius, false) == MoveResult.Failed)
                Fail($"{detourLabel} vnavmesh 骑乘寻路失败，已停止：{travelFailure}");
            return;
        }
        groundNavigation.Stop();
        if (live == null)
        {
            Status = $"已抵达 {detourLabel}，正在确认地面胡萝卜";
            if (missingCarrotSince < 0) missingCarrotSince = now;
            if (now - missingCarrotSince >= 2000) SkipCarrot(s, $"抵达 {detourLabel}后胡萝卜已消失，继续原巡查");
            return;
        }
        carrotId = live.Id;
        targetPosition = live.Position;
        SetPhase(HuntPhase.PreparingItem, $"已到达 {detourLabel}，重新确认地面胡萝卜 {carrotId:X}，准备下坐骑用道具");
        nextAction = now;
        log(Status);
    }
}
