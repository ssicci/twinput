using System.Diagnostics;
using System.Text;

namespace Twinput.Phone.Adb;

/// <summary>adb.exe 실행 도우미.</summary>
internal sealed class AdbRunner(string adbPath, Action<string> log)
{
    public string AdbPath { get; } = adbPath;

    private int _running;
    private readonly HashSet<Process> _long = [];

    /// <summary>True once an adb command ran since the last <see cref="ClearUsed"/> (the adb server may be ours).</summary>
    public bool Used { get; private set; }

    public void ClearUsed() => Used = false;

    /// <summary>No adb command running and no long-running adb process alive.</summary>
    public bool Idle
    {
        get
        {
            if (Volatile.Read(ref _running) > 0) return false;
            lock (_long) { _long.RemoveWhere(p => { try { return p.HasExited; } catch { return true; } }); return _long.Count == 0; }
        }
    }

    public async Task<(int Code, string Output)> RunAsync(IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        Used = true;
        Interlocked.Increment(ref _running);
        try { return await RunCoreAsync(args, timeout, ct).ConfigureAwait(false); }
        finally { Interlocked.Decrement(ref _running); }
    }

    private async Task<(int Code, string Output)> RunCoreAsync(IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        using var p = new Process { StartInfo = CreateStartInfo(args) };
        p.Start();
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await p.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(p);
            throw new TimeoutException($"adb {string.Join(' ', args)} 시간 초과");
        }
        string output = await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false);
        return (p.ExitCode, output);
    }

    /// <summary>오래 도는 adb 프로세스 (서버, 화면 감시). 출력 줄마다 onLine 호출.</summary>
    public Process StartLong(IEnumerable<string> args, Action<string> onLine)
    {
        var p = new Process { StartInfo = CreateStartInfo(args), EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) onLine(e.Data); };
        Used = true;
        p.Start();
        lock (_long) _long.Add(p);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    public static void TryKill(Process? p)
    {
        if (p == null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* 이미 종료 */ }
    }

    internal ProcessStartInfo CreateStartInfo(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(AdbPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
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

    public void Log(string message) => log(message);
}
