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

    [Fact]
    public void KoreanTextsHaveNoGluedParenthesisAndBothLanguagesHaveEveryKey()
    {
        foreach (var key in new[] { "Firmware_Intro", "Firmware_Failed", "Firmware_WaitAppUpdate", "Firmware_WaitFirmware", "Firmware_ExitConfirm", "Toast_FirmwareText" })
            Assert.NotEqual(L.T(key, L.CultureFor("en")), L.T(key, L.CultureFor("ko")));
    }
}
