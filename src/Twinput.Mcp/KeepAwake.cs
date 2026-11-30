using System.Globalization;
using System.Text.Json;

namespace Twinput.Mcp;

/// <summary>
/// Keeps the phone screen from timing out while the AI works, and for <see cref="Linger"/> after the last tool call,
/// so the phone does not lock in the middle of a task (seen in a scenario test).
///
/// How: a small scrcpy-server instance with <c>stay_awake=true</c> (no video, no input devices). scrcpy sets the global
/// setting <c>stay_on_while_plugged_in</c> and its own clean-up process on the phone restores the previous value when
/// the server ends, for whatever reason (stopped here, PC process killed, cable pulled). As a second line, the value
/// from before is also written to a small file on the PC; if it is still there at the next start (for example the
/// phone rebooted while the setting was on), it is put back then. The user's setting is never changed for good.
/// </summary>
internal sealed class KeepAwake(Adb adb, string serverPath, Action<string> log) : IAsyncDisposable
{
    public static readonly TimeSpan Linger = TimeSpan.FromMinutes(2);

    /// <summary>The value scrcpy sets: plugged in to AC, USB or wireless.</summary>
    public const int ScrcpyStayOnValue = 7;

    private static readonly string StateFile = Path.Combine(
        Environment.GetEnvironmentVariable("TWINPUT_MCP_STATE_DIR") is { Length: > 0 } dir
            ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Twinput.Mcp"),
        "mcp-stay-awake.json");

    private readonly object _lock = new();
    private ScrcpyChannel? _channel;
    private Timer? _timer;
    private bool _recovered;

    internal sealed record Saved(string Serial, int Value);

    /// <summary>Called at the start of every tool call: (re)start keeping awake and move the stop time out.</summary>
    public void Touch()
    {
        lock (_lock)
        {
            _timer ??= new Timer(_ => _ = StopAsync("idle"), null, Timeout.Infinite, Timeout.Infinite);
            _timer.Change(Linger, Timeout.InfiniteTimeSpan);
            if (_channel is { IsReady: true }) return;
            _channel ??= new ScrcpyChannel(adb, serverPath, log, null, stayAwake: true);
        }
        _ = Budget.Unbudgeted(StartAsync);
    }

    private async Task StartAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string serial = await adb.SerialAsync(cts.Token).ConfigureAwait(false);
            if (!_recovered) { await RecoverAsync(serial, cts.Token).ConfigureAwait(false); _recovered = true; }
            if (_channel is { IsReady: true } || _channel == null) return;
            if (Read() is not { } saved || saved.Serial != serial)
            {
                string before = await adb.ShellAsync("settings get global stay_on_while_plugged_in", cts.Token, 3, "read screen-timeout setting").ConfigureAwait(false);
                if (int.TryParse(before.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                    Write(new Saved(serial, value));
            }
            await _channel.StartInBackground().ConfigureAwait(false);
        }
        catch (Exception e) { log("keep-awake could not start: " + e.Message); }
    }

    /// <summary>
    /// Leftover from an earlier run that did not end cleanly: if the phone still has scrcpy's value, put the saved one
    /// back. If the value is something else, the user (or scrcpy's own clean-up) has already set it; leave it alone.
    /// </summary>
    private async Task RecoverAsync(string serial, CancellationToken ct)
    {
        if (Read() is not { } saved || saved.Serial != serial) return;
        string now = await adb.ShellAsync("settings get global stay_on_while_plugged_in", ct, 3, "read screen-timeout setting").ConfigureAwait(false);
        if (ShouldRestore(saved.Value, now))
        {
            await adb.ShellAsync($"settings put global stay_on_while_plugged_in {saved.Value}", ct, 3, "restore screen-timeout setting").ConfigureAwait(false);
            log($"restored stay_on_while_plugged_in to {saved.Value} (left over from an earlier run)");
        }
        Delete();
    }

    /// <summary>Restore only when the phone still holds what scrcpy set and it differs from the saved value.</summary>
    internal static bool ShouldRestore(int saved, string current)
        => int.TryParse(current.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int now)
           && now == ScrcpyStayOnValue && saved != ScrcpyStayOnValue;

    public async Task StopAsync(string why)
    {
        ScrcpyChannel? channel;
        lock (_lock) { channel = _channel; _channel = null; _timer?.Change(Timeout.Infinite, Timeout.Infinite); }
        if (channel == null) return;
        await channel.DisposeAsync().ConfigureAwait(false); // the server ends; scrcpy's clean-up restores the setting
        try
        {
            if (Read() is { } saved)
            {
                await Task.Delay(1500).ConfigureAwait(false); // give the phone-side clean-up time to run
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                string now = await adb.ShellAsync("settings get global stay_on_while_plugged_in", cts.Token, 3, "read screen-timeout setting").ConfigureAwait(false);
                if (ShouldRestore(saved.Value, now))
                    await adb.ShellAsync($"settings put global stay_on_while_plugged_in {saved.Value}", cts.Token, 3, "restore screen-timeout setting").ConfigureAwait(false);
                Delete();
            }
        }
        catch (Exception e) { log($"keep-awake stop ({why}): could not verify the setting, the saved value stays for the next start: {e.Message}"); }
        log($"keep-awake stopped ({why})");
    }

    private static Saved? Read()
    {
        try { return File.Exists(StateFile) ? JsonSerializer.Deserialize<Saved>(File.ReadAllText(StateFile)) : null; }
        catch { return null; }
    }

    private static void Write(Saved s)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!); File.WriteAllText(StateFile, JsonSerializer.Serialize(s)); }
        catch { /* the phone-side clean-up still restores */ }
    }

    private static void Delete()
    {
        try { File.Delete(StateFile); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync("server stopping").ConfigureAwait(false);
        _timer?.Dispose();
    }
}
