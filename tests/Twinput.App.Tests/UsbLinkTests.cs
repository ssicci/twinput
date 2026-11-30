using Twinput.App.Core;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

/// <summary>"USB 케이블 연결 사용" 고급 옵션: 새 설치는 꺼짐·기존 설치는 켜짐 이전, 링크 전달, 메뉴(USB 전용 항목 숨김), NoDongle 안내.</summary>
[Collection("UiLanguage")]
public sealed class UsbLinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-test-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private sealed class RecordingLink : IPhoneLink
    {
        public List<bool> Sets = new();
        private bool _on = true;
        public bool UsbLinkEnabled { get => _on; set { _on = value; Sets.Add(value); } }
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

    // ---- 설정: 새 설치 / 기존 설치 ----

    [Fact]
    public void NewInstallDefaultsToOff()
    {
        var store = new SettingsStore(SettingsPath);
        Assert.False(store.UsbLinkEnabled);                // 값이 없으면 꺼짐
        Assert.False(store.EnsureUsbLinkDefault());        // settings.json 이 없었다 = 새 설치
        Assert.False(new SettingsStore(SettingsPath).UsbLinkEnabled);
        Assert.Contains("UsbLinkEnabled", File.ReadAllText(SettingsPath));   // 저장되어 다음부터는 "처음"이 아니다
    }

    [Fact]
    public void ExistingInstallWithoutTheKeyIsKeptOnOnce()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, "{\"Language\":\"ko\",\"DisableUsbDebuggingOnExit\":true}");   // 이 기능 이전의 settings.json
        Assert.True(new SettingsStore(SettingsPath).EnsureUsbLinkDefault());
        var again = new SettingsStore(SettingsPath);
        Assert.True(again.UsbLinkEnabled);
        Assert.Equal("ko", again.Language);                // 다른 설정은 그대로
        // 사용자가 끄면 다시 켜지지 않는다 (한 번만 이전)
        again.UsbLinkEnabled = false;
        Assert.False(new SettingsStore(SettingsPath).EnsureUsbLinkDefault());
        Assert.False(new SettingsStore(SettingsPath).UsbLinkEnabled);
    }

    [Fact]
    public void ASavedChoiceIsNeverOverwrittenByTheDefaultRule()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SettingsPath, "{\"UsbLinkEnabled\":false,\"Language\":\"en\"}");
        Assert.False(new SettingsStore(SettingsPath).EnsureUsbLinkDefault());
        File.WriteAllText(SettingsPath, "{\"UsbLinkEnabled\":true}");
        Assert.True(new SettingsStore(SettingsPath).EnsureUsbLinkDefault());
    }

    [Fact]
    public void NewInstallThatWroteOtherSettingsFirstStillCountsAsNewIfTheRuleRunsFirst()
    {
        // 앱은 다른 설정을 쓰기 전에 규칙을 먼저 부른다 (TrayApp 생성자 맨 앞). 그 순서를 보장하는 시나리오.
        var store = new SettingsStore(SettingsPath);
        store.EnsureUsbLinkDefault();
        store.Language = "ko";                             // 이후에 다른 설정을 써도
        Assert.False(new SettingsStore(SettingsPath).UsbLinkEnabled);
    }

    // ---- 링크 전달 ----

    [Fact]
    public void ApplyAndSetPassTheValueToTheLink()
    {
        var store = new SettingsStore(SettingsPath);
        var link = new RecordingLink();
        UsbLinkOption.Apply(link, store);                  // 시작할 때 (기본 꺼짐)
        Assert.Equal(new[] { false }, link.Sets);
        UsbLinkOption.Set(link, store, true);              // 설정이 바뀔 때
        Assert.Equal(new[] { false, true }, link.Sets);
        Assert.True(new SettingsStore(SettingsPath).UsbLinkEnabled);
        UsbLinkOption.Apply(link, new SettingsStore(SettingsPath));   // 다시 시작
        Assert.Equal(new[] { false, true, true }, link.Sets);
        UsbLinkOption.Set(link, store, false);
        Assert.False(new SettingsStore(SettingsPath).UsbLinkEnabled);
        Assert.False(link.UsbLinkEnabled);
    }

    [Fact]
    public async Task FakeLinkRemembersTheValue()
    {
        var fake = new FakePhoneLink(_ => { });
        await fake.StartAsync(default);
        Assert.True(fake.UsbLinkEnabled);
        UsbLinkOption.Set(fake, new SettingsStore(SettingsPath), false);
        Assert.False(fake.UsbLinkEnabled);
    }

    // ---- 트레이 메뉴 ----

    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(error);
    }

    [Fact]
    public void UsbOnlyItemsAreHiddenWhileUsbIsOffAndShownWhenItIsOn()
    {
        Sta(() =>
        {
            var old = L.Lang;
            try
            {
                bool usb = false;
                int toggles = 0;
                L.SetLanguage(Language.Korean);
                var menu = new TrayMenu("Twinput v1", installed: false, Language.Auto, () => { }, () => AutostartState.Off, () => { },
                    () => true, () => { }, () => CompanionState.NotInstalled, () => { }, () => { }, () => { }, () => { }, _ => { }, () => { },
                    onPhoneSlot: () => { }, keepScreenOn: () => true, onToggleKeepScreenOn: () => { },
                    usbLinkEnabled: () => usb, onToggleUsbLink: () => { toggles++; usb = !usb; });

                Assert.Equal("USB 케이블 연결 사용 (USB 디버깅 필요)", menu.UsbLinkItem.Text);
                Assert.Contains("동글", menu.UsbLinkItem.ToolTipText);
                Assert.False(menu.UsbLinkItem.Checked);
                Assert.True(menu.UsbLinkItem.Available);          // 켜는 항목은 항상 보인다
                Assert.False(menu.KeepScreenOnItem.Available);    // USB 전용 항목은 숨김
                Assert.False(menu.DisableDebuggingItem.Available);
                Assert.False(menu.CompanionItem.Available);

                menu.UsbLinkItem.PerformClick();
                Assert.Equal(1, toggles);
                menu.RefreshAutostart();
                Assert.True(menu.UsbLinkItem.Checked);
                Assert.True(menu.KeepScreenOnItem.Available);
                Assert.True(menu.DisableDebuggingItem.Available);
                Assert.True(menu.CompanionItem.Available);        // 도우미 앱 항목은 USB 가 켜져 있고 설치할 수 있을 때

                L.SetLanguage(Language.English);
                menu.ApplyLanguage();
                Assert.Equal("Use USB cable connection (needs USB debugging)", menu.UsbLinkItem.Text);
                Assert.Contains("banking", menu.UsbLinkItem.ToolTipText);
            }
            finally { L.SetLanguage(old); }
        });
    }

    [Fact]
    public void ConfirmationTextWarnsAboutDebuggingAndBankingAppsInBothLanguages()
    {
        var en = L.T("Usb_Confirm", L.CultureFor("en"));
        var ko = L.T("Usb_Confirm", L.CultureFor("ko"));
        Assert.Contains("USB debugging", en);
        Assert.Contains("banking", en);
        Assert.Contains("USB 디버깅", ko);
        Assert.Contains("은행", ko);
    }

    // ---- NoDongle 안내 ----

    [Theory]
    [InlineData("en", "dongle")]
    [InlineData("ko", "동글")]
    public void NoDongleGuidanceIsAboutPluggingInTheDongleNotAboutUsbDebugging(string lang, string word)
    {
        var culture = L.CultureFor(lang);
        var g = GuidanceTable.For(PhoneLinkProblem.NoDongle, culture)!;
        Assert.NotNull(g);
        string all = g.ShortCause + " " + g.Cause + " " + string.Join(" ", g.Steps);
        Assert.Contains(word, all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("debugging", all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("디버깅", all);
        Assert.True(g.Steps.Length >= 2);
    }

    // ---- DongleNotConnected: USB 연결 설정에 따라 마지막 단계가 달라진다 ----

    [Theory]
    [InlineData("en", "USB cable", "Use USB cable connection")]
    [InlineData("ko", "USB 케이블", "USB 케이블 연결 사용")]
    public void DongleNotConnectedStepsDependOnTheUsbLinkSetting(string lang, string cable, string settingName)
    {
        var c = L.CultureFor(lang);
        var on = GuidanceTable.For(PhoneLinkProblem.DongleNotConnected, c, usbLinkEnabled: true)!;
        var off = GuidanceTable.For(PhoneLinkProblem.DongleNotConnected, c, usbLinkEnabled: false)!;
        var dflt = GuidanceTable.For(PhoneLinkProblem.DongleNotConnected, c)!;

        // 켜져 있을 때(와 기본)는 지금 문구 그대로: 마지막 단계가 USB 케이블로 연결하라는 것
        Assert.Equal(on.Steps, dflt.Steps);
        Assert.Contains(cable, on.Steps[^1]);
        Assert.DoesNotContain(settingName, on.Steps[^1]);

        // 꺼져 있을 때: 동글 해결 단계가 먼저(그대로), 마지막은 고급 설정에서 켠 뒤 케이블로 연결
        Assert.Equal(on.Steps.Length, off.Steps.Length);
        Assert.Equal(on.Steps[..^1], off.Steps[..^1]);
        Assert.Contains(settingName, off.Steps[^1]);
        Assert.NotEqual(on.Steps[^1], off.Steps[^1]);
        // USB 디버깅은 기본 해결책으로 내세우지 않는다: 동글 단계(앞의 단계)에는 나오지 않고, 마지막 고급 단계에서만 덧붙인다
        Assert.All(off.Steps[..^1], st => Assert.DoesNotContain("debugging", st, StringComparison.OrdinalIgnoreCase));
        Assert.All(off.Steps[..^1], st => Assert.DoesNotContain("디버깅", st));
        Assert.Equal(on.Cause, off.Cause);
        Assert.Equal(on.ShortCause, off.ShortCause);
    }

    [Fact]
    public void OtherProblemsAreNotAffectedByTheUsbLinkSetting()
    {
        foreach (var p in Enum.GetValues<PhoneLinkProblem>().Where(p => p is not (PhoneLinkProblem.None or PhoneLinkProblem.DongleNotConnected)))
            Assert.Equal(GuidanceTable.For(p)!.Steps, GuidanceTable.For(p, usbLinkEnabled: false)!.Steps);
    }

    [Fact]
    public void KoreanTextsHaveASpaceBeforeAParenthesis()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
        string resx = File.ReadAllText(Path.Combine(d!.FullName, "src", "Twinput.App", "Resources", "Strings.ko.resx"));
        var bad = System.Text.RegularExpressions.Regex.Matches(resx, @"[가-힣]\([^)]*\)").Select(m => m.Value).ToList();
        Assert.True(bad.Count == 0, "붙여 쓴 괄호: " + string.Join(" / ", bad));
    }
}
