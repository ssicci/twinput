using Twinput.Contracts;

namespace Twinput.App.Core;

/// <summary>
/// "USB 케이블 연결 사용" 고급 옵션: 설정(새 설치는 꺼짐)과 링크의 <see cref="IPhoneLink.UsbLinkEnabled"/> 을 맞춘다.
/// 동글이 기본 연결이고, USB 연결은 USB 디버깅을 켜야 해서 은행·보안 앱과 부딪히므로 사용자가 직접 켤 때만 쓴다.
/// </summary>
public static class UsbLinkOption
{
    /// <summary>시작할 때 저장된 설정을 링크에 넣는다.</summary>
    public static void Apply(IPhoneLink link, SettingsStore settings) => link.UsbLinkEnabled = settings.UsbLinkEnabled;

    /// <summary>설정을 저장하고 링크에 바로 넣는다.</summary>
    public static void Set(IPhoneLink link, SettingsStore settings, bool enabled)
    {
        settings.UsbLinkEnabled = enabled;
        link.UsbLinkEnabled = enabled;
    }
}
