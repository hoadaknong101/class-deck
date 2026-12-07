using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using QLPM.Core.Admin;
using QLPM.Reports;
using QLPM.Console.Shell;

namespace QLPM.Console.Features.Classroom;

/// <summary>Trang Học sinh: danh sách theo lớp gắn với máy; Console hiện tên HS trên ô máy theo lớp đang dạy.</summary>
public partial class StudentsPage : HostedPage
{
    private const string AllClasses = "Tất cả các lớp";
    private readonly StudentList _list;
    private readonly Func<IReadOnlyList<string>> _machines;
    private readonly Func<string> _currentClass;
    private readonly ObservableCollection<StudentEdit> _rows = [];
    private readonly ICollectionView _view;
    private readonly string _room;
    private bool _dirty;

    /// <summary>Một dòng đang sửa trên bảng.</summary>
    public sealed class StudentEdit : INotifyPropertyChanged
    {
        private int? _number;
        private string _fullName = "", _studentCode = "", _className = "", _machine = "", _note = "";
        public int? Number { get => _number; set { _number = value; Raise(); } }
        public string FullName { get => _fullName; set { _fullName = value ?? ""; Raise(); } }
        public string StudentCode { get => _studentCode; set { _studentCode = value ?? ""; Raise(); } }
        public string ClassName { get => _className; set { _className = value ?? ""; Raise(); } }
        public string Machine { get => _machine; set { _machine = value ?? ""; Raise(); } }
        public string Note { get => _note; set { _note = value; Raise(); } }

        public static StudentEdit From(StudentEntry e) => new()
        {
            Number = e.Number, FullName = e.FullName, StudentCode = e.StudentCode ?? "", ClassName = e.ClassName ?? "", Machine = e.Machine ?? "",
        };

        public StudentEntry ToEntry() => new(FullName, StudentCode, ClassName, Machine, Number);

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    public StudentsPage(string room, StudentList list, Func<IReadOnlyList<string>> machines, Func<string> currentClass)
    {
        InitializeComponent();
        _room = room;
        _list = list;
        _machines = machines;
        _currentClass = currentClass;
        foreach (var e in list.All) _rows.Add(StudentEdit.From(e));
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = o => o is StudentEdit s && (SelectedClass() is not { } c || string.Equals(s.ClassName, c, StringComparison.OrdinalIgnoreCase));
        Grid.ItemsSource = _view;
        FillClasses(string.IsNullOrWhiteSpace(currentClass()) ? null : currentClass());
        UpdateNotes();
    }

    private string? SelectedClass() => ClassFilter?.SelectedItem is string c && c != AllClasses ? c : null;

    private void FillClasses(string? select)
    {
        var classes = _rows.Select(r => r.ClassName.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        ClassFilter.Items.Clear();
        ClassFilter.Items.Add(AllClasses);
        foreach (var c in classes) ClassFilter.Items.Add(c);
        ClassFilter.SelectedItem = classes.FirstOrDefault(c => string.Equals(c, select, StringComparison.OrdinalIgnoreCase)) ?? AllClasses;
    }

    private void ClassFilter_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        _view?.Refresh();
        UpdateNotes();
    }

    private void MarkDirty()
    {
        _dirty = true;
        SaveButton.IsEnabled = true;
        UpdateNotes();
    }

    /// <summary>Ghi chú từng dòng (máy không có trong phòng, trùng máy) và dòng tóm tắt.</summary>
    private void UpdateNotes()
    {
        var known = _machines().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dup = _rows.Where(r => r.Machine.Length > 0).GroupBy(r => (r.ClassName.ToUpperInvariant(), r.Machine.ToUpperInvariant()))
            .Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        foreach (var r in _rows)
            r.Note = r.FullName.Trim().Length == 0 ? "Thiếu họ tên (dòng sẽ bị bỏ khi lưu)"
                : dup.Contains(r) ? "Trùng máy với học sinh khác cùng lớp"
                : r.Machine.Length > 0 && known.Count > 0 && !known.Contains(r.Machine) ? "Máy chưa từng vào phòng này"
                : "";
        string? cls = SelectedClass();
        int shown = cls is null ? _rows.Count : _rows.Count(r => string.Equals(r.ClassName, cls, StringComparison.OrdinalIgnoreCase));
        int seated = _rows.Count(r => r.Machine.Length > 0 && (cls is null || string.Equals(r.ClassName, cls, StringComparison.OrdinalIgnoreCase)));
        string teaching = _currentClass();
        SummaryText.Text = _rows.Count == 0
            ? "Chưa có học sinh. Bấm Nhập từ Excel… để đọc danh sách lớp, hoặc gõ thẳng vào dòng trống cuối bảng."
            : $"{shown} học sinh{(cls is null ? "" : " lớp " + cls)}, {seated} đã có máy" + (_dirty ? " · có thay đổi chưa lưu" : "") +
              $" · tên HS hiện trên ô máy theo lớp đang dạy ({(string.IsNullOrWhiteSpace(teaching) ? "chưa chọn: nhập ô Lớp ở trang Phòng máy" : teaching)}).";
    }

    private void Grid_CellEditEnding(object? sender, System.Windows.Controls.DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction == System.Windows.Controls.DataGridEditAction.Commit) Dispatcher.BeginInvoke(MarkDirty);
    }

    private void Grid_InitializingNewItem(object sender, System.Windows.Controls.InitializingNewItemEventArgs e)
    {
        if (e.NewItem is StudentEdit s)
        {
            s.ClassName = SelectedClass() ?? _currentClass();
            s.Number = _rows.Where(r => string.Equals(r.ClassName, s.ClassName, StringComparison.OrdinalIgnoreCase) && r != s).Select(r => r.Number ?? 0).DefaultIfEmpty(0).Max() + 1;
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", Title = "Chọn file danh sách học sinh" };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        StudentExcel.ImportResult result;
        try { result = StudentExcel.Import(dialog.FileName, SelectedClass() ?? NullIfEmpty(_currentClass())); }
        catch (IOException ex) { Warn("Không mở được file: " + ex.Message); return; }
        if (result.Error is not null) { Warn(result.Error); return; }

        var classes = result.Students.Select(s => s.ClassName ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int replaced = _rows.Count(r => classes.Contains(r.ClassName, StringComparer.OrdinalIgnoreCase));
        string classText = string.Join(", ", classes.Select(c => c.Length == 0 ? "(không ghi lớp)" : c));
        string message = $"Đọc được {result.Students.Count} học sinh, lớp {classText}." +
                         (replaced > 0 ? $"\n\n{replaced} học sinh đang có của lớp này sẽ được thay bằng danh sách mới." : "") +
                         (result.Warnings.Count > 0 ? "\n\nLưu ý:\n" + string.Join("\n", result.Warnings.Take(8)) : "") +
                         (classes.Contains("") ? "\n\nFile không có cột Lớp: nhập ô Lớp ở trang Phòng máy (hoặc chọn lớp ở đây) trước khi nhập để ghi lớp cho cả danh sách." : "") +
                         "\n\nNhập danh sách này?";
        if (MessageBox.Show(OwnerWindow!, message, "Nhập danh sách học sinh", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        foreach (var r in _rows.Where(r => classes.Contains(r.ClassName, StringComparer.OrdinalIgnoreCase)).ToList()) _rows.Remove(r);
        foreach (var s in result.Students) _rows.Add(StudentEdit.From(s));
        FillClasses(classes.Count == 1 && classes[0].Length > 0 ? classes[0] : null);
        Save();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        string? cls = SelectedClass();
        var rows = _rows.Where(r => cls is null || string.Equals(r.ClassName, cls, StringComparison.OrdinalIgnoreCase)).Select(r => r.ToEntry()).ToList();
        SaveExcel($"Danh-sach-HS-{cls ?? _room}.xlsx", path => StudentExcel.Export(path, rows));
    }

    private void Template_Click(object sender, RoutedEventArgs e) => SaveExcel("Mau-danh-sach-HS.xlsx", path => StudentExcel.Export(path, []));

    private void SaveExcel(string fileName, Action<string> write)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", FileName = fileName };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        try
        {
            write(dialog.FileName);
            Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn("Không ghi được file (file có đang mở trong Excel không?): " + ex.Message);
        }
    }

    private void AutoAssign_Click(object sender, RoutedEventArgs e)
    {
        var machines = _machines().Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (machines.Count == 0) { Warn("Phòng chưa có máy nào trong danh sách."); return; }
        string? cls = SelectedClass();
        var targets = _rows.Where(r => cls is null || string.Equals(r.ClassName, cls, StringComparison.OrdinalIgnoreCase)).ToList();
        var assigned = StudentList.AutoAssign(targets.Select(r => r.ToEntry()).ToList(), machines);
        int changed = 0;
        for (int i = 0; i < targets.Count; i++)
        {
            if (targets[i].Machine.Length == 0 && assigned[i].Machine is { } m) { targets[i].Machine = m; changed++; }
        }
        if (changed == 0) { Warn("Không còn học sinh nào chưa có máy (hoặc đã hết máy trống)."); return; }
        MarkDirty();
    }

    private void DeleteRows_Click(object sender, RoutedEventArgs e)
    {
        var selected = Grid.SelectedItems.OfType<StudentEdit>().ToList();
        if (selected.Count == 0) return;
        if (MessageBox.Show(OwnerWindow!, $"Xóa {selected.Count} học sinh khỏi danh sách?", "QLPM", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        foreach (var s in selected) _rows.Remove(s);
        MarkDirty();
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        Grid.CommitEdit();
        try
        {
            _list.ReplaceAll(_rows.Where(r => r.FullName.Trim().Length > 0).Select(r => r.ToEntry()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn("Không lưu được danh sách: " + ex.Message);
            return;
        }
        // nạp lại để thấy đúng dữ liệu đã lưu (gộp khoảng trắng, bỏ dòng trống)
        string? cls = SelectedClass();
        _rows.Clear();
        foreach (var s in _list.All) _rows.Add(StudentEdit.From(s));
        FillClasses(cls);
        _dirty = false;
        SaveButton.IsEnabled = false;
        UpdateNotes();
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private void Warn(string text) => MessageBox.Show(OwnerWindow!, text, "QLPM", MessageBoxButton.OK, MessageBoxImage.Warning);
}
