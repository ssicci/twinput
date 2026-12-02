using Twinput.App.Core;
using Twinput.Contracts;

namespace Twinput.App;

/// <summary>
/// "동글 펌웨어 업데이트" 창 (모달리스, Show() 로 연다). 시작 전 안내(1분 정도, 그동안 폰 조작 불가, 동글을 뽑지 말 것, 페어링은 유지)
/// → [업데이트 시작] → 진행률 → 성공(새 버전 표시) / 실패(안내와 [다시 시도], 중간에 끊겨도 다시 시도하면 된다).
/// 쓰는 동안에는 닫을 수 없다 (닫기 버튼 비활성, X 와 Esc 도 막는다).
/// </summary>
internal sealed class FirmwareForm : Form
{
    public enum FirmwareView { Intro, Updating, Done, Failed }

    private readonly IPhoneLink _link;
    private readonly Action<bool>? _onBusy;
    private readonly Label _versions = new() { AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
    private readonly Label _message = new() { AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 8, 0, 0) };
    private readonly ProgressBar _bar = new() { Width = 440, Minimum = 0, Maximum = 100, Visible = false, Margin = new Padding(0, 10, 0, 0) };
    private readonly Label _percent = new() { AutoSize = true, ForeColor = Color.DimGray, Visible = false };
    private readonly Button _start = new() { AutoSize = true };
    private readonly Button _retry = new() { AutoSize = true, Visible = false };
    private readonly Button _close = new() { AutoSize = true };
    private readonly CancellationTokenSource _cts = new();
    private string? _installed, _bundled;
    private int _percentValue;

    public FirmwareView View { get; private set; } = FirmwareView.Intro;

    /// <summary>창에 보이는 값 (테스트용).</summary>
    internal string MessageText => _message.Text;
    internal string VersionsText => _versions.Text;
    internal int Percent => _percentValue;
    internal bool ProgressVisible => _bar.Visible;
    internal Button StartButton => _start;
    internal Button RetryButton => _retry;
    internal Button CloseButton => _close;

    /// <param name="onBusy">쓰기를 시작하면 true, 끝나면 false (폰 모드 진입을 막는 데 쓴다).</param>
    public FirmwareForm(IPhoneLink link, Action<bool>? onBusy = null)
    {
        _link = link;
        _onBusy = onBusy;
        var fw = link.DongleFirmware;
        _installed = fw?.Installed;
        _bundled = fw?.Bundled;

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
        _start.Click += async (_, _) => await RunAsync();
        _retry.Click += async (_, _) => await RunAsync();
        AcceptButton = _start;

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange(new Control[] { _start, _retry, _close });
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
        root.Controls.AddRange(new Control[] { _versions, _message, _bar, _percent, buttons });
        Controls.Add(root);
        Render();
    }

    /// <summary>앱에 들어 있는 펌웨어를 동글에 쓴다. 끝나면 성공 또는 실패 화면이 된다 (이미 쓰는 중이면 무시).</summary>
    public async Task RunAsync()
    {
        if (View == FirmwareView.Updating) return;
        View = FirmwareView.Updating;
        _percentValue = 0;
        Render();
        _onBusy?.Invoke(true);
        bool ok;
        try
        {
            // 진행률과 결과는 항상 UI 스레드에서 반영한다 (엔진이 어느 스레드에서 알려도 안전하다).
            var progress = new DirectProgress(p => OnUi(() => { _percentValue = (int)Math.Round(Math.Clamp(p, 0, 1) * 100); Render(); }));
            ok = await _link.UpdateDongleFirmwareAsync(progress, _cts.Token);
        }
        catch { ok = false; }
        OnUi(() => Complete(ok));
    }

    private void Complete(bool ok)
    {
        _onBusy?.Invoke(false);
        if (IsDisposed) return;
        View = ok ? FirmwareView.Done : FirmwareView.Failed;
        if (ok) _percentValue = 100;
        Render();
    }

    /// <summary>UI 스레드가 아니면 UI 스레드로 옮겨 실행한다 (창이 없어졌으면 무시).</summary>
    private void OnUi(Action action)
    {
        if (!IsHandleCreated || !InvokeRequired) { if (!IsDisposed) action(); return; }
        try { BeginInvoke(action); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    /// <summary>스레드를 옮기지 않고 바로 알려 주는 진행률 (Progress&lt;T&gt; 는 동기화 컨텍스트가 없으면 스레드 풀로 알린다).</summary>
    private sealed class DirectProgress : IProgress<double>
    {
        private readonly Action<double> _report;
        public DirectProgress(Action<double> report) => _report = report;
        public void Report(double value) => _report(value);
    }

    /// <summary>현재 앱 언어로 문구를 다시 채운다 (언어를 바꿀 때 호출).</summary>
    public void ApplyLanguage() => Render();

    private void Render()
    {
        Text = L.T("Firmware_Title");
        string unknown = L.T("Firmware_VersionUnknown");
        _versions.Text = View == FirmwareView.Done
            ? L.F("Firmware_VersionDone", _bundled ?? unknown)
            : L.F("Firmware_Versions", _installed ?? unknown, _bundled ?? unknown);
        _message.Text = View switch
        {
            FirmwareView.Intro => L.T("Firmware_Intro"),
            FirmwareView.Updating => L.T("Firmware_Updating"),
            FirmwareView.Done => L.F("Firmware_Done", _bundled ?? unknown),
            _ => L.T("Firmware_Failed"),
        };
        bool busy = View == FirmwareView.Updating;
        _bar.Visible = _percent.Visible = busy;
        _bar.Value = Math.Clamp(_percentValue, 0, 100);
        _percent.Text = L.F("Firmware_Progress", _percentValue);
        _start.Text = L.T("Firmware_Start");
        _retry.Text = L.T("Firmware_Retry");
        _close.Text = L.T("Common_Close");
        _start.Visible = View == FirmwareView.Intro;
        _retry.Visible = View == FirmwareView.Failed;
        _close.Enabled = !busy;      // 쓰는 동안에는 닫을 수 없다 (뽑거나 닫으면 중단된다)
        AcceptButton = _start.Visible ? _start : _retry.Visible ? _retry : null;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (View == FirmwareView.Updating && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;   // X 로도 닫을 수 없다
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _cts.Cancel();
        base.OnFormClosed(e);
    }
}
