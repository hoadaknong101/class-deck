using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QLPM.Core;
using QLPM.Core.Agent;
using QLPM.Core.Config;
using QLPM.Core.Logging;
using QLPM.Core.Security;

namespace QLPM.Agent;

// Agent: chạy trong phiên đăng nhập của học sinh (Scheduled Task lúc logon, quyền thường).
// Luồng chính (STA) chạy giao diện khay hệ thống; kết nối GV chạy nền trong Generic Host.
// Dev: QLPM.Agent.exe --config <đường dẫn student.json>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        QlpmRuntime.ConfigureThreadPool();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); // để chụp đủ độ phân giải thật
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (args.Contains("--probe")) return Probe.Run(args);

        using var singleInstance = new Mutex(true, @"Local\QLPM.Agent", out bool first);
        if (!first && args.Contains("--restart"))
        {
            // bản cũ vừa thoát để khởi động lại (đổi phòng): chờ nó nhả mutex
            try { first = singleInstance.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { first = true; }
        }
        if (!first) return 0; // mỗi phiên đăng nhập chỉ một Agent

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(QlpmPaths.UserDataDir, "logs", "agent.log")));

        string configPath = builder.Configuration["config"] ?? QlpmPaths.StudentConfigPath;
        StudentConfig config;
        try
        {
            config = StudentConfig.Load(configPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            Console.Error.WriteLine($"Không đọc được cấu hình {configPath}: {ex.Message}");
            return 2;
        }

        var errors = config.Validate();
        if (errors.Count > 0)
        {
            Console.Error.WriteLine($"Cấu hình {configPath} không hợp lệ:\n - " + string.Join("\n - ", errors));
            return 2;
        }

        builder.Services.AddSingleton(new AgentOptions
        {
            Config = config,
            ReloadConfig = () => StudentConfig.Load(configPath),
            HelperPipeName = builder.Configuration["pipe"] ?? QlpmPaths.HelperPipeName,
            JournalPath = Path.Combine(QlpmPaths.UserDataDir, "monitoring.jsonl"),
        });
        builder.Services.AddSingleton(sp => new AgentClient(sp.GetRequiredService<AgentOptions>(), sp.GetRequiredService<ILogger<AgentClient>>())
        {
            // M1: chỉ ghi log. M3: mở lại Internet, hủy lệnh đang áp dở.
            OnConnectionLost = reason =>
            {
                sp.GetRequiredService<ILogger<AgentClient>>().LogInformation("Failsafe: chưa có chính sách nào cần gỡ. Lý do: {Reason}", reason);
                return Task.CompletedTask;
            },
        });
        builder.Services.AddHostedService<AgentWorker>();

        using var host = builder.Build();
        var log = host.Services.GetRequiredService<ILogger<AgentWorker>>();
        log.LogInformation("QLPM Agent {Version} — phòng {Room}, GV {Target}, vân tay đã pin {Fp}",
            QlpmPaths.ProductVersion, config.RoomId,
            string.IsNullOrWhiteSpace(config.TeacherHost) ? "(dò theo tên phòng)" : config.TeacherHost,
            Fingerprint.Pretty(config.TeacherFingerprint));

        // Lỗi ở một cửa sổ không được làm tắt Agent: máy đang thi sẽ mất bài và mất kết nối. Khay chạy vòng lặp WinForms nhưng cửa sổ là WPF,
        // nên phải bắt ở cả hai nơi.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => log.LogError(e.Exception, "Lỗi không mong đợi ở giao diện.");
        WpfHost.Init(); // tài nguyên giao diện WPF-UI cho các cửa sổ học sinh (cùng kiểu với Console)
        System.Windows.Threading.Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
        {
            e.Handled = true;
            log.LogError(e.Exception, "Lỗi không mong đợi ở cửa sổ học sinh.");
        };
        host.Start();
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        using var tray = new AgentTray(host.Services.GetRequiredService<AgentClient>(), config.RoomId, host.Services.GetRequiredService<ILogger<AgentTray>>());
        lifetime.ApplicationStopping.Register(() => tray.ExitThreadSafe());
        if (args.Contains("--show")) tray.ShowHome();
#if DEBUG
        if (args.Contains("--demo-ui")) tray.DemoUi();
#endif
        Application.Run(tray);

        host.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        if (tray.RestartRequested)
        {
            var restartArgs = args.Where(a => a is not ("--restart" or "--show")).Append("--restart");
            var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            foreach (var a in restartArgs) psi.ArgumentList.Add(a);
            System.Diagnostics.Process.Start(psi);
            singleInstance.ReleaseMutex();
        }
        return 0;
    }
}

internal sealed class AgentWorker(AgentClient client, ILogger<AgentWorker> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        client.StateChanged += s => log.LogInformation("Trạng thái: {State}", s);
        return client.RunAsync(stoppingToken);
    }
}
