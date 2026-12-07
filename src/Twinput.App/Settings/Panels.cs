using System.Windows.Input;
using Twinput.App.Core;
using Twinput.Contracts;

namespace Twinput.App.Settings;

/// <summary>
/// "새 폰 페어링" 카드 안의 화면 (예전 페어링 창의 흐름을 그대로 옮겼다):
/// 시작 → 폰의 블루투스 설정에서 Twinput 선택 → 폰이 보여 준 6자리 번호를 입력 → 성공(저절로 닫힘) / 실패·시간 초과(다시 시도).
/// 열려 있는 동안 폰 모드 진입을 막고, 닫으면 열어 둔 페어링도 닫는다.
/// </summary>
public sealed class PairingPanelVm : Observable
{
    public static readonly TimeSpan OpenDuration = TimeSpan.FromSeconds(60);

    private readonly IPhoneLink _link;
    private readonly Action<bool> _setBlocked;
    private readonly Func<DateTimeOffset> _now;
    private PairingDisplay? _display;
    private PhonePairing? _last;
    private bool _submitting, _rejected;
    private string _code = "";
    private DateTimeOffset? _pairedAt;

    public PairingPanelVm(IPhoneLink link, Action<bool> setBlocked, Func<DateTimeOffset>? now = null)
    {
        _link = link;
        _setBlocked = setBlocked;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        StartCommand = new RelayCommand(StartAsync);
        RetryCommand = new RelayCommand(StartAsync);
        SubmitCommand = new RelayCommand(SubmitAsync, () => CanSubmit);
        CloseCommand = new RelayCommand(Close);
    }

    public RelayCommand StartCommand { get; }
    public RelayCommand RetryCommand { get; }
    public RelayCommand SubmitCommand { get; }
    public RelayCommand CloseCommand { get; }

    /// <summary>성공 뒤 안내가 저절로 닫힐 때까지 기다리는 시간.</summary>
    public TimeSpan AutoCloseDelay { get; set; } = TimeSpan.FromSeconds(3);

    public bool IsActive => _display != null;
    public bool IsIdle => _display == null;
    public PairingView? View => _display?.View;
    public bool IsSubmitting => _submitting;
    public bool ShowCode => _display?.View == PairingView.Passkey;
    public bool ShowRetry => _display?.CanRetry ?? false;
    public bool ShowTime => _display?.SecondsLeft != null;
    public string TimeText => _display?.SecondsLeft is { } s ? L.F("Pairing_TimeLeft", s) : "";
    public string ErrorText => ShowCode && _rejected ? L.T("Pairing_PasskeyRejected") : "";
    public bool ShowError => ErrorText.Length > 0;
    public bool CanSubmit => ShowCode && !_submitting && PairingModel.IsCompletePasskey(_code);
    public bool CodeEnabled => !_submitting;
    public string PairText => L.T("Menu_PairPhone");
    public string ConfirmText => L.T("Pairing_Confirm");
    public string RetryText => L.T("Pairing_Retry");
    public string CloseText => L.T("Common_Close");

    public string CodeText
    {
        get => _code;
        set
        {
            string clean = PairingModel.SanitizePasskey(value);
            if (clean == _code) return;
            _code = clean;
            _rejected = false;   // 다시 입력하기 시작하면 이전 오류 안내는 지운다
            Raise(); Raise(nameof(CanSubmit)); Raise(nameof(ErrorText)); Raise(nameof(ShowError));
            SubmitCommand.RaiseCanExecuteChanged();
        }
    }

    public string Message
    {
        get
        {
            if (_display == null) return "";
            string device = _display.DeviceName ?? _link.Pairing.DeviceName ?? L.T("Pairing_UnknownDevice");
            return _display.View switch
            {
                PairingView.Starting => L.T("Pairing_Starting"),
                PairingView.Open => _link.DongleName is { } name ? L.F("Pairing_OpenNamed", name) : L.F("Pairing_Open", device),
                PairingView.Passkey => L.T(_submitting ? "Pairing_Submitting" : "Pairing_PasskeyHint"),
                PairingView.Paired => L.T("Pairing_Paired"),
                PairingView.Failed => L.T("Pairing_Failed"),
                PairingView.Expired => L.T("Pairing_Expired"),
                _ => L.T("Pairing_StartFailed"),
            };
        }
    }

    /// <summary>동글의 페어링을 연다. 시작하지 못하면(동글이 없거나 지원하지 않음) 다시 시도 버튼과 함께 알린다.</summary>
    public async Task StartAsync()
    {
        _setBlocked(true);   // 창이 열려 있는 동안은 폰 모드에 들어가지 않는다 (키보드가 폰으로 가면 번호를 칠 수 없다)
        _display = PairingModel.Starting;
        _last = null;
        _submitting = _rejected = false;
        _code = "";
        _pairedAt = null;
        Refresh();
        bool ok;
        try { ok = await _link.OpenPairingAsync(OpenDuration); }
        catch { ok = false; }
        if (_display == null) return;   // 그동안 닫았다
        if (!ok) _display = PairingModel.StartFailed;
        else if (_display.View == PairingView.Starting && _last == null)
        {
            _last = _link.Pairing;   // 상태 알림이 아직 안 왔으면 지금 상태를 읽는다
            _display = PairingModel.Next(_display, _last, _now());
        }
        Refresh();
    }

    /// <summary>폰에 표시된 번호를 동글에 넘긴다. 받아들여지면 결과(성공·실패)는 PairingChanged 로 온다.</summary>
    public async Task SubmitAsync()
    {
        if (!CanSubmit) return;
        string code = _code;
        _submitting = true;
        _rejected = false;
        Refresh();
        bool ok;
        try { ok = await _link.SubmitPasskeyAsync(code); }
        catch { ok = false; }
        if (_display == null) return;
        if (!ok)
        {
            _submitting = false;   // 형식이 틀렸거나 번호를 기다리는 단계가 아님: 오류를 알리고 다시 입력하게 한다.
            _rejected = true;
            Refresh();
        }
    }

    /// <summary>동글에서 새 페어링 상태가 왔다 (UI 스레드에서 부른다).</summary>
    public void Apply(PhonePairing p)
    {
        if (_display == null) return;
        _last = p;
        _display = PairingModel.Next(_display, p, _now());
        if (_display.View != PairingView.Passkey) { _submitting = false; _rejected = false; }
        if (_display.View == PairingView.Paired) _pairedAt = _now();
        Refresh();
    }

    /// <summary>1초마다: 남은 시간을 줄이고, 성공 안내는 잠시 뒤 저절로 닫는다.</summary>
    public void Tick()
    {
        if (_display == null) return;
        if (_display.View == PairingView.Paired && _pairedAt is { } t && _now() - t >= AutoCloseDelay) { Close(); return; }
        var next = PairingModel.Tick(_display, _last, _now());
        if (!ReferenceEquals(next, _display) && next.SecondsLeft != _display.SecondsLeft) { _display = next; Refresh(); }
    }

    /// <summary>페어링 안내를 닫는다 (열어 둔 페어링도 닫고 폰 모드 진입 막기를 푼다). 설정 창을 닫을 때도 부른다.</summary>
    public void Close()
    {
        if (_display == null) return;
        try { _link.ClosePairing(); } catch { }
        _display = null;
        _last = null;
        _submitting = _rejected = false;
        _code = "";
        _setBlocked(false);
        Refresh();
    }
}

/// <summary>동글 펌웨어 업데이트 카드 안의 화면 (예전 진행 창의 흐름): 시작 전 안내 → 진행률 → 성공(새 버전) / 실패(다시 시도).</summary>
public enum FirmwareStage { None, Intro, Updating, Done, Failed }

public sealed class FirmwarePanelVm : Observable
{
    private readonly IPhoneLink _link;
    private readonly Action<bool> _setBusy;
    private readonly Action<Action> _post;
    private bool _updating, _done, _failed;
    private int _percent;
    private string? _installed, _bundled;
    private readonly CancellationTokenSource _cts = new();

    private readonly Func<bool>? _blocked;
    private readonly Action? _onBlocked;

    /// <param name="blocked">true 면 시작하지 않는다 (Twinput 업데이트가 먼저).</param>
    public FirmwarePanelVm(IPhoneLink link, Action<bool> setBusy, Action<Action>? post = null, Func<bool>? blocked = null, Action? onBlocked = null)
    {
        _blocked = blocked;
        _onBlocked = onBlocked;
        _link = link;
        _setBusy = setBusy;
        _post = post ?? (a => a());
        StartCommand = new RelayCommand(RunAsync);
        RetryCommand = new RelayCommand(RunAsync);
        DismissCommand = new RelayCommand(() => { _done = false; Refresh(); });
    }

    public RelayCommand StartCommand { get; }
    public RelayCommand RetryCommand { get; }
    public RelayCommand DismissCommand { get; }

    public FirmwareStage Stage => _updating ? FirmwareStage.Updating
        : _done ? FirmwareStage.Done
        : _failed ? FirmwareStage.Failed
        : _link.DongleFirmware is { UpdateAvailable: true } ? FirmwareStage.Intro
        : FirmwareStage.None;

    public int Percent => _percent;
    public bool HasMessage => Stage != FirmwareStage.None;
    public bool ShowProgress => Stage == FirmwareStage.Updating;
    public bool ShowStart => Stage == FirmwareStage.Intro;
    public bool ShowRetry => Stage == FirmwareStage.Failed;
    public bool ShowDismiss => Stage == FirmwareStage.Done;
    public string PercentText => L.F("Firmware_Progress", _percent);
    public string StartText => L.T("Firmware_Start");
    public string RetryText => L.T("Firmware_Retry");
    public string CloseText => L.T("Common_Close");

    public string VersionsText
    {
        get
        {
            var fw = _link.DongleFirmware;
            string unknown = L.T("Firmware_VersionUnknown");
            string? bundled = _bundled ?? fw?.Bundled;
            if (Stage == FirmwareStage.Done) return L.F("Firmware_VersionDone", bundled ?? unknown);
            return L.F("Firmware_Versions", (_installed ?? fw?.Installed) ?? unknown, bundled ?? unknown);
        }
    }

    public string Message => Stage switch
    {
        FirmwareStage.Intro => L.T("Firmware_Intro"),
        FirmwareStage.Updating => L.T("Firmware_Updating"),
        FirmwareStage.Done => L.F("Firmware_Done", _bundled ?? _link.DongleFirmware?.Bundled ?? L.T("Firmware_VersionUnknown")),
        FirmwareStage.Failed => L.T("Firmware_Failed"),
        _ => "",
    };

    /// <summary>앱에 들어 있는 펌웨어를 동글에 쓴다. 쓰는 동안 폰 모드 진입을 막는다 (끝나면 성공 또는 실패 화면).</summary>
    public async Task RunAsync()
    {
        if (_updating) return;
        if (_blocked?.Invoke() == true) { _onBlocked?.Invoke(); return; }   // 앱 업데이트가 먼저다: 앱이 다시 시작되면 쓰기가 중단된다
        var fw = _link.DongleFirmware;
        _installed = fw?.Installed;
        _bundled = fw?.Bundled;
        _updating = true;
        _done = _failed = false;
        _percent = 0;
        Refresh();
        _setBusy(true);
        bool ok;
        try
        {
            var progress = new DirectProgress(p => _post(() => { _percent = (int)Math.Round(Math.Clamp(p, 0, 1) * 100); Refresh(); }));
            ok = await _link.UpdateDongleFirmwareAsync(progress, _cts.Token);
        }
        catch { ok = false; }
        _post(() =>
        {
            _setBusy(false);
            _updating = false;
            _done = ok;
            _failed = !ok;
            if (ok) _percent = 100;
            Refresh();
        });
    }
}

/// <summary>"폰 도우미 앱 받기" 카드: 다운로드 주소의 QR 코드, 주소 글자와 복사, 설치 안내.</summary>
public sealed class QrPanelVm : Observable
{
    private readonly Action<string> _copy;
    private string _feedback = "";

    public QrPanelVm(Action<string> copy)
    {
        _copy = copy;
        Matrix = QrCodeMatrix.Create(CompanionDownload.Url);
        CopyCommand = new RelayCommand(() =>
        {
            try { _copy(CompanionDownload.Url); Feedback = L.T("CompanionDl_Copied"); }
            catch { Feedback = L.T("CompanionDl_CopyFailed"); }
        });
    }

    public bool[,] Matrix { get; }
    public string Url => CompanionDownload.Url;
    public RelayCommand CopyCommand { get; }
    public string Steps => L.T("CompanionDl_Steps");
    public string Optional => L.T("CompanionDl_Optional");
    public string CopyText => L.T("CompanionDl_Copy");
    public string Feedback { get => _feedback; private set => Set(ref _feedback, value); }

    public override void Refresh()
    {
        _feedback = "";
        base.Refresh();
    }
}

/// <summary>"직접 입력" 카드: 폰 화면 크기(세로로 든 상태의 픽셀). 범위 안의 값이면 바로 적용·저장한다.</summary>
public sealed class CustomSizePanelVm : Observable
{
    private readonly ISettingsHost _host;
    private int _width, _height;
    private bool _invalid;

    public CustomSizePanelVm(ISettingsHost host)
    {
        _host = host;
        var cur = host.Settings.CustomScreenSize ?? (1080, 2340);
        _width = cur.Width;
        _height = cur.Height;
    }

    public int Width { get => _width; set { _width = value; Apply(); Raise(); } }
    public int Height { get => _height; set { _height = value; Apply(); Raise(); } }
    public bool Invalid => _invalid;
    public string ErrorText => _invalid ? L.F("Custom_RangeError", PhoneModels.MinSize, PhoneModels.MaxSize) : "";
    public string WidthLabel => L.T("Custom_Width");
    public string HeightLabel => L.T("Custom_Height");

    private void Apply()
    {
        _invalid = !PhoneModels.IsValidSize(_width, _height);
        if (!_invalid) ScreenSizeOption.ChooseCustom(_host.Link, _host.Settings, _width, _height);
        Raise(nameof(Invalid)); Raise(nameof(ErrorText));
    }

    public override void Refresh()
    {
        var cur = _host.Settings.CustomScreenSize;
        if (cur is { } c) { _width = c.Width; _height = c.Height; _invalid = false; }
        base.Refresh();
    }
}

/// <summary>"폰 위치" 카드: 모니터 배치 그림(끌어서 빈 변에 놓기)과 식별 버튼. 고르면 바로 적용·저장한다.</summary>
public sealed class PositionPanelVm : Observable
{
    private readonly ISettingsHost _host;

    public PositionPanelVm(ISettingsHost host)
    {
        _host = host;
        IdentifyCommand = new RelayCommand(host.IdentifyMonitors);
    }

    public RelayCommand IdentifyCommand { get; }
    public IReadOnlyList<MonitorInfo> Monitors => _host.GetMonitors();
    public ResolvedSlot? Current => _host.CurrentSlot;

    /// <summary>그림에서 폰 자리를 골랐다: 저장하고 바로 적용한다.</summary>
    public void Select(SlotCandidate slot)
    {
        _host.ApplySlot(slot);
        Refresh();
    }

    /// <summary>"모니터 2의 오른쪽 변"처럼 지금 폰 자리를 글자로 보여 준다.</summary>
    public string Summary
    {
        get
        {
            if (Current is not { } s) return "";
            var monitors = Monitors;
            var numbers = LayoutView.Numbers(monitors);
            var m = monitors.FirstOrDefault(x => x.Bounds == s.Monitor);
            string num = m != null && numbers.TryGetValue(m.Id, out int n) ? n.ToString() : "?";
            string side = L.T("Side_" + s.Side);
            return L.F("Position_Summary", num, side);
        }
    }

    public string IdentifyText => L.T("Slot_Identify");
}

/// <summary>"연결" 페이지 맨 위의 상태 카드: 연결 상태, 문제가 있으면 원인과 해결 단계, 다시 시도·포인터 가속 끄기·로그 열기 (예전 연결 문제 안내 창).</summary>
public sealed class StatusPanelVm : Observable
{
    private readonly ISettingsHost _host;
    private string _statusKey = "";
    private bool _busy, _showDetail;

    public StatusPanelVm(ISettingsHost host)
    {
        _host = host;
        RetryCommand = new RelayCommand(() => RunFixAsync(PhoneLinkFix.Retry, "Guide_RetryRunning", "Guide_RetryFail"));
        FixAccelCommand = new RelayCommand(() => RunFixAsync(PhoneLinkFix.DisablePointerAcceleration, "Guide_AccelDone", "Guide_AccelFail"));
        OpenLogCommand = new RelayCommand(host.OpenLogFile);
        ToggleDetailCommand = new RelayCommand(() => { _showDetail = !_showDetail; Refresh(); });
    }

    public RelayCommand RetryCommand { get; }
    public RelayCommand FixAccelCommand { get; }
    public RelayCommand OpenLogCommand { get; }
    public RelayCommand ToggleDetailCommand { get; }

    private PhoneLinkDiagnosis Diagnosis => _host.Link.Diagnosis;

    public TrayIconKind Kind => TrayStatus.SelectIcon(_host.Paused, _host.Controller.Mode, _host.Link.State, Diagnosis);

    private Guidance? Guidance => GuidanceTable.For(Diagnosis.Problem, usbLinkEnabled: _host.Settings.UsbLinkEnabled, dongleName: _host.Link.Pairing.DeviceName);

    /// <summary>한 줄 상태 (트레이 툴팁과 같은 문구).</summary>
    public string Headline => TrayStatus.StatusText(Kind, Diagnosis);

    /// <summary>"Twinput 동글(블루투스)로 연결됨" 같은 연결 방식. 연결되지 않았으면 빈 글자.</summary>
    public string ConnectionText => _host.Link.State != PhoneLinkState.Ready ? ""
        : L.T(_host.Link.Pairing.Stage != PhonePairingStage.Unsupported ? "Status_ViaDongle" : "Status_ViaUsb");

    public bool HasProblem => Guidance != null;
    public string Cause => Guidance?.Cause ?? "";
    public string StepsText => Guidance == null ? "" : string.Join(Environment.NewLine, Guidance.Steps.Select((s, i) => $"{i + 1}. {s}"));
    public bool ShowRetry => Guidance?.CanRetry ?? false;
    public bool HasAccelWarning => (Diagnosis.Warnings & PhoneLinkWarnings.PointerAcceleration) != 0;
    public string AccelText => GuidanceTable.PointerAccelerationCause() + Environment.NewLine + Environment.NewLine + GuidanceTable.PointerAccelerationManual();
    public string StatusMessage => _statusKey.Length == 0 ? "" : L.T(_statusKey);
    public bool HasStatusMessage => _statusKey.Length > 0;
    public bool ShowDetail => _showDetail;
    public string DetailText => string.IsNullOrWhiteSpace(Diagnosis.Detail) ? L.T("Guide_NoDetail") : Diagnosis.Detail!.Replace("\n", Environment.NewLine);
    public string DetailToggleText => L.T(_showDetail ? "Guide_DetailsHide" : "Guide_DetailsShow");
    public string RetryText => L.T("Guide_Retry");
    public string FixAccelText => L.T("Guide_FixAccel");
    public string OpenLogText => L.T("Guide_OpenLog");
    public string WarnTitle => L.T("Guide_WarnBox");

    private async Task RunFixAsync(PhoneLinkFix fix, string okKey, string failKey)
    {
        if (_busy) return;
        _busy = true;
        _statusKey = "Guide_Working";
        Refresh();
        try { _statusKey = await _host.Link.TryFixAsync(fix) ? okKey : failKey; }
        catch (Exception ex)
        {
            Logger.Info("auto-fix failed: " + ex.Message);
            _statusKey = failKey;
        }
        finally
        {
            _busy = false;
            Refresh();
        }
    }
}
