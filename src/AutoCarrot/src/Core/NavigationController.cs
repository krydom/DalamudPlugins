using System.Numerics;

namespace AutoCarrot.Core;

internal interface IPathService
{
    bool Ready { get; }
    bool Running { get; }
    bool ExternalRequest { get; }
    bool MovementAllowed { get; }
    Task<List<Vector3>> FindPath(Vector3 from, Vector3 destination, CancellationToken cancel);
    void Follow(List<Vector3> path);
    void Stop();
}

// No async continuation may start movement. A completed path is consumed only
// by Update(), and cancellation detaches it before touching the provider.
internal sealed class NavigationController(IPathService service) : INavigation, IDisposable
{
    private Task<List<Vector3>>? pending;
    private CancellationTokenSource? cancellation;
    private bool ownsMovement;
    private Vector3 destination;
    public string? Error { get; private set; }
    public bool IsReady { get { try { return service.Ready; } catch { return false; } } }
    public bool IsBusy => pending != null || (ownsMovement && service.Running);
    public bool IsAvailable => pending == null && !service.Running && !service.ExternalRequest && service.MovementAllowed;

    public void MoveTo(Vector3 from, Vector3 target)
    {
        Stop();
        try
        {
            if (!IsAvailable) { Error = "导航被其他任务占用，或移动已禁用"; return; }
            destination = target;
            cancellation = new();
            pending = service.FindPath(from, target, cancellation.Token);
        }
        catch (Exception ex) { Error = ex.Message; }
    }
    public void Update()
    {
        if (ownsMovement && !service.Running) ownsMovement = false;
        if (pending == null || !pending.IsCompleted) return;
        var task = pending; pending = null;
        try
        {
            var path = task.GetAwaiter().GetResult();
            if (cancellation?.IsCancellationRequested != false) return;
            if (path.Count == 0 || path.Any(p => !float.IsFinite(p.LengthSquared())) || Vector3.Distance(path[^1], destination) > 5)
            { Error = "没有到达目标附近的完整地面路径"; return; }
            if (service.Running || service.ExternalRequest || !service.MovementAllowed)
            { Error = "寻路期间导航被其他任务占用，或移动已禁用"; return; }
            ownsMovement = true;
            service.Follow(path);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error = ex.Message; }
        finally { cancellation?.Dispose(); cancellation = null; }
    }
    public void Stop()
    {
        var detached = pending; pending = null;
        cancellation?.Cancel(); cancellation?.Dispose(); cancellation = null;
        // Observe a late fault without allowing it to affect movement/state.
        if (detached != null)
            _ = detached.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try { if (ownsMovement) service.Stop(); }
        finally { ownsMovement = false; Error = null; }
    }
    public void Dispose() => Stop();
}
