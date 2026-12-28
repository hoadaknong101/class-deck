using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using QLPM.Core.Backup;
using QLPM.Ui;

namespace QLPM.Console.Features.Backup;

/// <summary>Thẻ Sao lưu dữ liệu trong Cài đặt. Luật nằm ở QLPM.Core.Backup, phần đóng và mở lại Console do cửa sổ chính làm.</summary>
public partial class BackupCard : UserControl
{
    public interface IHost
    {
        /// <summary>Vì sao lúc này chưa khôi phục được, null là được.</summary>
        string? RestoreBlockedReason();
        /// <summary>Đóng phòng rồi mở lại Console: dữ liệu được thay lúc mở lại.</summary>
        Task RestartForRestoreAsync();
        void WriteAudit(string action, object data);
        ILogger Logger { get; }
    }

    private const string Filter = "File sao lưu QLPM (*" + BackupArchive.Extension + ")|*" + BackupArchive.Extension;
    private const string Caption = "Sao lưu dữ liệu", RestoreCaption = "Khôi phục dữ liệu";
    /// <summary>Đọc lại mỗi lần: GV có thể vừa đổi thư mục bài nộp.</summary>
    private static BackupRoots Roots => BackupRoots.Default;
    private IHost? _host;
    private CancellationTokenSource? _cancel;

    public BackupCard() => InitializeComponent();

    private Window? OwnerWindow => Window.GetWindow(this);

    public void Attach(IHost host)
    {
        _host = host;
        ShowLast();
    }

    private void ShowLast()
    {
        var last = LastBackup.Load(Roots);
        LastText.Text = last is null ? "Chưa sao lưu lần nào."
            : $"Sao lưu gần nhất: {last.At.ToLocalTime():HH:mm dd/MM/yyyy} ({last.Path})";
        bool old = last is not null && DateTimeOffset.UtcNow - last.At > LastBackup.RemindAfter;
        RemindText.Text = old ? "Đã quá 30 ngày. Nên sao lưu lại và để file ở USB hoặc máy khác." : "Nên sao lưu ngay và để file ở USB hoặc máy khác.";
        RemindText.Visibility = last is null || old ? Visibility.Visible : Visibility.Collapsed;
        SafetyButton.IsEnabled = Directory.Exists(Roots.BackupsDir) && Directory.EnumerateFiles(Roots.BackupsDir, "*" + BackupArchive.Extension).Any();
        SafetyButton.ToolTip = SafetyButton.IsEnabled ? "Dữ liệu được tự lưu ngay trước mỗi lần khôi phục. Chọn một bản để lấy lại."
            : "Chưa có bản tự lưu nào. QLPM tự lưu trước mỗi lần khôi phục.";
    }

    /// <summary>Chạy việc nặng ở luồng nền, hiện tiến độ. Null khi bị hủy hoặc lỗi (lỗi đã báo).</summary>
    private async Task<T?> RunAsync<T>(string caption, string failed, string failedAction, string path, Func<IProgress<BackupProgress>, CancellationToken, T> work) where T : class
    {
        using var cancel = _cancel = new CancellationTokenSource();
        ButtonsPanel.IsEnabled = SubmissionsCheck.IsEnabled = false;
        CancelButton.IsEnabled = true;
        ProgressText.Text = "Đang đọc danh sách file…";
        Bar.IsIndeterminate = true;
        ProgressPanel.Visibility = Visibility.Visible;
        var progress = new Progress<BackupProgress>(p =>
        {
            Bar.IsIndeterminate = p.Total == 0;
            (Bar.Maximum, Bar.Value) = (Math.Max(1, p.Total), p.Done);
            ProgressText.Text = $"{p.Stage} {p.Done}/{p.Total} file…";
        });
        try { return await Task.Run(() => work(progress, cancel.Token)); }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BackupException)
        {
            _host!.Logger.LogError(ex, "{Failed}", failed);
            _host.WriteAudit(failedAction, new { path, error = ex.Message });
            FluentMessageBox.Show(OwnerWindow, $"{failed}\n\n{ex.Message}", caption, MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        finally
        {
            _cancel = null;
            ProgressPanel.Visibility = Visibility.Collapsed;
            ButtonsPanel.IsEnabled = SubmissionsCheck.IsEnabled = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        _cancel?.Cancel();
    }

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (_host is null) return;
        var dialog = new SaveFileDialog { Filter = Filter, Title = "Lưu file sao lưu", FileName = $"QLPM {DateTime.Now:yyyy-MM-dd HHmm}{BackupArchive.Extension}" };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        bool submissions = SubmissionsCheck.IsChecked == true;
        var now = DateTimeOffset.UtcNow;
        var result = await RunAsync(Caption, "Không sao lưu được. Chưa có file nào được tạo.", "backup.failed", dialog.FileName,
            (progress, cancel) =>
            {
                var done = BackupArchive.Create(dialog.FileName, Roots, submissions, now, progress, cancel);
                if (done.Skipped.Count == 0) new LastBackup(now, done.Path).Save(Roots);
                return done;
            });
        if (result is null) return;
        _host.WriteAudit("backup.created", new { path = result.Path, files = result.Manifest.Files.Count, submissions, skipped = result.Skipped.Count });
        ShowLast();
        if (result.Skipped.Count > 0)
        {
            FluentMessageBox.ShowList(OwnerWindow, Caption,
                $"Sao lưu thiếu {result.Skipped.Count} file.\n\nCác file dưới đây không đọc được nên không có trong bản sao lưu. Hãy đóng chương trình đang mở chúng rồi sao lưu lại.", result.Skipped);
            return;
        }
        bool sameDisk = string.Equals(Path.GetPathRoot(result.Path), Path.GetPathRoot(Roots.DataDir), StringComparison.OrdinalIgnoreCase);
        FluentMessageBox.Show(OwnerWindow, $"Đã sao lưu {result.Manifest.Files.Count} file và kiểm tra lại đủ.\n\n{result.Path}"
            + (sameDisk ? "\n\nFile đang nằm cùng ổ với dữ liệu. Hãy chép thêm ra USB hoặc máy khác, vì hỏng ổ là mất cả hai." : ""),
            Caption, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Restore_Click(object sender, RoutedEventArgs e) => _ = RestoreAsync(null);
    private void Safety_Click(object sender, RoutedEventArgs e) => _ = RestoreAsync(Roots.BackupsDir);

    private async Task RestoreAsync(string? folder)
    {
        if (_host is null || Blocked()) return;
        var dialog = new OpenFileDialog { Filter = Filter, Title = "Chọn file sao lưu" };
        if (folder is not null) dialog.InitialDirectory = folder;
        if (dialog.ShowDialog(OwnerWindow) != true) return;

        var job = new RestoreJob(Roots);
        var manifest = await RunAsync(RestoreCaption, "Không dùng được file này. Dữ liệu trên máy không thay đổi.", "restore.failed", dialog.FileName,
            (progress, cancel) => job.Prepare(dialog.FileName, progress, cancel));
        if (manifest is null) return;
        try
        {
            if (!Blocked() && Confirm(manifest))
            {
                _host.WriteAudit("restore.requested", new { path = dialog.FileName, created = manifest.CreatedAt });
                IsEnabled = false;
                await _host.RestartForRestoreAsync();
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            IsEnabled = true;
            _host.Logger.LogError(ex, "Không đóng được phòng để khôi phục");
            FluentMessageBox.Show(OwnerWindow, "Không đóng được phòng nên chưa khôi phục. Dữ liệu trên máy không thay đổi.\n\n" + ex.Message, RestoreCaption, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        await Task.Run(() =>
        {
            try { job.Discard(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _host.Logger.LogWarning(ex, "Chưa dọn được chỗ chép tạm"); }
        });
    }

    private bool Blocked()
    {
        if (_host!.RestoreBlockedReason() is not { } reason) return false;
        FluentMessageBox.Show(OwnerWindow, reason, RestoreCaption, MessageBoxButton.OK, MessageBoxImage.Warning);
        return true;
    }

    private bool Confirm(BackupManifest m)
    {
        var details = new List<string>
        {
            $"Sao lưu lúc {m.CreatedAt.ToLocalTime():HH:mm dd/MM/yyyy} trên máy {m.Computer}, QLPM {m.AppVersion}",
            $"{m.Counts.Classes} lớp, {m.Counts.Students} học sinh",
            $"{m.Counts.Exams} đề trong thư viện, {m.Counts.Quizzes} bài thi đã tổ chức",
            $"{m.Counts.Assignments} bài đã giao",
            m.HasSubmissions ? "Có bài học sinh đã nộp: chỉ thêm bài còn thiếu trên máy này" : "Không kèm bài học sinh đã nộp",
        };
        return FluentMessageBox.Confirm(OwnerWindow, RestoreCaption,
            $"Thay dữ liệu hiện tại bằng bản sao lưu lúc {m.CreatedAt.ToLocalTime():HH:mm dd/MM/yyyy}?\n\n"
            + "Lớp học, đề thi, kết quả thi, bài đã giao, điểm, bài mẫu, sơ đồ phòng và thiết lập hiện tại sẽ được thay. Dữ liệu hiện tại được tự lưu trước, lấy lại được ở nút Mở bản tự lưu. "
            + "Bài học sinh đã nộp không bị xóa.\n\nQLPM sẽ đóng phòng và mở lại.",
            "Khôi phục", FluentMessageBox.Kind.Danger, details, MessageBoxImage.Warning);
    }
}
