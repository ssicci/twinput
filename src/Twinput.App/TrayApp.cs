using Twinput.App.Core;
using Twinput.App.Native;
using Twinput.App.Settings;
using Twinput.Contracts;

namespace Twinput.App;

/// <summary>
/// 트레이 UI와 조립. 입력 훅·상태 기계·IPhoneLink 를 묶고, 종료 시 정리를 보장한다.
/// 트레이 아이콘을 왼쪽 클릭하면 설정 창(WPF, Windows 11 설정 앱 모양)이 열리고, 오른쪽 클릭하면 짧은 메뉴
/// (설정 열기, 일시 정지/재개, 새 폰 페어링, 종료)가 뜬다. 모든 설정과 기능은 설정 창에 있다 (<see cref="SettingsViewModel"/>).
/// 설정 창이 앱에게 부탁하는 일은 <see cref="ISettingsHost"/> 로 받는다.
/// </summary>
internal sealed class TrayApp : ApplicationContext, ISettingsHost
{
    private readonly Control _ui = new();
    private readonly NotifyIcon _tray = new();
    private readonly IPhoneLink _link;
    private readonly ModeController _controller;
    private readonly InputInterceptor _interceptor;
    private readonly CancellationTokenSource _cts = new();
    private readonly ToolStripMenuItem _openItem = new(), _pauseItem = new(), _pairItem = new(), _exitItem = new();
    private readonly ProblemNotifier _notifier = new(TimeSpan.FromSeconds(2));
    private readonly System.Windows.Forms.Timer _notifyTimer = new() { Interval = 500 };
    private readonly WindowsToast? _toast = WindowsToast.TryCreate();
    private readonly UpdateController _updates;
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 10_000 };
    private readonly SettingsStore _settings;
    private readonly Autostart? _autostart;
    private readonly SettingsViewModel _settingsVm;
    private SettingsWindow? _settingsWindow;
    private EdgeCrossingOverlay? _edgeOverlay;
    private bool _companionPresent, _companionAutoTried;
    private bool _companionBusy;
    private bool _paused, _shutdown, _problemShown;
    private bool _firmwareBusy;
    private readonly EntryBlockers _blockers = new();
    private List<MonitorInfo> _monitors = new();
    private string _layoutKey = "";
    private readonly HashSet<string> _guidedKeys = new();
    private readonly System.Windows.Forms.Timer _displayTimer = new() { Interval = 800 };

    public TrayApp(string[] args)
    {
        _ = _ui.Handle;   // UI 스레드로 옮길 수 있게 핸들을 미리 만든다
        var settings = new SettingsStore(AppInfo.SettingsPath);
        settings.EnsureUsbLinkDefault();   // 설정을 쓰는 다른 코드보다 먼저: 이전부터 쓰던 설치는 USB 연결을 켜 둔 채로 이어 간다
        L.SetLanguage(settings.Language);

        _link = PhoneLinkFactory.Create(args, Logger.Info);   // 조립 지점은 PhoneLinkFactory 한 곳
        UsbLinkOption.Apply(_link, settings);
        ScreenSizeOption.Apply(_link, settings);   // 고른 폰 기종의 화면 크기 (동글이 커서 위치 추정에 쓴다)
        KeepScreenOnOption.Apply(_link, settings);   // 링크를 만든 직후, 시작하기 전에 저장된 설정을 넣는다
        var screen = new Win32Screen();
        _controller = new ModeController(_link, screen, settings.Guard);
        _controller.ModeChanged += mode => { Logger.Info($"모드 → {mode}"); RefreshTray(); };
        _controller.Crossed += (slot, to) =>
        {
            if (!settings.EdgeCrossingEffect || _shutdown) return;
            _edgeOverlay ??= new EdgeCrossingOverlay();
            _edgeOverlay.Play(slot, to);
        };
        _link.DongleFirmwareChanged += _ => PostUi(MaybeNotifyFirmware);
        _link.StateChanged += s => PostUi(() => { Logger.Info($"링크 상태 → {s}"); _controller.OnLinkStateChanged(s); OnLinkChanged(); });
        _link.ExitRequested += y => PostUi(() => _controller.OnExitRequested(y));
        _link.DiagnosisChanged += d => PostUi(() => { Logger.Info($"진단 → {d.Problem} / {d.Warnings}"); OnLinkChanged(); });

        _updates = new UpdateController(new UpdateService(), settings, () => Shutdown(ExitReason.Update), () => _firmwareBusy);
        _settings = settings;
        _companionPresent = settings.CompanionPresent;
        _autostart = _updates.LauncherPath is { } launcher ? new Autostart(launcher) : null;

        _settingsVm = new SettingsViewModel(this);

        // 오른쪽 클릭 메뉴: 설정 열기, 일시 정지/재개, 새 폰 페어링, 종료 (나머지는 모두 설정 창에 있다)
        _openItem.Font = new Font(_openItem.Font, FontStyle.Bold);
        _openItem.Click += (_, _) => OpenSettings();
        _pauseItem.Click += (_, _) => SetPaused(!_paused);
        _pairItem.Click += (_, _) => StartPairingFromMenu();
        _exitItem.Click += (_, _) => ExitApp();
        var strip = new ContextMenuStrip();
        strip.Items.AddRange(new ToolStripItem[] { _openItem, _pauseItem, _pairItem, new ToolStripSeparator(), _exitItem });
        // 열 때마다 현재 상태(일시 정지 체크, 페어링 가능 여부)와 Windows 의 라이트·다크를 다시 읽는다
        strip.Opening += (_, _) => { ApplyTrayLanguage(); WinFormsTheme.Apply(strip, AppTheme.IsSystemDark()); };
        if (_link is FakePhoneLink fake) AddFakeMenu(strip, fake);
        _tray.ContextMenuStrip = strip;
        ApplyTrayLanguage();

        // 언어가 바뀌면 트레이 메뉴, 툴팁, 열려 있는 설정 창이 바로 바뀐다 (설정 창은 뷰모델이 스스로 다시 읽는다).
        L.Changed += () =>
        {
            Logger.Info("언어 → " + L.Lang);
            ApplyTrayLanguage();
            RefreshTray();
            _updates.ApplyLanguage();
        };

        if (_toast != null)
            _toast.Activated += arg => PostUi(() =>
            {
                Logger.Info("알림 클릭: " + arg);
                if (arg == ToastXml.Retry) _ = _link.TryFixAsync(PhoneLinkFix.Retry);
                else if (arg == ToastXml.Firmware) OpenSettings(SettingsPageId.Dongle);
                else if (arg == ToastXml.Layout) OpenSettings(SettingsPageId.Phone);
                else OpenSettings(SettingsPageId.Connection);   // 연결 문제 안내는 설정 창의 연결 페이지에 있다
            });
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenSettings(); };   // 왼쪽 클릭: 설정 창
        _tray.Visible = true;
        RefreshTray();
        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
        // Windows 의 라이트·다크가 바뀌면 열려 있는 업데이트 창도 바로 바꾼다 (설정 창은 스스로, 메뉴는 열 때마다 따른다).
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        _notifyTimer.Tick += (_, _) => CheckNotify();
        _notifyTimer.Start();

        // 시작 10초 뒤, 이후 6시간마다 확인한다. 폰 모드나 동글 펌웨어를 쓰는 중에는 창을 띄우지 않고 5분 뒤로 미룬다.
        _updateTimer.Tick += (_, _) =>
        {
            if (_controller.Mode == InputMode.Phone || _firmwareBusy) { _updateTimer.Interval = 5 * 60 * 1000; return; }
            _updateTimer.Interval = 6 * 60 * 60 * 1000;
            _ = _updates.CheckAsync(manual: false);
        };
        if (_updates.IsInstalled) _updateTimer.Start();

        _interceptor = new InputInterceptor(_controller);
        // 모니터 구성이 바뀌면(꽂기·뽑기·배치·해상도) 폰 모드를 풀고 그 구성의 프로필을 다시 고른다.
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _displayTimer.Tick += (_, _) => { _displayTimer.Stop(); ApplyLayout(); };
        ApplyLayout(initial: true);
        Logger.Info("입력 훅 설치됨. 폰 모드 비상 복귀: Ctrl+Alt+Esc. 로그: " + Logger.FilePath);

        _ = StartLinkAsync();
        PostUi(ShowLegacyNotice);
    }

    // ------------------------------------------------------------------ 설정 창

    /// <summary>설정 창을 연다 (이미 열려 있으면 앞으로 가져온다). <paramref name="page"/> 가 있으면 그 페이지로 간다.</summary>
    public void OpenSettings(SettingsPageId? page = null)
    {
        if (_shutdown) return;
        if (page is { } p) _settingsVm.Navigate(p);
        if (_settingsWindow is { } open)
        {
            if (open.WindowState == System.Windows.WindowState.Minimized) open.WindowState = System.Windows.WindowState.Normal;
            open.Activate();
            // 트레이 앱은 포커스를 뺏지 못하므로 잠깐 맨 위로 올렸다가 원래대로 둔다.
            open.Topmost = true;
            open.Topmost = false;
            return;
        }
        var window = new SettingsWindow(_settingsVm);
        _settingsWindow = window;
        window.Closed += (_, _) => _settingsWindow = null;
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(window);   // WinForms 메시지 루프 안에서도 Tab·Enter 가 동작한다
        window.Show();
        window.Activate();
    }

    /// <summary>오른쪽 클릭 메뉴의 "새 폰 페어링…": 설정 창의 연결 페이지를 열고 페어링을 시작한다.</summary>
    private void StartPairingFromMenu()
    {
        OpenSettings(SettingsPageId.Connection);
        if (_settingsVm.Pairing.StartCommand.CanExecute(null)) _settingsVm.Pairing.StartCommand.Execute(null);
    }

    private void ApplyTrayLanguage()
    {
        _openItem.Text = L.T("Tray_OpenSettings");
        _pauseItem.Text = L.T(_paused ? "Tray_Resume" : "Tray_PauseItem");
        _pauseItem.Checked = _paused;
        _pairItem.Text = L.T("Menu_PairPhone");
        _pairItem.Available = _link.Pairing.Stage != PhonePairingStage.Unsupported;
        _exitItem.Text = L.T("Menu_Exit");
    }

    // ------------------------------------------------------------------ ISettingsHost

    IPhoneLink ISettingsHost.Link => _link;
    SettingsStore ISettingsHost.Settings => _settings;
    ModeController ISettingsHost.Controller => _controller;
    bool ISettingsHost.Paused => _paused;
    void ISettingsHost.SetPaused(bool paused) => SetPaused(paused);
    void ISettingsHost.SetEntryBlocked(string reason, bool on) => SetEntryBlocked(reason, on);

    void ISettingsHost.SetFirmwareBusy(bool busy)
    {
        _firmwareBusy = busy;
        Logger.Info("동글 펌웨어 쓰기 " + (busy ? "시작" : "끝"));
        RefreshTray();
    }

    bool ISettingsHost.Confirm(string textKey)
        => MessageBox.Show(L.T(textKey), "Twinput", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK;

    void ISettingsHost.Notify(string textKey, bool warning)
        => MessageBox.Show(L.T(textKey), "Twinput", MessageBoxButtons.OK, warning ? MessageBoxIcon.Warning : MessageBoxIcon.Information);

    IReadOnlyList<MonitorInfo> ISettingsHost.GetMonitors()
    {
        try { _monitors = MonitorProvider.Current(); } catch (Exception ex) { Logger.Info("모니터 조회 실패: " + ex.Message); }
        return _monitors;
    }

    ResolvedSlot? ISettingsHost.CurrentSlot => _controller.Slot;

    void ISettingsHost.ApplySlot(SlotCandidate c)
    {
        _controller.EmergencyExit();
        _monitors = MonitorProvider.Current();
        _settings.SaveProfile(new LayoutProfile { Key = PhoneSlots.KeyOf(_monitors), Slot = PhoneSlots.ToSetting(c) });
        _controller.Slot = c.ToResolved();
        Logger.Info($"폰 자리 저장: {c.Side} {c.Span.Start}~{c.Span.End}");
    }

    void ISettingsHost.IdentifyMonitors() => IdentifyOverlay.Show(MonitorProvider.Current());

    string ISettingsHost.VersionText => $"Twinput v{AppInfo.Version}";
    bool ISettingsHost.IsInstalled => _updates.IsInstalled;
    bool ISettingsHost.AppUpdateBusy => _updates.IsBusy;
    AutostartState ISettingsHost.GetAutostart() => _autostart?.GetState() ?? AutostartState.Off;

    void ISettingsHost.SetAutostart(bool on)
    {
        if (_autostart == null) return;
        try
        {
            if (on) _autostart.Enable(); else _autostart.Disable();
            Logger.Info("autostart → " + _autostart.GetState());
        }
        catch (Exception ex) { Logger.Info("autostart change failed: " + ex.Message); }
    }

    Task ISettingsHost.CheckForUpdatesAsync() => _updates.CheckAsync(manual: true);
    void ISettingsHost.OpenInstallFolder() => OpenFolder(_updates.InstallDir);

    void ISettingsHost.OpenLogFile()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{Logger.FilePath}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Info("open log failed: " + ex.Message); }
    }

    void ISettingsHost.OpenHelp()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UpdateService.RepoUrl + "#readme") { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Info("open help failed: " + ex.Message); }
    }

    Task ISettingsHost.InstallCompanionAsync() => InstallCompanionAsync();
    bool ISettingsHost.CompanionBusy => _companionBusy;

    void ISettingsHost.CopyText(string text) => Clipboard.SetText(text);
    void ISettingsHost.Post(Action action) => PostUi(action);

    // ------------------------------------------------------------------ 동작

    /// <summary>폰 모드 진입을 막는 이유를 켜고 끈다 (이유가 하나라도 남아 있으면 막는다).</summary>
    private void SetEntryBlocked(string reason, bool on) => _controller.EntryBlocked = _blockers.Set(reason, on);

    /// <summary>
    /// 동글 펌웨어 업데이트가 있으면 한 번만 알린다 (같은 버전은 다시 알리지 않는다). 순서: 앱 업데이트가 먼저다 —
    /// 펌웨어는 앱에 들어 있어서 앱을 새로 설치한 뒤에야 새 펌웨어가 생기고, 앱 업데이트는 앱을 다시 시작한다.
    /// 그래서 앱 업데이트를 확인·내려받는 중이거나 업데이트 창이 열려 있는 동안, 그리고 폰 모드 중에는 알림을 미룬다.
    /// </summary>
    private void MaybeNotifyFirmware()
    {
        var fw = _link.DongleFirmware;
        if (!FirmwareNotice.ShouldNotify(fw, _settings.FirmwareNoticeVersion)) return;
        if (_updates.IsBusy || _firmwareBusy || _controller.Mode == InputMode.Phone) return;
        _settings.FirmwareNoticeVersion = fw!.Bundled;
        Logger.Info($"동글 펌웨어 업데이트 알림: {fw.Installed} → {fw.Bundled}");
        if (_toast?.ShowFirmwarePrompt(fw.Installed, fw.Bundled) == true) return;
        // Windows 알림을 쓸 수 없으면 트레이 풍선 알림으로, 클릭하면 설정 창의 동글 페이지를 연다.
        _tray.BalloonTipClicked -= OnFirmwareBalloonClicked;
        _tray.BalloonTipClicked += OnFirmwareBalloonClicked;
        _tray.ShowBalloonTip(10_000, L.T("Firmware_Title"), L.F("Toast_FirmwareText", fw.Installed ?? L.T("Firmware_VersionUnknown"), fw.Bundled ?? L.T("Firmware_VersionUnknown")), ToolTipIcon.Info);
    }

    private void OnFirmwareBalloonClicked(object? sender, EventArgs e) => OpenSettings(SettingsPageId.Dongle);

    private void ShowLegacyNotice()
    {
        var m = Program.Migration;
        if (m == null || !m.OldInstalled || _settings.LegacyNoticeShown) return;
        string text = L.T("Legacy_Notice");
        if (m.OldRunning) text += Environment.NewLine + Environment.NewLine + L.T("Legacy_Running");
        _settings.LegacyNoticeShown = true;
        Logger.Info("옛 PhoneEdge 안내 표시");
        MessageBox.Show(text, "Twinput", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>
    /// 폰 도우미 앱을 설치·업데이트한다. 처음 설치할 때는 무엇을 하는지 먼저 확인받는다.
    /// <paramref name="silent"/> 는 이미 설치된 앱의 자동 업데이트로, 확인 창과 결과 창을 띄우지 않는다
    /// (실패하면 설정 창의 "업데이트" 버튼이 그대로 남아 직접 할 수 있다).
    /// </summary>
    private async Task InstallCompanionAsync(bool silent = false)
    {
        if (_companionBusy) return;
        var state = _link.Companion;
        if (!silent && CompanionMenuModel.NeedsConfirmation(state)
            && MessageBox.Show(L.T("Companion_Confirm"), L.T("Companion_ConfirmTitle"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;

        _companionBusy = true;
        _settingsVm.RefreshAll();
        bool ok = false;
        try { ok = await _link.TryFixAsync(PhoneLinkFix.InstallCompanion); }
        catch (Exception ex) { Logger.Info("companion install failed: " + ex.Message); }
        finally
        {
            _companionBusy = false;
            _settingsVm.RefreshAll();
        }
        Logger.Info((silent ? "companion auto-update: " : "companion install: ") + (ok ? "done" : "failed") + ", state " + _link.Companion);
        if (silent) return;
        if (ok) MessageBox.Show(L.T("Companion_Done"), "Twinput", MessageBoxButtons.OK, MessageBoxIcon.Information);
        else MessageBox.Show(L.T("Companion_Failed"), "Twinput", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private static void OpenFolder(string dir)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Info("open folder failed: " + ex.Message); }
    }

    private static void AddFakeMenu(ContextMenuStrip strip, FakePhoneLink fake)
    {
        var dev = new ToolStripMenuItem("(dev) Simulate problem");
        dev.DropDownItems.Add("Healthy", null, (_, _) => fake.SetDiagnosis(PhoneLinkProblem.None, fake.Diagnosis.Warnings));
        foreach (var p in Enum.GetValues<PhoneLinkProblem>().Where(p => p != PhoneLinkProblem.None))
        {
            var problem = p;
            dev.DropDownItems.Add(problem.ToString(), null, (_, _) => fake.SetDiagnosis(problem, fake.Diagnosis.Warnings));
        }
        dev.DropDownItems.Add(new ToolStripSeparator());
        foreach (var cs in Enum.GetValues<CompanionState>())
        {
            var state = cs;
            dev.DropDownItems.Add("Companion: " + state, null, (_, _) => fake.SetCompanion(state));
        }
        dev.DropDownItems.Add(new ToolStripSeparator());
        dev.DropDownItems.Add("Warning: pointer acceleration on", null, (_, _) =>
            fake.SetDiagnosis(fake.Diagnosis.Problem, fake.Diagnosis.Warnings | PhoneLinkWarnings.PointerAcceleration));
        dev.DropDownItems.Add("No warnings", null, (_, _) => fake.SetDiagnosis(fake.Diagnosis.Problem, PhoneLinkWarnings.None));
        dev.DropDownItems.Add(new ToolStripSeparator());
        dev.DropDownItems.Add("Pairing: phone shows a number (type 123456)", null, (_, _) => fake.SimulatePhoneStartsPairing());
        dev.DropDownItems.Add("Pairing: succeeds", null, (_, _) => fake.SimulatePairingResult(true));
        dev.DropDownItems.Add("Pairing: fails", null, (_, _) => fake.SimulatePairingResult(false));
        dev.DropDownItems.Add("Pairing: not supported", null, (_, _) => fake.SetPairingSupported(false));
        dev.DropDownItems.Add("Pairing: supported", null, (_, _) => fake.SetPairingSupported(true));
        dev.DropDownItems.Add(new ToolStripSeparator());
        dev.DropDownItems.Add("Firmware: update available (0.2.1 → 0.3.0)", null, (_, _) => fake.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false)));
        dev.DropDownItems.Add("Firmware: up to date (0.3.0)", null, (_, _) => fake.SetFirmware(new DongleFirmware("0.3.0", "0.3.0", false, false)));
        dev.DropDownItems.Add("Firmware: no dongle", null, (_, _) => fake.SetFirmware(null));
        dev.DropDownItems.Add("Firmware: next update fails", null, (_, _) => { fake.FirmwareUpdateFails = !fake.FirmwareUpdateFails; });
        dev.DropDownItems.Add(new ToolStripSeparator());
        dev.DropDownItems.Add("Disconnect (no diagnosis)", null, (_, _) => fake.SetConnected(false));
        strip.Items.Insert(strip.Items.Count - 2, dev);   // 종료 구분선 앞
    }

    private async Task StartLinkAsync()
    {
        try { await _link.StartAsync(_cts.Token); }
        catch (Exception ex) { Logger.Info("링크 시작 실패: " + ex.Message); }
    }

    private void PostUi(Action action)
    {
        try
        {
            if (!_ui.IsDisposed && _ui.IsHandleCreated) _ui.BeginInvoke(action);
        }
        catch (ObjectDisposedException) { }
    }

    private void OnLinkChanged()
    {
        // 폰이 빠지면 엔진은 Unknown 으로 돌리므로, 마지막으로 확인한 값(있음/없음)만 기억한다.
        var companion = _link.Companion;
        if (companion != CompanionState.Unknown)
        {
            bool present = companion is CompanionState.Installed or CompanionState.NeedsUpdate;
            if (present != _companionPresent) { _companionPresent = present; _settings.CompanionPresent = present; }
        }
        RefreshTray();
    }

    private void CheckNotify()
    {
        MaybeNotifyFirmware();   // 앱 업데이트 창이 닫힌 뒤 미뤄 둔 펌웨어 알림을 보여 준다
        if (_firmwareBusy) return;   // 펌웨어를 쓰는 동안은 연결이 끊기는 게 정상이므로 연결 문제 알림을 내지 않는다
        var d = _link.Diagnosis;
        bool ready = _link.State == PhoneLinkState.Ready;

        // 이미 설치된 도우미 앱은 새 버전이 있으면 묻지 않고 업데이트한다 (연결마다 한 번).
        if (!ready) _companionAutoTried = false;
        if (CompanionMenuModel.ShouldAutoUpdate(_link.Companion, ready, _companionBusy, _controller.Mode == InputMode.Phone, _companionAutoTried))
        {
            _companionAutoTried = true;
            _ = InstallCompanionAsync(silent: true);
        }

        if (_problemShown && (ready || d.Problem is PhoneLinkProblem.None or PhoneLinkProblem.NoDevice))
        {
            _toast?.ClearProblem();   // 해결됐거나 선을 뽑았으면 알림 센터에서도 지운다
            _problemShown = false;
        }
        // 도우미 앱이 있으면 꽂은 직후 USB 디버깅이 켜질 때까지 PC 에는 2~3초 "꺼짐"으로 보인다. 그동안은 알리지 않는다.
        TimeSpan? delay = _companionPresent && d.Problem == PhoneLinkProblem.DebuggingOff ? TimeSpan.FromSeconds(10) : null;
        if (_notifier.Update(d.Problem, ready, DateTime.UtcNow, delay) is { } problem
            && GuidanceTable.For(problem, usbLinkEnabled: _settings.UsbLinkEnabled, dongleName: _link.Pairing.DeviceName) is { } g)
        {
            _problemShown = true;
            if (_toast?.ShowProblem(g) == true)
            {
                Logger.Info($"Windows 알림 표시: {problem}");
            }
            else
            {
                OpenSettings(SettingsPageId.Connection);   // Windows 알림을 쓸 수 없으면 설정 창의 연결 페이지를 직접 띄운다
                Logger.Info($"설정 창(연결) 표시: {problem}");
            }
        }
    }

    /// <summary>
    /// 지금 모니터 구성에 맞는 배치 프로필을 골라 적용한다. 처음 보는 구성이면 기본값으로 시작하고, 한 번 안내한다.
    /// 0.6 의 PhoneSide 설정이 있으면 이때 프로필로 옮기고 지운다.
    /// </summary>
    private void ApplyLayout(bool initial = false)
    {
        try
        {
            _monitors = MonitorProvider.Current();
            if (_monitors.Count == 0) return;
            var sel = ProfileSelector.Select(_settings.Profiles, _monitors, _settings.LegacyPhoneSide);
            if (sel.ProfileToSave != null) _settings.SaveProfile(sel.ProfileToSave);
            if (sel.Migrated) _settings.ClearLegacyPhoneSide();
            _layoutKey = sel.Key;
            _controller.Slot = sel.Slot;   // 폰 모드 중이면 먼저 노트북으로 복귀한다
            Logger.Info($"모니터 구성 {_monitors.Count}개, 폰 자리 {sel.Slot.Side} {sel.Slot.SpanStart}~{sel.Slot.SpanEnd}"
                + (sel.Migrated ? " (0.6 설정에서 이전)" : sel.NeedsGuidance ? " (처음 보는 구성)" : ""));
            if (sel.NeedsGuidance && _guidedKeys.Add(sel.Key)) AnnounceNewLayout();
            _settingsVm.RefreshAll();
        }
        catch (Exception ex) { Logger.Info("배치 적용 실패: " + ex.Message); }
    }

    /// <summary>처음 보는 구성: Windows 알림으로, 꺼져 있으면 설정 창의 폰 페이지를 바로 띄워 폰 위치를 정해 달라고 안내한다.</summary>
    private void AnnounceNewLayout()
    {
        if (_toast?.ShowLayoutPrompt() == true) { Logger.Info("폰 위치 안내 알림 표시"); return; }
        OpenSettings(SettingsPageId.Phone);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => PostUi(() =>
    {
        if (_shutdown) return;
        _controller.EmergencyExit();   // 모니터가 바뀌는 동안 폰 모드에 남지 않게 먼저 노트북으로
        _displayTimer.Stop();
        _displayTimer.Start();         // 변경 알림이 연달아 오므로 잠잠해진 뒤 한 번만 다시 판정한다
    });

    private void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        _controller.Enabled = !paused;
        Logger.Info(paused ? "paused" : "resumed");
        ApplyTrayLanguage();
        RefreshTray();
        _settingsVm.RefreshAll();
    }

    private void RefreshTray()
    {
        var d = _link.Diagnosis;
        var kind = TrayStatus.SelectIcon(_paused, _controller.Mode, _link.State, d);
        _tray.Icon = TrayIcons.Get(kind, TrayIcons.TraySize);
        _tray.Text = TrayStatus.Tooltip(kind, d);
        _settingsVm.RefreshAll();   // 열려 있는 설정 창의 상태 카드도 바로 바뀐다
    }

    private void ExitApp()
    {
        // 동글에 펌웨어를 쓰는 중에 종료하면 쓰기가 중단된다 (다시 시도하면 되지만 확인한다).
        if (_firmwareBusy && MessageBox.Show(L.T("Firmware_ExitConfirm"), "Twinput", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        Shutdown(ExitReason.UserExit);
        ExitThread();
    }

    /// <summary>
    /// 훅 해제와 폰 모드 정리. 정상 종료·예외·프로세스 종료 어디서든 호출되며 여러 번 불려도 안전하다.
    /// </summary>
    public void Shutdown(ExitReason reason = ExitReason.Other)
    {
        if (_shutdown) return;
        _shutdown = true;
        try { Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding; } catch { }
        try { Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; } catch { }
        try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; _displayTimer.Stop(); } catch { }
        try { _settingsWindow?.Close(); _settingsVm.Dispose(); } catch { }
        try { _controller.EmergencyExit(); } catch { }
        try { _interceptor.Dispose(); } catch { }
        DisableUsbDebuggingOnExit(reason);   // 링크를 정리하기 전에 (폰이 아직 연결된 동안) 한다
        try { _notifyTimer.Stop(); _updateTimer.Stop(); _cts.Cancel(); } catch { }
        try { _link.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); } catch { }
        try { _tray.Visible = false; _tray.Dispose(); } catch { }
        Logger.Info("종료");
        Logger.Flush();
    }

    private void OnUserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (AppTheme.MayChangeTheme(e.Category)) PostUi(() => _updates.ApplyTheme(AppTheme.IsSystemDark()));
    }

    /// <summary>Windows 로그오프·종료. 트레이 종료와 같이 처리한다.</summary>
    private void OnSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e)
    {
        Logger.Info("session ending: " + e.Reason);
        Shutdown(ExitReason.SessionEnding);
    }

    /// <summary>종료할 때 폰의 USB 디버깅을 끈다 (은행·증권 앱이 USB 디버깅이 켜져 있으면 실행을 거부한다). 최대 3초, 실패해도 종료는 계속.</summary>
    private void DisableUsbDebuggingOnExit(ExitReason reason)
        => ExitPolicy.DisableUsbDebuggingIfNeeded(_link, reason, _settings.DisableUsbDebuggingOnExit && _settings.UsbLinkEnabled, _updates.IsInstalled, Logger.Info);

    protected override void Dispose(bool disposing)
    {
        if (disposing) Shutdown();
        base.Dispose(disposing);
    }
}
