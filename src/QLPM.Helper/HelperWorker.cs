using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Extensions.Hosting.WindowsServices;
using QLPM.Core;
using QLPM.Core.Config;
using QLPM.Core.Helper;
using QLPM.Core.Security;

namespace QLPM.Helper;

public sealed class HelperOptions
{
    public required string ConfigPath { get; init; }
    public required string PipeName { get; init; }
}

public sealed class HelperWorker(HelperOptions options, ILogger<HelperWorker> log) : BackgroundService
{
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private StudentConfig? _cached;
    private DateTime _cachedStamp;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var identity = WindowsIdentity.GetCurrent();
        log.LogInformation("QLPM Helper {Version} khởi động. Tài khoản: {User}. Service: {IsService}. Config: {Config}",
            QlpmPaths.ProductVersion, identity.Name, WindowsServiceHelpers.IsWindowsService(), options.ConfigPath);

        if (LoadConfig() is null)
            log.LogWarning("Chưa có student.json hợp lệ; Helper sẽ từ chối mọi lệnh tới khi có.");

        var server = new HelperPipeServer(options.PipeName, LoadConfig, HandleAsync, log);
        await server.RunAsync(stoppingToken);
    }

    /// <summary>Đọc lại student.json khi file đổi (so thời điểm ghi).</summary>
    private StudentConfig? LoadConfig()
    {
        try
        {
            var stamp = File.GetLastWriteTimeUtc(options.ConfigPath);
            if (!File.Exists(options.ConfigPath)) return null;
            if (_cached is null || stamp != _cachedStamp)
            {
                var config = StudentConfig.Load(options.ConfigPath);
                var errors = config.Validate();
                if (errors.Count > 0)
                {
                    log.LogError("student.json không hợp lệ: {Errors}", string.Join("; ", errors));
                    return null;
                }
                _cached = config;
                _cachedStamp = stamp;
                log.LogInformation("Đã nạp student.json: phòng {Room}, vân tay GV {Fp}.", config.RoomId, Fingerprint.Pretty(config.TeacherFingerprint));
            }
            return _cached;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            log.LogError("Không đọc được student.json: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>Lệnh đặc quyền đã qua verify. M0 chỉ có helper.status; M3 thêm deploy, IP/DNS, shutdown…</summary>
    private Task<PipeResponse> HandleAsync(CommandBody command, CancellationToken ct)
    {
        switch (command.Type)
        {
            case CommandTypes.HelperStatus:
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    return Task.FromResult(PipeResponse.Success(new
                    {
                        version = QlpmPaths.ProductVersion,
                        account = identity.Name,
                        isSystem = identity.IsSystem,
                        isService = WindowsServiceHelpers.IsWindowsService(),
                        processId = Environment.ProcessId,
                        uptimeSeconds = (long)(DateTimeOffset.UtcNow - _startedAt).TotalSeconds,
                    }));
                }
            default:
                return Task.FromResult(PipeResponse.Fail("unknown-command"));
        }
    }
}
