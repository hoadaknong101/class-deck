using System.Diagnostics;
using QLPM.Core.Agent;
using QLPM.Core.Classroom;

namespace QLPM.Agent;

internal static class FolderOpener
{
    public static void Open(string folder)
    {
        if (Directory.Exists(folder)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}

/// <summary>Thông báo GV vừa giao bài: tiêu đề, hướng dẫn, mở thư mục bài, nộp bài.</summary>
internal sealed class AssignmentForm : Form
{
    public AssignmentForm(ReceivedAssignment assignment, Action<ReceivedAssignment> openSubmit)
    {
        var args = assignment.Args;
        Text = "Bài tập mới từ giáo viên";
        Icon = AppIcon.Window;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 11f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
        layout.Controls.Add(new Label { Text = "📚 " + args.Title, AutoSize = true, MaximumSize = new Size(480, 0), Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 0, 0, 8) });
        if (!string.IsNullOrWhiteSpace(args.Instructions))
            layout.Controls.Add(new Label { Text = args.Instructions, AutoSize = true, MaximumSize = new Size(480, 0), Margin = new Padding(0, 0, 0, 8) });
        string files = args.Files.Count == 0 ? "Không kèm file." : $"{args.Files.Count} file: " + string.Join(", ", args.Files.Select(f => f.Name));
        layout.Controls.Add(new Label { Text = files, AutoSize = true, MaximumSize = new Size(480, 0), ForeColor = Color.DimGray });
        layout.Controls.Add(new Label { Text = "Thư mục bài: " + assignment.Folder, AutoSize = true, MaximumSize = new Size(480, 0), ForeColor = Color.DimGray, Margin = new Padding(0, 4, 0, 4) });
        if (args.Due is { } due)
            layout.Controls.Add(new Label { Text = $"Hạn nộp: {due.ToLocalTime():HH:mm dd/MM}", AutoSize = true, ForeColor = Color.Firebrick });

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 12, 0, 0) };
        var open = new Button { Text = "📂 Mở thư mục bài", AutoSize = true };
        open.Click += (_, _) => FolderOpener.Open(assignment.Folder);
        var submit = new Button { Text = "📤 Nộp bài…", AutoSize = true };
        submit.Click += (_, _) => { Close(); openSubmit(assignment); };
        var close = new Button { Text = "Đóng", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([open, submit, close]);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        CancelButton = close;
    }
}

/// <summary>Cửa sổ nộp bài: chọn bài, ghi tên, chọn file, gửi; hiện mã kiểm tra khi GV đã nhận.</summary>
internal sealed class SubmitForm : Form
{
    private readonly AgentClient _client;
    private readonly ComboBox _assignment = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 460 };
    private readonly TextBox _name = new() { Width = 460 };
    private readonly ListBox _files = new() { Width = 460, Height = 140, SelectionMode = SelectionMode.MultiExtended };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(460, 0), ForeColor = Color.DimGray };
    private readonly Button _send = new() { Text = "📤 Nộp", AutoSize = true };

    public SubmitForm(AgentClient client, ReceivedAssignment? preselect)
    {
        _client = client;
        Text = "Nộp bài cho giáo viên";
        Icon = AppIcon.Window;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10.5f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);

        var list = client.Assignments;
        foreach (var a in list) _assignment.Items.Add(new Item(a));
        int index = preselect is null ? 0 : list.ToList().FindIndex(a => a.Args.Id == preselect.Args.Id);
        if (_assignment.Items.Count > 0) _assignment.SelectedIndex = Math.Max(0, index);
        _name.Text = client.StudentName;

        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
        layout.Controls.Add(new Label { Text = "Bài", AutoSize = true });
        layout.Controls.Add(_assignment);
        layout.Controls.Add(new Label { Text = "Họ tên (và lớp)", AutoSize = true, Margin = new Padding(0, 8, 0, 0) });
        layout.Controls.Add(_name);
        layout.Controls.Add(new Label { Text = "File nộp (tối đa 20 file)", AutoSize = true, Margin = new Padding(0, 8, 0, 0) });
        layout.Controls.Add(_files);
        var fileButtons = new FlowLayoutPanel { AutoSize = true };
        var add = new Button { Text = "Thêm file…", AutoSize = true };
        add.Click += (_, _) => AddFiles();
        var remove = new Button { Text = "Bỏ file đã chọn", AutoSize = true };
        remove.Click += (_, _) => { foreach (var item in _files.SelectedItems.Cast<object>().ToList()) _files.Items.Remove(item); };
        fileButtons.Controls.AddRange([add, remove]);
        layout.Controls.Add(fileButtons);
        layout.Controls.Add(_status);
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        _send.Click += async (_, _) => await SendAsync();
        var close = new Button { Text = "Đóng", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([_send, close]);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        CancelButton = close;
        AcceptButton = _send;
        if (_assignment.Items.Count == 0)
        {
            _status.Text = "Chưa có bài nào được giao.";
            _send.Enabled = add.Enabled = false;
        }
    }

    private ReceivedAssignment? Selected => (_assignment.SelectedItem as Item)?.Assignment;

    private void AddFiles()
    {
        using var dialog = new OpenFileDialog { Multiselect = true, Title = "Chọn file bài làm", InitialDirectory = Selected?.Folder };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        foreach (var f in dialog.FileNames)
            if (!_files.Items.Contains(f)) _files.Items.Add(f);
    }

    private async Task SendAsync()
    {
        var assignment = Selected;
        if (assignment is null) return;
        if (string.IsNullOrWhiteSpace(_name.Text)) { _status.ForeColor = Color.Firebrick; _status.Text = "Hãy ghi họ tên."; return; }
        if (_files.Items.Count == 0) { _status.ForeColor = Color.Firebrick; _status.Text = "Hãy chọn ít nhất một file."; return; }
        _send.Enabled = false;
        _status.ForeColor = Color.DimGray;
        _status.Text = "Đang gửi…";
        var outcome = await _client.SubmitAsync(assignment.Args.Id, _name.Text, _files.Items.Cast<string>().ToList(), CancellationToken.None);
        _send.Enabled = true;
        if (outcome.Ok)
        {
            _status.ForeColor = Color.ForestGreen;
            _status.Text = $"✔ Giáo viên đã nhận bài lúc {DateTime.Now:HH:mm}.\nMã kiểm tra: {outcome.Receipt}\nHãy ghi lại mã này.";
        }
        else
        {
            _status.ForeColor = Color.Firebrick;
            _status.Text = "Chưa nộp được: " + SubmitErrors.Text(outcome.Error, assignment.Args.MaxSubmitMB);
        }
    }

    private sealed record Item(ReceivedAssignment Assignment)
    {
        public override string ToString() => $"{Assignment.Args.Title} (giao lúc {Assignment.ReceivedAt.ToLocalTime():HH:mm})";
    }
}

internal static class SubmitErrors
{
    public static string Text(string? error, int maxMb) => error switch
    {
        "too-large" => $"tổng dung lượng vượt {maxMb} MB.",
        "too-many-files" => "quá 20 file, hãy nén lại thành một file .zip.",
        "bad-file-name" => "tên file không hợp lệ hoặc trùng nhau.",
        "offline" => "mất kết nối với máy giáo viên.",
        "no-ack" => "máy giáo viên không trả lời, thử lại.",
        "unknown-assignment" => "giáo viên không còn nhận bài này.",
        "hash-mismatch" or "file-incomplete" => "file bị lỗi khi gửi, thử lại.",
        "no-file" => "không đọc được file (file đang mở trong chương trình khác?).",
        _ => error ?? "lỗi không rõ.",
    };
}
