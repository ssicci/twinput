using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Twinput.App.Core;
using Twinput.Contracts;

namespace Twinput.App.Native;

/// <summary>
/// 경계 전환 표시: 폰 자리 경계에 방향 화살표 띠를 0.5초 동안 한 번 숨쉬듯 보여 준다.
/// 클릭을 통과시키고 포커스를 받지 않는 분할 투명 창 하나를 재사용한다. 비트맵은 전환마다 한 번만 그리고
/// 프레임마다 SourceConstantAlpha 만 바꾼다 (훅과 같은 UI 스레드를 느리게 하지 않으려고).
/// </summary>
internal sealed class EdgeCrossingOverlay : Form
{
    private const int WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_NOACTIVATE = 0x08000000,
        WS_EX_TOOLWINDOW = 0x80, WS_EX_TOPMOST = 0x8;

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private readonly Stopwatch _clock = new();
    private IntPtr _memDc, _hBitmap, _oldBitmap;
    private int _x, _y, _w, _h;
    private bool _visible;

    public EdgeCrossingOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        _timer.Tick += (_, _) => Frame();
        _ = Handle;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
            return cp;
        }
    }

    /// <summary>전환 하나를 보여 준다. 이미 재생 중이면 새 방향·자리로 즉시 다시 시작한다.</summary>
    public void Play(ResolvedSlot slot, InputMode to)
    {
        try
        {
            double scale = MonitorScale(slot.Monitor);
            var r = EdgeCrossing.WindowRect(slot, scale);
            _x = r.Left; _y = r.Top; _w = r.Right - r.Left; _h = r.Bottom - r.Top;
            if (_w <= 0 || _h <= 0) return;
            RenderBitmap(slot, to, scale);
            Present(0);   // 보이기 전에 새 그림·위치를 먼저 넣는다 (이전 전환의 그림이 잠깐 비치지 않게)
            NativeBounds.Set(Handle, _x, _y, _w, _h);   // 물리 픽셀, 맨 위, 활성화하지 않고 보이기
            _visible = true;
            _clock.Restart();
            _timer.Start();
        }
        catch (Exception ex) { Logger.Info("경계 전환 표시 실패: " + ex.Message); HideNow(); }
    }

    private void Frame()
    {
        double t = _clock.Elapsed.TotalSeconds;
        if (t >= EdgeCrossing.DurationSeconds) { HideNow(); return; }
        Present(EdgeCrossing.Alpha(t));
    }

    private void HideNow()
    {
        _timer.Stop();
        if (_visible) { ShowWindow(Handle, 0); _visible = false; }
    }

    private void Present(double alpha)
    {
        if (_memDc == IntPtr.Zero) return;
        var dst = new POINT { X = _x, Y = _y };
        var size = new SIZE { cx = _w, cy = _h };
        var src = new POINT();
        var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = (byte)Math.Clamp((int)Math.Round(alpha * 255), 0, 255), AlphaFormat = 1 };
        UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref size, _memDc, ref src, 0, ref blend, 2);
    }

    private void RenderBitmap(ResolvedSlot slot, InputMode to, double scale)
    {
        FreeBitmap();
        Color accent = AccentColor();
        var dir = EdgeCrossing.Direction(slot.Side, to);
        var o = EdgeCrossing.Outward(slot.Side);
        using var bmp = new Bitmap(_w, _h, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            // 경계(바깥쪽)에서 가장 진하고 안쪽으로 사라지는 빛
            PointF edge, inner;
            if (o.Dx != 0) { edge = new(o.Dx > 0 ? _w : 0, 0); inner = new(o.Dx > 0 ? 0 : _w, 0); }
            else { edge = new(0, o.Dy > 0 ? _h : 0); inner = new(0, o.Dy > 0 ? 0 : _h); }
            // 경계 쪽 절반은 거의 불투명한 강조색 띠, 그 안쪽은 빠르게 사라지는 빛
            using (var glow = new LinearGradientBrush(edge, inner, Color.FromArgb(255, accent), Color.FromArgb(0, accent)))
            {
                glow.InterpolationColors = new ColorBlend
                {
                    Colors = new[] { Color.FromArgb(255, accent), Color.FromArgb(235, accent), Color.FromArgb(90, accent), Color.FromArgb(0, accent) },
                    Positions = new[] { 0f, 0.45f, 0.75f, 1f },
                };
                g.FillRectangle(glow, 0, 0, _w, _h);
            }
            // 밝은 배경에서도 보이도록 흰 점 밑에 옅은 그림자를 깐다
            using var shadow = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
            using var white = new SolidBrush(Color.White);
            float rad = (float)(EdgeCrossing.DotRadius * scale), shadowRad = rad + (float)(0.9 * scale);
            var centers = EdgeCrossing.ChevronCenters(slot, scale);
            foreach (var c in centers)
                foreach (var d in EdgeCrossing.ChevronDots(c, dir, scale))
                    g.FillEllipse(shadow, d.X - shadowRad, d.Y - shadowRad, shadowRad * 2, shadowRad * 2);
            foreach (var c in centers)
                foreach (var d in EdgeCrossing.ChevronDots(c, dir, scale))
                    g.FillEllipse(white, d.X - rad, d.Y - rad, rad * 2, rad * 2);
        }
        IntPtr screen = GetDC(IntPtr.Zero);
        _memDc = CreateCompatibleDC(screen);
        ReleaseDC(IntPtr.Zero, screen);
        _hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
        _oldBitmap = SelectObject(_memDc, _hBitmap);
    }

    private void FreeBitmap()
    {
        if (_memDc != IntPtr.Zero)
        {
            SelectObject(_memDc, _oldBitmap);
            DeleteObject(_hBitmap);
            DeleteDC(_memDc);
        }
        _memDc = _hBitmap = _oldBitmap = IntPtr.Zero;
    }

    /// <summary>Windows 강조 색, 없으면 식별 표시와 같은 파랑.</summary>
    private static Color AccentColor()
    {
        try
        {
            if (DwmGetColorizationColor(out uint argb, out _) == 0)
                return Color.FromArgb((int)((argb >> 16) & 0xFF), (int)((argb >> 8) & 0xFF), (int)(argb & 0xFF));
        }
        catch { }
        return Color.FromArgb(30, 136, 229);
    }

    private static double MonitorScale(ScreenRect m)
    {
        try
        {
            var pt = new POINT { X = (m.Left + m.Right) / 2, Y = (m.Top + m.Bottom) / 2 };
            IntPtr mon = MonitorFromPoint(pt, 2);
            if (GetDpiForMonitor(mon, 0, out uint dx, out _) == 0 && dx > 0) return dx / 96.0;
        }
        catch { }
        return 1.0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); FreeBitmap(); }
        base.Dispose(disposing);
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr dc);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("dwmapi.dll")] private static extern int DwmGetColorizationColor(out uint color, out bool opaqueBlend);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint dpiX, out uint dpiY);
}
