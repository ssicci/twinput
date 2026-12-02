using System.Windows;
using System.Windows.Controls;

namespace Twinput.App.Settings;

/// <summary>입력란에 숫자만 들어가게 한다 (페어링 번호). 글자 입력과 붙여넣기 모두 숫자만 남긴다.</summary>
public static class DigitsOnly
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(DigitsOnly),
        new PropertyMetadata(false, OnChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    /// <summary>Enter 키를 누르면 실행할 명령 (페어링 번호 제출).</summary>
    public static readonly DependencyProperty EnterCommandProperty = DependencyProperty.RegisterAttached("EnterCommand", typeof(System.Windows.Input.ICommand), typeof(DigitsOnly),
        new PropertyMetadata(null, OnEnterCommandChanged));

    public static System.Windows.Input.ICommand? GetEnterCommand(DependencyObject d) => (System.Windows.Input.ICommand?)d.GetValue(EnterCommandProperty);
    public static void SetEnterCommand(DependencyObject d, System.Windows.Input.ICommand? value) => d.SetValue(EnterCommandProperty, value);

    private static void OnEnterCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.TextBox box) return;
        box.PreviewKeyDown -= OnPreviewKeyDown;
        if (e.NewValue != null) box.PreviewKeyDown += OnPreviewKeyDown;
    }

    private static void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Return || sender is not DependencyObject d) return;
        var cmd = GetEnterCommand(d);
        if (cmd != null && cmd.CanExecute(null)) { cmd.Execute(null); e.Handled = true; }
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.TextBox box) return;
        box.PreviewTextInput -= OnPreviewTextInput;
        System.Windows.DataObject.RemovePastingHandler(box, OnPaste);
        if ((bool)e.NewValue)
        {
            box.PreviewTextInput += OnPreviewTextInput;
            System.Windows.DataObject.AddPastingHandler(box, OnPaste);
        }
    }

    private static void OnPreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
        => e.Handled = e.Text.Any(c => c is < '0' or > '9');

    private static void OnPaste(object sender, System.Windows.DataObjectPastingEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox box) return;
        if (!e.DataObject.GetDataPresent(System.Windows.DataFormats.UnicodeText)) { e.CancelCommand(); return; }
        string text = (string)e.DataObject.GetData(System.Windows.DataFormats.UnicodeText)!;
        string digits = Core.PairingModel.SanitizePasskey(text);
        e.CancelCommand();   // 붙여넣기는 직접 처리한다: 숫자만 넣고 6자리를 넘지 않게
        int start = box.SelectionStart;
        string merged = box.Text.Remove(start, box.SelectionLength).Insert(start, digits);
        box.Text = Core.PairingModel.SanitizePasskey(merged);
        box.CaretIndex = box.Text.Length;
    }
}
