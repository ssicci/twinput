using Twinput.App.Core;
using Twinput.App.Settings;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

/// <summary>설정 창(WPF, WPF-UI): 열고 닫기, 페이지 이동, 모든 페이지 그리기, 테마, 다시 열어도 상태 유지, 폭에 맞는지.</summary>
[Collection("UiLanguage")]
public sealed class SettingsWindowTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-test-" + Guid.NewGuid().ToString("N"));
    public SettingsWindowTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private FakeSettingsHost NewHost(FakePhoneLink? link = null)
    {
        var host = new FakeSettingsHost(Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json"), link) { Version = "Twinput v9.9.9" };
        return host;
    }

    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(error);
    }

    private static void Pump(int ms = 50)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        Thread.Sleep(ms);
    }

    [Fact]
    public void EveryPageRendersToAnImageWithoutThrowing()
    {
        Sta(() =>
        {
            var host = NewHost();
            host.FakeLink.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false));
            using var vm = new SettingsViewModel(host);
            var window = new SettingsWindow(vm);
            foreach (SettingsPageId page in Enum.GetValues<SettingsPageId>())
            {
                var bmp = window.Render(page);
                Assert.Equal(1040, bmp.PixelWidth);
                Assert.Equal(780, bmp.PixelHeight);
            }
        });
    }

    [Fact]
    public void NavigatingChangesTheShownPageAndTheTitle()
    {
        Sta(() =>
        {
            var old = L.Lang;
            try
            {
                L.SetLanguage(Language.English);
                using var vm = new SettingsViewModel(NewHost());
                var window = new SettingsWindow(vm);
                window.Render(SettingsPageId.Connection);
                Assert.Equal("Connection", vm.SelectedPage.Title);
                window.Navigate(SettingsPageId.General);
                Assert.Equal(SettingsPageId.General, vm.SelectedPageId);
                Assert.Equal("General", vm.SelectedPage.Title);
                L.SetLanguage(Language.Korean);
                Pump();
                Assert.Equal("일반", vm.SelectedPage.Title);   // 언어를 바꾸면 창의 글이 바로 바뀐다
            }
            finally { L.SetLanguage(old); }
        });
    }

    [Fact]
    public void ClosingTheWindowClosesTheOpenPairingAndReopeningKeepsTheState()
    {
        Sta(() =>
        {
            var host = NewHost();
            using var vm = new SettingsViewModel(host);
            var first = new SettingsWindow(vm);
            first.Show();
            Pump();
            vm.Pairing.StartAsync().GetAwaiter().GetResult();
            Assert.True(vm.Pairing.IsActive);
            Assert.True(host.EntryBlocked);
            vm.Navigate(SettingsPageId.Input);

            bool closed = false;
            first.Closed += (_, _) => closed = true;
            first.Close();                              // X 로 닫는다
            Pump();
            Assert.True(closed);
            Assert.False(vm.Pairing.IsActive);          // 열어 둔 페어링은 창과 함께 닫힌다
            Assert.False(host.EntryBlocked);            // 폰 모드 진입 막기도 풀린다

            var second = new SettingsWindow(vm);        // 다시 열어도 같은 뷰모델: 보던 페이지가 이어진다
            second.Show();
            Pump();
            Assert.Equal(SettingsPageId.Input, vm.SelectedPageId);
            second.Close();
        });
    }

    [Fact]
    public void ThemeFollowsTheSystemSettingAndCanBeSwitchedBothWays()
    {
        Sta(() =>
        {
            using var vm = new SettingsViewModel(NewHost());
            var window = new SettingsWindow(vm);
            window.ApplyTheme(dark: true);
            var dark = window.Render(SettingsPageId.General, dark: true);
            window.ApplyTheme(dark: false);
            var light = window.Render(SettingsPageId.General, dark: false);
            Assert.NotNull(dark);
            Assert.NotNull(light);
            // 밝은/어두운 그림은 서로 다르다 (한쪽을 다른 쪽으로 착각하지 않는다)
            Assert.NotEqual(Sample(dark), Sample(light));
        });
    }

    private static uint Sample(System.Windows.Media.Imaging.BitmapSource bmp)
    {
        var px = new byte[4];
        bmp.CopyPixels(new System.Windows.Int32Rect(bmp.PixelWidth - 40, bmp.PixelHeight - 40, 1, 1), px, 4, 0);   // 오른쪽 아래의 배경 한 점
        return BitConverter.ToUInt32(px, 0);
    }

    [Theory]
    [InlineData(780)]    // 최소 폭: 화면 배율 125~200% 노트북(논리 폭 960~1536)에서도 이보다 좁아지지 않는다
    [InlineData(900)]
    [InlineData(1040)]
    public void NoPageNeedsHorizontalScrollingAtNarrowWidths(int width)
    {
        Sta(() =>
        {
            var host = NewHost();
            host.FakeLink.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false));
            host.Settings.UsbLinkEnabled = true;       // USB 전용 카드까지 모두 보이게
            host.Settings.ChoosePhoneModel(PhoneModels.CustomId);
            host.Settings.ChooseCustomSize(1080, 2340);
            using var vm = new SettingsViewModel(host);
            var window = new SettingsWindow(vm);
            foreach (SettingsPageId page in Enum.GetValues<SettingsPageId>())
            {
                window.Render(page, width, 780);
                Assert.True(window.PageScrollableWidth < 1, $"{page} at {width}: horizontal overflow {window.PageScrollableWidth}");
            }
        });
    }
}
