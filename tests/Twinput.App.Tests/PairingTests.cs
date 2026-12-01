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
    private static PhonePairing P(PhonePairingStage st, int? secs = null, int phones = 1)
        => new(st, "Twinput", null, secs is { } s ? Now.AddSeconds(s) : null, phones);   // 폰이 번호를 보여 주므로 Passkey 는 항상 null

    // ---- 화면 모델 ----

    [Fact]
    public void ModelFollowsTheStages()
    {
        var open = PairingModel.Next(PairingModel.Starting, P(PhonePairingStage.Open, 58), Now);
        Assert.Equal((PairingView.Open, 58, "Twinput"), (open.View, open.SecondsLeft, open.DeviceName));
        Assert.False(open.CanRetry);

        var pass = PairingModel.Next(open, P(PhonePairingStage.WaitingForPasskey, 40), Now);
        Assert.Equal((PairingView.Passkey, 40), (pass.View, pass.SecondsLeft));
        Assert.False(pass.CanRetry);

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

        var open = PairingModel.Next(null, P(PhonePairingStage.Open, 5), Now);
        var expired = PairingModel.Next(open, P(PhonePairingStage.Closed), Now);
        Assert.Equal(PairingView.Expired, expired.View);
        Assert.True(expired.CanRetry);
        var pass = PairingModel.Next(open, P(PhonePairingStage.WaitingForPasskey, 5), Now);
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
        var p = P(PhonePairingStage.Open, 10);
        var d = PairingModel.Next(null, p, Now);
        Assert.Equal(10, d.SecondsLeft);
        Assert.Equal(7, PairingModel.Tick(d, p, Now.AddSeconds(3)).SecondsLeft);
        Assert.Equal(0, PairingModel.Tick(d, p, Now.AddSeconds(99)).SecondsLeft);
        Assert.Null(PairingModel.Next(null, P(PhonePairingStage.Open), Now).SecondsLeft);   // 만료 시각을 모르면 표시하지 않는다
        var paired = PairingModel.Next(null, P(PhonePairingStage.Paired), Now);
        Assert.Same(paired, PairingModel.Tick(paired, p, Now));
    }

    [Theory]
    [InlineData("123456", "123456")]
    [InlineData("012345", "012345")]            // 앞자리 0 은 그대로
    [InlineData("12ab34cd56", "123456")]        // 숫자만
    [InlineData(" 123 456 ", "123456")]         // 붙여넣기에 섞인 공백
    [InlineData("1234567890", "123456")]        // 6자리까지만
    [InlineData("abc", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void PasskeyInputKeepsOnlyUpToSixDigits(string? raw, string expected) => Assert.Equal(expected, PairingModel.SanitizePasskey(raw));

    [Theory]
    [InlineData("123456", true)]
    [InlineData("000000", true)]
    [InlineData("12345", false)]
    [InlineData("1234567", false)]
    [InlineData("12345a", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlySixDigitsAreComplete(string? text, bool complete) => Assert.Equal(complete, PairingModel.IsCompletePasskey(text));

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
        fake.SimulatePhoneStartsPairing();
        Assert.Equal((PhonePairingStage.WaitingForPasskey, (string?)null), (fake.Pairing.Stage, fake.Pairing.Passkey));   // 번호는 폰이 보여 준다
        fake.SimulatePairingResult(true);
        Assert.Equal((PhonePairingStage.Paired, 2), (fake.Pairing.Stage, fake.Pairing.PairedPhones));
        Assert.Null(fake.Pairing.Passkey);
        Assert.Equal(new[] { PhonePairingStage.Open, PhonePairingStage.WaitingForPasskey, PhonePairingStage.Paired }, seen);
    }

    [Fact]
    public async Task FakeLinkAcceptsTheTypedNumberOnlyWhileWaitingAndOnlyAsSixDigits()
    {
        var fake = new FakePhoneLink(_ => { });
        Assert.False(await fake.SubmitPasskeyAsync(FakePhoneLink.FakePasskey));   // 번호를 기다리는 단계가 아님
        await fake.OpenPairingAsync(TimeSpan.FromSeconds(60));
        fake.SimulatePhoneStartsPairing();
        Assert.False(await fake.SubmitPasskeyAsync("12345"));
        Assert.False(await fake.SubmitPasskeyAsync("12345a"));
        Assert.Equal(PhonePairingStage.WaitingForPasskey, fake.Pairing.Stage);
        Assert.True(await fake.SubmitPasskeyAsync(FakePhoneLink.FakePasskey));    // 받아들임: 결과는 PairingChanged 로
        Assert.Equal(PhonePairingStage.Paired, fake.Pairing.Stage);

        await fake.OpenPairingAsync(TimeSpan.FromSeconds(60));
        fake.SimulatePhoneStartsPairing();
        Assert.True(await fake.SubmitPasskeyAsync("000000"));                       // 틀린 번호는 실패로
        Assert.Equal(PhonePairingStage.Failed, fake.Pairing.Stage);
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
        public readonly List<string> Submitted = new();
        public TaskCompletionSource<bool>? PendingSubmit;   // 지정하면 제출이 이 결과를 기다린다 (제출 중 표시 확인용)
        public Task<bool> SubmitPasskeyAsync(string passkey) { Submitted.Add(passkey); return PendingSubmit?.Task ?? Inner.SubmitPasskeyAsync(passkey); }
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
                Assert.Contains("Twinput", form.MessageText);
                Assert.Contains("블루투스 설정", form.MessageText);
                Assert.StartsWith("남은 시간", form.TimeText);
                Assert.False(form.CodeVisible);

                // 폰이 번호를 보여 주는 단계: 안내와 6자리 입력란 (PC 가 번호를 보여 주지 않는다)
                form.Apply(new PhonePairing(PhonePairingStage.WaitingForPasskey, "Twinput", null, DateTimeOffset.UtcNow.AddSeconds(30), 1));
                Assert.True(form.CodeVisible);
                Assert.Equal("", form.CodeText);
                Assert.Contains("폰에 표시된 6자리 번호를 입력하세요", form.MessageText);
                Assert.False(form.ConfirmEnabled);

                form.Apply(new PhonePairing(PhonePairingStage.Failed, "Twinput", null, null, 1));
                Assert.True(form.RetryVisible);
                Assert.False(form.CodeVisible);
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
    public void NumberBoxAcceptsOnlyDigitsKeepsLeadingZerosAndSubmitsOnConfirmOrEnter()
    {
        Sta(() =>
        {
            var link = new CountingFake();
            var form = new PairingForm(link) { Opacity = 0, ShowInTaskbar = false };
            form.Show();
            Application.DoEvents();
            form.StartAsync().GetAwaiter().GetResult();
            link.Inner.SimulatePhoneStartsPairing();
            for (int i = 0; i < 50 && form.Display.View != PairingView.Passkey; i++) { Application.DoEvents(); Thread.Sleep(10); }
            Assert.Equal(PairingView.Passkey, form.Display.View);

            form.SetCodeText("0a1b2");                      // 문자는 걸러지고 앞자리 0 은 남는다
            Assert.Equal("012", form.CodeText);
            Assert.False(form.ConfirmEnabled);              // 6자리가 되기 전에는 제출할 수 없다
            form.ConfirmButton.PerformClick();
            Application.DoEvents();
            Assert.Empty(link.Submitted);
            form.SetCodeText("0123456789");                 // 붙여넣기: 6자리까지만
            Assert.Equal("012345", form.CodeText);
            Assert.True(form.ConfirmEnabled);

            form.SetCodeText(FakePhoneLink.FakePasskey);
            form.ConfirmButton.PerformClick();              // [확인] (Enter 는 AcceptButton 이 같은 버튼을 누른다)
            for (int i = 0; i < 50 && link.Submitted.Count == 0; i++) { Application.DoEvents(); Thread.Sleep(10); }
            Assert.Equal(new[] { "123456" }, link.Submitted);
            for (int i = 0; i < 100 && form.Display.View != PairingView.Paired; i++) { Application.DoEvents(); Thread.Sleep(10); }
            Assert.Equal(PairingView.Paired, form.Display.View);   // 결과는 PairingChanged 로 와서 성공 화면이 된다
            Assert.False(form.IsSubmitting);
            Assert.Same(form.ConfirmButton, form.AcceptButton);
            form.Close();
        });
    }

    [Fact]
    public void SubmittingShowsProgressAndRejectedNumberShowsAnErrorThatClearsOnNewInput()
    {
        Sta(() =>
        {
            var old = L.Lang;
            try
            {
                L.SetLanguage(Language.Korean);
                var link = new CountingFake { PendingSubmit = new TaskCompletionSource<bool>() };
                var form = new PairingForm(link) { Opacity = 0, ShowInTaskbar = false };
                form.Show();
                form.StartAsync().GetAwaiter().GetResult();
                link.Inner.SimulatePhoneStartsPairing();
                for (int i = 0; i < 50 && form.Display.View != PairingView.Passkey; i++) { Application.DoEvents(); Thread.Sleep(10); }

                form.SetCodeText("555555");
                form.ConfirmButton.PerformClick();
                Application.DoEvents();
                Assert.True(form.IsSubmitting);                         // 제출 중
                Assert.Contains("확인하는 중", form.MessageText);
                Assert.False(form.CodeBox.Enabled);
                Assert.False(form.ConfirmEnabled);
                form.ConfirmButton.PerformClick();                      // 제출 중 다시 눌러도 한 번만
                Assert.Single(link.Submitted);

                link.PendingSubmit.SetResult(false);                    // 받아들여지지 않음 (형식 오류·단계 아님)
                for (int i = 0; i < 100 && form.IsSubmitting; i++) { Application.DoEvents(); Thread.Sleep(10); }
                Assert.False(form.IsSubmitting);
                Assert.Contains("받아들여지지 않았습니다", form.ErrorText);
                Assert.True(form.CodeBox.Enabled);
                Assert.Equal("555555", form.CodeText);                  // 입력은 남겨 고쳐 쓸 수 있다

                form.SetCodeText("55555");                              // 다시 입력하기 시작하면 오류는 사라진다
                Assert.Equal("", form.ErrorText);
                form.Close();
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

                p = new PhonePairing(PhonePairingStage.Closed, "Twinput", null, null, 2);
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
            var named = GuidanceTable.For(problem, c, usb, "Dongle-Test")!;
            string all = string.Join("\n", named.Steps);
            Assert.Contains("Dongle-Test", all);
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
            Assert.Equal(GuidanceTable.For(p)!.Steps, GuidanceTable.For(p, dongleName: "Dongle-Test")!.Steps);
    }

    [Fact]
    public void ForgetConfirmationWarnsAboutDeletingOnThePhoneToo()
    {
        foreach (var lang in new[] { "en", "ko" })
        {
            var c = L.CultureFor(lang);
            Assert.Contains("Twinput", L.T("Forget_Confirm", c));
        }
        Assert.Contains("Bluetooth settings", L.T("Forget_Confirm", L.CultureFor("en")));
        Assert.Contains("블루투스 설정", L.T("Forget_Confirm", L.CultureFor("ko")));
        Assert.Contains("블루투스 설정", L.T("Forget_Done", L.CultureFor("ko")));
    }
}
