namespace Twinput.Phone;

/// <summary>A running scrcpy-server instance started with <c>stay_awake=true</c>.</summary>
internal interface IStayAwakeInstance
{
    /// <summary>Completes when the instance ended on its own (server exited, socket closed, cable pulled).</summary>
    Task Ended { get; }

    /// <summary>Ends the instance; the phone-side clean-up then puts back the value the instance found.</summary>
    ValueTask StopAsync();
}

/// <summary>
/// Keeps the phone screen on for one holder (the tray link or the MCP server) with a stay_awake instance, and puts
/// the user's setting back through the shared <see cref="ScreenOnLease"/>. Linked into Twinput.Mcp as well, so both
/// follow the same rules. Not thread-safe: the owner calls it from one loop at a time.
/// </summary>
internal sealed class ScreenKeeper(
    ScreenOnLease lease,
    Func<string, string, CancellationToken, Task<string>> shell, // (serial, command) → output
    Func<string, CancellationToken, Task<IStayAwakeInstance>> start, // serial → running instance
    Action<string> log)
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How long to wait for scrcpy's phone-side clean-up after the instance ends.</summary>
    internal TimeSpan CleanupWait { get; init; } = TimeSpan.FromSeconds(2);

    internal TimeSpan CleanupPoll { get; init; } = TimeSpan.FromMilliseconds(200);

    private IStayAwakeInstance? _instance;
    private string? _serial;
    private bool _foundOn; // the instance found 7 already, so its clean-up changes nothing

    public bool Holding => _instance != null;

    /// <summary>Completes when the running instance ends on its own; never completes when not holding.</summary>
    public Task Ended => _instance?.Ended ?? Task.Delay(Timeout.Infinite);

    public async Task HoldAsync(string serial, CancellationToken ct)
    {
        if (_instance != null) return;
        using (await lease.LockAsync(LockTimeout, ct).ConfigureAwait(false))
        {
            int current = await ReadAsync(serial, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("could not read " + ScreenOnLease.Setting);
            lease.Acquire(serial, current);
            _foundOn = current == ScreenOnLease.StayOnValue;
        }
        _serial = serial;
        try
        {
            _instance = await start(serial, ct).ConfigureAwait(false);
            log("keep screen on: started");
        }
        catch
        {
            _serial = null;
            await ReleaseLeaseAsync(serial, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Ends the instance and puts the right value back. Safe to call when not holding.</summary>
    public async Task ReleaseAsync(string why)
    {
        var instance = _instance;
        string? serial = _serial;
        _instance = null;
        _serial = null;
        if (instance == null || serial == null) return;
        try { await instance.StopAsync().ConfigureAwait(false); } catch (Exception e) { log("keep screen on: stop: " + e.Message); }
        using var cts = new CancellationTokenSource(CleanupWait + TimeSpan.FromSeconds(20));
        try { if (!_foundOn) await WaitForCleanupAsync(serial, cts.Token).ConfigureAwait(false); }
        catch (Exception e) { log("keep screen on: waiting for the clean-up: " + e.Message); }
        try { await ReleaseLeaseAsync(serial, cts.Token).ConfigureAwait(false); }
        catch (Exception e) { log($"keep screen on: release ({why}): {e.Message}"); }
        log($"keep screen on: stopped ({why})");
    }

    /// <summary>At a connection while not holding: repairs a record left by a holder that did not end cleanly.</summary>
    public async Task RecoverAsync(string serial, CancellationToken ct)
    {
        using (await lease.LockAsync(LockTimeout, ct).ConfigureAwait(false))
        {
            if (!File.Exists(lease.FilePath)) return;
            int? current = await ReadAsync(serial, ct).ConfigureAwait(false);
            if (current == null) return;
            int? put = lease.Recover(serial, current.Value, out bool leftover);
            if (!leftover) return;
            if (put is int v)
            {
                await WriteAsync(serial, v, ct).ConfigureAwait(false);
                log($"keep screen on: put {ScreenOnLease.Setting} back to {v} (left over from an earlier run)");
            }
            lease.Clear(serial);
        }
    }

    private async Task ReleaseLeaseAsync(string serial, CancellationToken ct)
    {
        using (await lease.LockAsync(LockTimeout, ct).ConfigureAwait(false))
        {
            int? current = null;
            try { current = await ReadAsync(serial, ct).ConfigureAwait(false); }
            catch (Exception e) when (e is not OperationCanceledException) { log("keep screen on: phone not reachable: " + e.Message); }
            // Unreachable (cable pulled): leave the record; the next connection repairs it.
            int? put = lease.Release(serial, current ?? -1, out bool lastOut);
            if (current == null) return;
            if (put is int v)
            {
                await WriteAsync(serial, v, ct).ConfigureAwait(false);
                log(lastOut ? $"keep screen on: put {ScreenOnLease.Setting} back to {v}" : "keep screen on: another holder still needs it; put it back on");
            }
            if (lastOut) lease.Clear(serial);
        }
    }

    /// <summary>scrcpy's clean-up runs on the phone right after the server ends; wait until the value changed.</summary>
    private async Task WaitForCleanupAsync(string serial, CancellationToken ct)
    {
        var until = DateTime.UtcNow + CleanupWait;
        while (DateTime.UtcNow < until)
        {
            int? now = await ReadAsync(serial, ct).ConfigureAwait(false);
            if (now != ScreenOnLease.StayOnValue) return;
            await Task.Delay(CleanupPoll, ct).ConfigureAwait(false);
        }
    }

    private async Task<int?> ReadAsync(string serial, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(CommandTimeout);
        return ScreenOnLease.Parse(await shell(serial, "settings get global " + ScreenOnLease.Setting, cts.Token).ConfigureAwait(false));
    }

    private async Task WriteAsync(string serial, int value, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(CommandTimeout);
        await shell(serial, $"settings put global {ScreenOnLease.Setting} {value}", cts.Token).ConfigureAwait(false);
    }
}
