namespace Todo.Google;

/// <summary>Wakes the worker of the Google sync before its next tick, so what a person asked for ("sync now", a list just linked) starts at once and not within half a minute. Several calls while it works are one more round.</summary>
public sealed class GoogleWake : IDisposable
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Now()
    {
        try { _signal.Release(); }
        catch (SemaphoreFullException) { /* it is awake already, or will be */ }
    }

    /// <summary>Waits for a call of <see cref="Now"/>, at most <paramref name="longest"/>.</summary>
    internal Task<bool> WaitAsync(TimeSpan longest, CancellationToken ct) => _signal.WaitAsync(longest, ct);

    public void Dispose() => _signal.Dispose();
}
