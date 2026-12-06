using QLPM.Core.Agent;
using QLPM.Core.Protocol;

namespace QLPM.Agent;

/// <summary>
/// Icon khay hệ thống của học sinh: trạng thái kết nối, nút giơ tay, chỉ báo "GV đang xem màn hình",
/// cửa sổ tin nhắn. Không có mục "Thoát": học sinh không tắt Agent từ đây.
/// </summary>
internal sealed class AgentTray : ApplicationContext
{
    private readonly AgentClient _client;
    private readonly string _room;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _handItem;
    private readonly MonitoringBanner _banner = new();
    private readonly Control _ui = new();

    public AgentTray(AgentClient client, string room)
    {
        _client = client;
        _room = room;
        _ui.CreateControl(); // để Invoke về luồng UI

        _statusItem = new ToolStripMenuItem("Đang tìm giáo viên…") { Enabled = false };
        _handItem = new ToolStripMenuItem("✋ Giơ tay", null, async (_, _) => await _client.SetHandRaisedAsync(!_client.HandRaised));
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_handItem);

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Shield,
            Text = "QLPM — phòng " + room,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += async (_, _) => await _client.SetHandRaisedAsync(!_client.HandRaised);

        client.StateChanged += s => OnUi(() => UpdateStatus(s));
        client.HandChanged += raised => OnUi(() => UpdateHand(raised));
        client.MonitoringChanged += on => OnUi(() => UpdateMonitoring(on));
        client.MessageReceived += m => OnUi(() =>
        {
            var form = new MessageForm(m);
            form.Show();
            NativeShow.Force(form, NativeShow.SW_SHOW);
        });
        UpdateStatus(client.State);
    }

    private void UpdateStatus(AgentState state)
    {
        _statusItem.Text = state switch
        {
            AgentState.Connected => $"Đã kết nối giáo viên (phòng {_room})",
            AgentState.Connecting => "Đang kết nối…",
            AgentState.Searching => "Đang tìm giáo viên…",
            _ => "Mất kết nối, đang thử lại…",
        };
        _icon.Text = Truncate("QLPM — " + _statusItem.Text, 63);
    }

    private void UpdateHand(bool raised)
    {
        _handItem.Text = raised ? "Hạ tay" : "✋ Giơ tay";
        if (raised) _icon.ShowBalloonTip(3000, "QLPM", "Đã giơ tay. Giáo viên sẽ thấy trên màn hình của họ.", ToolTipIcon.Info);
    }

    private void UpdateMonitoring(bool on)
    {
        if (on)
        {
            _banner.ShowBanner();
            _icon.ShowBalloonTip(5000, "QLPM", "Giáo viên có thể quan sát màn hình của bạn.", ToolTipIcon.Info);
        }
        else
        {
            _banner.Hide();
        }
    }

    private void OnUi(Action action)
    {
        if (_ui.IsDisposed) return;
        if (_ui.InvokeRequired) _ui.BeginInvoke(action);
        else action();
    }

    public void ExitThreadSafe() => OnUi(ExitThread);

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _icon.Visible = false;
            _icon.Dispose();
            _banner.Dispose();
            _ui.Dispose();
        }
        base.Dispose(disposing);
    }
}
