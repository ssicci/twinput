using System.Windows;
using System.Windows.Controls;

namespace Twinput.App.Settings;

/// <summary>
/// 설정 카드의 틀: 왼쪽에 아이콘·제목·회색 설명, 오른쪽(Content)에 컨트롤, 아래(Footer)에 여러 줄 내용.
/// 모양(둥근 모서리, 배경, 테두리)은 SettingsResources.xaml 의 템플릿이 WPF-UI 테마 색으로 그린다.
/// </summary>
public class CardShell : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(CardShell));
    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(nameof(Description), typeof(string), typeof(CardShell));
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(CardShell));
    public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(nameof(Footer), typeof(object), typeof(CardShell));

    static CardShell() => DefaultStyleKeyProperty.OverrideMetadata(typeof(CardShell), new FrameworkPropertyMetadata(typeof(CardShell)));

    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Description { get => (string?)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public string? Glyph { get => (string?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public object? Footer { get => GetValue(FooterProperty); set => SetValue(FooterProperty, value); }
}
