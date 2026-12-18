using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Twinput.Mcp;

/// <summary>
/// A private scrcpy-server instance (v5.0.1, Apache 2.0) used for two things:
/// - <b>AI display</b> (virtual mode): with <c>new_display=WxH/dpi</c> the server creates a virtual display that is
///   never shown on the phone. Apps the AI opens run there, so the user can keep using the phone. scrcpy only keeps the
///   display while it streams video, so the video socket is read and thrown away (1 fps, low bit rate).
/// - <b>Text input</b>: SET_CLIPBOARD with paste, for all text (key events would go through the keyboard app's layout).
///   The server injects into its own display: the virtual one in virtual mode, the main screen otherwise.
///
/// It runs next to the Twinput tray app's own scrcpy server because nothing is shared: its own scid (so its own
/// abstract socket and adb forward port) and its own jar path on the phone. scrcpy-server deletes its jar right after
/// starting, so pushing to the tray app's path while that app starts could break it. Clipboard auto-sync is off.
/// - <b>Mouse and keyboard</b> (<see cref="InputAsync"/>): UHID devices of its own, created on first use and removed
///   again after <see cref="DeviceIdle"/> without input (a connected hardware keyboard hides the phone's on-screen
///   keyboard, so it must not stay around). UHID ids are per connection, so the tray app's devices are not touched.
/// </summary>
internal sealed class ScrcpyChannel(Adb adb, string serverPath, Action<string> log, (int W, int H, int Dpi)? virtualDisplay, bool stayAwake = false) : IAsyncDisposable
{
    public const string ServerVersion = "5.0.1";
    public const string DevicePath = "/data/local/tmp/twinput-mcp-scrcpy-server.jar";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _server;
    private TcpClient? _videoTcp, _controlTcp;
    private NetworkStream? _control;
    private Task? _reader, _drain;
    private int _port;
    private ulong _sequence;
    private TaskCompletionSource<ulong>? _ack;
    private TaskCompletionSource<string?>? _clipboard;
    private TaskCompletionSource<int>? _displayId;

    public bool IsVirtual => virtualDisplay != null;

    /// <summary>Size of the AI display (virtual mode).</summary>
    public (int W, int H)? Size => virtualDisplay is { } v ? (v.W, v.H) : null;

    /// <summary>Logical id of the AI display (virtual mode), once started.</summary>
    public int? DisplayId { get; private set; }

    public bool IsRunning => _control != null && _server is { HasExited: false } && _reader is { IsCompleted: false };

    /// <summary>Running and, in virtual mode, the display exists and its video is being drained.</summary>
    public bool IsReady => IsRunning && (!IsVirtual || (DisplayId != null && _drain is { IsCompleted: false }));

    private Task? _starting;

    /// <summary>Longest a (re)start may take; it runs outside any tool budget, so it bounds itself.</summary>
    public static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Starts the server in the background (outside the tool budget: the first start takes 2-3 s) and returns the
    /// task. Callers wait for it only as long as their budget allows.
    /// </summary>
    public Task StartInBackground()
    {
        if (IsReady) return Task.CompletedTask;
        if (_starting is { IsCompleted: false }) return _starting;
        return _starting = Budget.Unbudgeted(async () =>
        {
            using var cts = new CancellationTokenSource(StartLimit);
            await _gate.WaitAsync(cts.Token).ConfigureAwait(false);
            try { await EnsureStartedAsync(cts.Token).ConfigureAwait(false); }
            finally { _gate.Release(); }
        });
    }

    /// <summary>
    /// Pastes <paramref name="text"/> into the focused field of this channel's display through the phone clipboard,
    /// which is restored afterwards when <paramref name="restoreClipboard"/> is set.
    /// </summary>
    /// <summary>One UHID report and the pause after it.</summary>
    public readonly record struct InputStep(ushort Device, byte[] Report, int PauseMs = 0);

    /// <summary>How long the UHID mouse and keyboard stay after the last input.</summary>
    public static TimeSpan DeviceIdle { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Wait after creating a UHID device: the phone drops reports sent before it has added the device.</summary>
    private const int CreateSettleMs = 350;

    private bool _keyboard, _mouse;
    private int _idleVersion;

    /// <summary>
    /// Sends UHID reports in order (main display only: hardware input goes to the focused display). Creates the
    /// mouse or keyboard first when needed. The pauses are bounded by the tool budget.
    /// </summary>
    public async Task InputAsync(IReadOnlyList<InputStep> steps, CancellationToken ct)
    {
        var wait = Budget.Cap(TimeSpan.FromSeconds(2));
        if (!await _gate.WaitAsync(wait, ct).ConfigureAwait(false))
            throw new StepTimeoutException("waiting for the input channel", wait);
        try
        {
            if (!IsReady) throw new PhoneException("The input channel is not running; call the tool again.");
            var token = Budget.Link(ct, out var owned);
            using var _ = owned;
            bool created = false;
            if (!_keyboard && steps.Any(s => s.Device == HidInput.KeyboardId))
            {
                await _control!.WriteAsync(ScrcpyMessages.UhidCreate(HidInput.KeyboardId, "Twinput AI keyboard", HidInput.KeyboardDescriptor), token).ConfigureAwait(false);
                _keyboard = created = true;
            }
            if (!_mouse && steps.Any(s => s.Device == HidInput.MouseId))
            {
                await _control!.WriteAsync(ScrcpyMessages.UhidCreate(HidInput.MouseId, "Twinput AI mouse", HidInput.MouseDescriptor), token).ConfigureAwait(false);
                _mouse = created = true;
            }
            if (created) await Budget.Delay(CreateSettleMs, token).ConfigureAwait(false);
            foreach (var step in steps)
            {
                await _control!.WriteAsync(ScrcpyMessages.UhidInput(step.Device, step.Report), token).ConfigureAwait(false);
                if (step.PauseMs > 0) await Budget.Delay(step.PauseMs, token).ConfigureAwait(false);
            }
            await _control!.FlushAsync(token).ConfigureAwait(false);
            ScheduleIdleRemoval();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new StepTimeoutException("mouse/keyboard input", TimeSpan.Zero);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
            await StopAsync().ConfigureAwait(false);
            throw new PhoneException("mouse/keyboard input channel failed: " + e.Message);
        }
        finally { _gate.Release(); }
    }

    private void ScheduleIdleRemoval()
    {
        int version = ++_idleVersion;
        _ = Task.Run(async () =>
        {
            await Task.Delay(DeviceIdle).ConfigureAwait(false);
            if (version != _idleVersion) return;
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (version != _idleVersion || _control == null) return;
                // Release anything still held before removing the devices.
                if (_keyboard)
                {
                    await _control.WriteAsync(ScrcpyMessages.UhidInput(HidInput.KeyboardId, HidInput.Keyboard(0))).ConfigureAwait(false);
                    await _control.WriteAsync(ScrcpyMessages.UhidDestroy(HidInput.KeyboardId)).ConfigureAwait(false);
                }
                if (_mouse)
                {
                    await _control.WriteAsync(ScrcpyMessages.UhidInput(HidInput.MouseId, HidInput.Mouse(0, 0))).ConfigureAwait(false);
                    await _control.WriteAsync(ScrcpyMessages.UhidDestroy(HidInput.MouseId)).ConfigureAwait(false);
                }
                _keyboard = _mouse = false;
            }
            catch (Exception e) { log("removing UHID devices failed: " + e.Message); }
            finally { _gate.Release(); }
        });
    }

    public async Task<string> TypeAsync(string text, bool restoreClipboard, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(Budget.Cap(TimeSpan.FromSeconds(2)), ct).ConfigureAwait(false))
            throw new StepTimeoutException("waiting for the text channel", Budget.Cap(TimeSpan.FromSeconds(2)));
        try
        {
            if (!IsReady) throw new PhoneException("The text input channel is not running; call the tool again.");
            var token = Budget.Link(ct, out var owned);
            using var _ = owned;
            // Every text goes through the clipboard, ASCII included: key events (INJECT_TEXT, `input text`) pass through
            // the keyboard app, and with the Korean layout active "USB A to C" came out as "ㅕ뉴 ㅁ 새 ㅊ" (measured).
            string? previous = restoreClipboard && Budget.Has(TimeSpan.FromSeconds(2)) ? await ReadClipboardAsync(token).ConfigureAwait(false) : null;
            await SetClipboardAsync(text, paste: true, token).ConfigureAwait(false);
            if (previous != null && Budget.Has(TimeSpan.FromMilliseconds(900)))
            {
                await Budget.Delay(400, ct).ConfigureAwait(false); // the paste key is handled asynchronously by the app
                await SetClipboardAsync(previous, paste: false, token).ConfigureAwait(false);
            }
            return "clipboard paste";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new StepTimeoutException("text input", TimeSpan.Zero);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidDataException)
        {
            await StopAsync().ConfigureAwait(false); // the next call starts a fresh server
            throw new PhoneException("text input channel failed: " + e.Message);
        }
        finally { _gate.Release(); }
    }

    private async Task SetClipboardAsync(string text, bool paste, CancellationToken ct)
    {
        ulong seq = ++_sequence;
        _ack = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _control!.WriteAsync(ScrcpyMessages.SetClipboard(seq, text, paste), ct).ConfigureAwait(false);
        var limit = Budget.Cap(TimeSpan.FromSeconds(3));
        var done = await Task.WhenAny(_ack.Task, Task.Delay(limit, ct)).ConfigureAwait(false);
        if (done != _ack.Task) throw new StepTimeoutException("clipboard confirmation from the phone", limit);
    }

    /// <summary>Current phone clipboard text, or null when empty or not answered within 1 s.</summary>
    private async Task<string?> ReadClipboardAsync(CancellationToken ct)
    {
        _clipboard = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _control!.WriteAsync(ScrcpyMessages.GetClipboard(), ct).ConfigureAwait(false);
        var done = await Task.WhenAny(_clipboard.Task, Task.Delay(Budget.Cap(TimeSpan.FromSeconds(1)), ct)).ConfigureAwait(false);
        return done == _clipboard.Task ? _clipboard.Task.Result : null;
    }

    private async Task EnsureStartedAsync(CancellationToken ct)
    {
        if (IsRunning && (!IsVirtual || _drain is { IsCompleted: false })) return;
        await StopAsync().ConfigureAwait(false);

        string serial = await adb.SerialAsync(ct).ConfigureAwait(false);
        var (pushCode, pushOut) = await adb.RunRawAsync(["-s", serial, "push", serverPath, DevicePath], TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        if (pushCode != 0) throw new PhoneException("could not copy scrcpy-server to the phone: " + pushOut.Trim());

        string scid = Random.Shared.Next(1, int.MaxValue).ToString("x8", CultureInfo.InvariantCulture);
        string forward = await adb.RunAsync(["forward", "tcp:0", "localabstract:scrcpy_" + scid], ct).ConfigureAwait(false);
        if (!int.TryParse(forward.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _port))
            throw new PhoneException("adb forward failed: " + forward.Trim());

        var args = new List<string>
        {
            "shell", "CLASSPATH=" + DevicePath, "app_process", "/", "com.genymobile.scrcpy.Server", ServerVersion,
            "scid=" + scid, "log_level=info", "audio=false", "control=true", "tunnel_forward=true",
            "send_device_meta=false", "send_dummy_byte=true", "clipboard_autosync=false", "cleanup=true", "power_on=false",
        };
        if (virtualDisplay is { } v)
            args.AddRange(["video=true", $"new_display={v.W}x{v.H}/{v.Dpi}", "max_fps=1", "video_bit_rate=200000",
                "send_frame_meta=false", "vd_destroy_content=true",
                // No system decorations: no launcher or task bar of its own. With them, creating the display made the
                // phone resolve a home activity for it, and an app registered as a secondary home (Termux:Widget on the
                // test phone) showed up on the user's screen.
                "vd_system_decorations=false"]);
        else
            args.Add("video=false");
        // stay_awake: the server sets stay_on_while_plugged_in and its separate clean-up process puts the old value
        // back when the server ends for any reason (the PC side closing the socket included).
        if (stayAwake) args.Add("stay_awake=true");

        _displayId = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        _server = await adb.StartLongAsync(args, line =>
        {
            if (PhoneParsers.ParseNewDisplayId(line) is int id) _displayId?.TrySetResult(id);
            if (line.Contains("ERROR", StringComparison.Ordinal) || line.Contains("WARN", StringComparison.Ordinal)) log("scrcpy: " + line);
        }, ct).ConfigureAwait(false);

        // With tunnel_forward the first connection gets the dummy byte. adb forward accepts connections before the
        // server listens and then closes them, so the dummy byte is the real "connected" signal.
        var first = await ConnectFirstAsync(ct).ConfigureAwait(false);
        if (IsVirtual)
        {
            _videoTcp = first;
            _controlTcp = new TcpClient { NoDelay = true };
            await _controlTcp.ConnectAsync(IPAddress.Loopback, _port, ct).ConfigureAwait(false);
            var video = _videoTcp.GetStream();
            _drain = Task.Run(async () =>
            {
                var buf = new byte[64 * 1024];
                try { while (await video.ReadAsync(buf, CancellationToken.None).ConfigureAwait(false) > 0) { } }
                catch (Exception) { /* closed */ }
            }, CancellationToken.None);
        }
        else _controlTcp = first;
        _control = _controlTcp.GetStream();
        _reader = Task.Run(ReadLoopAsync, CancellationToken.None);

        if (IsVirtual)
        {
            var done = await Task.WhenAny(_displayId.Task, Task.Delay(8000, ct)).ConfigureAwait(false);
            if (done != _displayId.Task) throw new PhoneException("scrcpy-server did not report the new virtual display");
            DisplayId = _displayId.Task.Result;
            log($"AI display ready: id {DisplayId}, {virtualDisplay!.Value.W}x{virtualDisplay.Value.H} (scid {scid})");
        }
        else log($"text channel ready (scid {scid})");
    }

    private async Task<TcpClient> ConnectFirstAsync(CancellationToken ct)
    {
        var dummy = new byte[1];
        for (int attempt = 0; attempt < 60; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (_server!.HasExited) throw new PhoneException("scrcpy-server exited at start (exit code " + _server.ExitCode + ")");
            var tcp = new TcpClient { NoDelay = true };
            try
            {
                await tcp.ConnectAsync(IPAddress.Loopback, _port, ct).ConfigureAwait(false);
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(500);
                if (await tcp.GetStream().ReadAsync(dummy, t.Token).ConfigureAwait(false) == 1) return tcp;
            }
            catch (Exception e) when (e is SocketException or IOException || e is OperationCanceledException && !ct.IsCancellationRequested) { }
            tcp.Dispose();
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        throw new PhoneException("could not connect to scrcpy-server on the phone");
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (_control != null)
            {
                var msg = await ScrcpyMessages.ReadAsync(_control, CancellationToken.None).ConfigureAwait(false);
                if (msg == null) break;
                if (msg.Value.Type == ScrcpyMessages.DeviceAckClipboard) _ack?.TrySetResult(msg.Value.Sequence);
                else if (msg.Value.Type == ScrcpyMessages.DeviceClipboard) _clipboard?.TrySetResult(msg.Value.Text);
            }
        }
        catch (Exception e) { log("scrcpy channel closed: " + e.Message); }
    }

    private async Task StopAsync()
    {
        foreach (var d in new IDisposable?[] { _control, _controlTcp, _videoTcp })
            try { d?.Dispose(); } catch { }
        _control = null;
        _controlTcp = _videoTcp = null;
        _keyboard = _mouse = false; // the server removes its UHID devices when it ends
        DisplayId = null;
        Adb.TryKill(_server); // closing the adb shell ends the server; vd_destroy_content closes the AI display's apps
        _server = null;
        if (_port != 0)
        {
            try
            {
                await adb.RunRawAsync(["forward", "--remove", "tcp:" + _port.ToString(CultureInfo.InvariantCulture)],
                    TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
            }
            catch { }
            _port = 0;
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
