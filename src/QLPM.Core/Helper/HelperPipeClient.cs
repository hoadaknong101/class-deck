using System.IO.Pipes;
using System.Text.Json;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Helper;

/// <summary>Agent dùng để nói chuyện với Helper Service. Agent chỉ chuyển tiếp lệnh ký, không tự cấp quyền.</summary>
public sealed class HelperPipeClient
{
    private const int MaxResponseBytes = 1024 * 1024;
    private readonly string _pipeName;

    public HelperPipeClient(string pipeName) => _pipeName = pipeName;

    public async Task<string> PingAsync(TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            var r = await SendAsync(new PipeRequest { Op = PipeRequest.PingOp }, timeout, ct).ConfigureAwait(false);
            return r.Ok ? HelperStatuses.Ok : HelperStatuses.Unreachable;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            return HelperStatuses.Unreachable;
        }
    }

    public async Task<PipeResponse> ExecAsync(SignedCommand command, TimeSpan timeout, CancellationToken ct, string? filePath = null)
    {
        try
        {
            return await SendAsync(new PipeRequest { Op = PipeRequest.ExecOp, Command = command, FilePath = filePath }, timeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return PipeResponse.Fail("helper-unreachable");
        }
    }

    /// <summary>Pipe của Helper có tồn tại không (kiểm nhanh, tránh chờ hết giờ khi Helper không chạy).</summary>
    /// <remarks>
    /// Dùng WaitNamedPipe chứ không File.Exists: File.Exists mở pipe (chiếm một lượt kết nối của Helper) và trả false khi
    /// mọi instance đang bận, khiến Agent báo nhầm "helper-unreachable". WaitNamedPipe chỉ trả "không có" khi pipe thật sự
    /// không tồn tại; bận/hết giờ vẫn tính là có (lần kết nối thật sẽ chờ).
    /// </remarks>
    public bool Exists()
    {
        if (WaitNamedPipe(@"\\.\pipe\" + _pipeName, 1)) return true;
        int error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
        return error is not (ErrorFileNotFound or ErrorBadPathName or ErrorInvalidName);
    }

    private const int ErrorFileNotFound = 2, ErrorInvalidName = 123, ErrorBadPathName = 161;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "WaitNamedPipeW", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
        SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool WaitNamedPipe(string name, uint timeoutMs);

    /// <summary>Nhờ Helper ký thách thức xác thực máy. Trả (chữ ký, null) hoặc (null, lỗi).</summary>
    public async Task<(MachineAuthProof? Proof, string? Error)> AuthAsync(MachineAuthRequest request, TimeSpan timeout, CancellationToken ct)
    {
        if (!Exists()) return (null, "helper-unreachable");
        try
        {
            var r = await SendAsync(new PipeRequest { Op = PipeRequest.AuthOp, Auth = request }, timeout, ct).ConfigureAwait(false);
            if (!r.Ok || r.Data is not { } data) return (null, r.Error ?? "helper-error");
            return (data.Deserialize<MachineAuthProof>(QlpmJson.Options), null);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return (null, "helper-unreachable");
        }
    }

    public async Task<string?> MachineKeyAsync(CancellationToken ct)
    {
        if (!Exists()) return null;
        try
        {
            var r = await SendAsync(new PipeRequest { Op = PipeRequest.PingOp }, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            return r.Ok && r.Data is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty("machineKey", out var k) && k.ValueKind == JsonValueKind.String
                ? k.GetString() : null;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// <summary>Gửi lệnh ký vừa nhận cho Helper ghi làm nhân chứng nhật ký GV. Lỗi thì bỏ qua.</summary>
    public async Task WitnessAsync(SignedCommand command, CancellationToken ct)
    {
        if (!Exists()) return;
        try { await SendAsync(new PipeRequest { Op = PipeRequest.WitnessOp, Command = command }, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    public async Task<Audit.AuditAnchor?> GetWitnessAsync(string teacherFingerprint, CancellationToken ct)
    {
        if (!Exists()) return null;
        try
        {
            var r = await SendAsync(new PipeRequest { Op = PipeRequest.WitnessGetOp, TeacherFingerprint = teacherFingerprint }, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            return r.Ok && r.Data is { ValueKind: JsonValueKind.Object } d ? d.Deserialize<Audit.AuditAnchor>(QlpmJson.Options) : null;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    private async Task<PipeResponse> SendAsync(PipeRequest request, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        await using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);
            await FrameIO.WriteAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(request, QlpmJson.Options), cts.Token).ConfigureAwait(false);
            byte[] reply = await FrameIO.ReadAsync(pipe, cts.Token, MaxResponseBytes).ConfigureAwait(false)
                           ?? throw new IOException("Helper đóng kết nối.");
            return JsonSerializer.Deserialize<PipeResponse>(reply, QlpmJson.Options)
                   ?? throw new InvalidDataException("Phản hồi Helper rỗng.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Helper không phản hồi kịp.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Phản hồi Helper hỏng.", ex);
        }
    }
}
