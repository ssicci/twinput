using Twinput.App.Core;
using Twinput.Contracts;

namespace Twinput.App;

/// <summary>
/// "새 폰 페어링" 창 (모달리스, Show() 로 연다). 열면 <see cref="StartAsync"/> 가 동글의 페어링을 60초간 연다.
/// 동글의 상태(<see cref="IPhoneLink.PairingChanged"/>)에 따라 안내가 바뀐다:
/// 열림(폰에서 동글을 고르세요, 남은 시간) → 번호 대기(6자리 번호를 크게) → 성공(저절로 닫힘) / 실패(다시 시도).
/// 닫으면(버튼이든 X 든) 열어 둔 페어링을 닫는다.
/// </summary>
internal sealed class PairingForm : Form
{
    public static readonly TimeSpan OpenDuration = TimeSpan.FromSeconds(60);

    private readonly IPhoneLink _link;
    private readonly Func<DateTimeOffset> _now;
    private readonly Label _message = new() { AutoSize = true, MaximumSize = new Size(440, 0) };
    private readonly Label _passkey = new() { AutoSize = true, Font = new Font("Consolas", 40f, FontStyle.Bold), Visible = false, Margin = new Padding(0, 6, 0, 6) };
    private readonly Label _time = new() { AutoSize = true, ForeColor = Color.DimGray };
    private readonly Button _retry = new() { AutoSize = true, Visible = false };
    private readonly Button _close = new() { AutoSize = true };
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _autoClose = new();
    private PairingDisplay _display = PairingModel.Starting;
    private PhonePairing? _last;
    private bool _closedPairing;

    /// <summary>성공 뒤 창이 저절로 닫힐 때까지 기다리는 시간.</summary>
    internal TimeSpan AutoCloseDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>지금 보여 주는 화면 (테스트용).</summary>
    internal PairingDisplay Display => _display;

    /// <summary>지금 창에 보이는 문구들 (테스트용).</summary>
    internal string MessageText => _message.Text;
    internal string PasskeyText => _passkey.Visible ? _passkey.Text : "";
    internal string TimeText => _time.Text;
    internal bool RetryVisible => _retry.Visible;

    public PairingForm(IPhoneLink link, Func<DateTimeOffset>? now = null)
    {
        _link = link;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        ShowIcon = false;
        MinimumSize = new Size(480, 0);

        // Show() 로 여는 모달리스 창이라 DialogResult 만으로는 닫히지 않는다: 눌렀을 때 직접 닫는다.
        _close.DialogResult = DialogResult.Cancel;
        _close.Click += (_, _) => Close();
        CancelButton = _close;
        _retry.Click += async (_, _) => await StartAsync();

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange(new Control[] { _retry, _close });
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
        root.Controls.AddRange(new Control[] { _message, _passkey, _time, buttons });
        Controls.Add(root);

        _link.PairingChanged += OnPairingChanged;
        _tick.Tick += (_, _) => { _display = PairingModel.Tick(_display, _last, _now()); Render(); };
        _tick.Start();
        _autoClose.Tick += (_, _) => { _autoClose.Stop(); DialogResult = DialogResult.OK; Close(); };
        Render();
    }

    /// <summary>동글의 페어링을 연다. 시작하지 못하면(동글이 없거나 지원하지 않음) 다시 시도 버튼과 함께 알린다.</summary>
    public async Task StartAsync()
    {
        _display = PairingModel.Starting;
        _last = null;
        Render();
        bool ok;
        try { ok = await _link.OpenPairingAsync(OpenDuration); }
        catch { ok = false; }
        if (IsDisposed) return;
        if (!ok) { _display = PairingModel.StartFailed; Render(); }
        else if (_display.View == PairingView.Starting && _last == null)
        {
            // 상태 알림이 아직 안 왔으면 지금 상태를 읽는다
            _last = _link.Pairing;
            _display = PairingModel.Next(_display, _last, _now());
            Render();
        }
    }

    private void OnPairingChanged(PhonePairing p)
    {
        // 엔진 스레드에서 올 수 있다: UI 스레드로 옮긴다.
        try
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => Apply(p));
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    /// <summary>새 페어링 상태를 반영한다 (UI 스레드).</summary>
    internal void Apply(PhonePairing p)
    {
        if (IsDisposed) return;
        _last = p;
        _display = PairingModel.Next(_display, p, _now());
        Render();
    }

    /// <summary>현재 앱 언어로 문구를 다시 채운다 (언어를 바꿀 때 호출).</summary>
    public void ApplyLanguage() => Render();

    private void Render()
    {
        Text = L.T("Pairing_Title");
        _close.Text = L.T("Common_Close");
        _retry.Text = L.T("Pairing_Retry");
        var d = _display;
        string device = d.DeviceName ?? _link.Pairing.DeviceName ?? L.T("Pairing_UnknownDevice");
        _message.Text = d.View switch
        {
            PairingView.Starting => L.T("Pairing_Starting"),
            PairingView.Open => L.F("Pairing_Open", device),
            PairingView.Passkey => L.T("Pairing_PasskeyHint"),
            PairingView.Paired => L.T("Pairing_Paired"),
            PairingView.Failed => L.T("Pairing_Failed"),
            PairingView.Expired => L.T("Pairing_Expired"),
            _ => L.T("Pairing_StartFailed"),
        };
        _passkey.Visible = d.View == PairingView.Passkey;
        _passkey.Text = PairingModel.FormatPasskey(d.Passkey);
        _time.Visible = d.SecondsLeft != null;
        _time.Text = d.SecondsLeft is { } s ? L.F("Pairing_TimeLeft", s) : "";
        _retry.Visible = d.CanRetry;
        if (d.AutoClose && !_autoClose.Enabled)
        {
            _autoClose.Interval = Math.Max(1, (int)AutoCloseDelay.TotalMilliseconds);
            _autoClose.Start();
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _link.PairingChanged -= OnPairingChanged;
        _tick.Stop();
        _autoClose.Stop();
        // 창을 닫으면(버튼·X·자동 닫힘) 열어 둔 페어링을 닫는다. 이미 닫혔으면 엔진이 아무것도 하지 않는다.
        if (!_closedPairing)
        {
            _closedPairing = true;
            try { _link.ClosePairing(); } catch { }
        }
        base.OnFormClosed(e);
    }
}
