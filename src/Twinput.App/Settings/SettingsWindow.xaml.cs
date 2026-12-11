using System.Windows.Threading;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace Twinput.App.Settings;

/// <summary>
/// 설정 창 (Windows 11 설정 앱 모양, WPF-UI). 트레이 아이콘을 왼쪽 클릭하면 열린다.
/// 라이트·다크는 Windows 설정을 따르고 (바뀌면 바로 따라 바뀐다), 배경은 Mica 다.
/// 뷰모델은 앱이 사는 동안 하나라서 창을 닫았다 다시 열어도 상태가 이어진다. 창은 닫을 때마다 새로 만든다.
/// </summary>
public partial class SettingsWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly SettingsViewModel _vm;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ThemesDictionary _themes;

    public SettingsWindow(SettingsViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = vm;
        _themes = Resources.MergedDictionaries.OfType<ThemesDictionary>().First();
        ApplyTheme();
        try
        {
            using var bmp = TrayIcons.Render(Core.TrayIconKind.Ready, 64);
            var hbitmap = bmp.GetHbitmap(System.Drawing.Color.Transparent);
            AppIcon.Source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, System.Windows.Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        }
        catch { /* 아이콘이 없어도 창은 열린다 */ }
        _timer.Tick += (_, _) => _vm.Tick();
        _timer.Start();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Closed += (_, _) =>
        {
            _timer.Stop();
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _vm.OnWindowClosed();   // 열어 둔 페어링은 닫는다
        };
    }

    public SettingsViewModel ViewModel => _vm;

    /// <summary>페이지가 가로로 스크롤해야 하는 만큼 (0 이면 폭에 맞는다) — 테스트용.</summary>
    internal double PageScrollableWidth => PageScroll.ScrollableWidth;

    /// <summary>알림을 눌렀을 때처럼 특정 페이지로 연다.</summary>
    public void Navigate(SettingsPageId page) => _vm.Navigate(page);

    /// <summary>지금 입힌 테마가 어두운지.</summary>
    internal bool DarkTheme { get; private set; }

    internal void ApplyTheme(bool? dark = null)
    {
        DarkTheme = dark ?? Core.AppTheme.IsSystemDark();
        _themes.Theme = DarkTheme ? ApplicationTheme.Dark : ApplicationTheme.Light;
        // 그림(WinForms 컨트롤)은 WPF 리소스를 스스로 따라 바꾸지 못하므로 색을 다시 맞춰 준다.
        if (RootGrid != null) foreach (var view in Descendants<PositionPanelView>(RootGrid)) view.ReapplyTheme();
        ApplyWindowFrame();
    }

    /// <summary>
    /// 제목 표시줄과 Mica 배경의 밝기를 테마에 맞춘다. 리소스(글자색)만 바꾸면 Mica 는 밝은 채로 남아
    /// 어두운 테마에서 흰 글자가 밝은 배경 위에 그려진다. 창 핸들이 생긴 뒤에만 할 수 있으므로 SourceInitialized 에서도 부른다.
    /// </summary>
    private void ApplyWindowFrame()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        Native.WinFormsTheme.SetDarkTitleBar(hwnd, DarkTheme);
        if (WindowBackdropType != Wpf.Ui.Controls.WindowBackdropType.None)
            WindowBackgroundManager.UpdateBackground(this, DarkTheme ? ApplicationTheme.Dark : ApplicationTheme.Light, WindowBackdropType);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyWindowFrame();
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Core.AppTheme.MayChangeTheme(e.Category))
            Dispatcher.BeginInvoke(() => ApplyTheme());
    }

    private static IEnumerable<T> Descendants<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
    {
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    /// <summary>문서 캡처용: 창을 화면에 보이지 않고 페이지를 비트맵으로 그린다 (Mica 대신 테마 배경색을 깐다).</summary>
    internal System.Windows.Media.Imaging.BitmapSource Render(SettingsPageId page, double width = 1040, double height = 780, bool dark = false)
    {
        _vm.Navigate(page);
        Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);   // 데이터 바인딩이 새 페이지를 만들 때까지 기다린다
        ApplyTheme(dark);
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.None;
        RootGrid.Width = width;
        RootGrid.Background = (System.Windows.Media.Brush)FindResource("ApplicationBackgroundBrush");
        if (height <= 0)
        {
            // 높이를 내용에 맞춘다: 아주 크게 배치해 보고 스크롤 영역의 내용 높이만큼 (최소 780) 쓴다.
            RootGrid.Height = 4000;
            RootGrid.Measure(new System.Windows.Size(width, 4000));
            RootGrid.Arrange(new System.Windows.Rect(0, 0, width, 4000));
            RootGrid.UpdateLayout();
            height = Math.Max(780, Math.Ceiling(PageScroll.ExtentHeight) + 48 + 40);
        }
        RootGrid.Height = height;
        // 창 자체도 키워 둔다: 창이 더 작으면 안쪽 내용이 창 크기로 잘려 그려진다(레이아웃 클립).
        MinHeight = 0; MinWidth = 0;
        Width = width + 100; Height = height + 100;
        Measure(new System.Windows.Size(Width, Height));
        Arrange(new System.Windows.Rect(0, 0, Width, Height));
        UpdateLayout();
        RootGrid.Measure(new System.Windows.Size(width, height));
        RootGrid.Arrange(new System.Windows.Rect(0, 0, width, height));
        RootGrid.UpdateLayout();
        foreach (var view in Descendants<PositionPanelView>(RootGrid)) { view.ReplaceWithStaticImage(); }
        RootGrid.UpdateLayout();
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)width, (int)height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        // 창 크기보다 큰 그림은 부모가 잘라 내므로(레이아웃 클립) 브러시로 한 번 더 그려 클립을 피한다.
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(RootGrid) { Stretch = System.Windows.Media.Stretch.None, AlignmentX = System.Windows.Media.AlignmentX.Left, AlignmentY = System.Windows.Media.AlignmentY.Top }, null, new System.Windows.Rect(0, 0, width, height));
        bmp.Render(dv);
        return bmp;
    }
}
