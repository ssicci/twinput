using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Twinput.Contracts;
using Twinput.Phone.Dongle.Flash;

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

    /// <summary>How long a pairing result (Paired or Failed) stays visible before the stage returns to Closed.</summary>
    public TimeSpan PairingResultHold { get; init; } = TimeSpan.FromSeconds(3);

    public Action<string>? Log { get; init; }

    /// <summary>
    /// Folder with the dongle firmware the app carries (<c>Twinput-Dongle-&lt;version&gt;.bin</c> for the ESP32-S3,
    /// <c>Twinput-Dongle-C3-&lt;version&gt;.bin</c> for the ESP32-C3; the highest version for the dongle's chip is used).
    /// Null: <c>tools\firmware</c> next to the app.
    /// </summary>
    public string? FirmwareFolder { get; init; }

    /// <summary>Opens a port for flashing (tests replace it). Null: the real serial port.</summary>
    public Func<string, IFlashSerial>? OpenFlashPort { get; init; }

    /// <summary>Sleep used by the flasher's reset sequence (tests replace it).</summary>
    public Action<int>? FlashSleep { get; init; }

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
        _screenLearned = _options.ScreenSize is { Width: > 0, Height: > 0 };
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

    // ---- screen size: the phone app's report beats a size learned over USB (or remembered from it), which beats the
    //      chosen model, which beats the default ----

    private volatile bool _screenLearned;
    private volatile PhoneScreenReport? _phoneScreen;
    private volatile string? _phoneModel;

    /// <summary>The phone app's last screen report while the phone is connected; null without the app.</summary>
    public PhoneScreenReport? PhoneScreen => _phoneScreen;

    /// <summary>The phone model reported by the phone app (for display), or null.</summary>
    public string? PhoneModel => _phoneModel;

    /// <summary>Raised when the phone app's screen report changes (null when the phone disconnects). Any thread.</summary>
    public event Action<PhoneScreenReport?>? PhoneScreenChanged;

    /// <summary>
    /// Serializes "which size applies" with queuing its Resize: the phone app's report (dongle thread), the USB size and
    /// the chosen model (other threads) each check the others and then queue a Resize. Without the lock a USB size
    /// that checked before a report arrived could be queued after it and win over the phone app's live size.
    /// </summary>
    private readonly object _screenLock = new();

    private void ApplyPhoneScreen(PhoneScreenReport? report)
    {
        lock (_screenLock)
        {
            if (report == _phoneScreen) return;
            _phoneScreen = report;
            if (report != null)
            {
                Log($"phone app screen {report.Width}x{report.Height} rot={report.Rotation} fold={report.Fold}");
                _queue.Writer.TryWrite(new Cmd(CmdKind.Resize) { A = report.Width, B = report.Height });
            }
        }
        try { PhoneScreenChanged?.Invoke(report); } catch (Exception ex) { Log("PhoneScreenChanged subscriber error: " + ex.Message); }
    }
    private (int Width, int Height)? _chosenScreen;

    /// <summary>The phone model's portrait screen size picked by the user; used while no size was learned over USB.</summary>
    public (int Width, int Height)? ChosenScreenSize
    {
        get => _chosenScreen;
        set
        {
            lock (_screenLock)
            {
                _chosenScreen = value is { Width: > 0, Height: > 0 } ? value : null;
                if (_screenLearned || _phoneScreen != null) return;
                var size = _chosenScreen ?? DongleLinkOptions.DefaultScreenSize;
                _queue.Writer.TryWrite(new Cmd(CmdKind.Resize) { A = size.Width, B = size.Height });
            }
        }
    }

    // ---- pairing (firmware 0.2.0+) ----

    private readonly object _pairingLock = new();
    private PhonePairing _pairing = PhonePairing.Unsupported;
    private Timer? _pairingSettle;
    private TaskCompletionSource<bool>? _openWaiter, _forgetWaiter, _submitWaiter;

    public PhonePairing Pairing { get { lock (_pairingLock) return _pairing; } }
    public event Action<PhonePairing>? PairingChanged;

    public async Task<bool> OpenPairingAsync(TimeSpan duration)
    {
        var session = _session;
        if (session == null || Pairing.Stage == PhonePairingStage.Unsupported) return false;
        var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pairingLock) _openWaiter = waiter;
        session.Post(DongleProtocol.Pairing((int)Math.Ceiling(Math.Clamp(duration.TotalSeconds, 1, 600))));
        try { return await waiter.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (TimeoutException) { Log("pairing did not open"); return false; }
    }

    /// <summary>
    /// Keyboard entry: hands the 6-digit passkey the phone shows (typed by the user on the PC) to the dongle.
    /// True when the dongle accepted it for the pending pairing; the result arrives as Paired or Failed. False without a
    /// dongle, outside WaitingForPasskey, or when it is not exactly six digits (<see cref="IPhoneLink.SubmitPasskeyAsync"/>).
    /// </summary>
    public async Task<bool> SubmitPasskeyAsync(string passkey)
    {
        var session = _session;
        if (session == null || Pairing.Stage != PhonePairingStage.WaitingForPasskey) return false;
        if (passkey is not { Length: 6 } || !passkey.All(char.IsAsciiDigit)) return false;
        var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pairingLock) _submitWaiter = waiter;
        session.Post(DongleProtocol.PasskeyAnswer(passkey));
        try { return await waiter.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (TimeoutException) { Log("passkey not acknowledged"); return false; }
    }

    /// <summary>The dongle's reply to an "N" line (OK / ERR), handed to <see cref="SubmitPasskeyAsync"/>.</summary>
    private void ApplyAnswerReply(bool ok)
    {
        TaskCompletionSource<bool>? w;
        lock (_pairingLock) { w = _submitWaiter; _submitWaiter = null; }
        w?.TrySetResult(ok);
    }

    public void ClosePairing()
    {
        if (Pairing.Stage is PhonePairingStage.Open or PhonePairingStage.WaitingForPasskey) _session?.Post(DongleProtocol.Pairing(0));
    }

    public async Task<bool> ForgetPairedPhonesAsync()
    {
        var session = _session;
        if (session == null || Pairing.Stage == PhonePairingStage.Unsupported) return false;
        var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pairingLock) _forgetWaiter = waiter;
        session.Post(DongleProtocol.ForgetBondsCommand);
        session.Post(DongleProtocol.StatusCommand);
        try { return await waiter.Task.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (TimeoutException) { Log("forgetting paired phones not confirmed"); return false; }
    }

    private void UpdatePairing(Func<PhonePairing, PhonePairing> change)
    {
        PhonePairing before, after;
        lock (_pairingLock)
        {
            before = _pairing;
            after = change(before);
            if (after == before) return;
            _pairing = after;
        }
        Log($"pairing: {after.Stage}" + (after.Passkey != null ? " (passkey shown)" : ""));
        try { PairingChanged?.Invoke(after); } catch (Exception ex) { Log("PairingChanged subscriber error: " + ex.Message); }
    }

    /// <summary>STATUS: the dongle's view (open or closed, phones stored). Paired/Failed/WaitingForPasskey are kept until they settle.</summary>
    private void ApplyPairingStatus(DongleStatus s)
    {
        if (s.PairingOpen is not { } open)
        {
            UpdatePairing(_ => PhonePairing.Unsupported);  // firmware without pairing control
            return;
        }
        UpdatePairing(p =>
        {
            var stage = p.Stage switch
            {
                PhonePairingStage.Paired or PhonePairingStage.Failed => p.Stage,
                PhonePairingStage.WaitingForPasskey when open => p.Stage,
                _ => open ? PhonePairingStage.Open : PhonePairingStage.Closed,
            };
            DateTimeOffset? expires = stage is PhonePairingStage.Open or PhonePairingStage.WaitingForPasskey
                ? p.ExpiresAt ?? DateTimeOffset.UtcNow.AddSeconds(s.PairingSecondsLeft)
                : null;
            return new PhonePairing(stage, s.Name ?? p.DeviceName, stage == PhonePairingStage.WaitingForPasskey ? p.Passkey : null, expires, s.Bonds);
        });
        TaskCompletionSource<bool>? forget;
        lock (_pairingLock) { forget = s.Bonds == 0 ? _forgetWaiter : null; if (forget != null) _forgetWaiter = null; }
        forget?.TrySetResult(true);
    }

    private void ApplyPairingEvent(DonglePairingEvent e)
    {
        switch (e.Kind)
        {
            case "open":
                UpdatePairing(p => p with
                {
                    Stage = PhonePairingStage.Open, Passkey = null,
                    ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(e.Seconds ?? 60),
                });
                TaskCompletionSource<bool>? w;
                lock (_pairingLock) { w = _openWaiter; _openWaiter = null; }
                w?.TrySetResult(true);
                break;
            case "enter":
                // Keyboard entry (firmware default): the phone shows the passkey; the user types it on the PC.
                UpdatePairing(p => p with { Stage = PhonePairingStage.WaitingForPasskey, Passkey = null });
                break;
            case "passkey" when e.Passkey != null:
                UpdatePairing(p => p with { Stage = PhonePairingStage.WaitingForPasskey, Passkey = e.Passkey });
                break;
            case "paired":
                UpdatePairing(p => p with { Stage = PhonePairingStage.Paired, Passkey = null, ExpiresAt = null });
                SettleLater();
                break;
            case "failed":
                Log("pairing failed: " + (e.Reason ?? "?"));
                UpdatePairing(p => p with { Stage = PhonePairingStage.Failed, Passkey = null, ExpiresAt = null });
                SettleLater();
                break;
            case "closed":
                UpdatePairing(p => p.Stage is PhonePairingStage.Paired or PhonePairingStage.Failed
                    ? p
                    : p with { Stage = PhonePairingStage.Closed, Passkey = null, ExpiresAt = null });
                break;
            case "rejected":
                Log("a phone tried to pair while pairing was closed");
                break;
        }
    }

    /// <summary>Paired/Failed return to Closed after a moment (the dongle has already closed pairing).</summary>
    private void SettleLater()
    {
        lock (_pairingLock)
        {
            _pairingSettle?.Dispose();
            _pairingSettle = new Timer(_ => UpdatePairing(p =>
                p.Stage is PhonePairingStage.Paired or PhonePairingStage.Failed ? p with { Stage = PhonePairingStage.Closed } : p),
                null, _options.PairingResultHold, Timeout.InfiniteTimeSpan);
        }
        _session?.Post(DongleProtocol.StatusCommand);  // refresh the stored phone count
    }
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
        if (width <= 0 || height <= 0) return;
        lock (_screenLock)
        {
            _screenLearned = true;
            if (_phoneScreen != null) return;  // the phone app reports the live size (rotation, fold)
            _queue.Writer.TryWrite(new Cmd(CmdKind.Resize) { A = width, B = height });
        }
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

    /// <summary>A media key. Ignored unless Ready with firmware 0.5.0+ (older firmware has no Consumer Control report).</summary>
    public void SendConsumerKey(ushort usage, bool down)
    {
        if (State != PhoneLinkState.Ready || !DongleProtocol.SupportsMediaAndName(LastStatus?.Firmware)) return;
        _queue.Writer.TryWrite(new Cmd(CmdKind.Consumer) { A = usage, B = down ? 1 : 0 });
    }

    // ---- dongle name (firmware 0.5.0+) ----

    private readonly object _nameLock = new();
    private string? _dongleName;
    private TaskCompletionSource<string?>? _nameWaiter;

    /// <summary>The dongle's full name ("Twinput-3F2A"); null without a dongle or with firmware before 0.5.0.</summary>
    public string? DongleName { get { lock (_nameLock) return _dongleName; } }

    public event Action<string?>? DongleNameChanged;

    /// <summary>
    /// Stores a new name suffix in the dongle (empty: back to the default). False without a dongle, with firmware before
    /// 0.5.0, for an invalid suffix (nothing is sent) or when the dongle does not confirm within 2 s.
    /// </summary>
    public async Task<bool> SetDongleNameAsync(string suffix)
    {
        suffix ??= "";
        if (suffix.Length != 0 && !DongleNames.IsValidSuffix(suffix)) return false;
        var session = _session;
        if (session == null || !DongleProtocol.SupportsMediaAndName(LastStatus?.Firmware)) return false;
        var waiter = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_nameLock) _nameWaiter = waiter;
        session.Post(DongleProtocol.SetName(suffix));
        string? name;
        try { name = await waiter.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (TimeoutException) { Log("dongle name not confirmed"); return false; }
        finally { lock (_nameLock) if (_nameWaiter == waiter) _nameWaiter = null; }
        if (name == null) { Log("dongle refused the name"); return false; }
        ApplyName(name);
        session.Post(DongleProtocol.StatusCommand);  // read it back
        return suffix.Length == 0 || name == DongleNames.Prefix + suffix;
    }

    /// <summary>The dongle's answer to <c>L</c>: the new full name, or null for <c>ERR bad name</c>.</summary>
    private void ApplyNameReply(string? name)
    {
        TaskCompletionSource<string?>? w;
        lock (_nameLock) { w = _nameWaiter; _nameWaiter = null; }
        if (w != null) w.TrySetResult(name);
        else if (name != null) ApplyName(name);
    }

    /// <summary>Sets <see cref="DongleName"/> (null: unknown) and raises the event when it changed.</summary>
    private void ApplyName(string? name)
    {
        lock (_nameLock)
        {
            if (name == _dongleName) return;
            _dongleName = name;
        }
        Log("dongle name: " + (name ?? "(none)"));
        try { DongleNameChanged?.Invoke(name); } catch (Exception ex) { Log("DongleNameChanged subscriber error: " + ex.Message); }
    }

    /// <summary>The name from STATUS: only firmware 0.5.0+ reports a settable "Twinput-…" name (0.2.2–0.4.3 say "Twinput").</summary>
    internal static string? NameFromStatus(DongleStatus s)
        => DongleProtocol.SupportsMediaAndName(s.Firmware) && DongleNames.SuffixOf(s.Name) is { Length: > 0 } ? s.Name : null;

    // ---- worker ----

    private enum CmdKind : byte { Enter, Leave, Mouse, Keyboard, Resize, Reset, SetGain, Barrier, Consumer }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, TaskCompletionSource> _barriers = new();
    private int _barrierId;

    /// <summary>Completes once the input worker has handled every command queued before this call (tests).</summary>
    internal Task SettledAsync()
    {
        int id = Interlocked.Increment(ref _barrierId);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _barriers[id] = done;
        if (!_queue.Writer.TryWrite(new Cmd(CmdKind.Barrier) { A = id })) { _barriers.TryRemove(id, out _); done.TrySetResult(); }
        return done.Task;
    }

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
                            case CmdKind.Consumer: _processor.Consumer((ushort)c.A, c.B != 0); break;
                            case CmdKind.Resize: _processor.Resize(c.A, c.B); break;
                            case CmdKind.Reset: _processor.Reset(); break;
                            case CmdKind.SetGain: _processor.Tracker.Gain = c.Y; break;
                            case CmdKind.Barrier: if (_barriers.TryRemove(c.A, out var b)) b.TrySetResult(); break;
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
            if (_flashing)
            {
                // The flasher owns the port: no probing until it is done.
                _loopParked = true;
                SetState(PhoneLinkState.Disconnected);
                ct.WaitHandle.WaitOne(_options.PollInterval);
                continue;
            }
            _loopParked = false;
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
            if (_flashing) { reason = "firmware update"; break; }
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
        RaiseFirmwareIfChanged();
        ApplyName(null);
        UpdatePairing(_ => PhonePairing.Unsupported);
        ApplyPhoneScreen(null);
        _phoneModel = null;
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
                    else if (DongleProtocol.ParsePairingEvent(line) is { } pe) _link.ApplyPairingEvent(pe);
                    else if (DongleProtocol.ParseScreenEvent(line) is { } screen) _link.ApplyPhoneScreen(screen);
                    else if (DongleProtocol.ParseModelEvent(line) is { } model) { _link._phoneModel = model; _link.Log("phone app model " + model); }
                    else if (DongleProtocol.ParseNameEvent(line) is { } name) _link.ApplyNameReply(name);
                    else if (line.StartsWith("ERR bad name", StringComparison.Ordinal)) { _link.Log("dongle: " + line); _link.ApplyNameReply(null); }
                    else if (line == "OK" || line.StartsWith("ERR nothing to answer", StringComparison.Ordinal)) _link.ApplyAnswerReply(line == "OK");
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
        _knownPort = _session?.PortName ?? _knownPort;
        _knownChip = DongleChips.FromStatus(s.Chip) is { } chip ? (int)chip : -1;
        RaiseFirmwareIfChanged();
        ApplyName(NameFromStatus(s));
        ApplyPairingStatus(s);
        ApplyBle(s.Ble);
        if (s.Screen != null || s.Ble != DongleBle.Connected) ApplyPhoneScreen(s.Screen);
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

    // ---- firmware update (docs/dongle.md "Firmware update") ----

    private volatile bool _flashing, _updating, _loopParked;
    private volatile string? _knownPort;      // the last port that answered STATUS as a Twinput dongle
    private volatile int _knownChip = -1;     // that dongle's chip (STATUS chip=, none: ESP32-S3), -1: unknown chip
    private int _updateBusy;
    private DongleFirmware? _lastFirmware;
    private readonly object _firmwareLock = new();
    private readonly Dictionary<DongleChip, string?> _bundledPaths = [];

    /// <summary>Why the last firmware update failed (developer text), or null.</summary>
    public string? LastUpdateError { get; private set; }

    public event Action<DongleFirmware?>? DongleFirmwareChanged;

    /// <summary>The chip of the last dongle that answered STATUS, or null (none seen, or a chip the app has no image for).</summary>
    public DongleChip? KnownChip => _knownChip >= 0 ? (DongleChip)_knownChip : null;

    /// <summary>The firmware image the app carries for the dongle's chip, or null (no dongle seen, unknown chip, no image).</summary>
    public string? BundledFirmwarePath => KnownChip is { } chip ? BundledFirmwarePathFor(chip) : null;

    /// <summary>The firmware image the app carries for <paramref name="chip"/>, or null.</summary>
    public string? BundledFirmwarePathFor(DongleChip chip)
    {
        lock (_firmwareLock)
        {
            if (!_bundledPaths.TryGetValue(chip, out var path))
                _bundledPaths[chip] = path = DongleFirmwareImage.FindNewest(_options.FirmwareFolder ?? Path.Combine(AppContext.BaseDirectory, "tools", "firmware"), chip);
            return path;
        }
    }

    /// <summary>Installed (STATUS fw=) and bundled versions; null without a dongle (except while updating it).</summary>
    public DongleFirmware? DongleFirmware
    {
        get
        {
            string? bundled = BundledFirmwarePath is { } p ? DongleFirmwareImage.VersionFromName(Path.GetFileName(p)) : null;
            if (_updating) return new DongleFirmware(LastStatus?.Firmware, bundled, false, true);
            if (_session == null || LastStatus is not { } s) return null;
            return new DongleFirmware(s.Firmware, bundled, DongleFirmwareImage.IsNewer(bundled, s.Firmware), false);
        }
    }

    private void RaiseFirmwareIfChanged()
    {
        DongleFirmware? now;
        lock (_firmwareLock)
        {
            now = DongleFirmware;
            if (now == _lastFirmware) return;
            _lastFirmware = now;
        }
        try { DongleFirmwareChanged?.Invoke(now); } catch (Exception ex) { Log("DongleFirmwareChanged subscriber error: " + ex.Message); }
    }

    /// <summary>
    /// Writes the bundled firmware to the dongle (keeps its pairings). Only to the port where a Twinput dongle answered
    /// STATUS in this run: the open one, or after a failed update the same port (the dongle may then be sitting in its
    /// boot ROM without firmware that answers). The connection is closed while writing and comes back by itself.
    /// </summary>
    public async Task<bool> UpdateDongleFirmwareAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        string? path = BundledFirmwarePath;
        string? port = Port ?? _knownPort;
        if (path == null || port == null) { Log("firmware update: " + (path == null ? "no bundled firmware" : "no dongle")); return false; }
        if (Interlocked.Exchange(ref _updateBusy, 1) == 1) return false;
        try
        {
            var image = DongleFirmwareImage.Load(path);
            Log($"firmware update to {image.Version} ({image.Chip.DisplayName()}) on {port}");
            _updating = true;
            _loopParked = false;
            _flashing = true;
            RaiseFirmwareIfChanged();
            var until = DateTime.UtcNow.AddSeconds(5);
            while (!_loopParked && _loop is { IsCompleted: false } && DateTime.UtcNow < until)
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            var flasher = new DongleFlasher(_options.OpenFlashPort ?? (n => new SerialFlashPort(n)), _options.Log ?? (m => Debug.WriteLine(m)), _options.FlashSleep);
            await Task.Run(() => flasher.Write(port, image, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
            LastUpdateError = null;
            Log("firmware update done");
            return true;
        }
        catch (OperationCanceledException)
        {
            LastUpdateError = "cancelled";
            Log("firmware update cancelled");
            return false;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            LastUpdateError = ex.Message;
            Log("firmware update failed: " + ex.Message);
            return false;
        }
        finally
        {
            _flashing = false;
            _updating = false;
            RaiseFirmwareIfChanged();
            Volatile.Write(ref _updateBusy, 0);
        }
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
