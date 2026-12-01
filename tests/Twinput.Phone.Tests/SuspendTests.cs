using Twinput.Contracts;
using Twinput.Phone.Diagnostics;

namespace Twinput.Phone.Tests;

/// <summary>AdbPhoneLink.Suspended with a fake adb that only records its calls and reports no device.</summary>
public sealed class SuspendTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-suspend-" + Guid.NewGuid().ToString("N"));
    private string Calls => Path.Combine(_dir, "calls.txt");

    public SuspendTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "adb.cmd"), "@echo %* >> \"%~dp0calls.txt\"\r\n@echo List of devices attached\r\n");
        File.WriteAllText(Path.Combine(_dir, "scrcpy-server"), "x");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private sealed class NoUsb : IUsbDeviceProbe
    {
        public IReadOnlyList<string> GetPresentUsbDeviceIds() => [];
    }

    private int CallCount() => CallLines().Length;

    /// <summary>The fake adb's call log. cmd.exe may be appending to it right now: share the file and retry.</summary>
    private string[] CallLines()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(Calls)) return [];
                using var f = new FileStream(Calls, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return new StreamReader(f).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
            catch (IOException) when (attempt < 50) { Thread.Sleep(20); }
        }
    }

    [Fact]
    public async Task Suspended_link_runs_no_adb_until_resumed()
    {
        var link = new AdbPhoneLink(Path.Combine(_dir, "adb.cmd"), Path.Combine(_dir, "scrcpy-server"),
            new AdbPhoneLinkOptions { PollInterval = TimeSpan.FromMilliseconds(50), KeepScreenOnStateFile = Path.Combine(_dir, "k.json") }, new NoUsb())
        { Suspended = true };
        await using var _ = link;
        await link.StartAsync(CancellationToken.None);
        link.KeepScreenOn = true;
        await Task.Delay(500);
        Assert.Equal(0, CallCount());
        Assert.Equal(PhoneLinkState.Disconnected, link.State);

        link.Suspended = false;
        await WaitUntil(() => CallCount() >= 2);
        Assert.Equal(PhoneLinkProblem.NoDevice, link.Diagnosis.Problem);

        link.Suspended = true;
        Assert.Equal(PhoneLinkProblem.None, link.Diagnosis.Problem);   // nothing to report while off
        await Task.Delay(300);
        int after = CallCount();
        await Task.Delay(500);
        Assert.Equal(after, CallCount());
    }

    private AdbPhoneLink NewLink(Func<IReadOnlyList<string?>> adbProcesses, bool mcpRunning = false)
        => new(Path.Combine(_dir, "adb.cmd"), Path.Combine(_dir, "scrcpy-server"),
            new AdbPhoneLinkOptions { PollInterval = TimeSpan.FromMilliseconds(50), KeepScreenOnStateFile = Path.Combine(_dir, "k.json") }, new NoUsb())
        { AdbProcessPaths = adbProcesses, OtherTwinputAdbUser = () => mcpRunning };

    private bool KillServerCalled() => CallLines().Any(l => l == "kill-server");

    [Fact]
    public async Task Turning_the_link_off_ends_the_adb_server_it_started()
    {
        var link = NewLink(() => [Path.Combine(_dir, "adb.cmd")]);
        await using var _ = link;
        await link.StartAsync(CancellationToken.None);
        await WaitUntil(() => CallCount() >= 1);
        link.Suspended = true;
        await WaitUntil(KillServerCalled);
        Assert.Equal("kill-server", CallLines()[^1]); // after every other command of ours
        int calls = CallCount();
        await Task.Delay(300);
        Assert.Equal(calls, CallCount());   // nothing restarts it while off
    }

    [Fact]
    public async Task Closing_the_app_ends_the_adb_server_it_started()
    {
        var link = NewLink(() => [Path.Combine(_dir, "adb.cmd")]);
        await link.StartAsync(CancellationToken.None);
        await WaitUntil(() => CallCount() >= 1);
        await link.DisposeAsync();
        Assert.True(KillServerCalled());
    }

    [Theory]
    [InlineData(false, true)]  // another adb (Android Studio, the AI phone tools' copy) on the PC
    [InlineData(true, false)]  // the AI phone tools are running and may use our server
    public async Task Adb_server_used_by_another_program_is_left_running(bool mcpRunning, bool foreignAdb)
    {
        var link = NewLink(() => foreignAdb ? [Path.Combine(_dir, "adb.cmd"), @"C:\Android\platform-tools\adb.exe"] : [Path.Combine(_dir, "adb.cmd")], mcpRunning);
        await link.StartAsync(CancellationToken.None);
        await WaitUntil(() => CallCount() >= 1);
        link.Suspended = true;
        await link.DisposeAsync();
        Assert.False(KillServerCalled());
    }

    [Fact]
    public async Task Link_that_never_ran_adb_does_not_end_a_server()
    {
        var link = NewLink(() => [Path.Combine(_dir, "adb.cmd")]);
        link.Suspended = true;
        await link.StartAsync(CancellationToken.None);
        await Task.Delay(200);
        await link.DisposeAsync();
        Assert.Equal(0, CallCount());
    }

    [Theory]
    [InlineData(new[] { @"C:\T\adb.exe" }, false, true)]
    [InlineData(new[] { @"c:\t\ADB.EXE", @"C:\T\adb.exe" }, false, true)]
    [InlineData(new[] { @"C:\T\adb.exe" }, true, false)]
    [InlineData(new[] { @"C:\T\adb.exe", @"C:\Other\adb.exe" }, false, false)]
    [InlineData(new string[0], false, false)]
    public void Server_is_ended_only_when_every_adb_is_ours(string[] paths, bool mcp, bool stop)
        => Assert.Equal(stop, AdbPhoneLink.ShouldStopServer(@"C:\T\adb.exe", paths, mcp));

    [Fact]
    public void Unreadable_adb_process_counts_as_another_program()
        => Assert.False(AdbPhoneLink.ShouldStopServer(@"C:\T\adb.exe", [@"C:\T\adb.exe", null], false));

    private static async Task WaitUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException();
            await Task.Delay(20);
        }
    }
}

public class AdbEnvironmentTests
{
    [Fact]
    public void Adb_runs_without_mdns()
    {
        // The adb server inherits this; with mDNS on it opens network sockets and Windows asks about the firewall.
        var psi = new Twinput.Phone.Adb.AdbRunner(@"C:\adb.exe", _ => { }).CreateStartInfo(["devices", "-l"]);
        Assert.Equal("0", psi.Environment["ADB_MDNS"]);
        Assert.DoesNotContain("-a", psi.ArgumentList); // the server stays on localhost
    }
}
