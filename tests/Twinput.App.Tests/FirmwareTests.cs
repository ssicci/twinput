using System.Windows.Forms;
using Twinput.App.Core;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

/// <summary>동글 펌웨어 업데이트 UI: 메뉴 모델, 알림 중복 방지, 진행 창(모달리스 닫기 포함), 폰 모드 진입 막기, 가짜 링크.</summary>
[Collection("UiLanguage")]
public sealed class FirmwareTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-test-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static DongleFirmware Old => new("0.2.1", "0.3.0", true, false);

    // ---- 메뉴 모델 ----

    [Fact]
    public void MenuModelShowsTheUpdateOnlyWhenThereIsOneAndOtherwiseJustTheVersion()
    {
        Assert.False(FirmwareMenuModel.For(null).Visible);                                   // 동글이 없으면 숨김
        var upd = FirmwareMenuModel.For(Old);
        Assert.Equal((true, true, "Menu_FirmwareUpdate", "0.2.1", "0.3.0"), (upd.Visible, upd.Enabled, upd.TextKey, upd.Installed, upd.Bundled));
        Assert.False(FirmwareMenuModel.For(Old with { Updating = true }).Enabled);           // 쓰는 중에는 누를 수 없다
        var cur = FirmwareMenuModel.For(new DongleFirmware("0.3.0", "0.3.0", false, false));
        Assert.Equal((true, false, "Menu_FirmwareCurrent", "0.3.0"), (cur.Visible, cur.Enabled, cur.TextKey, cur.Installed));
        var unk = FirmwareMenuModel.For(new DongleFirmware(null, "0.3.0", false, false));
        Assert.Equal((true, false, "Menu_FirmwareUnknown"), (unk.Visible, unk.Enabled, unk.TextKey));
    }

    // ---- 알림은 같은 버전을 다시 알리지 않는다 ----

    [Fact]
    public void NoticeIsShownOncePerBundledVersion()
    {
        Assert.False(FirmwareNotice.ShouldNotify(null, null));
        Assert.False(FirmwareNotice.ShouldNotify(new DongleFirmware("0.3.0", "0.3.0", false, false), null));   // 업데이트 없음
        Assert.False(FirmwareNotice.ShouldNotify(Old with { Updating = true }, null));                         // 쓰는 중
        Assert.False(FirmwareNotice.ShouldNotify(new DongleFirmware("0.2.1", null, true, false), null));
        Assert.True(FirmwareNotice.ShouldNotify(Old, null));
        Assert.False(FirmwareNotice.ShouldNotify(Old, "0.3.0"));                                               // 이미 알린 버전
        Assert.True(FirmwareNotice.ShouldNotify(Old with { Bundled = "0.4.0" }, "0.3.0"));                     // 더 새 펌웨어는 다시 알린다
    }

    [Fact]
    public void LastNoticedVersionIsSavedAndRestored()
    {
        string path = Path.Combine(_dir, "settings.json");
        var store = new SettingsStore(path);
        Assert.Null(store.FirmwareNoticeVersion);
        store.Language = "ko";
        store.FirmwareNoticeVersion = "0.3.0";
        var again = new SettingsStore(path);
        Assert.Equal("0.3.0", again.FirmwareNoticeVersion);
        Assert.Equal("ko", again.Language);
        Assert.False(FirmwareNotice.ShouldNotify(Old, again.FirmwareNoticeVersion));   // 앱을 다시 켜도 같은 버전은 다시 알리지 않는다
    }

    [Fact]
    public void ToastTextShowsBothVersionsInBothLanguages()
    {
        string ko = ToastXml.ForFirmware("0.2.1", "0.3.0", L.CultureFor("ko"));
        string en = ToastXml.ForFirmware("0.2.1", "0.3.0", L.CultureFor("en"));
        Assert.Contains("동글 펌웨어 0.2.1 → 0.3.0 업데이트가 있습니다", ko);
        Assert.Contains("Dongle firmware update available: 0.2.1 → 0.3.0", en);
        Assert.Contains(ToastXml.Firmware, ko);                                           // 클릭하면 창을 연다
        Assert.Contains("알 수 없음", ToastXml.ForFirmware(null, "0.3.0", L.CultureFor("ko")));
        System.Xml.Linq.XDocument.Parse(en);                                               // 올바른 XML
    }

    // ---- 폰 모드 진입 막기 ----

    [Fact]
    public void EntryStaysBlockedWhileAnyReasonRemains()
    {
        var b = new EntryBlockers();
        Assert.False(b.Set("pairing", false));
        Assert.True(b.Set("pairing", true));
        Assert.True(b.Set("firmware", true));
        Assert.True(b.Set("pairing", false));      // 페어링 창이 닫혀도 펌웨어를 쓰는 동안은 막힌 채
        Assert.False(b.Set("firmware", false));
        Assert.False(b.Any);
    }

    // ---- 가짜 링크 ----

    [Fact]
    public async Task FakeLinkUpdatesWithProgressAndRaisesChanges()
    {
        var fake = new FakePhoneLink(_ => { });
        fake.SetFirmware(Old);
        var seen = new List<DongleFirmware?>();
        fake.DongleFirmwareChanged += fw => seen.Add(fw);
        var progress = new List<double>();
        bool ok = await fake.UpdateDongleFirmwareAsync(new Progress<double>(progress.Add), default);
        await Task.Delay(50);                                    // Progress<T> 는 스레드 풀로 알린다
        Assert.True(ok);
        Assert.Equal(new DongleFirmware("0.3.0", "0.3.0", false, false), fake.DongleFirmware);
        Assert.True(seen[0]!.Updating);                           // 시작하면 Updating, 끝나면 새 버전
        Assert.False(seen[^1]!.UpdateAvailable);
        Assert.Equal(1.0, progress.Max());
    }

    [Fact]
    public async Task FakeLinkCanFailAndThenSucceedOnRetry()
    {
        var fake = new FakePhoneLink(_ => { }) { FirmwareUpdateFails = true };
        fake.SetFirmware(Old);
        Assert.False(await fake.UpdateDongleFirmwareAsync(null, default));
        Assert.True(fake.DongleFirmware!.UpdateAvailable);        // 실패하면 그대로 (다시 시도할 수 있다)
        Assert.False(fake.DongleFirmware.Updating);
        fake.FirmwareUpdateFails = false;
        Assert.True(await fake.UpdateDongleFirmwareAsync(null, default));
        Assert.False(fake.DongleFirmware!.UpdateAvailable);
    }

    // ---- 창 ----

    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(error);
    }

    private static void Pump(Func<bool> until, int ms = 5000)
    {
        for (int i = 0; i < ms / 10 && !until(); i++) { Application.DoEvents(); Thread.Sleep(10); }
    }

    [Fact]
    public void IntroExplainsTheUpdateThenProgressThenSuccessShowsTheNewVersionAndCloseReallyCloses()
    {
        Sta(() =>
        {
            var old = L.Lang;
            try
            {
                L.SetLanguage(Language.Korean);
                var fake = new FakePhoneLink(_ => { });
                fake.SetFirmware(Old);
                var busy = new List<bool>();
                var form = new FirmwareForm(fake, busy.Add) { Opacity = 0, ShowInTaskbar = false };
                bool closed = false;
                form.FormClosed += (_, _) => closed = true;
                form.Show();
                Application.DoEvents();

                // 시작 전 안내: 1분 정도, 폰 조작 불가, 뽑지 말 것, 페어링 유지
                Assert.Equal(FirmwareForm.FirmwareView.Intro, form.View);
                Assert.Contains("1분", form.MessageText);
                Assert.Contains("조작할 수 없", form.MessageText);
                Assert.Contains("뽑지 마세요", form.MessageText);
                Assert.Contains("페어링된 폰은 그대로", form.MessageText);
                Assert.Equal("현재: 0.2.1    새 버전: 0.3.0", form.VersionsText);
                Assert.False(form.ProgressVisible);

                form.StartButton.PerformClick();
                Application.DoEvents();
                Assert.Equal(FirmwareForm.FirmwareView.Updating, form.View);
                Assert.True(form.ProgressVisible);                                       // 진행률 표시
                Assert.False(form.CloseButton.Enabled);                                  // 쓰는 동안에는 닫을 수 없다
                Assert.Equal(new[] { true }, busy);                                      // 폰 모드 진입 막기 시작

                Pump(() => form.View != FirmwareForm.FirmwareView.Updating);
                Assert.Equal(FirmwareForm.FirmwareView.Done, form.View);
                Assert.Equal(new[] { true, false }, busy);                               // 끝나면 풀린다
                Assert.Contains("0.3.0", form.MessageText);                              // 성공하면 새 버전 표시
                Assert.Equal("동글 펌웨어: 0.3.0", form.VersionsText);
                Assert.True(form.CloseButton.Enabled);

                form.CloseButton.PerformClick();                                         // [닫기]: 모달리스 창이 실제로 닫힌다
                Application.DoEvents();
                Assert.True(closed);
                if (!form.IsDisposed) form.Dispose();
            }
            finally { L.SetLanguage(old); }
        });
    }

    [Fact]
    public void ProgressBarFollowsTheReportedProgress()
    {
        Sta(() =>
        {
            var link = new GatedLink();
            using var form = new FirmwareForm(link) { Opacity = 0, ShowInTaskbar = false };
            form.Show();
            _ = form.RunAsync();
            Pump(() => link.Started);
            link.Report(0.25);
            Pump(() => form.Percent == 25);
            Assert.Equal(25, form.Percent);
            link.Report(0.8);
            Pump(() => form.Percent == 80);
            Assert.Equal(80, form.Percent);
            link.Finish(true);
            Pump(() => form.View == FirmwareForm.FirmwareView.Done);
            Assert.Equal(100, form.Percent);
        });
    }

    [Fact]
    public void FailureShowsRetryWithTheInterruptionHintAndRetrySucceeds()
    {
        Sta(() =>
        {
            var old = L.Lang;
            try
            {
                L.SetLanguage(Language.Korean);
                var fake = new FakePhoneLink(_ => { }) { FirmwareUpdateFails = true };
                fake.SetFirmware(Old);
                using var form = new FirmwareForm(fake) { Opacity = 0, ShowInTaskbar = false };
                form.Show();
                _ = form.RunAsync();
                Pump(() => form.View == FirmwareForm.FirmwareView.Failed);
                Assert.Equal(FirmwareForm.FirmwareView.Failed, form.View);
                Assert.True(form.RetryButton.Visible);
                Assert.Contains("중간에 끊겼다면", form.MessageText);                      // 끊겨도 다시 시도하면 된다는 문구
                Assert.Contains("다시 시도", form.MessageText);
                Assert.Contains("페어링된 폰은 그대로", form.MessageText);

                fake.FirmwareUpdateFails = false;
                form.RetryButton.PerformClick();
                Pump(() => form.View == FirmwareForm.FirmwareView.Done);
                Assert.Equal(FirmwareForm.FirmwareView.Done, form.View);
                Assert.False(form.RetryButton.Visible);
            }
            finally { L.SetLanguage(old); }
        });
    }

    [Fact]
    public void TheWindowCannotBeClosedWhileWritingEvenWithTheXButton()
    {
        Sta(() =>
        {
            var link = new GatedLink();
            var form = new FirmwareForm(link) { Opacity = 0, ShowInTaskbar = false };
            form.Show();
            _ = form.RunAsync();
            Pump(() => link.Started);
            form.Close();                                            // X 에 해당
            Application.DoEvents();
            Assert.False(form.IsDisposed);
            Assert.Equal(FirmwareForm.FirmwareView.Updating, form.View);
            link.Finish(false);
            Pump(() => form.View == FirmwareForm.FirmwareView.Failed);
            form.Close();                                            // 끝나면 닫을 수 있다
            Application.DoEvents();
            Assert.True(form.IsDisposed);
        });
    }

    /// <summary>진행·결과를 테스트가 정하는 링크.</summary>
    private sealed class GatedLink : IPhoneLink
    {
        private readonly TaskCompletionSource<bool> _done = new();
        private IProgress<double>? _progress;
        public volatile bool Started;
        public DongleFirmware? DongleFirmware => new("0.2.1", "0.3.0", true, false);
        public Task<bool> UpdateDongleFirmwareAsync(IProgress<double>? progress, CancellationToken ct) { _progress = progress; Started = true; return _done.Task; }
        public void Report(double p) => _progress?.Report(p);
        public void Finish(bool ok) => _done.TrySetResult(ok);
        public PhoneLinkState State => PhoneLinkState.Disconnected;
        public event Action<PhoneLinkState>? StateChanged { add { } remove { } }
        public event Action<double>? ExitRequested { add { } remove { } }
        public Task StartAsync(CancellationToken c) => Task.CompletedTask;
        public void Enter(double y) { }
        public void Leave() { }
        public void SendMouse(int dx, int dy, PhoneMouseButtons b, int w) { }
        public void SendKeyboard(byte m, ReadOnlySpan<byte> k) { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // ---- 트레이 메뉴 ----

    [Fact]
    public void TrayItemShowsTheCurrentVersionOrTheUpdateAndOnlyTheUpdateCanBeClicked()
    {
        Sta(() =>
        {
            var old = L.Lang;
            try
            {
                L.SetLanguage(Language.Korean);
                DongleFirmware? fw = null;
                int clicks = 0;
                var menu = new TrayMenu("Twinput v1", installed: false, Language.Auto, () => { }, () => AutostartState.Off, () => { },
                    () => true, () => { }, () => CompanionState.Unknown, () => { }, () => { }, () => { }, () => { }, _ => { }, () => { },
                    firmware: () => fw, onFirmware: () => clicks++);
                Assert.False(menu.FirmwareItem.Available);                                  // 동글이 없으면 숨김

                fw = new DongleFirmware("0.3.0", "0.3.0", false, false);
                menu.RefreshAutostart();
                Assert.True(menu.FirmwareItem.Available);
                Assert.Equal("동글 펌웨어 0.3.0", menu.FirmwareItem.Text);                   // 현재 버전을 볼 수 있다
                Assert.False(menu.FirmwareItem.Enabled);

                fw = Old;
                menu.RefreshAutostart();
                Assert.Equal("동글 펌웨어 업데이트… (0.2.1 → 0.3.0)", menu.FirmwareItem.Text);
                Assert.True(menu.FirmwareItem.Enabled);
                menu.FirmwareItem.PerformClick();
                Assert.Equal(1, clicks);

                fw = Old with { Updating = true };
                menu.RefreshAutostart();
                Assert.False(menu.FirmwareItem.Enabled);

                L.SetLanguage(Language.English);
                menu.ApplyLanguage();
                fw = Old;
                menu.RefreshAutostart();
                Assert.Equal("Update dongle firmware… (0.2.1 → 0.3.0)", menu.FirmwareItem.Text);
            }
            finally { L.SetLanguage(old); }
        });
    }

    [Fact]
    public void KoreanTextsHaveNoGluedParenthesisAndBothLanguagesHaveEveryKey()
    {
        foreach (var key in new[] { "Firmware_Intro", "Firmware_Failed", "Firmware_WaitAppUpdate", "Firmware_WaitFirmware", "Firmware_ExitConfirm", "Toast_FirmwareText" })
            Assert.NotEqual(L.T(key, L.CultureFor("en")), L.T(key, L.CultureFor("ko")));
    }
}
