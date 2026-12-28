using System.Diagnostics;
using ModelContextProtocol.Protocol;

namespace Twinput.Mcp.Tests;

/// <summary>
/// Regression tests for "tool calls hang": with a long-press menu open, `uiautomator dump` waited about 11 s for an
/// idle screen (twice, with a retry), so one call took over 20 s. A fake adb.exe (a batch file) answers the phone-state
/// query instantly but hangs 30 s on `uiautomator dump`, exactly where the real phone hung. Every tool must still
/// answer within the 5 s budget, say what timed out, and leave no adb process behind.
/// These tests change process environment variables, so they live in one class (xUnit runs a class sequentially).
/// </summary>
public sealed class TimeLimitTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-mcp-fake-" + Guid.NewGuid().ToString("N")[..8]);

    // %3 is the adb command after "-s <serial>", %4 its quoted argument.
    private const string FakeAdb = """
        @echo off
        if "%~1"=="devices" (
          echo List of devices attached
          echo FAKE0001	device
          exit /b 0
        )
        if "%~1"=="kill-server" exit /b 0
        if "%~3"=="exec-out" goto execout
        if "%~3"=="shell" goto shell
        exit /b 0
        :execout
        echo %4 | findstr /c:"holdpipe" >nul && (start "" /b ping -n 20 127.0.0.1 & exit /b 0)
        echo %4 | findstr /c:"uiautomator" >nul && (ping -n 30 127.0.0.1 >nul & exit /b 0)
        echo not a png
        exit /b 0
        :shell
        echo %4>>"%~dp0shell.log"
        echo %4 | findstr /c:"pkill" >nul && exit /b 0
        echo   mWakefulness=Awake
        echo     mCurrentOrientation=0
        echo       Viewport INTERNAL: displayId=0, uniqueId=local:1, port=1, orientation=0, logicalFrame=[0, 0, 1080, 2400], isActive=[1]
        echo Display #0 activities:
        echo     topResumedActivity=ActivityRecord{1 u0 com.example/.Main t5}
        echo   mTopFocusedDisplayId=0
        if defined FAKE_LOCKED (echo     isKeyguardShowing=true) else (echo     isKeyguardShowing=false)
        if defined FAKE_SECURE (echo  User 0: trustState=UNTRUSTED, trustManaged=1, deviceLocked=1& echo     CredentialType: PIN)
        exit /b 0
        """;

    public TimeLimitTests()
    {
        Directory.CreateDirectory(_dir);
        string adb = Path.Combine(_dir, "adb.cmd");
        File.WriteAllText(adb, FakeAdb.Replace("\n", "\r\n"));
        string config = Path.Combine(_dir, "twinput-mcp.json");
        File.WriteAllText(config, """{ "defaultDisplay": "main" }""");
        Environment.SetEnvironmentVariable("TWINPUT_ADB", adb);
        Environment.SetEnvironmentVariable("TWINPUT_MCP_CONFIG", config);
        Environment.SetEnvironmentVariable("TWINPUT_MCP_STATE_DIR", _dir); // keep-awake file and call log stay in the temp folder
        Environment.SetEnvironmentVariable("FAKE_LOCKED", null);
        Environment.SetEnvironmentVariable("FAKE_SECURE", null);
        Environment.SetEnvironmentVariable("TWINPUT_MCP_NO_WARMUP", "1");
        Environment.SetEnvironmentVariable("TWINPUT_MCP_NO_FRAMES", "1"); // the fake phone has no screen stream
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("TWINPUT_ADB", null);
        Environment.SetEnvironmentVariable("TWINPUT_MCP_CONFIG", null);
        Environment.SetEnvironmentVariable("TWINPUT_MCP_STATE_DIR", null);
        Environment.SetEnvironmentVariable("FAKE_LOCKED", null);
        Environment.SetEnvironmentVariable("FAKE_SECURE", null);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static string Text(CallToolResult r) => string.Concat(r.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static async Task<(CallToolResult Result, TimeSpan Took)> Timed(Func<Task<CallToolResult>> call)
    {
        var sw = Stopwatch.StartNew();
        var r = await call();
        return (r, sw.Elapsed);
    }

    [Fact]
    public async Task Screen_answers_within_budget_when_uiautomator_hangs()
    {
        await using var phone = new PhoneSession();
        var tools = new PhoneTools(phone);
        var (r, took) = await Timed(() => tools.PhoneScreen(display: "main", image: false));
        Assert.True(took < TimeSpan.FromSeconds(5.5), $"took {took.TotalSeconds:F1} s");
        Assert.NotEqual(true, r.IsError);
        Assert.Contains("element list timed out", Text(r));
        Assert.Contains("Foreground app: com.example", Text(r)); // what it had by then
    }

    [Fact]
    public async Task Action_after_hang_answers_within_budget_too()
    {
        await using var phone = new PhoneSession();
        var tools = new PhoneTools(phone);
        var (first, took1) = await Timed(() => tools.PhoneTap(x: 100, y: 100, display: "main"));
        var (second, took2) = await Timed(() => tools.PhoneScreen(display: "main", image: false));
        Assert.True(took1 < TimeSpan.FromSeconds(5.5), $"tap took {took1.TotalSeconds:F1} s");
        Assert.True(took2 < TimeSpan.FromSeconds(5.5), $"screen after tap took {took2.TotalSeconds:F1} s");
        Assert.Contains("Tapped", Text(first));
        Assert.Contains("timed out", Text(second));
    }

    [Fact]
    public async Task Lock_screen_is_swiped_away_first_and_a_remaining_one_is_stated_as_a_fact()
    {
        // The fake phone keeps its lock screen after the swipe (as with a PIN): nothing is typed, the action is not
        // done, and the result states it plainly without telling anyone to unlock.
        Environment.SetEnvironmentVariable("FAKE_LOCKED", "1");
        await using var phone = new PhoneSession();
        var tools = new PhoneTools(phone);
        var r = await tools.PhoneOpenSettings("battery", display: "main");
        Assert.True(r.IsError);
        Assert.Contains("lock screen is still showing after a swipe, so the action was not done", Text(r));
        Assert.DoesNotContain("unlock", Text(r));
        var wake = await tools.PhoneKey("wake", display: "main"); // phone-wide keys act as they are
        Assert.Contains("Pressed wake", Text(wake));
    }

    [Fact]
    public async Task Lock_screen_that_needs_a_PIN_is_not_touched_at_all()
    {
        // deviceLocked=1: a swipe would only raise the PIN pad, and the press could land on one of its keys. So no
        // swipe, no tap, no key: the action is not done and the result names what the lock screen asks for.
        Environment.SetEnvironmentVariable("FAKE_LOCKED", "1");
        Environment.SetEnvironmentVariable("FAKE_SECURE", "1");
        await using var phone = new PhoneSession();
        var tools = new PhoneTools(phone);
        var tap = await tools.PhoneTap(x: 540, y: 1800, display: "main");
        var type = await tools.PhoneType("1234", display: "main");
        foreach (var r in new[] { tap, type })
        {
            Assert.True(r.IsError);
            Assert.Contains("The lock screen asks for a PIN, so the action was not done", Text(r));
        }
        string log = File.ReadAllText(Path.Combine(_dir, "shell.log"));
        Assert.DoesNotContain("swipe", log);
        Assert.DoesNotContain("input tap", log);
        Assert.DoesNotContain("input text", log);
        Assert.DoesNotContain("keyevent", log);
    }

    [Fact]
    public async Task Do_runs_the_steps_in_one_call_and_says_what_was_done()
    {
        await using var phone = new PhoneSession();
        var tools = new PhoneTools(phone);
        var (r, took) = await Timed(() => tools.PhoneDo(["wait 100", "back", "key enter"], display: "main"));
        Assert.True(took < TimeSpan.FromSeconds(5.5), $"took {took.TotalSeconds:F1} s");
        Assert.NotEqual(true, r.IsError);
        Assert.Contains("Done: 1. Waited 100 ms. 2. Pressed back. 3. Pressed enter.", Text(r));
        string log = File.ReadAllText(Path.Combine(_dir, "shell.log"));
        Assert.True(log.IndexOf("KEYCODE_BACK", StringComparison.Ordinal) < log.IndexOf("KEYCODE_ENTER", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Do_checks_every_step_before_running_any()
    {
        await using var phone = new PhoneSession();
        var tools = new PhoneTools(phone);
        var r = await tools.PhoneDo(["back", "launch rockets"], display: "main");
        Assert.True(r.IsError);
        Assert.Contains("Step 2 (\"launch rockets\")", Text(r));
        Assert.False(File.Exists(Path.Combine(_dir, "shell.log")) && File.ReadAllText(Path.Combine(_dir, "shell.log")).Contains("KEYCODE_BACK"));
    }

    [Fact]
    public async Task Do_stops_at_a_failing_step_and_names_the_ones_not_done()
    {
        // The fake phone has no element list, so finding text fails; the step after it must not run.
        await using var phone = new PhoneSession();
        var tools = new PhoneTools(phone);
        var r = await tools.PhoneDo(["back", "tap text:Nowhere", "key enter"], display: "main");
        Assert.Contains("Done: 1. Pressed back.", Text(r));
        Assert.Contains("Stopped at step 2 (\"tap text:Nowhere\")", Text(r));
        Assert.Contains("Steps 2-3 were not done.", Text(r));
        Assert.DoesNotContain("KEYCODE_ENTER", File.ReadAllText(Path.Combine(_dir, "shell.log")));
    }

    [Fact]
    public async Task Hanging_adb_call_is_killed_at_its_limit()
    {
        var adb = new Adb(Path.Combine(_dir, "adb.cmd"));
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<StepTimeoutException>(() =>
            adb.RunAsync(["exec-out", "uiautomator dump /dev/tty"], default, 1, "uiautomator dump"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed.TotalSeconds:F1} s");
    }

    /// <summary>
    /// adb exits but something it started keeps the output pipe open (as adb's own server can). The call must still
    /// end at its limit instead of waiting for the pipe to close (here ~20 s).
    /// </summary>
    [Fact]
    public async Task Output_pipe_held_open_after_exit_still_ends_at_the_limit()
    {
        var adb = new Adb(Path.Combine(_dir, "adb.cmd"));
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<StepTimeoutException>(() => adb.RunAsync(["exec-out", "holdpipe"], default, 1, "held pipe"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed.TotalSeconds:F1} s");
    }

    [Fact]
    public async Task Calls_after_a_hang_are_not_queued_behind_it()
    {
        await using var phone = new PhoneSession();
        var tools = new PhoneTools(phone);
        var first = tools.PhoneScreen(display: "main", image: false);   // hits the 30 s uiautomator hang
        await Task.Delay(300);
        var (second, took) = await Timed(() => tools.PhoneStatus());   // must not wait 30 s for the first
        Assert.True(took < TimeSpan.FromSeconds(5.5), $"status took {took.TotalSeconds:F1} s");
        var r1 = await first;
        Assert.NotNull(r1);
        Assert.NotNull(second);
    }

    [Fact]
    public void Budget_caps_steps_and_runs_out()
    {
        using var b = Budget.Start(TimeSpan.FromMilliseconds(300), default);
        Assert.True(Budget.Cap(TimeSpan.FromSeconds(10)) <= TimeSpan.FromMilliseconds(300));
        Assert.Equal(TimeSpan.Zero, Budget.Cap(TimeSpan.FromSeconds(1), reserve: TimeSpan.FromSeconds(1)));
        Thread.Sleep(350);
        Assert.False(Budget.Has(TimeSpan.FromMilliseconds(1)));
        Assert.True(b.Token.IsCancellationRequested);
    }
}
