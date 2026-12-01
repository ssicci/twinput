using Twinput.Contracts;

namespace Twinput.App.Core;

/// <summary>페어링 창이 보여 줄 화면.</summary>
public enum PairingView
{
    /// <summary>시작하는 중 (아직 동글의 응답을 기다림).</summary>
    Starting,
    /// <summary>폰의 블루투스 설정에서 동글을 고르기를 기다림 (남은 시간 표시).</summary>
    Open,
    /// <summary>폰이 페어링을 시작해 6자리 번호를 보여 주는 중: 사용자가 그 번호를 PC 창에 입력한다.</summary>
    Passkey,
    /// <summary>성공. 잠시 뒤 창이 저절로 닫힌다.</summary>
    Paired,
    /// <summary>실패 (번호 틀림, 폰에서 취소). 다시 시도 버튼.</summary>
    Failed,
    /// <summary>시간이 지나 닫힘. 다시 시도 버튼.</summary>
    Expired,
    /// <summary>시작하지 못함 (동글이 없거나 지원하지 않음). 다시 시도 버튼.</summary>
    StartFailed,
}

/// <param name="SecondsLeft">Open·Passkey 에서 남은 시간(초), 알 수 없으면 null.</param>
/// <param name="DeviceName">폰의 블루투스 목록에 보이는 동글 이름 (모르면 null).</param>
public sealed record PairingDisplay(PairingView View, int? SecondsLeft, string? DeviceName)
{
    public bool CanRetry => View is PairingView.Failed or PairingView.Expired or PairingView.StartFailed;
    /// <summary>성공하면 창이 저절로 닫힌다.</summary>
    public bool AutoClose => View == PairingView.Paired;
}

/// <summary>동글 페어링 상태(<see cref="PhonePairing"/>) → 페어링 창 화면. Win32·폼에 의존하지 않는다.</summary>
public static class PairingModel
{
    public static readonly PairingDisplay Starting = new(PairingView.Starting, null, null);
    public static readonly PairingDisplay StartFailed = new(PairingView.StartFailed, null, null);

    /// <summary>
    /// 새 상태를 받아 다음 화면을 정한다. 성공·실패 뒤 곧바로 오는 Closed 는 그 결과를 덮지 않는다
    /// (Closed 는 열려 있거나 번호를 기다리던 중에 시간이 지났을 때만 "시간 초과"가 된다).
    /// </summary>
    public static PairingDisplay Next(PairingDisplay? previous, PhonePairing p, DateTimeOffset now)
    {
        switch (p.Stage)
        {
            case PhonePairingStage.Open:
                return new(PairingView.Open, SecondsLeft(p, now), p.DeviceName);
            case PhonePairingStage.WaitingForPasskey:
                return new(PairingView.Passkey, SecondsLeft(p, now), p.DeviceName);
            case PhonePairingStage.Paired:
                return new(PairingView.Paired, null, p.DeviceName);
            case PhonePairingStage.Failed:
                return new(PairingView.Failed, null, p.DeviceName);
            case PhonePairingStage.Closed:
                return previous?.View is PairingView.Open or PairingView.Passkey
                    ? new(PairingView.Expired, null, p.DeviceName ?? previous.DeviceName)
                    : previous ?? Starting;
            default:   // Unsupported: 동글이 빠졌거나 지원하지 않음
                return previous?.View is PairingView.Paired ? previous : StartFailed;
        }
    }

    /// <summary>열려 있는 동안 1초마다: 남은 시간만 다시 계산한다.</summary>
    public static PairingDisplay Tick(PairingDisplay current, PhonePairing? last, DateTimeOffset now)
        => current.View is PairingView.Open or PairingView.Passkey && last != null
            ? current with { SecondsLeft = SecondsLeft(last, now) }
            : current;

    public static int? SecondsLeft(PhonePairing p, DateTimeOffset now)
        => p.ExpiresAt is { } e ? Math.Max(0, (int)Math.Ceiling((e - now).TotalSeconds)) : null;

    /// <summary>번호 입력란에 들어온 글자에서 숫자만 남기고 6자리까지만 취한다 (붙여넣기·공백 포함 입력 대비, 앞자리 0 은 그대로).</summary>
    public static string SanitizePasskey(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var digits = new string(text.Where(c => c is >= '0' and <= '9').ToArray());
        return digits.Length > PasskeyLength ? digits[..PasskeyLength] : digits;
    }

    public const int PasskeyLength = 6;

    /// <summary>숫자 6자리가 다 입력되었는지 (그때만 확인 버튼·Enter 로 제출한다).</summary>
    public static bool IsCompletePasskey(string? text) => text is { Length: PasskeyLength } && text.All(c => c is >= '0' and <= '9');
}
