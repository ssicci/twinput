using System.Diagnostics;
using System.Text;

namespace Twinput.Mcp;

/// <summary>Thrown for conditions the model should see as a plain error message (no device, several devices, ...).</summary>
internal sealed class PhoneException(string message) : Exception(message);

/// <summary>Runs adb.exe. Finds a single authorized device and pins every command to it with -s.</summary>
internal sealed class Adb
{
    public string AdbPath { get; }
    private string? _serial;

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
    public static string? LocateScrcpyServer()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string p = Path.Combine(d.FullName, "tools", "scrcpy-server");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>
    /// The device to use: ANDROID_SERIAL if set (adb's own variable), otherwise the only authorized device.
    /// Re-checked when the remembered device is gone.
    /// </summary>
    public async Task<string> SerialAsync(CancellationToken ct)
    {
        var (code, output) = await RunRawAsync(["devices"], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        if (code != 0) throw new PhoneException("adb failed: " + output.Trim());
        var (ready, other) = PhoneParsers.ParseDevices(output);
        if (Environment.GetEnvironmentVariable("ANDROID_SERIAL") is { Length: > 0 } pinned)
        {
            if (!ready.Contains(pinned)) throw new PhoneException("The phone named by ANDROID_SERIAL is not connected and authorized.");
            return _serial = pinned;
        }
        if (_serial != null && ready.Contains(_serial)) return _serial;
        if (ready.Count == 1) return _serial = ready[0];
        if (ready.Count > 1)
            throw new PhoneException($"{ready.Count} phones are connected. Unplug the others, or set ANDROID_SERIAL for this MCP server.");
        if (other.Contains("unauthorized"))
            throw new PhoneException("The phone is connected but USB debugging is not authorized yet. Ask the user to allow it on the phone.");
        if (other.Count > 0)
            throw new PhoneException($"The phone is connected but its adb state is '{other[0]}'.");
        throw new PhoneException("No phone found. Ask the user to connect the phone by USB with USB debugging on.");
    }

    /// <summary>adb -s serial args… as text.</summary>
    public async Task<string> RunAsync(IEnumerable<string> args, CancellationToken ct, double timeoutSeconds = 20)
    {
        string serial = await SerialAsync(ct).ConfigureAwait(false);
        var (code, output) = await RunRawAsync(["-s", serial, .. args], TimeSpan.FromSeconds(timeoutSeconds), ct).ConfigureAwait(false);
        if (code != 0 && output.Contains("error:", StringComparison.Ordinal))
            throw new PhoneException("adb error: " + output.Trim());
        return output;
    }

    /// <summary>adb -s serial shell "command" as text.</summary>
    public Task<string> ShellAsync(string command, CancellationToken ct, double timeoutSeconds = 20)
        => RunAsync(["shell", command], ct, timeoutSeconds);

    /// <summary>adb -s serial exec-out args… as raw bytes (screencap).</summary>
    public async Task<byte[]> ExecOutBytesAsync(string command, CancellationToken ct, double timeoutSeconds = 20)
    {
        string serial = await SerialAsync(ct).ConfigureAwait(false);
        var psi = NewStartInfo(["-s", serial, "exec-out", command]);
        using var p = Process.Start(psi) ?? throw new PhoneException("could not start adb");
        using var ms = new MemoryStream();
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            await p.StandardOutput.BaseStream.CopyToAsync(ms, timeout.Token).ConfigureAwait(false);
            await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKill(p);
            throw new PhoneException($"adb {command} timed out");
        }
        if (p.ExitCode != 0) throw new PhoneException($"adb {command} failed: {(await stderr.ConfigureAwait(false)).Trim()}");
        return ms.ToArray();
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

    public async Task<(int Code, string Output)> RunRawAsync(IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        using var p = Process.Start(NewStartInfo(args)) ?? throw new PhoneException("could not start adb at " + AdbPath);
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKill(p);
            throw new PhoneException($"adb {string.Join(' ', args.Take(4))} timed out after {timeout.TotalSeconds:F0} s");
        }
        return (p.ExitCode, await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false));
    }

    private ProcessStartInfo NewStartInfo(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(AdbPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    public static void TryKill(Process? p)
    {
        try { if (p is { HasExited: false }) p.Kill(entireProcessTree: true); } catch { /* already gone */ }
    }
}
