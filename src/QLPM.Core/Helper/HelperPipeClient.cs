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
