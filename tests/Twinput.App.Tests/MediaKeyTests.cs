using Twinput.App.Core;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

public class MediaKeyTests
{
    private static readonly ScreenRect Mon = new(0, 0, 1920, 1081);
    private readonly StubLink _link = new();
    private readonly ModeController _c;

    public MediaKeyTests() => _c = new ModeController(_link, new StubCursor(), EntryGuard.None) { Slot = new ResolvedSlot(Mon, PhoneSide.Right, 0, 1081) };

    private void EnterPhone() => _c.OnRawMove(5, 0, 1919, 540);
    private bool Key(int vk, bool down) => _c.OnKey(vk, 0, true, down);

    [Theory]
    [InlineData(0xAF, ConsumerUsage.VolumeUp)]
    [InlineData(0xAE, ConsumerUsage.VolumeDown)]
    [InlineData(0xAD, ConsumerUsage.Mute)]
    [InlineData(0xB3, ConsumerUsage.PlayPause)]
    [InlineData(0xB0, ConsumerUsage.NextTrack)]
    [InlineData(0xB1, ConsumerUsage.PreviousTrack)]
    [InlineData(0xB2, ConsumerUsage.Stop)]
    public void PhoneModeSwallowsMediaKeyAndSendsConsumerUsage(int vk, ushort usage)
    {
        EnterPhone();
        _link.Calls.Clear();

        Assert.True(Key(vk, true));
        Assert.True(Key(vk, false));

        Assert.Equal(new[] { $"Consumer {usage:X2},down", $"Consumer {usage:X2},up" }, _link.Calls);   // 키보드 리포트는 없다
    }

    [Fact]
    public void LaptopModePassesMediaKeysThroughAndSendsNothing()
    {
        Assert.False(Key(0xAF, true));
        Assert.False(Key(0xAF, false));
        Assert.Empty(_link.Calls);
    }

    [Fact]
    public void MediaKeyDownInPhoneModeThenReturnToLaptopSwallowsTheKeyUp()
    {
        EnterPhone();
        Key(0xAE, true);
        _c.EmergencyExit();
        _link.Calls.Clear();

        Assert.True(Key(0xAE, false));   // Windows 는 눌림을 모른다
        Assert.DoesNotContain(_link.Calls, s => s.StartsWith("Consumer"));
        Assert.False(Key(0xAE, true));   // 그 뒤의 새 눌림은 평소대로 Windows 로
        Assert.False(Key(0xAE, false));
    }

    [Fact]
    public void MediaKeyDownInLaptopModeThenPhoneModeKeyUpGoesToWindows()
    {
        Key(0xAF, true);
        EnterPhone();
        _link.Calls.Clear();

        Assert.False(Key(0xAF, false));
        Assert.Empty(_link.Calls);
    }

    [Fact]
    public void RepeatOfLaptopHeldMediaKeyInPhoneModeIsSwallowedWithoutSending()
    {
        Key(0xAF, true);
        EnterPhone();
        _link.Calls.Clear();

        Assert.True(Key(0xAF, true));   // 자동 반복
        Assert.Empty(_link.Calls);
        Assert.False(Key(0xAF, false));
    }

    [Fact]
    public void MediaKeyDoesNotEnterKeyboardReportAndOtherKeysStillWork()
    {
        EnterPhone();
        _link.Calls.Clear();
        Key(0xAF, true);
        Assert.True(_c.OnKey(0x41, 0x1E, false, true));
        Assert.Equal(new[] { "Consumer E9,down", "Key 00,04" }, _link.Calls);
        Assert.False(ModeController.IsMediaVk(0x41));
    }
}
