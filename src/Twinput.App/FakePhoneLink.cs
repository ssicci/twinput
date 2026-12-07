using System.Text;
using Twinput.Contracts;

namespace Twinput.App;

/// <summary>
/// 개발용 IPhoneLink. 가상 폰 화면 안에서 커서를 누적하고, 좌측 경계를 넘으면 ExitRequested 를 발생시킨다.
/// 받은 입력은 로그로 남긴다.
/// </summary>
public sealed class FakePhoneLink : IPhoneLink
{
    public const int ScreenWidth = 1080, ScreenHeight = 2520;

    private readonly Action<string> _log;
    private readonly object _gate = new();
    private double _x, _y;
    private bool _inPhone;
    private PhoneEntryEdge _edge = PhoneEntryEdge.Left;
    private PhoneLinkState _state = PhoneLinkState.Disconnected;

    public FakePhoneLink(Action<string> log) => _log = log;

    private volatile bool _usbLinkEnabled = true;
    public bool UsbLinkEnabled
    {
        get => _usbLinkEnabled;
        set { _usbLinkEnabled = value; _log($"[fake] USB 연결 사용 → {value}"); }
    }

    // ---- 페어링 흉내 (개발용) ----
    private PhonePairing _pairing = new(PhonePairingStage.Closed, "Twinput", null, null, 1);
    private System.Threading.Timer? _pairTimer;
    public PhonePairing Pairing => _pairing;
    public event Action<PhonePairing>? PairingChanged;

    private void SetPairing(PhonePairing p)
    {
        _pairing = p;
        _log($"[fake] 페어링 → {p.Stage}" + (p.Passkey != null ? " (번호 있음)" : ""));
        PairingChanged?.Invoke(p);
    }

    public Task<bool> OpenPairingAsync(TimeSpan duration)
    {
        if (_pairing.Stage == PhonePairingStage.Unsupported) return Task.FromResult(false);
        _pairTimer?.Dispose();
        SetPairing(_pairing with { Stage = PhonePairingStage.Open, Passkey = null, ExpiresAt = DateTimeOffset.UtcNow + duration });
        _pairTimer = new System.Threading.Timer(_ => ClosePairing(), null, duration, Timeout.InfiniteTimeSpan);
        return Task.FromResult(true);
    }

    public void ClosePairing()
    {
        if (_pairing.Stage is not (PhonePairingStage.Open or PhonePairingStage.WaitingForPasskey)) return;
        _pairTimer?.Dispose();
        SetPairing(_pairing with { Stage = PhonePairingStage.Closed, Passkey = null, ExpiresAt = null });
    }

    public Task<bool> ForgetPairedPhonesAsync()
    {
        if (_pairing.Stage == PhonePairingStage.Unsupported) return Task.FromResult(false);
        SetPairing(_pairing with { PairedPhones = 0 });
        return Task.FromResult(true);
    }

    /// <summary>가짜 폰이 보여 주는 번호 (개발 메뉴에서 이 번호를 입력하면 성공, 다른 번호면 실패).</summary>
    public const string FakePasskey = "123456";

    /// <summary>개발 메뉴용: 폰이 페어링을 시작해 6자리 번호를 보여 주는 상태 (<see cref="PhonePairing.Passkey"/> 는 null).</summary>
    public void SimulatePhoneStartsPairing()
        => SetPairing(_pairing with { Stage = PhonePairingStage.WaitingForPasskey, Passkey = null, ExpiresAt = _pairing.ExpiresAt ?? DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60) });

    /// <summary>사용자가 PC 에 입력한 번호를 받는다. 형식이 틀리거나 번호를 기다리는 단계가 아니면 false.</summary>
    public Task<bool> SubmitPasskeyAsync(string passkey)
    {
        if (_pairing.Stage != PhonePairingStage.WaitingForPasskey || passkey is not { Length: 6 } || !passkey.All(c => c is >= '0' and <= '9'))
            return Task.FromResult(false);
        SimulatePairingResult(passkey == FakePasskey);   // 결과는 PairingChanged 로 온다
        return Task.FromResult(true);
    }

    /// <summary>개발 메뉴용: 페어링 결과 (성공이면 폰 수가 늘고, 잠시 뒤 Closed 로 돌아온다).</summary>
    public void SimulatePairingResult(bool success)
    {
        _pairTimer?.Dispose();
        SetPairing(_pairing with
        {
            Stage = success ? PhonePairingStage.Paired : PhonePairingStage.Failed,
            Passkey = null,
            ExpiresAt = null,
            PairedPhones = success ? Math.Max(0, _pairing.PairedPhones) + 1 : _pairing.PairedPhones,
        });
        _pairTimer = new System.Threading.Timer(_ => SetPairing(_pairing with { Stage = PhonePairingStage.Closed }), null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
    }

    /// <summary>개발 메뉴용: 동글이 없거나 페어링을 지원하지 않는 상태로 바꾼다 (또는 되돌린다).</summary>
    public void SetPairingSupported(bool supported)
        => SetPairing(supported ? new PhonePairing(PhonePairingStage.Closed, "Twinput", null, null, 1) : PhonePairing.Unsupported);

    // ---- 동글 펌웨어 흉내 (개발용) ----
    private DongleFirmware? _firmware;
    public DongleFirmware? DongleFirmware => _firmware;
    public event Action<DongleFirmware?>? DongleFirmwareChanged;
    /// <summary>true 면 다음 업데이트가 중간에 실패한다 (개발 메뉴에서 켜고 끈다).</summary>
    public bool FirmwareUpdateFails { get; set; }

    /// <summary>개발 메뉴용: 동글 펌웨어 상태를 바꾼다 (null: 동글 없음).</summary>
    public void SetFirmware(DongleFirmware? fw)
    {
        _firmware = fw;
        _log($"[fake] 동글 펌웨어 → {(fw == null ? "없음" : $"{fw.Installed} / 앱 {fw.Bundled} / 업데이트 {fw.UpdateAvailable}")}");
        DongleFirmwareChanged?.Invoke(fw);
    }

    // ---- 동글 이름 흉내 (개발용) ----
    private string? _dongleName;
    public string? DongleName => _dongleName;
    public event Action<string?>? DongleNameChanged;
    /// <summary>true 면 다음 이름 변경이 실패한다.</summary>
    public bool DongleNameWriteFails { get; set; }
    /// <summary>마지막으로 SetDongleNameAsync 에 넘어온 뒷부분 (테스트·개발용).</summary>
    public string? LastSuffixWritten { get; private set; }

    /// <summary>개발 메뉴·테스트용: 동글 이름을 바꾼다 (null: 알 수 없음).</summary>
    public void SetDongleName(string? name)
    {
        _dongleName = name;
        DongleNameChanged?.Invoke(name);
    }

    public Task<bool> SetDongleNameAsync(string suffix)
    {
        LastSuffixWritten = suffix;
        if (_dongleName == null || DongleNameWriteFails) return Task.FromResult(false);
        if (suffix.Length != 0 && !DongleNames.IsValidSuffix(suffix)) return Task.FromResult(false);
        SetDongleName(DongleNames.Prefix + (suffix.Length == 0 ? "3F2A" : suffix));
        return Task.FromResult(true);
    }

    public void SendConsumerKey(ushort usage, bool down) => _log($"[fake] 미디어 키 0x{usage:X2} {(down ? "누름" : "뗌")}");

    public async Task<bool> UpdateDongleFirmwareAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (_firmware is not { } fw) return false;
        SetFirmware(fw with { Updating = true });
        try
        {
            for (int i = 1; i <= 20; i++)
            {
                await Task.Delay(150, cancellationToken);
                progress?.Report(i / 20.0);
                if (FirmwareUpdateFails && i == 12) { SetFirmware(fw with { Updating = false }); return false; }
            }
            SetFirmware(new DongleFirmware(fw.Bundled, fw.Bundled, false, false));
            return true;
        }
        catch (OperationCanceledException)
        {
            SetFirmware(fw with { Updating = false });
            return false;
        }
    }

    private (int Width, int Height)? _chosenScreenSize;
    public (int Width, int Height)? ChosenScreenSize
    {
        get => _chosenScreenSize;
        set { _chosenScreenSize = value; _log($"[fake] 고른 화면 크기 → {(value is { } v ? $"{v.Width}x{v.Height}" : "없음")}"); }
    }

    private volatile bool _keepScreenOn;
    public bool KeepScreenOn
    {
        get => _keepScreenOn;
        set { _keepScreenOn = value; _log($"[fake] 화면 켜짐 유지 → {value}"); }
    }

    public PhoneLinkState State => _state;
    public event Action<PhoneLinkState>? StateChanged;
    public event Action<double>? ExitRequested;

    public PhoneLinkDiagnosis Diagnosis { get; private set; } = PhoneLinkDiagnosis.Healthy;

    /// <summary>폰 도우미 앱 상태. 폰이 Ready 가 아니면 Unknown 으로 보인다.</summary>
    public CompanionState Companion => _state == PhoneLinkState.Ready ? _companion : CompanionState.Unknown;
    private CompanionState _companion = CompanionState.NotInstalled;

    /// <summary>개발 메뉴용: 도우미 앱 상태를 바꾼다.</summary>
    public void SetCompanion(CompanionState state)
    {
        _companion = state;
        _log($"[fake] companion → {state}");
        DiagnosisChanged?.Invoke(Diagnosis);   // 계약: 값이 바뀌면 같은 진단으로 한 번 알려 앱이 다시 읽게 한다
    }
    public event Action<PhoneLinkDiagnosis>? DiagnosisChanged;

    /// <summary>개발 메뉴용: 문제를 흉내 낸다. 문제가 있으면 Disconnected, 없으면 Ready.</summary>
    public void SetDiagnosis(PhoneLinkProblem problem, PhoneLinkWarnings warnings)
    {
        var d = new PhoneLinkDiagnosis(problem, warnings, problem == PhoneLinkProblem.None ? null : $"[fake] 흉내 낸 문제: {problem}\nadb devices -l\n(출력 없음)");
        Diagnosis = d;
        _log($"[fake] 진단 → {problem} / {warnings}");
        DiagnosisChanged?.Invoke(d);
        SetConnected(problem == PhoneLinkProblem.None);
    }

    public async Task<bool> TryFixAsync(PhoneLinkFix fix)
    {
        _log($"[fake] 자동 조치 {fix}");
        await Task.Delay(500);
        if (fix == PhoneLinkFix.InstallCompanion)
        {
            await Task.Delay(1500);   // 설치에는 시간이 걸린다
            SetCompanion(CompanionState.Installed);
            return true;
        }
        if (fix == PhoneLinkFix.DisableUsbDebugging) return true;   // 종료할 때 호출된다. 흉내만 내고 상태는 바꾸지 않는다
        if (fix == PhoneLinkFix.Retry) SetDiagnosis(PhoneLinkProblem.None, Diagnosis.Warnings);
        else SetDiagnosis(Diagnosis.Problem, Diagnosis.Warnings & ~PhoneLinkWarnings.PointerAcceleration);
        return true;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        SetConnected(true);
        return Task.CompletedTask;
    }

    /// <summary>트레이 메뉴에서 연결 끊김/복구를 흉내 낸다 (비상 복귀 확인용).</summary>
    public void SetConnected(bool connected)
    {
        var next = connected ? PhoneLinkState.Ready : PhoneLinkState.Disconnected;
        lock (_gate)
        {
            if (_state == next) return;
            _state = next;
            if (!connected) _inPhone = false;
        }
        _log($"[fake] 상태 → {next}");
        StateChanged?.Invoke(next);
    }

    public void Enter(double yRatio) => Enter(yRatio, PhoneEntryEdge.Left);

    public void Enter(double yRatio, PhoneEntryEdge edge)
    {
        lock (_gate)
        {
            if (_state != PhoneLinkState.Ready) return;
            _inPhone = true;
            _edge = edge;
            double r = Math.Clamp(yRatio, 0, 1);   // 진입 경계를 따라가는 비율 (좌·우 변은 위→아래, 위·아래 변은 왼쪽→오른쪽)
            (_x, _y) = edge switch
            {
                PhoneEntryEdge.Right => (ScreenWidth - 1.0, r * (ScreenHeight - 1)),
                PhoneEntryEdge.Top => (r * (ScreenWidth - 1), 0.0),
                PhoneEntryEdge.Bottom => (r * (ScreenWidth - 1), ScreenHeight - 1.0),
                _ => (0.0, r * (ScreenHeight - 1)),
            };
            _log($"[fake] Enter yRatio={yRatio:F3} → 폰 커서 ({_x:F0},{_y:F0})");
        }
    }

    public void Leave()
    {
        lock (_gate)
        {
            if (!_inPhone) return;
            _inPhone = false;
            _log("[fake] Leave (버튼·키 모두 뗌)");
        }
    }

    public void SendMouse(int dx, int dy, PhoneMouseButtons buttons, int wheel)
    {
        double? exitY = null;
        lock (_gate)
        {
            if (_state != PhoneLinkState.Ready || !_inPhone) return;
            // 들어온 가장자리를 바깥으로 넘으면 ExitRequested, 나머지 가장자리는 화면 끝에서 멈춘다.
            double nx = _x + dx, ny = _y + dy;
            bool crossed = _edge switch
            {
                PhoneEntryEdge.Right => nx > ScreenWidth - 1,
                PhoneEntryEdge.Top => ny < 0,
                PhoneEntryEdge.Bottom => ny > ScreenHeight - 1,
                _ => nx < 0,
            };
            _x = Math.Clamp(nx, 0, ScreenWidth - 1);
            _y = Math.Clamp(ny, 0, ScreenHeight - 1);
            _log($"[fake] 마우스 dx={dx} dy={dy} buttons={buttons} wheel={wheel} → ({_x:F0},{_y:F0})");
            if (crossed)
            {
                _inPhone = false;
                exitY = _edge is PhoneEntryEdge.Top or PhoneEntryEdge.Bottom ? _x / (ScreenWidth - 1) : _y / (ScreenHeight - 1);
            }
        }
        if (exitY is { } y)
        {
            _log($"[fake] {_edge} 경계 넘음 → ExitRequested({y:F3})");
            ExitRequested?.Invoke(y);
        }
    }

    public void SendKeyboard(byte modifiers, ReadOnlySpan<byte> keys)
    {
        lock (_gate)
        {
            if (_state != PhoneLinkState.Ready || !_inPhone) return;
        }
        var sb = new StringBuilder("[fake] 키보드 mod=0x").Append(modifiers.ToString("X2")).Append(" keys=[");
        for (int i = 0; i < keys.Length; i++) sb.Append(i > 0 ? " " : "").Append("0x").Append(keys[i].ToString("X2"));
        _log(sb.Append(']').ToString());
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
