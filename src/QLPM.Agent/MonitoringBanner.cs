using System.Runtime.InteropServices;

namespace QLPM.Agent;

/// <summary>
/// Dải chỉ báo nhỏ, luôn nằm trên cùng ở góc phải dưới, chuột bấm xuyên qua, không lấy focus.
/// Hiện suốt thời gian giáo viên đang nhận ảnh màn hình; học sinh không tắt được.
/// </summary>
internal sealed class MonitoringBanner : Form
{
    private const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;

    private readonly Label _label;
    private readonly bool _topCenter;

    public MonitoringBanner() : this("👁  Giáo viên đang xem màn hình của bạn", Color.FromArgb(180, 30, 30), topCenter: false) { }

    /// <param name="topCenter">true: giữa cạnh trên (chỉ báo điều khiển); false: góc phải dưới.</param>
    public MonitoringBanner(string text, Color background, bool topCenter)
    {
        _topCenter = topCenter;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = background;
        Opacity = 0.85;
        AutoScaleMode = AutoScaleMode.Dpi;
        var label = _label = new Label
        {
            Text = text,
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold),
            AutoSize = true,
            Padding = new Padding(8, 4, 8, 4),
        };
        Controls.Add(label);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    public void ShowBanner(string? text = null)
    {
        if (text is not null) _label.Text = text;
        Show();
        NativeShow.Force(this, NativeShow.SW_SHOWNA);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 800, 600);
        Location = _topCenter
            ? new Point(area.Left + (area.Width - Width) / 2, area.Top + 8)
            : new Point(area.Right - Width - 12, area.Bottom - Height - 12);
    }

    // Học sinh không đóng được bằng Alt+F4.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        base.OnFormClosing(e);
    }
}
