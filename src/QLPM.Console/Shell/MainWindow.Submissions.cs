using System.Windows;
using Microsoft.Extensions.Logging;
using QLPM.Console.Features.Assignments;

namespace QLPM.Console.Shell;

/// <summary>Thư mục bài nộp: kiểm khi mở phòng, dấu cảnh báo ở menu, chuyển bài (specs/005-thu-muc-bai-nop).</summary>
public partial class MainWindow
{
    private SubmissionMoves _moves = null!;
    private string? _loggedFolderNotice;
    private int _folderQueued;

    public SubmissionMoves Moves => _moves;

    private void InitSubmissionFolders()
    {
        var folders = _assignments.Folders;
        _moves = new SubmissionMoves(folders, _audit, _logger);
        SubmissionFolderSettings.Attach(folders, _moves, _audit, _logger);
        folders.Changed += QueueFolderBadge;
        QueueFolderBadge();
    }

    /// <summary>Trình cài hoặc tài khoản Windows khác có thể đã đổi thư mục, ổ có thể đã rút. Chạy nền: ổ mạng treo không được làm đứng màn hình.</summary>
    private void CheckSubmissionFolders() => _ = Task.Run(async () =>
    {
        _assignments.Folders.Reload();
        await _assignments.Folders.CheckAsync();
        _assignments.Folders.CleanLeftovers();
    });

    public void OpenSubmissionFolderSettings()
    {
        MainTabs.SelectedItem = SettingsTab;
        Dispatcher.BeginInvoke(() => SubmissionFolderSettings.BringIntoView());
    }

    private void QueueFolderBadge()
    {
        if (Interlocked.Exchange(ref _folderQueued, 1) == 1) return;
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(300);
            Interlocked.Exchange(ref _folderQueued, 0);
            var notice = await Task.Run(_assignments.Folders.Notice);
            FolderBadge.Visibility = notice is null ? Visibility.Collapsed : Visibility.Visible;
            FolderBadge.ToolTip = notice?.Text;
            string? problem = _assignments.Folders.Problem is { } p ? $"{_assignments.Folders.Current}: {p.Detail}" : null;
            if (problem is not null && problem != _loggedFolderNotice) _logger.LogError("Không ghi được thư mục bài nộp {Problem}. Bài mới được lưu tạm ở {Fallback}.", problem, _assignments.Folders.Fallback);
            _loggedFolderNotice = problem;
        });
    }
}
