using Twinput.Contracts;

namespace Twinput.App.Core;

/// <summary>
/// 폰 기종 선택: 설정과 링크의 <see cref="IPhoneLink.ChosenScreenSize"/> 를 맞춘다.
/// 동글은 폰의 화면 크기를 알 수 없어 고른 기종의 크기로 커서 위치를 추정한다 (도우미 앱이나 USB 로 실제 값을 알면 그 값이 우선).
/// 시작할 때 <see cref="Apply"/>, 고를 때 <see cref="Choose"/> / <see cref="ChooseCustom"/>.
/// </summary>
public static class ScreenSizeOption
{
    public static void Apply(IPhoneLink link, SettingsStore settings) => link.ChosenScreenSize = settings.ChosenScreenSize;

    /// <summary>기종을 고르고(null 이면 고르지 않음) 링크에 바로 넣는다.</summary>
    public static void Choose(IPhoneLink link, SettingsStore settings, string? modelId)
    {
        settings.ChoosePhoneModel(modelId);
        Apply(link, settings);
    }

    /// <summary>직접 입력한 크기를 저장하고 링크에 넣는다. 범위 밖이면 false (아무것도 바꾸지 않음).</summary>
    public static bool ChooseCustom(IPhoneLink link, SettingsStore settings, int width, int height)
    {
        if (!settings.ChooseCustomSize(width, height)) return false;
        Apply(link, settings);
        return true;
    }
}
