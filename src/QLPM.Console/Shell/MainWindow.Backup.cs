using System.Windows;
using Microsoft.Extensions.Logging;
using QLPM.Console.Features.Backup;
using QLPM.Core.Backup;
using QLPM.Ui;

namespace QLPM.Console.Shell;

/// <summary>Khôi phục dữ liệu: đóng phòng, mở lại Console, báo kết quả (specs/003-sao-luu).</summary>
public partial class MainWindow : BackupCard.IHost
{
    ILogger BackupCard.IHost.Logger => _logger;

    void BackupCard.IHost.WriteAudit(string action, object data) => _audit.Append(action, data);

    string? BackupCard.IHost.RestoreBlockedReason()
    {
        var now = DateTimeOffset.UtcNow;
        // Phòng chờ bỏ quên từ buổi trước không tính là đang thi
        var running = _quizzes.All.FirstOrDefault(q => q.StoppedAt is null
            && (q.InLobby ? now - (q.OpenedAt ?? q.StartedAt) < TimeSpan.FromHours(3) : now < q.DeadlineAt(now).AddMinutes(1)));
        return running is null ? null
            : $"Đang có ca thi \"{running.Args.Title}\" chưa thu bài.\n\nHãy thu bài hoặc đóng ca thi này rồi khôi phục.";
    }

    async Task BackupCard.IHost.RestartForRestoreAsync()
    {
        foreach (var w in _controlWindows.Values.ToList()) w.Close();
        await StopServerAsync();
        ((App)Application.Current).RestartOnExit = true;
        _exitConfirmed = true;
        Close();
    }

    /// <summary>Báo kết quả lần khôi phục vừa chạy lúc khởi động.</summary>
    public void ReportRestore(RestoreOutcome r)
    {
        const string caption = "Khôi phục dữ liệu";
        if (r.Error is not null)
        {
            _audit.Append("restore.failed", new { created = r.BackupCreatedAt, error = r.Error });
            _logger.LogError("Không khôi phục được dữ liệu: {Error}", r.Error);
            FluentMessageBox.Show("Không khôi phục được. Dữ liệu vẫn như trước.\n\n" + r.Error, caption, MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _audit.Append("restore.applied", new { created = r.BackupCreatedAt, previous = r.SafetyFile, added = r.SubmissionsAdded, kept = r.SubmissionsKept, failed = r.SubmissionsFailed });
        _logger.LogWarning("Đã khôi phục dữ liệu lúc {Created}. Dữ liệu trước đó: {Safety}", r.BackupCreatedAt.ToLocalTime(), r.SafetyFile);
        string submissions = r.SubmissionsAdded + r.SubmissionsKept + r.SubmissionsFailed == 0 ? ""
            : $"\n\nBài nộp: thêm {r.SubmissionsAdded} file"
              + (r.SubmissionsKept > 0 ? $", giữ bản đang có trên máy của {r.SubmissionsKept} file khác nội dung" : "")
              + (r.SubmissionsFailed > 0 ? $", {r.SubmissionsFailed} file không chép được (vẫn còn trong file sao lưu)" : "") + ".";
        FluentMessageBox.Show($"Đã khôi phục từ bản sao lưu lúc {r.BackupCreatedAt.ToLocalTime():HH:mm dd/MM/yyyy}.{submissions}\n\nDữ liệu trước khi khôi phục được lưu ở:\n{r.SafetyFile}",
            caption, MessageBoxButton.OK, r.SubmissionsFailed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }
}
