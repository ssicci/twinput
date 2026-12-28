using System.Diagnostics;
using System.Text;

namespace Twinput.Mcp;

/// <summary>Thrown for conditions the model should see as a plain error message (no device, several devices, ...).</summary>
internal class PhoneException(string message) : Exception(message);

/// <summary>
/// Runs adb.exe. Finds a single authorized device and pins every command to it with -s.
/// Every call has a hard time limit that also covers reading the output, and is further capped by the tool budget
/// (<see cref="Budget"/>). When the limit or the caller's cancellation hits, the adb process tree is killed.
/// </summary>
internal sealed class Adb
{
    public string AdbPath { get; }
    private string? _serial;
    private DateTime _serialCheckedUtc;

    /// <summary>How long a confirmed device is trusted before `adb devices` runs again.</summary>
    public static readonly TimeSpan SerialCacheTime = TimeSpan.FromSeconds(10);

    public static readonly bool Trace = Environment.GetEnvironmentVariable("TWINPUT_MCP_TRACE") == "1";

    public Adb(string adbPath) => AdbPath = adbPath;

    /// <summary>
    /// adb.exe next to the exe (tools\platform-tools), then the repository's tools folder above it, then
    /// TWINPUT_ADB, then "adb" on PATH.
    /// </summary>
    public static string Locate()
    {
        if (Environment.GetEnvironmentVariable("TWINPUT_ADB") is { Length: > 0 } env && File.Exists(env)) return env;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string p = Path.Combine(d.FullName, "tools", "platform-tools", "adb.exe");
            if (File.Exists(p)) return p;
        }
        return "adb";
    }

    /// <summary>Same search for tools\scrcpy-server.</summary>
    public static string? LocateScrcpyServer() => LocateTool("scrcpy-server");

    /// <summary>A file in tools\ next to the exe or in a parent folder (the repository when run from bin\).</summary>
    public static string? LocateTool(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string p = Path.Combine(d.FullName, "tools", name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>Forget the device so the next call runs `adb devices` again (after an adb error).</summary>
    public void Invalidate() => _serial = null;

    /// <summary>
    /// The device to use: ANDROID_SERIAL if set (adb's own variable), otherwise the only authorized device.
    /// The answer is reused for <see cref="SerialCacheTime"/>; a failing command clears it.
    /// </summary>
    public async Task<string> SerialAsync(CancellationToken ct)
    {
        if (_serial != null && DateTime.UtcNow - _serialCheckedUtc < SerialCacheTime) return _serial;
        var (code, output) = await RunRawAsync(["devices"], TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        if (code != 0) throw new PhoneException("adb failed: " + output.Trim());
        var (ready, other) = PhoneParsers.ParseDevices(output);
        string serial;
        if (Environment.GetEnvironmentVariable("ANDROID_SERIAL") is { Length: > 0 } pinned)
        {
            if (!ready.Contains(pinned)) throw new PhoneException("The phone named by ANDROID_SERIAL is not connected and authorized.");
            serial = pinned;
        }
        else if (_serial != null && ready.Contains(_serial)) serial = _serial;
        else if (ready.Count == 1) serial = ready[0];
        else if (ready.Count > 1)
            throw new PhoneException($"{ready.Count} phones are connected. Unplug the others, or set ANDROID_SERIAL for this MCP server.");
        else if (other.Contains("unauthorized"))
            throw new PhoneException("The phone is connected but USB debugging is not authorized yet. Ask the user to allow it on the phone.");
        else if (other.Count > 0)
            throw new PhoneException($"The phone is connected but its adb state is '{other[0]}'.");
        else
            throw new PhoneException("No phone found. Ask the user to connect the phone by USB with USB debugging on.");
        _serialCheckedUtc = DateTime.UtcNow;
        return _serial = serial;
    }

    /// <summary>adb -s serial args… as text.</summary>
    public async Task<string> RunAsync(IEnumerable<string> args, CancellationToken ct, double timeoutSeconds = 5, string? step = null)
    {
        string serial = await SerialAsync(ct).ConfigureAwait(false);
        var list = args.ToList();
        var (code, output) = await RunRawAsync(["-s", serial, .. list], TimeSpan.FromSeconds(timeoutSeconds), ct, step).ConfigureAwait(false);
        if (code != 0 && output.Contains("error:", StringComparison.Ordinal))
        {
            Invalidate();
            throw new PhoneException("adb error: " + output.Trim());
        }
        return output;
    }

    /// <summary>adb -s serial shell "command" as text.</summary>
    public Task<string> ShellAsync(string command, CancellationToken ct, double timeoutSeconds = 5, string? step = null)
        => RunAsync(["shell", command], ct, timeoutSeconds, step);

    /// <summary>adb -s serial exec-out command as raw bytes (screencap).</summary>
    public async Task<byte[]> ExecOutBytesAsync(string command, CancellationToken ct, double timeoutSeconds = 5, string? step = null)
    {
        string serial = await SerialAsync(ct).ConfigureAwait(false);
        var (code, stdout, stderr) = await ExecAsync(["-s", serial, "exec-out", command], TimeSpan.FromSeconds(timeoutSeconds), ct, step ?? command).ConfigureAwait(false);
        if (code != 0) throw new PhoneException($"adb {command} failed: {stderr.Trim()}");
        return stdout;
    }

    /// <summary>Starts a long-running adb command (the scrcpy server). Output lines go to <paramref name="onLine"/>.</summary>
    public async Task<Process> StartLongAsync(IEnumerable<string> args, Action<string> onLine, CancellationToken ct)
    {
        string serial = await SerialAsync(ct).ConfigureAwait(false);
        var p = Process.Start(NewStartInfo(["-s", serial, .. args])) ?? throw new PhoneException("could not start adb");
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    /// <summary>
    /// Starts a long-running adb command whose stdout is binary (the screen frame stream): read
    /// <c>StandardOutput.BaseStream</c>. Error lines go to <paramref name="onError"/>.
    /// </summary>
    public async Task<Process> StartStreamAsync(IEnumerable<string> args, Action<string> onError, CancellationToken ct)
    {
        string serial = await SerialAsync(ct).ConfigureAwait(false);
        var p = Process.Start(NewStartInfo(["-s", serial, .. args])) ?? throw new PhoneException("could not start adb");
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onError(e.Data); };
        p.BeginErrorReadLine();
        return p;
    }

    /// <summary>adb args… → exit code and stdout+stderr text.</summary>
    public async Task<(int Code, string Output)> RunRawAsync(IEnumerable<string> args, TimeSpan timeout, CancellationToken ct, string? step = null)
    {
        var list = args.ToList();
        string name = step ?? string.Join(' ', list.Count > 2 && list[0] == "-s" ? list.Skip(2) : list); // no serial in logs
        var (code, stdout, stderr) = await ExecAsync(list, timeout, ct, name).ConfigureAwait(false);
        return (code, Encoding.UTF8.GetString(stdout) + stderr);
    }

    /// <summary>
    /// The one place adb runs. The time limit is the smaller of <paramref name="timeout"/> and the tool budget, and it
    /// covers starting, reading all output and exiting (adb can leave its output open, e.g. when it starts its server).
    /// On expiry the process tree is killed and <see cref="StepTimeoutException"/> is thrown.
    /// </summary>
    private async Task<(int Code, byte[] Stdout, string Stderr)> ExecAsync(List<string> args, TimeSpan timeout, CancellationToken ct, string step)
    {
        var limit = Budget.Cap(timeout);
        if (limit < TimeSpan.FromMilliseconds(50)) throw new StepTimeoutException(step, TimeSpan.Zero);
        var sw = Stopwatch.StartNew();
        using var p = Process.Start(NewStartInfo(args)) ?? throw new PhoneException("could not start adb at " + AdbPath);
        var token = Budget.Link(ct, out var owned);
        using var ownedCts = owned;
        // The limit is enforced by racing a timer, not only by cancelling the reads: if anything keeps the output pipe
        // open (a process adb started), the call still ends on time, and the process tree is killed.
        var ms = new MemoryStream();
        var stdoutTask = p.StandardOutput.BaseStream.CopyToAsync(ms);
        var stderrTask = p.StandardError.ReadToEndAsync();
        var all = Task.WhenAll(stdoutTask, stderrTask, p.WaitForExitAsync());
        var timer = Task.Delay(limit, token);
        try
        {
            if (await Task.WhenAny(all, timer).ConfigureAwait(false) == all)
            {
                await all.ConfigureAwait(false);
                return (p.ExitCode, ms.ToArray(), await stderrTask.ConfigureAwait(false));
            }
            TryKill(p);
            _ = all.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            throw new StepTimeoutException(step, limit);
        }
        catch (Exception e) when (e is not StepTimeoutException and not OperationCanceledException)
        {
            TryKill(p);
            throw new PhoneException($"adb {step} failed: {e.Message}");
        }
        finally
        {
            if (Trace) Console.Error.WriteLine($"[trace] {sw.ElapsedMilliseconds,6} ms  {step}");
        }
    }

    internal ProcessStartInfo NewStartInfo(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(AdbPath)
        {
            // Never let adb inherit this server's stdin: it is the MCP client's JSON-RPC channel. `adb shell` forwards
            // whatever it reads from stdin to the phone, so the long-running scrcpy shells (AI display, keep-awake)
            // swallowed the client's next requests: the server then waited forever for input that had already been
            // taken (seen as a call that never answered), or read a half message and shut down.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // No mDNS: the adb server inherits the environment of the adb command that starts it, and with mDNS on it
        // opens network sockets to discover phones on the Wi-Fi (Windows then asks to allow adb through the firewall).
        // Twinput connects over USB only. ADB_MDNS=0 skips mDNS discovery in the server (adb client/main.cpp:
        // `if (mdns::is_enabled()) init_mdns_transport_discovery();`, client/mdns_utils.cpp: is_enabled() is false
        // only for "0"). The server keeps its default address, localhost:5037 (no -a).
        psi.Environment["ADB_MDNS"] = "0";
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    public static void TryKill(Process? p)
    {
        try { if (p is { HasExited: false }) p.Kill(entireProcessTree: true); } catch { /* already gone */ }
    }
}
