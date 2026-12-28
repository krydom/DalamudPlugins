using System.Numerics;
using AutoCarrot.Core;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace AutoCarrot.Game;

internal sealed class VnavmeshService : IPathService
{
    private readonly ICallGateSubscriber<bool> ready, running, externalRequest, movementAllowed;
    private readonly ICallGateSubscriber<Vector3, Vector3, bool, CancellationToken, Task<List<Vector3>>> pathfind;
    private readonly ICallGateSubscriber<List<Vector3>, bool, object> follow;
    private readonly ICallGateSubscriber<object> stop;

    public VnavmeshService(IDalamudPluginInterface pi)
    {
        ready = pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
        running = pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
        externalRequest = pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        movementAllowed = pi.GetIpcSubscriber<bool>("vnavmesh.Path.GetMovementAllowed");
        pathfind = pi.GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken, Task<List<Vector3>>>("vnavmesh.Nav.PathfindCancelable");
        follow = pi.GetIpcSubscriber<List<Vector3>, bool, object>("vnavmesh.Path.MoveTo");
        stop = pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
    }
    public bool Ready => ready.InvokeFunc();
    public bool Running => running.InvokeFunc();
    public bool ExternalRequest => externalRequest.InvokeFunc();
    public bool MovementAllowed => movementAllowed.InvokeFunc();
    public Task<List<Vector3>> FindPath(Vector3 from, Vector3 destination, CancellationToken cancel) => pathfind.InvokeFunc(from, destination, false, cancel);
    public void Follow(List<Vector3> path) => follow.InvokeAction(path, false);
    public void Stop()
    {
        try { stop.InvokeAction(); }
        catch (Exception ex) { Services.Log.Warning(ex, "停止 vnavmesh 失败（可能已卸载）"); }
    }
}
