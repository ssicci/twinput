using Twinput.App.Core;
using Twinput.Contracts;

namespace Twinput.App.Settings;

/// <summary>
/// 설정 창이 앱(트레이·훅·업데이트)에게 부탁하는 일. 창과 뷰모델은 이 인터페이스만 알면 되므로
/// 테스트에서는 가짜 구현으로 대신한다 (대화 상자·탐색기·클립보드를 실제로 열지 않는다).
/// </summary>
public interface ISettingsHost
{
    IPhoneLink Link { get; }
    SettingsStore Settings { get; }
    ModeController Controller { get; }

    /// <summary>일시 정지 상태와 바꾸기.</summary>
    bool Paused { get; }
    void SetPaused(bool paused);

    /// <summary>폰 모드 진입을 막는 이유를 켜고 끈다 (페어링 중, 펌웨어 쓰는 중). 하나라도 남아 있으면 막는다.</summary>
    void SetEntryBlocked(string reason, bool on);

    /// <summary>동글 펌웨어를 쓰는 중인지 알린다 (앱 업데이트·종료·연결 문제 알림이 이 값을 본다).</summary>
    void SetFirmwareBusy(bool busy);

    /// <summary>확인/취소 대화 상자. 확인하면 true.</summary>
    bool Confirm(string textKey);

    /// <summary>알림 대화 상자 (결과 안내).</summary>
    void Notify(string textKey, bool warning);

    IReadOnlyList<MonitorInfo> GetMonitors();
    /// <summary>지금 적용 중인 폰 자리.</summary>
    ResolvedSlot? CurrentSlot { get; }
    /// <summary>고른 폰 자리를 저장하고 바로 적용한다 (폰 모드 중이면 먼저 노트북으로 복귀).</summary>
    void ApplySlot(SlotCandidate slot);
    /// <summary>모니터마다 큰 번호를 2초간 띄운다.</summary>
    void IdentifyMonitors();

    string VersionText { get; }
    bool IsInstalled { get; }

    /// <summary>Twinput 자체 업데이트를 확인·내려받는 중이거나 업데이트 창이 열려 있다 (이때는 동글 펌웨어 업데이트를 시작하지 않는다: 앱 업데이트가 먼저다).</summary>
    bool AppUpdateBusy { get; }
    AutostartState GetAutostart();
    void SetAutostart(bool on);
    Task CheckForUpdatesAsync();
    void OpenInstallFolder();
    void OpenLogFile();
    void OpenHelp();

    /// <summary>USB 연결에서 폰 도우미 앱을 설치·업데이트한다 (첫 설치는 확인을 받는다).</summary>
    Task InstallCompanionAsync();
    bool CompanionBusy { get; }

    void CopyText(string text);

    /// <summary>UI 스레드에서 실행한다 (엔진 이벤트가 다른 스레드에서 올 때).</summary>
    void Post(Action action);
}
