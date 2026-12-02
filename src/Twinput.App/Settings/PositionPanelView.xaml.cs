using System.Windows.Forms.Integration;
using Twinput.App.Core;

namespace Twinput.App.Settings;

/// <summary>
/// "폰 위치" 카드 안의 모니터 배치 그림. 예전 폰 위치 창의 그림(<see cref="SlotCanvas"/>)을 WPF 안에 그대로 넣는다 —
/// 폰을 끌어 모니터의 빈 변에 놓으면 그 변의 빈 구간 전체에 붙고, 고르는 즉시 저장·적용한다.
/// </summary>
public partial class PositionPanelView : System.Windows.Controls.UserControl
{
    private PositionPanelVm? _vm;
    private SlotCanvas? _canvas;
    private string _layoutKey = "";

    public PositionPanelView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) => Rebuild();
    }

    /// <summary>그림 안의 WinForms 컨트롤 (테스트용).</summary>
    internal SlotCanvas? Canvas => _canvas;

    /// <summary>
    /// 문서 캡처용: WinForms 컨트롤은 WPF 의 RenderTargetBitmap 에 그려지지 않으므로(공중 영역 문제) 그림을 비트맵으로 떠서 이미지로 바꾼다.
    /// 화면에는 보이지 않는 창에서 쓴다.
    /// </summary>
    internal void ReplaceWithStaticImage()
    {
        if (_canvas == null) return;
        int w = Math.Max(1, (int)HostBorder.ActualWidth), h = Math.Max(1, (int)HostBorder.ActualHeight);
        _canvas.Size = new System.Drawing.Size(w, h);
        _canvas.CreateControl();
        using var bmp = new System.Drawing.Bitmap(w, h);
        _canvas.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, w, h));
        var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        var image = new System.Windows.Media.Imaging.BitmapImage();
        image.BeginInit();
        image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        image.StreamSource = ms;
        image.EndInit();
        HostBorder.Child = new System.Windows.Controls.Image { Source = image, Stretch = System.Windows.Media.Stretch.Fill };
    }

    private void Attach()
    {
        if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as PositionPanelVm;
        if (_vm != null) _vm.PropertyChanged += OnVmChanged;
        Rebuild();
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // 상태를 다시 읽을 때마다 그림을 새로 만들면 끌던 것을 잃는다: 모니터 구성이 바뀐 때만 새로 만들고, 아니면 폰 위치만 맞춘다.
        if (_vm == null) return;
        if (PhoneSlots.KeyOf(_vm.Monitors) != _layoutKey) Rebuild();
        else _canvas?.SetCurrent(_vm.Current);
    }

    private void Rebuild()
    {
        if (_vm == null) return;
        var monitors = _vm.Monitors;
        if (monitors.Count == 0) { HostBorder.Child = null; _canvas = null; return; }
        _layoutKey = PhoneSlots.KeyOf(monitors);
        var canvas = new SlotCanvas(monitors, _vm.Current) { Dock = System.Windows.Forms.DockStyle.Fill };
        canvas.PhoneLabel = L.T("Slot_Phone");
        ApplyTheme(canvas);
        canvas.SelectionChanged += slot => _vm?.Select(slot);
        _canvas = canvas;
        HostBorder.Child = new WindowsFormsHost { Child = canvas };
    }

    /// <summary>테마가 바뀌었을 때 그림의 바탕·글자 색을 다시 맞춘다.</summary>
    internal void ReapplyTheme()
    {
        if (_canvas == null) return;
        ApplyTheme(_canvas);
        _canvas.Invalidate();
    }

    /// <summary>카드 배경과 글자 색을 그림에 맞춘다 (밝은/어두운 테마).</summary>
    private void ApplyTheme(SlotCanvas canvas)
    {
        // 카드 배경은 반투명이라 (어두운 테마에서는 흰색 5%) 앱 배경 위에 겹친 색으로 계산한다.
        if (TryFindResource("CardBackgroundFillColorDefaultBrush") is System.Windows.Media.SolidColorBrush card
            && TryFindResource("ApplicationBackgroundBrush") is System.Windows.Media.SolidColorBrush app)
        {
            double al = card.Color.A / 255.0;
            int Mix(byte c, byte b) => (int)Math.Round(c * al + b * (1 - al));
            canvas.BackColor = System.Drawing.Color.FromArgb(Mix(card.Color.R, app.Color.R), Mix(card.Color.G, app.Color.G), Mix(card.Color.B, app.Color.B));
        }
        if (TryFindResource("TextFillColorSecondaryBrush") is System.Windows.Media.SolidColorBrush fg)
        {
            canvas.ForeColor = System.Drawing.Color.FromArgb(fg.Color.R, fg.Color.G, fg.Color.B);
            // 글자가 밝으면 어두운 테마: 폰 사각형도 밝은 색으로
            canvas.PhoneColor = canvas.ForeColor.GetBrightness() > 0.5f ? System.Drawing.Color.FromArgb(186, 196, 214) : System.Drawing.Color.FromArgb(43, 51, 64);
            bool darkTheme = canvas.ForeColor.GetBrightness() > 0.5f;
            canvas.MonitorFill = darkTheme ? System.Drawing.Color.FromArgb(58, 64, 74) : System.Drawing.Color.FromArgb(234, 241, 251);
            canvas.MonitorBorder = darkTheme ? System.Drawing.Color.FromArgb(120, 130, 146) : System.Drawing.Color.FromArgb(138, 148, 163);
            canvas.NumberColor = darkTheme ? System.Drawing.Color.FromArgb(200, 208, 220) : System.Drawing.Color.FromArgb(89, 99, 110);
        }
    }
}
