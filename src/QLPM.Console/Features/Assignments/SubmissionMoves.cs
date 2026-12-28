using System.IO;
using System.Windows;
using Microsoft.Extensions.Logging;
using QLPM.Core.Audit;
using QLPM.Core.Classroom;
using QLPM.Ui;

namespace QLPM.Console.Features.Assignments;

/// <summary>
/// Chuyển bài vào thư mục đang dùng ở luồng nền. Trang Giao bài và thẻ trong Cài đặt dùng chung, nên mỗi lúc chỉ có một lần chuyển.
/// </summary>
public sealed class SubmissionMoves(SubmissionFolders folders, AuditLog audit, ILogger log)
{
    private const string Caption = "Chuyển bài nộp";
    private CancellationTokenSource? _cancel;

    /// <summary>"Đang chuyển 120/240 file…", null khi không chuyển. Chỉ đổi ở luồng giao diện.</summary>
    public string? ProgressText { get; private set; }
    public MoveProgress? Progress { get; private set; }

    public event Action? Changed;

    public void Cancel() => _cancel?.Cancel();

    public async Task RunAsync(Window? owner, IReadOnlyList<string> from)
    {
        if (ProgressText is not null) return;
        string to = folders.Current;
        using var cancel = _cancel = new CancellationTokenSource();
        Show(new MoveProgress(0, 0));
        MoveResult? result = null;
        string? error = null;
        try
        {
            if (await folders.CheckAsync() is { } problem) error = FolderCheck.Text(problem, to);
            else
            {
                var progress = new Progress<MoveProgress>(p => { if (_cancel == cancel) Show(p); });
                result = await Task.Run(() =>
                {
                    var done = SubmissionMover.Move(from, to, progress, cancel.Token);
                    foreach (string old in from)
                        if (done is { Cancelled: false } && Directory.Exists(old) && !SubmissionMover.HasFiles(old)) folders.Forget(old);
                    return done;
                });
            }
        }
        catch (Exception ex) when (FolderCheck.IsWriteError(ex))
        {
            log.LogError(ex, "Chuyển bài nộp bị dừng");
            error = $"Chưa chuyển hết bài: {FolderCheck.Explain(ex)}. Bài chưa chuyển vẫn ở chỗ cũ.";
        }
        finally
        {
            _cancel = null;
            ProgressText = null;
            Progress = null;
            Changed?.Invoke();
        }
        audit.Append("submissions.move", new { from, to, moved = result?.Moved, conflicts = result?.Conflicts.Count, failed = result?.Failed.Count, cancelled = result?.Cancelled, error });
        if (error is not null) FluentMessageBox.Show(owner, error, Caption, MessageBoxButton.OK, MessageBoxImage.Error);
        if (result is null) return;
        var left = result.Conflicts.Concat(result.Failed).ToList();
        string text = result.Cancelled ? $"Đã dừng. {result.Moved} file đã sang thư mục mới, phần còn lại vẫn ở chỗ cũ." : $"Đã chuyển {result.Moved} file vào \"{to}\".";
        if (result.Conflicts.Count > 0) text += $"\n\n{result.Conflicts.Count} mục để nguyên vì thư mục mới có bản trùng tên khác nội dung.";
        if (result.Failed.Count > 0) text += $"\n\n{result.Failed.Count} mục để nguyên vì không đọc hoặc không xóa được. Hãy đóng Word, Excel đang mở file rồi chuyển lại.";
        if (left.Count > 0) FluentMessageBox.ShowList(owner, Caption, text, left);
        else FluentMessageBox.Show(owner, text, Caption, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Show(MoveProgress p)
    {
        Progress = p;
        ProgressText = p.Total == 0 ? "Đang đọc danh sách file…" : $"Đang chuyển {p.Done}/{p.Total} file…";
        Changed?.Invoke();
    }
}
