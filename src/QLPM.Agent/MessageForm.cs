using System.Diagnostics;
using QLPM.Core.Protocol;

namespace QLPM.Agent;

/// <summary>Cửa sổ tin nhắn từ giáo viên. Link KHÔNG tự mở: học sinh bấm nút mới mở trong trình duyệt.</summary>
internal sealed class MessageForm : Form
{
    public MessageForm(MessageArgs message)
    {
        Text = "Tin nhắn từ giáo viên";
        Icon = AppIcon.Window;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 11f);
        Width = 520;
        Padding = new Padding(16);

        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
        };

        if (!string.IsNullOrWhiteSpace(message.Text))
            layout.Controls.Add(new Label { Text = message.Text, AutoSize = true, MaximumSize = new Size(460, 0), Margin = new Padding(0, 0, 0, 12) });

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        if (MessageArgs.IsSafeUrl(message.Url))
        {
            layout.Controls.Add(new Label { Text = message.Url, AutoSize = true, MaximumSize = new Size(460, 0), ForeColor = Color.RoyalBlue, Margin = new Padding(0, 0, 0, 12) });
            var open = new Button { Text = "Mở liên kết", AutoSize = true };
            open.Click += (_, _) =>
            {
                Process.Start(new ProcessStartInfo(message.Url!) { UseShellExecute = true });
                Close();
            };
            buttons.Controls.Add(open);
            AcceptButton = open;
        }

        var close = new Button { Text = "Đóng", AutoSize = true, DialogResult = DialogResult.OK };
        close.Click += (_, _) => Close();
        buttons.Controls.Add(close);
        CancelButton = close;
        AcceptButton ??= close;
        layout.Controls.Add(buttons);

        Controls.Add(layout);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        NativeShow.Force(this, NativeShow.SW_SHOW);
        Activate();
        System.Media.SystemSounds.Asterisk.Play();
    }
}
