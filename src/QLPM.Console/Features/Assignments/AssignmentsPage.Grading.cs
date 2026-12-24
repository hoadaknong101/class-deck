using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Reports;
using QLPM.Ui;

namespace QLPM.Console.Features.Assignments;

/// <summary>Phần chấm và trả bài của trang Giao bài (specs/001-giao-bai, đợt D).</summary>
public partial class AssignmentsPage
{
    private readonly GradePanel _grading;
    private bool _isGrading, _moving, _returning;
    private int _gradeIndex; // vị trí dòng đang chấm trong bảng, để sang em kế khi bộ lọc đã giấu dòng đó

    private bool InGroup(DetailItem row) => (_group == AssignmentGroups.None || row.Groups.HasFlag(_group)) && GradeFilter.SelectedIndex switch
    {
        1 => row.GradeState == AssignmentGrading.Ungraded,
        2 => row.GradeState is AssignmentGrading.Graded or AssignmentGrading.Changed or AssignmentGrading.ReturnFailed,
        3 => row.GradeState == AssignmentGrading.Returned,
        4 => row.HasNewerWork,
        _ => true,
    };

    private void GradeFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (!_ready) return;
        _view.Refresh();
        RefreshDetail();
    }

    private void UpdateGrade(AssignmentRecord record, IReadOnlyList<GradeTarget> targets, DetailItem row, string key) =>
        row.UpdateGrade(targets.FirstOrDefault(t => t.Key == key), HolderOf(record, row), record.Args.MaxSubmitMB);

    // ───────────── Khung chấm ─────────────

    private void Grade_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        if (_isGrading) { if (_grading.Save()) ShowGrading(false); return; }
        if (record.Roster.Count > 0 && !_byStudent) ByStudentOption.IsChecked = true; // bài có danh sách lớp thì chấm theo em
        var row = Grid.SelectedItem as DetailItem ?? Grid.Items.OfType<DetailItem>().FirstOrDefault();
        if (row is null) return;
        ShowGrading(true);
        Select(row);
        ShowTarget(record, row);
        Dispatcher.BeginInvoke(_grading.FocusScore, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void ShowGrading(bool on)
    {
        _isGrading = on;
        GradeHost.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) _grading.Clear();
        GradeButton.Content = on ? "Đóng khung chấm" : "Chấm bài";
        // Nhường chỗ cho bảng và khung chấm: các nút theo dõi, thu bài hiện lại khi đóng khung
        var other = on ? Visibility.Collapsed : Visibility.Visible;
        StatsPanel.Visibility = CollectButton.Visibility = RemindButton.Visibility = ResendButton.Visibility = CloseButton.Visibility = FolderButton.Visibility
            = MoreButton.Visibility = NoteText.Visibility = TimeColumn.Visibility = FilesColumn.Visibility = ReceiptColumn.Visibility = other;
        GradeColumn.Width = on ? new DataGridLength(1, DataGridLengthUnitType.Star) : 170; // cột File đang ẩn, cột Chấm lấp phần còn lại
        if (on) StatAll.IsChecked = true; // dải số đã ẩn thì không được lọc ngầm
        UpdateLayoutWidths();
    }

    private void ShowTarget(AssignmentRecord record, DetailItem row)
    {
        if (!_grading.Save()) // điểm em trước chưa đúng: ở lại em đó
        {
            if (Grid.Items.OfType<DetailItem>().FirstOrDefault(r => r.GradeKey == _grading.TargetKey) is { } old) Select(old);
            return;
        }
        record = _book.Get(record.Args.Id) ?? record; // vừa lưu xong
        if (AssignmentGrading.Targets(record, DateTimeOffset.UtcNow).FirstOrDefault(t => t.Key == row.GradeKey) is not { } target) return;
        _gradeIndex = Grid.Items.IndexOf(row);
        _grading.Show(record, target);
    }

    private void Select(DetailItem row)
    {
        _moving = true;
        try
        {
            Grid.UnselectAll();
            Grid.SelectedItem = row;
            Grid.ScrollIntoView(row);
        }
        finally { _moving = false; }
    }

    private void GoToRow(int step)
    {
        if (Current is not { } record) return;
        int at = Grid.Items.OfType<DetailItem>().ToList().FindIndex(r => r.GradeKey == _grading.TargetKey);
        // Em vừa chấm có thể đã rời bộ lọc "Chưa chấm": em kế đã dồn lên đúng chỗ đó
        int next = at >= 0 ? at + step : step > 0 ? _gradeIndex : _gradeIndex - 1;
        if (next < 0 || next >= Grid.Items.Count || Grid.Items[next] is not DetailItem row) { RefreshDetail(); _grading.FocusScore(); return; }
        Select(row);
        ShowTarget(record, row);
        RefreshDetail();
        _grading.FocusScore();
    }

    // ───────────── Trả bài ─────────────

    private static string UnitOf(AssignmentRecord record) => record.Roster.Count > 0 ? "em" : "máy";

    /// <summary>Khóa của các dòng đang chọn, null khi không chọn dòng nào.</summary>
    private HashSet<string>? SelectedKeys() =>
        Grid.SelectedItems.Count == 0 || _isGrading && Grid.SelectedItems.Count == 1 ? null // đang chấm thì một dòng chọn chỉ là em đang chấm
        : Grid.SelectedItems.Cast<DetailItem>().Select(r => r.GradeKey).Where(k => k.Length > 0).ToHashSet();

    private IReadOnlyList<ReturnPlan> PlanReturn(AssignmentRecord record, HashSet<string> online)
    {
        var old = _host.MachinesWithout(online, AgentCaps.Assignments3).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var machines = online.ToDictionary(m => m, m => new ReturnMachine(!old.Contains(m), _host.IsInExam(m)), StringComparer.OrdinalIgnoreCase);
        return AssignmentReturns.Plan(record, _book.All, machines, _roomId, DateTimeOffset.UtcNow, SelectedKeys() is { Count: > 0 } keys ? keys : null);
    }

    private void RefreshReturnActions(AssignmentRecord record, HashSet<string> online, string? wrongRoom)
    {
        var plans = PlanReturn(record, online);
        bool some = SelectedKeys() is { Count: > 0 };
        GradeButton.IsEnabled = _rows.Count > 0;
        ReturnButton.Content = _returning ? "Đang trả bài…" : some && plans.Count > 0 ? $"Trả bài {plans.Count} {UnitOf(record)}" : "Trả bài";
        ReturnButton.IsEnabled = plans.Count > 0 && !_returning;
        ReturnButton.ToolTip = plans.Count == 0 ? some ? "Các dòng đang chọn chưa được chấm." : "Không có kết quả nào chưa trả."
            : wrongRoom ?? "Gửi điểm, nhận xét, file đã chữa về máy các em vừa nộp";

        var session = _returns.Session;
        bool open = session?.AssignmentId == record.Args.Id;
        ByNameButton.Visibility = record.Roster.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ByNameButton.Content = open ? "Dừng nhận theo tên" : "Nhận theo tên";
        bool graded = record.Grades.Any(g => !g.IsEmpty && g.Key.StartsWith("hs:", StringComparison.Ordinal));
        ByNameButton.IsEnabled = open || graded && _roomId is not null;
        ByNameButton.ToolTip = open ? "Máy học sinh đóng danh sách tên" : _roomId is null ? "Chưa mở phòng." : graded ? "Các em chọn tên trên máy bất kỳ để xem kết quả, dùng cho buổi sau" : "Chưa có em nào được chấm.";
        ByNameBar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open) return;
        int got = session!.Roster.Count(r => record.Grade(AssignmentGrading.StudentKey(r.No)) is { ReturnedRevision: > 0, ReturnError: null } g && g.ReturnedRevision == g.Revision);
        ByNameText.Text = $"Đang cho nhận bài theo tên: {got}/{session.Roster.Count} em đã nhận.";
    }

    private async void Return_Click(object sender, RoutedEventArgs e)
    {
        if (!_grading.Save() || Current is not { } record || _returning) return;
        var plans = PlanReturn(record, Online(record));
        if (plans.Count == 0) return;
        string unit = UnitOf(record);
        var ready = plans.Where(p => p.Machine is not null).ToList();
        var blocked = plans.Where(p => p.Machine is null).ToList();
        string Reason(ReturnPlan p) => AssignmentStatus.ErrorText(p.Reason, record.Args.MaxSubmitMB);
        int ungraded = AssignmentGrading.Targets(record, DateTimeOffset.UtcNow).Count(t => !t.IsGraded);
        string text = (ready.Count > 0 ? $"Trả kết quả bài \"{record.Args.Title}\" cho {ready.Count} {unit} ngay bây giờ?" : $"Chưa trả ngay được cho {unit} nào.") + "\n\n"
            + (ready.Count > 0 ? $"Kết quả hiện trên máy các em vừa nộp. Chỉ trả khi {(record.ClassName is { Length: > 0 } c ? "lớp " + c : "các em")} còn ngồi ở máy." : "")
            + (blocked.Count > 0 ? $"\n\n{blocked.Count} {unit} chưa nhận được: " + string.Join(", ", blocked.GroupBy(Reason).Select(g => $"{g.Count()} {unit} {g.Key}")) + "." : "")
            + (ungraded > 0 ? $"\n\n{ungraded} {unit} chưa chấm." : "");
        var details = blocked.Select(p => $"{(p.Target.Name.Length > 0 ? p.Target.Name : p.Target.Machine)}: {Reason(p)}").ToList();
        bool byName = record.Roster.Count > 0 && record.Grades.Any(g => !g.IsEmpty && g.Key.StartsWith("hs:", StringComparison.Ordinal));
        bool now;
        if (ready.Count > 0 && byName)
        {
            if (FluentMessageBox.Choose(OwnerWindow, "Trả bài", text, $"Trả bài {ready.Count} {unit}", "Nhận theo tên", details) is not { } choice) return;
            now = choice;
        }
        else if (ready.Count > 0)
        {
            if (!FluentMessageBox.Confirm(OwnerWindow, "Trả bài", text, $"Trả bài {ready.Count} {unit}", details: details, enterConfirms: false)) return;
            now = true;
        }
        else if (byName)
        {
            if (!FluentMessageBox.Confirm(OwnerWindow, "Trả bài", text, "Nhận theo tên", details: details, enterConfirms: false)) return;
            now = false;
        }
        else { FluentMessageBox.ShowList(OwnerWindow, "Trả bài", text, details); return; }
        if (!now) { await OpenByName(record); return; }

        _returning = true;
        RefreshDetail();
        int ok = 0;
        try { ok = await _returns.ReturnAsync(record.Args.Id, ready); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail("Trả bài", ex); }
        finally { _returning = false; }
        if (record.Args.Id == _currentId)
            Note(ok == ready.Count ? $"Đã trả bài cho {ok} {unit} lúc {DateTime.Now:HH:mm}." : $"Đã trả bài cho {ok}/{ready.Count} {unit}. Cột Chấm ghi lý do của các dòng còn lại, bấm Trả bài để gửi lại.");
        else RefreshAll();
    }

    // ───────────── Nhận theo tên ─────────────

    private string? HolderOf(AssignmentRecord record, DetailItem row) =>
        _byStudent && _returns.Session is { } session && session.AssignmentId == record.Args.Id && int.TryParse(row.Number, out int no) && session.Holders.TryGetValue(no, out var machine) ? machine : null;

    private async void ByName_Click(object sender, RoutedEventArgs e)
    {
        if (!_grading.Save() || Current is not { } record) return;
        if (_returns.Session?.AssignmentId == record.Args.Id) await _returns.CloseAsync();
        else await OpenByName(record);
    }

    private async Task OpenByName(AssignmentRecord record)
    {
        string text = $"Mọi máy trực tuyến sẽ hiện danh sách tên của {(record.ClassName is { Length: > 0 } c ? "lớp " + c : "bài này")}. Tiếp tục?\n\nMỗi em chọn tên mình trên máy đang ngồi để xem điểm. Máy vào phòng sau cũng hiện danh sách này, cho tới khi anh/chị bấm Dừng.";
        if (_returns.Session is { } other && other.AssignmentId != record.Args.Id) text += $"\n\nBài \"{_book.Get(other.AssignmentId)?.Args.Title}\" đang cho nhận theo tên sẽ dừng.";
        var online = _host.OnlineMachines();
        int old = _host.MachinesWithout(online, AgentCaps.Assignments3).Count;
        if (old > 0) text += $"\n\n{old} máy cần cài bản mới nên không hiện danh sách.";
        if (!FluentMessageBox.Confirm(OwnerWindow, "Nhận theo tên", text, "Cho nhận theo tên", enterConfirms: false)) return;
        string? error = await _returns.OpenAsync(record.Args.Id, online.Where(m => !_host.IsInExam(m)).ToList());
        if (error is not null) Change("Nhận theo tên", () => error);
        RefreshAll();
    }

    private async void ByNameStop_Click(object sender, RoutedEventArgs e) => await _returns.CloseAsync();

    private async void RowRelease_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } record && Grid.SelectedItem is DetailItem row && HolderOf(record, row) is { } machine) await _returns.ReleaseAsync(machine);
    }

    // ───────────── Bảng điểm ─────────────

    private void ExportGrades_Click(object sender, RoutedEventArgs e)
    {
        if (!_grading.Save() || Current is not { } record) return;
        var dialog = new SaveFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", FileName = GradeExcel.SuggestedName(record), Title = "Xuất bảng điểm" };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        try { GradeExcel.Write(dialog.FileName, record, DateTimeOffset.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FluentMessageBox.Show(OwnerWindow, "Không ghi được bảng điểm. Nếu file đang mở trong Excel, hãy đóng lại rồi xuất lần nữa.\n\n" + ex.Message, "Xuất bảng điểm", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        Note($"Đã xuất bảng điểm: {dialog.FileName}");
    }
}
