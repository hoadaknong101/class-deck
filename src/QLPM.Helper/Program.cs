using Microsoft.Extensions.Hosting.WindowsServices;
using QLPM.Core;
using QLPM.Core.Logging;
using QLPM.Helper;

// Helper Service: chạy dưới quyền SYSTEM (khi cài bằng tools\install-student.ps1).
// Dev: chạy thẳng exe (không phải service) với --config <đường dẫn student.json>.
QlpmRuntime.ConfigureThreadPool();
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Services.AddWindowsService(o => o.ServiceName = QlpmPaths.HelperServiceName);
builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(QlpmPaths.MachineDataDir, "logs", "helper.log")));
if (WindowsServiceHelpers.IsWindowsService())
    builder.Logging.AddEventLog(s => s.SourceName = QlpmPaths.HelperServiceName);

builder.Services.AddSingleton(new HelperOptions
{
    ConfigPath = builder.Configuration["config"] ?? QlpmPaths.StudentConfigPath,
    PipeName = builder.Configuration["pipe"] ?? QlpmPaths.HelperPipeName,
});
builder.Services.AddHostedService<HelperWorker>();

builder.Build().Run();
