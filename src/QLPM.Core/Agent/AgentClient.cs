using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using QLPM.Core.Discovery;
using QLPM.Core.Helper;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Agent;

public enum AgentState { Searching, Connecting, Connected, Disconnected }

/// <summary>
/// Phía máy HS: tìm GV → TLS với vân tay đã pin → hello → heartbeat hai chiều.
/// Nhận lệnh ký: tự verify, lệnh "helper.*" chuyển nguyên văn cho Helper (Helper verify lại).
/// Mất kết nối hoặc mất heartbeat thì gọi failsafe rồi kết nối lại với backoff.
/// </summary>
public sealed class AgentClient
{
    private readonly AgentOptions _options;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly CommandVerifier _verifier;
    private readonly HelperPipeClient _helper;
    private readonly Random _jitter = new();

    public AgentClient(AgentOptions options, ILogger log, TimeProvider? time = null)
    {
        _options = options;
        _log = log;
        _time = time ?? TimeProvider.System;
        _verifier = new CommandVerifier(options.Config.TeacherFingerprint, options.Config.RoomId, options.MachineName, new ReplayCache(), _time);
        _helper = new HelperPipeClient(options.HelperPipeName);
    }

    public AgentState State { get; private set; } = AgentState.Searching;
    public event Action<AgentState>? StateChanged;

    /// <summary>
    /// Failsafe khi rớt kết nối với GV. M0 chỉ ghi log; M3 sẽ dùng để gỡ chặn Internet, hủy lệnh dở.
    /// </summary>
    public Func<string, Task>? OnConnectionLost { get; set; }

    public async Task RunAsync(CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(1);
        while (!ct.IsCancellationRequested)
        {
            bool established = false;
            try
            {
                SetState(AgentState.Searching);
                var endpoint = await ResolveTeacherAsync(ct).ConfigureAwait(false);
                if (endpoint is null)
                {
                    _log.LogInformation("Chưa tìm thấy GV phòng {Room}.", _options.Config.RoomId);
                }
                else
                {
                    established = await RunSessionAsync(endpoint, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (AuthenticationException ex)
            {
                _log.LogWarning("Bắt tay TLS thất bại (có thể sai vân tay GV): {Message}", ex.Message);
            }
            catch (Exception ex) when (ex is SocketException or IOException or InvalidDataException or OperationCanceledException or TimeoutException)
            {
                _log.LogInformation("Kết nối GV lỗi: {Message}", ex.Message);
            }

            if (established) backoff = TimeSpan.FromSeconds(1);
            var wait = backoff + TimeSpan.FromMilliseconds(_jitter.Next(0, 500));
            backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, _options.MaxBackoff.Ticks));
            try { await Task.Delay(wait, _time, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
        SetState(AgentState.Disconnected);
    }

    private async Task<IPEndPoint?> ResolveTeacherAsync(CancellationToken ct)
    {
        var cfg = _options.Config;
        if (!string.IsNullOrWhiteSpace(cfg.TeacherHost))
        {
            if (IPAddress.TryParse(cfg.TeacherHost, out var ip)) return new IPEndPoint(ip, cfg.TeacherPort);
            var addresses = await Dns.GetHostAddressesAsync(cfg.TeacherHost, AddressFamily.InterNetwork, ct).ConfigureAwait(false);
            return addresses.Length > 0 ? new IPEndPoint(addresses[0], cfg.TeacherPort) : null;
        }

        return await TeacherDiscovery.FindAsync(cfg.RoomId, cfg.TeacherFingerprint, cfg.DiscoveryPort,
            _options.DiscoveryTimeout, _log, ct, _options.DiscoveryTargets, _options.DiscoveryBindAddress).ConfigureAwait(false);
    }

    private bool ValidateTeacherCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null) return false;
        // Chứng chỉ GV tự ký nên bỏ qua lỗi chuỗi/tên; điều kiện DUY NHẤT là khóa công khai khớp vân tay đã pin.
        using var cert2 = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        bool ok = Fingerprint.Matches(Fingerprint.Of(cert2), _options.Config.TeacherFingerprint);
        if (!ok) _log.LogWarning("Từ chối máy chủ: vân tay {Actual} không khớp vân tay đã pin.", Fingerprint.Of(cert2));
        return ok;
    }

    /// <returns>true nếu đã vào được phiên (nhận welcome).</returns>
    private async Task<bool> RunSessionAsync(IPEndPoint endpoint, CancellationToken ct)
    {
        SetState(AgentState.Connecting);
        using var tcp = new TcpClient(endpoint.AddressFamily) { NoDelay = true };
        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connectCts.CancelAfter(TimeSpan.FromSeconds(5));
            await tcp.ConnectAsync(endpoint, connectCts.Token).ConfigureAwait(false);
        }

        await using var ssl = new SslStream(tcp.GetStream(), false, ValidateTeacherCertificate);
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct);
        handshake.CancelAfter(ProtocolConstants.HandshakeTimeout);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = ProtocolConstants.TlsTargetHost,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        }, handshake.Token).ConfigureAwait(false);

        var connection = new FramedConnection(ssl);
        await connection.SendAsync(new HelloMessage(ProtocolConstants.Version, _options.Config.RoomId,
            _options.MachineName, _options.UserName, _options.AgentVersion, _options.OsVersion), handshake.Token).ConfigureAwait(false);

        var reply = await connection.ReceiveAsync(handshake.Token).ConfigureAwait(false);
        if (reply is ByeMessage bye)
        {
            _log.LogWarning("GV từ chối kết nối: {Reason}", bye.Reason);
            return false;
        }
        if (reply is not WelcomeMessage welcome) throw new InvalidDataException("Không nhận được welcome.");

        var interval = TimeSpan.FromSeconds(Math.Clamp(welcome.HeartbeatSeconds, 1, 60));
        _log.LogInformation("Đã kết nối GV {Teacher} tại {Endpoint} (TLS {Protocol}).", welcome.TeacherName, endpoint, ssl.SslProtocol);
        SetState(AgentState.Connected);

        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var lastFromTeacher = _time.GetUtcNow();
        string reason = "closed";

        var heartbeat = Task.Run(async () =>
        {
            long seq = 0;
            var dropAfter = interval * ProtocolConstants.MissedHeartbeatsBeforeDrop;
            try
            {
                while (!session.Token.IsCancellationRequested)
                {
                    string helper = await _helper.PingAsync(TimeSpan.FromSeconds(1), session.Token).ConfigureAwait(false);
                    await connection.SendAsync(new HeartbeatMessage(++seq, _time.GetUtcNow(), helper), session.Token).ConfigureAwait(false);
                    await Task.Delay(interval, _time, session.Token).ConfigureAwait(false);
                    if (_time.GetUtcNow() - lastFromTeacher > dropAfter)
                    {
                        reason = "heartbeat-timeout";
                        _log.LogWarning("Mất heartbeat từ GV quá {Seconds}s.", dropAfter.TotalSeconds);
                        session.Cancel();
                        tcp.Close();
                        return;
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
        }, CancellationToken.None);

        try
        {
            while (true)
            {
                var message = await connection.ReceiveAsync(session.Token).ConfigureAwait(false);
                if (message is null) { reason = "teacher-closed"; break; }
                lastFromTeacher = _time.GetUtcNow();

                switch (message)
                {
                    case CommandMessage command:
                        _ = Task.Run(() => HandleCommandAsync(connection, command, session.Token), CancellationToken.None);
                        break;
                    case ByeMessage b:
                        reason = "teacher:" + b.Reason;
                        _log.LogInformation("GV đóng phiên: {Reason}", b.Reason);
                        goto done;
                }
            }
        done:;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException or SocketException)
        {
            if (ct.IsCancellationRequested) throw;
            if (reason == "closed") reason = "connection-error";
        }
        finally
        {
            session.Cancel();
            try { await heartbeat.ConfigureAwait(false); } catch { }
            SetState(AgentState.Disconnected);
        }

        _log.LogWarning("Mất kết nối GV ({Reason}); chạy failsafe và kết nối lại.", reason);
        if (OnConnectionLost is not null)
        {
            try { await OnConnectionLost(reason).ConfigureAwait(false); }
            catch (Exception ex) { _log.LogError(ex, "Failsafe lỗi."); }
        }
        return true;
    }

    private async Task HandleCommandAsync(FramedConnection connection, CommandMessage message, CancellationToken ct)
    {
        CommandResultMessage result;
        var verified = _verifier.Verify(message.Command);
        if (!verified.Ok)
        {
            _log.LogWarning("TỪ CHỐI lệnh {Id}: {Error}", verified.CommandId ?? "?", verified.Error);
            result = new CommandResultMessage(verified.CommandId ?? "", false, verified.Error);
        }
        else
        {
            var body = verified.Body!;
            _log.LogInformation("Nhận lệnh {Type} ({Id}).", body.Type, body.Id);
            result = body.Type switch
            {
                CommandTypes.AgentPing => new CommandResultMessage(body.Id, true, null, JsonSerializer.SerializeToElement(new
                {
                    machine = _options.MachineName,
                    user = _options.UserName,
                    time = _time.GetUtcNow(),
                }, QlpmJson.Options)),
                var t when CommandTypes.IsHelperCommand(t) => await ForwardToHelperAsync(body, message.Command, ct).ConfigureAwait(false),
                _ => new CommandResultMessage(body.Id, false, "unknown-command"),
            };
        }

        try
        {
            await connection.SendAsync(result, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            _log.LogDebug("Không gửi được kết quả lệnh {Id}.", result.CommandId);
        }
    }

    private async Task<CommandResultMessage> ForwardToHelperAsync(CommandBody body, SignedCommand signed, CancellationToken ct)
    {
        var response = await _helper.ExecAsync(signed, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        return new CommandResultMessage(body.Id, response.Ok, response.Error, response.Data);
    }

    private void SetState(AgentState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(state);
    }
}
