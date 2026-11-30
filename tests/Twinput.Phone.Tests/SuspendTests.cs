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

    private int CallCount() => File.Exists(Calls) ? File.ReadAllLines(Calls).Length : 0;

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
