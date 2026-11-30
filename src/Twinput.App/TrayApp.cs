using Twinput.App.Core;
using Twinput.App.Native;
using Twinput.Contracts;

namespace Twinput.App;

/// <summary>트레이 UI와 조립. 입력 훅·상태 기계·IPhoneLink 를 묶고, 종료 시 정리를 보장한다.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly Control _ui = new();
    private readonly NotifyIcon _tray = new();
    private readonly IPhoneLink _link;
    private readonly ModeController _controller;
    private readonly InputInterceptor _interceptor;
    private readonly CancellationTokenSource _cts = new();
    private readonly ToolStripMenuItem _pauseItem, _guideItem;
    private readonly ProblemNotifier _notifier = new(TimeSpan.FromSeconds(2));
    private readonly System.Windows.Forms.Timer _notifyTimer = new() { Interval = 500 };
    private readonly WindowsToast? _toast = WindowsToast.TryCreate();
    private readonly UpdateController _updates;
    private readonly ToolStripMenuItem _checkUpdateItem;
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 10_000 };
    private readonly SettingsStore _settings;
    private bool _companionPresent, _companionAutoTried;
    private GuideForm? _guide;
    private TrayMenu? _trayMenu;
    private bool _companionBusy;
    private bool _paused, _shutdown, _problemShown;
    private PhoneSlotForm? _slotForm;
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
        KeepScreenOnOption.Apply(_link, settings);   // 링크를 만든 직후, 시작하기 전에 저장된 설정을 넣는다
        var screen = new Win32Screen();
        _controller = new ModeController(_link, screen, settings.Guard);
        _controller.ModeChanged += mode => { Logger.Info($"모드 → {mode}"); RefreshTray(); };
        _link.StateChanged += s => PostUi(() => { Logger.Info($"링크 상태 → {s}"); _controller.OnLinkStateChanged(s); OnLinkChanged(); });
        _link.ExitRequested += y => PostUi(() => _controller.OnExitRequested(y));
        _link.DiagnosisChanged += d => PostUi(() => { Logger.Info($"진단 → {d.Problem} / {d.Warnings}"); OnLinkChanged(); });

        _updates = new UpdateController(new UpdateService(), settings, () => Shutdown(ExitReason.Update));
        _settings = settings;
        _companionPresent = settings.CompanionPresent;
        var autostart = _updates.LauncherPath is { } launcher ? new Autostart(launcher) : null;
        TrayMenu? trayMenu = null;
        _trayMenu = trayMenu = new TrayMenu($"Twinput v{AppInfo.Version}", _updates.IsInstalled, settings.Language,
            () => OpenFolder(_updates.InstallDir),
            () => autostart?.GetState() ?? AutostartState.Off,
            () => ToggleAutostart(autostart, trayMenu!),
            () => settings.DisableUsbDebuggingOnExit,
            () => { settings.DisableUsbDebuggingOnExit = !settings.DisableUsbDebuggingOnExit; trayMenu!.RefreshAutostart(); },
            () => _link.Companion,
            () => _ = InstallCompanionAsync(),
            () => _ = _updates.CheckAsync(manual: true), () => ShowGuide(), () => SetPaused(!_paused),
            setting =>
            {
                settings.Language = setting;
                trayMenu!.SetLanguageChecked(setting);
                L.SetLanguage(setting);
            },
            ExitApp,
            () => ShowSlotForm(firstTime: false),
            () => settings.KeepScreenOn,
            () => { KeepScreenOnOption.Toggle(_link, settings); trayMenu!.RefreshAutostart(); },
            () => settings.UsbLinkEnabled,
            () => ToggleUsbLink());
        // 언어가 바뀌면 메뉴, 툴팁, 열려 있는 창이 바로 바뀐다.
        L.Changed += () =>
        {
            Logger.Info("언어 → " + L.Lang);
            trayMenu!.ApplyLanguage();
            RefreshTray();
            _guide?.ApplyLanguage();
            _slotForm?.ApplyLanguage();
            _updates.ApplyLanguage();
        };
        _pauseItem = trayMenu.Pause;
        _guideItem = trayMenu.Guide;
        _checkUpdateItem = trayMenu.CheckUpdate;
        if (_link is FakePhoneLink fake) AddFakeMenu(trayMenu, fake);
        _tray.ContextMenuStrip = trayMenu.Strip;
        if (_toast != null)
            _toast.Activated += arg => PostUi(() =>
            {
                Logger.Info("알림 클릭: " + arg);
                if (arg == ToastXml.Retry) _ = _link.TryFixAsync(PhoneLinkFix.Retry);
                else if (arg == ToastXml.Layout) ShowSlotForm(firstTime: true);
                else ShowGuide(bringToFront: true);
            });
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left && TrayStatus.HasIssue(_link.Diagnosis)) ShowGuide(); };
        _tray.Visible = true;
        RefreshTray();
        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;

        _notifyTimer.Tick += (_, _) => CheckNotify();
        _notifyTimer.Start();

        // 시작 10초 뒤, 이후 6시간마다 확인한다. 폰 모드 중에는 창을 띄우지 않고 5분 뒤로 미룬다.
        _updateTimer.Tick += (_, _) =>
        {
            if (_controller.Mode == InputMode.Phone) { _updateTimer.Interval = 5 * 60 * 1000; return; }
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

    /// <summary>옛 PhoneEdge 가 설치되어 있으면 이름이 바뀌었다는 안내를 한 번만 보여 준다 (실행 중이면 먼저 종료하라는 말도 함께).</summary>
    /// <summary>
    /// "USB 케이블 연결 사용" 토글. 켤 때는 USB 디버깅을 켜야 하고 일부 은행·보안 앱이 실행을 거부할 수 있다는 것을 먼저 확인받는다.
    /// (MessageBox 는 모달 대화상자라 모달리스 창의 DialogResult 문제와 무관하다.)
    /// </summary>
    private void ToggleUsbLink()
    {
        bool enable = !_settings.UsbLinkEnabled;
        if (enable && MessageBox.Show(L.T("Usb_Confirm"), "Twinput", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            return;
        UsbLinkOption.Set(_link, _settings, enable);
        Logger.Info("USB 케이블 연결 사용 → " + enable);
        _trayMenu?.RefreshAutostart();
        RefreshTray();
        _guide?.Apply(_link.State, _link.Diagnosis);   // 열려 있는 안내 창의 단계도 바로 바꾼다
    }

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
    /// (실패하면 메뉴의 "업데이트…" 항목이 그대로 남아 직접 할 수 있다).
    /// </summary>
    private async Task InstallCompanionAsync(bool silent = false)
    {
        if (_companionBusy) return;
        var state = _link.Companion;
        if (!silent && CompanionMenuModel.NeedsConfirmation(state)
            && MessageBox.Show(L.T("Companion_Confirm"), L.T("Companion_ConfirmTitle"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;

        _companionBusy = true;
        _trayMenu?.SetCompanionBusy(true);
        bool ok = false;
        try { ok = await _link.TryFixAsync(PhoneLinkFix.InstallCompanion); }
        catch (Exception ex) { Logger.Info("companion install failed: " + ex.Message); }
        finally
        {
            _companionBusy = false;
            _trayMenu?.SetCompanionBusy(false);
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

    private static void ToggleAutostart(Autostart? autostart, TrayMenu menu)
    {
        if (autostart == null) return;
        try
        {
            if (autostart.GetState() == AutostartState.On) autostart.Disable(); else autostart.Enable();
            Logger.Info("autostart → " + autostart.GetState());
        }
        catch (Exception ex) { Logger.Info("autostart change failed: " + ex.Message); }
        menu.RefreshAutostart();
    }

    private static void AddFakeMenu(TrayMenu menu, FakePhoneLink fake)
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
        dev.DropDownItems.Add("Disconnect (no diagnosis)", null, (_, _) => fake.SetConnected(false));
        menu.InsertBeforeExit(dev);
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
        _trayMenu?.RefreshCompanion();
        RefreshTray();
        _guide?.Apply(_link.State, _link.Diagnosis);
    }

    private void CheckNotify()
    {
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
            && GuidanceTable.For(problem, usbLinkEnabled: _settings.UsbLinkEnabled) is { } g)
        {
            _problemShown = true;
            if (_toast?.ShowProblem(g) == true)
            {
                Logger.Info($"Windows 알림 표시: {problem}");
            }
            else
            {
                ShowGuide(bringToFront: true);   // Windows 알림을 쓸 수 없으면 안내 창을 직접 띄운다
                Logger.Info($"안내 창 표시: {problem}");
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
        }
        catch (Exception ex) { Logger.Info("배치 적용 실패: " + ex.Message); }
    }

    /// <summary>처음 보는 구성: Windows 알림으로, 꺼져 있으면 설정 창을 바로 띄워 폰 위치를 정해 달라고 안내한다.</summary>
    private void AnnounceNewLayout()
    {
        if (_toast?.ShowLayoutPrompt() == true) { Logger.Info("폰 위치 안내 알림 표시"); return; }
        ShowSlotForm(firstTime: true);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => PostUi(() =>
    {
        if (_shutdown) return;
        _controller.EmergencyExit();   // 모니터가 바뀌는 동안 폰 모드에 남지 않게 먼저 노트북으로
        _displayTimer.Stop();
        _displayTimer.Start();         // 변경 알림이 연달아 오므로 잠잠해진 뒤 한 번만 다시 판정한다
    });

    private void ShowSlotForm(bool firstTime)
    {
        if (_slotForm is { IsDisposed: false })
        {
            _slotForm.Activate();
            return;
        }
        _controller.EmergencyExit();
        _monitors = MonitorProvider.Current();
        if (_monitors.Count == 0) return;
        var form = new PhoneSlotForm(_monitors, _controller.Slot, firstTime);
        _slotForm = form;
        form.FormClosed += (_, _) =>
        {
            _slotForm = null;
            if (form.DialogResult != DialogResult.OK || form.Result is not { } c) return;
            _settings.SaveProfile(new LayoutProfile { Key = PhoneSlots.KeyOf(_monitors), Slot = PhoneSlots.ToSetting(c) });
            _controller.Slot = c.ToResolved();
            Logger.Info($"폰 자리 저장: {c.Side} {c.Span.Start}~{c.Span.End}");
        };
        form.Show();
        form.TopMost = true;   // 트레이 앱이라 포커스를 못 얻을 수 있으므로 잠깐 위로 올린다
        form.BeginInvoke(() => { if (!form.IsDisposed) form.TopMost = false; });
        form.Activate();
    }

    private void ShowGuide() => ShowGuide(bringToFront: false);

    private void ShowGuide(bool bringToFront)
    {
        if (_guide == null || _guide.IsDisposed)
        {
            _guide = new GuideForm(_link, () => _settings.UsbLinkEnabled);
            _guide.FormClosed += (_, _) => _guide = null;
            _guide.Show();
        }
        _guide.Apply(_link.State, _link.Diagnosis);
        if (bringToFront)
        {
            // 백그라운드 앱은 포커스를 뺏을 수 없으므로 잠깐 TopMost 로 맨 위에 올린 뒤 원래대로 둔다.
            if (_guide.WindowState == FormWindowState.Minimized) _guide.WindowState = FormWindowState.Normal;
            _guide.TopMost = true;
            var g = _guide;
            g.BeginInvoke(() => { if (!g.IsDisposed) g.TopMost = false; });
        }
        _guide.Activate();
    }

    private void SetPaused(bool paused)
    {
        _paused = paused;
        _pauseItem.Checked = paused;
        _controller.Enabled = !paused;
        Logger.Info(paused ? "paused" : "resumed");
        RefreshTray();
    }

    private void RefreshTray()
    {
        var d = _link.Diagnosis;
        var kind = TrayStatus.SelectIcon(_paused, _controller.Mode, _link.State, d);
        _tray.Icon = TrayIcons.Get(kind, TrayIcons.TraySize);
        _tray.Text = TrayStatus.Tooltip(kind, d);
        _guideItem.Enabled = TrayStatus.HasIssue(d);
    }

    private void ExitApp()
    {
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
        try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; _displayTimer.Stop(); } catch { }
        try { _controller.EmergencyExit(); } catch { }
        try { _interceptor.Dispose(); } catch { }
        DisableUsbDebuggingOnExit(reason);   // 링크를 정리하기 전에 (폰이 아직 연결된 동안) 한다
        try { _notifyTimer.Stop(); _updateTimer.Stop(); _cts.Cancel(); } catch { }
        try { _link.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); } catch { }
        try { _tray.Visible = false; _tray.Dispose(); } catch { }
        Logger.Info("종료");
        Logger.Flush();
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
