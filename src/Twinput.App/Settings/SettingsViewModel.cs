using Twinput.App.Core;
using Twinput.Contracts;

namespace Twinput.App.Settings;

/// <summary>
/// 설정 창 전체의 뷰모델 (앱이 사는 동안 하나). 창을 닫았다 다시 열어도 같은 뷰모델을 쓰므로 상태(진행 중인 펌웨어 업데이트 등)가 이어진다.
/// 모든 설정은 바꾸는 즉시 적용·저장한다 (저장·취소 버튼이 없다). 로직은 기존 모델(PairingModel, FirmwareModel, ScreenSizeOption …)을 다시 쓴다.
/// </summary>
public sealed class SettingsViewModel : Observable, IDisposable
{
    private readonly ISettingsHost _host;
    private readonly IPhoneLink _link;
    private readonly SettingsStore _settings;
    private PageVm _selected;
    private readonly Action<PhoneLinkState> _onState;
    private readonly Action<PhoneLinkDiagnosis> _onDiagnosis;
    private readonly Action<PhonePairing> _onPairing;
    private readonly Action<DongleFirmware?> _onFirmware;
    private readonly Action<string?> _onDongleName;
    private readonly Action _onLanguage;

    public SettingsViewModel(ISettingsHost host)
    {
        _host = host;
        _link = host.Link;
        _settings = host.Settings;

        Status = new StatusPanelVm(host);
        Pairing = new PairingPanelVm(_link, on => host.SetEntryBlocked("pairing", on));
        Firmware = new FirmwarePanelVm(_link, busy => { host.SetFirmwareBusy(busy); host.SetEntryBlocked("firmware", busy); }, host.Post,
            () => host.AppUpdateBusy, () => host.Notify("Firmware_WaitAppUpdate", false));
        DongleName = new DongleNamePanelVm(_link);
        Qr = new QrPanelVm(host.CopyText);
        CustomSize = new CustomSizePanelVm(host);
        Position = new PositionPanelVm(host);

        Pages = new[]
        {
            BuildConnection(), BuildPhone(), BuildDongle(), BuildCompanion(), BuildInput(), BuildGeneral(),
        };
        _selected = Pages[0];
        UpdateVisibility();

        // 엔진 이벤트는 어느 스레드에서나 올 수 있으므로 UI 스레드로 옮겨 상태를 다시 읽는다.
        _onState = _ => host.Post(RefreshAll);
        _onDiagnosis = _ => host.Post(RefreshAll);
        _onPairing = p => host.Post(() => { Pairing.Apply(p); RefreshAll(); });
        _onFirmware = _ => host.Post(RefreshAll);
        _onDongleName = _ => host.Post(RefreshAll);   // 이벤트는 어느 스레드에서나 온다
        _onLanguage = () => host.Post(RefreshAll);
        _link.StateChanged += _onState;
        _link.DiagnosisChanged += _onDiagnosis;
        _link.PairingChanged += _onPairing;
        _link.DongleFirmwareChanged += _onFirmware;
        _link.DongleNameChanged += _onDongleName;
        L.Changed += _onLanguage;
    }

    public StatusPanelVm Status { get; }
    public PairingPanelVm Pairing { get; }
    public FirmwarePanelVm Firmware { get; }
    public DongleNamePanelVm DongleName { get; }
    public QrPanelVm Qr { get; }
    public CustomSizePanelVm CustomSize { get; }
    public PositionPanelVm Position { get; }

    public IReadOnlyList<PageVm> Pages { get; }

    public PageVm SelectedPage
    {
        get => _selected;
        set { if (value != null && Set(ref _selected, value)) Raise(nameof(SelectedPageId)); }
    }

    public SettingsPageId SelectedPageId => _selected.Id;

    /// <summary>알림을 눌렀을 때처럼 어느 페이지로 가야 하는지 안다.</summary>
    public void Navigate(SettingsPageId id) => SelectedPage = Pages.First(p => p.Id == id);

    public PageVm Page(SettingsPageId id) => Pages.First(p => p.Id == id);

    public CardVm Card(string id) => Pages.SelectMany(p => p.AllCards).First(c => c.Id == id);

    /// <summary>언어·연결 상태·설정이 바뀌었을 때 모든 카드를 다시 읽는다.</summary>
    public void RefreshAll()
    {
        UpdateVisibility();
        foreach (var p in Pages) p.Refresh();
        Raise(nameof(AppTitle));
    }

    public string AppTitle => "Twinput";

    /// <summary>1초마다 부른다: 페어링 남은 시간을 줄이고, 성공 안내는 저절로 닫는다.</summary>
    public void Tick() => Pairing.Tick();

    /// <summary>설정 창이 닫힐 때: 열어 둔 페어링은 닫는다 (펌웨어 쓰기는 창과 상관없이 계속된다).</summary>
    public void OnWindowClosed() => Pairing.Close();

    public void Dispose()
    {
        _link.StateChanged -= _onState;
        _link.DiagnosisChanged -= _onDiagnosis;
        _link.PairingChanged -= _onPairing;
        _link.DongleFirmwareChanged -= _onFirmware;
        _link.DongleNameChanged -= _onDongleName;
        L.Changed -= _onLanguage;
    }

    // ------------------------------------------------------------------ 가시성

    private bool UsbOn => _settings.UsbLinkEnabled;
    private bool DongleSupported => _link.Pairing.Stage != PhonePairingStage.Unsupported;

    private void UpdateVisibility()
    {
        Card("pairing").Visible = DongleSupported;
        Card("custom-size").Visible = _settings.PhoneModelId == PhoneModels.CustomId;
        Card("keep-screen").Visible = UsbOn;
        Card("dongle-firmware").Visible = _link.DongleFirmware != null;
        Card("dongle-none").Visible = _link.DongleFirmware == null;
        Card("dongle-name").Visible = _link.DongleFirmware != null || _link.DongleName != null;   // 동글이 없으면 숨김 (위의 "동글 없음" 카드가 이유를 말한다)
        Card("forget-pairings").Visible = DongleSupported && _link.Pairing.PairedPhones != 0;
        Card("companion-usb-install").Visible = UsbOn;
        Card("usb-exit-debugging").Visible = UsbOn;
        var autostart = Card("autostart");
        autostart.Enabled = _host.IsInstalled;
    }

    // ------------------------------------------------------------------ 연결

    private PageVm BuildConnection() => new(SettingsPageId.Connection, "Page_Connection", "", new[]
    {
        new GroupVm("Group_Status", new CardVm[]
        {
            new PanelCardVm("status", "Card_Status", null, Status, title: () => Status.Headline, description: () => Status.ConnectionText.Length == 0 ? null : Status.ConnectionText),
        }),
        new GroupVm("Group_Pairing", new CardVm[]
        {
            new PanelCardVm("pairing", "Card_Pair", "Card_Pair_Desc", Pairing),
        }),
        new GroupVm("Group_Control", new CardVm[]
        {
            new ToggleCardVm("pause", "Card_Pause", "Card_Pause_Desc", () => _host.Paused, on => _host.SetPaused(on)),
        }),
    });

    // ------------------------------------------------------------------ 폰

    private IReadOnlyList<ChoiceItem> ModelItems()
    {
        var list = new List<ChoiceItem> { new("", L.T("Menu_PhoneModelNone")) };
        list.AddRange(PhoneModels.All.Select(m => new ChoiceItem(m.Id, m.Label())));
        list.Add(new ChoiceItem(PhoneModels.CustomId, L.T("Menu_PhoneModelCustom")));
        return list;
    }

    private void SelectModel(string? id)
    {
        if (id == PhoneModels.CustomId)
        {
            // 직접 입력: 저장된 크기가 없으면 기본값으로 시작해 아래 입력란에서 고친다.
            var cur = _settings.CustomScreenSize ?? (1080, 2340);
            ScreenSizeOption.ChooseCustom(_link, _settings, cur.Width, cur.Height);
        }
        else ScreenSizeOption.Choose(_link, _settings, id);
        CustomSize.Refresh();
        RefreshAll();
    }

    private PageVm BuildPhone() => new(SettingsPageId.Phone, "Page_Phone", "", new[]
    {
        new GroupVm("Group_PhoneModel", new CardVm[]
        {
            new ChoiceCardVm("phone-model", "Card_PhoneModel", "Card_PhoneModel_Desc", ModelItems, () => _settings.PhoneModelId, SelectModel),
            new PanelCardVm("custom-size", "Card_CustomSize", "Custom_Hint", CustomSize),
        }),
        new GroupVm("Group_PhonePosition", new CardVm[]
        {
            new PanelCardVm("phone-position", "Card_PhonePosition", "Slot_Hint", Position, description: () => L.T("Slot_Hint")),
        }),
        new GroupVm("Group_PhoneScreen", new CardVm[]
        {
            new ToggleCardVm("keep-screen", "Menu_KeepScreenOn", "Menu_KeepScreenOnHint", () => _settings.KeepScreenOn, on =>
            {
                _settings.KeepScreenOn = on;
                _link.KeepScreenOn = on;
            }),
        }),
    });

    // ------------------------------------------------------------------ 동글

    private PageVm BuildDongle() => new(SettingsPageId.Dongle, "Page_Dongle", "", new[]
    {
        new GroupVm("Group_Firmware", new CardVm[]
        {
            new FirmwareCardVm("dongle-firmware", "Card_FirmwareVersion", Firmware,
                () => FirmwareMenuModel.For(_link.DongleFirmware) is { Installed: { Length: > 0 } v } ? v : L.T("Firmware_VersionUnknown"),
                () => Firmware.Stage == FirmwareStage.None
                    ? L.F("Card_FirmwareVersion_Current", FirmwareMenuModel.For(_link.DongleFirmware) is { Installed: { Length: > 0 } v } ? v : L.T("Firmware_VersionUnknown"))
                    : Firmware.VersionsText),
            new InfoCardVm("dongle-none", "Card_NoDongle", "Card_NoDongle_Desc", () => ""),
        }),
        new GroupVm("Group_DongleName", new CardVm[]
        {
            new PanelCardVm("dongle-name", "Card_DongleName", null, DongleName,
                description: () => DongleName.IsEditable ? DongleName.CurrentText : null),
        }),
        new GroupVm("Group_Pairings", new CardVm[]
        {
            new ButtonCardVm("forget-pairings", "Menu_ForgetPaired", "Card_Forget_Desc", () => L.T("Card_Forget_Button"),
                new RelayCommand(ForgetPairingsAsync)),
        }),
    });

    private async Task ForgetPairingsAsync()
    {
        if (!_host.Confirm("Forget_Confirm")) return;
        bool ok = false;
        try { ok = await _link.ForgetPairedPhonesAsync(); }
        catch (Exception ex) { Logger.Info("페어링 지우기 실패: " + ex.Message); }
        Logger.Info("동글의 페어링 모두 지우기: " + (ok ? "완료" : "실패"));
        RefreshAll();
        _host.Notify(ok ? "Forget_Done" : "Forget_Failed", !ok);
    }

    // ------------------------------------------------------------------ 도우미 앱

    private string CompanionButtonText()
    {
        var m = CompanionMenuModel.For(_link.Companion, _host.CompanionBusy);
        return m.TextKey switch
        {
            "Menu_CompanionBusy" => L.T("Card_CompanionUsb_Busy"),
            "Menu_CompanionUpdate" => L.T("Card_CompanionUsb_Update"),
            "Menu_CompanionInstalled" => L.T("Card_CompanionUsb_Installed"),
            _ => L.T("Card_CompanionUsb_Install"),
        };
    }

    private PageVm BuildCompanion() => new(SettingsPageId.Companion, "Page_Companion", "", new[]
    {
        new GroupVm("Group_Companion", new CardVm[]
        {
            new PanelCardVm("companion-qr", "CompanionDl_Title", "CompanionDl_Intro", Qr),
            new ButtonCardVm("companion-usb-install", "Card_CompanionUsb", "Card_CompanionUsb_Desc", CompanionButtonText,
                new RelayCommand(() => _host.InstallCompanionAsync(), () => CompanionMenuModel.For(_link.Companion, _host.CompanionBusy) is { Enabled: true })),
        }),
    });

    // ------------------------------------------------------------------ 입력

    private EntryGuard Guard => _settings.Guard;

    private void SetGuard(EntryGuard g)
    {
        var clamped = g.Clamped();   // 허용 범위는 EntryGuard.Clamped
        _settings.SetGuard(clamped);
        _host.Controller.Guard = clamped;   // 바로 적용
    }

    private PageVm BuildInput() => new(SettingsPageId.Input, "Page_Input", "", new[]
    {
        new GroupVm("Group_Guard", new CardVm[]
        {
            new SliderCardVm("guard-corner", "Card_GuardCorner", "Card_GuardCorner_Desc", 0, 40, 1,
                () => Math.Round(Guard.CornerRatio * 100), v => SetGuard(Guard with { CornerRatio = v / 100 }), v => $"{v:0}%"),
            new SliderCardVm("guard-push", "Card_GuardPush", "Card_GuardPush_Desc", 0, 1000, 10,
                () => Guard.PushCounts, v => SetGuard(Guard with { PushCounts = (int)v }), v => v == 0 ? L.T("Card_GuardOff") : L.F("Card_GuardPush_Value", v, v / 39.4)),
            new SliderCardVm("guard-idle", "Card_GuardIdle", "Card_GuardIdle_Desc", 0, 2000, 50,
                () => Guard.IdleResetMs, v => SetGuard(Guard with { IdleResetMs = (int)v }), v => $"{v:0} ms"),
            new ButtonCardVm("guard-reset", "Card_GuardReset", "Card_GuardReset_Desc", () => L.T("Card_GuardReset_Button"),
                new RelayCommand(() => { SetGuard(EntryGuard.Default); RefreshAll(); })),
        }),
        new GroupVm("Group_Feedback", new CardVm[]
        {
            new ToggleCardVm("edge-effect", "Card_EdgeEffect", "Card_EdgeEffect_Desc", () => _settings.EdgeCrossingEffect, on => _settings.EdgeCrossingEffect = on),
        }),
        new GroupVm("Group_Hotkey", new CardVm[]
        {
            new InfoCardVm("hotkey", "Card_Hotkey", "Card_Hotkey_Desc", () => "Ctrl + Alt + Esc"),
        }),
    });

    // ------------------------------------------------------------------ 일반

    private IReadOnlyList<ChoiceItem> LanguageItems() => new ChoiceItem[]
    {
        new(Language.Auto, L.T("Menu_LangAuto")), new(Language.Korean, L.T("Menu_LangKo")), new(Language.English, L.T("Menu_LangEn")),
    };

    private string AutostartDescription()
    {
        if (!_host.IsInstalled) return L.T("Card_Autostart_Dev");
        return _host.GetAutostart() == AutostartState.DisabledInWindows ? L.T("Card_Autostart_Disabled") : L.T("Card_Autostart_Desc");
    }

    private PageVm BuildGeneral() => new(SettingsPageId.General, "Page_General", "", new[]
    {
        new GroupVm("Group_Appearance", new CardVm[]
        {
            new ChoiceCardVm("language", "Card_Language", "Card_Language_Desc", LanguageItems, () => _settings.Language, id =>
            {
                string setting = id ?? Language.Auto;
                _settings.Language = setting;
                L.SetLanguage(setting);   // 열려 있는 창·트레이가 바로 바뀐다
            }),
            new ToggleCardVm("autostart", "Menu_Autostart", null, () => _host.GetAutostart() == AutostartState.On, on => _host.SetAutostart(on), description: AutostartDescription),
        }),
        new GroupVm("Group_Updates", new CardVm[]
        {
            new ButtonCardVm("check-updates", "Menu_CheckUpdate", null, () => L.T("Card_CheckUpdates_Button"),
                new RelayCommand(() => _host.CheckForUpdatesAsync(), () => _host.IsInstalled)),
        }),
        new GroupVm("Group_Advanced", new CardVm[]
        {
            new ToggleCardVm("usb-link", "Menu_UsbLink", "Menu_UsbLinkHint", () => _settings.UsbLinkEnabled, on =>
            {
                if (on && !_host.Confirm("Usb_Confirm")) return;   // 켤 때는 USB 디버깅과 은행 앱에 대한 경고를 먼저 확인받는다
                UsbLinkOption.Set(_link, _settings, on);
                RefreshAll();
            }),
            new ToggleCardVm("usb-exit-debugging", "Menu_DisableDebugging", "Menu_DisableDebuggingHint", () => _settings.DisableUsbDebuggingOnExit, on => _settings.DisableUsbDebuggingOnExit = on),
        }),
        new GroupVm("Group_About", new CardVm[]
        {
            new InfoCardVm("about-version", "Card_About", null, () => _host.VersionText,
                description: () => _host.IsInstalled ? L.T("Card_About_Installed") : L.T("Menu_DevRun").Trim()),
            new ButtonCardVm("open-folder", "Menu_OpenFolder", null, () => L.T("Card_Open"), new RelayCommand(_host.OpenInstallFolder)),
            new ButtonCardVm("open-log", "Guide_OpenLog", null, () => L.T("Card_Open"), new RelayCommand(_host.OpenLogFile)),
            new ButtonCardVm("help", "Card_Help", "Card_Help_Desc", () => L.T("Card_Open"), new RelayCommand(_host.OpenHelp)),
        }),
    });
}
