using System.Globalization;
using System.Text;

namespace Twinput.Mcp;

/// <summary>What the last phone_screen saw; taps by number and image coordinates refer to it.</summary>
internal sealed record ScreenState(int DeviceWidth, int DeviceHeight, double Scale, List<UiNode> Items, string? Package);

/// <summary>A tool result: text, plus an optional JPEG.</summary>
public sealed record PhoneResult(string Text, byte[]? Jpeg = null);

/// <summary>All phone operations behind the MCP tools (one instance per server process).</summary>
public sealed class PhoneSession : IAsyncDisposable
{
    public McpConfig Config { get; }
    public string ConfigSource { get; }
    private readonly Adb _adb;
    private readonly ClipboardChannel? _clipboard;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ScreenState? _screen;
    private List<AppEntry>? _apps;

    public PhoneSession()
    {
        (Config, ConfigSource) = McpConfig.Load();
        _adb = new Adb(Adb.Locate());
        string? server = Adb.LocateScrcpyServer();
        if (server != null) _clipboard = new ClipboardChannel(_adb, server, Log);
        Log($"adb: {_adb.AdbPath}; scrcpy-server: {server ?? "not found (Korean typing unavailable)"}; config: {ConfigSource}");
    }

    public static void Log(string message) => Console.Error.WriteLine($"[twinput-mcp {DateTime.Now:HH:mm:ss}] {message}");

    private async Task<T> Locked<T>(Func<Task<T>> body, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await body().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    // ---------------- reading ----------------

    public async Task<string?> ForegroundPackageAsync(CancellationToken ct)
        => PhoneParsers.ParseForegroundPackage(await _adb.ShellAsync("dumpsys window | grep -E 'mCurrentFocus|mFocusedApp'", ct).ConfigureAwait(false));

    public Task<PhoneResult> ScreenAsync(bool includeImage, bool includeElements, CancellationToken ct) => Locked(async () =>
    {
        var pkgTask = ForegroundPackageAsync(ct);
        var rotTask = _adb.ShellAsync("dumpsys display | grep -m1 mCurrentOrientation", ct);
        var awakeTask = _adb.ShellAsync("dumpsys power | grep -m1 mWakefulness=", ct);
        string? displayId = PhoneParsers.ParseActiveDisplayId(
            await _adb.ShellAsync("dumpsys input | grep 'Viewport INTERNAL'", ct).ConfigureAwait(false));
        byte[] png = PhoneParsers.TrimToPng(await _adb.ExecOutBytesAsync(
            displayId != null ? $"screencap -d {displayId} -p" : "screencap -p", ct).ConfigureAwait(false));
        var shot = ScreenImage.FromPng(png, Config.ScreenshotMaxSide, Config.ScreenshotQuality);

        List<UiNode> items = [];
        string? uiError = null;
        if (includeElements)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                string xml = await _adb.RunAsync(["exec-out", "uiautomator dump /dev/tty"], ct, 30).ConfigureAwait(false);
                if (xml.Contains("<hierarchy", StringComparison.Ordinal))
                {
                    try { items = UiTree.Interesting(UiTree.Parse(xml), shot.DeviceWidth, shot.DeviceHeight); uiError = null; }
                    catch (Exception e) { uiError = "could not parse the element list: " + e.Message; }
                    break;
                }
                uiError = xml.Contains("idle state", StringComparison.Ordinal)
                    ? "element list unavailable: the screen never became idle (video or animation playing); use the screenshot"
                    : "element list unavailable: " + xml.Trim();
                await Task.Delay(300, ct).ConfigureAwait(false);
            }
        }

        string? pkg = await pkgTask.ConfigureAwait(false);
        int? rotation = PhoneParsers.ParseRotation(await rotTask.ConfigureAwait(false));
        bool? awake = PhoneParsers.ParseAwake(await awakeTask.ConfigureAwait(false));
        _screen = new ScreenState(shot.DeviceWidth, shot.DeviceHeight, shot.Scale, items, pkg);

        var sb = new StringBuilder();
        string? rule = Blocklist.Match(Config, pkg);
        sb.Append("Foreground app: ").Append(pkg ?? "unknown");
        if (rule != null) sb.Append("  [BLOCKED financial app: taps and typing are refused]");
        sb.Append('\n');
        sb.Append(CultureInfo.InvariantCulture, $"Screen: {shot.DeviceWidth}x{shot.DeviceHeight} px, rotation {(rotation is int r ? r * 90 + "°" : "unknown")}, ")
          .Append(awake switch { true => "screen on", false => "screen OFF (use phone_key wake)", _ => "screen state unknown" }).Append('\n');
        sb.Append(CultureInfo.InvariantCulture, $"Screenshot: {shot.ImageWidth}x{shot.ImageHeight}. All coordinates in this tool set use screenshot pixels.\n");
        if (shot.BlackFraction > 0.98)
            sb.Append(awake == false
                ? "The screenshot is black because the screen is off.\n"
                : "The screenshot is black: this app probably blocks screen capture (FLAG_SECURE). Rely on the element list, or ask the user.\n");
        if (includeElements)
        {
            if (uiError != null) sb.Append(uiError).Append('\n');
            else
            {
                sb.Append("Elements ([n] can be passed as index to phone_tap / phone_long_press / phone_type):\n");
                sb.Append(UiTree.Summarize(items.Take(200).ToList(), shot.Scale));
                if (items.Count > 200) sb.Append($"... {items.Count - 200} more elements not shown\n");
            }
        }
        return new PhoneResult(sb.ToString(), includeImage ? shot.Jpeg : null);
    }, ct);

    // ---------------- input ----------------

    private ScreenState RequireScreen()
        => _screen ?? throw new PhoneException("Call phone_screen first: coordinates and element numbers refer to the last screenshot.");

    /// <summary>Refuses input while a blocklisted app is in the foreground.</summary>
    private async Task GuardAsync(CancellationToken ct)
    {
        string? pkg = await ForegroundPackageAsync(ct).ConfigureAwait(false);
        if (Blocklist.Match(Config, pkg) is string rule)
            throw new PhoneException($"Refused: the foreground app {pkg} is on the financial-app blocklist ({rule}). " +
                                     "Ask the user to do this step themselves.");
    }

    private (int X, int Y) Resolve(ScreenState s, int? index, double? x, double? y)
    {
        if (index is int i)
        {
            if (i < 1 || i > s.Items.Count) throw new PhoneException($"Element {i} does not exist in the last phone_screen (1..{s.Items.Count}).");
            return (s.Items[i - 1].CenterX, s.Items[i - 1].CenterY);
        }
        if (x is double ix && y is double iy) return Scaling.ToDevice(ix, iy, s.Scale, s.DeviceWidth, s.DeviceHeight);
        throw new PhoneException("Give either index, or both x and y.");
    }

    public Task<PhoneResult> TapAsync(int? index, double? x, double? y, CancellationToken ct) => Locked(async () =>
    {
        var s = RequireScreen();
        var (dx, dy) = Resolve(s, index, x, y);
        await GuardAsync(ct).ConfigureAwait(false);
        await _adb.ShellAsync($"input tap {dx} {dy}", ct).ConfigureAwait(false);
        return new PhoneResult($"Tapped {Where(s, index, dx, dy)}. Call phone_screen to see the result.");
    }, ct);

    public Task<PhoneResult> LongPressAsync(int? index, double? x, double? y, int durationMs, CancellationToken ct) => Locked(async () =>
    {
        var s = RequireScreen();
        var (dx, dy) = Resolve(s, index, x, y);
        await GuardAsync(ct).ConfigureAwait(false);
        int ms = Math.Clamp(durationMs, 300, 5000);
        await _adb.ShellAsync($"input swipe {dx} {dy} {dx} {dy} {ms}", ct).ConfigureAwait(false);
        return new PhoneResult($"Long-pressed {Where(s, index, dx, dy)} for {ms} ms.");
    }, ct);

    public Task<PhoneResult> SwipeAsync(double x1, double y1, double x2, double y2, int durationMs, CancellationToken ct) => Locked(async () =>
    {
        var s = RequireScreen();
        var (ax, ay) = Scaling.ToDevice(x1, y1, s.Scale, s.DeviceWidth, s.DeviceHeight);
        var (bx, by) = Scaling.ToDevice(x2, y2, s.Scale, s.DeviceWidth, s.DeviceHeight);
        await GuardAsync(ct).ConfigureAwait(false);
        int ms = Math.Clamp(durationMs, 50, 5000);
        await _adb.ShellAsync($"input swipe {ax} {ay} {bx} {by} {ms}", ct).ConfigureAwait(false);
        return new PhoneResult($"Swiped from ({x1:F0},{y1:F0}) to ({x2:F0},{y2:F0}) in {ms} ms.");
    }, ct);

    public Task<PhoneResult> ScrollAsync(string direction, double amount, int? index, CancellationToken ct) => Locked(async () =>
    {
        var s = RequireScreen();
        int? cx = null, cy = null;
        if (index != null) (cx, cy) = Resolve(s, index, null, null);
        var (x1, y1, x2, y2) = Scaling.ScrollSwipe(direction, amount, s.DeviceWidth, s.DeviceHeight, cx, cy);
        await GuardAsync(ct).ConfigureAwait(false);
        await _adb.ShellAsync($"input swipe {x1} {y1} {x2} {y2} 400", ct).ConfigureAwait(false);
        return new PhoneResult($"Scrolled {direction}. Call phone_screen to see the new content.");
    }, ct);

    public Task<PhoneResult> TypeAsync(string text, bool submit, int? index, CancellationToken ct) => Locked(async () =>
    {
        await GuardAsync(ct).ConfigureAwait(false);
        if (index != null)
        {
            var (dx, dy) = Resolve(RequireScreen(), index, null, null);
            await _adb.ShellAsync($"input tap {dx} {dy}", ct).ConfigureAwait(false);
            await Task.Delay(400, ct).ConfigureAwait(false);
        }
        if (text.Length > 0)
        {
            if (_clipboard != null) await _clipboard.PasteAsync(text, Config.RestoreClipboard, ct).ConfigureAwait(false);
            else if (text.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'))
                await _adb.ShellAsync("input text " + text, ct).ConfigureAwait(false);
            else throw new PhoneException("scrcpy-server was not found next to the server, so only letters and digits can be typed.");
        }
        if (submit)
        {
            await Task.Delay(200, ct).ConfigureAwait(false);
            await _adb.ShellAsync("input keyevent KEYCODE_ENTER", ct).ConfigureAwait(false);
        }
        return new PhoneResult($"Typed {text.Length} characters{(submit ? " and pressed Enter" : "")}. Call phone_screen to check the field.");
    }, ct);

    public static readonly IReadOnlyDictionary<string, string> Keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["back"] = "KEYCODE_BACK", ["home"] = "KEYCODE_HOME", ["recents"] = "KEYCODE_APP_SWITCH",
        ["wake"] = "KEYCODE_WAKEUP", ["sleep"] = "KEYCODE_SLEEP", ["power"] = "KEYCODE_POWER",
        ["volume_up"] = "KEYCODE_VOLUME_UP", ["volume_down"] = "KEYCODE_VOLUME_DOWN", ["mute"] = "KEYCODE_VOLUME_MUTE",
        ["enter"] = "KEYCODE_ENTER", ["delete"] = "KEYCODE_DEL", ["tab"] = "KEYCODE_TAB",
        ["notifications"] = "KEYCODE_NOTIFICATION",
    };

    public Task<PhoneResult> KeyAsync(string key, int repeat, CancellationToken ct) => Locked(async () =>
    {
        if (!Keys.TryGetValue(key.Trim(), out string? code))
            throw new PhoneException("Unknown key. Use one of: " + string.Join(", ", Keys.Keys));
        // Navigation and screen keys stay allowed in a blocked app so the model can leave it; editing keys do not.
        if (code is "KEYCODE_ENTER" or "KEYCODE_DEL" or "KEYCODE_TAB") await GuardAsync(ct).ConfigureAwait(false);
        repeat = Math.Clamp(repeat, 1, 20);
        await _adb.ShellAsync("input keyevent " + string.Join(' ', Enumerable.Repeat(code, repeat)), ct).ConfigureAwait(false);
        return new PhoneResult($"Pressed {key}{(repeat > 1 ? $" ×{repeat}" : "")}.");
    }, ct);

    // ---------------- apps ----------------

    private async Task<List<AppEntry>> AppsAsync(bool refresh, CancellationToken ct)
    {
        if (_apps != null && !refresh) return _apps;
        string server = Adb.LocateScrcpyServer() ?? throw new PhoneException("scrcpy-server not found; app labels are unavailable. Use a package name.");
        string serial = await _adb.SerialAsync(ct).ConfigureAwait(false);
        await _adb.RunRawAsync(["-s", serial, "push", server, ClipboardChannel.DevicePath], TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        string output = await _adb.ShellAsync(
            $"CLASSPATH={ClipboardChannel.DevicePath} app_process / com.genymobile.scrcpy.Server {ClipboardChannel.ServerVersion} " +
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
            sb.Append(a.Label).Append(" — ").Append(a.Package).Append(Blocklist.Match(Config, a.Package) != null ? "  [blocked]" : "").Append('\n');
        return new PhoneResult(sb.ToString());
    }, ct);

    public Task<PhoneResult> OpenAppAsync(string app, CancellationToken ct) => Locked(async () =>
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
        if (Blocklist.Match(Config, match.Package) is string rule)
            throw new PhoneException($"Refused: {match.Label} ({match.Package}) is on the financial-app blocklist ({rule}).");
        string outp = await _adb.ShellAsync($"monkey -p {match.Package} -c android.intent.category.LAUNCHER 1", ct).ConfigureAwait(false);
        if (!outp.Contains("Events injected: 1", StringComparison.Ordinal))
            throw new PhoneException($"Could not launch {match.Package}: {outp.Trim()}");
        await Task.Delay(1200, ct).ConfigureAwait(false);
        string? fg = await ForegroundPackageAsync(ct).ConfigureAwait(false);
        return new PhoneResult($"Opened {match.Label} ({match.Package}). Foreground now: {fg ?? "unknown"}. Call phone_screen to see it.");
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
        var fg = ForegroundPackageAsync(ct);
        var b = PhoneParsers.ParseBattery(await battery.ConfigureAwait(false));
        var sb = new StringBuilder("Connected over USB (adb).\n");
        sb.Append($"Device: {(await maker.ConfigureAwait(false)).Trim()} {(await model.ConfigureAwait(false)).Trim()}, Android {(await release.ConfigureAwait(false)).Trim()}\n");
        sb.Append(b == null ? "Battery: unknown\n" : $"Battery: {b.Level}% ({b.Status}, {b.Power})\n");
        sb.Append("Screen: ").Append(PhoneParsers.ParseAwake(await power.ConfigureAwait(false)) switch { true => "on", false => "off", _ => "unknown" }).Append('\n');
        sb.Append("Foreground app: ").Append(await fg.ConfigureAwait(false) ?? "unknown").Append('\n');
        sb.Append($"Korean/Unicode typing: {(_clipboard != null ? "available (scrcpy clipboard paste)" : "unavailable (scrcpy-server missing)")}\n");
        sb.Append($"Blocklist: {Config.BlockedPackages.Count} packages, {Config.BlockedPackagePrefixes.Count} prefixes ({ConfigSource})\n");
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
        if (_clipboard != null) await _clipboard.DisposeAsync().ConfigureAwait(false);
    }
}
