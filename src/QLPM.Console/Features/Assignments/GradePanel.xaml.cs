using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using QLPM.Core.Classroom;
using QLPM.Core.Teacher;
using QLPM.Ui;

namespace QLPM.Console.Features.Assignments;

/// <summary>
/// Khung chấm một em. Tự lưu khi rời ô, sang em khác, rời trang; điểm sai thì không lưu và không sang em khác.
/// Trang Giao bài quyết định em nào đang chấm; khung chỉ báo muốn sang em trước, em sau.
/// </summary>
public partial class GradePanel : UserControl
{
    private readonly AssignmentBook _book;
    private readonly AssignmentDispatcher _dispatcher;
    private string? _id, _key;
    private string _loadedScore = "", _loadedComment = "", _partner = "";
    private DateTime? _savedAt;
    private bool _saving;

    public GradePanel(AssignmentBook book, AssignmentDispatcher dispatcher)
    {
        InitializeComponent();
        (_book, _dispatcher) = (book, dispatcher);
    }

    /// <summary>Đích chấm đang mở.</summary>
    public string? TargetKey => _key;

    /// <summary>GV muốn sang em sau (1) hoặc em trước (-1). Kết quả đã lưu.</summary>
    public event Action<int>? Navigate;
    public event Action? CloseRequested;

    /// <summary>Hiện một đích chấm. Gọi lại với cùng đích thì chỉ cập nhật phần GV không đang gõ.</summary>
    public void Show(AssignmentRecord record, GradeTarget target)
    {
        bool same = _id == record.Args.Id && _key == target.Key;
        var grade = target.Grade;
        string score = AssignmentGrading.ScoreText(grade?.Score), comment = grade?.Comment ?? "";
        if (!same)
        {
            (_id, _key, _savedAt) = (record.Args.Id, target.Key, null);
            ShowError(ScoreError, null);
            ShowError(FileError, null);
        }
        if (!same || !IsDirty)
        {
            if (!same || _loadedScore != score) ScoreInput.Text = score;
            if (!same || _loadedComment != comment) CommentInput.Text = comment;
            (_loadedScore, _loadedComment) = (score, comment);
        }

        var partner = target.Partner is { } p ? AssignmentGrading.Targets(record, DateTimeOffset.UtcNow).FirstOrDefault(t => t.Key == p) : null;
        _partner = partner?.Name ?? "";
        NameText.Text = target.No is { } no ? $"{no}. {target.Name}" : target.Name.Length > 0 ? target.Name : target.Machine;
        PartnerText.Text = partner is null ? "" : $"Nộp chung với {partner.No}. {partner.Name}";
        PartnerText.Visibility = SplitInput.Visibility = partner is null ? Visibility.Collapsed : Visibility.Visible;
        SplitInput.IsChecked = grade?.Split == true || partner?.Grade?.Split == true;

        var last = target.Last;
        int attempt = last is null ? 0 : record.Submissions.Count(s => s.ReceivedAt <= last.ReceivedAt && string.Equals(s.Machine, last.Machine, StringComparison.OrdinalIgnoreCase)
            && (target.No is null || AssignmentRoster.Of(s).Any(x => x.No == target.No)));
        WorkText.Text = last is null ? "Chưa nộp bài. Vẫn chấm được."
            : $"{(last.Collected ? "Giáo viên thu" : AssignmentStatus.LateBy(record, last) is { } late ? $"Nộp muộn {Math.Ceiling(late.TotalMinutes):0} phút" : "Đã nộp")} · {last.Machine} · lần {attempt}";
        OpenButton.IsEnabled = last is not null;
        NewerPanel.Visibility = target.HasNewerWork ? Visibility.Visible : Visibility.Collapsed;
        NewerText.Text = target.HasNewerWork ? $"Em đã nộp lại lúc {last!.ReceivedAt.ToLocalTime():HH:mm}, sau khi anh/chị chấm." : "";

        ShowFiles(grade?.Files ?? []);
        StateText.Text = (_savedAt is { } at ? $"Đã lưu {at:HH:mm} · " : "") + AssignmentGrading.StateText(target, record.Args.MaxSubmitMB);
    }

    public void FocusScore()
    {
        ScoreInput.Focus();
        ScoreInput.SelectAll();
    }

    /// <summary>Quên em đang chấm, dùng khi đổi bài.</summary>
    public void Clear() => (_id, _key) = (null, null);

    private bool IsDirty => ScoreInput.Text.Trim() != _loadedScore || CommentInput.Text.Trim() != _loadedComment;

    /// <summary>Lưu nếu có thay đổi. False: điểm sai hoặc không ghi được, khung giữ nguyên chữ đã gõ.</summary>
    public bool Save()
    {
        if (_id is null || _key is null || !IsDirty) { ShowError(ScoreError, null); return true; }
        if (_saving) return false; // hộp báo lỗi đang mở làm ô mất con trỏ lần nữa
        if (!AssignmentGrading.TryParseScore(ScoreInput.Text, out var score))
        {
            ShowError(ScoreError, "Điểm từ 0 đến 10, tối đa hai số lẻ.");
            return false;
        }
        ShowError(ScoreError, null);
        if (!Run(() => _dispatcher.SetGrade(_id, _key, score, CommentInput.Text), ScoreError)) return false;
        (_loadedScore, _loadedComment) = (AssignmentGrading.ScoreText(score), CommentInput.Text.Trim());
        ScoreInput.Text = _loadedScore; // "8.50" thành "8,5"
        return true;
    }

    private bool Run(Func<string?> change, TextBlock errorText)
    {
        _saving = true;
        try
        {
            string? error = change();
            ShowError(errorText, error switch
            {
                null => null,
                "bad-score" => "Điểm từ 0 đến 10, tối đa hai số lẻ.",
                "bad-comment" => $"Nhận xét tối đa {AssignmentGrading.MaxComment} ký tự.",
                "too-many-files" or "too-large" => $"Tối đa {AssignmentGrading.MaxFiles} file, tổng {AssignmentGrading.MaxFileBytes >> 20} MB.",
                "bad-file-name" => "File trùng tên hoặc có tên không hợp lệ.",
                "unknown-target" or "unknown-assignment" => "Bài hoặc em này không còn trong danh sách.",
                "no-partner" => "Hai em không còn cùng một bài nộp.",
                _ => $"Không làm được ({error}).",
            });
            if (error is null) _savedAt = DateTime.Now;
            return error is null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError(errorText, "Không lưu được: " + ex.Message);
            return false;
        }
        finally { _saving = false; }
    }

    private static void ShowError(TextBlock target, string? text)
    {
        target.Text = text ?? "";
        target.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Go(int step)
    {
        if (Save()) Navigate?.Invoke(step);
        else ScoreInput.Focus();
    }

    // ───────────── Phím và nút ─────────────

    private void Input_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => Save();

    private void Score_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Go(1);
    }

    private void Comment_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        Go(1);
    }

    private void Panel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Alt || e.SystemKey is not (Key.Up or Key.Down)) return;
        e.Handled = true;
        Go(e.SystemKey == Key.Down ? 1 : -1);
    }

    private void Next_Click(object sender, RoutedEventArgs e) => Go(1);

    private void Previous_Click(object sender, RoutedEventArgs e) => Go(-1);

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (Save() || FluentMessageBox.Confirm(Window.GetWindow(this), "Chấm bài", "Bỏ điểm chưa lưu?\n\nĐiểm đang gõ chưa đúng nên chưa được lưu.", "Bỏ", FluentMessageBox.Kind.Danger, cancelText: "Sửa tiếp"))
            CloseRequested?.Invoke();
    }

    private AssignmentRecord? Record => _id is null ? null : _book.Get(_id);

    private GradeTarget? Target => Record is { } r ? AssignmentGrading.Targets(r, DateTimeOffset.UtcNow).FirstOrDefault(t => t.Key == _key) : null;

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Target?.Last is { } last) AssignmentsPage.OpenSubmission(Window.GetWindow(this), _book.Folders, last.Folder);
    }

    private void Keep_Click(object sender, RoutedEventArgs e) => Run(() => _book.KeepGrade(_id!, _key!), ScoreError);

    private void Split_Click(object sender, RoutedEventArgs e)
    {
        bool split = SplitInput.IsChecked == true;
        if (_id is null || _key is null || !Save() || Target is not { } target) { SplitInput.IsChecked = !split; return; }
        if (!split && Record!.Grade(target.Partner ?? "") is { IsEmpty: false } other && !other.SameResult(target.Grade)
            && !FluentMessageBox.Confirm(Window.GetWindow(this), "Chấm bài", $"Dùng điểm của {target.Name} cho cả hai em?\n\nĐiểm, nhận xét và file chữa riêng của {_partner} sẽ bị thay.", "Dùng cho cả hai", enterConfirms: false))
        {
            SplitInput.IsChecked = true;
            return;
        }
        if (!Run(() => _dispatcher.SplitGrade(_id, _key, split), ScoreError)) SplitInput.IsChecked = !split;
    }

    // ───────────── File đã chữa ─────────────

    private string _shownFiles = "";

    private void ShowFiles(IReadOnlyList<AssignmentFile> files)
    {
        AddFileButton.IsEnabled = files.Count < AssignmentGrading.MaxFiles;
        string now = _key + ":" + string.Join('|', files.Select(f => f.TransferId));
        if (now == _shownFiles) return; // bảng làm mới mỗi 5 giây: không dựng lại nút GV sắp bấm
        _shownFiles = now;
        FileRows.Children.Clear();
        foreach (var file in files)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var remove = new Wpf.Ui.Controls.Button { Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Dismiss24), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Bỏ file này" };
            System.Windows.Automation.AutomationProperties.SetName(remove, "Bỏ file " + file.Name);
            remove.Click += (_, _) => Run(() => _dispatcher.RemoveGradedFile(_id!, _key!, file.TransferId), FileError);
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock
            {
                Text = $"{file.Name} ({AttachedFile.FormatSize(file.Size)})", ToolTip = file.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            FileRows.Children.Add(row);
        }
    }

    private async void AddFile_Click(object sender, RoutedEventArgs e)
    {
        if (!Save()) return;
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Chọn file đã chữa" };
        if (Target?.Last is { } last && _book.Folders.Locate(last.Folder) is { } folder) dialog.InitialDirectory = folder;
        if (dialog.ShowDialog(Window.GetWindow(this)) != true || _id is not { } id || _key is not { } key) return;
        var files = dialog.FileNames.Select(f => (f, Path.GetFileName(f))).ToList();
        AddFileButton.IsEnabled = false;
        string? error = null;
        Exception? failed = null;
        await Task.Run(() =>
        {
            try { error = _dispatcher.AddGradedFiles(id, key, files); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = ex; }
        });
        AddFileButton.IsEnabled = true;
        if (_id != id || _key != key) // GV đã sang em khác trong lúc chép
        {
            if (error is not null || failed is not null)
                FluentMessageBox.Show(Window.GetWindow(this), "Không thêm được file đã chữa cho em trước đó. Hãy mở lại em đó và thêm lại.", "Chấm bài", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Run(() => failed is null ? error : throw failed, FileError);
    }
}
