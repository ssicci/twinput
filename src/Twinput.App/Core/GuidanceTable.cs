using System.Globalization;
using Twinput.Contracts;

namespace Twinput.App.Core;

/// <summary>문제 하나에 대한 사용자 안내. 문구는 리소스(Guide_*)에 있다.</summary>
/// <param name="ShortCause">툴팁에 쓰는 짧은 원인.</param>
/// <param name="Cause">안내 창의 원인 한 줄.</param>
/// <param name="Steps">번호를 붙여 보여 줄 해결 단계.</param>
/// <param name="CanRetry">"다시 시도" 버튼으로 도움이 되는 문제인지.</param>
public sealed record Guidance(string ShortCause, string Cause, string[] Steps, bool CanRetry);

public static class GuidanceTable
{
    /// <summary>USB 연결이 꺼져 있을 때 단계가 달라지는 문제.</summary>
    private static readonly HashSet<PhoneLinkProblem> UsbOffVariants = new() { PhoneLinkProblem.DongleNotConnected };

    /// <summary>문제 → 리소스 키 접두사. 문제 없음(None)은 없다.</summary>
    private static readonly Dictionary<PhoneLinkProblem, string> Keys = new()
    {
        [PhoneLinkProblem.NoDevice] = "Guide_NoDevice",
        [PhoneLinkProblem.DebuggingOff] = "Guide_DebuggingOff",
        [PhoneLinkProblem.Unauthorized] = "Guide_Unauthorized",
        [PhoneLinkProblem.Offline] = "Guide_Offline",
        [PhoneLinkProblem.MultipleDevices] = "Guide_MultipleDevices",
        [PhoneLinkProblem.AdbFailed] = "Guide_AdbFailed",
        [PhoneLinkProblem.ServerFailed] = "Guide_Server",
        [PhoneLinkProblem.InputDeviceFailed] = "Guide_Server",
        [PhoneLinkProblem.DongleNotConnected] = "Guide_Dongle",
        [PhoneLinkProblem.NoDongle] = "Guide_NoDongle",
    };

    /// <summary>
    /// 문제 없음(None)에는 null. culture 를 생략하면 현재 앱 언어.
    /// <paramref name="dongleName"/> 은 페어링 안내에 넣을 동글 이름 (<see cref="Twinput.Contracts.PhonePairing.DeviceName"/>, 지금은 모든 동글이 "Twinput").
    /// <paramref name="usbLinkEnabled"/> 가 false 면(USB 케이블 연결을 꺼 둔 상태) "USB 케이블로 연결하세요" 단계는 효과가 없으므로,
    /// 동글 해결 단계를 먼저 두고 마지막에 고급 설정에서 USB 케이블 연결을 켜라는 안내로 바꾼다 (키 접미사 _StepsUsbOff, 있을 때만).
    /// </summary>
    public static Guidance? For(PhoneLinkProblem problem, CultureInfo? culture = null, bool usbLinkEnabled = true, string? dongleName = null)
    {
        if (!Keys.TryGetValue(problem, out var k)) return null;
        string stepsKey = !usbLinkEnabled && UsbOffVariants.Contains(problem) ? k + "_StepsUsbOff" : k + "_Steps";
        // 페어링 단계의 {0} 은 폰의 블루투스 목록에 보이는 동글 이름. 모르면 "Twinput" (지금은 모든 동글의 이름).
        string device = string.IsNullOrWhiteSpace(dongleName) ? L.T("Pairing_UnknownDevice", culture) : dongleName;
        string[] steps = L.T(stepsKey, culture).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(st => st.Replace("{0}", device)).ToArray();
        return new Guidance(L.T(k + "_Short", culture), L.T(k + "_Cause", culture), steps, true);
    }

    public static string PointerAccelerationCause(CultureInfo? culture = null) => L.T("Guide_AccelCause", culture);
    public static string PointerAccelerationManual(CultureInfo? culture = null) => L.T("Guide_AccelManual", culture);
}
