using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Twinput.Mcp;

/// <summary>
/// A private scrcpy-server instance used only for its clipboard messages (SET_CLIPBOARD with paste, GET_CLIPBOARD),
/// which is how phone_type enters Korean and other non-ASCII text (`adb shell input text` is ASCII-only).
///
/// It can run next to the Twinput tray app's own scrcpy server because nothing is shared:
/// - its own scid, so its own abstract socket (scrcpy_%08x) and its own adb forward port;
/// - its own jar path on the phone. scrcpy-server deletes its jar right after it starts, so pushing to the tray
///   app's path while that app is starting could break it;
/// - video, audio, UHID devices and clipboard auto-sync are all off, so it creates no input devices and never
///   touches the clipboard on its own.
/// </summary>
internal sealed partial class ClipboardChannel(Adb adb, string serverPath, Action<string> log) : IAsyncDisposable
{
    public const string ServerVersion = "5.0.1";
    public const string DevicePath = "/data/local/tmp/twinput-mcp-scrcpy-server.jar";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _server;
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private Task? _reader;
    private int _port;
    private ulong _sequence;
    private TaskCompletionSource<ulong>? _ack;
    private TaskCompletionSource<string?>? _clipboard;

    /// <summary>Puts <paramref name="text"/> on the phone clipboard and pastes it into the focused field.</summary>
    public async Task PasteAsync(string text, bool restoreClipboard, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureStartedAsync(ct).ConfigureAwait(false);
            string? previous = restoreClipboard ? await ReadClipboardAsync(ct).ConfigureAwait(false) : null;
            await SetAsync(text, paste: true, ct).ConfigureAwait(false);
            if (previous != null)
            {
                await Task.Delay(400, ct).ConfigureAwait(false); // the paste key is handled asynchronously by the app
                await SetAsync(previous, paste: false, ct).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidDataException)
        {
            await StopAsync().ConfigureAwait(false); // next call starts a fresh server
            throw new PhoneException("text input channel failed: " + e.Message);
        }
        finally { _gate.Release(); }
    }

    private async Task SetAsync(string text, bool paste, CancellationToken ct)
    {
        ulong seq = ++_sequence;
        _ack = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _stream!.WriteAsync(ScrcpyMessages.SetClipboard(seq, text, paste), ct).ConfigureAwait(false);
        var done = await Task.WhenAny(_ack.Task, Task.Delay(3000, ct)).ConfigureAwait(false);
        if (done != _ack.Task) throw new PhoneException("the phone did not confirm the clipboard change within 3 s");
    }

    /// <summary>Current phone clipboard text, or null when empty or not answered within 1 s.</summary>
    private async Task<string?> ReadClipboardAsync(CancellationToken ct)
    {
        _clipboard = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _stream!.WriteAsync(ScrcpyMessages.GetClipboard(), ct).ConfigureAwait(false);
        var done = await Task.WhenAny(_clipboard.Task, Task.Delay(1000, ct)).ConfigureAwait(false);
        return done == _clipboard.Task ? _clipboard.Task.Result : null;
    }

    private async Task EnsureStartedAsync(CancellationToken ct)
    {
        if (_stream != null && _server is { HasExited: false } && _reader is { IsCompleted: false }) return;
        await StopAsync().ConfigureAwait(false);

        var (pushCode, pushOut) = await adb.RunRawAsync(["-s", await adb.SerialAsync(ct).ConfigureAwait(false), "push", serverPath, DevicePath],
            TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        if (pushCode != 0) throw new PhoneException("could not copy scrcpy-server to the phone: " + pushOut.Trim());

        int scid = Random.Shared.Next(1, int.MaxValue);
        string scidHex = scid.ToString("x8", CultureInfo.InvariantCulture);
        string forward = await adb.RunAsync(["forward", "tcp:0", "localabstract:scrcpy_" + scidHex], ct).ConfigureAwait(false);
        if (!int.TryParse(forward.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _port))
            throw new PhoneException("adb forward failed: " + forward.Trim());

        _server = await adb.StartLongAsync(
        [
            "shell", "CLASSPATH=" + DevicePath, "app_process", "/", "com.genymobile.scrcpy.Server", ServerVersion,
            "scid=" + scidHex, "log_level=warn", "video=false", "audio=false", "control=true", "tunnel_forward=true",
            "send_device_meta=false", "send_dummy_byte=true", "clipboard_autosync=false", "cleanup=true", "power_on=false",
        ], line => log("scrcpy: " + line), ct).ConfigureAwait(false);

        // adb forward accepts a TCP connection even before the server listens and then closes it, so the dummy byte
        // the server sends is the real "connected" signal.
        var dummy = new byte[1];
        for (int attempt = 0; attempt < 50; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (_server.HasExited) throw new PhoneException("scrcpy-server exited at start (exit code " + _server.ExitCode + ")");
            var tcp = new TcpClient { NoDelay = true };
            try
            {
                await tcp.ConnectAsync(IPAddress.Loopback, _port, ct).ConfigureAwait(false);
                var s = tcp.GetStream();
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(500);
                if (await s.ReadAsync(dummy, t.Token).ConfigureAwait(false) == 1)
                {
                    _tcp = tcp;
                    _stream = s;
                    _reader = Task.Run(ReadLoopAsync, CancellationToken.None);
                    log($"text channel ready (scid {scidHex}, port {_port})");
                    return;
                }
            }
            catch (Exception e) when (e is SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested) { }
            tcp.Dispose();
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        throw new PhoneException("could not connect to scrcpy-server on the phone");
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (_stream != null)
            {
                var msg = await ScrcpyMessages.ReadAsync(_stream, CancellationToken.None).ConfigureAwait(false);
                if (msg == null) break;
                if (msg.Value.Type == ScrcpyMessages.DeviceAckClipboard) _ack?.TrySetResult(msg.Value.Sequence);
                else if (msg.Value.Type == ScrcpyMessages.DeviceClipboard) _clipboard?.TrySetResult(msg.Value.Text);
            }
        }
        catch (Exception e) { log("text channel closed: " + e.Message); }
    }

    private async Task StopAsync()
    {
        try { _stream?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _stream = null;
        _tcp = null;
        Adb.TryKill(_server);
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
