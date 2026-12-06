using QLPM.Core.Agent;
using QLPM.Core.Classroom;

namespace QLPM.Agent;

/// <summary>
/// Cửa sổ làm bài thi / bình chọn. Câu hỏi và lựa chọn được xáo trên từng máy (nếu GV bật);
/// câu trả lời luôn ghi theo chỉ số gốc. Mỗi lần chọn là lưu tạm lên máy GV.
/// </summary>
internal sealed class QuizForm : Form
{
    private readonly AgentClient _client;
    private readonly QuizSession _session;
    private readonly TextBox _name = new() { Width = 260 };
    private readonly Label _timer = new() { AutoSize = true, Font = new Font("Segoe UI", 14f, FontStyle.Bold), ForeColor = Color.Firebrick };
    private readonly Label _progress = new() { AutoSize = true, ForeColor = Color.DimGray };
    private readonly Button _submit = new() { AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
    private readonly Dictionary<string, List<(ButtonBase Button, int Original)>> _choices = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private bool _done;

    private bool IsPoll => _session.Args.Mode == QuizModes.Poll;

    public QuizForm(AgentClient client, QuizSession session)
    {
        _client = client;
        _session = session;
        var args = session.Args;
        Text = (IsPoll ? "Bình chọn: " : "Bài thi: ") + args.Title;
        Icon = AppIcon.Window;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 11.5f);
        MinimizeBox = false;
        ControlBox = IsPoll; // bài thi: không có nút đóng, chỉ nộp
        if (IsPoll) { Width = 640; Height = 480; }
        else WindowState = FormWindowState.Maximized;

        var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 10, 12, 6), WrapContents = true };
        header.Controls.Add(new Label { Text = args.Title, AutoSize = true, Font = new Font("Segoe UI", 14f, FontStyle.Bold), Margin = new Padding(0, 2, 24, 0) });
        header.Controls.Add(new Label { Text = "Họ tên:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        _name.Text = client.StudentName;
        header.Controls.Add(_name);
        if (!IsPoll) header.Controls.Add(_timer);
        header.Controls.Add(_progress);

        var body = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16, 8, 16, 8),
        };
        var rng = new Random();
        var questions = args.ShuffleQuestions && !IsPoll ? args.Questions.OrderBy(_ => rng.Next()).ToList() : args.Questions;
        int number = 0;
        foreach (var q in questions)
        {
            number++;
            var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 14) };
            string points = IsPoll || q.Points == 1 ? "" : $" ({q.Points:0.##} điểm)";
            string multi = q.Multiple ? " — chọn tất cả đáp án đúng" : "";
            box.Controls.Add(new Label { Text = (IsPoll ? "" : $"Câu {number}{points}{multi}: ") + q.Text, AutoSize = true, MaximumSize = new Size(1100, 0), Font = new Font(Font, FontStyle.Bold) });
            var order = Enumerable.Range(0, q.Choices.Count).ToList();
            if (args.ShuffleChoices && !IsPoll) order = order.OrderBy(_ => rng.Next()).ToList();
            var list = new List<(ButtonBase, int)>();
            var group = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(16, 4, 0, 0) };
            for (int i = 0; i < order.Count; i++)
            {
                string label = $"{(char)('A' + i)}. {q.Choices[order[i]]}";
                ButtonBase button = q.Multiple
                    ? new CheckBox { Text = label, AutoSize = true, MaximumSize = new Size(1060, 0) }
                    : new RadioButton { Text = label, AutoSize = true, MaximumSize = new Size(1060, 0) };
                if (session.Answers.TryGetValue(q.Id, out var saved) && saved.Contains(order[i]))
                {
                    if (button is CheckBox c) c.Checked = true; else ((RadioButton)button).Checked = true;
                }
                if (button is CheckBox cb) cb.CheckedChanged += (_, _) => Changed();
                else ((RadioButton)button).CheckedChanged += (_, _) => Changed();
                group.Controls.Add(button);
                list.Add((button, order[i]));
            }
            box.Controls.Add(group);
            body.Controls.Add(box);
            _choices[q.Id] = list;
        }

        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(12, 6, 12, 10), FlowDirection = FlowDirection.RightToLeft };
        _submit.Text = IsPoll ? "Gửi" : "📤 Nộp bài";
        _submit.Click += async (_, _) => await SubmitAsync(confirm: !IsPoll);
        footer.Controls.Add(_submit);

        Controls.Add(body);
        Controls.Add(footer);
        Controls.Add(header);

        _tick.Tick += (_, _) => UpdateTimer();
        if (!IsPoll) { _tick.Start(); UpdateTimer(); }
        UpdateProgress();
        FormClosing += (_, e) =>
        {
            // Bài thi chỉ đóng khi đã nộp (Alt+F4 cũng không đóng được).
            if (!_done && !IsPoll && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        };
        client.QuizFinished += OnFinished;
        FormClosed += (_, _) => { client.QuizFinished -= OnFinished; _tick.Dispose(); };
    }

    private Dictionary<string, List<int>> Collect() =>
        _choices.Select(kv => (kv.Key, Picked: kv.Value.Where(c => c.Button is CheckBox { Checked: true } or RadioButton { Checked: true }).Select(c => c.Original).OrderBy(i => i).ToList()))
            .Where(x => x.Picked.Count > 0).ToDictionary(x => x.Key, x => x.Picked);

    private void Changed()
    {
        if (_done) return;
        UpdateProgress();
        _client.SaveQuizAnswers(_session.Args.Id, _name.Text, Collect());
    }

    private void UpdateProgress() => _progress.Text = IsPoll ? "" : $"Đã làm {Collect().Count}/{_choices.Count} câu";

    private void UpdateTimer()
    {
        if (_session.EndsAt is not { } ends) return;
        var left = ends - DateTimeOffset.UtcNow;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        _timer.Text = $"⏱ {(int)left.TotalMinutes:00}:{left.Seconds:00}";
    }

    private async Task SubmitAsync(bool confirm)
    {
        if (_done) return;
        if (string.IsNullOrWhiteSpace(_name.Text)) { MessageBox.Show(this, "Hãy ghi họ tên trước khi nộp.", Text); _name.Focus(); return; }
        var answers = Collect();
        if (IsPoll && answers.Count == 0) { MessageBox.Show(this, "Hãy chọn một lựa chọn.", Text); return; }
        if (confirm)
        {
            int missing = _choices.Count - answers.Count;
            string text = missing > 0 ? $"Còn {missing} câu chưa làm. Vẫn nộp bài?" : "Nộp bài? Sau khi nộp không sửa được nữa.";
            if (MessageBox.Show(this, text, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        }
        _submit.Enabled = false;
        await _client.SubmitQuizAsync(_session.Args.Id, _name.Text, answers, CancellationToken.None);
    }

    private void OnFinished(QuizOutcome outcome)
    {
        if (outcome.Session != _session) return;
        BeginInvoke(() =>
        {
            _done = true;
            _tick.Stop();
            string text = outcome.Error == "queued"
                ? "Đã nộp. Bài sẽ được gửi tới giáo viên khi có kết nối lại."
                : !outcome.Ok ? "Nộp không thành công: " + outcome.Error
                : IsPoll ? "Đã gửi bình chọn. Cảm ơn!"
                : outcome.Score is { } s ? $"Đã nộp bài. Điểm: {s:0.##}/{outcome.MaxScore:0.##}" : "Đã nộp bài.";
            MessageBox.Show(this, text, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        });
    }
}
