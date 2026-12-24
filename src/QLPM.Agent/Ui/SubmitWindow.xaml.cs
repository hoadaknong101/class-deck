using QLPM.Core.Agent;
using QLPM.Core.Classroom;
using Visibility = System.Windows.Visibility;

namespace QLPM.Agent;

/// <summary>Cửa sổ nộp bài: chọn bài, ghi tên, chọn file, gửi; hiện mã kiểm tra khi GV đã nhận.</summary>
internal partial class SubmitWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly AgentClient _client;
    private bool _sending, _switching;

    public SubmitWindow(AgentClient client, ReceivedAssignment? preselect, IReadOnlyList<ReceivedAssignment>? assignments = null)
    {
        InitializeComponent();
        _client = client;
        var list = (assignments ?? client.Assignments).ToList();
        AssignmentBox.ItemsSource = list.Select(a => new Item(a)).ToList();
        int index = preselect is null ? 0 : list.FindIndex(a => a.Args.Id == preselect.Args.Id);
        if (list.Count > 0) AssignmentBox.SelectedIndex = Math.Max(0, index);
        Names.Changed += UpdateClosed;
        ShowNames();
        FileList.Items.Clear();
        if (list.Count == 0)
        {
            ShowStatus("Chưa có bài nào được giao.", error: false);
            AddButton.IsEnabled = false;
        }
        UpdateFiles();
        UpdateClosed();
    }

    /// <summary>Điền sẵn các em đã chọn tên cho bài này mà chưa nộp. Bài không có danh sách lớp thì lấy tên gõ gần nhất.</summary>
    private void ShowNames()
    {
        if (Selected is not { } a) return;
        var people = a.NextSubmitters;
        if (people.Count == 0 && a.Args.Roster is null && _client.StudentName != Environment.UserName && !_client.StudentName.Contains(" + ")) people = [new Submitter(_client.StudentName)];
        Names.Show(a.Args.Roster, people);
    }

    /// <summary>Mở từ một bài khác: chuyển sang bài đó, bỏ file đang chọn. Đang gửi thì giữ nguyên.</summary>
    internal void SwitchTo(ReceivedAssignment assignment)
    {
        if (_sending || Selected?.Args.Id == assignment.Args.Id) return;
        Reload(assignment.Args.Id);
    }

    /// <summary>GV đổi hạn, đóng hoặc mở lại bài trong lúc cửa sổ đang mở.</summary>
    internal void OnAssignmentUpdated(ReceivedAssignment assignment)
    {
        if (AssignmentBox.Items.Cast<Item>().All(i => i.Assignment.Args.Id != assignment.Args.Id)) return;
        _switching = true; // vẫn là bài đang soạn: giữ file đã chọn
        try { Reload(Selected?.Args.Id); }
        finally { _switching = false; }
        UpdateClosed();
    }

    private void Reload(string? select)
    {
        var items = _client.Assignments.Select(a => new Item(a)).ToList();
        AssignmentBox.ItemsSource = items;
        AssignmentBox.SelectedItem = items.FirstOrDefault(i => i.Assignment.Args.Id == select) ?? items.FirstOrDefault();
        AddButton.IsEnabled = items.Count > 0;
    }

    private void Assignment_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_switching || !IsInitialized || Selected is null) return;
        FileList.Items.Clear();
        StatusText.Visibility = Visibility.Collapsed;
        ShowNames();
        UpdateFiles();
        UpdateClosed();
    }

    private const string ClosedText = "Giáo viên đã đóng nhận bài này.";

    private void UpdateClosed()
    {
        bool closed = Selected?.Closed == true;
        bool duplicate = Names.People.Count == 2 && Names.Problem is not null;
        SendButton.IsEnabled = Selected is not null && !closed && !_sending && !duplicate;
        AssignmentBox.IsEnabled = Names.IsEnabled = !_sending;
        ForText.Text = Names.People.Count == 0 ? "" : "Bài này nộp cho: " + string.Join(" và ", Names.People.Select(p => p.Name));
        if (closed) ShowStatus(ClosedText, error: true);
        else if (StatusText.Text == ClosedText) StatusText.Visibility = Visibility.Collapsed;
    }

    private ReceivedAssignment? Selected => (AssignmentBox.SelectedItem as Item)?.Assignment;

    private void Add_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Chọn file bài làm", InitialDirectory = Selected?.Folder };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var f in dialog.FileNames)
            if (!FileList.Items.Contains(f)) FileList.Items.Add(f);
        UpdateFiles();
    }

    private void Remove_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        foreach (var item in FileList.SelectedItems.Cast<object>().ToList()) FileList.Items.Remove(item);
        UpdateFiles();
    }

    private void UpdateFiles()
    {
        EmptyFiles.Visibility = FileList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RemoveButton.IsEnabled = FileList.Items.Count > 0;
    }

    private void Close_Click(object sender, System.Windows.RoutedEventArgs e) => Close();

    private async void Send_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var assignment = Selected;
        if (assignment is null) return;
        if (Names.Problem is { } problem) { ShowStatus(problem, error: true); return; }
        if (FileList.Items.Count == 0) { ShowStatus("Hãy chọn ít nhất một file.", error: true); return; }
        _sending = true;
        UpdateClosed();
        ShowStatus("Đang gửi…", error: false);
        SubmitOutcome outcome;
        try
        {
            outcome = await _client.SubmitAsync(assignment.Args.Id, Names.People, FileList.Items.Cast<string>().ToList(), CancellationToken.None);
        }
        catch (Exception ex)
        {
            // async void: lỗi lọt ra đây làm sập cả Agent của HS.
            outcome = new SubmitOutcome(assignment, false, ex.Message, null, false, 0);
        }
        finally { _sending = false; }
        UpdateClosed();
        if (outcome.Ok)
        {
            StatusText.Style = (System.Windows.Style)FindResource("SuccessText");
            StatusText.Text = $"✔ Giáo viên đã nhận bài lúc {DateTime.Now:HH:mm}.\nMã kiểm tra: {outcome.Receipt}\nHãy ghi lại mã này.";
            StatusText.Visibility = Visibility.Visible;
        }
        else
        {
            ShowStatus("Chưa nộp được: " + SubmitErrors.Text(outcome.Error, assignment.Args.MaxSubmitMB), error: true);
        }
    }

    private void ShowStatus(string text, bool error)
    {
        StatusText.Style = (System.Windows.Style)FindResource(error ? "ErrorText" : "HintText");
        StatusText.Text = text;
        StatusText.Visibility = Visibility.Visible;
    }

    private sealed record Item(ReceivedAssignment Assignment)
    {
        public string Label => $"{Assignment.Args.Title} (giao lúc {Assignment.ReceivedAt.ToLocalTime():HH:mm})";
    }
}

/// <summary>Tách tên file và thư mục từ đường dẫn, để em thấy tên file trước.</summary>
internal sealed class PathPart(Func<string, string?> part) : System.Windows.Data.IValueConverter
{
    public static readonly PathPart Name = new(System.IO.Path.GetFileName), Folder = new(System.IO.Path.GetDirectoryName);

    public object? Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => value is string path ? part(path) : null;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
