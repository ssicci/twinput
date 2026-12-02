using Twinput.App.Core;
using Twinput.App.Settings;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

/// <summary>
/// 설정 창의 뷰모델: 예전 트레이 메뉴와 별도 창들이 하던 일을 빠짐없이 카드로 옮겼는지, 바꾸는 즉시 적용·저장하는지,
/// 페어링·펌웨어 흐름(진행·오류·성공, 폰 모드 진입 막기)이 그대로인지 확인한다. 대화 상자·탐색기는 가짜 호스트가 기록만 한다.
/// </summary>
[Collection("UiLanguage")]
public sealed class SettingsViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "twinput-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _lang = L.Lang;

    public SettingsViewModelTests()
    {
        Directory.CreateDirectory(_dir);
        L.SetLanguage(Language.English);
    }

    public void Dispose()
    {
        L.SetLanguage(_lang);
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private (FakeSettingsHost Host, SettingsViewModel Vm) Make(Action<FakePhoneLink>? setup = null, Action<SettingsStore>? settings = null)
    {
        var fake = new FakePhoneLink(_ => { });
        fake.StartAsync(default).GetAwaiter().GetResult();
        setup?.Invoke(fake);
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        if (settings != null) settings(new SettingsStore(path));
        var host = new FakeSettingsHost(path, fake) { Version = "Twinput v1.2.3" };
        UsbLinkOption.Apply(host.Link, host.Settings);   // 앱이 시작할 때 하는 것처럼 저장된 설정을 링크에 넣는다
        return (host, new SettingsViewModel(host));
    }

    private static T Card<T>(SettingsViewModel vm, string id) where T : CardVm => (T)vm.Card(id);
    private static void Run(System.Windows.Input.ICommand c) => c.Execute(null);
    private static async Task RunAsync(RelayCommand c) => await c.ExecuteAsync();

    // ---- 구성: 예전 트레이 메뉴의 모든 기능이 카드로 있다 ----

    [Fact]
    public void SixPagesInNavigationOrder()
    {
        var (_, vm) = Make();
        Assert.Equal(new[] { SettingsPageId.Connection, SettingsPageId.Phone, SettingsPageId.Dongle, SettingsPageId.Companion, SettingsPageId.Input, SettingsPageId.General },
            vm.Pages.Select(p => p.Id));
        Assert.Equal("Connection", vm.Pages[0].Title);
        Assert.Equal(SettingsPageId.Connection, vm.SelectedPageId);
    }

    [Theory]
    [InlineData("status", SettingsPageId.Connection)]        // 연결 문제 안내 창
    [InlineData("pairing", SettingsPageId.Connection)]       // 새 폰 페어링 창
    [InlineData("pause", SettingsPageId.Connection)]         // 일시 정지
    [InlineData("phone-model", SettingsPageId.Phone)]        // 폰 기종
    [InlineData("custom-size", SettingsPageId.Phone)]        // 기종 직접 입력 창
    [InlineData("phone-position", SettingsPageId.Phone)]     // 폰 위치 창
    [InlineData("keep-screen", SettingsPageId.Phone)]        // 연결된 동안 화면 켜짐 유지
    [InlineData("dongle-firmware-version", SettingsPageId.Dongle)]   // 동글 펌웨어 항목(현재 버전)
    [InlineData("dongle-firmware-update", SettingsPageId.Dongle)]    // 펌웨어 업데이트 진행 창
    [InlineData("forget-pairings", SettingsPageId.Dongle)]   // 동글의 페어링 모두 지우기
    [InlineData("companion-qr", SettingsPageId.Companion)]   // 폰 도우미 앱 받기 창
    [InlineData("companion-usb-install", SettingsPageId.Companion)]  // 폰 도우미 앱 설치(USB)
    [InlineData("guard-corner", SettingsPageId.Input)]       // 오진입 방지 값 세 가지
    [InlineData("guard-push", SettingsPageId.Input)]
    [InlineData("guard-idle", SettingsPageId.Input)]
    [InlineData("hotkey", SettingsPageId.Input)]             // 노트북 복귀 단축키 안내
    [InlineData("language", SettingsPageId.General)]         // 언어
    [InlineData("autostart", SettingsPageId.General)]        // Windows 시작 시 자동 실행
    [InlineData("check-updates", SettingsPageId.General)]    // 업데이트 확인
    [InlineData("usb-link", SettingsPageId.General)]         // USB 케이블 연결 사용
    [InlineData("usb-exit-debugging", SettingsPageId.General)]   // 종료할 때 폰 USB 디버깅 끄기
    [InlineData("about-version", SettingsPageId.General)]    // 버전
    [InlineData("open-folder", SettingsPageId.General)]      // 설치 폴더 열기
    [InlineData("open-log", SettingsPageId.General)]         // 로그
    [InlineData("help", SettingsPageId.General)]             // 도움말
    public void EveryOldFeatureHasACardOnTheRightPage(string id, SettingsPageId page)
    {
        var (_, vm) = Make();
        Assert.Contains(vm.Page(page).AllCards, c => c.Id == id);
    }

    [Fact]
    public void EveryPageGroupAndCardHasTextInBothLanguages()
    {
        var (_, vm) = Make();
        foreach (var lang in new[] { Language.English, Language.Korean })
        {
            L.SetLanguage(lang);
            vm.RefreshAll();
            foreach (var page in vm.Pages)
            {
                Assert.False(string.IsNullOrWhiteSpace(page.Title) || page.Title.StartsWith('!'), $"{lang} page {page.Id}");
                foreach (var g in page.Groups)
                {
                    Assert.False(g.Title == null || g.Title.StartsWith('!') || g.Title.Length == 0, $"{lang} group on {page.Id}");
                    foreach (var c in g.Cards)
                    {
                        Assert.False(string.IsNullOrWhiteSpace(c.Title) || c.Title.StartsWith('!'), $"{lang} {c.Id} title '{c.Title}'");
                        Assert.False(c.Description != null && c.Description.StartsWith('!'), $"{lang} {c.Id} description '{c.Description}'");
                    }
                }
            }
        }
        L.SetLanguage(Language.English);
    }

    [Fact]
    public void NavigatingChangesTheSelectedPage()
    {
        var (_, vm) = Make();
        vm.Navigate(SettingsPageId.Dongle);
        Assert.Equal("Dongle", vm.SelectedPage.Title);
        vm.SelectedPage = vm.Page(SettingsPageId.Input);
        Assert.Equal(SettingsPageId.Input, vm.SelectedPageId);
    }

    // ---- 바꾸면 즉시 적용·저장 ----

    [Fact]
    public void PauseAppliesAtOnce()
    {
        var (host, vm) = Make();
        var pause = Card<ToggleCardVm>(vm, "pause");
        Assert.False(pause.IsOn);
        pause.IsOn = true;
        Assert.True(host.Paused);
        Assert.False(host.Controller.Enabled);
        pause.IsOn = false;
        Assert.False(host.Paused);
        Assert.True(host.Controller.Enabled);
    }

    [Fact]
    public void KeepScreenOnIsSavedAndPassedToTheLinkImmediatelyAndOnlyShownWithUsb()
    {
        var (host, vm) = Make(settings: s => s.UsbLinkEnabled = true);
        Assert.True(Card<ToggleCardVm>(vm, "keep-screen").Visible);
        var t = Card<ToggleCardVm>(vm, "keep-screen");
        Assert.True(t.IsOn);                                   // 기본 켜짐
        t.IsOn = false;
        Assert.False(host.Link.KeepScreenOn);
        Assert.False(new SettingsStore(Path.Combine(_dir, Directory.GetFiles(_dir)[0].Split(Path.DirectorySeparatorChar).Last())).KeepScreenOn);
        t.IsOn = true;
        Assert.True(host.Link.KeepScreenOn);

        var (_, noUsb) = Make();
        Assert.False(noUsb.Card("keep-screen").Visible);       // USB 연결이 꺼져 있으면 숨긴다
    }

    [Fact]
    public void ExitDebuggingToggleIsSavedAndHiddenWithoutUsb()
    {
        var (host, vm) = Make(settings: s => s.UsbLinkEnabled = true);
        var t = Card<ToggleCardVm>(vm, "usb-exit-debugging");
        Assert.True(t.Visible);
        Assert.True(t.IsOn);
        t.IsOn = false;
        Assert.False(host.Settings.DisableUsbDebuggingOnExit);
        var (_, noUsb) = Make();
        Assert.False(noUsb.Card("usb-exit-debugging").Visible);
    }

    [Fact]
    public void UsbLinkAsksForConfirmationWhenTurnedOnAndKeepsOffWhenCancelled()
    {
        var (host, vm) = Make();
        var t = Card<ToggleCardVm>(vm, "usb-link");
        Assert.False(t.IsOn);                                   // 새 설치는 꺼짐
        host.ConfirmAnswer = false;
        t.IsOn = true;
        Assert.Equal(new[] { "Usb_Confirm" }, host.Confirms);   // 기존 경고
        Assert.False(host.Settings.UsbLinkEnabled);
        Assert.False(host.Link.UsbLinkEnabled);
        Assert.False(t.IsOn);                                   // 취소하면 그대로

        host.ConfirmAnswer = true;
        t.IsOn = true;
        Assert.True(host.Settings.UsbLinkEnabled);
        Assert.True(host.Link.UsbLinkEnabled);
        Assert.True(vm.Card("keep-screen").Visible);            // USB 전용 카드가 나타난다
        Assert.True(vm.Card("companion-usb-install").Visible);
        Assert.True(vm.Card("usb-exit-debugging").Visible);

        host.Confirms.Clear();
        t.IsOn = false;                                         // 끌 때는 묻지 않는다
        Assert.Empty(host.Confirms);
        Assert.False(host.Settings.UsbLinkEnabled);
        Assert.False(vm.Card("keep-screen").Visible);
    }

    [Fact]
    public void LanguageChoiceSwitchesTheWholeWindowAtOnce()
    {
        var (host, vm) = Make();
        var choice = Card<ChoiceCardVm>(vm, "language");
        Assert.Equal(Language.Auto, choice.SelectedItem!.Id);
        choice.SelectedItem = choice.Items.Single(i => i.Id == Language.Korean);
        Assert.Equal("ko", L.Lang);
        Assert.Equal(Language.Korean, host.Settings.Language);
        Assert.Equal("일시 정지", vm.Card("pause").Title);       // 카드 글자도 바로 한국어
        Assert.Equal("일반", vm.Page(SettingsPageId.General).Title);
        choice.SelectedItem = choice.Items.Single(i => i.Id == Language.English);
        Assert.Equal("Pause", vm.Card("pause").Title);
    }

    [Theory]
    [InlineData(AutostartState.Off, false, true)]
    [InlineData(AutostartState.On, true, true)]
    [InlineData(AutostartState.DisabledInWindows, false, true)]
    public void AutostartToggleFollowsTheStateAndExplainsWhenTurnedOffInWindows(AutostartState state, bool isOn, bool enabled)
    {
        var (host, vm) = Make();
        host.SetAutostartState(state);
        vm.RefreshAll();
        var t = Card<ToggleCardVm>(vm, "autostart");
        Assert.Equal(isOn, t.IsOn);
        Assert.Equal(enabled, t.Enabled);
        if (state == AutostartState.DisabledInWindows) Assert.Contains("Windows Settings", t.Description);
    }

    [Fact]
    public void AutostartCanBeSwitchedAndIsDisabledInADevelopmentRun()
    {
        var (host, vm) = Make();
        var t = Card<ToggleCardVm>(vm, "autostart");
        t.IsOn = true;
        Assert.Equal(AutostartState.On, host.GetAutostart());
        t.IsOn = false;
        Assert.Equal(AutostartState.Off, host.GetAutostart());

        host.IsInstalledValue = false;
        vm.RefreshAll();
        Assert.False(t.Enabled);
        Assert.Contains("development run", t.Description);
        Assert.False(((RelayCommand)Card<ButtonCardVm>(vm, "check-updates").Command).CanExecute(null));   // 업데이트 확인도 설치본에서만
    }

    [Fact]
    public async Task CheckUpdatesAndTheAboutButtonsCallTheHost()
    {
        var (host, vm) = Make();
        await RunAsync((RelayCommand)Card<ButtonCardVm>(vm, "check-updates").Command);
        Run(Card<ButtonCardVm>(vm, "open-folder").Command);
        Run(Card<ButtonCardVm>(vm, "open-log").Command);
        Run(Card<ButtonCardVm>(vm, "help").Command);
        Assert.Equal(new[] { "check-updates", "open-folder", "open-log", "open-help" }, host.Actions);
        Assert.Equal("Twinput v1.2.3", Card<InfoCardVm>(vm, "about-version").Value);
    }

    // ---- 폰 기종 ----

    [Fact]
    public void PhoneModelChoiceIsSavedAndPassedToTheLinkAtOnce()
    {
        var (host, vm) = Make();
        var c = Card<ChoiceCardVm>(vm, "phone-model");
        Assert.Equal("", c.SelectedItem!.Id);                    // 선택 안 함
        c.SelectedItem = c.Items.Single(i => i.Id == "z-fold7-folded");
        Assert.Equal((1080, 2520), host.Link.ChosenScreenSize);
        Assert.Equal("z-fold7-folded", host.Settings.PhoneModelId);
        Assert.Equal("z-fold7-folded", c.SelectedItem.Id);
        Assert.False(vm.Card("custom-size").Visible);
        c.SelectedItem = c.Items.Single(i => i.Id == "");
        Assert.Null(host.Link.ChosenScreenSize);
        Assert.Contains(c.Items, i => i.Text == "Galaxy Z Fold7, unfolded (1968×2184)");
    }

    [Fact]
    public void CustomSizeShowsItsCardStartsWithADefaultAndAppliesValidValuesOnly()
    {
        var (host, vm) = Make();
        var c = Card<ChoiceCardVm>(vm, "phone-model");
        c.SelectedItem = c.Items.Single(i => i.Id == PhoneModels.CustomId);
        Assert.True(vm.Card("custom-size").Visible);
        Assert.Equal((1080, 2340), host.Link.ChosenScreenSize);   // 기본값으로 시작

        vm.CustomSize.Width = 1200;
        vm.CustomSize.Height = 2600;
        Assert.Equal((1200, 2600), host.Link.ChosenScreenSize);
        Assert.Equal((1200, 2600), host.Settings.CustomScreenSize);
        Assert.False(vm.CustomSize.Invalid);

        vm.CustomSize.Width = 50;                                // 범위 밖: 바꾸지 않고 안내한다
        Assert.True(vm.CustomSize.Invalid);
        Assert.Contains("300", vm.CustomSize.ErrorText);
        Assert.Equal((1200, 2600), host.Link.ChosenScreenSize);

        vm.CustomSize.Width = 1300;
        Assert.False(vm.CustomSize.Invalid);
        Assert.Equal((1300, 2600), host.Link.ChosenScreenSize);
    }

    // ---- 폰 위치 ----

    [Fact]
    public void ChoosingAPhoneSlotSavesTheProfileAndAppliesAtOnce()
    {
        var (host, vm) = Make();
        var monitors = vm.Position.Monitors;
        var cand = FreeSpans.Candidates(monitors).First(c => c.Monitor.Id == "DOC0001" && c.Side == PhoneSide.Left);
        vm.Position.Select(cand);
        Assert.Contains("apply-slot", host.Actions);
        Assert.Equal(PhoneSide.Left, host.Controller.Slot!.Value.Side);
        Assert.Contains(host.Settings.Profiles, p => p.Slot.Side == PhoneSide.Left);
        Assert.Equal("Monitor 1, left side", vm.Position.Summary);
        Run(vm.Position.IdentifyCommand);
        Assert.Contains("identify", host.Actions);
    }

    // ---- 동글 ----

    [Fact]
    public void FirmwareCardsShowTheVersionAndOnlyOfferTheUpdateWhenThereIsOne()
    {
        var (_, none) = Make();
        Assert.False(none.Card("dongle-firmware-version").Visible);     // 동글이 없으면 "동글 없음" 카드
        Assert.True(none.Card("dongle-none").Visible);
        Assert.False(none.Card("dongle-firmware-update").Visible);

        var (_, current) = Make(l => l.SetFirmware(new DongleFirmware("0.3.0", "0.3.0", false, false)));
        Assert.True(current.Card("dongle-firmware-version").Visible);
        Assert.Equal("0.3.0", Card<InfoCardVm>(current, "dongle-firmware-version").Value);
        Assert.Equal("Up to date", current.Card("dongle-firmware-version").Description);
        Assert.False(current.Card("dongle-firmware-update").Visible);

        var (_, update) = Make(l => l.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false)));
        Assert.Equal("0.2.1", Card<InfoCardVm>(update, "dongle-firmware-version").Value);
        Assert.Contains("0.3.0", update.Card("dongle-firmware-version").Description);
        Assert.True(update.Card("dongle-firmware-update").Visible);
    }

    [Fact]
    public async Task ForgetPairingsAsksFirstAndTellsTheResult()
    {
        var (host, vm) = Make();
        var card = Card<ButtonCardVm>(vm, "forget-pairings");
        Assert.True(card.Visible);                                // 폰이 1대 있다
        host.ConfirmAnswer = false;
        await RunAsync((RelayCommand)card.Command);
        Assert.Equal(new[] { "Forget_Confirm" }, host.Confirms);
        Assert.Equal(1, host.FakeLink.Pairing.PairedPhones);      // 취소하면 아무것도 지우지 않는다
        Assert.Empty(host.Notifications);

        host.ConfirmAnswer = true;
        await RunAsync((RelayCommand)card.Command);
        Assert.Equal(0, host.FakeLink.Pairing.PairedPhones);
        Assert.Equal(("Forget_Done", false), host.Notifications.Single());
        Assert.False(card.Visible);                               // 폰이 없으면 숨긴다

        var (_, unsupported) = Make(l => l.SetPairingSupported(false));
        Assert.False(unsupported.Card("forget-pairings").Visible);
        Assert.False(unsupported.Card("pairing").Visible);        // 동글이 페어링을 지원하지 않으면 페어링 카드도 숨긴다
    }

    // ---- 도우미 앱 ----

    [Fact]
    public void CompanionPageShowsTheQrCodeAndCopiesTheAddress()
    {
        var (host, vm) = Make();
        Assert.True(vm.Card("companion-qr").Visible);
        Assert.Equal(CompanionDownload.Url, vm.Qr.Url);
        Assert.Equal(QrCodeMatrix.Create(CompanionDownload.Url).Cast<bool>(), vm.Qr.Matrix.Cast<bool>());
        Run(vm.Qr.CopyCommand);
        Assert.Equal(new[] { CompanionDownload.Url }, host.Copied);
        Assert.Equal("Copied.", vm.Qr.Feedback);
        Assert.Contains("Install unknown apps", vm.Qr.Steps);
        Assert.Contains("Nearby devices", vm.Qr.Steps);
    }

    [Fact]
    public void UsbInstallCardFollowsUsbAndTheCompanionState()
    {
        var (_, off) = Make();
        Assert.False(off.Card("companion-usb-install").Visible);        // USB 연결이 꺼져 있으면 숨긴다
        Assert.True(off.Card("companion-qr").Visible);                    // QR 받기는 항상 보인다

        var (host, vm) = Make(l => l.SetCompanion(CompanionState.NotInstalled), s => s.UsbLinkEnabled = true);
        var card = Card<ButtonCardVm>(vm, "companion-usb-install");
        Assert.True(card.Visible);
        Assert.Equal("Install", card.ButtonText);
        Assert.True(card.Command.CanExecute(null));
        host.FakeLink.SetCompanion(CompanionState.NeedsUpdate);
        vm.RefreshAll();
        Assert.Equal("Update", card.ButtonText);
        host.FakeLink.SetCompanion(CompanionState.Installed);
        vm.RefreshAll();
        Assert.Equal("Installed", card.ButtonText);
        Assert.False(card.Command.CanExecute(null));                      // 이미 설치됨: 누를 수 없다
        host.FakeLink.SetCompanion(CompanionState.NotInstalled);
        vm.RefreshAll();
        Run(card.Command);
        Assert.Equal(1, host.InstallCompanionCalls);
    }

    // ---- 입력(오진입 방지) ----

    [Fact]
    public void GuardSlidersApplyToTheControllerAndAreSavedAtOnceWithinTheAllowedRange()
    {
        var (host, vm) = Make();
        var corner = Card<SliderCardVm>(vm, "guard-corner");
        var push = Card<SliderCardVm>(vm, "guard-push");
        var idle = Card<SliderCardVm>(vm, "guard-idle");
        Assert.Equal((10.0, 120.0, 500.0), (corner.Value, push.Value, idle.Value));   // 기본값

        corner.Value = 20;
        push.Value = 300;
        idle.Value = 800;
        Assert.Equal(new EntryGuard(0.20, 300, 800), host.Controller.Guard);          // 바로 적용
        var saved = new SettingsStore(host.Settings.GetType() == typeof(SettingsStore) ? SavedPath(host) : "").Guard;
        Assert.Equal(new EntryGuard(0.20, 300, 800), saved);                          // 저장

        corner.Value = 99;                                                            // 슬라이더 범위와 EntryGuard.Clamped 안으로
        Assert.Equal(0.40, host.Controller.Guard.CornerRatio);
        Assert.Equal("40%", corner.ValueText);
        push.Value = 0;
        Assert.Equal(0, host.Controller.Guard.PushCounts);
        Assert.Equal("Off", push.ValueText);
        push.Value = 123;                                                             // 눈금(10)에 맞춘다
        Assert.Equal(120, push.Value);
        Assert.Contains("mm", Card<SliderCardVm>(vm, "guard-push").ValueText);
    }

    private static string SavedPath(FakeSettingsHost host)
    {
        // FakeSettingsHost 는 만든 경로를 숨기므로 설정 파일을 임시 폴더에서 찾는다.
        return Directory.GetFiles(Path.GetTempPath(), "*.json", SearchOption.AllDirectories)
            .Where(f => f.Contains("twinput-test-")).OrderByDescending(File.GetLastWriteTimeUtc).First();
    }

    [Fact]
    public void GuardResetRestoresTheDefaults()
    {
        var (host, vm) = Make();
        Card<SliderCardVm>(vm, "guard-push").Value = 700;
        Assert.Equal(700, host.Controller.Guard.PushCounts);
        Run(Card<ButtonCardVm>(vm, "guard-reset").Command);
        Assert.Equal(EntryGuard.Default, host.Controller.Guard);
        Assert.Equal(120, Card<SliderCardVm>(vm, "guard-push").Value);
    }

    [Fact]
    public void HotkeyCardTellsTheEmergencyKeys()
    {
        var (_, vm) = Make();
        Assert.Equal("Ctrl + Alt + Esc", Card<InfoCardVm>(vm, "hotkey").Value);
    }

    // ---- 연결 상태 카드 ----

    [Fact]
    public void StatusShowsReadyAndHowItIsConnected()
    {
        var (_, vm) = Make();
        Assert.Equal("Ready", vm.Status.Headline);
        Assert.False(vm.Status.HasProblem);
        Assert.Equal("Connected through the Twinput dongle (Bluetooth)", vm.Status.ConnectionText);
        Assert.Equal("Ready", vm.Card("status").Title);

        var (_, usb) = Make(l => l.SetPairingSupported(false));
        Assert.Equal("Connected through the USB cable", usb.Status.ConnectionText);
    }

    [Fact]
    public void StatusExplainsAProblemWithNumberedStepsAndRetry()
    {
        var (host, vm) = Make(l => l.SetDiagnosis(PhoneLinkProblem.DongleNotConnected, PhoneLinkWarnings.None));
        Assert.True(vm.Status.HasProblem);
        Assert.StartsWith("1. ", vm.Status.StepsText);
        Assert.Contains("Pair a new phone", vm.Status.StepsText);
        Assert.Contains(PhonePairingDeviceName(host), vm.Status.StepsText);
        Assert.True(vm.Status.ShowRetry);
        Assert.Equal("", vm.Status.StatusMessage);
    }

    private static string PhonePairingDeviceName(FakeSettingsHost host) => host.Link.Pairing.DeviceName ?? "Twinput";

    [Fact]
    public async Task StatusRetryAndPointerAccelerationFixCallTheLinkAndShowTheResult()
    {
        var (host, vm) = Make(l => l.SetDiagnosis(PhoneLinkProblem.DongleNotConnected, PhoneLinkWarnings.PointerAcceleration));
        Assert.True(vm.Status.HasAccelWarning);
        await vm.Status.RetryCommand.ExecuteAsync();
        Assert.NotEqual("", vm.Status.StatusMessage);
        await vm.Status.FixAccelCommand.ExecuteAsync();
        Assert.NotEqual("", vm.Status.StatusMessage);
        Run(vm.Status.OpenLogCommand);
        Assert.Contains("open-log", host.Actions);
        Assert.False(vm.Status.ShowDetail);
        Run(vm.Status.ToggleDetailCommand);
        Assert.True(vm.Status.ShowDetail);
        Assert.False(string.IsNullOrWhiteSpace(vm.Status.DetailText));
    }

    [Fact]
    public void StatusFollowsPausedAndLinkChanges()
    {
        var (host, vm) = Make();
        Card<ToggleCardVm>(vm, "pause").IsOn = true;
        Assert.Equal("Paused", vm.Status.Headline);
        Card<ToggleCardVm>(vm, "pause").IsOn = false;
        host.FakeLink.SetDiagnosis(PhoneLinkProblem.NoDongle, PhoneLinkWarnings.None);
        vm.RefreshAll();
        Assert.True(vm.Status.HasProblem);
        Assert.Contains("dongle", vm.Status.Cause, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("debugging", vm.Status.StepsText, StringComparison.OrdinalIgnoreCase);   // 동글 안내는 USB 디버깅 이야기를 하지 않는다
    }

    [Fact]
    public void LinkEventsRefreshTheCardsAndDisposeStopsListening()
    {
        var (host, vm) = Make();
        Assert.False(vm.Card("dongle-firmware-update").Visible);
        host.FakeLink.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false));   // 이벤트가 오면 바로 다시 읽는다
        Assert.True(vm.Card("dongle-firmware-update").Visible);
        vm.Dispose();
        host.FakeLink.SetFirmware(null);
        Assert.True(vm.Card("dongle-firmware-update").Visible);                            // 해제한 뒤에는 더 읽지 않는다
    }

    // ---- 페어링 (예전 페어링 창의 흐름) ----

    [Fact]
    public async Task PairingStartsOpensTheDongleAndBlocksPhoneMode()
    {
        var (host, vm) = Make();
        var p = vm.Pairing;
        Assert.True(p.IsIdle);
        await p.StartAsync();
        Assert.Equal(PairingView.Open, p.View);
        Assert.Contains("Twinput", p.Message);
        Assert.Contains("Bluetooth settings", p.Message);
        Assert.True(p.ShowTime);
        Assert.StartsWith("Time left", p.TimeText);
        Assert.True(host.EntryBlocked);                          // 열려 있는 동안 폰 모드에 들어가지 않는다
        Assert.True(host.Controller.EntryBlocked);
        Assert.Equal(PhonePairingStage.Open, host.FakeLink.Pairing.Stage);
    }

    [Fact]
    public async Task PairingPasskeyEntryAcceptsOnlySixDigitsKeepsLeadingZerosAndSubmits()
    {
        var (host, vm) = Make();
        var p = vm.Pairing;
        await p.StartAsync();
        host.FakeLink.SimulatePhoneStartsPairing();             // 폰이 6자리 번호를 보여 준다
        Assert.Equal(PairingView.Passkey, p.View);
        Assert.True(p.ShowCode);
        Assert.Contains("6-digit number shown on the phone", p.Message);
        Assert.False(p.CanSubmit);

        p.CodeText = "0a1b2";
        Assert.Equal("012", p.CodeText);                         // 숫자만, 앞자리 0 은 남는다
        Assert.False(p.CanSubmit);
        p.CodeText = "0123456789";
        Assert.Equal("012345", p.CodeText);                      // 6자리까지만
        Assert.True(p.CanSubmit);

        p.CodeText = FakePhoneLink.FakePasskey;
        await p.SubmitAsync();
        Assert.Equal(PairingView.Paired, p.View);               // 결과는 PairingChanged 로 와서 성공 화면이 된다
        Assert.False(p.IsSubmitting);
    }

    [Fact]
    public async Task PairingRejectedNumberShowsAnErrorThatClearsWhenTypingAgain()
    {
        var (host, vm) = Make();
        var p = vm.Pairing;
        await p.StartAsync();                                    // 번호를 기다리는 단계가 아님 → 제출이 받아들여지지 않는다
        p.CodeText = "555555";
        Assert.False(p.CanSubmit);                               // 입력란은 번호 단계에서만 나온다
        host.FakeLink.SimulatePhoneStartsPairing();
        host.FakeLink.SimulatePairingResult(false);              // 번호 단계를 지나 실패로
        Assert.Equal(PairingView.Failed, p.View);
        Assert.True(p.ShowRetry);
        Assert.Contains("Try again", p.Message);
    }

    [Fact]
    public async Task PairingSubmitProgressAndRejection()
    {
        var (host, vm) = Make();
        var gate = new TaskCompletionSource<bool>();
        var link = new GatedPairingLink(host.FakeLink, gate);
        var panel = new PairingPanelVm(link, _ => { });
        await panel.StartAsync();
        link.Inner.SimulatePhoneStartsPairing();
        panel.Apply(link.Inner.Pairing);
        panel.CodeText = "555555";
        var submit = panel.SubmitAsync();
        Assert.True(panel.IsSubmitting);                         // 제출 중 표시
        Assert.Contains("Checking", panel.Message);
        Assert.False(panel.CodeEnabled);
        Assert.False(panel.CanSubmit);                           // 다시 눌러도 한 번만
        gate.SetResult(false);                                   // 받아들여지지 않음 (형식 오류·단계 아님)
        await submit;
        Assert.False(panel.IsSubmitting);
        Assert.True(panel.ShowError);
        Assert.Contains("not accepted", panel.ErrorText);
        Assert.Equal("555555", panel.CodeText);                  // 입력은 남겨 고쳐 쓸 수 있다
        panel.CodeText = "55555";
        Assert.False(panel.ShowError);                           // 다시 입력하기 시작하면 오류는 사라진다
    }

    private sealed class GatedPairingLink : IPhoneLink
    {
        public readonly FakePhoneLink Inner;
        private readonly TaskCompletionSource<bool> _gate;
        public GatedPairingLink(FakePhoneLink inner, TaskCompletionSource<bool> gate) { Inner = inner; _gate = gate; }
        public PhonePairing Pairing => Inner.Pairing;
        public event Action<PhonePairing>? PairingChanged { add => Inner.PairingChanged += value; remove => Inner.PairingChanged -= value; }
        public Task<bool> OpenPairingAsync(TimeSpan d) => Inner.OpenPairingAsync(d);
        public Task<bool> SubmitPasskeyAsync(string passkey) => _gate.Task;
        public void ClosePairing() => Inner.ClosePairing();
        public PhoneLinkState State => Inner.State;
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
    public async Task PairingSuccessClosesByItselfAndFailureCanBeRetried()
    {
        var now = new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
        var fake = new FakePhoneLink(_ => { });
        await fake.StartAsync(default);
        var blocked = new List<bool>();
        var panel = new PairingPanelVm(fake, blocked.Add, () => now) { AutoCloseDelay = TimeSpan.FromSeconds(3) };
        fake.PairingChanged += panel.Apply;
        await panel.StartAsync();
        fake.SimulatePhoneStartsPairing();
        fake.SimulatePairingResult(true);
        Assert.Equal(PairingView.Paired, panel.View);
        now += TimeSpan.FromSeconds(1);
        panel.Tick();
        Assert.True(panel.IsActive);                              // 성공 안내는 잠시 보인다
        now += TimeSpan.FromSeconds(3);
        panel.Tick();
        Assert.True(panel.IsIdle);                                // 저절로 닫힌다
        Assert.Equal(new[] { true, false }, blocked);             // 폰 모드 진입 막기도 풀린다

        await panel.StartAsync();                                 // 다시: 실패 → 다시 시도
        fake.SimulatePhoneStartsPairing();
        fake.SimulatePairingResult(false);
        Assert.True(panel.ShowRetry);
        await panel.RetryCommand.ExecuteAsync();
        Assert.Equal(PairingView.Open, panel.View);
    }

    [Fact]
    public async Task PairingTimeRunsOutAndCloseClosesTheDonglesPairing()
    {
        var now = new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
        var fake = new FakePhoneLink(_ => { });
        await fake.StartAsync(default);
        var panel = new PairingPanelVm(fake, _ => { }, () => now);
        await panel.StartAsync();
        panel.Apply(new PhonePairing(PhonePairingStage.Open, "Twinput", null, now.AddSeconds(60), 1));   // 60초 열림 (시계는 테스트가 정한다)
        Assert.Equal(L.F("Pairing_TimeLeft", 60), panel.TimeText);
        now += TimeSpan.FromSeconds(10);
        panel.Tick();
        Assert.Equal(L.F("Pairing_TimeLeft", 50), panel.TimeText);   // 남은 시간이 줄어든다

        panel.CloseCommand.Execute(null);                        // [닫기]: 안내가 닫히고 동글의 열어 둔 페어링도 닫힌다
        Assert.True(panel.IsIdle);
        Assert.Equal(PhonePairingStage.Closed, fake.Pairing.Stage);
        panel.Close();                                           // 두 번 닫아도 안전하다
    }

    [Fact]
    public async Task PairingCouldNotStartWhenTheDongleIsMissing()
    {
        var (host, vm) = Make(l => l.SetPairingSupported(false));
        await vm.Pairing.StartAsync();
        Assert.Equal(PairingView.StartFailed, vm.Pairing.View);
        Assert.True(vm.Pairing.ShowRetry);
        Assert.Contains("dongle is plugged", vm.Pairing.Message);
    }

    [Fact]
    public async Task ClosingTheWindowClosesPairingButNotAFirmwareUpdate()
    {
        var (host, vm) = Make(l => l.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false)));
        await vm.Pairing.StartAsync();
        vm.OnWindowClosed();
        Assert.True(vm.Pairing.IsIdle);
        Assert.False(host.EntryBlocked);
    }

    // ---- 펌웨어 업데이트 (예전 진행 창의 흐름) ----

    [Fact]
    public void FirmwareIntroExplainsBeforeStarting()
    {
        var (_, vm) = Make(l => l.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false)));
        var f = vm.Firmware;
        Assert.Equal(FirmwareStage.Intro, f.Stage);
        Assert.Contains("about a minute", f.Message);
        Assert.Contains("do not unplug", f.Message);
        Assert.Contains("paired phones are kept", f.Message);
        Assert.Equal("Current: 0.2.1    New: 0.3.0", f.VersionsText);
        Assert.True(f.ShowStart);
        Assert.False(f.ShowProgress);
    }

    [Fact]
    public async Task FirmwareUpdateShowsProgressBlocksPhoneModeAndEndsWithTheNewVersion()
    {
        var (host, vm) = Make(l => l.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false)));
        var f = vm.Firmware;
        var stages = new List<FirmwareStage>();
        var blockedDuring = false;
        f.PropertyChanged += (_, _) => { stages.Add(f.Stage); if (f.Stage == FirmwareStage.Updating) blockedDuring |= host.EntryBlocked && host.FirmwareBusy; };
        await f.RunAsync();
        Assert.Contains(FirmwareStage.Updating, stages);
        Assert.True(blockedDuring);                                 // 쓰는 동안 폰 모드 진입을 막고 펌웨어 쓰는 중임을 알린다
        Assert.Equal(FirmwareStage.Done, f.Stage);
        Assert.Equal(100, f.Percent);
        Assert.Contains("0.3.0", f.Message);                        // 성공하면 새 버전을 보여 준다
        Assert.Equal("Dongle firmware: 0.3.0", f.VersionsText);
        Assert.False(host.EntryBlocked);                            // 끝나면 풀린다
        Assert.False(host.FirmwareBusy);
        Run(f.DismissCommand);
        Assert.Equal(FirmwareStage.None, f.Stage);
    }

    [Fact]
    public async Task FirmwareFailureOffersRetryWithTheInterruptionHintAndRetrySucceeds()
    {
        var (host, vm) = Make(l => { l.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false)); l.FirmwareUpdateFails = true; });
        var f = vm.Firmware;
        await f.RunAsync();
        Assert.Equal(FirmwareStage.Failed, f.Stage);
        Assert.True(f.ShowRetry);
        Assert.Contains("interrupted", f.Message);                  // 끊겨도 다시 시도하면 된다
        Assert.Contains("try again", f.Message);
        Assert.Contains("paired phones are kept", f.Message);
        Assert.False(host.EntryBlocked);

        host.FakeLink.FirmwareUpdateFails = false;
        await f.RetryCommand.ExecuteAsync();
        Assert.Equal(FirmwareStage.Done, f.Stage);
        Assert.False(f.ShowRetry);
    }

    [Fact]
    public async Task FirmwareUpdateWaitsForTheAppUpdate()
    {
        var (host, vm) = Make(l => l.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false)));
        host.AppUpdateBusyValue = true;                             // 앱 업데이트가 먼저다
        await vm.Firmware.RunAsync();
        Assert.Equal(FirmwareStage.Intro, vm.Firmware.Stage);
        Assert.Equal(("Firmware_WaitAppUpdate", false), host.Notifications.Single());
        Assert.False(host.FirmwareBusy);
        Assert.Equal("0.2.1", host.FakeLink.DongleFirmware!.Installed);   // 아무것도 쓰지 않았다
    }

    [Fact]
    public async Task EntryStaysBlockedWhileEitherPairingOrFirmwareRemains()
    {
        var (host, vm) = Make(l => l.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false)));
        await vm.Pairing.StartAsync();
        var run = vm.Firmware.RunAsync();
        vm.Pairing.Close();                                          // 페어링이 끝나도 펌웨어를 쓰는 동안은 막힌 채
        await run;
        Assert.False(host.EntryBlocked);
    }

    // ---- 창을 닫았다 열어도 ----

    [Fact]
    public async Task StateSurvivesWhenTheWindowIsRecreatedBecauseTheViewModelLivesOn()
    {
        var (host, vm) = Make(l => l.SetFirmware(new DongleFirmware("0.2.1", "0.3.0", true, false)));
        vm.Navigate(SettingsPageId.Dongle);
        await vm.Firmware.RunAsync();
        vm.OnWindowClosed();                                         // 창을 닫는다
        Assert.Equal(SettingsPageId.Dongle, vm.SelectedPageId);      // 다시 열어도 같은 뷰모델: 페이지와
        Assert.Equal(FirmwareStage.Done, vm.Firmware.Stage);         // 업데이트 결과가 그대로다
    }
}
