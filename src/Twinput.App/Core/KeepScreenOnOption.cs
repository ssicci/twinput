using Twinput.Contracts;

namespace Twinput.App.Core;

/// <summary>
/// "연결된 동안 폰 화면 켜짐 유지" 옵션: 설정(기본 켜짐)과 링크의 <see cref="IPhoneLink.KeepScreenOn"/> 을 맞춘다.
/// 앱이 시작될 때(링크를 만든 직후) <see cref="Apply"/>, 트레이 메뉴에서 바꿀 때 <see cref="Toggle"/>.
/// </summary>
public static class KeepScreenOnOption
{
    /// <summary>저장된 설정을 링크에 넣는다.</summary>
    public static void Apply(IPhoneLink link, SettingsStore settings) => link.KeepScreenOn = settings.KeepScreenOn;

    /// <summary>설정을 뒤집어 저장하고 링크에도 바로 넣는다. 새 값을 돌려준다.</summary>
    public static bool Toggle(IPhoneLink link, SettingsStore settings)
    {
        settings.KeepScreenOn = !settings.KeepScreenOn;
        link.KeepScreenOn = settings.KeepScreenOn;
        return settings.KeepScreenOn;
    }
}
