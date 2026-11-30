using Twinput.Contracts;

namespace Twinput.Phone.Dongle;

/// <summary>
/// Chooses the link: the dongle when it is plugged in, otherwise USB/adb as before. Both run all the time:
/// - Dongle Ready (phone connected over Bluetooth) → dongle.
/// - Otherwise adb Ready → adb.
/// - Otherwise the dongle while one is plugged in (Connecting: waiting for the phone), else adb.
/// While adb is Ready its screen size and measured gain are passed to the dongle and remembered for later.
/// Diagnosis: Healthy while the dongle is in use and Ready; <see cref="PhoneLinkProblem.DongleNotConnected"/> while a dongle
/// is plugged in but neither it nor adb reaches the phone; otherwise adb's own diagnosis.
/// Companion app, screen keep-on and fixes stay adb features.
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
        return s == null
            ? $"dongle {_dongle.Port ?? "?"}: no status"
            : $"dongle {_dongle.Port ?? "?"}: STATUS proto={s.Proto} fw={s.Firmware} bonds={s.Bonds}";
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

    public Task<bool> TryFixAsync(PhoneLinkFix fix) => _adb.TryFixAsync(fix);
    public CompanionState Companion => _adb.Companion;

    public bool KeepScreenOn
    {
        get => _adb.KeepScreenOn;
        set => _adb.KeepScreenOn = value;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _dongle.StartAsync(cancellationToken).ConfigureAwait(false);
        await _adb.StartAsync(cancellationToken).ConfigureAwait(false);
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
        if (_adb.State != PhoneLinkState.Ready) return;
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
        IPhoneLink next = _dongle.State == PhoneLinkState.Ready ? _dongle
            : _adb.State == PhoneLinkState.Ready ? _adb
            : _dongle.State != PhoneLinkState.Disconnected ? _dongle
            : _adb;

        PhoneLinkState? bounce = null, report = null;
        lock (_lock)
        {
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

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_screenLoop != null) { try { await _screenLoop.ConfigureAwait(false); } catch { /* shutting down */ } }
        await _dongle.DisposeAsync().ConfigureAwait(false);
        await _adb.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
