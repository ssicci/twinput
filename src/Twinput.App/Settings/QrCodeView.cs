using System.Windows;
using System.Windows.Media;

namespace Twinput.App.Settings;

/// <summary>QR 코드를 그린다: 칸을 정수 픽셀에 맞춰 선명하게, 어두운 테마에서도 흰 바탕에 검정으로 (조용한 영역 포함).</summary>
public sealed class QrCodeView : FrameworkElement
{
    public static readonly DependencyProperty MatrixProperty = DependencyProperty.Register(nameof(Matrix), typeof(object), typeof(QrCodeView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>QR 모듈 행렬(bool[,]). XAML 컴파일러가 배열 형식 속성을 컬렉션으로 오해하므로 object 로 둔다.</summary>
    public object? Matrix { get => GetValue(MatrixProperty); set => SetValue(MatrixProperty, value); }

    protected override System.Windows.Size MeasureOverride(System.Windows.Size availableSize)
    {
        var m = Matrix as bool[,];
        if (m == null) return new System.Windows.Size(0, 0);
        double side = Math.Min(double.IsInfinity(availableSize.Width) ? 260 : availableSize.Width, 260);
        return new System.Windows.Size(side, side);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var m = Matrix as bool[,];
        if (m == null) return;
        int n = m.GetLength(0);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        // 한 칸이 물리 픽셀의 정수배가 되게 맞춘다 (흐려지면 폰 카메라가 읽기 어렵다).
        double modulePx = Math.Max(2, Math.Floor(ActualWidth * dpi / n));
        double module = modulePx / dpi;
        double side = module * n;
        dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, side, side));
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                if (m[y, x]) dc.DrawRectangle(System.Windows.Media.Brushes.Black, null, new Rect(x * module, y * module, module, module));
    }
}
