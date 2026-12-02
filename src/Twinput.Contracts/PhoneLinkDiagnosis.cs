namespace Twinput.Contracts;

/// <summary>
/// 폰이 Ready 가 되지 못하는 원인. 엔진은 원인 판정만 하고, 사용자에게 보여줄 안내 문구는 앱이 가진다.
/// </summary>
public enum PhoneLinkProblem
{
    /// <summary>문제 없음 (Ready 이거나 정상적으로 연결 중).</summary>
    None,
    /// <summary>USB 로 연결된 안드로이드 기기가 전혀 보이지 않음 (선이 빠졌거나 충전 전용 케이블).</summary>
    NoDevice,
    /// <summary>Windows 에는 폰이 USB 로 보이지만 adb 에는 안 보임 (USB 디버깅 꺼짐, 보안 위험 자동 차단, 드라이버).</summary>
    DebuggingOff,
    /// <summary>adb 에 unauthorized 로 보임 (폰의 USB 디버깅 허용 창을 승인하지 않음).</summary>
    Unauthorized,
    /// <summary>adb 에 offline 으로 보임.</summary>
    Offline,
    /// <summary>adb 기기가 둘 이상이라 어느 폰인지 정할 수 없음.</summary>
    MultipleDevices,
    /// <summary>adb 자체가 실행·통신되지 않음 (다른 adb 와 충돌, 보안 프로그램 차단).</summary>
    AdbFailed,
    /// <summary>폰 안의 입력 서버를 올리거나 띄우지 못함.</summary>
    ServerFailed,
    /// <summary>서버는 떴지만 가상 마우스/키보드를 만들지 못함.</summary>
    InputDeviceFailed,
    /// <summary>
    /// Twinput 동글은 PC 에 꽂혀 있지만 폰과 블루투스로 연결되지 않았고, USB 케이블로도 연결돼 있지 않음
    /// (폰 블루투스가 꺼졌거나, 아직 페어링하지 않았거나, 폰이 멀리 있음).
    /// </summary>
    DongleNotConnected,
    /// <summary>
    /// Twinput 동글이 PC 에 꽂혀 있지 않고, USB 케이블 연결(<see cref="IPhoneLink.UsbLinkEnabled"/>)은 꺼져 있음.
    /// 동글이 제품의 기본 연결이므로 USB 디버깅을 켜라고 안내하지 않는다.
    /// </summary>
    NoDongle,
}

/// <summary>동작은 하지만 품질을 떨어뜨리는 폰 설정.</summary>
[Flags]
public enum PhoneLinkWarnings
{
    None = 0,
    /// <summary>폰의 마우스 포인터 가속이 켜져 있어 빠른 이동에서 복귀 시점이 늦어진다.</summary>
    PointerAcceleration = 1,
}

/// <summary>폰 도우미 앱(USB 디버깅을 케이블에 맞춰 켜고 끄는 선택 앱)의 상태.</summary>
public enum CompanionState
{
    /// <summary>아직 확인하지 못함 (폰이 Ready 가 아니거나 확인 전).</summary>
    Unknown,
    /// <summary>폰에 설치되어 있지 않음.</summary>
    NotInstalled,
    /// <summary>설치되어 있지만 Twinput 에 들어 있는 버전보다 낮거나, 권한이 빠져 있음.</summary>
    NeedsUpdate,
    /// <summary>최신 버전이 설치되어 있고 권한도 있음.</summary>
    Installed,
}

/// <summary>동글의 페어링 진행 단계.</summary>
public enum PhonePairingStage
{
    /// <summary>동글이 없거나 페어링을 지원하지 않음.</summary>
    Unsupported,
    /// <summary>새 페어링을 거부하는 평소 상태.</summary>
    Closed,
    /// <summary>새 페어링을 받는 중 (폰에서 동글 이름을 고르기를 기다림).</summary>
    Open,
    /// <summary>
    /// 폰이 페어링을 시작해 6자리 번호를 보여 주고 있음. 사용자가 그 번호를 PC 에 입력하면 앱이
    /// <see cref="IPhoneLink.SubmitPasskeyAsync"/> 로 넘긴다. <see cref="PhonePairing.Passkey"/> 는 null.
    /// </summary>
    WaitingForPasskey,
    /// <summary>페어링 성공. 잠시 뒤 Closed 로 바뀐다.</summary>
    Paired,
    /// <summary>페어링 실패 (번호 틀림, 폰에서 취소). 잠시 뒤 Closed 로 바뀐다.</summary>
    Failed,
}

/// <summary>
/// 동글 페어링 상태 한 건. <paramref name="DeviceName"/> 은 폰의 블루투스 목록에 보이는 동글 이름(예: "Twinput-3F2A"),
/// <paramref name="Passkey"/> 는 동글이 만든 번호를 PC 가 보여 줘야 하는 방식일 때만 쓰는 6자리 번호 (지금의 키보드 입력 방식에서는 null), <paramref name="ExpiresAt"/> 은 열린 페어링이 닫히는 시각(UTC),
/// <paramref name="PairedPhones"/> 는 동글에 저장된 폰 수 (모르면 -1).
/// </summary>
public sealed record PhonePairing(PhonePairingStage Stage, string? DeviceName, string? Passkey, DateTimeOffset? ExpiresAt, int PairedPhones)
{
    public static readonly PhonePairing Unsupported = new(PhonePairingStage.Unsupported, null, null, null, -1);
}

/// <summary>
/// 동글 펌웨어 상태. <paramref name="Installed"/> 는 동글이 알려 준 버전(모르면 null),
/// <paramref name="Bundled"/> 는 앱에 들어 있는 버전(없으면 null), <paramref name="UpdateAvailable"/> 은 Bundled 가 더 높을 때 true,
/// <paramref name="Updating"/> 은 지금 쓰는 중인지.
/// </summary>
public sealed record DongleFirmware(string? Installed, string? Bundled, bool UpdateAvailable, bool Updating);

/// <summary>앱이 사용자 요청으로 엔진에 맡길 수 있는 자동 조치.</summary>
public enum PhoneLinkFix
{
    /// <summary>즉시 다시 연결을 시도한다 (adb 서버 재시작 포함 여부는 엔진이 판단).</summary>
    Retry,
    /// <summary>폰의 마우스 포인터 가속을 끈다.</summary>
    DisablePointerAcceleration,
    /// <summary>
    /// 폰의 USB 디버깅을 끈다 (은행·증권 앱이 실행을 거부하지 않도록). 성공하면 연결이 끊긴다.
    /// 다시 켜는 것은 폰에서 직접 해야 하므로, 앱 종료처럼 사용자가 끝낼 때만 쓴다.
    /// </summary>
    DisableUsbDebugging,
    /// <summary>
    /// 폰 도우미 앱(Twinput Companion)을 설치하거나 업데이트하고, 필요한 권한과 배터리 예외를 준 뒤 실행한다.
    /// 수십 초 걸릴 수 있다. 결과는 <see cref="IPhoneLink.Companion"/> 갱신으로도 나타난다.
    /// </summary>
    InstallCompanion,
}

/// <summary>
/// 진단 상태 한 건. <paramref name="Detail"/> 은 개발자용 원문(adb 출력, 예외 메시지 등)으로 "자세한 정보"에만 보여준다.
/// </summary>
public sealed record PhoneLinkDiagnosis(PhoneLinkProblem Problem, PhoneLinkWarnings Warnings, string? Detail)
{
    public static readonly PhoneLinkDiagnosis Healthy = new(PhoneLinkProblem.None, PhoneLinkWarnings.None, null);
}
