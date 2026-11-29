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

/// <summary>All phone operations behind the MCP tools (one instance per server process).</summary>
public sealed class PhoneSession : IAsyncDisposable
{
    public McpConfig Config { get; }
    public string ConfigSource { get; }
    private readonly Adb _adb;
    private readonly string? _serverPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ScrcpyChannel? _virtual, _mainText;
    private string? _virtualCaptureId;
    private int? _virtualCaptureFor;
    private string _current;
    private readonly Dictionary<bool, ScreenState> _screens = [];
    private List<AppEntry>? _apps;

    private const string TopsCommand = "dumpsys activity activities | grep -E 'Display #|topResumedActivity'";

    public PhoneSession()
    {
        (Config, ConfigSource) = McpConfig.Load();
        _current = Config.DefaultDisplay.Equals("main", StringComparison.OrdinalIgnoreCase) ? "main" : "virtual";
        _adb = new Adb(Adb.Locate());
        _serverPath = Adb.LocateScrcpyServer();
        Log($"adb: {_adb.AdbPath}; scrcpy-server: {_serverPath ?? "not found (AI display and typing unavailable)"}; config: {ConfigSource}");
    }

    public static void Log(string message) => Console.Error.WriteLine($"[twinput-mcp {DateTime.Now:HH:mm:ss}] {message}");

    private async Task<T> Locked<T>(Func<Task<T>> body, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await body().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    // ---------------- display targets ----------------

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

    private async Task<Target> TargetAsync(string? display, CancellationToken ct)
    {
        string mode = Mode(display);
        _current = mode;
        if (mode == "main")
        {
            string? id = PhoneParsers.ParseActiveDisplayId(await _adb.ShellAsync("dumpsys input | grep 'Viewport INTERNAL'", ct).ConfigureAwait(false));
            return new Target(false, 0, id);
        }

        if (_serverPath == null) throw new PhoneException("scrcpy-server was not found next to the server, so the AI display is unavailable. Use display \"main\".");
        if (_virtual == null)
        {
            var main = PhoneParsers.ParseMainSize(await _adb.ShellAsync("dumpsys input | grep 'Viewport INTERNAL'", ct).ConfigureAwait(false)) ?? (1080, 2160);
            var (w, h) = PhoneParsers.VirtualDisplaySize(main.W, main.H, Config.VirtualDisplayMaxWidth, Config.VirtualDisplayMaxHeight);
            _virtual = new ScrcpyChannel(_adb, _serverPath, Log, (w, h, Config.VirtualDisplayDpi));
        }
        int displayId = await _virtual.EnsureAsync(ct).ConfigureAwait(false);
        if (_virtualCaptureFor != displayId)
        {
            _virtualCaptureId = await FindVirtualCaptureIdAsync(ct).ConfigureAwait(false);
            _virtualCaptureFor = displayId;
            _screens.Remove(true);
        }
        return new Target(true, displayId, _virtualCaptureId);
    }

    /// <summary>
    /// screencap wants the SurfaceFlinger id, not the logical display id. scrcpy names its virtual display "scrcpy";
    /// with several (another MCP server running), the newest one is the last listed.
    /// </summary>
    private async Task<string> FindVirtualCaptureIdAsync(CancellationToken ct)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            var ids = PhoneParsers.ParseScrcpyVirtualDisplays(await _adb.ShellAsync("dumpsys SurfaceFlinger --display-id", ct).ConfigureAwait(false));
            if (ids.Count > 0) return ids[^1];
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
        throw new PhoneException("the AI display exists but screencap cannot find it");
    }

    private ScrcpyChannel TextChannel(Target t)
    {
        if (t.Virtual) return _virtual!;
        if (_serverPath == null) throw new PhoneException("scrcpy-server was not found, so text cannot be typed.");
        return _mainText ??= new ScrcpyChannel(_adb, _serverPath, Log, null);
    }

    private async Task<Dictionary<int, (string Package, int TaskId)>> TopsAsync(CancellationToken ct)
        => PhoneParsers.ParseTopActivities(await _adb.ShellAsync(TopsCommand, ct).ConfigureAwait(false));

    // ---------------- looking ----------------

    private async Task<Screenshot> CaptureAsync(Target t, bool screenOn, CancellationToken ct)
    {
        Screenshot? shot = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            byte[] png = PhoneParsers.TrimToPng(await _adb.ExecOutBytesAsync(
                t.CaptureId != null ? $"screencap -d {t.CaptureId} -p" : "screencap -p", ct).ConfigureAwait(false));
            shot = ScreenImage.FromPng(png, Config.ScreenshotMaxSide, Config.ScreenshotQuality);
            // A black frame while switching screens is common; FLAG_SECURE content stays black.
            if (shot.BlackFraction <= 0.98 || (!t.Virtual && !screenOn)) break;
            await Task.Delay(400, ct).ConfigureAwait(false);
        }
        return shot!;
    }

    /// <summary>Waits until two screenshots in a row look the same (max ~2.5 s), so results show the new screen.</summary>
    private async Task<Screenshot> SettleAsync(Target t, CancellationToken ct)
    {
        await Task.Delay(250, ct).ConfigureAwait(false);
        var shot = await CaptureAsync(t, true, ct).ConfigureAwait(false);
        var started = DateTime.UtcNow;
        while (DateTime.UtcNow - started < TimeSpan.FromSeconds(2.5))
        {
            await Task.Delay(150, ct).ConfigureAwait(false);
            var next = await CaptureAsync(t, true, ct).ConfigureAwait(false);
            bool stable = ScreenImage.Difference(shot.Fingerprint, next.Fingerprint) < 0.01;
            shot = next;
            if (stable) break;
        }
        return shot;
    }

    /// <summary>
    /// uiautomator dumps only the window with input focus, and Android keeps one focused display. When focus is on the
    /// other display, a touch DOWN followed by CANCEL at a corner of the target display moves focus there without a
    /// click (a cancelled touch never triggers anything).
    /// </summary>
    private async Task FocusAsync(Target t, int w, int h, CancellationToken ct)
    {
        // The center lands on the app's window (a corner can be a status or task bar that takes no focus).
        for (int attempt = 0; attempt < 2; attempt++)
        {
            int? focused = PhoneParsers.ParseTopFocusedDisplay(await _adb.ShellAsync("dumpsys window | grep -m1 mTopFocusedDisplayId", ct).ConfigureAwait(false));
            if (focused == null || focused == t.DisplayId) return;
            int x = w / 2, y = h / 2;
            await _adb.ShellAsync($"{t.Input}motionevent DOWN {x} {y}; {t.Input}motionevent CANCEL {x} {y}", ct).ConfigureAwait(false);
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
    }

    private async Task<(List<UiNode> Items, string? Error)> ElementsAsync(Target t, string? topPackage, int w, int h, CancellationToken ct)
    {
        await FocusAsync(t, w, h, ct).ConfigureAwait(false);
        string? error = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string xml = await _adb.RunAsync(["exec-out", "uiautomator dump /dev/tty"], ct, 30).ConfigureAwait(false);
            if (xml.Contains("<hierarchy", StringComparison.Ordinal))
            {
                List<UiNode> nodes;
                try { nodes = UiTree.Parse(xml); }
                catch (Exception e) { return ([], "could not parse the element list: " + e.Message); }
                // uiautomator dumps the window that has input focus, which may be on the other display.
                if (UiTree.DumpIsOf(nodes, topPackage) == false)
                {
                    string other = nodes[0].Package;
                    return ([], t.Virtual
                        ? $"element list unavailable: input focus is on the user's screen ({other}). Tapping anything on the AI display moves focus back; until then use the screenshot."
                        : $"element list unavailable: input focus is on the AI display ({other}). Use the screenshot, or wait for the user to touch the screen.");
                }
                return (UiTree.Interesting(nodes, w, h), null);
            }
            error = xml.Contains("idle state", StringComparison.Ordinal)
                ? "element list unavailable: the phone never became idle (a video or animation is playing somewhere); use the screenshot"
                : "element list unavailable: " + xml.Trim();
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        return ([], error);
    }

    private async Task<PhoneResult> ObserveAsync(Target t, bool includeImage, bool includeElements, bool settle, string? prefix, CancellationToken ct)
    {
        // uiautomator waits for the UI to go idle before dumping (about 2 s in total, mostly its own start-up), so after
        // an action the element list already shows the settled screen. A screenshot is taken only when asked for, or to
        // wait for the screen by comparing frames when there is no element list.
        if (settle) await Task.Delay(300, ct).ConfigureAwait(false);
        var awakeTask = _adb.ShellAsync("dumpsys power | grep -m1 mWakefulness=", ct);
        var rotationTask = t.Virtual ? Task.FromResult("") : _adb.ShellAsync("dumpsys display | grep -m1 mCurrentOrientation", ct);
        var (w, h) = await SizeAsync(t, ct).ConfigureAwait(false);
        string? pkg = (await TopsAsync(ct).ConfigureAwait(false)).TryGetValue(t.DisplayId, out var top) ? top.Package : null;
        var (items, uiError) = includeElements
            ? await ElementsAsync(t, pkg, w, h, ct).ConfigureAwait(false)
            : ([], null);
        bool? awake = PhoneParsers.ParseAwake(await awakeTask.ConfigureAwait(false));
        int? rotation = PhoneParsers.ParseRotation(await rotationTask.ConfigureAwait(false));
        Screenshot? shot = null;
        if (includeImage)
            shot = settle && (uiError != null || !includeElements)
                ? await SettleAsync(t, ct).ConfigureAwait(false)
                : await CaptureAsync(t, awake != false, ct).ConfigureAwait(false);
        if (shot != null) (w, h) = (shot.DeviceWidth, shot.DeviceHeight);
        double scale = shot?.Scale ?? Scaling.ScaleFor(w, h, Config.ScreenshotMaxSide);
        var (iw, ih) = Scaling.ImageSize(w, h, scale);
        _screens[t.Virtual] = new ScreenState(w, h, scale, items, pkg);

        var sb = new StringBuilder();
        if (prefix != null) sb.Append(prefix).Append('\n');
        sb.Append(t.Virtual
            ? $"Display: AI screen (virtual display {t.DisplayId}, not shown to the user)\n"
            : "Display: main screen (what the user sees)\n");
        sb.Append("Foreground app: ").Append(pkg ?? "none (home or empty display)").Append('\n');
        sb.Append(CultureInfo.InvariantCulture, $"Screen: {w}x{h} px")
          .Append(rotation is int r ? $", rotation {r * 90}°" : "")
          .Append(awake == false ? ", phone screen OFF" : "").Append('\n');
        sb.Append(CultureInfo.InvariantCulture, $"Screenshot pixels: {iw}x{ih} (all coordinates use these){(includeImage ? "" : "; image not included")}\n");
        if (shot?.BlackFraction > 0.98)
            sb.Append(!t.Virtual && awake == false
                ? "The screenshot is black because the screen is off (phone_key wake).\n"
                : "The screenshot is black: the app probably blocks screen capture (FLAG_SECURE). Rely on the element list, or ask the user.\n");
        if (includeElements)
        {
            if (uiError != null) sb.Append(uiError).Append('\n');
            else if (items.Count == 0) sb.Append("No elements reported (the app draws its own UI, or the display is empty); use phone_screen with image.\n");
            else
            {
                sb.Append("Elements ([n] works as index in phone_tap / phone_long_press / phone_type / phone_scroll):\n");
                sb.Append(UiTree.Summarize(items.Take(200).ToList(), scale));
                if (items.Count > 200) sb.Append($"... {items.Count - 200} more elements not shown\n");
            }
        }
        return new PhoneResult(sb.ToString(), shot?.Jpeg);
    }

    /// <summary>Current size of a display without a screenshot: the AI display's fixed size, or the main screen's viewport.</summary>
    private async Task<(int W, int H)> SizeAsync(Target t, CancellationToken ct)
    {
        if (t.Virtual && _virtual?.Size is { } v) return v;
        var main = PhoneParsers.ParseMainSize(await _adb.ShellAsync("dumpsys input | grep 'Viewport INTERNAL'", ct).ConfigureAwait(false));
        if (main is { } m) return m;
        var shot = await CaptureAsync(t, true, ct).ConfigureAwait(false);
        return (shot.DeviceWidth, shot.DeviceHeight);
    }

    public Task<PhoneResult> ScreenAsync(string? display, bool includeImage, bool includeElements, CancellationToken ct) => Locked(async () =>
    {
        var t = await TargetAsync(display, ct).ConfigureAwait(false);
        return await ObserveAsync(t, includeImage, includeElements, settle: false, null, ct).ConfigureAwait(false);
    }, ct);

    // ---------------- input ----------------

    private async Task<ScreenState> StateAsync(Target t, CancellationToken ct)
    {
        if (_screens.TryGetValue(t.Virtual, out var s)) return s;
        await ObserveAsync(t, false, true, false, null, ct).ConfigureAwait(false); // first action on this display: look first
        return _screens[t.Virtual];
    }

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

    /// <summary>Runs an action on a display, then returns the settled screen (elements; image only on request).</summary>
    private Task<PhoneResult> ActAsync(string? display, bool includeImage, CancellationToken ct, Func<Target, ScreenState, Task<string>> action)
        => Locked(async () =>
        {
            var t = await TargetAsync(display, ct).ConfigureAwait(false);
            var s = await StateAsync(t, ct).ConfigureAwait(false);
            string done = await action(t, s).ConfigureAwait(false);
            return await ObserveAsync(t, includeImage, true, settle: true, done, ct).ConfigureAwait(false);
        }, ct);

    public Task<PhoneResult> TapAsync(int? index, double? x, double? y, string? display, bool includeImage, CancellationToken ct)
        => ActAsync(display, includeImage, ct, async (t, s) =>
        {
            var (dx, dy) = Resolve(s, index, x, y);
            await _adb.ShellAsync($"{t.Input}tap {dx} {dy}", ct).ConfigureAwait(false);
            return $"Tapped {Where(s, index, dx, dy)}.";
        });

    public Task<PhoneResult> LongPressAsync(int? index, double? x, double? y, int durationMs, string? display, bool includeImage, CancellationToken ct)
        => ActAsync(display, includeImage, ct, async (t, s) =>
        {
            var (dx, dy) = Resolve(s, index, x, y);
            int ms = Math.Clamp(durationMs, 300, 5000);
            await _adb.ShellAsync($"{t.Input}swipe {dx} {dy} {dx} {dy} {ms}", ct).ConfigureAwait(false);
            return $"Long-pressed {Where(s, index, dx, dy)} for {ms} ms.";
        });

    public Task<PhoneResult> SwipeAsync(double x1, double y1, double x2, double y2, int durationMs, string? display, bool includeImage, CancellationToken ct)
        => ActAsync(display, includeImage, ct, async (t, s) =>
        {
            var (ax, ay) = Scaling.ToDevice(x1, y1, s.Scale, s.DeviceWidth, s.DeviceHeight);
            var (bx, by) = Scaling.ToDevice(x2, y2, s.Scale, s.DeviceWidth, s.DeviceHeight);
            int ms = Math.Clamp(durationMs, 50, 5000);
            await _adb.ShellAsync($"{t.Input}swipe {ax} {ay} {bx} {by} {ms}", ct).ConfigureAwait(false);
            return $"Swiped from ({x1:F0},{y1:F0}) to ({x2:F0},{y2:F0}) in {ms} ms.";
        });

    public Task<PhoneResult> ScrollAsync(string direction, double amount, int? index, string? display, bool includeImage, CancellationToken ct)
        => ActAsync(display, includeImage, ct, async (t, s) =>
        {
            int? cx = null, cy = null;
            if (index != null) (cx, cy) = Resolve(s, index, null, null);
            var (x1, y1, x2, y2) = Scaling.ScrollSwipe(direction, amount, s.DeviceWidth, s.DeviceHeight, cx, cy);
            await _adb.ShellAsync($"{t.Input}swipe {x1} {y1} {x2} {y2} 400", ct).ConfigureAwait(false);
            return $"Scrolled {direction}.";
        });

    public Task<PhoneResult> TypeAsync(string text, bool submit, int? index, string? display, bool includeImage, CancellationToken ct)
        => ActAsync(display, includeImage, ct, async (t, s) =>
        {
            if (index != null)
            {
                var (dx, dy) = Resolve(s, index, null, null);
                await _adb.ShellAsync($"{t.Input}tap {dx} {dy}", ct).ConfigureAwait(false);
                await Task.Delay(400, ct).ConfigureAwait(false);
            }
            string how = "";
            if (text.Length > 0) how = await TextChannel(t).TypeAsync(text, Config.RestoreClipboard, ct).ConfigureAwait(false);
            if (submit)
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
                await _adb.ShellAsync($"{t.Input}keyevent KEYCODE_ENTER", ct).ConfigureAwait(false);
            }
            return $"Typed {text.Length} characters{(how.Length > 0 ? $" ({how})" : "")}{(submit ? " and pressed Enter" : "")}.";
        });

    public static readonly IReadOnlyDictionary<string, string> Keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["back"] = "KEYCODE_BACK", ["home"] = "KEYCODE_HOME", ["recents"] = "KEYCODE_APP_SWITCH",
        ["wake"] = "KEYCODE_WAKEUP", ["sleep"] = "KEYCODE_SLEEP", ["power"] = "KEYCODE_POWER",
        ["volume_up"] = "KEYCODE_VOLUME_UP", ["volume_down"] = "KEYCODE_VOLUME_DOWN", ["mute"] = "KEYCODE_VOLUME_MUTE",
        ["enter"] = "KEYCODE_ENTER", ["delete"] = "KEYCODE_DEL", ["tab"] = "KEYCODE_TAB",
        ["notifications"] = "KEYCODE_NOTIFICATION",
    };

    /// <summary>Keys that belong to the whole phone, not one display (sent without -d).</summary>
    private static readonly HashSet<string> GlobalKeys =
        ["KEYCODE_WAKEUP", "KEYCODE_SLEEP", "KEYCODE_POWER", "KEYCODE_VOLUME_UP", "KEYCODE_VOLUME_DOWN", "KEYCODE_VOLUME_MUTE", "KEYCODE_NOTIFICATION"];

    public Task<PhoneResult> KeyAsync(string key, int repeat, string? display, bool includeImage, CancellationToken ct)
        => ActAsync(display, includeImage, ct, async (t, s) =>
        {
            if (!Keys.TryGetValue(key.Trim(), out string? code))
                throw new PhoneException("Unknown key. Use one of: " + string.Join(", ", Keys.Keys));
            repeat = Math.Clamp(repeat, 1, 20);
            string prefix = GlobalKeys.Contains(code) ? "input " : t.Input;
            await _adb.ShellAsync(prefix + "keyevent " + string.Join(' ', Enumerable.Repeat(code, repeat)), ct).ConfigureAwait(false);
            return $"Pressed {key}{(repeat > 1 ? $" ×{repeat}" : "")}.";
        });

    // ---------------- apps and settings ----------------

    private async Task<List<AppEntry>> AppsAsync(bool refresh, CancellationToken ct)
    {
        if (_apps != null && !refresh) return _apps;
        string server = _serverPath ?? throw new PhoneException("scrcpy-server not found; app labels are unavailable. Use a package name.");
        string serial = await _adb.SerialAsync(ct).ConfigureAwait(false);
        await _adb.RunRawAsync(["-s", serial, "push", server, ScrcpyChannel.DevicePath], TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        string output = await _adb.ShellAsync(
            $"CLASSPATH={ScrcpyChannel.DevicePath} app_process / com.genymobile.scrcpy.Server {ScrcpyChannel.ServerVersion} " +
            "list_apps=true video=false audio=false control=false log_level=info", ct, 60).ConfigureAwait(false);
        var apps = PhoneParsers.ParseApps(output);
        if (apps.Count == 0) throw new PhoneException("could not list apps: " + output.Trim()[..Math.Min(300, output.Trim().Length)]);
        return _apps = apps;
    }

    public Task<PhoneResult> ListAppsAsync(string? query, CancellationToken ct) => Locked(async () =>
    {
        var apps = await AppsAsync(refresh: true, ct).ConfigureAwait(false);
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
            $"cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.LAUNCHER {package}", ct).ConfigureAwait(false));

    public Task<PhoneResult> OpenAppAsync(string app, string? display, bool includeImage, CancellationToken ct) => Locked(async () =>
    {
        var apps = await AppsAsync(refresh: false, ct).ConfigureAwait(false);
        var (match, candidates) = PhoneParsers.FindApp(apps, app);
        if (match == null)
        {
            apps = await AppsAsync(refresh: true, ct).ConfigureAwait(false); // maybe newly installed
            (match, candidates) = PhoneParsers.FindApp(apps, app);
        }
        if (match == null)
            throw new PhoneException(candidates.Count == 0
                ? $"No app matches '{app}'. Use phone_list_apps to see the names."
                : $"'{app}' matches several apps: " + string.Join(", ", candidates.Take(10).Select(c => $"{c.Label} ({c.Package})")));
        string component = await LauncherActivityAsync(match.Package, ct).ConfigureAwait(false)
            ?? throw new PhoneException($"{match.Package} has no launcher activity.");
        var t = await TargetAsync(display, ct).ConfigureAwait(false);
        string outp = await _adb.ShellAsync($"am start --display {t.DisplayId} {Flags(t)} -n {component}", ct).ConfigureAwait(false);
        if (outp.Contains("Error", StringComparison.Ordinal)) throw new PhoneException($"Could not start {component}: {outp.Trim()}");
        return await ObserveAsync(t, includeImage, true, settle: true, $"Opened {match.Label} ({match.Package}).", ct).ConfigureAwait(false);
    }, ct);

    public Task<PhoneResult> OpenSettingsAsync(string page, string? package, string? display, bool includeImage, CancellationToken ct) => Locked(async () =>
    {
        var t = await TargetAsync(display, ct).ConfigureAwait(false);
        string args = SettingsPages.AmArguments(page, package, multipleTask: t.Virtual)
            ?? throw new PhoneException("Unknown page. Use one of: " + string.Join(", ", SettingsPages.Actions.Keys));
        string outp = await _adb.ShellAsync($"am start --display {t.DisplayId} {args}", ct).ConfigureAwait(false);
        if (outp.Contains("Error", StringComparison.Ordinal)) throw new PhoneException($"This phone has no '{page}' settings screen: {outp.Trim()}");
        return await ObserveAsync(t, includeImage, true, settle: true, $"Opened settings page '{page}'.", ct).ConfigureAwait(false);
    }, ct);

    /// <summary>Moves the app on the AI display to the user's screen, or starts it there when moving fails.</summary>
    public Task<PhoneResult> ShowToUserAsync(bool includeImage, CancellationToken ct) => Locked(async () =>
    {
        if (_virtual?.DisplayId is not int vid || !(await TopsAsync(ct).ConfigureAwait(false)).TryGetValue(vid, out var top))
            throw new PhoneException("Nothing is open on the AI display.");
        string how;
        string outp = await _adb.ShellAsync($"am display move-stack {top.TaskId} 0", ct).ConfigureAwait(false);
        await Task.Delay(500, ct).ConfigureAwait(false);
        if ((await TopsAsync(ct).ConfigureAwait(false)).TryGetValue(0, out var mainTop) && mainTop.Package == top.Package)
            how = $"Moved {top.Package}, with its current page, to the user's screen.";
        else
        {
            string component = await LauncherActivityAsync(top.Package, ct).ConfigureAwait(false)
                ?? throw new PhoneException($"Could not move {top.Package} to the user's screen: {outp.Trim()}");
            await _adb.ShellAsync($"am start --display 0 -f 0x10000000 -n {component}", ct).ConfigureAwait(false);
            how = $"Could not move {top.Package}, so it was started on the user's screen (its current page may not carry over).";
        }
        var t = await TargetAsync("main", ct).ConfigureAwait(false);
        return await ObserveAsync(t, includeImage, true, settle: true, how + " Tools now act on the main screen.", ct).ConfigureAwait(false);
    }, ct);

    // ---------------- status ----------------

    public Task<PhoneResult> StatusAsync(CancellationToken ct) => Locked(async () =>
    {
        await _adb.SerialAsync(ct).ConfigureAwait(false);
        var model = _adb.ShellAsync("getprop ro.product.model", ct);
        var maker = _adb.ShellAsync("getprop ro.product.manufacturer", ct);
        var release = _adb.ShellAsync("getprop ro.build.version.release", ct);
        var battery = _adb.ShellAsync("dumpsys battery", ct);
        var power = _adb.ShellAsync("dumpsys power | grep -m1 mWakefulness=", ct);
        var tops = await TopsAsync(ct).ConfigureAwait(false);
        var b = PhoneParsers.ParseBattery(await battery.ConfigureAwait(false));
        var sb = new StringBuilder("Connected over USB (adb).\n");
        sb.Append($"Device: {(await maker.ConfigureAwait(false)).Trim()} {(await model.ConfigureAwait(false)).Trim()}, Android {(await release.ConfigureAwait(false)).Trim()}\n");
        sb.Append(b == null ? "Battery: unknown\n" : $"Battery: {b.Level}% ({b.Status}, {b.Power})\n");
        sb.Append("Phone screen: ").Append(PhoneParsers.ParseAwake(await power.ConfigureAwait(false)) switch { true => "on", false => "off", _ => "unknown" }).Append('\n');
        sb.Append("User's screen app: ").Append(tops.TryGetValue(0, out var m) ? m.Package : "unknown").Append('\n');
        sb.Append("AI display: ").Append(_virtual?.DisplayId is int v
            ? $"open (display {v}, app {(tops.TryGetValue(v, out var a) ? a.Package : "none")})"
            : "not created yet (created on first use)").Append('\n');
        sb.Append($"Tools act on: {_current}\n");
        sb.Append($"Typing: {(_serverPath != null ? "ASCII as key events, other text by clipboard paste" : "unavailable (scrcpy-server missing)")}\n");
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
        if (_virtual != null) await _virtual.DisposeAsync().ConfigureAwait(false);
        if (_mainText != null) await _mainText.DisposeAsync().ConfigureAwait(false);
    }
}
