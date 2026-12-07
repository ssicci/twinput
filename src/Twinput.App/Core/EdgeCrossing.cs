using Twinput.Contracts;

namespace Twinput.App.Core;

/// <summary>경계 전환 표시의 계산 (Win32 없음): 띠의 위치, 화살표 방향과 점 배치, 알파 곡선.</summary>
public static class EdgeCrossing
{
    /// <summary>한 번의 "숨쉬기" 길이.</summary>
    public const double DurationSeconds = 0.5;
    /// <summary>가장 진한 순간의 불투명도.</summary>
    public const double PeakOpacity = 1.0;
    /// <summary>빠르게 밝아지는 시간과, 최대 밝기를 유지하다 사라지기 시작하는 시점 (초).</summary>
    public const double RiseSeconds = 0.08, FallStartSeconds = 0.28;
    /// <summary>100% 배율에서 창 두께 (px).</summary>
    public const int BaseThickness = 28;
    /// <summary>100% 배율에서 화살표 간격 (px).</summary>
    public const int BaseSpacing = 64;
    /// <summary>100% 배율에서 화살표 점 간격과 점 반지름 (px).</summary>
    public const double DotStep = 4.5, DotRadius = 2.3;

    /// <summary>경계 밖(폰 쪽)을 향하는 단위 방향.</summary>
    public static (int Dx, int Dy) Outward(PhoneSide side) => side switch
    {
        PhoneSide.Right => (1, 0),
        PhoneSide.Left => (-1, 0),
        PhoneSide.Top => (0, -1),
        _ => (0, 1),
    };

    /// <summary>화살표 방향: 폰으로 들어갈 때는 경계 밖, 돌아올 때는 PC 안쪽.</summary>
    public static (int Dx, int Dy) Direction(PhoneSide side, InputMode to)
    {
        var o = Outward(side);
        return to == InputMode.Phone ? o : (-o.Dx, -o.Dy);
    }

    public static int Thickness(double scale) => Math.Max(4, (int)Math.Round(BaseThickness * scale));

    /// <summary>오버레이 창의 물리 픽셀 사각형: 모니터 안쪽, 경계에 붙고 폰 자리 구간만 덮는다.</summary>
    public static ScreenRect WindowRect(ResolvedSlot s, double scale)
    {
        int t = Thickness(scale);
        var m = s.Monitor;
        return s.Side switch
        {
            PhoneSide.Right => new ScreenRect(m.Right - t, s.SpanStart, m.Right, s.SpanEnd),
            PhoneSide.Left => new ScreenRect(m.Left, s.SpanStart, m.Left + t, s.SpanEnd),
            PhoneSide.Top => new ScreenRect(s.SpanStart, m.Top, s.SpanEnd, m.Top + t),
            _ => new ScreenRect(s.SpanStart, m.Bottom - t, s.SpanEnd, m.Bottom),
        };
    }

    /// <summary>창 안(좌표 원점은 창 왼쪽 위)에서 화살표 중심들. 띠 방향을 따라 일정 간격으로 놓고 양끝은 비운다.</summary>
    public static IReadOnlyList<(float X, float Y)> ChevronCenters(ResolvedSlot s, double scale)
    {
        var r = WindowRect(s, scale);
        bool vertical = s.Side is PhoneSide.Right or PhoneSide.Left;
        int length = vertical ? r.Height : r.Right - r.Left;
        int thickness = vertical ? r.Right - r.Left : r.Bottom - r.Top;
        float spacing = (float)(BaseSpacing * scale);
        int count = Math.Max(1, (int)(length / spacing));
        float first = (length - (count - 1) * spacing) / 2f;
        var list = new List<(float, float)>(count);
        for (int i = 0; i < count; i++)
        {
            float a = first + i * spacing, c = thickness / 2f;
            list.Add(vertical ? (c, a) : (a, c));
        }
        return list;
    }

    /// <summary>점 5개로 그리는 "›" 모양. 끝점(tip)이 가장 앞(방향 쪽)에 있다.</summary>
    public static IReadOnlyList<(float X, float Y)> ChevronDots((float X, float Y) center, (int Dx, int Dy) dir, double scale)
    {
        float step = (float)(DotStep * scale);
        float px = -dir.Dy, py = dir.Dx;   // 방향에 수직
        var dots = new List<(float, float)>();
        for (int k = 2; k >= -2; k--)
        {
            int back = Math.Abs(k);   // 끝점에서 뒤로 물러난 칸 수
            float tipX = center.X + dir.Dx * step, tipY = center.Y + dir.Dy * step;
            dots.Add((tipX - dir.Dx * back * step + px * k * step, tipY - dir.Dy * back * step + py * k * step));
        }
        return dots;
    }

    /// <summary>
    /// 경과 시간(초)에서 불투명도 0~<see cref="PeakOpacity"/>. 범위 밖이면 0.
    /// 짧은 시간 안에 잘 보이도록 빠르게 밝아져 최대 밝기를 잠시 유지한 뒤 부드럽게 사라진다.
    /// </summary>
    public static double Alpha(double seconds)
    {
        if (seconds <= 0 || seconds >= DurationSeconds) return 0;
        if (seconds < RiseSeconds) return PeakOpacity * Smooth(seconds / RiseSeconds);
        if (seconds <= FallStartSeconds) return PeakOpacity;
        return PeakOpacity * Smooth((DurationSeconds - seconds) / (DurationSeconds - FallStartSeconds));
    }

    private static double Smooth(double x) => x * x * (3 - 2 * x);
}
