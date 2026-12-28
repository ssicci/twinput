using System.Globalization;
using System.Text;

namespace Twinput.Mcp;

/// <summary>A tool result: text, plus an optional JPEG.</summary>
public sealed record PhoneResult(string Text, byte[]? Jpeg = null);

/// <summary>Where a tool acts: the hidden AI display or the user's main screen.</summary>
internal sealed record Target(bool Virtual, int DisplayId, string? CaptureId)
{
    /// <summary>`input` with the display flag when needed.</summary>
    public string Input => Virtual ? $"input -d {DisplayId} " : "input ";
}

/// <summary>What the last look at a display saw; taps by number and screenshot coordinates refer to it.</summary>
internal sealed record ScreenState(int DeviceWidth, int DeviceHeight, double Scale, List<UiNode> Items, string? Package);

/// <summary>
/// All phone operations behind the MCP tools (one instance per server process). Every public operation runs inside
/// the caller's 5-second <see cref="Budget"/>: each step is capped by what is left, and when a step runs out the
/// result carries what was gathered so far plus a note saying what timed out.
/// </summary>
public sealed partial class PhoneSession : IAsyncDisposable
{
    public McpConfig Config { get; }
    public string ConfigSource { get; }
    private readonly Adb _adb;
    private readonly string? _serverPath;
    private readonly string? _uiDumpPath = Environment.GetEnvironmentVariable("TWINPUT_MCP_NO_HELPER") == "1" ? null : Adb.LocateTool("twinput-uidump.jar");
    private readonly KeepAwake? _keepAwake;
    private readonly MainFrames _frames;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ScrcpyChannel? _virtual, _mainText;
    private string? _virtualCaptureId;
    private int? _virtualCaptureFor;
    private string _current;
    private readonly Dictionary<bool, ScreenState> _screens = [];
    private List<AppEntry>? _apps;
    private Task<List<AppEntry>>? _appsLoading;
    private Task? _uiautomatorCleanup;

    /// <summary>Time kept back at the end of a budget to put the answer together.</summary>
    private static readonly TimeSpan Reserve = TimeSpan.FromMilliseconds(150);

    public PhoneSession()
    {
        (Config, ConfigSource) = McpConfig.Load();
        _current = Config.DefaultDisplay.Equals("main", StringComparison.OrdinalIgnoreCase) ? "main" : "virtual";
        _adb = new Adb(Adb.Locate());
        _serverPath = Adb.LocateScrcpyServer();
        if (_serverPath != null) _keepAwake = new KeepAwake(_adb, _serverPath, Log);
        _frames = new MainFrames(_adb, Log);
        WarmInput();
        Log($"adb: {_adb.AdbPath}; scrcpy-server: {_serverPath ?? "not found (AI display and typing unavailable)"}; config: {ConfigSource}");
    }

    /// <summary>
    /// Starts the main screen's input channel in the background (its first start takes 2-3 s), so waking a dark
    /// screen and typing fit in a tool's 5 s. Failures (no phone yet) are only logged; the next use retries.
    /// </summary>
    private void WarmInput()
    {
        if (_serverPath == null || Environment.GetEnvironmentVariable("TWINPUT_MCP_NO_WARMUP") == "1") return;
        _mainText ??= new ScrcpyChannel(_adb, _serverPath, Log, null);
        _ = _mainText.StartInBackground().ContinueWith(t => Log("input channel start failed: " + t.Exception?.GetBaseException().Message),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    public static void Log(string message) => Console.Error.WriteLine($"[twinput-mcp {DateTime.Now:HH:mm:ss}] {message}");

    /// <summary>One operation at a time; waiting for the previous one is part of the budget.</summary>
    private async Task<T> Locked<T>(Func<Task<T>> body, CancellationToken ct)
    {
        _keepAwake?.Touch(); // the screen must not time out and lock while the AI works
        var wait = Budget.Cap(TimeSpan.FromSeconds(5), Reserve);
        if (!await _gate.WaitAsync(wait, ct).ConfigureAwait(false))
            throw new PhoneException("The previous phone command has not finished yet; try again in a moment.");
        Task<T> work;
        try { work = body(); }
        catch { _gate.Release(); throw; }
        // The lock is a lease that ends with this call's budget: work that overruns (a step that ignored its limit)
        // must never keep later calls waiting. Its remaining steps fail fast because the budget token is cancelled.
        var leaseEnd = Task.Delay((Budget.Current?.Remaining ?? Budget.ToolLimit) + TimeSpan.FromMilliseconds(200), CancellationToken.None);
        if (await Task.WhenAny(work, leaseEnd).ConfigureAwait(false) == work)
        {
            try { return await work.ConfigureAwait(false); }
            finally { _gate.Release(); }
        }
        _gate.Release();
        _ = work.ContinueWith(t => Log("overrunning call ended late: " + t.Exception?.GetBaseException().Message), TaskContinuationOptions.OnlyOnFaulted);
        Log("a call overran its time budget; the lock was released");
        throw new PhoneException("This call ran out of time. Check the screen with phone_screen; do not repeat the action blindly.");
    }

    // ---------------- phone state and display targets ----------------

    private async Task<PhoneState> StateAsync(CancellationToken ct)
        => PhoneState.Parse(await _adb.ShellAsync(PhoneState.Command, ct, 3, "phone state").ConfigureAwait(false));

    private string Mode(string? display)
    {
        if (string.IsNullOrWhiteSpace(display)) return _current;
        return display.Trim().ToLowerInvariant() switch
        {
            "virtual" or "ai" => "virtual",
            "main" or "user" => "main",
            _ => throw new PhoneException("display must be \"virtual\" or \"main\"."),
        };
    }

    /// <summary>Waits for a background start only as long as the budget allows.</summary>
    private static async Task WaitStartAsync(Task start, string what, CancellationToken ct)
    {
        var limit = Budget.Cap(TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(500));
        try { await start.WaitAsync(limit, ct).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            throw new PhoneException($"{what} is starting (the first start takes a few seconds). Call the tool again.");
        }
        catch (Exception e) when (e is not OperationCanceledException and not PhoneException)
        {
            throw new PhoneException($"{what} could not start: {e.Message}");
        }
    }

    private async Task<Target> TargetAsync(string? display, PhoneState state, CancellationToken ct)
    {
        string mode = Mode(display);
        _current = mode;
        if (mode == "main") return new Target(false, 0, state.MainCaptureId);

        if (_serverPath == null) throw new PhoneException("scrcpy-server was not found next to the server, so the AI display is unavailable. Use display \"main\".");
        if (_virtual == null)
        {
            var main = state.MainSize ?? (1080, 2160);
            var (w, h) = PhoneParsers.VirtualDisplaySize(main.W, main.H, Config.VirtualDisplayMaxWidth, Config.VirtualDisplayMaxHeight);
            _virtual = new ScrcpyChannel(_adb, _serverPath, Log, (w, h, Config.VirtualDisplayDpi));
        }
        await WaitStartAsync(_virtual.StartInBackground(), "The AI display", ct).ConfigureAwait(false);
        int displayId = _virtual.DisplayId ?? throw new PhoneException("The AI display is not available; call the tool again.");
        if (_virtualCaptureFor != displayId)
        {
            var ids = PhoneParsers.ParseScrcpyVirtualDisplays(await _adb.ShellAsync("dumpsys SurfaceFlinger --display-id", ct, 2, "find AI display for screencap").ConfigureAwait(false));
            if (ids.Count == 0) throw new PhoneException("The AI display exists but screencap cannot see it yet; call the tool again.");
            _virtualCaptureId = ids[^1]; // with several scrcpy displays, the newest is listed last
            _virtualCaptureFor = displayId;
            _screens.Remove(true);
        }
        return new Target(true, displayId, _virtualCaptureId);
    }

    private async Task<ScrcpyChannel> TextChannelAsync(Target t, CancellationToken ct)
    {
        if (t.Virtual) return _virtual!;
        if (_serverPath == null) throw new PhoneException("scrcpy-server was not found, so text cannot be typed.");
        _mainText ??= new ScrcpyChannel(_adb, _serverPath, Log, null);
        await WaitStartAsync(_mainText.StartInBackground(), "Text input", ct).ConfigureAwait(false);
        return _mainText;
    }

    private (int W, int H) SizeOf(Target t, PhoneState state)
    {
        if (t.Virtual && _virtual?.Size is { } v) return v;
        if (state.MainSize is { } m) return m;
        if (_screens.TryGetValue(t.Virtual, out var s)) return (s.DeviceWidth, s.DeviceHeight);
        return (1080, 2160);
    }

    // ---------------- looking ----------------

    /// <summary>Keeps the main screen's frame stream running for this size (see <see cref="MainFrames"/>).</summary>
    private void TouchFrames(Target t, PhoneState state, int w, int h)
    {
        if (t.Virtual || state.Awake == false) return;
        var (iw, ih) = Scaling.ImageSize(w, h, Scaling.ScaleFor(w, h, Config.ScreenshotMaxSide));
        _frames.Touch(w, h, iw, ih);
    }

    private async Task<Screenshot> CaptureAsync(Target t, bool screenOn, int w, int h, CancellationToken ct)
    {
        // The main screen's latest streamed frame, once the screen has settled: no capture at all. A dark screen sends
        // no frames, so its last frame would be from before it went off; screencap is used then.
        if (!t.Virtual && screenOn)
        {
            var f = await _frames.SettledFrameAsync(w, h, Budget.Cap(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(1.2)), ct).ConfigureAwait(false);
            if (f != null)
            {
                double scale = Scaling.ScaleFor(w, h, Config.ScreenshotMaxSide);
                var (iw, ih) = Scaling.ImageSize(w, h, scale);
                return ScreenImage.FromRgb(f.Rgb, f.Width, f.Height, f.Stride, w, h, iw, ih, scale, Config.ScreenshotQuality);
            }
        }
        Screenshot? shot = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            byte[] png = PhoneParsers.TrimToPng(await _adb.ExecOutBytesAsync(
                t.CaptureId != null ? $"screencap -d {t.CaptureId} -p" : "screencap -p", ct, 3, "screencap").ConfigureAwait(false));
            shot = ScreenImage.FromPng(png, Config.ScreenshotMaxSide, Config.ScreenshotQuality);
            // A black frame while a screen is switching is retried while there is time; FLAG_SECURE stays black.
            if (shot.BlackFraction <= 0.98 || (!t.Virtual && !screenOn) || !Budget.Has(TimeSpan.FromMilliseconds(1200))) break;
            await Budget.Delay(300, ct).ConfigureAwait(false);
        }
        return shot!;
    }

    /// <summary>
    /// uiautomator dumps only the window with input focus, and Android keeps one focused display. When focus is on the
    /// other display, a touch DOWN followed by CANCEL at the center of the target display moves focus there without a
    /// click (a cancelled touch never triggers anything).
    /// </summary>
    private async Task FocusAsync(Target t, PhoneState state, int w, int h, CancellationToken ct)
    {
        if (state.FocusedDisplay == null || state.FocusedDisplay == t.DisplayId) return;
        int x = w / 2, y = h / 2;
        await _adb.ShellAsync($"{t.Input}motionevent DOWN {x} {y}; {t.Input}motionevent CANCEL {x} {y}", ct, 1, "move focus").ConfigureAwait(false);
        await Budget.Delay(150, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The element list, within what is left of the budget. uiautomator first waits for the screen to be idle; while
    /// something keeps animating (a long-press menu, a video) it would wait about 11 s, so it is cut off and the phone-side
    /// process is stopped so it cannot get in the way of the next dump.
    /// </summary>
    public const string HelperDevicePath = "/data/local/tmp/twinput-uidump.jar";
    private const string HelperClass = "io.github.ssicci.twinput.mcp.UiDump";
    private bool _helperPushed;

    /// <summary>
    /// Element list through the bundled dex helper (Helper/UiDump.java): reads the accessibility tree of the target
    /// display right away (about 0.65 s measured, against 2.2 s and more for uiautomator), with no wait for an idle
    /// screen and no need for input focus. <c>FallBack</c> is true when the helper itself is unusable on this phone, so
    /// the caller tries uiautomator.
    /// </summary>
    private async Task<(List<UiNode> Items, string? Problem, bool FallBack)> HelperElementsAsync(Target t, int w, int h, CancellationToken ct)
    {
        try
        {
            if (!_helperPushed)
            {
                string serial = await _adb.SerialAsync(ct).ConfigureAwait(false);
                var (code, outp) = await _adb.RunRawAsync(["-s", serial, "push", _uiDumpPath!, HelperDevicePath], TimeSpan.FromSeconds(2), ct, "push element-list helper").ConfigureAwait(false);
                if (code != 0) { Log("helper push failed: " + outp.Trim()); return ([], null, true); }
                _helperPushed = true;
            }
            var limit = Budget.Cap(TimeSpan.FromSeconds(3), Reserve);
            string xml;
            try
            {
                xml = await _adb.RunAsync(["exec-out", $"CLASSPATH={HelperDevicePath} app_process / {HelperClass} {t.DisplayId}"], ct, limit.TotalSeconds, "element-list helper").ConfigureAwait(false);
            }
            catch (StepTimeoutException)
            {
                _uiautomatorCleanup = Budget.Unbudgeted(async () =>
                {
                    try { await _adb.ShellAsync($"pkill -f {HelperClass}", CancellationToken.None, 2, "stop element-list helper").ConfigureAwait(false); }
                    catch (Exception e) { Log("could not stop the element-list helper: " + e.Message); }
                });
                return ([], $"element list timed out after {limit.TotalSeconds:F1} s", false);
            }
            if (!xml.Contains("<hierarchy", StringComparison.Ordinal))
            {
                if (xml.Contains("ClassNotFound", StringComparison.Ordinal) || xml.Contains("does not exist", StringComparison.Ordinal)) _helperPushed = false;
                Log("element-list helper failed, using uiautomator: " + xml.Trim()[..Math.Min(300, xml.Trim().Length)]);
                return ([], null, true);
            }
            return (UiTree.Interesting(UiTree.Parse(xml), w, h), null, false);
        }
        catch (FormatException e) { return ([], "could not parse the element list: " + e.Message, false); }
        catch (System.Xml.XmlException e) { return ([], "could not parse the element list: " + e.Message, false); }
    }

    private async Task<(List<UiNode> Items, string? Problem)> ElementsAsync(Target t, PhoneState state, string? topPackage, int w, int h, TimeSpan keepForImage, CancellationToken ct)
    {
        if (_uiautomatorCleanup is { IsCompleted: false } cleanup)
            try { await cleanup.WaitAsync(Budget.Cap(TimeSpan.FromSeconds(1)), ct).ConfigureAwait(false); } catch (TimeoutException) { }
        if (_uiDumpPath != null && Budget.Has(TimeSpan.FromMilliseconds(800)))
        {
            var (items, problem, fallBack) = await HelperElementsAsync(t, w, h, ct).ConfigureAwait(false);
            if (!fallBack) return (items, problem);
        }
        if (!Budget.Has(TimeSpan.FromSeconds(1.2) + keepForImage))
            return ([], "element list skipped: not enough time left in this call");
        await FocusAsync(t, state, w, h, ct).ConfigureAwait(false);
        string xml;
        var limit = Budget.Cap(TimeSpan.FromSeconds(4.5), keepForImage + Reserve);
        try
        {
            xml = await _adb.RunAsync(["exec-out", "uiautomator dump /dev/tty"], ct, limit.TotalSeconds, "uiautomator dump").ConfigureAwait(false);
        }
        catch (StepTimeoutException)
        {
            _uiautomatorCleanup = Budget.Unbudgeted(async () =>
            {
                try { await _adb.ShellAsync("pkill -f uiautomator", CancellationToken.None, 2, "stop uiautomator").ConfigureAwait(false); }
                catch (Exception e) { Log("could not stop uiautomator: " + e.Message); }
            });
            return ([], $"element list timed out after {limit.TotalSeconds:F1} s: the screen did not settle (a menu, animation or video keeps it busy)");
        }
        if (!xml.Contains("<hierarchy", StringComparison.Ordinal))
            return ([], xml.Contains("idle state", StringComparison.Ordinal)
                ? "element list unavailable: the screen did not settle (a menu, animation or video keeps it busy)"
                : "element list unavailable: " + xml.Trim());
        List<UiNode> nodes;
        try { nodes = UiTree.Parse(xml); }
        catch (Exception e) { return ([], "could not parse the element list: " + e.Message); }
        // uiautomator dumps the window that has input focus, which may be on the other display.
        if (UiTree.DumpIsOf(nodes, topPackage) == false)
            return ([], t.Virtual
                ? $"element list unavailable: input focus stayed on the user's screen ({nodes[0].Package})"
                : $"element list unavailable: input focus is on the AI display ({nodes[0].Package})");
        return (UiTree.Interesting(nodes, w, h), null);
    }

    /// <summary>
    /// Looks at a display within the remaining budget: phone state, element list, then a screenshot when asked for or
    /// when there is no element list. Whatever did not fit is named in the result.
    /// </summary>
    private async Task<(PhoneResult Result, List<UiNode> Items)> ObserveAsync(Target t, PhoneState? knownState, bool includeImage, bool includeElements, string? prefix, CancellationToken ct)
    {
        var notes = new List<string>();
        var state = knownState;
        if (state == null)
        {
            try { state = await StateAsync(ct).ConfigureAwait(false); }
            catch (PhoneException e) { notes.Add(e.Message); state = PhoneState.Unknown; }
        }
        string? pkg = state.TopPackage(t.DisplayId);
        var (w, h) = SizeOf(t, state);
        TouchFrames(t, state, w, h);

        // The screenshot is taken at the same time as the element list: it is the fallback when the list times out
        // (measured: after a timed-out dump there was no time left to capture one), and costs no extra wait otherwise.
        // With the main screen's frame stream running, a picture costs nothing later, so none is taken in advance (a
        // screencap running beside the element list slowed it down).
        bool streamed = !t.Virtual && state.Awake != false && _frames.HasFrameFor(w, h);
        Task<Screenshot>? capture = !streamed && Budget.Has(TimeSpan.FromMilliseconds(500) + Reserve)
            ? CaptureAsync(t, state.Awake != false, w, h, ct)
            : null;
        List<UiNode> items = [];
        string? uiProblem = null;
        if (includeElements)
            (items, uiProblem) = await ElementsAsync(t, state, pkg, w, h, TimeSpan.Zero, ct).ConfigureAwait(false);

        Screenshot? shot = null;
        bool wantImage = includeImage || (includeElements && uiProblem != null);
        if (wantImage && streamed && capture == null && Budget.Has(TimeSpan.FromMilliseconds(200) + Reserve))
            capture = CaptureAsync(t, true, w, h, ct);
        if (capture == null) { if (wantImage) notes.Add("screenshot skipped: not enough time left in this call"); }
        else if (wantImage)
        {
            try { shot = await capture.WaitAsync(Budget.Cap(TimeSpan.FromSeconds(3), Reserve), ct).ConfigureAwait(false); }
            catch (TimeoutException) { notes.Add("screenshot timed out"); }
            catch (PhoneException e) { notes.Add("no screenshot: " + e.Message); }
        }
        else _ = capture.ContinueWith(c => _ = c.Exception, TaskContinuationOptions.OnlyOnFaulted); // not needed
        if (shot != null) (w, h) = (shot.DeviceWidth, shot.DeviceHeight);
        double scale = shot?.Scale ?? Scaling.ScaleFor(w, h, Config.ScreenshotMaxSide);
        var (iw, ih) = Scaling.ImageSize(w, h, scale);
        _screens[t.Virtual] = new ScreenState(w, h, scale, items, pkg);

        var sb = new StringBuilder();
        if (prefix != null) sb.Append(prefix).Append('\n');
        sb.Append(t.Virtual
            ? $"Display: AI screen (virtual display {t.DisplayId}, not shown to the user)\n"
            : "Display: main screen (what the user sees)\n");
        if (state.ScreenNote is string note) sb.Append(note).Append('\n');
        sb.Append("Foreground app: ").Append(pkg ?? "none (home or empty display)").Append('\n');
        sb.Append(CultureInfo.InvariantCulture, $"Screen: {w}x{h} px")
          .Append(!t.Virtual && state.Rotation is int r ? $", rotation {r * 90}°" : "").Append('\n');
        sb.Append(CultureInfo.InvariantCulture, $"Screenshot pixels: {iw}x{ih} (all coordinates use these){(shot != null ? "" : "; no image in this result")}\n");
        if (shot?.BlackFraction > 0.98)
            sb.Append(!t.Virtual && state.Awake == false
                ? "The screenshot is black because the screen is off.\n"
                : "The screenshot is black: the app probably blocks screen capture (FLAG_SECURE). Rely on the element list, or ask the user.\n");
        if (includeElements)
        {
            if (uiProblem != null) sb.Append(uiProblem).Append(shot != null ? "; the screenshot is included instead.\n" : ".\n");
            else if (items.Count == 0) sb.Append("No elements reported (the app draws its own UI, or the display is empty); use phone_screen with image.\n");
            else
            {
                sb.Append("Elements ([n] works as index in phone_tap / phone_long_press / phone_type / phone_scroll):\n");
                sb.Append(UiTree.Summarize(items.Take(200).ToList(), scale));
                if (items.Count > 200) sb.Append($"... {items.Count - 200} more elements not shown\n");
            }
        }
        foreach (var n in notes) sb.Append("Note: ").Append(n).Append('\n');
        return (new PhoneResult(sb.ToString(), shot?.Jpeg), items);
    }

    public Task<PhoneResult> ScreenAsync(string? display, bool includeImage, bool includeElements, CancellationToken ct) => Locked(async () =>
    {
        var state = await StateAsync(ct).ConfigureAwait(false);
        var t = await TargetAsync(display, state, ct).ConfigureAwait(false);
        return (await ObserveAsync(t, state, includeImage, includeElements, null, ct).ConfigureAwait(false)).Result;
    }, ct);

    // ---------------- input ----------------

    private static (int X, int Y) Resolve(ScreenState s, int? index, double? x, double? y)
    {
        if (index is int i)
        {
            if (i < 1 || i > s.Items.Count) throw new PhoneException($"Element {i} does not exist in the last look at this display (1..{s.Items.Count}). Call phone_screen.");
            return (s.Items[i - 1].CenterX, s.Items[i - 1].CenterY);
        }
        if (x is double ix && y is double iy) return Scaling.ToDevice(ix, iy, s.Scale, s.DeviceWidth, s.DeviceHeight);
        throw new PhoneException("Give either index, or both x and y.");
    }

    /// <summary>
    /// Runs an action on a display, then looks again (the phone-state read after the action doubles as a short settle
    /// time; uiautomator waits for the screen to be idle). A screen that is off or locked is stated as a fact, not refused.
    /// </summary>
    private Task<PhoneResult> ActAsync(string? display, bool includeImage, CancellationToken ct,
        Func<Target, ScreenState, Task<string>> action, Func<IReadOnlyList<UiNode>, string?>? check = null, bool wake = true)
        => Locked(async () =>
        {
            var before = await StateAsync(ct).ConfigureAwait(false);
            var t = await TargetAsync(display, before, ct).ConfigureAwait(false);
            string? woke = null;
            if (wake && !t.Virtual) (before, woke) = await WakeForMainAsync(before, ct).ConfigureAwait(false);
            var (w, h) = SizeOf(t, before);
            TouchFrames(t, before, w, h); // started early, so the look after the action can use it
            var s = _screens.TryGetValue(t.Virtual, out var known) && (known.DeviceWidth, known.DeviceHeight) == (w, h)
                ? known
                : new ScreenState(w, h, Scaling.ScaleFor(w, h, Config.ScreenshotMaxSide), [], before.TopPackage(t.DisplayId));
            string done = await action(t, s).ConfigureAwait(false);

            PhoneState? after = null;
            try { after = await StateAsync(ct).ConfigureAwait(false); }
            catch (StepTimeoutException) { }
            // Keep results honest: an action on a dark or locked screen is not a plain success.
            if (before.ScreenNote is string was) done = was + " " + done;
            if (woke != null) done = woke + " " + done;
            if (after?.ScreenNote is string now && now != before.ScreenNote) done += " After it: " + char.ToLowerInvariant(now[0]) + now[1..];
            var (result, items) = await ObserveAsync(t, after, includeImage, true, done, ct).ConfigureAwait(false);
            // The fast helper does not wait for the screen to settle, so an unchanged list may just be too early:
            // look once more before saying the action had no effect.
            if (s.Items.Count > 0 && items.Count > 0 && UiTree.SameScreen(s.Items, items) && Budget.Has(TimeSpan.FromSeconds(1.6)))
            {
                await Budget.Delay(400, ct).ConfigureAwait(false);
                (result, items) = await ObserveAsync(t, null, includeImage, true, done, ct).ConfigureAwait(false);
            }
            if (s.Items.Count > 0 && items.Count > 0 && UiTree.SameScreen(s.Items, items))
                result = result with
                {
                    Text = "The screen did not change. Do not repeat the same action; tell the user what happened instead.\n" + result.Text,
                };
            if (check?.Invoke(items) is string problem) result = result with { Text = problem + "\n" + result.Text };
            return result;
        }, ct);

    public Task<PhoneResult> TapAsync(int? index, double? x, double? y, string? display, bool includeImage, CancellationToken ct)
        => ActAsync(display, includeImage, ct, async (t, s) =>
        {
            var (dx, dy) = Resolve(s, index, x, y);
            await _adb.ShellAsync($"{t.Input}tap {dx} {dy}", ct, 1.5, "tap").ConfigureAwait(false);
            return $"Tapped {Where(s, index, dx, dy)}.";
        });

    public Task<PhoneResult> LongPressAsync(int? index, double? x, double? y, int durationMs, string? display, bool includeImage, CancellationToken ct)
        => ActAsync(display, includeImage, ct, async (t, s) =>
        {
            var (dx, dy) = Resolve(s, index, x, y);
            int ms = Math.Clamp(durationMs, 300, 2000);
            await _adb.ShellAsync($"{t.Input}swipe {dx} {dy} {dx} {dy} {ms}", ct, ms / 1000.0 + 1, "long press").ConfigureAwait(false);
            return $"Long-pressed {Where(s, index, dx, dy)} for {ms} ms.";
        });

    public Task<PhoneResult> SwipeAsync(double x1, double y1, double x2, double y2, int durationMs, string? display, bool includeImage, CancellationToken ct)
        => ActAsync(display, includeImage, ct, async (t, s) =>
        {
            var (ax, ay) = Scaling.ToDevice(x1, y1, s.Scale, s.DeviceWidth, s.DeviceHeight);
            var (bx, by) = Scaling.ToDevice(x2, y2, s.Scale, s.DeviceWidth, s.DeviceHeight);
            int ms = Math.Clamp(durationMs, 50, 2000);
            await _adb.ShellAsync($"{t.Input}swipe {ax} {ay} {bx} {by} {ms}", ct, ms / 1000.0 + 1, "swipe").ConfigureAwait(false);
            return $"Swiped from ({x1:F0},{y1:F0}) to ({x2:F0},{y2:F0}) in {ms} ms.";
        });

    public Task<PhoneResult> ScrollAsync(string direction, double amount, int? index, string? display, bool includeImage, CancellationToken ct)
        => ActAsync(display, includeImage, ct, async (t, s) =>
        {
            int? cx = null, cy = null;
            if (index != null) (cx, cy) = Resolve(s, index, null, null);
            var (x1, y1, x2, y2) = Scaling.ScrollSwipe(direction, amount, s.DeviceWidth, s.DeviceHeight, cx, cy);
            await _adb.ShellAsync($"{t.Input}swipe {x1} {y1} {x2} {y2} 300", ct, 1.5, "scroll").ConfigureAwait(false);
            return $"Scrolled {direction}.";
        });

    public Task<PhoneResult> TypeAsync(string text, bool submit, int? index, string? display, bool includeImage, CancellationToken ct,
        bool clear = false, string mode = "paste", bool hangulToggle = false)
    {
        bool keys = mode.Trim().ToLowerInvariant() switch
        {
            "paste" or "" => false,
            "keys" => true,
            _ => throw new PhoneException("mode must be \"paste\" or \"keys\"."),
        };
        return ActAsync(keys ? "main" : display, includeImage, ct, async (t, s) =>
        {
            if (keys && t.Virtual) throw new PhoneException("mode \"keys\" works on the main screen only.");
            if (index != null)
            {
                var (dx, dy) = Resolve(s, index, null, null);
                await _adb.ShellAsync($"{t.Input}tap {dx} {dy}", ct, 1.5, "tap before typing").ConfigureAwait(false);
                await Budget.Delay(300, ct).ConfigureAwait(false);
            }
            var kb = keys ? await InputChannelAsync(t, ct).ConfigureAwait(false) : null;
            if (clear)
            {
                // Select all (Ctrl+A); the typed text then replaces the selection. With nothing to type, delete it instead.
                if (kb != null)
                {
                    var steps = HidInput.Press(HidInput.ParseCombo("ctrl+a"))
                        .Concat(text.Length == 0 ? HidInput.Press(HidInput.ParseCombo("backspace")) : [])
                        .Select(r => new ScrcpyChannel.InputStep(HidInput.KeyboardId, r, 25)).ToList();
                    await kb.InputAsync(steps, ct).ConfigureAwait(false);
                }
                else await _adb.ShellAsync(TextInput.ClearCommand(t.Input, text.Length == 0), ct, 1.5, "select all").ConfigureAwait(false);
                await Budget.Delay(150, ct).ConfigureAwait(false);
            }
            string how = "";
            if (text.Length > 0)
                how = kb != null
                    ? await TypeKeysAsync(kb, text, hangulToggle, ct).ConfigureAwait(false)
                    : await (await TextChannelAsync(t, ct).ConfigureAwait(false)).TypeAsync(text, Config.RestoreClipboard, ct).ConfigureAwait(false);
            bool complete = !how.StartsWith("only", StringComparison.Ordinal);
            if (submit && complete)
            {
                if (kb != null)
                    await kb.InputAsync([.. HidInput.Press(HidInput.ParseCombo("enter")).Select(r => new ScrcpyChannel.InputStep(HidInput.KeyboardId, r, 25))], ct).ConfigureAwait(false);
                else await _adb.ShellAsync($"{t.Input}keyevent KEYCODE_ENTER", ct, 1.5, "enter").ConfigureAwait(false);
            }
            return $"{(clear ? "Cleared the field and typed" : "Typed")} {text.Length} characters{(how.Length > 0 ? $" ({how})" : "")}{(submit && complete ? " and pressed Enter" : submit ? "; Enter was not pressed" : "")}.";
        }, check: submit ? null : items => TextInput.Check(items, text, clear));
    }

    /// <summary>Input device ids, the mouse cursor's viewport (orientation) and the hovering mouse positions.</summary>
    internal const string PointerCommand =
        "dumpsys input | grep -E -A1 'Device [0-9]+: Twinput AI mouse|MouseCursorController:|Pointers=\\[Pointer' | head -40";

    public static readonly IReadOnlyDictionary<string, string> Keys =new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["back"] = "KEYCODE_BACK", ["home"] = "KEYCODE_HOME", ["recents"] = "KEYCODE_APP_SWITCH",
        ["wake"] = "KEYCODE_WAKEUP", ["sleep"] = "KEYCODE_SLEEP", ["power"] = "KEYCODE_POWER",
        ["volume_up"] = "KEYCODE_VOLUME_UP", ["volume_down"] = "KEYCODE_VOLUME_DOWN", ["mute"] = "KEYCODE_VOLUME_MUTE",
        ["enter"] = "KEYCODE_ENTER", ["delete"] = "KEYCODE_DEL", ["tab"] = "KEYCODE_TAB",
        ["notifications"] = "KEYCODE_NOTIFICATION",
    };

    /// <summary>Keys that belong to the whole phone, not one display (sent without -d).</summary>
    private static readonly HashSet<string> GlobalKeys =
        ["KEYCODE_WAKEUP", "KEYCODE_SLEEP", "KEYCODE_POWER", "KEYCODE_VOLUME_UP", "KEYCODE_VOLUME_DOWN", "KEYCODE_VOLUME_MUTE"];

    public Task<PhoneResult> KeyAsync(string key, int repeat, string? display, bool includeImage, CancellationToken ct)
    {
        if (!Keys.TryGetValue(key.Trim(), out string? code))
            throw new PhoneException("Unknown key. Use one of: " + string.Join(", ", Keys.Keys));
        bool global = GlobalKeys.Contains(code);
        // Phone-wide keys (wake, sleep, power, volume) act as they are; other keys first wake the screen.
        return ActAsync(display, includeImage, ct, wake: !global, action: async (t, s) =>
        {
            repeat = Math.Clamp(repeat, 1, 20);
            await _adb.ShellAsync((global ? "input " : t.Input) + "keyevent " + string.Join(' ', Enumerable.Repeat(code, repeat)), ct, 2, "key").ConfigureAwait(false);
            return $"Pressed {key}{(repeat > 1 ? $" ×{repeat}" : "")}.";
        });
    }

    // ---------------- apps and settings ----------------

    /// <summary>scrcpy-server's list_apps takes a few seconds, so it is loaded in the background and cached.</summary>
    private async Task<List<AppEntry>> AppsAsync(bool refresh, CancellationToken ct)
    {
        if (_apps != null && !refresh) return _apps;
        string server = _serverPath ?? throw new PhoneException("scrcpy-server not found; app labels are unavailable. Use a package name.");
        if (_appsLoading is not { IsCompleted: false })
            _appsLoading = Budget.Unbudgeted(() => LoadAppsAsync(server));
        try
        {
            var limit = Budget.Cap(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));
            return _apps = await _appsLoading.WaitAsync(limit, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new PhoneException("The app list is still loading (it takes a few seconds). Call the tool again, or use a package name.");
        }
    }

    private async Task<List<AppEntry>> LoadAppsAsync(string server)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        string serial = await _adb.SerialAsync(cts.Token).ConfigureAwait(false);
        await _adb.RunRawAsync(["-s", serial, "push", server, ScrcpyChannel.DevicePath], TimeSpan.FromSeconds(15), cts.Token).ConfigureAwait(false);
        string output = await _adb.ShellAsync(
            $"CLASSPATH={ScrcpyChannel.DevicePath} app_process / com.genymobile.scrcpy.Server {ScrcpyChannel.ServerVersion} " +
            "list_apps=true video=false audio=false control=false log_level=info", cts.Token, 20, "list apps").ConfigureAwait(false);
        var apps = PhoneParsers.ParseApps(output);
        if (apps.Count == 0) throw new PhoneException("could not list apps: " + output.Trim()[..Math.Min(300, output.Trim().Length)]);
        return apps;
    }

    public Task<PhoneResult> ListAppsAsync(string? query, CancellationToken ct) => Locked(async () =>
    {
        var apps = await AppsAsync(refresh: false, ct).ConfigureAwait(false);
        var shown = string.IsNullOrWhiteSpace(query) ? apps
            : apps.Where(a => a.Label.Contains(query, StringComparison.OrdinalIgnoreCase) || a.Package.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        var sb = new StringBuilder($"{shown.Count} of {apps.Count} launchable apps (label — package):\n");
        foreach (var a in shown.OrderBy(a => a.Label, StringComparer.CurrentCultureIgnoreCase))
            sb.Append(a.Label).Append(" — ").Append(a.Package).Append('\n');
        return new PhoneResult(sb.ToString());
    }, ct);

    /// <summary>
    /// am start flags: on the AI display NEW_TASK | MULTIPLE_TASK, so an app the user has open is started as a second
    /// copy instead of being pulled off the user's screen; on the main screen just NEW_TASK (bring it to the front).
    /// </summary>
    private static string Flags(Target t) => t.Virtual ? "-f 0x18000000" : "-f 0x10000000";

    private async Task<string?> LauncherActivityAsync(string package, CancellationToken ct)
        => PhoneParsers.ParseResolvedActivity(await _adb.ShellAsync(
            $"cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.LAUNCHER {package}", ct, 2, "find launcher activity").ConfigureAwait(false));

    public Task<PhoneResult> OpenAppAsync(string app, string? display, bool includeImage, CancellationToken ct) => Locked(async () =>
    {
        var state = await StateAsync(ct).ConfigureAwait(false);
        string package, label;
        if (PhoneParsers.LooksLikePackage(app)) (package, label) = (app.Trim(), app.Trim()); // no app list needed
        else
        {
            var (match, candidates) = PhoneParsers.FindApp(await AppsAsync(refresh: false, ct).ConfigureAwait(false), app);
            if (match == null)
                throw new PhoneException(candidates.Count == 0
                    ? $"No app matches '{app}'. Use phone_list_apps to see the names."
                    : $"'{app}' matches several apps: " + string.Join(", ", candidates.Take(10).Select(c => $"{c.Label} ({c.Package})")));
            (package, label) = (match.Package, match.Label);
        }
        string component = await LauncherActivityAsync(package, ct).ConfigureAwait(false)
            ?? throw new PhoneException($"{package} is not installed or has no launcher activity.");
        var t = await TargetAsync(display, state, ct).ConfigureAwait(false);
        string? woke = null;
        if (!t.Virtual) (state, woke) = await WakeForMainAsync(state, ct).ConfigureAwait(false);
        string outp = await _adb.ShellAsync($"am start --display {t.DisplayId} {Flags(t)} -n {component}", ct, 2, "start app").ConfigureAwait(false);
        if (outp.Contains("Error", StringComparison.Ordinal)) throw new PhoneException($"Could not start {component}: {outp.Trim()}");
        await Budget.Delay(400, ct).ConfigureAwait(false); // let the new screen come up before reading which app is on top
        return (await ObserveAsync(t, null, includeImage, true, Joined(woke, $"Started {label} ({package})."), ct).ConfigureAwait(false)).Result;
    }, ct);

    public Task<PhoneResult> OpenSettingsAsync(string page, string? package, string? display, bool includeImage, CancellationToken ct) => Locked(async () =>
    {
        var state = await StateAsync(ct).ConfigureAwait(false);
        var t = await TargetAsync(display, state, ct).ConfigureAwait(false);
        string? woke = null;
        if (!t.Virtual) (state, woke) = await WakeForMainAsync(state, ct).ConfigureAwait(false);
        string args = SettingsPages.AmArguments(page, package, multipleTask: t.Virtual)
            ?? throw new PhoneException("Unknown page. Use one of: " + string.Join(", ", SettingsPages.Actions.Keys));
        string outp = await _adb.ShellAsync($"am start --display {t.DisplayId} {args}", ct, 2, "start settings").ConfigureAwait(false);
        if (outp.Contains("Error", StringComparison.Ordinal)) throw new PhoneException($"This phone has no '{page}' settings screen: {outp.Trim()}");
        await Budget.Delay(400, ct).ConfigureAwait(false); // let the new screen come up before reading which app is on top
        return (await ObserveAsync(t, null, includeImage, true, Joined(woke, $"Started settings page '{page}'."), ct).ConfigureAwait(false)).Result;
    }, ct);

    /// <summary>Moves the app on the AI display to the user's screen, or starts it there when moving fails.</summary>
    public Task<PhoneResult> ShowToUserAsync(bool includeImage, CancellationToken ct) => Locked(async () =>
    {
        var state = await StateAsync(ct).ConfigureAwait(false);
        if (_virtual?.DisplayId is not int vid || !state.Tops.TryGetValue(vid, out var top))
            throw new PhoneException("Nothing is open on the AI display.");
        string how;
        var (_, woke) = await WakeForMainAsync(state, ct).ConfigureAwait(false);
        string outp = await _adb.ShellAsync($"am display move-stack {top.TaskId} 0", ct, 2, "move app to main screen").ConfigureAwait(false);
        await Budget.Delay(300, ct).ConfigureAwait(false);
        var moved = await StateAsync(ct).ConfigureAwait(false);
        if (moved.TopPackage(0) == top.Package) how = $"Moved {top.Package}, with its current page, to the user's screen.";
        else
        {
            string component = await LauncherActivityAsync(top.Package, ct).ConfigureAwait(false)
                ?? throw new PhoneException($"Could not move {top.Package} to the user's screen: {outp.Trim()}");
            await _adb.ShellAsync($"am start --display 0 -f 0x10000000 -n {component}", ct, 2, "start app on main screen").ConfigureAwait(false);
            how = $"Could not move {top.Package}, so it was started on the user's screen (its current page may not carry over).";
        }
        var t = await TargetAsync("main", moved, ct).ConfigureAwait(false);
        return (await ObserveAsync(t, null, includeImage, true, Joined(woke, how + " Tools now act on the main screen."), ct).ConfigureAwait(false)).Result;
    }, ct);

    // ---------------- status ----------------

    /// <summary>One adb call for the common status questions (about 0.4 s measured).</summary>
    private const string StatusCommand =
        "echo MAKER=$(getprop ro.product.manufacturer); echo MODEL=$(getprop ro.product.model); " +
        "echo ANDROID=$(getprop ro.build.version.release); dumpsys battery | head -20; cmd wifi status | head -12; " +
        "echo BT=$(settings get global bluetooth_on); echo AIRPLANE=$(settings get global airplane_mode_on); " +
        "cmd audio get-stream-volume 3; cmd audio get-max-volume 3; cmd audio get-stream-volume 2; cmd audio get-max-volume 2";

    public Task<PhoneResult> StatusAsync(CancellationToken ct) => Locked(async () =>
    {
        var info = _adb.ShellAsync(StatusCommand, ct, 3, "device status");
        var state = await StateAsync(ct).ConfigureAwait(false);
        string text = await info.ConfigureAwait(false);
        var b = PhoneParsers.ParseBattery(text);
        var sb = new StringBuilder("Connected over USB (adb).\n");
        sb.Append($"Device: {PhoneParsers.ParseTagged(text, "MAKER")} {PhoneParsers.ParseTagged(text, "MODEL")}, Android {PhoneParsers.ParseTagged(text, "ANDROID")}\n");
        sb.Append(b == null ? "Battery: unknown\n" : $"Battery: {b.Level}% ({b.Status}, {b.Power})\n");
        var (wifiOn, network) = PhoneParsers.ParseWifi(text);
        sb.Append("Wi-Fi: ").Append(wifiOn switch
        {
            true => network != null ? $"on, connected to \"{network}\"" : "on, not connected",
            false => "off",
            _ => "unknown",
        }).Append('\n');
        sb.Append("Bluetooth: ").Append(PhoneParsers.ParseTagged(text, "BT") switch { "1" => "on", "0" => "off", _ => "unknown" }).Append('\n');
        sb.Append("Airplane mode: ").Append(PhoneParsers.ParseTagged(text, "AIRPLANE") switch { "1" => "on", "0" => "off", _ => "unknown" }).Append('\n');
        var media = PhoneParsers.ParseVolume(text, 3);
        var ring = PhoneParsers.ParseVolume(text, 2);
        sb.Append($"Volume: media {(media is { } mv ? $"{mv.Level}/{mv.Max}" : "unknown")}, ring {(ring is { } rv ? $"{rv.Level}/{rv.Max}" : "unknown")}\n");
        sb.Append("Phone screen: ").Append(state.Awake switch { true => "on", false => "off", _ => "unknown" })
          .Append(state.KeyguardShowing == true ? ", locked" : "").Append('\n');

        sb.Append("User's screen app: ").Append(state.TopPackage(0) ?? "unknown").Append('\n');
        sb.Append("AI display: ").Append(_virtual?.DisplayId is int v
            ? $"open (display {v}, app {state.TopPackage(v) ?? "none"})"
            : "not created yet (created on first use)").Append('\n');
        sb.Append($"Tools act on: {_current}\n");
        sb.Append("Typing: ").Append(_serverPath != null
            ? "phone_type pastes text through the clipboard (default mode \"paste\"); mode \"keys\" and phone_key_combo press keys on a hardware keyboard (main screen only)"
            : "unavailable (scrcpy-server missing)").Append('\n');
        sb.Append("Mouse: ").Append(_serverPath != null ? "phone_mouse_* tools use a hardware mouse (main screen only)" : "unavailable (scrcpy-server missing)").Append('\n');
        return new PhoneResult(sb.ToString());
    }, ct);

    private static string Where(ScreenState s, int? index, int dx, int dy)
    {
        var (ix, iy) = Scaling.ToImage(dx, dy, s.Scale);
        if (index is int i)
        {
            var n = s.Items[i - 1];
            string label = n.Text.Length > 0 ? n.Text : n.Desc.Length > 0 ? n.Desc : UiTree.ShortId(n.ResourceId);
            return $"element [{i}] \"{label}\" at ({ix},{iy})";
        }
        return $"({ix},{iy})";
    }

    public async ValueTask DisposeAsync()
    {
        if (_keepAwake != null) await _keepAwake.DisposeAsync().ConfigureAwait(false);
        await _frames.DisposeAsync().ConfigureAwait(false);
        if (_virtual != null) await _virtual.DisposeAsync().ConfigureAwait(false);
        if (_mainText != null) await _mainText.DisposeAsync().ConfigureAwait(false);
    }
}
