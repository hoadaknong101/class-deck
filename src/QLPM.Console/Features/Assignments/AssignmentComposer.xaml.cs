using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using QLPM.Core.Admin;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Ui;

namespace QLPM.Console.Features.Assignments;

/// <summary>File kèm trong form. <see cref="Name"/> là tên gửi cho học sinh, khác tên trên đĩa khi nhân bản từ bản chép.</summary>
public sealed record AttachedFile(string Path, string Name, long Size)
{
    public string SizeText => FormatSize(Size);

    public static string FormatSize(long bytes) => bytes < 1 << 20 ? $"{Math.Ceiling(bytes / 1024.0):0} KB" : $"{bytes / 1048576.0:0.0} MB";
}

/// <summary>Bài soạn xong: file kèm đã nằm trong kho riêng của bài, danh sách máy đã chốt.</summary>
public sealed record ComposeResult(AssignmentArgs Args, string? ClassName, bool CloseAtDue, IReadOnlyList<string> Machines, string? ClassId = null,
    IReadOnlyList<AssignmentStudent>? Roster = null);

/// <summary>Form soạn bài mới hoặc nhân bản. Chỉ nhập liệu; trang Giao bài lưu và gửi.</summary>
public partial class AssignmentComposer : UserControl
{
    private const int MaxClassName = 40;
    private readonly AssignmentBook _book;
    private readonly AssignmentsPage.IHost _host;
    private readonly ObservableCollection<AttachedFile> _files = [];
    private readonly string _initial;
    private bool _givingOther, _busy;

    private sealed record ClassItem(string Name, string Display, string Id);

    /// <param name="source">Bài để nhân bản, null là bài mới.</param>
    public AssignmentComposer(AssignmentBook book, AssignmentsPage.IHost host, AssignmentRecord? source)
    {
        InitializeComponent();
        _book = book;
        _host = host;
        FileList.ItemsSource = _files;
        foreach (var c in host.Classes()) ClassInput.Items.Add(new ClassItem(c.Name, c.Describe(), c.Id));
        TitleInput.Text = source?.Args.Title ?? host.DefaultTitle;
        ClassInput.Text = host.DefaultClassName;
        if (source is not null)
        {
            HeadingText.Text = "Nhân bản bài";
            InstructionsInput.Text = source.Args.Instructions ?? "";
            MaxSubmitInput.Text = source.Args.MaxSubmitMB.ToString();
            if (book.FilePaths(source) is { } paths)
                foreach (var (path, file) in paths.Zip(source.Args.Files)) _files.Add(new AttachedFile(path, file.Name, new FileInfo(path).Length));
            else ShowError(FilesError, "Không còn bản chép file kèm của bài này. Hãy thêm lại file.");
        }
        ClassInput.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => UpdateClassHint()));
        ClassInput.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(UpdateClassHint);
        UpdateClassHint();
        Due.KindChanged += () => CloseAtDueInput.Visibility = Due.HasDue ? Visibility.Visible : Visibility.Collapsed;
        _files.CollectionChanged += (_, _) => UpdateFilesHint();
        UpdateFilesHint();
        (host.SelectedMachines().Count > 0 ? SelectedOption : WholeRoomOption).IsChecked = true;
        UpdateTargets(givingOther: false);
        _initial = Snapshot();
        RoutedEventHandler? first = null;
        first = (_, _) => { Loaded -= first; TitleInput.Focus(); TitleInput.SelectAll(); }; // chỉ lần đầu: quay lại trang thì giữ con trỏ
        Loaded += first;
    }

    public event Action<ComposeResult>? Submitted;
    public event Action? Cancelled;

    /// <summary>GV đã gõ gì khác lúc mở form chưa.</summary>
    public bool IsDirty => Snapshot() != _initial;

    private string Snapshot() => string.Join('\n', TitleInput.Text, ClassInput.Text, InstructionsInput.Text, MaxSubmitInput.Text, Due.Snapshot,
        CloseAtDueInput.IsChecked, string.Join('|', _files.Select(f => f.Path)));

    // ───────────── Lớp ─────────────

    /// <summary>
    /// Lớp đang chọn, hoặc lớp duy nhất có đúng tên đã gõ. Hai lớp cùng tên thì không đoán: <paramref name="ambiguous"/>.
    /// </summary>
    private SchoolClass? FindClass(out bool ambiguous)
    {
        string name = ClassInput.Text.Trim();
        var same = _host.Classes().Where(c => string.Equals(c.Name.Trim(), name, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var picked = ClassInput.SelectedItem is ClassItem item ? same.FirstOrDefault(c => c.Id == item.Id) : null;
        ambiguous = picked is null && same.Count > 1;
        return picked ?? (same.Count == 1 ? same[0] : null);
    }

    private void UpdateClassHint()
    {
        int count = FindClass(out bool ambiguous)?.Students.Count ?? 0;
        ClassHint.Text = ambiguous ? "Có nhiều lớp cùng tên này. Chọn một lớp trong danh sách để theo dõi theo từng em."
            : count > 0 ? $"{count} học sinh. Các em chọn tên khi nhận bài, bảng theo dõi liệt kê theo từng em."
            : "Lớp chưa có danh sách học sinh thì theo dõi theo máy.";
    }

    // ───────────── Máy nhận ─────────────

    private IReadOnlyList<string> Targets() => SelectedOption.IsChecked == true ? _host.SelectedMachines() : _host.OnlineMachines();

    /// <summary>Gọi khi máy vào, ra, đổi máy đang chọn hoặc bắt đầu, kết thúc giao bài khác.</summary>
    public void UpdateTargets(bool givingOther)
    {
        _givingOther = givingOther;
        var online = _host.OnlineMachines();
        var selected = _host.SelectedMachines();
        WholeRoomOption.Content = $"Cả phòng ({online.Count} máy trực tuyến)";
        SelectedOption.Content = $"Máy đang chọn ({selected.Count})";
        SelectedOption.IsEnabled = selected.Count > 0;
        var targets = Targets();
        MachinesText.Text = string.Join(", ", targets.Order(StringComparer.OrdinalIgnoreCase));
        // Máy đang chọn vừa tắt hết thì khóa nút chứ không tự chuyển sang cả phòng: tránh giao rộng hơn ý GV
        string? blocked = _host.CurrentRoomId is null ? "Chưa mở phòng."
            : online.Count == 0 ? "Không có máy trực tuyến."
            : targets.Count == 0 ? "Không còn máy nào đang chọn. Chọn lại máy hoặc chọn Cả phòng."
            : givingOther ? "Đang giao bài khác, chờ xong rồi giao tiếp."
            : null;
        GiveButton.Content = _busy ? "Đang chuẩn bị file…" : targets.Count == 0 ? "Giao bài" : $"Giao cho {targets.Count} máy";
        GiveButton.IsEnabled = blocked is null && !_busy;
        GiveButton.ToolTip = blocked;
        BlockedText.Text = blocked ?? "";
    }

    private void Scope_Checked(object sender, RoutedEventArgs e)
    {
        if (_host is not null) UpdateTargets(_givingOther);
    }

    // ───────────── File kèm ─────────────

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Chọn file gửi kèm" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) AddFiles(dialog.FileNames);
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        ShowError(FilesError, null);
        foreach (var path in paths)
        {
            if (_files.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
            try { _files.Add(new AttachedFile(path, Path.GetFileName(path), new FileInfo(path).Length)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError(FilesError, CannotRead(Path.GetFileName(path))); }
        }
    }

    private void RemoveFiles_Click(object sender, RoutedEventArgs e)
    {
        foreach (var file in FileList.SelectedItems.Cast<AttachedFile>().ToList()) _files.Remove(file);
        ShowError(FilesError, null);
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e) => RemoveFilesButton.IsEnabled = FileList.SelectedItems.Count > 0;

    private void FileList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && !_busy) RemoveFiles_Click(sender, e);
    }

    private void Files_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !_busy ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Files_Drop(object sender, DragEventArgs e)
    {
        if (_busy || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        AddFiles(paths.Where(File.Exists));
        if (paths.Any(Directory.Exists)) ShowError(FilesError, "Không gửi được cả thư mục. Hãy nén lại thành một file .zip.");
        e.Handled = true;
    }

    private void UpdateFilesHint()
    {
        FileBox.Visibility = _files.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        FilesHint.Text = _files.Count == 0 ? "Kéo thả file vào đây cũng được."
            : $"{_files.Count} file, {AttachedFile.FormatSize(_files.Sum(f => f.Size))}. Máy này giữ một bản chép tới khi xóa bài.";
    }

    private static string CannotRead(string name) => $"Không đọc được file \"{name}\". Hãy đóng file rồi thử lại.";

    // ───────────── Kiểm và giao ─────────────

    private static void ShowError(TextBlock target, string? text)
    {
        target.Text = text ?? "";
        target.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void ShowGeneralError(string? text) => ShowError(GeneralError, text);

    private string? CheckFiles()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_files.FirstOrDefault(f => !AssignmentLimits.IsSafeName(f.Name) || !names.Add(f.Name)) is { } bad)
            return $"File \"{bad.Name}\" trùng tên hoặc có tên không hợp lệ.";
        if (_files.Count > AssignmentLimits.MaxFiles) return $"Tối đa {AssignmentLimits.MaxFiles} file. Hãy nén lại thành một file .zip.";
        return _files.Sum(f => f.Size) > AssignmentLimits.MaxGiveBytes ? $"Tổng file gửi kèm vượt {AssignmentLimits.MaxGiveBytes >> 20} MB." : null;
    }

    /// <summary>Hiện lỗi dưới từng ô và đưa con trỏ tới ô sai đầu tiên.</summary>
    private bool Check()
    {
        Action? focus = null;
        void Field(TextBlock error, string? text, Action focusInput)
        {
            ShowError(error, text);
            if (text is null) return;
            // Đưa con trỏ chỉ cuộn tới ô nhập; cuộn thêm để thấy cả dòng lỗi bên dưới
            focus ??= () => { focusInput(); Dispatcher.BeginInvoke(() => error.BringIntoView(), System.Windows.Threading.DispatcherPriority.Background); };
        }
        Field(TitleError, TitleInput.Text.Trim().Length is 0 or > AssignmentLimits.MaxTitle ? $"Hãy đặt tên bài (tối đa {AssignmentLimits.MaxTitle} ký tự)." : null, () => TitleInput.Focus());
        Field(ClassError, ClassInput.Text.Trim().Length > MaxClassName ? $"Tên lớp tối đa {MaxClassName} ký tự." : null, () => ClassInput.Focus());
        Field(FilesError, CheckFiles(), () => AddFilesButton.Focus());
        Field(DueError, Due.Read().Error, Due.FocusInput);
        Field(MaxSubmitError, int.TryParse(MaxSubmitInput.Text.Trim(), out int mb) && mb is >= 1 and <= AssignmentLimits.MaxSubmitMBLimit ? null
            : $"Nhập số từ 1 đến {AssignmentLimits.MaxSubmitMBLimit}.", () => MaxSubmitInput.Focus());
        ShowGeneralError(null);
        focus?.Invoke();
        return focus is null;
    }

    private async void Give_Click(object sender, RoutedEventArgs e)
    {
        var machines = Targets().ToList(); // chốt lúc bấm nút, không phải lúc mở form
        if (_busy || machines.Count == 0 || !Check()) return;
        string id = StreamIds.New(), title = TitleInput.Text.Trim(), instructions = InstructionsInput.Text.Trim(), className = ClassInput.Text.Trim();
        int maxMb = int.Parse(MaxSubmitInput.Text.Trim());
        var attached = _files.ToList();
        bool kept = false;
        SetBusy(true);
        try
        {
            var files = await Task.Run(() => CopyAndHash(id, attached));
            var (due, dueError) = Due.Read(); // "sau N phút" tính từ lúc file đã sẵn sàng
            if (dueError is not null) { ShowError(DueError, dueError); return; }
            var args = new AssignmentArgs(id, title, instructions.Length == 0 ? null : instructions, files, due, maxMb);
            if (args.Validate() is { } invalid)
            {
                ShowGeneralError(invalid == "too-large" ? $"Tổng file gửi kèm vượt {AssignmentLimits.MaxGiveBytes >> 20} MB." : $"Bài chưa hợp lệ ({invalid}).");
                return;
            }
            var school = FindClass(out _);
            var roster = school is null ? [] : AssignmentRoster.Snapshot(school.Students);
            kept = true;
            Submitted?.Invoke(new ComposeResult(args, className.Length == 0 ? null : className, due is not null && CloseAtDueInput.IsChecked == true, machines, school?.Id, roster));
        }
        catch (UnreadableFileException ex) { ShowError(FilesError, CannotRead(ex.Message)); }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 112 or 39) // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
        {
            ShowError(FilesError, $"Máy giáo viên không đủ chỗ để lưu file kèm (cần {Math.Ceiling(attached.Sum(f => f.Size) / 1048576.0):0} MB).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError(FilesError, "Không lưu được file kèm: " + ex.Message); }
        finally
        {
            if (!kept) _book.DiscardFiles(id);
            SetBusy(false);
        }
    }

    private sealed class UnreadableFileException(string name) : Exception(name);

    private List<AssignmentFile> CopyAndHash(string id, List<AttachedFile> attached)
    {
        foreach (var file in attached) // thử mở trước để nói đúng file nào hỏng
        {
            try { using var _ = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new UnreadableFileException(file.Name); }
        }
        var saved = _book.SaveFiles(id, attached.Select(f => (f.Path, f.Name)).ToList());
        return saved.Zip(attached, (path, f) => new AssignmentFile(StreamIds.New(), f.Name, new FileInfo(path).Length, DeployArgs.HashFile(path))).ToList();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Fields.IsEnabled = CancelButton.IsEnabled = !busy;
        UpdateTargets(_givingOther);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (IsDirty && !FluentMessageBox.Confirm(Window.GetWindow(this), "Soạn bài", "Bỏ bài đang soạn?", "Bỏ", FluentMessageBox.Kind.Danger, cancelText: "Soạn tiếp")) return;
        Cancelled?.Invoke();
    }
}
