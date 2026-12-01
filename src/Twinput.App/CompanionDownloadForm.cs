using Twinput.App.Core;

namespace Twinput.App;

/// <summary>
/// "폰 도우미 앱 받기" 창 (모달리스, Show() 로 연다): 다운로드 주소의 QR 코드, 주소 글자와 [복사], 설치 안내.
/// 동글만 쓰는 사용자도 도우미 앱을 설치할 수 있게 한다 (USB 디버깅이 필요 없다).
/// </summary>
internal sealed class CompanionDownloadForm : Form
{
    private readonly Action<string> _copy;
    private readonly QrControl _qr;
    private readonly Label _intro = new() { AutoSize = true, MaximumSize = new Size(400, 0) };
    private readonly Label _steps = new() { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(0, 8, 0, 0) };
    private readonly Label _optional = new() { AutoSize = true, MaximumSize = new Size(400, 0), ForeColor = Color.DimGray, Margin = new Padding(0, 8, 0, 0) };
    private readonly TextBox _url = new() { ReadOnly = true, Multiline = true, WordWrap = true, Width = 400, Height = 44, Text = CompanionDownload.Url };   // 긴 주소가 잘리지 않게 줄바꿈
    private readonly Button _copyButton = new() { AutoSize = true };
    private readonly Label _feedback = new() { AutoSize = true, ForeColor = Color.DimGray, Anchor = AnchorStyles.Left };
    private readonly Button _close = new() { AutoSize = true };

    /// <summary>창에 보이는 값 (테스트용).</summary>
    internal string UrlText => _url.Text;
    internal string FeedbackText => _feedback.Text;
    internal string StepsText => _steps.Text;
    internal Button CopyButton => _copyButton;
    internal Button CloseButton => _close;
    internal bool[,] Matrix => _qr.Matrix;

    /// <param name="copy">클립보드에 복사하는 동작 (테스트에서 바꾼다). 기본은 Windows 클립보드.</param>
    public CompanionDownloadForm(Action<string>? copy = null)
    {
        _copy = copy ?? (text => Clipboard.SetText(text));
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        ShowIcon = false;

        _qr = new QrControl(QrCodeMatrix.Create(CompanionDownload.Url)) { Margin = new Padding(0, 6, 0, 6) };

        // Show() 로 여는 모달리스 창이라 DialogResult 만으로는 닫히지 않는다: 눌렀을 때 직접 닫는다.
        _close.DialogResult = DialogResult.Cancel;
        _close.Click += (_, _) => Close();
        CancelButton = _close;
        _copyButton.Click += (_, _) =>
        {
            try { _copy(CompanionDownload.Url); _feedback.Text = L.T("CompanionDl_Copied"); }
            catch { _feedback.Text = L.T("CompanionDl_CopyFailed"); }
        };

        var urlRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 4, 0, 0) };
        urlRow.Controls.AddRange(new Control[] { _copyButton, _feedback });
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.Add(_close);
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
        root.Controls.AddRange(new Control[] { _intro, _qr, _url, urlRow, _steps, _optional, buttons });
        Controls.Add(root);
        ApplyLanguage();
    }

    /// <summary>현재 앱 언어로 문구를 다시 채운다 (언어를 바꿀 때 호출).</summary>
    public void ApplyLanguage()
    {
        Text = L.T("CompanionDl_Title");
        _intro.Text = L.T("CompanionDl_Intro");
        _steps.Text = L.T("CompanionDl_Steps");
        _optional.Text = L.T("CompanionDl_Optional");
        _copyButton.Text = L.T("CompanionDl_Copy");
        _close.Text = L.T("Common_Close");
        _feedback.Text = "";
    }

    /// <summary>QR 코드를 칸 크기가 정수 픽셀이 되게 그린다 (흐려지면 폰 카메라가 읽기 어렵다).</summary>
    private sealed class QrControl : Control
    {
        public bool[,] Matrix { get; }

        public QrControl(bool[,] matrix)
        {
            Matrix = matrix;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
            int n = matrix.GetLength(0);
            int module = Math.Max(3, (int)Math.Round(280 * (DeviceDpi / 96f)) / n);   // 약 280 dip
            Size = new Size(n * module, n * module);
            ModulePixels = module;
        }

        private int ModulePixels { get; }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.Clear(Color.White);   // 어두운 배경에서도 QR 은 흰 바탕에 검정 (조용한 영역 포함)
            int n = Matrix.GetLength(0);
            using var dark = new SolidBrush(Color.Black);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    if (Matrix[y, x]) e.Graphics.FillRectangle(dark, x * ModulePixels, y * ModulePixels, ModulePixels, ModulePixels);
        }
    }
}
