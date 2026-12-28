using System.Diagnostics;
using System.Windows;
using QLPM.Console.Common;
using QLPM.Console.Features.Backup;
using QLPM.Console.Shell;

namespace QLPM.Console;

public partial class App : Application
{
    /// <summary>Mở lại Console sau khi thoát, để thay dữ liệu bằng bản sao lưu đã chuẩn bị.</summary>
    public bool RestartOnExit { get; set; }

    /// <summary>
    /// Chưa vào phòng thì chỉ hiện cửa sổ chọn phòng; màn hình chính hiện sau khi phòng đã mở.
    /// --autostart: mở luôn phòng đã lưu (hoặc --room), lỗi thì quay về cửa sổ chọn phòng.
    /// </summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Lối tắt "QLPM - Bài nộp": mở thư mục đang dùng rồi thoát, kể cả khi Console đang chạy
        if (e.Args.Contains("--open-submissions"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            OpenSubmissions();
            Shutdown();
            return;
        }
        // Lỗi ở một nút bấm hay một lần vẽ không được làm tắt Console giữa giờ học: ghi nhật ký, báo giáo viên, chạy tiếp
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            (MainWindow as MainWindow)?.ReportUnexpected(args.Exception);
        };
        // Xuất Word: công thức $…$ vẽ thành ảnh (WpfMath)
        QLPM.Reports.ExamWord.MathRenderer = latex => QLPM.Maths.MathText.Png(latex);
        FixedSizeWindows.Register();
        ButtonGate.ShowTipsOnDisabled();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // Khôi phục đang chờ: thay dữ liệu trước khi cửa sổ chính đọc sổ lớp, sổ bài, thiết lập
        int after = Array.IndexOf(e.Args, AfterArg);
        var restored = await RestoreProgressWindow.RunAsync(after >= 0 && after + 1 < e.Args.Length && int.TryParse(e.Args[after + 1], out int id) ? id : null);
        if (restored is { Unfinished: true })
        {
            QLPM.Ui.FluentMessageBox.Show("Khôi phục dữ liệu chưa xong. Hãy đóng các chương trình đang mở file của QLPM rồi mở lại QLPM để làm tiếp.\n\n" + restored.Error,
                "Khôi phục dữ liệu", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        var main = new MainWindow();
        MainWindow = main;
        main.Closed += (_, _) => Shutdown();
        if (!main.Initialize())
        {
            Shutdown();
            return;
        }
        if (restored is not null) main.ReportRestore(restored);
        string? error = null;
        if (e.Args.Contains("--autostart"))
        {
            error = await main.StartRoomAsync(main.CurrentRoom);
            if (error is null)
            {
                main.Show();
                return;
            }
        }
        main.ShowLogin(error);
    }

    private static void OpenSubmissions()
    {
        string folder = QLPM.Core.Classroom.SubmissionFolders.Load().Current;
        try
        {
            System.IO.Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            QLPM.Ui.FluentMessageBox.Show($"Không mở được thư mục bài nộp \"{folder}\". Hãy kiểm tra ổ đĩa, hoặc đổi thư mục trong QLPM Console, mục Cài đặt.\n\n{ex.Message}",
                "Bài nộp", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private const string AfterArg = "--after";

    protected override void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);
        if (!RestartOnExit || Environment.ProcessPath is not { } exe) return;
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] is AfterArg or "--export-student") { i++; continue; }
            start.ArgumentList.Add(args[i]);
        }
        start.ArgumentList.Add(AfterArg);
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        Process.Start(start)?.Dispose();
    }
}
