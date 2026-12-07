namespace Twinput.Contracts;

/// <summary>전송 통로의 연결 상태.</summary>
public enum PhoneLinkState
{
    /// <summary>폰이 없거나 끊김. 입력을 보낼 수 없다.</summary>
    Disconnected,
    /// <summary>폰을 찾았고 가상 입력 장치를 준비하는 중.</summary>
    Connecting,
    /// <summary>가상 입력 장치가 준비됨. 폰 모드에 들어갈 수 있다.</summary>
    Ready,
}

/// <summary>
/// 폰 모드에 들어갈 때 폰 커서가 나타나는 폰 화면의 가장자리 (진입 경계, 노트북 쪽을 향한 변).
/// 폰 자리가 모니터의 오른쪽이면 Left, 왼쪽이면 Right, 위쪽이면 Bottom, 아래쪽이면 Top.
/// 같은 가장자리를 다시 넘으면 노트북으로 돌아온다.
/// </summary>
public enum PhoneEntryEdge
{
    Left,
    Right,
    /// <summary>폰 화면 위쪽 변 (폰이 모니터 아래에 있을 때).</summary>
    Top,
    /// <summary>폰 화면 아래쪽 변 (폰이 모니터 위에 있을 때).</summary>
    Bottom,
}

[Flags]
public enum PhoneMouseButtons : byte
{
    None = 0,
    Left = 1,
    Right = 2,
    Middle = 4,
    /// <summary>마우스 뒤로가기(측면) 버튼. Windows XBUTTON1, 안드로이드에서 뒤로 동작.</summary>
    Back = 8,
    /// <summary>마우스 앞으로가기(측면) 버튼. Windows XBUTTON2.</summary>
    Forward = 16,
}

/// <summary>
/// 전송 통로 하나. 앱(훅·경계 감지)과 폰 연결 엔진 사이의 유일한 접점이다.
/// 폰 화면 크기, 접힘/회전, 폰 커서 위치 추적은 모두 구현 안에 숨긴다.
///
/// 스레드 규칙:
/// - Send*/Enter/Leave 는 입력 훅 스레드에서 호출되므로 즉시 반환해야 한다 (내부 큐 사용, 블로킹 I/O 금지).
/// - 이벤트는 임의의 스레드에서 발생할 수 있다. 구독자가 UI 스레드로 옮긴다.
/// - State 가 Ready 가 아닐 때의 Send*/Enter/Leave 호출은 예외 없이 무시한다.
/// </summary>
public interface IPhoneLink : IAsyncDisposable
{
    PhoneLinkState State { get; }

    /// <summary>상태가 바뀔 때 발생. Ready 에서 벗어나면 앱은 비상 복귀한다.</summary>
    event Action<PhoneLinkState>? StateChanged;

    /// <summary>
    /// 폰 커서가 진입 경계를 넘어 나가려 할 때 발생 (노트북 모드로 복귀 요청).
    /// 인자는 진입 경계를 따라 나간 지점의 비율: Left/Right 경계면 0.0 = 화면 맨 위, 1.0 = 맨 아래,
    /// Top/Bottom 경계면 0.0 = 화면 맨 왼쪽, 1.0 = 맨 오른쪽.
    /// 발생 후 구현은 스스로 Leave 상태가 된다.
    /// </summary>
    event Action<double>? ExitRequested;

    /// <summary>
    /// 현재 진단. State 가 Ready 가 아닐 때 왜 아닌지, Ready 여도 어떤 경고가 있는지 알려준다.
    /// 같은 원인이 반복 판정돼도 값이 바뀔 때만 DiagnosisChanged 를 발생시킨다.
    /// </summary>
    PhoneLinkDiagnosis Diagnosis => PhoneLinkDiagnosis.Healthy;

    event Action<PhoneLinkDiagnosis>? DiagnosisChanged { add { } remove { } }

    /// <summary>
    /// 자동 조치를 수행한다. 오래 걸릴 수 있으므로 UI 스레드에서 await 한다 (훅 스레드에서 호출 금지).
    /// 수행했으면 true, 지원하지 않거나 실패하면 false. 결과는 Diagnosis 갱신으로도 나타난다.
    /// </summary>
    Task<bool> TryFixAsync(PhoneLinkFix fix) => Task.FromResult(false);

    /// <summary>
    /// 폰 도우미 앱 상태. Ready 가 될 때와 <see cref="PhoneLinkFix.InstallCompanion"/> 뒤에 다시 확인한다.
    /// 값이 바뀌면 <see cref="DiagnosisChanged"/> 를 (같은 진단으로) 한 번 발생시켜 앱이 다시 읽게 한다.
    /// 도우미 앱은 선택 사항이므로 NotInstalled 는 문제나 경고가 아니다.
    /// </summary>
    CompanionState Companion => CompanionState.Unknown;

    /// <summary>
    /// 연결돼 있는 동안 폰 화면이 꺼지지(그래서 잠기지) 않게 할지. 앱이 사용자 설정을 넣는다.
    /// 켜면 구현은 폰의 원래 설정을 기억해 두었다가, 끄거나 연결이 끊기거나 Dispose 될 때 (비정상 종료 뒤에는 다음 연결 때) 되돌린다.
    /// 지원하지 않는 구현은 무시한다. 어느 스레드에서나 설정할 수 있고 즉시 반환해야 한다.
    /// </summary>
    bool KeepScreenOn { get => false; set { } }

    /// <summary>
    /// USB 케이블(adb) 연결을 쓸지. 앱이 사용자 설정을 넣는다 (기본은 꺼짐: 동글이 제품의 기본 연결이고,
    /// USB 연결은 폰의 USB 디버깅을 켜야 해서 사용자가 고급 설정에서 직접 켤 때만 쓴다).
    /// 끄면 구현은 adb 를 실행하지 않고 폰 감시도 하지 않으며, 이미 USB 로 연결돼 있으면 끊는다.
    /// 동글을 지원하지 않는 구현(USB 전용)은 무시한다. 어느 스레드에서나 설정할 수 있고 즉시 반환해야 한다.
    /// </summary>
    bool UsbLinkEnabled { get => true; set { } }

    /// <summary>
    /// 동글의 새 폰 페어링 상태. 동글이 없거나 페어링을 지원하지 않는 구현은 <see cref="PhonePairing.Unsupported"/>.
    /// 값이 바뀌면 <see cref="PairingChanged"/> 가 발생한다.
    /// </summary>
    PhonePairing Pairing => PhonePairing.Unsupported;

    event Action<PhonePairing>? PairingChanged { add { } remove { } }

    /// <summary>
    /// 동글이 <paramref name="duration"/> 동안 새 폰의 페어링을 받게 한다 (평소에는 거부한다).
    /// 폰이 페어링을 시작하면 폰이 6자리 번호를 보여 주고 단계가 WaitingForPasskey 가 된다.
    /// 사용자가 그 번호를 PC 에 입력하면 앱은 <see cref="SubmitPasskeyAsync"/> 로 넘긴다. 페어링이 끝나거나 시간이 지나면 다시 거부 상태가 된다.
    /// 시작했으면 true, 동글이 없거나 지원하지 않으면 false. UI 스레드에서 await 한다.
    /// </summary>
    Task<bool> OpenPairingAsync(TimeSpan duration) => Task.FromResult(false);

    /// <summary>
    /// WaitingForPasskey 단계에서 사용자가 PC 에 입력한 6자리 번호(숫자만, 앞자리 0 포함)를 동글에 넘긴다.
    /// 넘겼으면 true, 그 단계가 아니거나 형식이 틀리거나 지원하지 않으면 false. 페어링 결과는 PairingChanged 로 온다. UI 스레드에서 await 한다.
    /// </summary>
    Task<bool> SubmitPasskeyAsync(string passkey) => Task.FromResult(false);

    /// <summary>열어 둔 페어링을 바로 닫는다. 열려 있지 않으면 아무것도 하지 않는다.</summary>
    void ClosePairing() { }

    /// <summary>
    /// 동글에 저장된 폰 페어링을 모두 지운다 (동글을 다른 사람에게 줄 때). 지웠으면 true.
    /// 지운 폰은 폰의 블루투스 설정에서도 직접 삭제해야 다시 페어링할 수 있다.
    /// </summary>
    Task<bool> ForgetPairedPhonesAsync() => Task.FromResult(false);

    /// <summary>
    /// 사용자가 설정에서 고른 폰 기종의 화면 크기 (세로로 든 상태의 픽셀, 너비 x 높이). 고르지 않았으면 null.
    /// 폰의 실제 화면 크기를 직접 알 수 없는 연결(동글)이 커서 위치 추정에 쓴다. 도우미 앱이나 USB 연결로 실제 값을 알면 그 값이 우선한다.
    /// 어느 스레드에서나 설정할 수 있고 즉시 반환해야 한다. 지원하지 않는 구현은 무시한다.
    /// </summary>
    (int Width, int Height)? ChosenScreenSize { get => null; set { } }

    /// <summary>
    /// 꽂혀 있는 Twinput 동글의 펌웨어 상태. 동글이 없거나 지원하지 않는 구현은 null.
    /// 값이 바뀌면 <see cref="DongleFirmwareChanged"/> 가 발생한다.
    /// </summary>
    DongleFirmware? DongleFirmware => null;

    event Action<DongleFirmware?>? DongleFirmwareChanged { add { } remove { } }

    /// <summary>
    /// 앱에 들어 있는 펌웨어를 동글에 쓴다 (USB 직렬, ROM 부트로더). 페어링은 지우지 않는다.
    /// 쓰는 동안 연결은 Disconnected 가 되고, 끝나면 동글이 재시작돼 다시 연결된다.
    /// <paramref name="progress"/> 는 0.0~1.0. 성공하면 true, 동글이 없거나 실패하면 false (실패 원인은 로그와 Diagnosis Detail).
    /// 실패해도 다시 부르면 처음부터 다시 쓴다. UI 스레드에서 await 하고, 다른 쓰기와 동시에 부르지 않는다.
    /// </summary>
    Task<bool> UpdateDongleFirmwareAsync(IProgress<double>? progress, CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>
    /// 꽂혀 있는 Twinput 동글의 광고 이름 전체 (예: "Twinput-3F2A"). 동글이 없거나, 이름을 알 수 없거나(이름 변경을 모르는 옛 펌웨어),
    /// 지원하지 않는 구현은 null. 값이 바뀌면 <see cref="DongleNameChanged"/> 가 발생한다.
    /// </summary>
    string? DongleName => null;

    event Action<string?>? DongleNameChanged { add { } remove { } }

    /// <summary>
    /// 동글 이름의 뒷부분(<see cref="DongleNames.Prefix"/> 뒤)을 바꿔 동글에 저장한다. 다음 광고부터 새 이름이 쓰인다.
    /// <paramref name="suffix"/> 는 <see cref="DongleNames.IsValidSuffix"/> 를 통과해야 한다. 빈 문자열이면 기본 이름(주소 끝 4자리)으로 되돌린다.
    /// 바꿨으면 true, 동글이 없거나 형식이 틀리거나 펌웨어가 지원하지 않으면 false. UI 스레드에서 await 한다.
    /// </summary>
    Task<bool> SetDongleNameAsync(string suffix) => Task.FromResult(false);

    /// <summary>
    /// 미디어 키(HID Consumer 페이지 0x0C) 한 건의 눌림/뗌. 폰 모드에서만 부른다.
    /// <paramref name="usage"/>: <see cref="ConsumerUsage"/> 의 값. 지원하지 않는 구현은 무시한다.
    /// 훅 스레드에서 호출되므로 즉시 반환한다. Leave 는 눌린 미디어 키도 뗀다.
    /// </summary>
    void SendConsumerKey(ushort usage, bool down) { }

    /// <summary>
    /// 폰 감시와 연결을 시작한다. 폰이 없어도 실패하지 않고, 연결·끊김·재연결을
    /// StateChanged 로 알리며 Dispose 될 때까지 계속 동작한다.
    /// </summary>
    Task StartAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 폰 모드 진입. 폰 커서를 진입 경계(1단계에서는 폰 화면의 좌측 가장자리)의
    /// 높이 비율 <paramref name="yRatio"/> (0.0~1.0) 위치에 놓는다.
    /// </summary>
    void Enter(double yRatio);

    /// <summary>
    /// 폰 모드 진입. 폰 커서를 <paramref name="edge"/> 가장자리를 따라 비율 <paramref name="yRatio"/> 위치에 놓고
    /// (Left/Right 는 위→아래, Top/Bottom 은 왼쪽→오른쪽 비율),
    /// 이후 같은 가장자리를 바깥으로 넘으려 하면 <see cref="ExitRequested"/> 를 발생시킨다.
    /// 기본 구현은 Left 만 지원한다 (기존 <see cref="Enter(double)"/>).
    /// </summary>
    void Enter(double yRatio, PhoneEntryEdge edge)
    {
        if (edge == PhoneEntryEdge.Left) Enter(yRatio);
    }

    /// <summary>폰 모드 종료. 눌려 있는 버튼과 키를 모두 뗀 상태로 만든다.</summary>
    void Leave();

    /// <summary>
    /// 마우스 입력 한 건.
    /// <paramref name="dx"/>, <paramref name="dy"/>: 원시 마우스 이동량 (오른쪽·아래가 양수).
    /// <paramref name="buttons"/>: 지금 눌려 있는 버튼 전체 (변화분이 아님).
    /// <paramref name="wheel"/>: 휠 칸 수 (위로 굴리면 양수, 없으면 0).
    /// </summary>
    void SendMouse(int dx, int dy, PhoneMouseButtons buttons, int wheel);

    /// <summary>
    /// 키보드 상태 전체 (변화분이 아님). HID 부트 키보드 리포트와 같은 의미다.
    /// <paramref name="modifiers"/>: 비트 0~7 = LCtrl, LShift, LAlt, LGui, RCtrl, RShift, RAlt, RGui.
    /// <paramref name="keys"/>: 지금 눌려 있는 키의 HID usage 코드 (Keyboard/Keypad 페이지 0x07), 최대 6개.
    /// </summary>
    void SendKeyboard(byte modifiers, ReadOnlySpan<byte> keys);
}
