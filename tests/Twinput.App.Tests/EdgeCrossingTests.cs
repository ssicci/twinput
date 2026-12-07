using Twinput.App.Core;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

public class EdgeCrossingTests
{
    private static readonly ScreenRect Mon = new(0, 0, 1920, 1080);

    private static ResolvedSlot Slot(PhoneSide side) =>
        side is PhoneSide.Right or PhoneSide.Left ? new(Mon, side, 200, 900) : new(Mon, side, 300, 1500);

    [Fact]
    public void CrossedRaisedOnEnterLeaveAndEmergencyExit()
    {
        var link = new StubLink();
        var c = new ModeController(link, new StubCursor(), EntryGuard.None) { Slot = Slot(PhoneSide.Right) };
        var events = new List<(ResolvedSlot, InputMode)>();
        c.Crossed += (s, m) => events.Add((s, m));

        c.OnRawMove(5, 0, 1919, 500);
        c.OnExitRequested(0.5);
        c.OnRawMove(5, 0, 1919, 500);
        c.EmergencyExit();
        c.EmergencyExit();   // 폰 모드가 아니면 아무 일도 없다

        Assert.Equal(new[] { InputMode.Phone, InputMode.Laptop, InputMode.Phone, InputMode.Laptop }, events.Select(e => e.Item2));
        Assert.All(events, e => Assert.Equal(Slot(PhoneSide.Right), e.Item1));
    }

    [Fact]
    public void NoCrossedWithoutModeChange()
    {
        var c = new ModeController(new StubLink(), new StubCursor(), EntryGuard.None) { Slot = null };
        int n = 0;
        c.Crossed += (_, _) => n++;
        c.OnRawMove(5, 0, 1919, 500);
        Assert.Equal(0, n);
    }

    [Theory]
    [InlineData(PhoneSide.Right, 1800, 200, 1920, 900)]
    [InlineData(PhoneSide.Left, 0, 200, 120, 900)]
    [InlineData(PhoneSide.Top, 300, 0, 1500, 120)]
    [InlineData(PhoneSide.Bottom, 300, 960, 1500, 1080)]
    public void WindowRectHugsEdgeAndCoversOnlyTheSpan(PhoneSide side, int l, int t, int r, int b)
    {
        // 배율 7.5 로 두께 120 px 을 만들어 경계값을 분명히 본다
        double scale = 120.0 / EdgeCrossing.BaseThickness;
        Assert.Equal(new ScreenRect(l, t, r, b), EdgeCrossing.WindowRect(Slot(side), scale));
    }

    [Fact]
    public void ThicknessScalesWithDpi()
    {
        Assert.Equal(28, EdgeCrossing.Thickness(1.0));
        Assert.Equal(42, EdgeCrossing.Thickness(1.5));
        Assert.Equal(56, EdgeCrossing.Thickness(2.0));
    }

    [Theory]
    [InlineData(PhoneSide.Right, InputMode.Phone, 1, 0)]
    [InlineData(PhoneSide.Right, InputMode.Laptop, -1, 0)]
    [InlineData(PhoneSide.Left, InputMode.Phone, -1, 0)]
    [InlineData(PhoneSide.Left, InputMode.Laptop, 1, 0)]
    [InlineData(PhoneSide.Top, InputMode.Phone, 0, -1)]
    [InlineData(PhoneSide.Top, InputMode.Laptop, 0, 1)]
    [InlineData(PhoneSide.Bottom, InputMode.Phone, 0, 1)]
    [InlineData(PhoneSide.Bottom, InputMode.Laptop, 0, -1)]
    public void ChevronsPointTowardPhoneWhenEnteringAndBackWhenReturning(PhoneSide side, InputMode to, int dx, int dy)
    {
        var dir = EdgeCrossing.Direction(side, to);
        Assert.Equal((dx, dy), dir);
        var dots = EdgeCrossing.ChevronDots((50f, 50f), dir, 1.0);
        Assert.Equal(5, dots.Count);
        // 끝점(중앙 점)이 방향 쪽으로 가장 앞에 있다
        float Along((float X, float Y) p) => p.X * dir.Dx + p.Y * dir.Dy;
        Assert.Equal(dots.Max(Along), Along(dots[2]), 3);
        Assert.True(dots.Count(p => Along(p) < Along(dots[2]) - 0.1f) == 4);
    }

    [Fact]
    public void ChevronsRepeatAlongTheBandInsideTheWindow()
    {
        var s = Slot(PhoneSide.Right);   // 길이 700
        var cs = EdgeCrossing.ChevronCenters(s, 1.0);
        Assert.Equal(10, cs.Count);   // 700 / 64
        Assert.All(cs, c => { Assert.InRange(c.Y, 0, 700); Assert.Equal(14f, c.X); });
        Assert.Equal(64f, cs[1].Y - cs[0].Y, 3);
    }

    [Fact]
    public void AlphaBreathesOverHalfASecond()
    {
        Assert.Equal(0, EdgeCrossing.Alpha(0), 6);
        Assert.Equal(EdgeCrossing.PeakOpacity, EdgeCrossing.Alpha(0.25), 6);
        Assert.Equal(0, EdgeCrossing.Alpha(0.5), 6);
        Assert.Equal(0, EdgeCrossing.Alpha(0.7), 6);
        Assert.True(EdgeCrossing.Alpha(0.04) < EdgeCrossing.Alpha(0.25));   // 빠르게 밝아지고
        Assert.Equal(EdgeCrossing.PeakOpacity, EdgeCrossing.Alpha(0.1), 6);  // 최대 밝기를 유지하다
        Assert.True(EdgeCrossing.Alpha(0.4) < EdgeCrossing.PeakOpacity);     // 사라진다
    }

    [Fact]
    public void SettingDefaultsOnAndPersists()
    {
        string path = Path.Combine(Path.GetTempPath(), "twinput-edge-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new SettingsStore(path);
            Assert.True(s.EdgeCrossingEffect);
            s.EdgeCrossingEffect = false;
            Assert.False(new SettingsStore(path).EdgeCrossingEffect);
        }
        finally { File.Delete(path); }
    }
}
