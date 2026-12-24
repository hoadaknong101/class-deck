using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using QLPM.Core.Backup;

namespace QLPM.Console.Features.Backup;

/// <summary>Thay dữ liệu lúc Console vừa mở, trước khi sổ nào được đọc.</summary>
public partial class RestoreProgressWindow : Wpf.Ui.Controls.FluentWindow
{
    private bool _done;

    private RestoreProgressWindow() => InitializeComponent();

    /// <summary>Làm lần khôi phục đang chờ, null là không có. <paramref name="previous"/>: tiến trình Console cũ đang đóng.</summary>
    public static async Task<RestoreOutcome?> RunAsync(int? previous)
    {
        var job = new RestoreJob(BackupRoots.Default);
        if (!job.IsPending) return await Task.Run(() => Apply(job, null));
        var window = new RestoreProgressWindow();
        window.Show();
        try
        {
            var progress = new Progress<BackupProgress>(window.Report);
            return await Task.Run(() =>
            {
                if (previous is { } id && !WaitForExit(id))
                    return new RestoreOutcome("QLPM cũ chưa đóng xong. Hãy đóng hẳn QLPM rồi mở lại trong vòng 30 phút.", true, default, null);
                return Apply(job, progress);
            });
        }
        finally
        {
            window._done = true;
            window.Close();
        }
    }

    private static RestoreOutcome? Apply(RestoreJob job, IProgress<BackupProgress>? progress)
    {
        try { return job.Apply(progress); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return job.IsPending ? new RestoreOutcome(ex.Message, true, default, null) : null;
        }
    }

    private static bool WaitForExit(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.WaitForExit(TimeSpan.FromSeconds(30));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return true; } // đã thoát
    }

    private void Report(BackupProgress p)
    {
        StageText.Text = p.Total == 0 ? p.Stage + "…" : $"{p.Stage} {p.Done}/{p.Total} file…";
        Bar.IsIndeterminate = p.Total == 0;
        (Bar.Maximum, Bar.Value) = (Math.Max(1, p.Total), p.Done);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = !_done;
        base.OnClosing(e);
    }
}
