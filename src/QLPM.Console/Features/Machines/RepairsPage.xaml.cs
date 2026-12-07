using System.IO;
using System.Windows;
using QLPM.Core.Admin;
using QLPM.Console.Shell;

namespace QLPM.Console.Features.Machines;

/// <summary>Sổ sửa chữa của phòng: ghi lỗi theo máy, cập nhật trạng thái và cách xử lý.</summary>
public partial class RepairsPage : HostedPage
{
    private readonly RepairBook _book;
    private RepairEntry? _editing;

    public sealed record RepairRow(RepairEntry Entry)
    {
        public string Machine => Entry.Machine;
        public string Category => Entry.Category;
        public string Issue => Entry.Issue + (string.IsNullOrWhiteSpace(Entry.Action) ? "" : "\n→ " + Entry.Action);
        public bool IsOpen => Entry.IsOpen;
        public string StatusText => RepairStatus.Label(Entry.Status);
        public string ReportedText => Entry.ReportedAt.ToLocalTime().ToString("dd/MM/yyyy");
        public string FixedText => Entry.FixedAt?.ToLocalTime().ToString("dd/MM/yyyy") ?? "";
    }

    private sealed record StatusItem(string Value, string Text) { public override string ToString() => Text; }

    public RepairsPage(RepairBook book, IEnumerable<string> machines)
    {
        InitializeComponent();
        _book = book;
        foreach (var m in machines.Order(StringComparer.OrdinalIgnoreCase)) MachineBox.Items.Add(m);
        foreach (var c in RepairCategories.All) CategoryBox.Items.Add(c);
        foreach (var s in new[] { RepairStatus.Open, RepairStatus.InProgress, RepairStatus.Fixed }) StatusBox.Items.Add(new StatusItem(s, RepairStatus.Label(s)));
        CategoryBox.SelectedIndex = 0;
        book.Changed += OnChanged;
        Closed += (_, _) => book.Changed -= OnChanged;
        Refresh();
    }

    /// <summary>Mở biểu mẫu ghi lỗi mới cho các máy (từ menu chuột phải hoặc trang Thiết bị).</summary>
    public void StartNew(IReadOnlyList<string> machines)
    {
        ClearForm();
        MachineBox.Text = string.Join(", ", machines);
        IssueInput.Focus();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Refresh);

    private void Filter_Changed(object sender, RoutedEventArgs e) => Refresh();

    private void Refresh()
    {
        if (Grid is null || SearchBox is null) return;
        string q = SearchBox.Text.Trim();
        var all = _book.All;
        var rows = all.Where(e => (ShowAll.IsChecked == true || e.IsOpen)
                                  && (q.Length == 0 || $"{e.Machine} {e.Issue} {e.Category} {e.Action}".Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Select(e => new RepairRow(e)).ToList();
        Grid.ItemsSource = rows;
        int open = all.Count(e => e.IsOpen);
        SummaryText.Text = all.Count == 0 ? "Sổ trống. Ghi lỗi ở khung bên phải, hoặc bấm chuột phải vào máy ở trang Phòng máy → Ghi sổ sửa chữa."
            : $"{open} lỗi chưa sửa xong trên {all.Where(e => e.IsOpen).Select(e => e.Machine).Distinct(StringComparer.OrdinalIgnoreCase).Count()} máy · tổng {all.Count} mục";
        if (_editing is not null && rows.FirstOrDefault(r => r.Entry.Id == _editing.Id) is { } row) Grid.SelectedItem = row;
    }

    private void Grid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (Grid.SelectedItem is not RepairRow row) return;
        _editing = row.Entry;
        FormTitle.Text = "Cập nhật lỗi";
        MachineBox.Text = row.Entry.Machine;
        MachineBox.IsEnabled = false;
        CategoryBox.SelectedItem = RepairCategories.All.Contains(row.Entry.Category) ? row.Entry.Category : RepairCategories.All[^1];
        IssueInput.Text = row.Entry.Issue;
        ReporterInput.Text = row.Entry.ReportedBy ?? "";
        StatusBox.SelectedItem = StatusBox.Items.OfType<StatusItem>().First(s => s.Value == row.Entry.Status);
        ActionInput.Text = row.Entry.Action ?? "";
        EditOnly.Visibility = DeleteButton.Visibility = NewButton.Visibility = Visibility.Visible;
        SaveButton.Content = "Lưu";
        ErrorText.Text = "";
    }

    private void ClearForm()
    {
        _editing = null;
        Grid.SelectedItem = null;
        FormTitle.Text = "Ghi lỗi mới";
        MachineBox.IsEnabled = true;
        MachineBox.Text = "";
        IssueInput.Text = ReporterInput.Text = ActionInput.Text = "";
        CategoryBox.SelectedIndex = 0;
        EditOnly.Visibility = DeleteButton.Visibility = NewButton.Visibility = Visibility.Collapsed;
        SaveButton.Content = "Ghi vào sổ";
        ErrorText.Text = "";
    }

    private void New_Click(object sender, RoutedEventArgs e) => ClearForm();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        string issue = IssueInput.Text.Trim();
        if (issue.Length == 0) { ErrorText.Text = "Nhập mô tả lỗi."; return; }
        string category = CategoryBox.SelectedItem as string ?? RepairCategories.Hardware;
        try
        {
            if (_editing is { } old)
            {
                string status = (StatusBox.SelectedItem as StatusItem)?.Value ?? old.Status;
                _book.Update(old.Id, x => x with
                {
                    Issue = issue,
                    Category = category,
                    Status = status,
                    ReportedBy = string.IsNullOrWhiteSpace(ReporterInput.Text) ? null : ReporterInput.Text.Trim(),
                    Action = string.IsNullOrWhiteSpace(ActionInput.Text) ? null : ActionInput.Text.Trim(),
                });
            }
            else
            {
                var machines = MachineBox.Text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (machines.Count == 0) { ErrorText.Text = "Chọn hoặc nhập tên máy (nhiều máy cách nhau bằng dấu phẩy)."; return; }
                foreach (var m in machines) _book.Add(m, issue, category, ReporterInput.Text);
                ClearForm();
            }
        }
        catch (ArgumentException ex)
        {
            ErrorText.Text = ex.Message switch
            {
                "bad-machine" => "Tên máy không hợp lệ.",
                "bad-issue" => "Mô tả lỗi trống hoặc quá dài.",
                _ => "Không lưu được: " + ex.Message,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorText.Text = "Không ghi được sổ: " + ex.Message;
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_editing is not { } entry) return;
        if (MessageBox.Show(OwnerWindow!, $"Xóa mục \"{entry.Issue}\" của máy {entry.Machine} khỏi sổ?", "QLPM",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _book.Remove(entry.Id);
        ClearForm();
    }
}
