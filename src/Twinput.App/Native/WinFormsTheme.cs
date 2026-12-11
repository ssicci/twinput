using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Twinput.App.Native;

/// <summary>WinForms 창과 메뉴에 쓰는 색 묶음. 어둡게는 Windows 11 다크 앱 색에 맞춘다.</summary>
internal sealed record WinFormsPalette(Color Back, Color Fore, Color SecondaryFore, Color InputBack, Color ButtonBack, Color Border,
    Color MenuBack, Color MenuHover, Color MenuSeparator)
{
    public static readonly WinFormsPalette Light = new(
        SystemColors.Control, SystemColors.ControlText, Color.DimGray, SystemColors.Window, SystemColors.Control, Color.FromArgb(0xB0, 0xB0, 0xB0),
        Color.FromArgb(0xF9, 0xF9, 0xF9), Color.FromArgb(0xE5, 0xE5, 0xE5), Color.FromArgb(0xD6, 0xD6, 0xD6));

    public static readonly WinFormsPalette Dark = new(
        Color.FromArgb(0x20, 0x20, 0x20), Color.FromArgb(0xF2, 0xF2, 0xF2), Color.FromArgb(0xB4, 0xB4, 0xB4), Color.FromArgb(0x2B, 0x2B, 0x2B),
        Color.FromArgb(0x37, 0x37, 0x37), Color.FromArgb(0x55, 0x55, 0x55),
        Color.FromArgb(0x2C, 0x2C, 0x2C), Color.FromArgb(0x3D, 0x3D, 0x3D), Color.FromArgb(0x48, 0x48, 0x48));

    public static WinFormsPalette For(bool dark) => dark ? Dark : Light;
}

/// <summary>
/// WinForms 창(업데이트 창 등)과 오른쪽 클릭 메뉴에 라이트·다크를 입힌다. WinForms 는 Windows 테마를 스스로 따르지 않으므로
/// 색을 직접 칠하고, 제목 표시줄은 DWM 의 어두운 모드를 켠다. 설정 창(WPF-UI)도 제목 표시줄과 Mica 에 같은 DWM 값을 쓴다.
/// </summary>
internal static class WinFormsTheme
{
    /// <summary>컨트롤과 그 안의 모든 컨트롤에 색을 입힌다. 폼이면 제목 표시줄도 맞춘다.</summary>
    public static void Apply(Control root, bool dark)
    {
        var p = WinFormsPalette.For(dark);
        ApplyTree(root, p, dark);
        if (root is Form f && f.IsHandleCreated) SetDarkTitleBar(f.Handle, dark);
        root.Invalidate(true);
    }

    private static void ApplyTree(Control c, WinFormsPalette p, bool dark)
    {
        switch (c)
        {
            case Button b:
                if (dark)
                {
                    b.FlatStyle = FlatStyle.Flat;
                    b.UseVisualStyleBackColor = false;
                    b.BackColor = p.ButtonBack;
                    b.FlatAppearance.BorderColor = p.Border;
                }
                else
                {
                    b.FlatStyle = FlatStyle.Standard;
                    b.BackColor = SystemColors.Control;
                    b.UseVisualStyleBackColor = true;
                }
                b.ForeColor = p.Fore;
                break;
            case TextBoxBase t:
                t.BackColor = p.InputBack;
                t.ForeColor = p.Fore;
                if (t.IsHandleCreated) SetDarkScrollBars(t.Handle, dark);
                else t.HandleCreated += (_, _) => SetDarkScrollBars(t.Handle, t.BackColor.GetBrightness() < 0.5f);
                break;
            case ProgressBar:
                break;   // 시스템 모양을 그대로 쓴다
            default:
                c.BackColor = p.Back;
                c.ForeColor = p.Fore;
                break;
        }
        foreach (Control child in c.Controls) ApplyTree(child, p, dark);
    }

    /// <summary>오른쪽 클릭 메뉴에 색을 입힌다 (열 때마다 불러도 된다).</summary>
    public static void Apply(ToolStrip strip, bool dark)
    {
        var p = WinFormsPalette.For(dark);
        if (strip.Renderer is not MenuRenderer r || r.Palette != p) strip.Renderer = new MenuRenderer(p);
        strip.BackColor = p.MenuBack;
        strip.ForeColor = p.Fore;
        foreach (ToolStripItem item in strip.Items) ApplyItem(item, p);
        if (strip.IsHandleCreated) SetDarkScrollBars(strip.Handle, dark);
    }

    private static void ApplyItem(ToolStripItem item, WinFormsPalette p)
    {
        item.ForeColor = p.Fore;
        item.BackColor = p.MenuBack;
        if (item is ToolStripDropDownItem dd)
        {
            dd.DropDown.BackColor = p.MenuBack;
            if (dd.DropDown.Renderer is not MenuRenderer r || r.Palette != p) dd.DropDown.Renderer = new MenuRenderer(p);
            foreach (ToolStripItem sub in dd.DropDownItems) ApplyItem(sub, p);
        }
    }

    /// <summary>메뉴 색 (Windows 11 메뉴처럼 둥근 강조, 체크 표시는 글자색).</summary>
    internal sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public WinFormsPalette Palette { get; }

        public MenuRenderer(WinFormsPalette p) : base(new Colors(p)) { Palette = p; RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Palette.Fore : Palette.SecondaryFore;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Palette.Fore;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Palette.Fore, Math.Max(1.5f, r.Height / 9f));
            e.Graphics.DrawLines(pen, new[]
            {
                new PointF(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.52f),
                new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.74f),
                new PointF(r.Left + r.Width * 0.8f, r.Top + r.Height * 0.28f),
            });
        }

        private sealed class Colors : ProfessionalColorTable
        {
            private readonly WinFormsPalette _p;
            public Colors(WinFormsPalette p) { _p = p; UseSystemColors = false; }
            public override Color ToolStripDropDownBackground => _p.MenuBack;
            public override Color ImageMarginGradientBegin => _p.MenuBack;
            public override Color ImageMarginGradientMiddle => _p.MenuBack;
            public override Color ImageMarginGradientEnd => _p.MenuBack;
            public override Color MenuBorder => _p.Border;
            public override Color MenuItemBorder => _p.MenuHover;
            public override Color MenuItemSelected => _p.MenuHover;
            public override Color MenuItemSelectedGradientBegin => _p.MenuHover;
            public override Color MenuItemSelectedGradientEnd => _p.MenuHover;
            public override Color MenuItemPressedGradientBegin => _p.MenuHover;
            public override Color MenuItemPressedGradientEnd => _p.MenuHover;
            public override Color CheckBackground => Color.Transparent;
            public override Color CheckSelectedBackground => Color.Transparent;
            public override Color CheckPressedBackground => Color.Transparent;
            public override Color SeparatorDark => _p.MenuSeparator;
            public override Color SeparatorLight => _p.MenuSeparator;
        }
    }

    // ------------------------------------------------------------------ DWM / uxtheme

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;

    /// <summary>제목 표시줄(과 Mica 배경)을 어둡게/밝게 한다. Windows 10 1809 미만에서는 아무 일도 하지 않는다.</summary>
    public static void SetDarkTitleBar(IntPtr hwnd, bool dark)
    {
        if (hwnd == IntPtr.Zero) return;
        int on = dark ? 1 : 0;
        try
        {
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref on, sizeof(int));
        }
        catch { /* dwmapi 가 없는 환경 */ }
    }

    /// <summary>스크롤바 같은 시스템 부분을 어두운 모양으로 그린다.</summary>
    private static void SetDarkScrollBars(IntPtr hwnd, bool dark)
    {
        try { SetWindowTheme(hwnd, dark ? "DarkMode_Explorer" : "Explorer", null); } catch { }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);
}
