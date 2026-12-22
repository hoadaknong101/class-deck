using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using QLPM.Console.Common;
using QLPM.Console.Shell;
using QLPM.Core.Classroom;
using QLPM.Reports;

namespace QLPM.Console.Features.Classes;

/// <summary>
/// Quản lý lớp học (dùng chung mọi phòng máy): thêm/sửa/xóa lớp và khối, nhập danh sách từ vnEdu/Excel, thêm/sửa/xóa học sinh,
/// thêm nhanh nhiều HS, gộp hồ sơ trùng, xuất Excel, xếp máy cho học sinh của lớp trong phòng đang mở (thay trang Học sinh cũ).
/// </summary>
public partial class ClassesPage : HostedPage
{
    private const string All = "Tất cả";
    private readonly ClassBook _book;
    /// <summary>Phòng đang mở (để xếp máy); null khi chưa mở phòng.</summary>
    private readonly Func<IRoomSeating?> _seating;
    private string? _grade; // null = tất cả khối
    private bool _updating;

    public sealed record ClassItem(string? Id, string Title, string Meta, string CountText)
    {
        public bool IsAll => Id is null;
    }
    private sealed record GradeItem(string? Grade, string Label) { public override string ToString() => Label; }
    public sealed record StudentRow(int Number, string ClassId, string StudentId, string? Code, string FullName, string? BirthDate, string? Gender,
        string Grade, string ClassName, string Subject, string SchoolYear, string? Machine)
    {
        public string GradeText => "Khối " + Grade;
    }

    public ClassesPage(ClassBook book, Func<IRoomSeating?> seating)
    {
        InitializeComponent();
        _book = book;
        _seating = seating;
        GenderFilter.Items.Add(All);
        GenderFilter.Items.Add(Genders.Male);
        GenderFilter.Items.Add(Genders.Female);
        GenderFilter.SelectedIndex = 0;
        _book.Changed += OnBookChanged;
        Closed += (_, _) => _book.Changed -= OnBookChanged;
        Reload(null);
    }

    private void OnBookChanged() => Dispatcher.BeginInvoke(() => Reload(SelectedClassId));

    // ───────────── Lọc ─────────────

    private string? Subject => SubjectFilter.SelectedItem is string s && s != All ? s : null;
    private string? Year => YearFilter.SelectedItem is string s && s != All ? s : null;
    private string? Gender => GenderFilter.SelectedItem is string s && s != All ? s : null;
    private string? SelectedClassId => (ClassList.SelectedItem as ClassItem)?.Id;

    private bool Matches(SchoolClass c) =>
        (Subject is null || string.Equals(c.Subject, Subject, StringComparison.OrdinalIgnoreCase))
        && (Year is null || c.SchoolYear == Year)
        && (_grade is null || string.Equals(c.Grade, _grade, StringComparison.OrdinalIgnoreCase));

    /// <summary>Dựng lại bộ lọc, danh sách lớp, thống kê; giữ lựa chọn hiện tại nếu còn.</summary>
    private void Reload(string? selectClassId)
    {
        _updating = true;
        try
        {
            Refill(SubjectFilter, _book.Subjects);
            Refill(YearFilter, _book.SchoolYears);
            var classes = _book.Classes;
            var visible = classes.Where(Matches).ToList();

            var grades = new[] { new GradeItem(null, $"Tất cả khối ({classes.Count(c => MatchesExceptGrade(c))})") }
                .Concat(_book.Grades.Select(g => new GradeItem(g, $"Khối {g} ({classes.Count(c => MatchesExceptGrade(c) && c.Grade == g)})")))
                .ToList();
            GradeFilter.ItemsSource = grades;
            GradeFilter.SelectedItem = grades.FirstOrDefault(g => string.Equals(g.Grade, _grade, StringComparison.OrdinalIgnoreCase)) ?? grades[0];

            var items = new List<ClassItem>
            {
                new(null, $"Tất cả các lớp ({visible.Count} lớp)", "Học sinh của mọi lớp theo bộ lọc hiện tại", visible.Sum(c => c.Students.Count) + " HS"),
            };
            items.AddRange(visible.Select(c => new ClassItem(c.Id, "Lớp " + c.Name,
                string.Join(" • ", new[] { "Khối " + c.Grade, c.Subject, c.SchoolYear, c.Teacher is { } t ? "GV: " + t : null }.Where(s => !string.IsNullOrEmpty(s))),
                c.Students.Count + " HS")));
            ClassList.ItemsSource = items;
            ClassList.SelectedItem = items.FirstOrDefault(i => i.Id == selectClassId) ?? items[0];

            ClassFilter.Items.Clear();
            ClassFilter.Items.Add(new ClassFilterItem(null, "Tất cả các lớp"));
            foreach (var c in visible) ClassFilter.Items.Add(new ClassFilterItem(c.Id, $"Lớp {c.Name} ({c.Students.Count} HS)" + (Subject is null && c.Subject.Length > 0 ? " – " + c.Subject : "")));
            ClassFilter.SelectedItem = ClassFilter.Items.Cast<ClassFilterItem>().FirstOrDefault(i => i.Id == SelectedClassId) ?? ClassFilter.Items[0];

            var students = visible.SelectMany(c => c.Students).ToList();
            StatClasses.Text = visible.Count.ToString();
            StatGrades.Text = visible.Select(c => c.Grade).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString(); // khối có lớp
            StatStudents.Text = students.Count.ToString();
            StatGender.Text = $"Nam: {students.Count(s => s.Gender == Genders.Male)} • Nữ: {students.Count(s => s.Gender == Genders.Female)}";
        }
        finally { _updating = false; }
        ShowStudents();
    }

    private bool MatchesExceptGrade(SchoolClass c) =>
        (Subject is null || string.Equals(c.Subject, Subject, StringComparison.OrdinalIgnoreCase)) && (Year is null || c.SchoolYear == Year);

    private sealed record ClassFilterItem(string? Id, string Text) { public override string ToString() => Text; }

    private static void Refill(ComboBox box, IReadOnlyList<string> values)
    {
        string? current = box.SelectedItem as string;
        box.Items.Clear();
        box.Items.Add(All);
        foreach (var v in values) box.Items.Add(v);
        box.SelectedItem = current is not null && box.Items.Contains(current) ? current : All;
    }

    private void ShowStudents()
    {
        var classes = _book.Classes.Where(Matches).Where(c => SelectedClassId is null || c.Id == SelectedClassId).ToList();
        string q = SearchBox.Text.Trim();
        var rows = new List<StudentRow>();
        var seating = _seating();
        var room = seating?.Entries ?? [];
        foreach (var c in classes)
        {
            var seats = seating is null ? null : ClassSeating.SeatsOf(c, room);
            int n = 0;
            foreach (var s in c.Students)
            {
                n++;
                if (Gender is { } g && s.Gender != g) continue;
                if (q.Length > 0 && !(s.FullName.Contains(q, StringComparison.CurrentCultureIgnoreCase) || (s.Code?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))) continue;
                rows.Add(new StudentRow(n, c.Id, s.Id, s.Code, s.FullName, s.BirthDate, s.Gender, c.Grade, c.Name, c.Subject, c.SchoolYear, seats?.GetValueOrDefault(s.Id)));
            }
        }
        Grid.ItemsSource = rows;
        var one = SelectedClassId is { } id ? _book.Get(id) : null;
        GridTitle.Text = one is not null ? $"{one.Describe()}: {rows.Count} học sinh" : $"Tất cả các lớp: {rows.Count} học sinh";
        bool hasClass = one is not null;
        EditClassButton.IsEnabled = DeleteClassButton.IsEnabled = hasClass;
        AddStudentButton.IsEnabled = QuickAddButton.IsEnabled = _book.Classes.Count > 0;
        MergeButton.IsEnabled = classes.Count > 0;
        ExportButton.IsEnabled = hasClass;
        MachineColumn.Visibility = seating is null ? Visibility.Collapsed : Visibility.Visible;
        if (seating is null)
            SeatHint.Text = "Xếp máy: mở một phòng máy trước (trang Phòng máy) để gắn học sinh với máy.";
        else if (one is null)
            SeatHint.Text = $"Xếp máy cho phòng {seating.RoomId}: chọn một lớp ở danh sách bên trái.";
        else
        {
            int seated = rows.Count(r => r.Machine is not null);
            bool teaching = string.Equals(seating.TeachingClass, one.Name, StringComparison.OrdinalIgnoreCase);
            SeatHint.Text = $"Phòng {seating.RoomId} ({seating.Machines.Count} máy): {seated}/{one.Students.Count} học sinh lớp {one.Name} đã có máy. " +
                            (teaching ? "Đang dạy lớp này: tên học sinh hiện trên ô máy." : $"Lớp đang dạy: {(seating.TeachingClass is { Length: > 0 } t ? t : "chưa đặt")}.");
            TeachButton.Content = teaching ? "Đang dạy lớp này ✓" : "Đặt là lớp đang dạy";
        }
        SeatAutoButton.IsEnabled = TeachButton.IsEnabled = seating is not null && hasClass;
        UpdateRowButtons();
    }

    private void UpdateRowButtons()
    {
        int n = Grid.SelectedItems.Count;
        EditStudentButton.IsEnabled = n == 1;
        DeleteStudentButton.IsEnabled = n > 0;
        bool seatable = _seating() is not null && CurrentClass is not null;
        SeatEditButton.IsEnabled = seatable && n == 1;
        SeatClearButton.IsEnabled = seatable;
    }

    /// <summary>Phòng đổi (mở phòng khác, chỗ ngồi đổi ở nơi khác): hiện lại cột Máy.</summary>
    public void RefreshSeating() => Dispatcher.BeginInvoke(ShowStudents);

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && IsLoaded) Reload(SelectedClassId);
    }

    private void ClassFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ClassFilter.SelectedItem is not ClassFilterItem item) return;
        ClassList.SelectedItem = ((IEnumerable<ClassItem>)ClassList.ItemsSource).FirstOrDefault(i => i.Id == item.Id);
    }

    private void ClassList_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating) return;
        _updating = true;
        ClassFilter.SelectedItem = ClassFilter.Items.Cast<ClassFilterItem>().FirstOrDefault(i => i.Id == SelectedClassId);
        _updating = false;
        ShowStudents();
    }

    private void GradeFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || GradeFilter.SelectedItem is not GradeItem item) return;
        string? grade = item.Grade;
        if (grade == _grade) return;
        _grade = grade;
        Reload(SelectedClassId);
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) ShowStudents();
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateRowButtons();

    private void ResetFilter_Click(object sender, RoutedEventArgs e)
    {
        _updating = true;
        SubjectFilter.SelectedItem = All;
        YearFilter.SelectedItem = All;
        GenderFilter.SelectedItem = All;
        SearchBox.Text = "";
        _grade = null;
        _updating = false;
        Reload(null);
    }

    private void AddGrade_Click(object sender, RoutedEventArgs e)
    {
        var f = new FormDialog(OwnerWindow, "Thêm khối", "Thêm");
        var name = f.AddTextBox("Tên khối", "", "Ví dụ: 5, 10 chuyên", 20);
        f.AddText("Khối 6–12 có sẵn. Khối mới hiện ở dãy chip lọc và khi thêm lớp.", hint: true);
        f.Validate = () => _book.AddGrade(name.Text);
        f.ShowDialog();
    }

    // ───────────── Lớp ─────────────

    private SchoolClass? CurrentClass => SelectedClassId is { } id ? _book.Get(id) : null;

    private void AddClass_Click(object sender, RoutedEventArgs e)
    {
        var c = new SchoolClass
        {
            Grade = _grade ?? "", Subject = Subject ?? _book.Subjects.FirstOrDefault() ?? "Tin học",
            SchoolYear = Year ?? ClassBook.CurrentSchoolYear(DateTime.Now),
        };
        if (EditClass(c, "Thêm lớp", "Thêm lớp")) Reload(c.Id);
    }

    private void EditClass_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentClass is { } c && EditClass(c, $"Sửa lớp {c.Name}", "Lưu")) Reload(c.Id);
    }

    private void ClassList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (CurrentClass is { } c && EditClass(c, $"Sửa lớp {c.Name}", "Lưu")) Reload(c.Id);
    }

    /// <summary>Form lớp; lưu vào sổ khi bấm nút chính. <paramref name="note"/> hiện phía trên (vd. "Nhập 16 HS từ …").</summary>
    private bool EditClass(SchoolClass c, string title, string okText, string? note = null)
    {
        var f = new FormDialog(OwnerWindow, title, okText);
        if (note is not null) f.AddText(note);
        var name = f.AddTextBox("Tên lớp", c.Name, "Ví dụ: 7A1", 40);
        var grade = new ComboBox { IsEditable = true, Text = c.Grade };
        foreach (var g in _book.Grades) grade.Items.Add(g);
        var subjects = _book.Subjects.Concat(["Tin học", "Công nghệ"]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var subject = new ComboBox { IsEditable = true, Text = c.Subject };
        foreach (var s in subjects) subject.Items.Add(s);
        f.AddPair("Khối", grade, "Môn học", subject);
        string now = ClassBook.CurrentSchoolYear(DateTime.Now);
        var year = new ComboBox { IsEditable = true, Text = c.SchoolYear };
        foreach (var y in _book.SchoolYears.Append(now).Append(NextYear(now)).Distinct().OrderDescending()) year.Items.Add(y);
        var teacher = new Wpf.Ui.Controls.TextBox { Text = c.Teacher ?? "", MaxLength = 80, PlaceholderText = "Họ tên GV" };
        f.AddPair("Năm học", year, "Giáo viên (GVCN / GV bộ môn)", teacher);
        var noteBox = f.AddTextBox("Ghi chú", c.Note, "Không bắt buộc", 500);
        name.TextChanged += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(grade.Text) && ClassBook.GradeFromClassName(name.Text) is { } g) grade.Text = g;
        };
        f.Validate = () =>
        {
            c.Name = name.Text;
            c.Grade = grade.Text.Trim().Length > 0 ? grade.Text : ClassBook.GradeFromClassName(name.Text) ?? "";
            c.Subject = subject.Text;
            c.SchoolYear = year.Text.Trim();
            c.Teacher = teacher.Text;
            c.Note = noteBox.Text;
            return _book.SaveClass(c);
        };
        return f.ShowDialog() == true;
    }

    private static string NextYear(string year) => int.TryParse(year[..4], out int y) ? $"{y + 1}-{y + 2}" : year;

    private void DeleteClass_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentClass is not { } c) return;
        if (MessageBox.Show(OwnerWindow!, $"Xóa {c.Describe()} cùng {c.Students.Count} học sinh?\n\nNên Xuất Excel trước nếu còn cần danh sách.",
                "Xóa lớp", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _book.DeleteClass(c.Id);
    }

    // ───────────── Nhập / xuất ─────────────

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Excel (*.xls;*.xlsx)|*.xls;*.xlsx", Title = "Chọn file danh sách lớp (vnEdu hoặc Excel)" };
        if (dialog.ShowDialog(OwnerWindow) == true) ImportFile(dialog.FileName);
    }

    public void ImportFile(string path)
    {
        var result = ClassExcel.Import(path);
        if (result.Error is not null) { Warn(result.Error); return; }
        string? last = null;
        foreach (var imported in result.Classes)
        {
            var target = new SchoolClass
            {
                Name = imported.Name ?? "",
                Grade = (imported.Name is { } n ? ClassBook.GradeFromClassName(n) : null) ?? _grade ?? "",
                Subject = Subject ?? _book.Subjects.FirstOrDefault() ?? "Tin học",
                SchoolYear = imported.SchoolYear ?? Year ?? ClassBook.CurrentSchoolYear(DateTime.Now),
                Teacher = imported.Teacher,
            };
            string note = $"Đọc được {imported.Students.Count} học sinh từ \"{Path.GetFileName(path)}\"" +
                          $" (Nam {imported.Students.Count(s => s.Gender == Genders.Male)}, Nữ {imported.Students.Count(s => s.Gender == Genders.Female)})." +
                          (result.Warnings.Count > 0 ? "\n\nLưu ý:\n" + string.Join("\n", result.Warnings.Take(6)) : "") +
                          "\n\nKiểm tra tên lớp, khối, môn và năm học rồi bấm Nhập. Chỉ lấy mã HS, họ tên, ngày sinh, giới tính (không lấy địa chỉ, điện thoại).";
            // Form trước, ghi sau: SaveClass chạy khi bấm Nhập. Lớp trùng (tên + môn + năm học) thì hỏi thay hay gộp.
            var f = new FormDialog(OwnerWindow, "Nhập danh sách lớp", "Nhập");
            f.AddText(note);
            var name = f.AddTextBox("Tên lớp", target.Name, "Ví dụ: 7A1", 40);
            var grade = new ComboBox { IsEditable = true, Text = target.Grade };
            foreach (var g in _book.Grades) grade.Items.Add(g);
            var subject = new ComboBox { IsEditable = true, Text = target.Subject };
            foreach (var s in _book.Subjects.Concat(["Tin học", "Công nghệ"]).Distinct(StringComparer.OrdinalIgnoreCase)) subject.Items.Add(s);
            f.AddPair("Khối", grade, "Môn học", subject);
            var year = new ComboBox { IsEditable = true, Text = target.SchoolYear };
            foreach (var y in _book.SchoolYears.Append(ClassBook.CurrentSchoolYear(DateTime.Now)).Distinct()) year.Items.Add(y);
            var teacher = new Wpf.Ui.Controls.TextBox { Text = target.Teacher ?? "", MaxLength = 80 };
            f.AddPair("Năm học", year, "Giáo viên", teacher);
            SchoolClass? saved = null;
            f.Validate = () =>
            {
                string? g = grade.Text.Trim().Length > 0 ? grade.Text : ClassBook.GradeFromClassName(name.Text);
                var existing = _book.Find(name.Text, subject.Text, year.Text.Trim());
                var cls = existing ?? target;
                cls.Name = name.Text;
                cls.Grade = g ?? "";
                cls.Subject = subject.Text;
                cls.SchoolYear = year.Text.Trim();
                cls.Teacher = teacher.Text.Trim().Length > 0 ? teacher.Text : cls.Teacher;
                bool replace = true;
                if (existing is not null && existing.Students.Count > 0)
                {
                    var answer = MessageBox.Show(f,
                        $"Đã có {existing.Describe()} với {existing.Students.Count} học sinh.\n\n" +
                        "Có = THAY bằng danh sách mới.\nKhông = GỘP: cập nhật HS trùng mã (hoặc trùng họ tên + ngày sinh), thêm HS mới.",
                        "Lớp đã có", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                    if (answer == MessageBoxResult.Cancel) return "Đã hủy.";
                    replace = answer == MessageBoxResult.Yes;
                }
                ClassBook.Merge(cls, imported.Students, replace);
                saved = cls;
                return _book.SaveClass(cls);
            };
            if (f.ShowDialog() == true) last = saved?.Id;
        }
        if (last is not null)
        {
            _grade = null;
            ResetSelectionTo(last);
        }
    }

    private void ResetSelectionTo(string classId)
    {
        _updating = true;
        SubjectFilter.SelectedItem = All;
        YearFilter.SelectedItem = All;
        _updating = false;
        Reload(classId);
    }

    private void Template_Click(object sender, RoutedEventArgs e) => SaveExcel("Mau-danh-sach-lop.xlsx", path => ClassExcel.Export(path, null));

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentClass is { } c) SaveExcel(ExamLibrary.SafeFileName($"Danh sach lop {c.Name} {c.Subject} {c.SchoolYear}") + ".xlsx", path => ClassExcel.Export(path, c));
    }

    private void SaveExcel(string fileName, Action<string> write)
    {
        var dialog = new SaveFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", FileName = fileName };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        try
        {
            write(dialog.FileName);
            Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Warn("Không ghi/mở được file (file có đang mở trong Excel không?): " + ex.Message);
        }
    }

    // ───────────── Xếp máy (phòng đang mở) ─────────────

    private void SaveSeats(IRoomSeating seating, SchoolClass c, IReadOnlyDictionary<string, string> seats)
    {
        try { seating.Save(ClassSeating.Replace(seating.Entries, c, seats)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn("Không lưu được chỗ ngồi: " + ex.Message); }
        ShowStudents();
    }

    private void SeatAuto_Click(object sender, RoutedEventArgs e)
    {
        if (_seating() is not { } seating || CurrentClass is not { } c) return;
        if (seating.Machines.Count == 0) { Warn($"Phòng {seating.RoomId} chưa có máy nào trong danh sách."); return; }
        var seats = ClassSeating.SeatsOf(c, seating.Entries);
        var next = ClassSeating.AutoAssign(c, seats, seating.Machines);
        int added = next.Count - seats.Count;
        if (added == 0 && seats.Count == c.Students.Count && c.Students.Count > 0)
        {
            MessageBox.Show(OwnerWindow!, "Học sinh nào cũng đã có máy.", "Xếp máy", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SaveSeats(seating, c, next);
        int left = c.Students.Count - next.Count;
        if (left > 0) Warn($"Đã xếp {added} học sinh. Còn {left} học sinh chưa có máy vì phòng hết máy trống.");
    }

    private void SeatEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_seating() is not { } seating || CurrentClass is not { } c || Grid.SelectedItem is not StudentRow row) return;
        var seats = ClassSeating.SeatsOf(c, seating.Entries);
        var names = c.Students.ToDictionary(s => s.Id, s => s.FullName);
        const string None = "(không xếp máy)";
        var items = new List<string> { None };
        items.AddRange(seating.Machines.Select(m =>
            seats.FirstOrDefault(kv => string.Equals(kv.Value, m, StringComparison.OrdinalIgnoreCase)).Key is { } who && who != row.StudentId
                ? $"{m}  –  {names.GetValueOrDefault(who)}" : m));
        var f = new FormDialog(OwnerWindow, $"Chọn máy cho {row.FullName}", "Lưu");
        string current = row.Machine ?? None;
        var box = f.AddCombo($"Máy trong phòng {seating.RoomId}", items, items.FirstOrDefault(i => i == current || i.StartsWith(current + "  –", StringComparison.Ordinal)) ?? None, editable: false);
        f.AddText("Máy đã có bạn khác của lớp thì hai em đổi chỗ cho nhau.", hint: true);
        string? chosen = null;
        f.Validate = () =>
        {
            chosen = box.SelectedItem is string s && s != None ? s.Split("  –")[0] : null;
            return null;
        };
        if (f.ShowDialog() != true) return;
        SaveSeats(seating, c, ClassSeating.Move(seats, row.StudentId, chosen));
    }

    private void SeatClear_Click(object sender, RoutedEventArgs e)
    {
        if (_seating() is not { } seating || CurrentClass is not { } c) return;
        var seats = ClassSeating.SeatsOf(c, seating.Entries);
        var selected = Grid.SelectedItems.OfType<StudentRow>().Select(r => r.StudentId).ToList();
        string who = selected.Count == 0 ? $"cả lớp {c.Name}" : selected.Count == 1 ? "học sinh đang chọn" : $"{selected.Count} học sinh đang chọn";
        if (MessageBox.Show(OwnerWindow!, $"Bỏ máy đã xếp của {who} (phòng {seating.RoomId})?", "Bỏ xếp máy",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (selected.Count == 0) seats.Clear();
        else foreach (var id in selected) seats.Remove(id);
        SaveSeats(seating, c, seats);
    }

    private void Teach_Click(object sender, RoutedEventArgs e)
    {
        if (_seating() is not { } seating || CurrentClass is not { } c) return;
        // lớp này phải có mặt trong danh sách của phòng thì tên HS mới hiện trên ô máy
        SaveSeats(seating, c, ClassSeating.SeatsOf(c, seating.Entries));
        seating.SetTeachingClass(c.Name);
        ShowStudents();
    }

    // ───────────── Học sinh ─────────────

    /// <summary>Lớp để thêm HS: lớp đang chọn; "Tất cả" thì hỏi lớp trong form.</summary>
    private void AddStudent_Click(object sender, RoutedEventArgs e) => EditStudent(null);

    private void EditStudent_Click(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is StudentRow row) EditStudent(row);
    }

    private void Grid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is StudentRow row) EditStudent(row);
    }

    private void EditStudent(StudentRow? row)
    {
        var classes = _book.Classes;
        if (classes.Count == 0) { Warn("Chưa có lớp nào. Bấm Thêm lớp hoặc Nhập từ Excel / vnEdu trước."); return; }
        string? classId = row?.ClassId ?? SelectedClassId;
        var cls = classes.FirstOrDefault(c => c.Id == classId);
        var student = row is null ? new ClassStudent() : cls?.Students.FirstOrDefault(s => s.Id == row.StudentId)?.Clone();
        if (student is null) return;

        var f = new FormDialog(OwnerWindow, row is null ? "Thêm học sinh" : "Sửa thông tin học sinh", row is null ? "Thêm" : "Lưu");
        var name = f.AddTextBox("Họ và tên", student.FullName, "Ví dụ: Nguyễn Văn An", 100);
        var code = new Wpf.Ui.Controls.TextBox { Text = student.Code ?? "", MaxLength = 40, PlaceholderText = "Mã vnEdu / mã định danh" };
        var birth = new Wpf.Ui.Controls.TextBox { Text = student.BirthDate ?? "", MaxLength = 10, PlaceholderText = "dd/mm/yyyy" };
        f.AddPair("Mã học sinh", code, "Ngày sinh", birth);
        var gender = new ComboBox();
        foreach (var g in new[] { "", Genders.Male, Genders.Female }) gender.Items.Add(g);
        gender.SelectedItem = student.Gender ?? "";
        var classBox = new ComboBox();
        var classItems = classes.Select(c => new ClassFilterItem(c.Id, $"Lớp {c.Name} – {c.Subject} {c.SchoolYear}")).ToList();
        foreach (var i in classItems) classBox.Items.Add(i);
        classBox.SelectedItem = classItems.FirstOrDefault(i => i.Id == classId) ?? classItems[0];
        f.AddPair("Giới tính", gender, "Lớp", classBox);
        var note = f.AddTextBox("Ghi chú", student.Note, "Không bắt buộc", 500);
        f.Validate = () =>
        {
            student.FullName = name.Text;
            student.Code = code.Text;
            student.BirthDate = birth.Text.Trim().Length == 0 ? null : ClassBook.NormalizeDate(birth.Text) ?? birth.Text;
            student.Gender = gender.SelectedItem as string is { Length: > 0 } gs ? gs : null;
            student.Note = note.Text;
            if (student.Validate() is { } error) return error;
            if (classBox.SelectedItem is not ClassFilterItem target || _book.Get(target.Id!) is not { } dest) return "Chưa chọn lớp.";
            if (dest.Students.Any(s => s.Id != student.Id && ClassBook.SameStudent(s, student) && !string.IsNullOrEmpty(s.Code) && s.Code == student.Code))
                return $"Lớp {dest.Name} đã có học sinh mã {student.Code}.";
            // chuyển lớp: bỏ khỏi lớp cũ
            if (cls is not null && row is not null && cls.Id != dest.Id)
            {
                cls.Students.RemoveAll(s => s.Id == student.Id);
                if (_book.SaveClass(cls) is { } e1) return e1;
            }
            int index = dest.Students.FindIndex(s => s.Id == student.Id);
            if (index >= 0) dest.Students[index] = student; else dest.Students.Add(student);
            return _book.SaveClass(dest);
        };
        f.ShowDialog();
    }

    private void QuickAdd_Click(object sender, RoutedEventArgs e)
    {
        var classes = _book.Classes;
        if (classes.Count == 0) return;
        var f = new FormDialog(OwnerWindow, "Thêm nhanh nhiều học sinh", "Thêm", 640);
        var classBox = f.AddCombo("Lớp", [], null, editable: false);
        var classItems = classes.Select(c => new ClassFilterItem(c.Id, $"Lớp {c.Name} – {c.Subject} {c.SchoolYear} ({c.Students.Count} HS)")).ToList();
        foreach (var i in classItems) classBox.Items.Add(i);
        classBox.SelectedItem = classItems.FirstOrDefault(i => i.Id == SelectedClassId) ?? classItems[0];
        var text = f.AddMultiline("Danh sách (mỗi dòng một học sinh)", "");
        f.AddText("Dán từ Excel (các cột cách bằng Tab) hoặc gõ: Họ tên; Ngày sinh; Giới tính; Mã HS. Chỉ cần họ tên, các cột khác tự nhận theo dạng dữ liệu. " +
                  "Học sinh trùng mã (hoặc trùng họ tên + ngày sinh) với HS đã có sẽ được cập nhật, không thêm trùng.", hint: true);
        f.Validate = () =>
        {
            var (students, errors) = ClassBook.ParseQuickList(text.Text);
            if (errors.Count > 0) return string.Join("\n", errors.Take(5));
            if (students.Count == 0) return "Chưa có học sinh nào.";
            if (classBox.SelectedItem is not ClassFilterItem target || _book.Get(target.Id!) is not { } dest) return "Chưa chọn lớp.";
            var (added, updated) = ClassBook.Merge(dest, students, replace: false);
            if (_book.SaveClass(dest) is { } error) return error;
            MessageBox.Show(f, $"Đã thêm {added} học sinh" + (updated > 0 ? $", cập nhật {updated} học sinh đã có" : "") + $" vào lớp {dest.Name}.",
                "Thêm nhanh", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        };
        f.ShowDialog();
    }

    private void Merge_Click(object sender, RoutedEventArgs e)
    {
        var classes = _book.Classes.Where(Matches).Where(c => SelectedClassId is null || c.Id == SelectedClassId).ToList();
        var found = classes.Select(c => (Class: c, Groups: ClassBook.FindDuplicates(c))).Where(x => x.Groups.Count > 0).ToList();
        if (found.Count == 0) { MessageBox.Show(OwnerWindow!, "Không có hồ sơ trùng.", "Gộp hồ sơ trùng", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        var lines = found.SelectMany(x => x.Groups.Select(g => $"Lớp {x.Class.Name}: " + string.Join(" = ", g.Select(s => s.FullName + (s.Code is { } code ? $" ({code})" : "")))));
        if (MessageBox.Show(OwnerWindow!, "Các nhóm hồ sơ trùng (cùng mã, hoặc cùng họ tên + ngày sinh):\n\n" + string.Join("\n", lines.Take(15)) +
                (lines.Count() > 15 ? $"\n… và {lines.Count() - 15} nhóm khác" : "") +
                "\n\nGộp mỗi nhóm thành một hồ sơ (giữ hồ sơ đầu, điền thông tin còn thiếu từ hồ sơ sau)?",
                "Gộp hồ sơ trùng", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        int removed = 0;
        foreach (var (c, _) in found)
        {
            removed += ClassBook.MergeDuplicates(c);
            if (_book.SaveClass(c) is { } error) { Warn(error); return; }
        }
        MessageBox.Show(OwnerWindow!, $"Đã gộp, bỏ {removed} hồ sơ trùng.", "Gộp hồ sơ trùng", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void DeleteStudent_Click(object sender, RoutedEventArgs e)
    {
        var rows = Grid.SelectedItems.OfType<StudentRow>().ToList();
        if (rows.Count == 0) return;
        string who = rows.Count == 1 ? rows[0].FullName : $"{rows.Count} học sinh";
        if (MessageBox.Show(OwnerWindow!, $"Xóa {who} khỏi danh sách lớp?", "Xóa học sinh", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        foreach (var group in rows.GroupBy(r => r.ClassId))
        {
            if (_book.Get(group.Key) is not { } c) continue;
            var ids = group.Select(r => r.StudentId).ToHashSet();
            c.Students.RemoveAll(s => ids.Contains(s.Id));
            if (_book.SaveClass(c) is { } error) { Warn(error); return; }
        }
    }

    private void Warn(string text) => MessageBox.Show(OwnerWindow!, text, "QLPM", MessageBoxButton.OK, MessageBoxImage.Warning);
}
