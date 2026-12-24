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
    // Lệnh quiz.start (thi nghiêm ngặt) được chuyển nguyên văn để Helper kiểm chữ ký; đề có ảnh lên tới vài MB.
    private const int MaxRequestBytes = FrameIO.MaxFrameBytes;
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

    /// <summary>Khóa riêng của máy (null = máy chưa có khóa, trả "no-machine-key").</summary>
    public Func<System.Security.Cryptography.ECDsa?>? MachineKey { get; init; }
    /// <summary>Nơi ghi nhân chứng nhật ký GV (null = không ghi).</summary>
    public Audit.AuditWitnessStore? Witness { get; init; }

    /// <summary>
    /// Hai vòng nhận kết nối song song: lúc một vòng vừa nhận khách và đang tạo instance mới thì vòng kia vẫn đang nghe,
    /// nên pipe không có khoảng trống nào khiến Agent thấy "không có Helper".
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        _log.LogInformation("Helper pipe '{Pipe}' sẵn sàng.", _pipeName);
        await Task.WhenAll(AcceptLoopAsync(ct), AcceptLoopAsync(ct)).ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        await Task.Yield();
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreatePipe();
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (pipe is not null) await pipe.DisposeAsync().ConfigureAwait(false);
                if (ct.IsCancellationRequested) break;
                // Khách nối rồi ngắt ngay, hoặc đã đủ MaxInstances kết nối: tiến trình của HS gây ra được, nên không được làm dừng Helper.
                _log.LogDebug("Helper pipe: chưa mở được lượt nghe mới: {Message}", ex.Message);
                try { await Task.Delay(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                continue;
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
                PipeRequest.PingOp => PipeResponse.Success(new { version = QlpmPaths.ProductVersion, machineKey = MachineKeyFingerprint() }),
                PipeRequest.ExecOp => await ExecAsync(request.Command, request.FilePath, cts).ConfigureAwait(false),
                PipeRequest.AuthOp => SignAuth(request.Auth),
                PipeRequest.WitnessOp => RecordWitness(request.Command),
                PipeRequest.WitnessGetOp => GetWitness(request.TeacherFingerprint),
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

    private string? _machineFp;

    /// <summary>Vân tay khóa máy (công khai) để HS đọc cho GV so khi duyệt máy.</summary>
    private string? MachineKeyFingerprint()
    {
        if (_machineFp is not null) return _machineFp;
        try { return _machineFp = MachineKey?.Invoke() is { } k ? Fingerprint.Of(k.ExportSubjectPublicKeyInfo()) : null; }
        catch (Exception) { return null; }
    }

    private StudentConfig? TryConfig()
    {
        try { return _configProvider() is { } c && c.Validate().Count == 0 ? c : null; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Không đọc được student.json.");
            return null;
        }
    }

    /// <summary>
    /// Chỉ ký cho đúng GV, đúng phòng, đúng tên máy đã cấu hình: tiến trình lạ trên máy này không lấy được chữ ký
    /// dùng cho GV khác hay tên máy khác.
    /// </summary>
    private PipeResponse SignAuth(MachineAuthRequest? request)
    {
        if (request is null || string.IsNullOrEmpty(request.Nonce) || request.Nonce.Length > 128) return PipeResponse.Fail("bad-request");
        if (TryConfig() is not { } config) return PipeResponse.Fail("not-configured");
        if (!config.TrustedTeacherFingerprints().Any(p => Fingerprint.Matches(request.TeacherFingerprint, p))) return PipeResponse.Fail("untrusted-signer");
        if (!string.Equals(request.RoomId, config.RoomId, StringComparison.OrdinalIgnoreCase)) return PipeResponse.Fail("wrong-room");
        if (!string.Equals(request.MachineName, _machineName, StringComparison.OrdinalIgnoreCase)) return PipeResponse.Fail("wrong-machine");
        System.Security.Cryptography.ECDsa? key;
        try { key = MachineKey?.Invoke(); }
        catch (Exception ex)
        {
            _log.LogError(ex, "Không nạp được khóa máy.");
            return PipeResponse.Fail("no-machine-key");
        }
        if (key is null) return PipeResponse.Fail("no-machine-key");
        return PipeResponse.Success(MachineAuth.Sign(key, request));
    }

    /// <summary>
    /// Gọi sau mỗi lệnh đã kiểm chữ ký, với vân tay khóa đã ký. Helper dùng để chuyển hẳn sang khóa GV mới
    /// khi lần đầu thấy khóa mới thật sự ký lệnh.
    /// </summary>
    public Action<string>? TeacherKeyUsed { get; init; }

    private void NotifyKeyUsed(string? signer)
    {
        if (signer is null || TeacherKeyUsed is null) return;
        try { TeacherKeyUsed(signer); }
        catch (Exception ex) { _log.LogError(ex, "Ghi nhận khóa GV đã ký lệnh lỗi."); }
    }

    private PipeResponse RecordWitness(SignedCommand? command)
    {
        if (Witness is null) return PipeResponse.Fail("not-supported");
        if (TryConfig() is not { } config) return PipeResponse.Fail("not-configured");
        // Không dùng bộ chống phát lại chung: lệnh helper.* còn phải đi qua "exec" sau đó.
        var result = new CommandVerifier(config.TrustedTeacherFingerprints(), config.RoomId, _machineName, new ReplayCache(), _time).Verify(command);
        if (!result.Ok) return PipeResponse.Fail(result.Error!);
        NotifyKeyUsed(result.SignerFingerprint);
        bool advanced = Witness.Record(result.SignerFingerprint!, result.Body!, _time.GetUtcNow());
        return PipeResponse.Success(new { advanced });
    }

    private PipeResponse GetWitness(string? teacherFingerprint)
    {
        if (Witness is null) return PipeResponse.Fail("not-supported");
        if (!Fingerprint.IsValid(teacherFingerprint)) return PipeResponse.Fail("bad-request");
        return PipeResponse.Success(Witness.Get(teacherFingerprint!));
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

        var verifier = new CommandVerifier(config.TrustedTeacherFingerprints(), config.RoomId, _machineName, _replay, _time);
        var result = verifier.Verify(command);
        if (!result.Ok)
        {
            _log.LogWarning("Helper TỪ CHỐI lệnh {Id}: {Error}", result.CommandId ?? "?", result.Error);
            return PipeResponse.Fail(result.Error!);
        }
        NotifyKeyUsed(result.SignerFingerprint);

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
