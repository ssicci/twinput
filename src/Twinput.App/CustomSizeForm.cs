using Twinput.App.Core;

namespace Twinput.App;

/// <summary>
/// "직접 입력": 폰 화면 크기(세로로 든 상태의 픽셀)를 입력한다. 모달리스(Show())라서 [저장]·[취소]가 직접 창을 닫는다.
/// [저장]하면 <see cref="Result"/> 에 값이 남는다 (범위 밖이면 저장하지 않고 창을 그대로 둔다).
/// </summary>
internal sealed class CustomSizeForm : Form
{
    private readonly Label _hint = new() { AutoSize = true, MaximumSize = new Size(380, 0) };
    private readonly Label _wLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _hLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly NumericUpDown _width = new() { Minimum = PhoneModels.MinSize, Maximum = PhoneModels.MaxSize, Width = 90 };
    private readonly NumericUpDown _height = new() { Minimum = PhoneModels.MinSize, Maximum = PhoneModels.MaxSize, Width = 90 };
    private readonly Button _save = new() { AutoSize = true };
    private readonly Button _cancel = new() { AutoSize = true };

    /// <summary>[저장]을 누른 값 (취소·닫기면 null).</summary>
    public (int Width, int Height)? Result { get; private set; }

    /// <summary>입력 칸 (테스트용).</summary>
    internal NumericUpDown WidthBox => _width;
    internal NumericUpDown HeightBox => _height;
    internal Button SaveButton => _save;
    internal Button CancelButton_ => _cancel;

    public CustomSizeForm((int Width, int Height)? current)
    {
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        ShowIcon = false;
        _width.Value = current is { } c1 && PhoneModels.IsValidSize(c1.Width, c1.Height) ? c1.Width : 1080;
        _height.Value = current is { } c2 && PhoneModels.IsValidSize(c2.Width, c2.Height) ? c2.Height : 2340;

        _save.DialogResult = DialogResult.OK;
        _save.Click += (_, _) =>
        {
            int w = (int)_width.Value, h = (int)_height.Value;
            if (!PhoneModels.IsValidSize(w, h)) return;
            Result = (w, h);
            Close();   // 모달리스: DialogResult 만으로는 닫히지 않는다
        };
        _cancel.DialogResult = DialogResult.Cancel;
        _cancel.Click += (_, _) => Close();
        AcceptButton = _save;
        CancelButton = _cancel;

        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 8, 0, 0) };
        grid.Controls.Add(_wLabel, 0, 0);
        grid.Controls.Add(_width, 1, 0);
        grid.Controls.Add(_hLabel, 0, 1);
        grid.Controls.Add(_height, 1, 1);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange(new Control[] { _save, _cancel });
        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
        root.Controls.AddRange(new Control[] { _hint, grid, buttons });
        Controls.Add(root);
        ApplyLanguage();
    }

    public void ApplyLanguage()
    {
        Text = L.T("Custom_Title");
        _hint.Text = L.T("Custom_Hint");
        _wLabel.Text = L.T("Custom_Width");
        _hLabel.Text = L.T("Custom_Height");
        _save.Text = L.T("Slot_Save");
        _cancel.Text = L.T("Slot_Cancel");
    }
}
