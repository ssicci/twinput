using System.Diagnostics;

namespace Twinput.Mcp;

/// <summary>
/// Keeps the latest picture of the user's screen while the assistant is working, so an image costs no capture
/// (`screencap -p` took 1.4-1.8 s on the reference phone). The phone streams raw frames with
/// <c>screenrecord --output-format=frames</c> at the screenshot size; a frame arrives only when the screen changes, so
/// the latest frame is the current screen once no new frame has come for a moment, and the frame timing also tells
/// when the screen has settled.
///
/// scrcpy-server would send the same pictures only as H.264/H.265/AV1, which needs a video decoder this server does
/// not have; the raw frames need none. Each frame: a 20-byte header (the byte count of the rest of the frame, then
/// width, height, stride and bytes per pixel, all uint32 little-endian) and stride x height bytes of RGB888.
///
/// Runs only while tools are being called (stops <see cref="Linger"/> after the last one) and only for the main
/// screen. Any problem (no frames, other size or rotation, screen off) makes callers fall back to screencap.
/// </summary>
internal sealed class MainFrames(Adb adb, Action<string> log) : IAsyncDisposable
{
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(30);

    /// <summary>No new frame for this long: the screen has settled.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(250);

    internal sealed record Frame(byte[] Rgb, int Width, int Height, int Stride, long Ticks);

    private readonly object _lock = new();
    private Process? _process;
    private (int W, int H) _key;      // device size the stream was started for (rotation included)
    private (int W, int H) _size;     // requested frame size (even numbers)
    private Frame? _latest;
    private long _lastFrameTicks;
    private long _lastTouchTicks;
    private Timer? _timer;
    private int _frames;

    public static bool Disabled => Environment.GetEnvironmentVariable("TWINPUT_MCP_NO_FRAMES") == "1";

    /// <summary>Frames received since the stream started (tests and diagnostics).</summary>
    public int FrameCount => Volatile.Read(ref _frames);

    /// <summary>
    /// Called on every main-screen tool call with the device size of this moment: keeps the stream running for that
    /// size (restarting it when the size or rotation changed) and moves the stop time out.
    /// </summary>
    public void Touch(int deviceWidth, int deviceHeight, int imageWidth, int imageHeight)
    {
        if (Disabled) return;
        lock (_lock)
        {
            _lastTouchTicks = Stopwatch.GetTimestamp();
            _timer ??= new Timer(_ => StopIfIdle(), null, Linger, Linger);
            if (_process is { HasExited: false } && _key == (deviceWidth, deviceHeight)) return;
            StopLocked("size changed or not running");
            _key = (deviceWidth, deviceHeight);
            _size = ((imageWidth + 1) & ~1, (imageHeight + 1) & ~1);
            _latest = null;
            _frames = 0;
        }
        _ = Budget.Unbudgeted(StartAsync);
    }

    private async Task StartAsync()
    {
        (int W, int H) size;
        lock (_lock) size = _size;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var p = await adb.StartStreamAsync(
                ["exec-out", $"screenrecord --output-format=frames --size {size.W}x{size.H} --time-limit 0 -"],
                line => log("screen frames: " + line), cts.Token).ConfigureAwait(false);
            lock (_lock)
            {
                if (_process is { HasExited: false } || _size != size) { Kill(p); return; } // superseded meanwhile
                _process = p;
            }
            _ = Task.Run(() => ReadLoop(p, size));
        }
        catch (Exception e) when (e is PhoneException or IOException or InvalidOperationException or OperationCanceledException)
        {
            log("screen frames could not start: " + e.Message);
        }
    }

    private void ReadLoop(Process p, (int W, int H) size)
    {
        try
        {
            ReadFrames(p.StandardOutput.BaseStream, f =>
            {
                lock (_lock)
                {
                    if (_process != p) return false;
                    _latest = f;
                    _lastFrameTicks = f.Ticks;
                    _frames++;
                    return true;
                }
            }, log);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        lock (_lock)
        {
            if (_process == p) { _process = null; _latest = null; }
        }
        Kill(p);
    }

    /// <summary>
    /// Reads frames until the stream ends, a header is wrong, or <paramref name="onFrame"/> returns false. The first
    /// header field counts the rest of the header (16 bytes) plus the pixels.
    /// </summary>
    internal static void ReadFrames(Stream stream, Func<Frame, bool> onFrame, Action<string> log)
    {
        var header = new byte[20];
        while (ReadExactly(stream, header))
        {
            int bytes = BitConverter.ToInt32(header, 0) - 16, w = BitConverter.ToInt32(header, 4), h = BitConverter.ToInt32(header, 8);
            int stride = BitConverter.ToInt32(header, 12), bpp = BitConverter.ToInt32(header, 16);
            if (bpp != 3 || w <= 0 || h <= 0 || stride < w * 3 || bytes != stride * h || bytes > 64 * 1024 * 1024)
            {
                log($"screen frames: unexpected header ({w}x{h}, stride {stride}, {bpp} bytes per pixel), stopped");
                return;
            }
            var rgb = new byte[bytes];
            if (!ReadExactly(stream, rgb)) return;
            if (!onFrame(new Frame(rgb, w, h, stride, Stopwatch.GetTimestamp()))) return;
        }
    }

    private static bool ReadExactly(Stream s, byte[] buf)
    {
        int got = 0;
        while (got < buf.Length)
        {
            int n = s.Read(buf, got, buf.Length - got);
            if (n <= 0) return false;
            got += n;
        }
        return true;
    }

    /// <summary>Whether the stream runs for this device size and has a frame.</summary>
    public bool HasFrameFor(int deviceWidth, int deviceHeight)
    {
        lock (_lock) return _process is { HasExited: false } && _key == (deviceWidth, deviceHeight) && _latest != null;
    }

    /// <summary>
    /// The latest frame for this device size, once the screen has settled: waits while frames keep arriving, up to
    /// <paramref name="maxWait"/> (after that the latest frame is taken anyway, as a screencap would be). Null when the
    /// stream is not running for this size or has no frame yet.
    /// </summary>
    public async Task<Frame?> SettledFrameAsync(int deviceWidth, int deviceHeight, TimeSpan maxWait, CancellationToken ct)
    {
        var until = Stopwatch.GetTimestamp() + (long)(maxWait.TotalSeconds * Stopwatch.Frequency);
        while (true)
        {
            Frame? f;
            long sinceLast;
            lock (_lock)
            {
                if (_process is not { HasExited: false } || _key != (deviceWidth, deviceHeight) || _latest == null) return null;
                f = _latest;
                sinceLast = Stopwatch.GetTimestamp() - _lastFrameTicks;
            }
            long quiet = (long)(Quiet.TotalSeconds * Stopwatch.Frequency);
            if (sinceLast >= quiet || Stopwatch.GetTimestamp() >= until) return f;
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(0.02, (quiet - sinceLast) / (double)Stopwatch.Frequency)), ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits until the screen has settled: no new frame for <see cref="Quiet"/>, at least <paramref name="minWait"/>
    /// after now (so a change an action just caused has time to show up), at most <paramref name="maxWait"/>. Returns
    /// whether it settled, or null when the stream cannot tell (not running for this size).
    /// </summary>
    public async Task<bool?> WaitSettledAsync(int deviceWidth, int deviceHeight, TimeSpan minWait, TimeSpan maxWait, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        long min = start + (long)(minWait.TotalSeconds * Stopwatch.Frequency);
        long max = start + (long)(maxWait.TotalSeconds * Stopwatch.Frequency);
        long quiet = (long)(Quiet.TotalSeconds * Stopwatch.Frequency);
        while (true)
        {
            long now = Stopwatch.GetTimestamp(), last;
            lock (_lock)
            {
                if (_process is not { HasExited: false } || _key != (deviceWidth, deviceHeight) || _latest == null) return null;
                last = _lastFrameTicks;
            }
            if (now >= min && now - last >= quiet) return true;
            if (now >= max) return false;
            await Task.Delay(30, ct).ConfigureAwait(false);
        }
    }

    private void StopIfIdle()
    {
        lock (_lock)
        {
            if (_process == null) return;
            if (Stopwatch.GetTimestamp() - _lastTouchTicks < (long)(Linger.TotalSeconds * Stopwatch.Frequency)) return;
            StopLocked("idle");
        }
    }

    private void StopLocked(string why)
    {
        var p = _process;
        _process = null;
        _latest = null;
        if (p != null)
        {
            log($"screen frames stopped ({why})");
            Kill(p);
            // The phone-side process notices the closed stream only at its next frame; stop it now.
            _ = Budget.Unbudgeted(async () =>
            {
                try { await adb.ShellAsync("pkill -f 'screenrecord --output-format=frames'", CancellationToken.None, 3, "stop screen frames").ConfigureAwait(false); }
                catch (Exception e) { log("could not stop screen frames: " + e.Message); }
            });
        }
    }

    private static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* gone */ }
        p.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        lock (_lock) StopLocked("server stopping");
        _timer?.Dispose();
        return ValueTask.CompletedTask;
    }
}
