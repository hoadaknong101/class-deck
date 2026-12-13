using QLPM.Core.Agent;
using QLPM.Core.Classroom;
using Visibility = System.Windows.Visibility;

namespace QLPM.Agent;

/// <summary>Cửa sổ nộp bài: chọn bài, ghi tên, chọn file, gửi; hiện mã kiểm tra khi GV đã nhận.</summary>
internal partial class SubmitWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly AgentClient _client;

    public SubmitWindow(AgentClient client, ReceivedAssignment? preselect, IReadOnlyList<ReceivedAssignment>? assignments = null)
    {
        InitializeComponent();
        _client = client;
        var list = (assignments ?? client.Assignments).ToList();
        AssignmentBox.ItemsSource = list.Select(a => new Item(a)).ToList();
        int index = preselect is null ? 0 : list.FindIndex(a => a.Args.Id == preselect.Args.Id);
        if (list.Count > 0) AssignmentBox.SelectedIndex = Math.Max(0, index);
        NameBox.Text = client.StudentName;
        FileList.Items.Clear();
        if (list.Count == 0)
        {
            ShowStatus("Chưa có bài nào được giao.", error: false);
            SendButton.IsEnabled = AddButton.IsEnabled = false;
        }
        UpdateFiles();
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
        if (string.IsNullOrWhiteSpace(NameBox.Text)) { ShowStatus("Hãy ghi họ tên.", error: true); NameBox.Focus(); return; }
        if (FileList.Items.Count == 0) { ShowStatus("Hãy chọn ít nhất một file.", error: true); return; }
        SendButton.IsEnabled = false;
        ShowStatus("Đang gửi…", error: false);
        SubmitOutcome outcome;
        try
        {
            outcome = await _client.SubmitAsync(assignment.Args.Id, NameBox.Text, FileList.Items.Cast<string>().ToList(), CancellationToken.None);
        }
        catch (Exception ex)
        {
            // async void: lỗi lọt ra đây làm sập cả Agent của HS.
            outcome = new SubmitOutcome(assignment, false, ex.Message, null, false, 0);
        }
        finally { SendButton.IsEnabled = true; }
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
