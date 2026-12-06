using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using QLPM.Core.Config;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Helper;

public delegate Task<PipeResponse> HelperCommandHandler(CommandBody command, string? filePath, CancellationToken ct);

/// <summary>
/// Named pipe của Helper Service. Nguyên tắc: Helper KHÔNG tin Agent. Mỗi lệnh "exec" được verify lại
/// bằng vân tay GV đọc từ student.json (chỉ Admin/SYSTEM ghi được), có chống phát lại riêng.
/// </summary>
public sealed class HelperPipeServer
{
    private const int MaxRequestBytes = 512 * 1024;
    private const int MaxInstances = 8;

    private readonly string _pipeName;
    private readonly Func<StudentConfig?> _configProvider;
    private readonly HelperCommandHandler _handler;
    private readonly ILogger _log;
    private readonly string _machineName;
    private readonly TimeProvider _time;
    private readonly ReplayCache _replay = new();

    public HelperPipeServer(string pipeName, Func<StudentConfig?> configProvider, HelperCommandHandler handler,
        ILogger log, string? machineName = null, TimeProvider? time = null)
    {
        _pipeName = pipeName;
        _configProvider = configProvider;
        _handler = handler;
        _log = log;
        _machineName = machineName ?? Environment.MachineName;
        _time = time ?? TimeProvider.System;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _log.LogInformation("Helper pipe '{Pipe}' sẵn sàng.", _pipeName);
        while (!ct.IsCancellationRequested)
        {
            var pipe = CreatePipe();
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                if (ct.IsCancellationRequested) break;
                throw;
            }
            _ = Task.Run(() => HandleAsync(pipe, ct), CancellationToken.None);
        }
    }

    private NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        // Tiến trình tạo pipe cần quyền tạo thêm instance (khi chạy dev không phải SYSTEM).
        using (var self = WindowsIdentity.GetCurrent())
            security.AddAccessRule(new PipeAccessRule(self.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        // Agent chạy trong phiên học sinh (standard user): chỉ đọc/ghi, không tạo instance giả mạo.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, MaxInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            byte[]? frame = await FrameIO.ReadAsync(pipe, cts.Token, MaxRequestBytes).ConfigureAwait(false);
            if (frame is null) return;

            PipeResponse response;
            PipeRequest? request = null;
            try { request = JsonSerializer.Deserialize<PipeRequest>(frame, QlpmJson.Options); }
            catch (JsonException) { }

            response = request?.Op switch
            {
                PipeRequest.PingOp => PipeResponse.Success(new { version = QlpmPaths.ProductVersion }),
                PipeRequest.ExecOp => await ExecAsync(request.Command, request.FilePath, cts).ConfigureAwait(false),
                _ => PipeResponse.Fail("bad-request"),
            };

            await FrameIO.WriteAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(response, QlpmJson.Options), cts.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException)
        {
            _log.LogDebug("Helper pipe: kết nối kết thúc bất thường: {Message}", ex.Message);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Helper pipe: lỗi không mong đợi.");
        }
    }

    private async Task<PipeResponse> ExecAsync(SignedCommand? command, string? filePath, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        StudentConfig? config;
        try { config = _configProvider(); }
        catch (Exception ex)
        {
            _log.LogError(ex, "Không đọc được student.json.");
            return PipeResponse.Fail("not-configured");
        }
        if (config is null || config.Validate().Count > 0) return PipeResponse.Fail("not-configured");

        var verifier = new CommandVerifier(config.TeacherFingerprint, config.RoomId, _machineName, _replay, _time);
        var result = verifier.Verify(command);
        if (!result.Ok)
        {
            _log.LogWarning("Helper TỪ CHỐI lệnh {Id}: {Error}", result.CommandId ?? "?", result.Error);
            return PipeResponse.Fail(result.Error!);
        }

        var body = result.Body!;
        _log.LogInformation("Helper thực thi lệnh {Type} ({Id}).", body.Type, body.Id);
        // Cài phần mềm có thể lâu: nới hạn của kết nối pipe (bộ xử lý tự giới hạn thời gian của nó).
        if (body.Type == CommandTypes.HelperDeploy) cts.CancelAfter(TimeSpan.FromMinutes(65));
        try
        {
            return await _handler(body, filePath, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Lệnh {Type} ({Id}) lỗi.", body.Type, body.Id);
            return PipeResponse.Fail("handler-error");
        }
    }
}
