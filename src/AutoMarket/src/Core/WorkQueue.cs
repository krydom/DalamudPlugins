namespace AutoMarket.Core;

// Zero removes the artificial delay. Only explicit opt-in steps continue within the same
// framework tick; price submissions yield so acknowledgement is checked on a later frame.
public sealed record WorkStep(string Name, Func<bool> Tick, int TimeoutMs = 30_000, Func<Exception, bool>? Recover = null,
    int? IntervalMs = null, bool ContinueImmediately = false);

/// <summary>Only invoked on Dalamud's framework thread. A mutation must be sent once, then acknowledged.</summary>
public sealed class WorkQueue(Func<long> clock)
{
    private readonly LinkedList<WorkStep> steps = new();
    private WorkStep? current;
    private long deadline;
    private long nextTick;
    private int generation;
    public int IntervalMs { get; set; } = 350;
    public bool Busy => current != null || steps.Count > 0;
    public string Status => current?.Name ?? steps.First?.Value.Name ?? "空闲";
    public event Action<string>? Failed;
    public event Action? Completed;
    public void Add(params WorkStep[] items) { foreach (var x in items) steps.AddLast(x); }
    public void Prepend(IEnumerable<WorkStep> items) { foreach (var x in items.Reverse()) steps.AddFirst(x); }
    public void Cancel() { generation++; steps.Clear(); current = null; nextTick = 0; }
    public void Tick()
    {
        // Bound ready-step chaining, including steps dynamically prepended by callbacks.
        for (var count = 0; count < 32; count++)
        {
            if (!Busy || clock() < nextTick) return;
            if (current == null)
            {
                current = steps.First!.Value;
                steps.RemoveFirst();
                deadline = clock() + current.TimeoutMs;
            }
            var active = current;
            var token = generation;
            var interval = Math.Max(0, active.IntervalMs ?? IntervalMs);
            nextTick = clock() + interval;
            try
            {
                if (clock() >= deadline) throw new TimeoutException($"等待超时：{active.Name}");
                if (!active.Tick() || token != generation) return;
            }
            catch (Exception e)
            {
                // Only explicitly recoverable query errors may continue. Inventory and
                // retainer changes must still cancel the remaining transaction queue.
                if (token != generation) return;
                var recovered = false;
                try
                {
                    recovered = active.Recover?.Invoke(e) == true;
                }
                catch (Exception recoveryError) { e = recoveryError; }
                if (token != generation) return;
                if (!recovered)
                {
                    Cancel();
                    Failed?.Invoke($"{active.Name}：{e.Message}");
                    return;
                }
            }
            current = null;
            nextTick = clock() + interval;
            if (!Busy) { Completed?.Invoke(); return; }
            if (!active.ContinueImmediately || interval != 0) return;
        }
    }
}
