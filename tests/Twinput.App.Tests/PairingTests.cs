using System.Windows.Forms;
using Twinput.App.Core;
using Twinput.Contracts;
using Xunit;

namespace Twinput.App.Tests;

/// <summary>페어링 화면 모델, 페어링 창(모달리스 닫기 포함), 가짜 링크의 페어링 흉내, 트레이 메뉴 항목, 안내의 동글 이름.</summary>
[Collection("UiLanguage")]
public class PairingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static PhonePairing P(PhonePairingStage st, string? pass = null, int? secs = null, int phones = 1)
        => new(st, "Twinput-3F2A", pass, secs is { } s ? Now.AddSeconds(s) : null, phones);

    // ---- 화면 모델 ----

    [Fact]
    public void ModelFollowsTheStages()
    {
        var open = PairingModel.Next(PairingModel.Starting, P(PhonePairingStage.Open, secs: 58), Now);
        Assert.Equal((PairingView.Open, 58, "Twinput-3F2A"), (open.View, open.SecondsLeft, open.DeviceName));
        Assert.False(open.CanRetry);

        var pass = PairingModel.Next(open, P(PhonePairingStage.WaitingForPasskey, "123456", 40), Now);
        Assert.Equal((PairingView.Passkey, "123456", 40), (pass.View, pass.Passkey, pass.SecondsLeft));

        var paired = PairingModel.Next(pass, P(PhonePairingStage.Paired), Now);
        Assert.True(paired.AutoClose);
        Assert.False(paired.CanRetry);

        var failed = PairingModel.Next(pass, P(PhonePairingStage.Failed), Now);
        Assert.True(failed.CanRetry);
        Assert.False(failed.AutoClose);
    }

    [Fact]
    public void ClosedAfterAResultDoesNotOverwriteItButClosedWhileOpenMeansTimeout()
    {
        var paired = PairingModel.Next(null, P(PhonePairingStage.Paired), Now);
        Assert.Equal(PairingView.Paired, PairingModel.Next(paired, P(PhonePairingStage.Closed), Now).View);
        var failed = PairingModel.Next(null, P(PhonePairingStage.Failed), Now);
        Assert.Equal(PairingView.Failed, PairingModel.Next(failed, P(PhonePairingStage.Closed), Now).View);

        var open = PairingModel.Next(null, P(PhonePairingStage.Open, secs: 5), Now);
        var expired = PairingModel.Next(open, P(PhonePairingStage.Closed), Now);
        Assert.Equal(PairingView.Expired, expired.View);
        Assert.True(expired.CanRetry);
        var pass = PairingModel.Next(open, P(PhonePairingStage.WaitingForPasskey, "000111", 5), Now);
        Assert.Equal(PairingView.Expired, PairingModel.Next(pass, P(PhonePairingStage.Closed), Now).View);
    }

    [Fact]
    public void UnsupportedMeansCouldNotStartExceptAfterSuccess()
    {
        var d = PairingModel.Next(PairingModel.Starting, PhonePairing.Unsupported, Now);
        Assert.Equal(PairingView.StartFailed, d.View);
        Assert.True(d.CanRetry);
        var paired = PairingModel.Next(null, P(PhonePairingStage.Paired), Now);
        Assert.Equal(PairingView.Paired, PairingModel.Next(paired, PhonePairing.Unsupported, Now).View);
    }

    [Fact]
    public void TimeLeftCountsDownAndNeverGoesNegative()
    {
        var p = P(PhonePairingStage.Open, secs: 10);
        var d = PairingModel.Next(null, p, Now);
        Assert.Equal(10, d.SecondsLeft);
        Assert.Equal(7, PairingModel.Tick(d, p, Now.AddSeconds(3)).SecondsLeft);
        Assert.Equal(0, PairingModel.Tick(d, p, Now.AddSeconds(99)).SecondsLeft);
        Assert.Null(PairingModel.Next(null, P(PhonePairingStage.Open), Now).SecondsLeft);   // 만료 시각을 모르면 표시하지 않는다
        var paired = PairingModel.Next(null, P(PhonePairingStage.Paired), Now);
        Assert.Same(paired, PairingModel.Tick(paired, p, Now));
    }

    [Theory]
    [InlineData("123456", "123 456")]
    [InlineData("000123", "000 123")]
    [InlineData("12345", "12345")]
    [InlineData("12a456", "12a456")]
    [InlineData(null, "")]
    public void PasskeyIsGroupedInThrees(string? raw, string expected) => Assert.Equal(expected, PairingModel.FormatPasskey(raw));

    // ---- 가짜 링크 ----

    [Fact]
    public async Task FakeLinkSimulatesOpenPasskeyPairedAndClose()
    {
        var fake = new FakePhoneLink(_ => { });
        var seen = new List<PhonePairingStage>();
        fake.PairingChanged += p => seen.Add(p.Stage);
        Assert.True(await fake.OpenPairingAsync(TimeSpan.FromSeconds(60)));
        Assert.Equal(PhonePairingStage.Open, fake.Pairing.Stage);
        Assert.NotNull(fake.Pairing.ExpiresAt);
        fake.SimulatePhoneStartsPairing("654321");
        Assert.Equal(("654321", PhonePairingStage.WaitingForPasskey), (fake.Pairing.Passkey, fake.Pairing.Stage));
        fake.SimulatePairingResult(true);
        Assert.Equal((PhonePairingStage.Paired, 2), (fake.Pairing.Stage, fake.Pairing.PairedPhones));
        Assert.Null(fake.Pairing.Passkey);
        Assert.Equal(new[] { PhonePairingStage.Open, PhonePairingStage.WaitingForPasskey, PhonePairingStage.Paired }, seen);
    }

    [Fact]
    public async Task FakeLinkCloseForgetAndUnsupported()
    {
        var fake = new FakePhoneLink(_ => { });
        await fake.OpenPairingAsync(TimeSpan.FromSeconds(60));
        fake.ClosePairing();
        Assert.Equal(PhonePairingStage.Closed, fake.Pairing.Stage);
        fake.ClosePairing();   // 열려 있지 않으면 아무 일도 없다
        Assert.True(await fake.ForgetPairedPhonesAsync());
        Assert.Equal(0, fake.Pairing.PairedPhones);
        fake.SetPairingSupported(false);
        Assert.False(await fake.OpenPairingAsync(TimeSpan.FromSeconds(60)));
        Assert.False(await fake.ForgetPairedPhonesAsync());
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

    private static Button? Find(Control root, string text)
    {
        foreach (Control c in root.Controls)
        {
            if (c is Button b && b.Text == text) return b;
            if (Find(c, text) is { } inner) return inner;
        }
        return null;
    }

    /// <summary>ClosePairing 호출을 세는 가짜 링크.</summary>
    private sealed class CountingFake : IPhoneLink
    {
        public readonly FakePhoneLink Inner = new(_ => { });
        public int CloseCalls;
        public PhonePairing Pairing => Inner.Pairing;
        public event Action<PhonePairing>? PairingChanged { add => Inner.PairingChanged += value; remove => Inner.PairingChanged -= value; }
        public Task<bool> OpenPairingAsync(TimeSpan d) => Inner.OpenPairingAsync(d);
        public void ClosePairing() { CloseCalls++; Inner.ClosePairing(); }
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
    public void WindowShowsEachStageAndCloseButtonReallyClosesAndClosesPairing()
    {
        Sta(() =>
        {
            var old = L.Lang;
            try
            {
                L.SetLanguage(Language.Korean);
                var link = new CountingFake();
                var form = new PairingForm(link) { Opacity = 0, ShowInTaskbar = false };
                bool closed = false;
                form.FormClosed += (_, _) => closed = true;
                form.Show();
                Application.DoEvents();
                form.StartAsync().GetAwaiter().GetResult();
                Application.DoEvents();

                Assert.Equal(PairingView.Open, form.Display.View);
                Assert.Contains("Twinput-3F2A", form.MessageText);
                Assert.Contains("블루투스 설정", form.MessageText);
                Assert.StartsWith("남은 시간", form.TimeText);

                form.Apply(new PhonePairing(PhonePairingStage.WaitingForPasskey, "Twinput-3F2A", "123456", DateTimeOffset.UtcNow.AddSeconds(30), 1));
                Assert.Equal("123 456", form.PasskeyText);
                Assert.Contains("폰에 이 번호를 입력하세요", form.MessageText);

                form.Apply(new PhonePairing(PhonePairingStage.Failed, "Twinput-3F2A", null, null, 1));
                Assert.True(form.RetryVisible);
                Assert.Equal("", form.PasskeyText);
                Assert.Contains("페어링하지 못했습니다", form.MessageText);

                // [닫기]: 모달리스 창이 실제로 닫히고, 열어 둔 페어링도 닫힌다 (CLAUDE.md 창 닫기 규칙)
                Find(form, L.T("Common_Close"))!.PerformClick();
                Application.DoEvents();
                Assert.True(closed);
                Assert.True(form.IsDisposed || !form.Visible);
                Assert.Equal(1, link.CloseCalls);
                Assert.Equal(PhonePairingStage.Closed, link.Pairing.Stage);
            }
            finally { L.SetLanguage(old); }
        });
    }

    [Fact]
    public void SuccessClosesTheWindowByItselfAndRetryRestarts()
    {
        Sta(() =>
        {
            var link = new CountingFake();
            var form = new PairingForm(link) { Opacity = 0, ShowInTaskbar = false, AutoCloseDelay = TimeSpan.FromMilliseconds(30) };
            bool closed = false;
            form.FormClosed += (_, _) => closed = true;
            form.Show();
            Application.DoEvents();
            form.StartAsync().GetAwaiter().GetResult();

            link.Inner.SimulatePairingResult(false);          // 엔진 스레드에서 오는 알림을 UI 로 옮긴다
            for (int i = 0; i < 20 && form.Display.View != PairingView.Failed; i++) { Application.DoEvents(); Thread.Sleep(10); }
            Assert.Equal(PairingView.Failed, form.Display.View);
            Find(form, L.T("Pairing_Retry"))!.PerformClick();   // 다시 시도: 페어링을 다시 연다
            for (int i = 0; i < 20 && form.Display.View != PairingView.Open; i++) { Application.DoEvents(); Thread.Sleep(10); }
            Assert.Equal(PairingView.Open, form.Display.View);

            link.Inner.SimulatePairingResult(true);
            for (int i = 0; i < 100 && !closed; i++) { Application.DoEvents(); Thread.Sleep(10); }
            Assert.True(closed);                               // 성공하면 저절로 닫힌다
        });
    }

    [Fact]
    public void WindowSaysCouldNotStartWhenTheDongleIsMissing()
    {
        Sta(() =>
        {
            var link = new CountingFake();
            link.Inner.SetPairingSupported(false);
            using var form = new PairingForm(link) { Opacity = 0, ShowInTaskbar = false };
            form.Show();
            form.StartAsync().GetAwaiter().GetResult();
            Assert.Equal(PairingView.StartFailed, form.Display.View);
            Assert.True(form.RetryVisible);
            Assert.Contains(L.T("Pairing_StartFailed"), form.MessageText);
        });
    }

    // ---- 트레이 메뉴 ----

    private static TrayMenu Menu(Func<PhonePairing> pairing, Func<string?> model, Action<string?> onModel, Action? onPair = null, Action? onForget = null)
        => new("Twinput v1", installed: false, Language.Auto, () => { }, () => AutostartState.Off, () => { },
            () => true, () => { }, () => CompanionState.Unknown, () => { }, () => { }, () => { }, () => { }, _ => { }, () => { },
            pairing: pairing, onPair: onPair, onForgetPaired: onForget, phoneModel: model, onPhoneModel: onModel);

    [Fact]
    public void PairingItemsFollowSupportAndPairedCount()
    {
        Sta(() =>
        {
            var old = L.Lang;
            try
            {
                L.SetLanguage(Language.Korean);
                var p = PhonePairing.Unsupported;
                int pairClicks = 0, forgetClicks = 0;
                var menu = Menu(() => p, () => null, _ => { }, () => pairClicks++, () => forgetClicks++);
                Assert.False(menu.PairItem.Available);          // 동글이 없거나 지원하지 않으면 숨김
                Assert.False(menu.ForgetPairedItem.Available);

                p = new PhonePairing(PhonePairingStage.Closed, "Twinput-3F2A", null, null, 2);
                menu.RefreshAutostart();
                Assert.True(menu.PairItem.Available);
                Assert.True(menu.ForgetPairedItem.Available);
                Assert.Equal("새 폰 페어링…", menu.PairItem.Text);
                Assert.Equal("동글의 페어링 모두 지우기…", menu.ForgetPairedItem.Text);
                menu.PairItem.PerformClick();
                menu.ForgetPairedItem.PerformClick();
                Assert.Equal((1, 1), (pairClicks, forgetClicks));

                p = p with { PairedPhones = 0 };                  // 폰이 하나도 없으면 "모두 지우기"는 필요 없다
                menu.RefreshAutostart();
                Assert.True(menu.PairItem.Available);
                Assert.False(menu.ForgetPairedItem.Available);
                p = p with { PairedPhones = -1 };                 // 모르면 보여 준다
                menu.RefreshAutostart();
                Assert.True(menu.ForgetPairedItem.Available);

                L.SetLanguage(Language.English);
                menu.ApplyLanguage();
                Assert.Equal("Pair a new phone…", menu.PairItem.Text);
            }
            finally { L.SetLanguage(old); }
        });
    }

    [Fact]
    public void PhoneModelSubmenuListsTheTableChecksTheChoiceAndReportsClicks()
    {
        Sta(() =>
        {
            var old = L.Lang;
            try
            {
                L.SetLanguage(Language.English);
                string? chosen = "z-fold7-folded";
                var clicks = new List<string?>();
                var menu = Menu(() => PhonePairing.Unsupported, () => chosen, id => clicks.Add(id));
                var items = menu.PhoneModelMenu.DropDownItems.OfType<ToolStripMenuItem>().ToList();
                Assert.Equal(PhoneModels.All.Count + 2, items.Count);   // 표 + "선택 안 함" + "직접 입력"
                Assert.Equal("Galaxy Z Fold7, folded (cover screen) (1080×2520)", items.Single(i => i.Checked).Text);

                items.Single(i => i.Text == "Not chosen (default)").PerformClick();
                items.Single(i => i.Text == "Custom size…").PerformClick();
                items.Single(i => i.Text.StartsWith("Galaxy Z Fold7, unfolded")).PerformClick();
                Assert.Equal(new[] { null, PhoneModels.CustomId, "z-fold7-unfolded" }, clicks);

                chosen = PhoneModels.CustomId;
                menu.RefreshAutostart();
                Assert.Equal("Custom size…", items.Single(i => i.Checked).Text);
                chosen = null;
                menu.RefreshAutostart();
                Assert.Equal("Not chosen (default)", items.Single(i => i.Checked).Text);

                L.SetLanguage(Language.Korean);
                menu.ApplyLanguage();
                Assert.Equal("폰 기종", menu.PhoneModelMenu.Text);
                Assert.Contains(items, i => i.Text == "Galaxy Z Fold7, 펼침 (1968×2184)");
            }
            finally { L.SetLanguage(old); }
        });
    }

    // ---- 안내에 동글 이름 ----

    [Theory]
    [InlineData("en")]
    [InlineData("ko")]
    public void GuidanceStepsUseTheDongleNameAndPointAtThePairMenuItem(string lang)
    {
        var c = L.CultureFor(lang);
        foreach (var (problem, usb) in new[] { (PhoneLinkProblem.DongleNotConnected, true), (PhoneLinkProblem.DongleNotConnected, false), (PhoneLinkProblem.NoDongle, true) })
        {
            var named = GuidanceTable.For(problem, c, usb, "Twinput-3F2A")!;
            string all = string.Join("\n", named.Steps);
            Assert.Contains("Twinput-3F2A", all);
            Assert.Contains(L.T("Menu_PairPhone", c), all);            // 트레이 메뉴 항목 이름과 같은 문구
            Assert.DoesNotContain("{0}", all);

            var unknown = GuidanceTable.For(problem, c, usb)!;
            string unk = string.Join("\n", unknown.Steps);
            Assert.Contains(L.T("Pairing_UnknownDevice", c), unk);     // 이름을 모르면 "Twinput-로 시작하는 기기"
            Assert.DoesNotContain("{0}", unk);
        }
    }

    [Fact]
    public void OtherGuidanceIsUnchangedByTheDongleName()
    {
        foreach (var p in Enum.GetValues<PhoneLinkProblem>().Where(p => p is not (PhoneLinkProblem.None or PhoneLinkProblem.DongleNotConnected or PhoneLinkProblem.NoDongle)))
            Assert.Equal(GuidanceTable.For(p)!.Steps, GuidanceTable.For(p, dongleName: "Twinput-3F2A")!.Steps);
    }

    [Fact]
    public void ForgetConfirmationWarnsAboutDeletingOnThePhoneToo()
    {
        foreach (var lang in new[] { "en", "ko" })
        {
            var c = L.CultureFor(lang);
            Assert.Contains("Twinput-", L.T("Forget_Confirm", c));
        }
        Assert.Contains("Bluetooth settings", L.T("Forget_Confirm", L.CultureFor("en")));
        Assert.Contains("블루투스 설정", L.T("Forget_Confirm", L.CultureFor("ko")));
        Assert.Contains("블루투스 설정", L.T("Forget_Done", L.CultureFor("ko")));
    }
}
