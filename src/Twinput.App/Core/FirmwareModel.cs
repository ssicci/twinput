using Twinput.Contracts;

namespace Twinput.App.Core;

/// <summary>"동글 펌웨어" 트레이 메뉴 항목 하나를 어떻게 보여 줄지.</summary>
/// <param name="Visible">동글이 없거나 펌웨어를 지원하지 않으면(null) 숨긴다.</param>
/// <param name="Enabled">업데이트가 있고 지금 쓰고 있지 않을 때만 누를 수 있다.</param>
/// <param name="TextKey">리소스 키: 현재 버전만 보이는 항목 / 버전을 모르는 항목 / 업데이트 항목.</param>
/// <param name="Installed">동글에 들어 있는 버전 (모르면 null).</param>
/// <param name="Bundled">앱에 들어 있는 버전.</param>
public sealed record FirmwareMenuModel(bool Visible, bool Enabled, string TextKey, string? Installed, string? Bundled)
{
    /// <summary>
    /// 업데이트가 있으면 "동글 펌웨어 업데이트… (X → Y)" (누를 수 있음), 없으면 현재 버전만 "동글 펌웨어 X" (회색: 정보 표시).
    /// 업데이트하는 중에는 누를 수 없다.
    /// </summary>
    public static FirmwareMenuModel For(DongleFirmware? fw)
    {
        if (fw == null) return new(false, false, "Menu_FirmwareCurrent", null, null);
        if (fw.UpdateAvailable) return new(true, !fw.Updating, "Menu_FirmwareUpdate", fw.Installed, fw.Bundled);
        return string.IsNullOrWhiteSpace(fw.Installed)
            ? new(true, false, "Menu_FirmwareUnknown", null, fw.Bundled)
            : new(true, false, "Menu_FirmwareCurrent", fw.Installed, fw.Bundled);
    }
}

/// <summary>펌웨어 업데이트 알림: 같은 버전은 다시 알리지 않는다.</summary>
public static class FirmwareNotice
{
    /// <summary>
    /// 업데이트가 있고(쓰는 중이 아니고) 이 앱 버전의 펌웨어(<paramref name="lastNoticeVersion"/> 과 다른 Bundled)를 아직 알리지 않았으면 true.
    /// 알린 버전은 설정에 저장하므로 앱을 다시 켜도 같은 버전은 다시 알리지 않는다 (더 새 펌웨어가 들어 있는 앱이 오면 다시 알린다).
    /// </summary>
    public static bool ShouldNotify(DongleFirmware? fw, string? lastNoticeVersion)
        => fw is { UpdateAvailable: true, Updating: false, Bundled: { Length: > 0 } bundled } && bundled != lastNoticeVersion;
}

/// <summary>
/// 폰 모드 진입을 막는 이유들. 페어링 창과 펌웨어 업데이트처럼 이유가 여럿일 수 있어서 하나라도 남아 있으면 막는다
/// (한쪽이 끝나면서 다른 쪽의 막기까지 풀어 버리지 않게).
/// </summary>
public sealed class EntryBlockers
{
    private readonly HashSet<string> _reasons = new();

    /// <summary>이유 하나를 켜거나 끈다. 막아야 하는지(남은 이유가 있는지)를 돌려준다.</summary>
    public bool Set(string reason, bool on)
    {
        if (on) _reasons.Add(reason); else _reasons.Remove(reason);
        return _reasons.Count > 0;
    }

    public bool Any => _reasons.Count > 0;
}
