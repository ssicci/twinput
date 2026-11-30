using System.Windows.Forms;
using Twinput.App.Core;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

/// <summary>폰 기종 표, 선택 저장·복원, 링크에 ChosenScreenSize 전달, 직접 입력 창.</summary>
[Collection("UiLanguage")]
public sealed class PhoneModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-test-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_dir, "settings.json");
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private sealed class RecordingLink : IPhoneLink
    {
        public List<(int Width, int Height)?> Sets = new();
        private (int Width, int Height)? _v;
        public (int Width, int Height)? ChosenScreenSize { get => _v; set { _v = value; Sets.Add(value); } }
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

    // ---- 표 ----

    [Fact]
    public void TableHasTheOfficialSizesOfTheMainModelsAndUniqueIds()
    {
        Assert.Equal(PhoneModels.All.Count, PhoneModels.All.Select(m => m.Id).Distinct().Count());
        // 삼성 공식 사양 (세로로 든 기준 너비×높이)
        Assert.Equal((1968, 2184), Size("z-fold7-unfolded"));   // Z Fold7 메인 8.0" 2184×1968
        Assert.Equal((1080, 2520), Size("z-fold7-folded"));     // Z Fold7 커버 6.5" 2520×1080
        Assert.Equal((1080, 2520), Size("z-flip7-main"));       // Z Flip7 메인 6.9" 2520×1080
        Assert.Equal((948, 1048), Size("z-flip7-cover"));       // Z Flip7 커버 4.1" 1048×948
        Assert.Equal((1080, 2640), Size("z-flip7fe-main"));     // Z Flip7 FE 메인 6.7" 2640×1080
        Assert.Equal((1080, 2340), Size("s25"));                // S25 6.2" 2340×1080
        Assert.Equal((1440, 3120), Size("s25plus-ultra-qhd"));  // S25+ / Ultra 3120×1440
        Assert.All(PhoneModels.All, m => Assert.True(PhoneModels.IsValidSize(m.Width, m.Height), m.Id));
    }

    private static (int, int) Size(string id) { var m = PhoneModels.Find(id)!; return (m.Width, m.Height); }

    [Fact]
    public void LabelsAreReadableInBothLanguages()
    {
        var fold = PhoneModels.Find("z-fold7-unfolded")!;
        Assert.Equal("Galaxy Z Fold7, unfolded (1968×2184)", fold.Label(L.CultureFor("en")));
        Assert.Equal("Galaxy Z Fold7, 펼침 (1968×2184)", fold.Label(L.CultureFor("ko")));
        Assert.Equal("Galaxy S25 (1080×2340)", PhoneModels.Find("s25")!.Label(L.CultureFor("en")));
    }

    [Theory]
    [InlineData(1080, 2340, true)]
    [InlineData(300, 300, true)]
    [InlineData(5000, 5000, true)]
    [InlineData(299, 2340, false)]
    [InlineData(1080, 5001, false)]
    [InlineData(0, 0, false)]
    [InlineData(-1080, 2340, false)]
    public void SizeRange(int w, int h, bool valid) => Assert.Equal(valid, PhoneModels.IsValidSize(w, h));

    // ---- 설정 ----

    [Fact]
    public void NoChoiceMeansNoSizeAndTheChoiceIsSavedAndRestored()
    {
        var store = new SettingsStore(SettingsPath);
        Assert.Null(store.PhoneModelId);
        Assert.Null(store.ChosenScreenSize);
        store.Language = "ko";
        store.ChoosePhoneModel("z-fold7-folded");
        var again = new SettingsStore(SettingsPath);
        Assert.Equal("z-fold7-folded", again.PhoneModelId);
        Assert.Equal((1080, 2520), again.ChosenScreenSize);
        Assert.Equal("ko", again.Language);                      // 다른 설정은 그대로
        again.ChoosePhoneModel(null);
        Assert.Null(new SettingsStore(SettingsPath).ChosenScreenSize);
    }

    [Fact]
    public void UnknownModelIdOrBrokenCustomValuesGiveNoSize()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, "{\"PhoneModel\":\"galaxy-from-the-future\"}");
        Assert.Null(new SettingsStore(SettingsPath).ChosenScreenSize);
        File.WriteAllText(SettingsPath, "{\"PhoneModel\":\"custom\",\"CustomWidth\":10,\"CustomHeight\":99999}");
        Assert.Null(new SettingsStore(SettingsPath).ChosenScreenSize);
        File.WriteAllText(SettingsPath, "{\"PhoneModel\":\"custom\"}");
        Assert.Null(new SettingsStore(SettingsPath).ChosenScreenSize);
    }

    [Fact]
    public void CustomSizeIsSavedChosenAndKeptWhenSwitchingModels()
    {
        var store = new SettingsStore(SettingsPath);
        Assert.False(store.ChooseCustomSize(100, 2000));         // 범위 밖은 저장하지 않는다
        Assert.Null(store.PhoneModelId);
        Assert.True(store.ChooseCustomSize(1200, 2600));
        var again = new SettingsStore(SettingsPath);
        Assert.Equal((PhoneModels.CustomId, (1200, 2600)), (again.PhoneModelId, again.ChosenScreenSize!.Value));
        again.ChoosePhoneModel("s25");
        Assert.Equal((1080, 2340), new SettingsStore(SettingsPath).ChosenScreenSize);
        Assert.Equal((1200, 2600), new SettingsStore(SettingsPath).CustomScreenSize);   // 직접 입력한 값은 남는다
        new SettingsStore(SettingsPath).ChoosePhoneModel(PhoneModels.CustomId);
        Assert.Equal((1200, 2600), new SettingsStore(SettingsPath).ChosenScreenSize);
    }

    // ---- 링크에 전달 ----

    [Fact]
    public void StartupAndChoicesReachTheLink()
    {
        var store = new SettingsStore(SettingsPath);
        var link = new RecordingLink();
        ScreenSizeOption.Apply(link, store);                      // 시작할 때 (고르지 않음 = null)
        Assert.Equal(new (int, int)?[] { null }, link.Sets);

        ScreenSizeOption.Choose(link, store, "z-fold7-unfolded");
        Assert.Equal((1968, 2184), link.ChosenScreenSize);
        Assert.True(ScreenSizeOption.ChooseCustom(link, store, 1000, 2200));
        Assert.Equal((1000, 2200), link.ChosenScreenSize);
        Assert.False(ScreenSizeOption.ChooseCustom(link, store, 50, 2200));
        Assert.Equal((1000, 2200), link.ChosenScreenSize);        // 범위 밖은 아무것도 바꾸지 않는다
        ScreenSizeOption.Choose(link, store, null);
        Assert.Null(link.ChosenScreenSize);

        // 앱을 다시 시작한 것처럼: 저장된 선택이 시작할 때 들어간다
        ScreenSizeOption.Choose(link, store, "s25");
        var restarted = new RecordingLink();
        ScreenSizeOption.Apply(restarted, new SettingsStore(SettingsPath));
        Assert.Equal((1080, 2340), restarted.ChosenScreenSize);
    }

    [Fact]
    public void FakeLinkRemembersTheChosenSize()
    {
        var fake = new FakePhoneLink(_ => { });
        Assert.Null(fake.ChosenScreenSize);
        ScreenSizeOption.Choose(fake, new SettingsStore(SettingsPath), "s25");
        Assert.Equal((1080, 2340), fake.ChosenScreenSize);
    }

    // ---- 직접 입력 창 (모달리스) ----

    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SaveAndCancelReallyCloseTheModelessWindow(bool save)
    {
        Sta(() =>
        {
            var form = new CustomSizeForm((1200, 2600)) { Opacity = 0, ShowInTaskbar = false };
            bool closed = false;
            form.FormClosed += (_, _) => closed = true;
            form.Show();
            Application.DoEvents();
            Assert.Equal((1200, 2600), ((int)form.WidthBox.Value, (int)form.HeightBox.Value));
            form.WidthBox.Value = 1300;
            (save ? form.SaveButton : form.CancelButton_).PerformClick();
            Application.DoEvents();
            Assert.True(closed);
            if (save) Assert.Equal((1300, 2600), form.Result);
            else Assert.Null(form.Result);
            if (!form.IsDisposed) form.Dispose();
        });
    }

    [Fact]
    public void WindowStartsWithADefaultWhenThereIsNoCurrentValueAndFollowsTheLanguage()
    {
        Sta(() =>
        {
            var old = L.Lang;
            try
            {
                L.SetLanguage(Language.Korean);
                using var form = new CustomSizeForm(null) { Opacity = 0, ShowInTaskbar = false };
                Assert.Equal((1080, 2340), ((int)form.WidthBox.Value, (int)form.HeightBox.Value));
                Assert.Equal("폰 화면 크기 직접 입력", form.Text);
                L.SetLanguage(Language.English);
                form.ApplyLanguage();
                Assert.Equal("Custom screen size", form.Text);
            }
            finally { L.SetLanguage(old); }
        });
    }
}
