using Microsoft.Win32;

namespace Twinput.App.Core;

/// <summary>
/// Windows 의 앱 색(밝게/어둡게)을 읽는다. 앱의 모든 창(설정 창, 업데이트 창, 트레이 메뉴)이 이 값을 따른다.
/// 값은 HKCU\...\Themes\Personalize 의 AppsUseLightTheme (0 = 어둡게, 1 = 밝게). 없거나 읽지 못하면 밝게.
/// </summary>
internal static class AppTheme
{
    public const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public const string AppsUseLightThemeValue = "AppsUseLightTheme";

    /// <summary>레지스트리 값으로 어두운 테마인지 판단한다 (0 일 때만 어둡게).</summary>
    public static bool IsDark(object? appsUseLightTheme) => appsUseLightTheme is int v && v == 0;

    /// <summary>현재 Windows 설정이 어두운 테마인지.</summary>
    public static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return IsDark(key?.GetValue(AppsUseLightThemeValue));
        }
        catch { return false; }
    }

    /// <summary>테마가 바뀌었을 수 있는 시스템 알림인지 (UserPreferenceChanged 의 분류).</summary>
    public static bool MayChangeTheme(UserPreferenceCategory category)
        => category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle;
}
