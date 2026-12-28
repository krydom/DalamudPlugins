using System.Numerics;
using AutoBeastmaster.Core;
using Dalamud.Plugin;

namespace AutoBeastmaster.Game;

internal sealed class Vnavmesh(IDalamudPluginInterface pi) : IPathApi
{
    private readonly Func<bool> ready = pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc;
    private readonly Func<bool> allowed = pi.GetIpcSubscriber<bool>("vnavmesh.Path.GetMovementAllowed").InvokeFunc;
    private readonly Func<bool> running = pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning").InvokeFunc;
    private readonly Func<bool> pending = pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress").InvokeFunc;
    private readonly Func<List<Vector3>> list = pi.GetIpcSubscriber<List<Vector3>>("vnavmesh.Path.ListWaypoints").InvokeFunc;
    private readonly Action stop = pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop").InvokeAction;
    private readonly Action<List<Vector3>, bool> follow = pi.GetIpcSubscriber<List<Vector3>, bool, object>("vnavmesh.Path.MoveTo").InvokeAction;
    private readonly Func<Vector3, bool, float, Vector3?> floor = pi.GetIpcSubscriber<Vector3, bool, float, Vector3?>("vnavmesh.Query.Mesh.PointOnFloor").InvokeFunc;
    private readonly Func<Vector3, float, float, Vector3?> near = pi.GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint").InvokeFunc;
    private readonly Func<Vector3, Vector3, bool, CancellationToken, Task<List<Vector3>>> find =
        pi.GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken, Task<List<Vector3>>>("vnavmesh.Nav.PathfindCancelable").InvokeFunc;
    public bool Ready => ready();
    public bool Allowed => allowed();
    public bool Running => running();
    public bool Pending => pending();
    public Vector3? End => list() is { Count: > 0 } path ? path[^1] : null;
    public Vector3? Floor(Vector3 p, float r) => floor(p, false, r);
    public Vector3? Near(Vector3 p, float r, float h) => near(p, r, h);
    public Task<List<Vector3>> Find(Vector3 a, Vector3 b, bool fly, CancellationToken token) => find(a, b, fly, token);
    public void Follow(List<Vector3> path, bool fly) => follow(path, fly);
    public void Stop() => stop();
}
