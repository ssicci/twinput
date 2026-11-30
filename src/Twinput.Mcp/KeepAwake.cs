using System.Text.Json;
using Twinput.Phone;

namespace Twinput.Mcp;

/// <summary>
/// Keeps the phone screen from timing out while the AI works, and for <see cref="Linger"/> after the last tool call,
/// so the phone does not lock in the middle of a task (seen in a scenario test).
///
/// How: a small scrcpy-server instance with <c>stay_awake=true</c> (no video, no input devices). scrcpy sets the global
/// setting <c>stay_on_while_plugged_in</c> and its own clean-up process on the phone restores the previous value when
/// the server ends, for whatever reason (stopped here, PC process killed, cable pulled). The tray app's "keep screen
/// on" option uses the same mechanism; both share <see cref="ScreenOnLease"/>'s record in the Twinput data folder, so
/// neither puts the user's value back while the other still keeps the screen on, and a value left on by a crash is
/// put back at the next start. The user's setting is never changed for good.
/// </summary>
internal sealed class KeepAwake : IAsyncDisposable
{
    public static readonly TimeSpan Linger = TimeSpan.FromMinutes(2);

    /// <summary>The value scrcpy sets: plugged in to AC, USB or wireless.</summary>
    public const int ScrcpyStayOnValue = ScreenOnLease.StayOnValue;

    private static readonly string? TestDir = Environment.GetEnvironmentVariable("TWINPUT_MCP_STATE_DIR") is { Length: > 0 } d ? d : null;

    /// <summary>The file earlier versions kept on their own (before the shared record); read once and removed.</summary>
    private static readonly string LegacyFile = Path.Combine(
        TestDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Twinput.Mcp"),
        "mcp-stay-awake.json");

    private readonly Adb _adb;
    private readonly string _serverPath;
    private readonly Action<string> _log;
    private readonly ScreenKeeper _keeper;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _lock = new();
    private Timer? _timer;
    private bool _legacyChecked;
    private Task? _starting;

    internal sealed record Saved(string Serial, int Value);

    public KeepAwake(Adb adb, string serverPath, Action<string> log)
    {
        _adb = adb;
        _serverPath = serverPath;
        _log = log;
        var lease = new ScreenOnLease(TestDir != null ? Path.Combine(TestDir, "keep-screen-on.json") : ScreenOnLease.DefaultFile, "mcp");
        _keeper = new ScreenKeeper(lease, ShellAsync, StartInstanceAsync, log);
    }

    /// <summary>Called at the start of every tool call: (re)start keeping awake and move the stop time out.</summary>
    public void Touch()
    {
        lock (_lock)
        {
            _timer ??= new Timer(_ => _ = StopAsync("idle"), null, Timeout.Infinite, Timeout.Infinite);
            _timer.Change(Linger, Timeout.InfiniteTimeSpan);
            if (_starting is { IsCompleted: false }) return;
            _starting = Budget.Unbudgeted(StartAsync);
        }
    }

    private async Task StartAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_keeper.Holding && !_keeper.Ended.IsCompleted) return;
            if (_keeper.Holding) await _keeper.ReleaseAsync("instance ended").ConfigureAwait(false);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            string serial = await _adb.SerialAsync(cts.Token).ConfigureAwait(false);
            if (!_legacyChecked) { await RecoverLegacyAsync(serial, cts.Token).ConfigureAwait(false); _legacyChecked = true; }
            await _keeper.HoldAsync(serial, cts.Token).ConfigureAwait(false);
        }
        catch (Exception e) { _log("keep-awake could not start: " + e.Message); }
        finally { _gate.Release(); }
    }

    /// <summary>A file from an earlier version: if the phone still has scrcpy's value, put the saved one back.</summary>
    private async Task RecoverLegacyAsync(string serial, CancellationToken ct)
    {
        Saved? saved;
        try { saved = File.Exists(LegacyFile) ? JsonSerializer.Deserialize<Saved>(File.ReadAllText(LegacyFile)) : null; }
        catch { saved = null; }
        if (saved != null && saved.Serial == serial)
        {
            string now = await _adb.ShellAsync("settings get global " + ScreenOnLease.Setting, ct, 3, "read screen-timeout setting").ConfigureAwait(false);
            if (ShouldRestore(saved.Value, now))
            {
                await _adb.ShellAsync($"settings put global {ScreenOnLease.Setting} {saved.Value}", ct, 3, "restore screen-timeout setting").ConfigureAwait(false);
                _log($"restored {ScreenOnLease.Setting} to {saved.Value} (left over from an earlier run)");
            }
        }
        try { File.Delete(LegacyFile); } catch { }
    }

    /// <summary>Restore only when the phone still holds what scrcpy set and it differs from the saved value.</summary>
    internal static bool ShouldRestore(int saved, string current)
        => ScreenOnLease.Parse(current) == ScrcpyStayOnValue && saved != ScrcpyStayOnValue;

    public async Task StopAsync(string why)
    {
        lock (_lock) _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await _keeper.ReleaseAsync(why).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<string> ShellAsync(string serial, string command, CancellationToken ct)
    {
        var (code, output) = await _adb.RunRawAsync(["-s", serial, "shell", command], TimeSpan.FromSeconds(5), ct, "screen-timeout setting").ConfigureAwait(false);
        return code == 0 ? output : "";
    }

    private async Task<IStayAwakeInstance> StartInstanceAsync(string serial, CancellationToken ct)
    {
        var channel = new ScrcpyChannel(_adb, _serverPath, _log, null, stayAwake: true);
        try { await channel.StartInBackground().WaitAsync(ct).ConfigureAwait(false); }
        catch { await channel.DisposeAsync().ConfigureAwait(false); throw; }
        return new Instance(channel);
    }

    private sealed class Instance(ScrcpyChannel channel) : IStayAwakeInstance
    {
        public Task Ended { get; } = Task.Run(async () => { while (channel.IsRunning) await Task.Delay(1000).ConfigureAwait(false); });
        public ValueTask StopAsync() => channel.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync("server stopping").ConfigureAwait(false);
        _timer?.Dispose();
    }
}
