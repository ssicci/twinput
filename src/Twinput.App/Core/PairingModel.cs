using Twinput.Contracts;

namespace Twinput.App.Core;

/// <summary>페어링 창이 보여 줄 화면.</summary>
public enum PairingView
{
    /// <summary>시작하는 중 (아직 동글의 응답을 기다림).</summary>
    Starting,
    /// <summary>폰의 블루투스 설정에서 동글을 고르기를 기다림 (남은 시간 표시).</summary>
    Open,
    /// <summary>폰이 페어링을 시작해 번호 입력을 기다림 (6자리 번호를 크게).</summary>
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

/// <param name="Passkey">Passkey 화면의 6자리 번호 (그 밖에는 null).</param>
/// <param name="SecondsLeft">Open·Passkey 에서 남은 시간(초), 알 수 없으면 null.</param>
/// <param name="DeviceName">폰의 블루투스 목록에 보이는 동글 이름 (모르면 null).</param>
public sealed record PairingDisplay(PairingView View, string? Passkey, int? SecondsLeft, string? DeviceName)
{
    public bool CanRetry => View is PairingView.Failed or PairingView.Expired or PairingView.StartFailed;
    /// <summary>성공하면 창이 저절로 닫힌다.</summary>
    public bool AutoClose => View == PairingView.Paired;
}

/// <summary>동글 페어링 상태(<see cref="PhonePairing"/>) → 페어링 창 화면. Win32·폼에 의존하지 않는다.</summary>
public static class PairingModel
{
    public static readonly PairingDisplay Starting = new(PairingView.Starting, null, null, null);
    public static readonly PairingDisplay StartFailed = new(PairingView.StartFailed, null, null, null);

    /// <summary>
    /// 새 상태를 받아 다음 화면을 정한다. 성공·실패 뒤 곧바로 오는 Closed 는 그 결과를 덮지 않는다
    /// (Closed 는 열려 있거나 번호를 기다리던 중에 시간이 지났을 때만 "시간 초과"가 된다).
    /// </summary>
    public static PairingDisplay Next(PairingDisplay? previous, PhonePairing p, DateTimeOffset now)
    {
        switch (p.Stage)
        {
            case PhonePairingStage.Open:
                return new(PairingView.Open, null, SecondsLeft(p, now), p.DeviceName);
            case PhonePairingStage.WaitingForPasskey:
                return new(PairingView.Passkey, p.Passkey, SecondsLeft(p, now), p.DeviceName);
            case PhonePairingStage.Paired:
                return new(PairingView.Paired, null, null, p.DeviceName);
            case PhonePairingStage.Failed:
                return new(PairingView.Failed, null, null, p.DeviceName);
            case PhonePairingStage.Closed:
                return previous?.View is PairingView.Open or PairingView.Passkey
                    ? new(PairingView.Expired, null, null, p.DeviceName ?? previous.DeviceName)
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

    /// <summary>읽기 쉽게 6자리를 3자리씩 나눈다 ("123456" → "123 456"). 6자리가 아니면 그대로.</summary>
    public static string FormatPasskey(string? passkey)
        => passkey is { Length: 6 } p && p.All(char.IsDigit) ? p[..3] + " " + p[3..] : passkey ?? "";
}
