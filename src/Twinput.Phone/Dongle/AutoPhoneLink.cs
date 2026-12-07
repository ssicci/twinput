using Twinput.Contracts;

namespace Twinput.Phone.Dongle;

/// <summary>
/// Chooses the link: the dongle when it is plugged in, otherwise USB/adb when <see cref="UsbLinkEnabled"/> is on.
/// With the USB link off (the default; the app sets the user's choice) adb is never run and only the dongle is used.
/// With it on, both run all the time:
/// - Dongle Ready (phone connected over Bluetooth) → dongle.
/// - Otherwise adb Ready → adb.
/// - Otherwise the dongle while one is plugged in (Connecting: waiting for the phone), else adb.
/// While adb is Ready its screen size and measured gain are passed to the dongle and remembered for later.
/// Diagnosis: Healthy while the dongle is in use and Ready; <see cref="PhoneLinkProblem.DongleNotConnected"/> while a dongle
/// is plugged in but neither it nor adb reaches the phone; otherwise adb's own diagnosis.
/// With the USB link off: <see cref="PhoneLinkProblem.NoDongle"/> without a dongle, DongleNotConnected while one waits.
/// Companion app, screen keep-on and fixes stay adb features; with the USB link off they do not touch adb
/// (KeepScreenOn is remembered and applied when the USB link is turned on).
/// </summary>
public sealed class AutoPhoneLink : IPhoneLink
{
    private readonly DonglePhoneLink _dongle;
    private readonly IPhoneLink _adb;
    private readonly Func<((int Width, int Height) Size, double? Gain)?> _adbScreen;
    private readonly PhoneScreenStore? _store;
    private readonly Action<string> _log;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private IPhoneLink _active;
    private PhoneLinkState _reported = PhoneLinkState.Disconnected;
    private ((int, int) Size, double? Gain)? _lastScreen;
    private PhoneLinkDiagnosis? _lastDiagnosis;
    private Task? _screenLoop;
    private volatile bool _usbEnabled;
    private volatile bool _keepScreenOn;
    private bool _started;     // StartAsync ran
    private bool _adbStarted;  // the adb link's StartAsync ran (only once the USB link is on)
    private CancellationToken _startToken;

    /// <param name="adbScreen">Returns the adb link's pointer screen size and measured gain, or null when it does not know them.</param>
    public AutoPhoneLink(DonglePhoneLink dongle, IPhoneLink adb, Func<((int Width, int Height) Size, double? Gain)?> adbScreen,
        PhoneScreenStore? store = null, Action<string>? log = null)
    {
        _dongle = dongle;
        _adb = adb;
        _adbScreen = adbScreen;
        _store = store;
        _log = log ?? (_ => { });
        _active = adb;
        _dongle.StateChanged += _ => Reselect();
        _adb.StateChanged += _ => Reselect();
        _dongle.ExitRequested += r => { if (ReferenceEquals(Active, _dongle)) ExitRequested?.Invoke(r); };
        _adb.ExitRequested += r => { if (ReferenceEquals(Active, _adb)) ExitRequested?.Invoke(r); };
        _adb.DiagnosisChanged += _ => RaiseDiagnosisIfChanged();
        if (_adb is ISuspendableLink s) s.Suspended = true; // off until the app turns the USB link on
    }

    /// <summary>
    /// Whether the USB/adb link is used (default off). Off: the adb link is not started, or is suspended and its
    /// connection closed. On: it is started (or resumed). Any thread, any number of times; returns at once.
    /// </summary>
    public bool UsbLinkEnabled
    {
        get => _usbEnabled;
        set
        {
            bool startAdb;
            lock (_lock)
            {
                if (_usbEnabled == value) return;
                _usbEnabled = value;
                startAdb = value && _started && !_adbStarted;
                if (startAdb) _adbStarted = true;
            }
            _log("USB link " + (value ? "on" : "off"));
            if (value) _adb.KeepScreenOn = _keepScreenOn;
            if (_adb is ISuspendableLink s) s.Suspended = !value;
            else if (!value && _adbStarted) _log("the USB link cannot be suspended; it keeps running until disposed");
            if (startAdb) _ = StartAdbAsync(_startToken);
            Reselect();
        }
    }

    private async Task StartAdbAsync(CancellationToken ct)
    {
        try { await _adb.StartAsync(ct).ConfigureAwait(false); }
        catch (Exception e) { _log("USB link start failed: " + e.Message); }
    }

    /// <summary>The link that receives input now.</summary>
    public IPhoneLink Active { get { lock (_lock) return _active; } }

    public bool UsingDongle => ReferenceEquals(Active, _dongle);

    public PhoneLinkState State => Active.State;
    public event Action<PhoneLinkState>? StateChanged;
    public event Action<double>? ExitRequested;
    public event Action<PhoneLinkDiagnosis>? DiagnosisChanged;

    public PhoneLinkDiagnosis Diagnosis
    {
        get
        {
            var dongle = _dongle.State;
            if (dongle == PhoneLinkState.Ready) return PhoneLinkDiagnosis.Healthy;
            if (!_usbEnabled)
                return dongle == PhoneLinkState.Disconnected
                    ? new PhoneLinkDiagnosis(PhoneLinkProblem.NoDongle, PhoneLinkWarnings.None, "no dongle; USB link off")
                    : new PhoneLinkDiagnosis(PhoneLinkProblem.DongleNotConnected, PhoneLinkWarnings.None, DongleDetail());
            if (dongle == PhoneLinkState.Connecting && _adb.State != PhoneLinkState.Ready)
                return new PhoneLinkDiagnosis(PhoneLinkProblem.DongleNotConnected, PhoneLinkWarnings.None, DongleDetail());
            return _adb.Diagnosis;
        }
    }

    /// <summary>
    /// Developer detail for the dongle diagnosis. Only stable fields, so the value changes only when something real does:
    /// the Bluetooth state is left out because it is always "not connected" here and passes through off → advertising
    /// right after a disconnect (which repeated the event once in a real test).
    /// </summary>
    private string DongleDetail()
    {
        var s = _dongle.LastStatus;
        string detail = s == null
            ? $"dongle {_dongle.Port ?? "?"}: no status"
            : $"dongle {_dongle.Port ?? "?"}: STATUS proto={s.Proto} fw={s.Firmware} bonds={s.Bonds}";
        return _dongle.LastUpdateError is { } e ? detail + "; last firmware update failed: " + e : detail;
    }

    // Firmware belongs to the dongle, whichever link carries input.
    public DongleFirmware? DongleFirmware => _dongle.DongleFirmware;

    public event Action<DongleFirmware?>? DongleFirmwareChanged
    {
        add => _dongle.DongleFirmwareChanged += value;
        remove => _dongle.DongleFirmwareChanged -= value;
    }

    public async Task<bool> UpdateDongleFirmwareAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        bool ok = await _dongle.UpdateDongleFirmwareAsync(progress, cancellationToken).ConfigureAwait(false);
        RaiseDiagnosisIfChanged();
        return ok;
    }

    private void RaiseDiagnosisIfChanged()
    {
        PhoneLinkDiagnosis d;
        lock (_lock)
        {
            d = Diagnosis;
            if (d == _lastDiagnosis) return;
            _lastDiagnosis = d;
        }
        DiagnosisChanged?.Invoke(d);
    }

    // Pairing and the chosen model belong to the dongle, whichever link carries input.
    public PhonePairing Pairing => _dongle.Pairing;
    public event Action<PhonePairing>? PairingChanged
    {
        add => _dongle.PairingChanged += value;
        remove => _dongle.PairingChanged -= value;
    }
    public Task<bool> OpenPairingAsync(TimeSpan duration) => _dongle.OpenPairingAsync(duration);
    public Task<bool> SubmitPasskeyAsync(string passkey) => _dongle.SubmitPasskeyAsync(passkey);
    public void ClosePairing() => _dongle.ClosePairing();
    public Task<bool> ForgetPairedPhonesAsync() => _dongle.ForgetPairedPhonesAsync();

    // The name belongs to the dongle too.
    public string? DongleName => _dongle.DongleName;
    public event Action<string?>? DongleNameChanged
    {
        add => _dongle.DongleNameChanged += value;
        remove => _dongle.DongleNameChanged -= value;
    }
    public Task<bool> SetDongleNameAsync(string suffix) => _dongle.SetDongleNameAsync(suffix);
    public (int Width, int Height)? ChosenScreenSize
    {
        get => _dongle.ChosenScreenSize;
        set => _dongle.ChosenScreenSize = value;
    }

    public Task<bool> TryFixAsync(PhoneLinkFix fix) => _usbEnabled ? _adb.TryFixAsync(fix) : Task.FromResult(false);
    public CompanionState Companion => _usbEnabled ? _adb.Companion : CompanionState.Unknown;

    public bool KeepScreenOn
    {
        get => _keepScreenOn;
        set
        {
            _keepScreenOn = value;
            if (_usbEnabled) _adb.KeepScreenOn = value; // otherwise applied when the USB link is turned on
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _dongle.StartAsync(cancellationToken).ConfigureAwait(false);
        bool startAdb;
        lock (_lock)
        {
            _started = true;
            _startToken = cancellationToken;
            startAdb = _usbEnabled && !_adbStarted;
            if (startAdb) _adbStarted = true;
        }
        if (startAdb) await _adb.StartAsync(cancellationToken).ConfigureAwait(false);
        var token = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, cancellationToken).Token;
        _screenLoop = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                SyncScreen();
                try { await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }, token);
        Reselect();
    }

    /// <summary>Copies the adb link's screen size and gain to the dongle and the store while adb is Ready.</summary>
    internal void SyncScreen()
    {
        // One at a time: the 2-second loop and a direct call could otherwise both see a new size, and the one that
        // loses the race returned before the other had saved it (seen as a flaky test).
        lock (_screenLock) SyncScreenCore();
    }

    private readonly object _screenLock = new();

    private void SyncScreenCore()
    {
        if (!_usbEnabled || _adb.State != PhoneLinkState.Ready) return;
        var s = _adbScreen();
        if (s is not { } screen || screen.Size.Width <= 0 || screen.Size.Height <= 0) return;
        if (_lastScreen is { } last && last.Size == screen.Size && last.Gain == screen.Gain) return;
        _lastScreen = screen;
        _dongle.SetScreen(screen.Size.Width, screen.Size.Height);
        if (screen.Gain is > 0) _dongle.SetGain(screen.Gain.Value);
        _store?.Save(new PhoneScreenStore.Entry(screen.Size.Width, screen.Size.Height, screen.Gain));
        _log($"phone screen {screen.Size.Width}x{screen.Size.Height} gain {screen.Gain?.ToString("0.###") ?? "-"} (from USB) passed to the dongle");
    }

    internal void Reselect()
    {
        PhoneLinkState? bounce = null, report = null;
        lock (_lock)
        {
            // Chosen under the lock: the USB switch and both links' threads call this at the same time.
            IPhoneLink next = _dongle.State == PhoneLinkState.Ready || !_usbEnabled ? _dongle
                : _adb.State == PhoneLinkState.Ready ? _adb
                : _dongle.State != PhoneLinkState.Disconnected ? _dongle
                : _adb;
            bool switched = !ReferenceEquals(next, _active);
            if (switched)
            {
                _log("link: " + (ReferenceEquals(next, _dongle) ? "dongle" : "USB/adb"));
                // Moving input to another link while in phone mode: pass through a non-Ready state so the app returns to the laptop.
                if (_reported == PhoneLinkState.Ready && next.State == PhoneLinkState.Ready) bounce = PhoneLinkState.Connecting;
                if (ReferenceEquals(_active, _dongle)) _dongle.Leave(); else _adb.Leave();
                _active = next;
            }
            var state = next.State;
            if (state != _reported || bounce != null)
            {
                _reported = state;
                report = state;
            }
        }
        if (bounce is { } b) StateChanged?.Invoke(b);
        if (report is { } r) StateChanged?.Invoke(r);
        RaiseDiagnosisIfChanged();
    }

    public void Enter(double yRatio) => Active.Enter(yRatio);
    public void Enter(double yRatio, PhoneEntryEdge edge) => Active.Enter(yRatio, edge);
    public void Leave() => Active.Leave();
    public void SendMouse(int dx, int dy, PhoneMouseButtons buttons, int wheel) => Active.SendMouse(dx, dy, buttons, wheel);
    public void SendKeyboard(byte modifiers, ReadOnlySpan<byte> keys) => Active.SendKeyboard(modifiers, keys);
    public void SendConsumerKey(ushort usage, bool down) => Active.SendConsumerKey(usage, down);

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_screenLoop != null) { try { await _screenLoop.ConfigureAwait(false); } catch { /* shutting down */ } }
        await _dongle.DisposeAsync().ConfigureAwait(false);
        await _adb.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
