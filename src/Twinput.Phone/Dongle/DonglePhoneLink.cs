using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Twinput.Contracts;

namespace Twinput.Phone.Dongle;

public sealed class DongleLinkOptions
{
    /// <summary>Input counts → phone pixels. Fold7 at pointer speed 0 measured 2.68 over UHID; the Bluetooth mouse goes through the same pointer path.</summary>
    public double CursorGain { get; init; } = 2.68;

    /// <summary>How far past the entry edge wall the cursor must be pushed to return to the laptop (phone px).</summary>
    public double ExitThreshold { get; init; } = 24;

    /// <summary>Pause between the entry moves (see <see cref="DongleInputProcessor.HomeSettleMs"/>).</summary>
    public int HomeSettleMs { get; init; } = 60;

    /// <summary>
    /// Screen size used until one is learned over USB/adb: the reference phone (Galaxy Z Fold7) unfolded.
    /// Erring wide is deliberate: a too-narrow guess returns to the laptop before the cursor reaches the entry edge,
    /// so the edge strip of the phone becomes unreachable; a too-wide guess only needs a longer push to return.
    /// </summary>
    public static readonly (int Width, int Height) DefaultScreenSize = (1968, 2184);

    /// <summary>Phone pointer screen size to start with (remembered from USB/adb). Null: <see cref="DefaultScreenSize"/>.</summary>
    public (int Width, int Height)? ScreenSize { get; init; }

    /// <summary>How often to look for a dongle while none is open.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How often to ask an open dongle for its status.</summary>
    public TimeSpan StatusInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// No STATUS reply for this long means the dongle is gone or hung: the connection is abandoned (closed on another
    /// thread, since a pulled USB serial device can block reads, writes and even Close) and the dongle is searched again.
    /// </summary>
    public TimeSpan StatusTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>How long opening a port may take before it is given up (the attempt is left to finish on its own).</summary>
    public TimeSpan OpenTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long to wait for the first STATUS after opening a port.</summary>
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(1);

    public Action<string>? Log { get; init; }

    /// <summary>Sleep used between the entry moves (tests replace it).</summary>
    public Action<int>? Pause { get; init; }
}

/// <summary>
/// The wireless link: a Twinput dongle (ESP32-S3, Bluetooth LE keyboard + mouse) on a USB serial port.
/// State: Disconnected = no dongle, Connecting = dongle found but the phone is not connected over Bluetooth, Ready = phone connected.
/// Protocol: docs/dongle.md.
/// </summary>
public sealed class DonglePhoneLink : IPhoneLink
{
    private readonly IDongleTransport _transport;
    private readonly DongleLinkOptions _options;
    private readonly Channel<Cmd> _queue = Channel.CreateUnbounded<Cmd>(new UnboundedChannelOptions { SingleReader = true });
    private readonly DongleInputProcessor _processor;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop, _worker;
    private volatile Session? _session;
    private string? _lastOpenProblem;   // so a port that keeps failing (listed for a while after a pull) is logged once
    private int _state = (int)PhoneLinkState.Disconnected;

    public DonglePhoneLink(IDongleTransport transport, DongleLinkOptions? options = null)
    {
        _transport = transport;
        _options = options ?? new DongleLinkOptions();
        _processor = new DongleInputProcessor(Write, RaiseExit, _options.Pause ?? Thread.Sleep) { HomeSettleMs = _options.HomeSettleMs };
        _processor.Tracker.Gain = _options.CursorGain;
        _processor.Tracker.ExitThreshold = _options.ExitThreshold;
        var size = _options.ScreenSize is { Width: > 0, Height: > 0 } s ? s : DongleLinkOptions.DefaultScreenSize;
        _processor.Tracker.SetScreen(size.Width, size.Height);
    }

    public PhoneLinkState State => (PhoneLinkState)Volatile.Read(ref _state);
    public event Action<PhoneLinkState>? StateChanged;
    public event Action<double>? ExitRequested;

    /// <summary>The open dongle port, or null.</summary>
    public string? Port { get; private set; }

    /// <summary>The last STATUS reply.</summary>
    public DongleStatus? LastStatus { get; private set; }

    public (int Width, int Height) ScreenSize => (_processor.Tracker.Width, _processor.Tracker.Height);
    public double CursorGain => _processor.Tracker.Gain;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_loop != null) return Task.CompletedTask;
        var token = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, cancellationToken).Token;
        _worker = Task.Run(WorkerLoop);
        _loop = Task.Factory.StartNew(() => ConnectionLoop(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return Task.CompletedTask;
    }

    /// <summary>Sets the phone pointer screen size (learned over USB/adb). Any thread.</summary>
    public void SetScreen(int width, int height)
    {
        if (width > 0 && height > 0) _queue.Writer.TryWrite(new Cmd(CmdKind.Resize) { A = width, B = height });
    }

    /// <summary>Sets the cursor gain (measured over USB/adb). Any thread.</summary>
    public void SetGain(double gain)
    {
        if (gain > 0) _queue.Writer.TryWrite(new Cmd(CmdKind.SetGain) { Y = gain });
    }

    // ---- input (hook thread, returns at once) ----

    public void Enter(double yRatio) => Enter(yRatio, PhoneEntryEdge.Left);

    public void Enter(double ratio, PhoneEntryEdge edge)
    {
        if (State == PhoneLinkState.Ready) _queue.Writer.TryWrite(new Cmd(CmdKind.Enter) { Y = ratio, A = (int)edge });
    }

    public void Leave()
    {
        if (State == PhoneLinkState.Ready) _queue.Writer.TryWrite(new Cmd(CmdKind.Leave));
    }

    public void SendMouse(int dx, int dy, PhoneMouseButtons buttons, int wheel)
    {
        if (State == PhoneLinkState.Ready)
            _queue.Writer.TryWrite(new Cmd(CmdKind.Mouse) { A = dx, B = dy, C = (int)buttons, D = wheel });
    }

    public void SendKeyboard(byte modifiers, ReadOnlySpan<byte> keys)
    {
        if (State != PhoneLinkState.Ready) return;
        ulong packed = 0;
        int n = Math.Min(keys.Length, 6);
        for (int i = 0; i < n; i++) packed |= (ulong)keys[i] << (8 * i);
        _queue.Writer.TryWrite(new Cmd(CmdKind.Keyboard) { C = modifiers, Keys = packed });
    }

    // ---- worker ----

    private enum CmdKind : byte { Enter, Leave, Mouse, Keyboard, Resize, Reset, SetGain }

    private readonly record struct Cmd(CmdKind Kind)
    {
        public int A { get; init; }
        public int B { get; init; }
        public int C { get; init; }
        public int D { get; init; }
        public double Y { get; init; }
        public ulong Keys { get; init; }
    }

    private async Task WorkerLoop()
    {
        var reader = _queue.Reader;
        var keys = new byte[6];
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var c))
                {
                    try
                    {
                        switch (c.Kind)
                        {
                            case CmdKind.Enter: _processor.Enter(c.Y, (PhoneEntryEdge)c.A); break;
                            case CmdKind.Leave: _processor.Leave(); break;
                            case CmdKind.Mouse: _processor.Mouse(c.A, c.B, (PhoneMouseButtons)c.C, c.D); break;
                            case CmdKind.Keyboard:
                                for (int i = 0; i < 6; i++) keys[i] = (byte)(c.Keys >> (8 * i));
                                _processor.Keyboard((byte)c.C, keys);
                                break;
                            case CmdKind.Resize: _processor.Resize(c.A, c.B); break;
                            case CmdKind.Reset: _processor.Reset(); break;
                            case CmdKind.SetGain: _processor.Tracker.Gain = c.Y; break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log("input error: " + ex.Message);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is ChannelClosedException or OperationCanceledException) { }
    }

    /// <summary>Hands a line to the open connection's writer thread; never blocks (input to a gone dongle is dropped).</summary>
    private void Write(string line) => _session?.Post(line);

    private void RaiseExit(double ratio)
    {
        var handler = ExitRequested;
        if (handler != null) ThreadPool.QueueUserWorkItem(_ => handler(ratio));
    }

    // ---- connection ----

    // The connection loop does no serial I/O itself: each open port gets a Session with its own reader and writer
    // threads, and the loop only supervises. When the USB device is pulled, SerialPort calls can block with no error
    // and no timeout (seen on Windows with usbser); the loop then gives the session up after StatusTimeout, closes the
    // port on another thread and searches again, so a stuck call never stops detection or reconnection.

    private void ConnectionLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            IReadOnlyList<string> ports;
            try { ports = _transport.FindPorts(); }
            catch (Exception ex) { Log("port search failed: " + ex.Message); ports = []; }

            foreach (var port in ports)
            {
                if (ct.IsCancellationRequested) break;
                // Opening can block too (a port name still held by a pulled device), so it gets a time limit.
                var opening = Task.Run(() => _transport.Open(port));
                IDongleConnection conn;
                try
                {
                    if (!opening.Wait(_options.OpenTimeout, ct))
                    {
                        LogOpenProblem($"{port} open timed out");
                        _ = opening.ContinueWith(t => t.Result.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
                        continue;
                    }
                    conn = opening.Result;
                    _lastOpenProblem = null;
                }
                catch (OperationCanceledException) { break; }
                catch (AggregateException ex) { LogOpenProblem($"{port} open failed: {ex.InnerException?.Message}"); continue; }

                var session = new Session(conn, port, this);
                var status = session.WaitForStatus(_options.ProbeTimeout, ct);
                if (status == null)
                {
                    Log($"{port}: no Twinput STATUS reply (firmware missing or another device)");
                    session.Abandon();
                    continue;
                }
                Log($"dongle on {port}: fw={status.Firmware} proto={status.Proto} bonds={status.Bonds}");
                if (status.Proto != DongleProtocol.Version) Log($"warning: dongle protocol {status.Proto}, expected {DongleProtocol.Version}");
                Supervise(session, status, ct);
                break;
            }

            SetState(PhoneLinkState.Disconnected);
            ct.WaitHandle.WaitOne(_options.PollInterval);
        }
    }

    private void Supervise(Session session, DongleStatus first, CancellationToken ct)
    {
        Port = session.PortName;
        _session = session;
        ApplyStatus(first);
        var sinceAsk = Stopwatch.StartNew();
        string? reason = null;
        while (!ct.IsCancellationRequested)
        {
            if (session.Failure is { } f) { reason = f; break; }
            if (session.SinceStatus >= _options.StatusTimeout)
            {
                reason = $"no STATUS for {_options.StatusTimeout.TotalSeconds:0.#}s";
                break;
            }
            if (sinceAsk.Elapsed >= _options.StatusInterval)
            {
                session.Post(DongleProtocol.StatusCommand);
                sinceAsk.Restart();
            }
            session.Ended.Wait(TimeSpan.FromMilliseconds(100));
        }
        _session = null;
        Port = null;
        if (reason != null) Log($"{session.PortName} lost: {reason}");
        _queue.Writer.TryWrite(new Cmd(CmdKind.Reset));
        session.Abandon();
    }

    /// <summary>One open port: a reader thread (lines to status/state) and a writer thread fed by a bounded queue.</summary>
    private sealed class Session
    {
        private readonly IDongleConnection _conn;
        private readonly DonglePhoneLink _link;
        private readonly BlockingCollection<string> _out = new(256);
        private readonly Stopwatch _sinceStatus = Stopwatch.StartNew();
        private readonly ManualResetEventSlim _firstStatus = new();
        private DongleStatus? _first;
        private volatile string? _failure;
        private volatile bool _abandoned;

        public string PortName { get; }
        public ManualResetEventSlim Ended { get; } = new();
        public string? Failure => _failure;
        public TimeSpan SinceStatus { get { lock (_sinceStatus) return _sinceStatus.Elapsed; } }

        public Session(IDongleConnection conn, string port, DonglePhoneLink link)
        {
            _conn = conn;
            _link = link;
            PortName = port;
            new Thread(ReadLoop) { IsBackground = true, Name = "dongle reader " + port }.Start();
            new Thread(WriteLoop) { IsBackground = true, Name = "dongle writer " + port }.Start();
        }

        /// <summary>Never blocks. Dropped when the queue is full (the writer is stuck) or the session is over.</summary>
        public void Post(string line)
        {
            if (_abandoned) return;
            try { _out.TryAdd(line); } catch (InvalidOperationException) { /* completed */ }
        }

        /// <summary>Asks for STATUS and waits for the first reply (opening handshake). Null on timeout or failure.</summary>
        public DongleStatus? WaitForStatus(TimeSpan timeout, CancellationToken ct)
        {
            Post(DongleProtocol.StatusCommand);
            WaitHandle.WaitAny([_firstStatus.WaitHandle, Ended.WaitHandle, ct.WaitHandle], timeout);
            return _first;
        }

        private void ReadLoop()
        {
            try
            {
                while (!_abandoned)
                {
                    var line = _conn.ReadLine(TimeSpan.FromMilliseconds(200));
                    if (line == null || _abandoned) continue;
                    if (DongleProtocol.ParseStatus(line) is { } st)
                    {
                        lock (_sinceStatus) _sinceStatus.Restart();
                        if (_first == null) { _first = st; _firstStatus.Set(); }
                        else if (_link._session == this) _link.ApplyStatus(st);
                    }
                    else if (_link._session != this) { /* not supervised yet or already given up */ }
                    else if (DongleProtocol.ParseBleEvent(line) is { } ble) _link.ApplyBle(ble);
                    else if (line.StartsWith("EVENT ", StringComparison.Ordinal) || line.StartsWith("ERR", StringComparison.Ordinal)) _link.Log("dongle: " + line);
                }
            }
            catch (Exception ex) { Fail("read: " + ex.Message); }
        }

        private void WriteLoop()
        {
            try
            {
                foreach (var line in _out.GetConsumingEnumerable())
                {
                    if (_abandoned) break;
                    _conn.WriteLine(line);
                }
            }
            catch (Exception ex) { Fail("write: " + ex.Message); }
        }

        private void Fail(string message)
        {
            if (!_abandoned) _failure ??= message;
            Ended.Set();
        }

        /// <summary>Stops using the port and closes it on a pool thread (Close itself may block on a pulled device).</summary>
        public void Abandon()
        {
            if (_abandoned) return;
            _abandoned = true;
            _out.CompleteAdding();
            Ended.Set();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { _conn.Dispose(); } catch { /* the device may be gone */ }
            });
        }
    }

    private void ApplyStatus(DongleStatus s)
    {
        LastStatus = s;
        ApplyBle(s.Ble);
    }

    private void ApplyBle(DongleBle ble)
    {
        var next = ble == DongleBle.Connected ? PhoneLinkState.Ready : PhoneLinkState.Connecting;
        if (next != PhoneLinkState.Ready && State == PhoneLinkState.Ready) _queue.Writer.TryWrite(new Cmd(CmdKind.Reset));
        SetState(next);
    }

    private void SetState(PhoneLinkState s)
    {
        if (Interlocked.Exchange(ref _state, (int)s) == (int)s) return;
        Log("state: " + s);
        try { StateChanged?.Invoke(s); } catch (Exception ex) { Log("StateChanged subscriber error: " + ex.Message); }
    }

    private void LogOpenProblem(string message)
    {
        if (message == _lastOpenProblem) return;
        _lastOpenProblem = message;
        Log(message + " (repeats are not logged)");
    }

    private void Log(string message)
    {
        var line = "[dongle] " + message;
        if (_options.Log != null) _options.Log(line);
        else Debug.WriteLine(line);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _queue.Writer.TryComplete();
        var tasks = new[] { _loop, _worker }.Where(t => t != null).Cast<Task>().ToArray();
        try { await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (Exception) { /* shutting down */ }
        _session?.Abandon();
        _cts.Dispose();
    }
}
