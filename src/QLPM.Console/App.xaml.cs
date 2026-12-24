using System.Windows;
using QLPM.Console.Common;
using QLPM.Console.Shell;

namespace QLPM.Console;

public partial class App : Application
{
    /// <summary>
    /// Chưa vào phòng thì chỉ hiện cửa sổ chọn phòng; màn hình chính hiện sau khi phòng đã mở.
    /// --autostart: mở luôn phòng đã lưu (hoặc --room), lỗi thì quay về cửa sổ chọn phòng.
    /// </summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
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
        var main = new MainWindow();
        MainWindow = main;
        main.Closed += (_, _) => Shutdown();
        if (!main.Initialize())
        {
            Shutdown();
            return;
        }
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
}
