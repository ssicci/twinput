namespace Twinput.Mcp;

/// <summary>A step that did not finish within the time it was given.</summary>
internal sealed class StepTimeoutException(string step, TimeSpan limit)
    : PhoneException($"{step} timed out after {limit.TotalMilliseconds:F0} ms")
{
    public string Step { get; } = step;
}

/// <summary>
/// The time a tool call may take. Every tool must answer within 5 seconds (the phone reacts within that time), so every
/// external wait (adb processes, scrcpy sockets, delays) asks <see cref="Cap"/> how long it may still take and is killed
/// when that runs out. The budget flows through async calls (AsyncLocal); background work started with
/// <see cref="Unbudgeted"/> does not inherit it.
/// </summary>
internal sealed class Budget : IDisposable
{
    /// <summary>
    /// Internal limit of a tool call. The promise is an answer within 5 s; process start-up, the MCP round trip and
    /// putting the answer together need the rest (measured: a 5.0 s budget answered after 5.03 s).
    /// </summary>
    public static readonly TimeSpan ToolLimit = TimeSpan.FromSeconds(4.7);

    private static readonly AsyncLocal<Budget?> CurrentBudget = new();

    private readonly DateTime _deadline;
    private readonly CancellationTokenSource _cts;
    private readonly Budget? _previous;

    private Budget(TimeSpan limit, CancellationToken outer)
    {
        _deadline = DateTime.UtcNow + limit;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        _cts.CancelAfter(limit);
        _previous = CurrentBudget.Value;
        CurrentBudget.Value = this;
    }

    public static Budget? Current => CurrentBudget.Value;

    /// <summary>Starts a budget for the current async flow (a tool call).</summary>
    public static Budget Start(TimeSpan limit, CancellationToken outer) => new(limit, outer);

    public TimeSpan Remaining => _deadline - DateTime.UtcNow is var r && r > TimeSpan.Zero ? r : TimeSpan.Zero;

    /// <summary>Cancelled when the budget runs out (or the caller cancels).</summary>
    public CancellationToken Token => _cts.Token;

    /// <summary>How long a step may take: what it asks for, but never past the current budget.</summary>
    public static TimeSpan Cap(TimeSpan wanted, TimeSpan reserve = default)
    {
        if (Current is not { } b) return wanted;
        var left = b.Remaining - reserve;
        return left < wanted ? (left > TimeSpan.Zero ? left : TimeSpan.Zero) : wanted;
    }

    /// <summary>True when at least <paramref name="needed"/> is left (always true outside a budget).</summary>
    public static bool Has(TimeSpan needed) => Current is not { } b || b.Remaining >= needed;

    /// <summary>A token that fires when the budget or <paramref name="ct"/> does.</summary>
    public static CancellationToken Link(CancellationToken ct, out CancellationTokenSource? owned)
    {
        owned = null;
        if (Current is not { } b) return ct;
        if (!ct.CanBeCanceled) return b.Token;
        owned = CancellationTokenSource.CreateLinkedTokenSource(ct, b.Token);
        return owned.Token;
    }

    /// <summary>Delay that never outlasts the budget.</summary>
    public static Task Delay(int milliseconds, CancellationToken ct)
    {
        var d = Cap(TimeSpan.FromMilliseconds(milliseconds));
        return d > TimeSpan.Zero ? Task.Delay(d, ct) : Task.CompletedTask;
    }

    /// <summary>Runs work outside any budget (e.g. starting the AI display in the background); it must bound itself.</summary>
    public static Task Unbudgeted(Func<Task> work)
    {
        using (ExecutionContext.SuppressFlow()) return Task.Run(work);
    }

    /// <inheritdoc cref="Unbudgeted(Func{Task})"/>
    public static Task<T> Unbudgeted<T>(Func<Task<T>> work)
    {
        using (ExecutionContext.SuppressFlow()) return Task.Run(work);
    }

    public void Dispose()
    {
        CurrentBudget.Value = _previous;
        _cts.Dispose();
    }
}
