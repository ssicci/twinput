using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Twinput.Phone;

/// <summary>
/// Shared record of who keeps the phone screen on, so the tray app (<c>AdbPhoneLink.KeepScreenOn</c>) and the MCP
/// server (<c>KeepAwake</c>) do not undo each other. Both keep the screen on with their own scrcpy-server instance
/// started with <c>stay_awake=true</c>, which sets the global setting <c>stay_on_while_plugged_in</c> to 7 and whose
/// phone-side clean-up puts back the value it found when the instance ends.
///
/// The problem it solves: the instance that started first saw the user's value (say 0) and restores it when it ends,
/// even while the other holder still wants the screen on; the second instance saw 7 and restores nothing. So:
/// - The user's value (<see cref="State.Original"/>) is recorded only when nobody else holds; later holders keep it.
/// - A holder that ends while others still hold puts 7 back after its clean-up ran.
/// - The last holder puts the user's value back (if the phone still shows 7) and the record is deleted.
/// - A record left behind by a crash or a cable pull, with no live holder, is repaired at the next connection.
///
/// This file is compiled into Twinput.Phone and, as a linked file, into Twinput.Mcp. Both use the same state file in
/// the Twinput data folder. Every operation holds an exclusive lock file, also across the adb calls of a release.
/// </summary>
internal sealed class ScreenOnLease
{
    /// <summary>The value scrcpy's stay_awake sets: stay on while plugged in to AC, USB or wireless.</summary>
    public const int StayOnValue = 7;

    public const string Setting = "stay_on_while_plugged_in";

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Twinput", "keep-screen-on.json");

    internal sealed record Holder(int Pid, long Started, string Name);

    internal sealed record State(string Serial, int Original, List<Holder> Holders);

    private readonly string _file;
    private readonly Holder _me;
    private readonly Func<Holder, bool> _isAlive;

    public ScreenOnLease(string file, string name, Holder? me = null, Func<Holder, bool>? isAlive = null)
    {
        _file = file;
        _me = me ?? new Holder(Environment.ProcessId, StartTicks(Environment.ProcessId) ?? 0, name);
        _isAlive = isAlive ?? IsAlive;
    }

    public string FilePath => _file;

    /// <summary>
    /// Takes the exclusive lock (between processes too) for one whole operation, adb calls included. Waits up to
    /// <paramref name="timeout"/>; throws TimeoutException after that.
    /// </summary>
    public async Task<IDisposable> LockAsync(TimeSpan timeout, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var until = DateTime.UtcNow + timeout;
        while (true)
        {
            try { return new FileStream(_file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) when (DateTime.UtcNow < until) { await Task.Delay(50, ct).ConfigureAwait(false); }
            catch (UnauthorizedAccessException) when (DateTime.UtcNow < until) { await Task.Delay(50, ct).ConfigureAwait(false); }
        }
    }

    /// <summary>
    /// Records this process as a holder, before its stay_awake instance starts. <paramref name="current"/> is the
    /// setting as read from the phone. Call with the lock held.
    /// </summary>
    public void Acquire(string serial, int current)
    {
        var s = Load(serial);
        var others = s?.Holders.Where(h => !Same(h) && _isAlive(h)).ToList() ?? [];
        // The user's value: keep the recorded one while someone holds, or when the phone still shows 7 (left on by a
        // holder that did not end cleanly). Otherwise the phone's current value is the user's.
        int original = s != null && (others.Count > 0 || current == StayOnValue) ? s.Original : current;
        others.Add(_me);
        Save(new State(serial, original, others));
    }

    /// <summary>
    /// Removes this process as a holder, after its stay_awake instance ended and its clean-up had time to run, and
    /// says which value to put on the phone (null: leave it). <paramref name="lastOut"/> is true when nobody holds
    /// any more; call <see cref="Clear"/> once the value is on the phone. Call with the lock held.
    /// </summary>
    public int? Release(string serial, int current, out bool lastOut)
    {
        var s = Load(serial);
        var others = s?.Holders.Where(h => !Same(h) && _isAlive(h)).ToList() ?? [];
        lastOut = others.Count == 0;
        if (s == null) return null; // nothing recorded: scrcpy's own clean-up is all there is
        Save(s with { Holders = others });
        if (!lastOut) return current == StayOnValue ? null : StayOnValue; // our clean-up undid another holder's "on"
        return current == StayOnValue && s.Original != StayOnValue ? s.Original : null;
    }

    /// <summary>
    /// At a connection while this process does not hold: a record with no live holder is a leftover (crash, cable
    /// pulled, phone rebooted). Returns the value to put back, or null. Call <see cref="Clear"/> afterwards.
    /// </summary>
    public int? Recover(string serial, int current, out bool leftover)
    {
        var s = Load(serial);
        leftover = s != null && !s.Holders.Any(h => !Same(h) && _isAlive(h));
        if (!leftover) return null;
        return current == StayOnValue && s!.Original != StayOnValue ? s.Original : null;
    }

    /// <summary>Deletes the record when nobody holds (after the user's value is back on the phone).</summary>
    public void Clear(string serial)
    {
        var s = Load(serial);
        if (s == null || !s.Holders.Any(h => !Same(h) && _isAlive(h))) TryDelete();
    }

    /// <summary>The record for this phone, or null. A record for another phone is dropped (one phone at a time).</summary>
    internal State? Load(string serial)
    {
        State? s;
        try { s = File.Exists(_file) ? JsonSerializer.Deserialize<State>(File.ReadAllText(_file)) : null; }
        catch { s = null; }
        return s != null && s.Serial == serial ? s with { Holders = s.Holders ?? [] } : null;
    }

    private void Save(State s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, JsonSerializer.Serialize(s));
    }

    private void TryDelete()
    {
        try { File.Delete(_file); } catch { /* retried at the next release */ }
    }

    private bool Same(Holder h) => h.Pid == _me.Pid && h.Name == _me.Name;

    /// <summary>The setting's value as printed by <c>settings get</c>, or null.</summary>
    public static int? Parse(string output)
        => int.TryParse(output.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    private static bool IsAlive(Holder h)
    {
        long? started = StartTicks(h.Pid);
        return started != null && (h.Started == 0 || started == 0 || started == h.Started); // 0: start time unknown
    }

    private static long? StartTicks(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            try { return p.StartTime.ToUniversalTime().Ticks; } catch { return 0; } // exists, start time not readable
        }
        catch { return null; } // no such process
    }
}
