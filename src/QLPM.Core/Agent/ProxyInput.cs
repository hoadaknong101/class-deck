using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Agent;

public static class InputProxyNames
{
    /// <summary>Pipe của bộ phát input quyền SYSTEM trong phiên Windows <paramref name="sessionId"/>.</summary>
    public static string Pipe(int sessionId) => $"QLPM.InputProxy.s{sessionId}";
}

/// <summary>
/// Kết nối tới bộ phát input quyền SYSTEM (Helper mở trong phiên của HS khi GV bật "quyền SYSTEM" hoặc khi đang cài
/// phần mềm có giao diện). Chỉ dùng pipe do SYSTEM tạo (kiểm chủ sở hữu), tránh tiến trình giả mạo nhận input của GV.
/// Không có bộ phát thì thử lại tối đa mỗi 2 giây.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class ProxyInputClient : IDisposable
{
    private readonly string _pipeName = InputProxyNames.Pipe(System.Diagnostics.Process.GetCurrentProcess().SessionId);
    private readonly object _lock = new();
    private NamedPipeClientStream? _pipe;
    private long _nextAttempt;

    public bool Connected { get { lock (_lock) return _pipe is not null; } }

    /// <summary>Gửi một lô sự kiện. false nếu không có bộ phát (gọi bên phải tự phát bằng SendInput thường).</summary>
    public bool TrySend(IReadOnlyList<InputEvent> events)
    {
        lock (_lock)
        {
            if (_pipe is null && !TryConnect()) return false;
            try
            {
                FrameIO.WriteAsync(_pipe!, JsonSerializer.SerializeToUtf8Bytes(events, QlpmJson.Options), CancellationToken.None).GetAwaiter().GetResult();
                return true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                Close();
                return false;
            }
        }
    }

    private bool TryConnect()
    {
        long now = Environment.TickCount64;
        if (now < _nextAttempt) return false;
        _nextAttempt = now + 2000;
        // Cần quyền ReadPermissions để đọc chủ sở hữu pipe trước khi gửi gì.
        var pipe = new NamedPipeClientStream(".", _pipeName,
            PipeAccessRights.WriteData | PipeAccessRights.ReadAttributes | PipeAccessRights.ReadPermissions,
            PipeOptions.None, TokenImpersonationLevel.Identification, HandleInheritability.None);
        try
        {
            pipe.Connect(30);
            var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner is null || !owner.IsWellKnown(WellKnownSidType.LocalSystemSid))
            {
                pipe.Dispose();
                return false;
            }
            _pipe = pipe;
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            pipe.Dispose();
            return false;
        }
    }

    private void Close()
    {
        _pipe?.Dispose();
        _pipe = null;
    }

    public void Dispose()
    {
        lock (_lock) Close();
    }
}

/// <summary>Phát qua bộ phát quyền SYSTEM nếu đang có, không thì SendInput thường.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class RoutingInputInjector(IInputInjector local, ProxyInputClient proxy) : IInputInjector
{
    public bool Inject(InputEvent e) => proxy.TrySend([e]) || local.Inject(e);

    public void ReleaseAll()
    {
        local.ReleaseAll();
        // bộ phát SYSTEM tự nhả phím khi Agent ngắt pipe; ngắt để phiên sau kết nối lại từ đầu
        proxy.Dispose();
    }
}
