namespace LANlib;

public record UpdateStatus(bool Busy, string Message);

// Wake the existing update loop. Requests from the GUI, web admins and the
// periodic timer share one download and one restart.
public sealed class UpdateCheck
{
    public const string Searching = "Suche nach Updates …";
    readonly object gate = new();
    TaskCompletionSource wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile UpdateStatus state = new(false, "");
    // A verified update remains mandatory through failed downloads and idle waits.
    internal volatile string? RequiredVersion;
    public UpdateStatus Status => state;
    public event Action? Changed;

    public bool Request()
    {
        lock (gate)
        {
            if (state.Busy) return false;
            state = new(true, Searching);
            wake.TrySetResult();
        }
        Changed?.Invoke();
        return true;
    }

    internal async Task<bool> Wait(TimeSpan delay, CancellationToken stop)
    {
        try { await wake.Task.WaitAsync(delay, stop); }
        catch (TimeoutException) { }
        bool manual;
        lock (gate)
        {
            manual = wake.Task.IsCompleted;
            wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
            state = new(true, Searching);
        }
        Changed?.Invoke();
        return manual;
    }

    internal void Set(string message, bool busy)
    {
        lock (gate) state = new(busy, message);
        Changed?.Invoke();
    }
}
