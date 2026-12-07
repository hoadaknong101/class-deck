using System.Diagnostics;
using System.IO;
using System.Windows;
using QLPM.Reports;
using QLPM.Console.Shell;

namespace QLPM.Console.Features.Reports;

/// <summary>Nội dung GV chọn đưa vào báo cáo.</summary>
public sealed record ReportOptions(DateTimeOffset? From, DateTimeOffset? To, bool Machines, bool Inventory, bool Repairs, bool Students,
    bool Assignments, bool Quizzes, bool Audit);

/// <summary>Trang Báo cáo: chọn khoảng thời gian và các mục, ghi file Excel.</summary>
public partial class ReportPage : HostedPage
{
    private readonly string _room;
    private readonly Func<ReportOptions, ReportData> _build;
    private bool _syncing;

    private static readonly string[] Ranges = ["Hôm nay", "7 ngày qua", "Tháng này", "Tháng trước", "Học kỳ (5 tháng qua)", "Toàn bộ", "Tự chọn ngày"];

    public ReportPage(string room, Func<ReportOptions, ReportData> build)
    {
        InitializeComponent();
        _room = room;
        _build = build;
        foreach (var r in Ranges) RangeBox.Items.Add(r);
        RangeBox.SelectedIndex = 1;
    }

    private void Range_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var today = DateTime.Today;
        (DateTime? from, DateTime? to) = RangeBox.SelectedIndex switch
        {
            0 => (today, today),
            1 => (today.AddDays(-6), today),
            2 => (new DateTime(today.Year, today.Month, 1), today),
            3 => (new DateTime(today.Year, today.Month, 1).AddMonths(-1), new DateTime(today.Year, today.Month, 1).AddDays(-1)),
            4 => (today.AddMonths(-5), today),
            5 => ((DateTime?)null, (DateTime?)null),
            _ => (FromPicker.SelectedDate ?? today.AddDays(-6), ToPicker.SelectedDate ?? today),
        };
        _syncing = true;
        FromPicker.SelectedDate = from;
        ToPicker.SelectedDate = to;
        FromPicker.IsEnabled = ToPicker.IsEnabled = RangeBox.SelectedIndex != 5;
        _syncing = false;
    }

    private void Date_Changed(object? sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!_syncing && RangeBox.SelectedIndex != Ranges.Length - 1) RangeBox.SelectedIndex = Ranges.Length - 1;
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        DateTime? from = RangeBox.SelectedIndex == 5 ? null : FromPicker.SelectedDate;
        DateTime? to = RangeBox.SelectedIndex == 5 ? null : ToPicker.SelectedDate;
        if (from is { } f && to is { } t && f > t) { StatusText.Text = "Ngày bắt đầu phải trước ngày kết thúc."; return; }
        var options = new ReportOptions(
            from is { } a ? new DateTimeOffset(a) : null,
            to is { } b ? new DateTimeOffset(b.AddDays(1)) : null, // hết ngày cuối
            IncMachines.IsChecked == true, IncInventory.IsChecked == true, IncRepairs.IsChecked == true, IncStudents.IsChecked == true,
            IncAssignments.IsChecked == true, IncQuizzes.IsChecked == true, IncAudit.IsChecked == true);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Excel (*.xlsx)|*.xlsx",
            FileName = $"Bao-cao-{_room}-{DateTime.Now:yyyyMMdd-HHmm}.xlsx",
        };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        ExportButton.IsEnabled = false;
        try
        {
            ReportWorkbook.Write(dialog.FileName, _build(options));
            StatusText.Text = $"Đã lưu {dialog.FileName}";
            Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "Không ghi được file (file có đang mở trong Excel không?): " + ex.Message;
        }
        finally
        {
            ExportButton.IsEnabled = true;
        }
    }
}
