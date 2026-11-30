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
/// - <b>Text input</b>: SET_CLIPBOARD with paste (any Unicode, e.g. Korean) and INJECT_TEXT (ASCII, no clipboard).
///   The server injects into its own display: the virtual one in virtual mode, the main screen otherwise.
///
/// It runs next to the Twinput tray app's own scrcpy server because nothing is shared: its own scid (so its own
/// abstract socket and adb forward port) and its own jar path on the phone. scrcpy-server deletes its jar right after
/// starting, so pushing to the tray app's path while that app starts could break it. No UHID devices are created and
/// clipboard auto-sync is off.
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
    /// Types <paramref name="text"/> into the focused field of this channel's display. ASCII goes through INJECT_TEXT
    /// (key events, clipboard untouched, no "copied" message); anything else is pasted through the clipboard, which is
    /// restored afterwards when <paramref name="restoreClipboard"/> is set.
    /// </summary>
    public async Task<string> TypeAsync(string text, bool restoreClipboard, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(Budget.Cap(TimeSpan.FromSeconds(2)), ct).ConfigureAwait(false))
            throw new StepTimeoutException("waiting for the text channel", Budget.Cap(TimeSpan.FromSeconds(2)));
        try
        {
            if (!IsReady) throw new PhoneException("The text input channel is not running; call the tool again.");
            var token = Budget.Link(ct, out var owned);
            using var _ = owned;
            if (ScrcpyMessages.IsInjectable(text))
            {
                foreach (var chunk in ScrcpyMessages.InjectTextChunks(text))
                    await _control!.WriteAsync(ScrcpyMessages.InjectText(chunk), token).ConfigureAwait(false);
                await Budget.Delay(Math.Min(1500, 50 + text.Length * 8), ct).ConfigureAwait(false); // key events are injected one by one
                return "key events";
            }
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
