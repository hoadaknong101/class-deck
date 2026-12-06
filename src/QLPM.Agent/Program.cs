using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QLPM.Core;
using QLPM.Core.Agent;
using QLPM.Core.Config;
using QLPM.Core.Logging;
using QLPM.Core.Security;

// Agent: chạy trong phiên đăng nhập của học sinh (Scheduled Task lúc logon, quyền thường).
// Dev: QLPM.Agent.exe --config <đường dẫn student.json>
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
    HelperPipeName = builder.Configuration["pipe"] ?? QlpmPaths.HelperPipeName,
});
builder.Services.AddHostedService<AgentWorker>();

var host = builder.Build();
host.Services.GetRequiredService<ILogger<AgentWorker>>().LogInformation(
    "QLPM Agent {Version} — phòng {Room}, GV {Target}, vân tay đã pin {Fp}",
    QlpmPaths.ProductVersion, config.RoomId,
    string.IsNullOrWhiteSpace(config.TeacherHost) ? "(dò theo tên phòng)" : config.TeacherHost,
    Fingerprint.Pretty(config.TeacherFingerprint));
await host.RunAsync();
return 0;

internal sealed class AgentWorker(AgentOptions options, ILogger<AgentWorker> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var client = new AgentClient(options, log)
        {
            // M0: chỉ ghi log. M3: mở lại Internet, hủy lệnh đang áp dở.
            OnConnectionLost = reason =>
            {
                log.LogInformation("Failsafe: không có chính sách nào đang áp (M0). Lý do: {Reason}", reason);
                return Task.CompletedTask;
            },
        };
        client.StateChanged += s => log.LogInformation("Trạng thái: {State}", s);
        return client.RunAsync(stoppingToken);
    }
}
