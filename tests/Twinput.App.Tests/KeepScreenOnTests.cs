using Twinput.App.Core;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

/// <summary>"연결된 동안 폰 화면 켜짐 유지": 설정 저장·복원(기본 켜짐), 링크에 값 전달, 트레이 메뉴 항목.</summary>
[Collection("UiLanguage")]
public sealed class KeepScreenOnTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-test-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    /// <summary>KeepScreenOn 만 기록하는 링크.</summary>
    private sealed class RecordingLink : IPhoneLink
    {
        public List<bool> Sets = new();
        private bool _on;
        public bool KeepScreenOn { get => _on; set { _on = value; Sets.Add(value); } }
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
    public void DefaultsToOnAndIsSavedAndRestoredWithoutLosingOtherSettings()
    {
        var store = new SettingsStore(SettingsPath);
        Assert.True(store.KeepScreenOn);   // 기본 켜짐
        store.Language = "ko";
        store.KeepScreenOn = false;
        var again = new SettingsStore(SettingsPath);
        Assert.False(again.KeepScreenOn);
        Assert.Equal("ko", again.Language);
        again.KeepScreenOn = true;
        Assert.True(new SettingsStore(SettingsPath).KeepScreenOn);
    }

    [Fact]
    public void ApplyPassesTheSavedValueToTheLink()
    {
        var store = new SettingsStore(SettingsPath);
        var link = new RecordingLink();
        KeepScreenOnOption.Apply(link, store);       // 저장된 값이 없으면 기본값(켜짐)
        Assert.Equal(new[] { true }, link.Sets);
        store.KeepScreenOn = false;
        KeepScreenOnOption.Apply(link, new SettingsStore(SettingsPath));   // 앱을 다시 시작한 것처럼
        Assert.Equal(new[] { true, false }, link.Sets);
    }

    [Fact]
    public void ToggleFlipsTheSettingAndTheLinkTogether()
    {
        var store = new SettingsStore(SettingsPath);
        var link = new RecordingLink { KeepScreenOn = true };
        Assert.False(KeepScreenOnOption.Toggle(link, store));
        Assert.False(link.KeepScreenOn);
        Assert.False(new SettingsStore(SettingsPath).KeepScreenOn);
        Assert.True(KeepScreenOnOption.Toggle(link, store));
        Assert.True(link.KeepScreenOn);
        Assert.True(new SettingsStore(SettingsPath).KeepScreenOn);
    }

    [Fact]
    public async Task FakeLinkRemembersTheValue()
    {
        var fake = new FakePhoneLink(_ => { });
        await fake.StartAsync(default);
        Assert.False(fake.KeepScreenOn);
        KeepScreenOnOption.Apply(fake, new SettingsStore(SettingsPath));
        Assert.True(fake.KeepScreenOn);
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
}
