using QLPM.Core.Agent;
using QLPM.Core.Protocol;

namespace QLPM.Agent;

/// <summary>
/// Cửa sổ chính của học sinh: trạng thái kết nối, giơ tay, nộp bài, mở thư mục bài tập,
/// danh sách bài được giao (kèm mã kiểm tra khi đã nộp) và tin nhắn của giáo viên.
/// Đóng cửa sổ chỉ ẩn đi; Agent vẫn chạy ở khay hệ thống.
/// </summary>
internal sealed class StudentHome : Form
{
    private static readonly Color Accent = Color.FromArgb(37, 99, 235);
    private static readonly Color Page = Color.FromArgb(243, 245, 249);
    private static readonly Color Card = Color.White;
    private static readonly Color Muted = Color.FromArgb(100, 116, 139);

    private readonly AgentClient _client;
    private readonly Action<ReceivedAssignment?> _openSubmit;
    private readonly Label _hello = new();
    private readonly Label _status = new();
    private readonly Panel _statusDot = new() { Size = new Size(12, 12) };
    private readonly Panel _monitorBar = new();
    private readonly Label _monitorText = new();
    private readonly Tile _hand;
    private readonly ListView _assignments = new();
    private readonly ListBox _messages = new();
    private readonly Dictionary<string, string> _receipts = new(StringComparer.Ordinal);

    public StudentHome(AgentClient client, string room, Action<ReceivedAssignment?> openSubmit)
    {
        _client = client;
        _openSubmit = openSubmit;
        Text = "QLPM — Học sinh";
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 11f);
        BackColor = Page;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(640, 720);
        MinimumSize = new Size(560, 600);
        Icon = SystemIcons.Shield;

        // ── Đầu trang: lời chào, phòng, trạng thái kết nối ──
        var header = new Panel { Dock = DockStyle.Top, Height = 104, BackColor = Accent, Padding = new Padding(24, 18, 24, 12) };
        _hello.SetBounds(24, 16, 560, 36);
        _hello.Font = new Font("Segoe UI Semibold", 17f);
        _hello.ForeColor = Color.White;
        _statusDot.Location = new Point(26, 66);
        _statusDot.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var b = new SolidBrush((Color)(_statusDot.Tag ?? Color.Gray));
            e.Graphics.FillEllipse(b, 0, 0, _statusDot.Width - 1, _statusDot.Height - 1);
        };
        _status.SetBounds(44, 58, 560, 28);
        _status.ForeColor = Color.FromArgb(219, 234, 254);
        _status.Tag = room;
        header.Controls.AddRange([_hello, _statusDot, _status]);

        // ── Thanh "GV đang quan sát" ──
        _monitorBar.Dock = DockStyle.Top;
        _monitorBar.Height = 38;
        _monitorBar.BackColor = Color.FromArgb(254, 243, 199);
        _monitorBar.Visible = false;
        _monitorText.Dock = DockStyle.Fill;
        _monitorText.TextAlign = ContentAlignment.MiddleLeft;
        _monitorText.Padding = new Padding(24, 0, 0, 0);
        _monitorText.ForeColor = Color.FromArgb(146, 64, 14);
        _monitorText.Text = "👁  Giáo viên có thể quan sát màn hình của bạn";
        _monitorBar.Controls.Add(_monitorText);

        // ── Ô thao tác lớn ──
        var tiles = new TableLayoutPanel { Dock = DockStyle.Top, Height = 150, ColumnCount = 3, Padding = new Padding(18, 16, 18, 4) };
        for (int i = 0; i < 3; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        _hand = new Tile("✋", "Giơ tay", "Gọi giáo viên", Color.FromArgb(234, 88, 12));
        _hand.Click += async (_, _) => await _client.SetHandRaisedAsync(!_client.HandRaised);
        var submit = new Tile("📤", "Nộp bài", "Gửi bài cho giáo viên", Accent);
        submit.Click += (_, _) => _openSubmit(SelectedAssignment());
        var folder = new Tile("📂", "Bài tập", "Mở thư mục bài", Color.FromArgb(22, 163, 74));
        folder.Click += (_, _) => FolderOpener.Open((SelectedAssignment() ?? _client.Assignments.FirstOrDefault())?.Folder ?? "");
        tiles.Controls.Add(_hand, 0, 0);
        tiles.Controls.Add(submit, 1, 0);
        tiles.Controls.Add(folder, 2, 0);

        // ── Bài được giao ──
        _assignments.View = View.Details;
        _assignments.FullRowSelect = true;
        _assignments.MultiSelect = false;
        _assignments.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _assignments.BorderStyle = BorderStyle.None;
        _assignments.Dock = DockStyle.Fill;
        _assignments.Columns.Add("Bài", 220);
        _assignments.Columns.Add("Nhận lúc", 90);
        _assignments.Columns.Add("Hạn nộp", 100);
        _assignments.Columns.Add("Đã nộp", 150);
        _assignments.DoubleClick += (_, _) => _openSubmit(SelectedAssignment());
        var assignmentsCard = CardSection("Bài được giao", "Nhấp đúp một bài để nộp", _assignments, 210);

        // ── Tin nhắn ──
        _messages.BorderStyle = BorderStyle.None;
        _messages.Dock = DockStyle.Fill;
        _messages.IntegralHeight = false;
        _messages.HorizontalScrollbar = true;
        var messagesCard = CardSection("Tin nhắn từ giáo viên", null, _messages, 0);
        messagesCard.Dock = DockStyle.Fill;

        Controls.Add(messagesCard);
        Controls.Add(assignmentsCard);
        Controls.Add(tiles);
        Controls.Add(_monitorBar);
        Controls.Add(header);

        UpdateState(client.State);
        UpdateHand(client.HandRaised);
        UpdateMonitoring(client.Monitoring);
        RefreshAssignments();
    }

    private static Panel CardSection(string title, string? hint, Control body, int height)
    {
        var outer = new Panel { Dock = DockStyle.Top, Height = height, Padding = new Padding(24, 10, 24, 6) };
        var card = new Panel { Dock = DockStyle.Fill, BackColor = Card, Padding = new Padding(14, 8, 14, 10) };
        var head = new Panel { Dock = DockStyle.Top, Height = 30 };
        head.Controls.Add(new Label { Text = title, Dock = DockStyle.Left, AutoSize = true, Font = new Font("Segoe UI Semibold", 11.5f) });
        if (hint is not null)
            head.Controls.Add(new Label { Text = hint, Dock = DockStyle.Right, AutoSize = true, ForeColor = Muted, Font = new Font("Segoe UI", 9.5f), Padding = new Padding(0, 3, 0, 0) });
        body.BackColor = Card;
        card.Controls.Add(body);
        card.Controls.Add(head);
        outer.Controls.Add(card);
        return outer;
    }

    private ReceivedAssignment? SelectedAssignment() =>
        _assignments.SelectedItems.Count > 0 ? _assignments.SelectedItems[0].Tag as ReceivedAssignment : null;

    // ───── Cập nhật từ AgentTray (đã ở luồng giao diện) ─────

    public void UpdateState(AgentState state)
    {
        string room = (string)_status.Tag!;
        _hello.Text = $"Xin chào, {_client.StudentName}";
        (_status.Text, _statusDot.Tag) = state switch
        {
            AgentState.Connected => ($"Phòng {room} · đã kết nối giáo viên", Color.FromArgb(74, 222, 128)),
            AgentState.Connecting => ($"Phòng {room} · đang kết nối…", Color.FromArgb(250, 204, 21)),
            AgentState.Searching => ($"Phòng {room} · đang tìm máy giáo viên…", Color.FromArgb(250, 204, 21)),
            _ => ($"Phòng {room} · mất kết nối, đang thử lại…", Color.FromArgb(248, 113, 113)),
        };
        _statusDot.Invalidate();
    }

    public void UpdateHand(bool raised)
    {
        _hand.Title = raised ? "Hạ tay" : "Giơ tay";
        _hand.Subtitle = raised ? "Đang chờ giáo viên" : "Gọi giáo viên";
        _hand.Active = raised;
    }

    public void UpdateMonitoring(bool on) => _monitorBar.Visible = on;

    public void RefreshAssignments()
    {
        _assignments.BeginUpdate();
        _assignments.Items.Clear();
        foreach (var a in _client.Assignments)
        {
            var item = new ListViewItem(a.Args.Title) { Tag = a };
            item.SubItems.Add(a.ReceivedAt.ToLocalTime().ToString("HH:mm dd/MM"));
            item.SubItems.Add(a.Args.Due is { } due ? due.ToLocalTime().ToString("HH:mm dd/MM") : "không hạn");
            item.SubItems.Add(_receipts.TryGetValue(a.Args.Id, out var r) ? "✔ " + r : "chưa nộp");
            _assignments.Items.Add(item);
        }
        _assignments.EndUpdate();
    }

    public void OnSubmitted(SubmitOutcome outcome)
    {
        if (outcome.Ok && outcome.Receipt is not null) _receipts[outcome.Assignment.Args.Id] = outcome.Receipt;
        RefreshAssignments();
    }

    public void AddMessage(MessageArgs message)
    {
        string text = (message.Text ?? "").Replace('\n', ' ');
        if (MessageArgs.IsSafeUrl(message.Url)) text += "  🔗 " + message.Url;
        _messages.Items.Insert(0, $"{DateTime.Now:HH:mm}   {text}");
        while (_messages.Items.Count > 100) _messages.Items.RemoveAt(_messages.Items.Count - 1);
    }

    public void ShowHome()
    {
        UpdateState(_client.State);
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        NativeShow.Force(this, NativeShow.SW_SHOW);
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        base.OnFormClosing(e);
    }

    /// <summary>Ô thao tác: vòng tròn màu có biểu tượng, tên và mô tả ngắn.</summary>
    private sealed class Tile : Control
    {
        private readonly string _glyph;
        private readonly Color _color;
        private bool _hover, _active;
        private string _title, _subtitle;

        public Tile(string glyph, string title, string subtitle, Color color)
        {
            (_glyph, _title, _subtitle, _color) = (glyph, title, subtitle, color);
            Dock = DockStyle.Fill;
            Margin = new Padding(6);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleName = title;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Title { get => _title; set { _title = value; AccessibleName = value; Invalidate(); } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Subtitle { get => _subtitle; set { _subtitle = value; Invalidate(); } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Active { get => _active; set { _active = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Page);
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            Color bg = _active ? _color : _hover ? Blend(_color, Color.White, 0.88) : Color.White;
            using (var path = Rounded(rect, 14))
            {
                using var fill = new SolidBrush(bg);
                g.FillPath(fill, path);
                using var pen = new Pen(_active ? _color : Blend(_color, Color.White, 0.7), 1.5f);
                g.DrawPath(pen, path);
            }
            int d = Math.Min(52, Height / 2 - 4);
            var circle = new Rectangle((Width - d) / 2, 12, d, d);
            using (var b = new SolidBrush(_active ? Color.White : _color)) g.FillEllipse(b, circle);
            using (var glyphFont = new Font("Segoe UI Emoji", d * 0.36f, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, _glyph, glyphFont, circle, _active ? _color : Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            using var titleFont = new Font("Segoe UI Semibold", 12f);
            using var subFont = new Font("Segoe UI", 9f);
            var titleRect = new Rectangle(4, circle.Bottom + 6, Width - 8, 26);
            TextRenderer.DrawText(g, _title, titleFont, titleRect, _active ? Color.White : Color.FromArgb(15, 23, 42),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, _subtitle, subFont, new Rectangle(4, titleRect.Bottom, Width - 8, 20),
                _active ? Color.FromArgb(255, 237, 213) : Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
        }

        private static Color Blend(Color a, Color b, double t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

        private static System.Drawing.Drawing2D.GraphicsPath Rounded(Rectangle r, int radius)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
