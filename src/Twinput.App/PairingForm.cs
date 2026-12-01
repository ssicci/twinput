using Twinput.App.Core;
using Twinput.Contracts;

namespace Twinput.App;

/// <summary>
/// "새 폰 페어링" 창 (모달리스, Show() 로 연다). 열면 <see cref="StartAsync"/> 가 동글의 페어링을 60초간 연다.
/// 동글의 상태(<see cref="IPhoneLink.PairingChanged"/>)에 따라 안내가 바뀐다:
/// 열림(폰의 블루투스 설정에서 동글 "Twinput" 을 고르세요, 남은 시간) → 번호 대기(폰이 6자리 번호를 보여 준다:
/// 그 번호를 이 창의 입력란에 입력하고 확인/Enter 로 <see cref="IPhoneLink.SubmitPasskeyAsync"/>) →
/// 성공(저절로 닫힘) / 실패(다시 시도). 닫으면(버튼이든 X 든) 열어 둔 페어링을 닫는다.
/// </summary>
internal sealed class PairingForm : Form
{
    public static readonly TimeSpan OpenDuration = TimeSpan.FromSeconds(60);

    private readonly IPhoneLink _link;
    private readonly Func<DateTimeOffset> _now;
    private readonly Label _message = new() { AutoSize = true, MaximumSize = new Size(440, 0) };
    private readonly TextBox _code = new() { Font = new Font("Consolas", 32f, FontStyle.Bold), MaxLength = PairingModel.PasskeyLength, Width = 230, TextAlign = HorizontalAlignment.Center, Visible = false, Margin = new Padding(0, 6, 0, 2) };
    private readonly Label _error = new() { AutoSize = true, MaximumSize = new Size(440, 0), ForeColor = Color.Firebrick, Visible = false };
    private readonly Label _time = new() { AutoSize = true, ForeColor = Color.DimGray };
    private readonly Button _confirm = new() { AutoSize = true, Visible = false, Enabled = false };
    private readonly Button _retry = new() { AutoSize = true, Visible = false };
    private readonly Button _close = new() { AutoSize = true };
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _autoClose = new();
    private PairingDisplay _display = PairingModel.Starting;
    private PhonePairing? _last;
    private PairingView? _renderedView;
    private bool _closedPairing, _submitting, _rejected, _sanitizing;

    /// <summary>성공 뒤 창이 저절로 닫힐 때까지 기다리는 시간.</summary>
    internal TimeSpan AutoCloseDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>지금 보여 주는 화면 (테스트용).</summary>
    internal PairingDisplay Display => _display;

    /// <summary>지금 창에 보이는 문구들·입력란·버튼 (테스트용).</summary>
    internal string MessageText => _message.Text;
    internal string TimeText => _time.Text;
    internal string ErrorText => _error.Visible ? _error.Text : "";
    internal bool RetryVisible => _retry.Visible;
    internal bool CodeVisible => _code.Visible;
    internal string CodeText => _code.Text;
    internal bool ConfirmEnabled => _confirm.Visible && _confirm.Enabled;
    internal bool IsSubmitting => _submitting;
    internal TextBox CodeBox => _code;
    internal Button ConfirmButton => _confirm;

    /// <summary>입력란 내용을 바꾼다 (테스트·문서 캡처용; 숫자만 남기고 6자리까지).</summary>
    internal void SetCodeText(string text) => _code.Text = text;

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
        _confirm.Click += async (_, _) => await SubmitAsync();
        AcceptButton = _confirm;   // 6자리가 다 입력되어 확인 버튼이 켜졌을 때만 Enter 가 제출한다

        // 번호는 숫자만 (앞자리 0 허용, 문자열로 다룬다). 붙여넣기도 숫자만 남기고 6자리까지 취한다.
        _code.KeyPress += (_, e) => { if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true; };
        _code.TextChanged += (_, _) =>
        {
            if (_sanitizing) return;
            string clean = PairingModel.SanitizePasskey(_code.Text);
            if (clean != _code.Text)
            {
                _sanitizing = true;
                _code.Text = clean;
                _code.SelectionStart = clean.Length;
                _sanitizing = false;
            }
            _rejected = false;   // 다시 입력하기 시작하면 이전 오류 안내는 지운다
            Render();
        };

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange(new Control[] { _confirm, _retry, _close });
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
        root.Controls.AddRange(new Control[] { _message, _code, _error, _time, buttons });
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
        _submitting = false;
        _rejected = false;
        _code.Text = "";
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

    /// <summary>폰에 표시된 번호를 동글에 넘긴다. 받아들여지면 결과(성공·실패)는 PairingChanged 로 온다.</summary>
    private async Task SubmitAsync()
    {
        string code = _code.Text;
        if (_submitting || _display.View != PairingView.Passkey || !PairingModel.IsCompletePasskey(code)) return;
        _submitting = true;
        _rejected = false;
        Render();
        bool ok;
        try { ok = await _link.SubmitPasskeyAsync(code); }
        catch { ok = false; }
        if (IsDisposed) return;
        if (!ok)
        {
            // 형식이 틀렸거나 번호를 기다리는 단계가 아님: 오류를 알리고 다시 입력하게 한다.
            _submitting = false;
            _rejected = true;
            Render();
            _code.SelectAll();
            _code.Focus();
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
        if (_display.View != PairingView.Passkey) { _submitting = false; _rejected = false; }   // 번호 단계를 벗어나면(결과가 오면) 제출 중 표시를 끈다
        Render();
    }

    /// <summary>현재 앱 언어로 문구를 다시 채운다 (언어를 바꿀 때 호출).</summary>
    public void ApplyLanguage() => Render();

    private void Render()
    {
        Text = L.T("Pairing_Title");
        _close.Text = L.T("Common_Close");
        _retry.Text = L.T("Pairing_Retry");
        _confirm.Text = L.T("Pairing_Confirm");
        var d = _display;
        string device = d.DeviceName ?? _link.Pairing.DeviceName ?? L.T("Pairing_UnknownDevice");
        _message.Text = d.View switch
        {
            PairingView.Starting => L.T("Pairing_Starting"),
            PairingView.Open => L.F("Pairing_Open", device),
            PairingView.Passkey => L.T(_submitting ? "Pairing_Submitting" : "Pairing_PasskeyHint"),
            PairingView.Paired => L.T("Pairing_Paired"),
            PairingView.Failed => L.T("Pairing_Failed"),
            PairingView.Expired => L.T("Pairing_Expired"),
            _ => L.T("Pairing_StartFailed"),
        };
        bool entering = d.View == PairingView.Passkey;
        _code.Visible = entering;
        _code.Enabled = !_submitting;
        _confirm.Visible = entering;
        _confirm.Enabled = entering && !_submitting && PairingModel.IsCompletePasskey(_code.Text);
        _error.Visible = entering && _rejected;
        _error.Text = L.T("Pairing_PasskeyRejected");
        _time.Visible = d.SecondsLeft != null;
        _time.Text = d.SecondsLeft is { } s ? L.F("Pairing_TimeLeft", s) : "";
        _retry.Visible = d.CanRetry;
        if (entering && _renderedView != PairingView.Passkey && IsHandleCreated) _code.Focus();   // 번호를 바로 칠 수 있게
        _renderedView = d.View;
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
