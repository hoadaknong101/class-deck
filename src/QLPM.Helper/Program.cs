using Microsoft.Extensions.Hosting.WindowsServices;
using QLPM.Core;
using QLPM.Core.Logging;
using QLPM.Helper;

// Helper Service: chạy dưới quyền SYSTEM (khi cài bằng tools\install-student.ps1).
// Dev: chạy thẳng exe (không phải service) với --config <đường dẫn student.json>.
if (args.Contains("--input-proxy")) return InputProxy.Run(args);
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
builder.Services.AddSingleton<QLPM.Core.Admin.IWebPolicyBackend, Win32WebPolicyBackend>();
builder.Services.AddSingleton(sp => new QLPM.Core.Admin.WebPolicyManager(
    sp.GetRequiredService<QLPM.Core.Admin.IWebPolicyBackend>(),
    Path.Combine(QlpmPaths.MachineDataDir, "state", "web-policy.json"),
    sp.GetRequiredService<ILogger<QLPM.Core.Admin.WebPolicyManager>>()));
builder.Services.AddSingleton<Win32Power>();
builder.Services.AddSingleton<QLPM.Core.Admin.INetworkBackend, Win32NetworkBackend>();
builder.Services.AddSingleton(sp => new QLPM.Core.Admin.NetConfigManager(
    sp.GetRequiredService<QLPM.Core.Admin.INetworkBackend>(), sp.GetRequiredService<ILogger<QLPM.Core.Admin.NetConfigManager>>()));
builder.Services.AddSingleton<InputProxyManager>();
builder.Services.AddSingleton<QLPM.Core.Admin.IPolicyRegistry, Win32PolicyRegistry>();
builder.Services.AddSingleton(sp => new QLPM.Core.Admin.ExamSessionPolicy(
    sp.GetRequiredService<QLPM.Core.Admin.IPolicyRegistry>(),
    Path.Combine(QlpmPaths.MachineDataDir, "state", "exam-policy.json"),
    sp.GetRequiredService<ILogger<QLPM.Core.Admin.ExamSessionPolicy>>()));
builder.Services.AddSingleton<QLPM.Core.Admin.IPackageBackend, Win32PackageBackend>();
builder.Services.AddSingleton(sp => new QLPM.Core.Admin.PackageInstaller(
    Path.Combine(QlpmPaths.MachineDataDir, "deploy"),
    sp.GetRequiredService<QLPM.Core.Admin.IPackageBackend>(), sp.GetRequiredService<ILogger<QLPM.Core.Admin.PackageInstaller>>()));
builder.Services.AddHostedService<HelperWorker>();

builder.Build().Run();
return 0;
