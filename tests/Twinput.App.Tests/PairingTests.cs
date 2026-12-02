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
