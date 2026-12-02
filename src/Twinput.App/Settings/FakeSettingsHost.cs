using Twinput.App.Core;
using Twinput.Contracts;

namespace Twinput.App.Settings;

/// <summary>
/// 설정 창을 실제 트레이 앱 없이 움직이는 가짜 호스트: 문서 캡처(`--make-docs`)와 테스트가 쓴다.
/// 대화 상자·탐색기·클립보드·모니터를 실제로 열거나 읽지 않고 기록만 남기며, 모니터 배치와 상태는 마음대로 정할 수 있다 (예시 데이터만).
/// </summary>
internal sealed class FakeSettingsHost : ISettingsHost
{
    private sealed class NullCursor : ICursorPlacer { public void PlaceAt(int x, int y) { } }

    private readonly EntryBlockers _blockers = new();
    private readonly List<MonitorInfo> _monitors;
    private AutostartState _autostart = AutostartState.Off;

    public FakeSettingsHost(string settingsPath, FakePhoneLink? link = null, IEnumerable<MonitorInfo>? monitors = null)
    {
        Link = link ?? new FakePhoneLink(_ => { });
        Settings = new SettingsStore(settingsPath);
        Controller = new ModeController(Link, new NullCursor(), Settings.Guard);
        _monitors = (monitors ?? DefaultMonitors()).ToList();
        Controller.Slot = PhoneSlots.DefaultFor(_monitors);
    }

    /// <summary>예시 모니터 배치: 노트북 화면 + 큰 외부 모니터 둘 (가짜 ID).</summary>
    public static IEnumerable<MonitorInfo> DefaultMonitors() => new MonitorInfo[]
    {
        new("DOC0001", new ScreenRect(0, 360, 1920, 1440)),
        new("DOC0002", new ScreenRect(1920, 0, 4480, 1440)),
        new("DOC0003", new ScreenRect(4480, 0, 7040, 1440)),
    };

    public FakePhoneLink FakeLink => (FakePhoneLink)Link;
    public IPhoneLink Link { get; }
    public SettingsStore Settings { get; }
    public ModeController Controller { get; }

    // ---- 상태 (테스트가 바꾼다) ----
    public bool Paused { get; private set; }
    public bool IsInstalledValue { get; set; } = true;
    public bool AppUpdateBusyValue { get; set; }
    public bool CompanionBusyValue { get; set; }
    public string Version { get; set; } = "Twinput v0.0.0";
    public bool FirmwareBusy { get; private set; }
    public bool ConfirmAnswer { get; set; } = true;

    // ---- 기록 ----
    public List<string> Confirms { get; } = new();
    public List<(string Key, bool Warning)> Notifications { get; } = new();
    public List<string> Actions { get; } = new();
    public List<string> Copied { get; } = new();
    public bool EntryBlocked => _blockers.Any;
    public int InstallCompanionCalls { get; private set; }

    public void SetPaused(bool paused) { Paused = paused; Controller.Enabled = !paused; }
    public void SetEntryBlocked(string reason, bool on) => Controller.EntryBlocked = _blockers.Set(reason, on);
    public void SetFirmwareBusy(bool busy) => FirmwareBusy = busy;

    public bool Confirm(string textKey) { Confirms.Add(textKey); return ConfirmAnswer; }
    public void Notify(string textKey, bool warning) => Notifications.Add((textKey, warning));

    public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;
    public ResolvedSlot? CurrentSlot => Controller.Slot;

    public void ApplySlot(SlotCandidate slot)
    {
        Controller.EmergencyExit();
        Settings.SaveProfile(new LayoutProfile { Key = PhoneSlots.KeyOf(_monitors), Slot = PhoneSlots.ToSetting(slot) });
        Controller.Slot = slot.ToResolved();
        Actions.Add("apply-slot");
    }

    public void IdentifyMonitors() => Actions.Add("identify");

    public string VersionText => Version;
    public bool IsInstalled => IsInstalledValue;
    public bool AppUpdateBusy => AppUpdateBusyValue;
    public AutostartState GetAutostart() => _autostart;
    public void SetAutostart(bool on) => _autostart = on ? AutostartState.On : AutostartState.Off;
    public void SetAutostartState(AutostartState s) => _autostart = s;
    public Task CheckForUpdatesAsync() { Actions.Add("check-updates"); return Task.CompletedTask; }
    public void OpenInstallFolder() => Actions.Add("open-folder");
    public void OpenLogFile() => Actions.Add("open-log");
    public void OpenHelp() => Actions.Add("open-help");
    public Task InstallCompanionAsync() { InstallCompanionCalls++; return Task.CompletedTask; }
    public bool CompanionBusy => CompanionBusyValue;
    public void CopyText(string text) => Copied.Add(text);
    public void Post(Action action) => action();
}
