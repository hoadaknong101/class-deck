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
/// Mất kết nối hoặc mất heartbeat thì dừng gửi màn hình, gọi failsafe rồi kết nối lại với backoff.
/// </summary>
public sealed partial class AgentClient
{
    private readonly AgentOptions _options;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private volatile CommandVerifier _verifier;
    private readonly ReplayCache _replay = new();
    /// <summary>Vân tay máy chủ GV của kết nối hiện tại (đã qua kiểm TLS).</summary>
    private volatile string? _serverFingerprint;
    private readonly HelperPipeClient _helper;
    private readonly IScreenCapturer _capturer;
    private readonly IInputInjector _injector;
    private readonly object _controlLock = new();
    private ControlSession? _control;
    private readonly Random _jitter = new();
    private readonly object _thumbLock = new();
    private readonly object _blankLock = new();
    private BlankArgs? _blank;
    private FramedConnection? _connection;
    private CancellationTokenSource? _thumbCts;
    private volatile bool _handRaised;

    public AgentClient(AgentOptions options, ILogger log, TimeProvider? time = null)
    {
        _options = options;
        _log = log;
        _time = time ?? TimeProvider.System;
        LoadAssignments();
        ClearResults();
        _verifier = BuildVerifier();
        _helper = new HelperPipeClient(options.HelperPipeName);
        _capturer = options.ScreenCapturer ?? SecureDesktopCapturer.Create();
        _injector = options.InputInjector ?? new RoutingInputInjector(new Win32InputInjector(), new ProxyInputClient());
        _displays = options.Displays ?? Agent.Displays.Enumerate;
        Journal = new MonitoringJournal(options.JournalPath, _time);
        ControlChanged += a =>
        {
            Journal.Set(MonitoringEntry.Control, a is { ViewOnly: false });
            Journal.Set(MonitoringEntry.View, a is { ViewOnly: true });
            Journal.Set(MonitoringEntry.Projected, a is { Projected: true });
        };
        MonitoringChanged += on => Journal.Set(MonitoringEntry.Watch, on);
    }

    /// <summary>Vân tay khóa máy (Helper giữ) để HS đọc cho GV khi duyệt máy. Null = Helper không chạy / chưa có khóa.</summary>
    public Task<string?> MachineKeyFingerprintAsync(CancellationToken ct = default) => _helper.MachineKeyAsync(ct);
    /// <summary>Helper (dịch vụ SYSTEM) có đang chạy không.</summary>
    public bool HelperAvailable => _helper.Exists();

    private readonly Func<IReadOnlyList<DisplayInfo>> _displays;

    /// <summary>Vùng chụp của phiên điều khiển theo lựa chọn màn hình; null = toàn màn hình ảo.</summary>
    private ScreenRect? ControlRegion(string? display)
    {
        if (display is null) return null; // Console cũ: giữ cách cũ (cả màn hình ảo)
        var list = _displays();
        if (list.Count <= 1) return null;
        return Agent.Displays.Resolve(list, display)?.Bounds;
    }

    /// <summary>Lịch sử GV xem/điều khiển máy này (minh bạch cho học sinh).</summary>
    public MonitoringJournal Journal { get; }

    public AgentState State { get; private set; } = AgentState.Searching;
    public bool HandRaised => _handRaised;
    public bool Monitoring { get; private set; }

    public event Action<AgentState>? StateChanged;
    /// <summary>GV gửi tin nhắn/link (đã verify chữ ký và kiểm tra link).</summary>
    public event Action<MessageArgs>? MessageReceived;
    /// <summary>GV bắt đầu/dừng xem màn hình. UI phải hiện chỉ báo khi true.</summary>
    public event Action<bool>? MonitoringChanged;
    /// <summary>Trạng thái giơ tay đổi (do học sinh hoặc GV hạ tay).</summary>
    public event Action<bool>? HandChanged;
    /// <summary>Khóa màn hình (args khác null) hoặc mở khóa (null). Giao diện phải che màn hình và chặn input.</summary>
    public event Action<BlankArgs?>? BlankChanged;
    public bool Blanked { get { lock (_blankLock) return _blank is not null; } }
    /// <summary>GV mở/đóng phiên điều khiển. Tham số: null = kết thúc; ViewOnly cho biết chỉ xem hay điều khiển.
    /// UI phải hiện chỉ báo riêng, học sinh không tắt được.</summary>
    public event Action<ControlArgs?>? ControlChanged;
    public ControlArgs? Control { get { lock (_controlLock) return _control?.Args; } }

    private sealed record ControlSession(ControlArgs Args, CancellationTokenSource Cts)
    {
        public InputStats Stats { get; } = new();
    }

    /// <summary>Đếm input của một phiên điều khiển, trả về trong kết quả control.stop để chẩn đoán.</summary>
    public sealed class InputStats
    {
        public int Packets, Events, Injected, Failed, Invalid;
        public object Snapshot() => new { packets = Packets, events = Events, injected = Injected, failed = Failed, invalid = Invalid };
    }

    private int _orphanInputPackets;

    private readonly Admin.TransferStore _transfers = new();
    private readonly object _presentLock = new();
    private PresentArgs? _present;

    /// <summary>GV bắt đầu (args) / dừng (null) chiếu màn hình tới máy này.</summary>
    public event Action<PresentArgs?>? PresentationChanged;
    /// <summary>Khung hình chiếu (JPEG base64) thuộc phiên chiếu đang mở.</summary>
    public event Action<ThumbnailMessage>? PresentationFrame;
    public PresentArgs? Presentation { get { lock (_presentLock) return _present; } }

    /// <summary>
    /// Failsafe khi rớt kết nối với GV. M0/M1 chỉ ghi log; M3 sẽ dùng để gỡ chặn Internet, hủy lệnh dở.
    /// </summary>
    public Func<string, Task>? OnConnectionLost { get; set; }

    /// <summary>Học sinh giơ/hạ tay. Nếu đang mất kết nối, trạng thái được gửi khi kết nối lại.</summary>
    public async Task SetHandRaisedAsync(bool raised)
    {
        if (_handRaised == raised) return;
        _handRaised = raised;
        HandChanged?.Invoke(raised);
        var conn = _connection;
        if (conn is null) return;
        try { await conn.SendAsync(new HandMessage(raised), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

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
                    _log.LogInformation("Chưa tìm thấy GV phòng {Room}.", _options.Config.RoomId);
                else
                    established = await RunSessionAsync(endpoint, ct).ConfigureAwait(false);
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
            catch (Exception ex)
            {
                // Lỗi lạ khi xử lý một gói tin: nối lại thay vì để cả Agent dừng (máy biến mất khỏi phòng tới lần đăng nhập sau)
                _log.LogError(ex, "Phiên kết nối GV gặp lỗi không mong đợi, sẽ kết nối lại.");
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
        if (!cfg.IsPaired && !TryAdoptPairing(cfg)) return null;
        if (!string.IsNullOrWhiteSpace(cfg.TeacherHost))
        {
            if (IPAddress.TryParse(cfg.TeacherHost, out var ip)) return new IPEndPoint(ip, cfg.TeacherPort);
            var addresses = await Dns.GetHostAddressesAsync(cfg.TeacherHost, AddressFamily.InterNetwork, ct).ConfigureAwait(false);
            return addresses.Length > 0 ? new IPEndPoint(addresses[0], cfg.TeacherPort) : null;
        }

        if (_options.DiscoveryTargets is not null) // test
            return await TeacherDiscovery.FindAsync(cfg.RoomId, cfg.TrustedTeacherFingerprints(), cfg.DiscoveryPort,
                _options.DiscoveryTimeout, _log, ct, _options.DiscoveryTargets, _options.DiscoveryBindAddress).ConfigureAwait(false);

        // Bước nhanh: IP GV lần trước, IP ghi trong student.json, broadcast. Không thấy thì quét các dải mạng khai báo
        // (GV ở Wi-Fi/VLAN khác), tối đa mỗi phút một lần để không làm ồn mạng khi GV chưa mở phòng.
        var found = await TeacherDiscovery.FindAsync(cfg.RoomId, cfg.TrustedTeacherFingerprints(), cfg.DiscoveryPort,
            _options.DiscoveryTimeout, _log, ct, DiscoveryPlan.QuickTargets(cfg, _lastTeacher), _options.DiscoveryBindAddress).ConfigureAwait(false);
        if (found is null && Environment.TickCount64 - _lastSweep >= 60_000)
        {
            var sweep = DiscoveryPlan.SweepTargets(cfg);
            if (sweep.Count > 0)
            {
                _lastSweep = Environment.TickCount64;
                _log.LogInformation("Dò GV ở {Count} địa chỉ trong các dải mạng khai báo.", sweep.Count);
                found = await TeacherDiscovery.FindAsync(cfg.RoomId, cfg.TrustedTeacherFingerprints(), cfg.DiscoveryPort,
                    _options.DiscoveryTimeout, _log, ct, sweep, _options.DiscoveryBindAddress).ConfigureAwait(false);
            }
        }
        if (found is not null) _lastTeacher = found.Address;
        return found;
    }

    private IPAddress? _lastTeacher;
    private long _lastSweep = long.MinValue / 2;

    private bool _unpairedLogged;

    /// <summary>
    /// Máy chưa ghép đôi (cài chỉ với tên phòng): Agent không tự tin máy GV nào. Helper (SYSTEM) ghép rồi ghi vân tay vào
    /// student.json; ở đây chỉ đọc lại file và nhận vân tay khi file đã có, cùng phòng.
    /// </summary>
    private bool TryAdoptPairing(Config.StudentConfig cfg)
    {
        Config.StudentConfig? disk = null;
        try { disk = _options.ReloadConfig?.Invoke(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { }
        if (disk is { IsPaired: true } && string.Equals(disk.RoomId, cfg.RoomId, StringComparison.OrdinalIgnoreCase) && disk.Validate().Count == 0)
        {
            cfg.TeacherFingerprint = disk.TeacherFingerprint;
            cfg.NextTeacherFingerprint = disk.NextTeacherFingerprint;
            cfg.TeacherHints = disk.TeacherHints;
            // Bộ kiểm chữ ký lệnh được dựng lúc khởi động, khi máy chưa có vân tay GV nào: phải dựng lại, nếu không mọi lệnh
            // (xem màn hình, tin nhắn, giao bài…) đều bị từ chối tới khi Agent khởi động lại, dù TLS vẫn kết nối được.
            _verifier = BuildVerifier();
            _log.LogInformation("Đã ghép đôi với máy GV phòng {Room}, vân tay {Fp}.", cfg.RoomId, Fingerprint.Pretty(cfg.TeacherFingerprint));
            return true;
        }
        if (!_unpairedLogged)
        {
            _log.LogInformation("Chưa ghép đôi với máy GV phòng {Room}: chờ dịch vụ QLPM Helper tìm máy GV (Console mở đúng tên phòng).", cfg.RoomId);
            _unpairedLogged = true;
        }
        return false;
    }

    private bool ValidateTeacherCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null) return false;
        // Chứng chỉ GV tự ký nên bỏ qua lỗi chuỗi/tên; điều kiện DUY NHẤT là khóa công khai khớp vân tay đã pin.
        using var cert2 = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        string actual = Fingerprint.Of(cert2);
        bool ok = _options.Config.TrustedTeacherFingerprints().Any(p => Fingerprint.Matches(actual, p));
        if (!ok) _log.LogWarning("Từ chối máy chủ: vân tay {Actual} không khớp vân tay đã pin.", actual);
        else _serverFingerprint = actual;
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

        // GV đã chuyển sang khóa mới: từ giờ máy này chỉ tin khóa mới (Helper tự đổi khi nhận lệnh ký bằng khóa mới).
        if (_serverFingerprint is { } serverFp && _options.Config.PromoteIfNext(serverFp))
        {
            _verifier = BuildVerifier();
            _log.LogWarning("GV đã dùng khóa mới {Fp}: thôi tin khóa cũ.", Fingerprint.Pretty(serverFp));
        }
        var connection = new FramedConnection(ssl);
        var witness = await CurrentWitnessAsync(handshake.Token).ConfigureAwait(false);
        await connection.SendAsync(new HelloMessage(ProtocolConstants.Version, _options.Config.RoomId,
            _options.MachineName, _options.UserName, _options.AgentVersion, _options.OsVersion,
            _options.MacAddresses ?? NetworkInfo.GetPhysicalMacAddresses(), witness, Caps()), handshake.Token).ConfigureAwait(false);
        _localAddress = (tcp.Client.LocalEndPoint as IPEndPoint)?.Address;

        var reply = await connection.ReceiveAsync(handshake.Token).ConfigureAwait(false);
        if (reply is ByeMessage bye)
        {
            _log.LogWarning("GV từ chối kết nối: {Reason}", bye.Reason);
            return false;
        }
        if (reply is not WelcomeMessage welcome) throw new InvalidDataException("Không nhận được welcome.");

        if (welcome.AuthNonce is { Length: > 0 and <= 128 } nonce)
            await connection.SendAsync(await ProveMachineAsync(nonce, handshake.Token).ConfigureAwait(false), handshake.Token).ConfigureAwait(false);

        var interval = TimeSpan.FromSeconds(Math.Clamp(welcome.HeartbeatSeconds, 1, 60));
        _log.LogInformation("Đã kết nối GV {Teacher} tại {Endpoint} (TLS {Protocol}).", welcome.TeacherName, endpoint, ssl.SslProtocol);
        _connection = connection;
        SetState(AgentState.Connected);
        ResendPendingQuizzes(connection);
        ResendNames(connection);
        if (_handRaised) await connection.SendAsync(new HandMessage(true), handshake.Token).ConfigureAwait(false);

        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var lastFromTeacher = _time.GetUtcNow();
        string reason = "closed";

        // Dò Helper ở vòng riêng để heartbeat không bao giờ bị chậm theo pipe.
        // Máy HS bận (vừa đăng nhập, Defender quét…) có thể trả lời pipe chậm: chờ tới 3s
        // và chỉ báo "unreachable" khi hỏng 2 lần liên tiếp, tránh trạng thái nhấp nháy.
        string helperStatus = HelperStatuses.Unreachable;
        var helperProbe = Task.Run(async () =>
        {
            int failures = 0;
            try
            {
                while (!session.Token.IsCancellationRequested)
                {
                    string probe = await _helper.PingAsync(TimeSpan.FromSeconds(3), session.Token).ConfigureAwait(false);
                    failures = probe == HelperStatuses.Ok ? 0 : failures + 1;
                    if (failures == 0) helperStatus = HelperStatuses.Ok;
                    else if (failures >= 2) helperStatus = HelperStatuses.Unreachable;
                    await Task.Delay(interval, _time, session.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);

        var heartbeat = Task.Run(async () =>
        {
            long seq = 0;
            var dropAfter = interval * ProtocolConstants.MissedHeartbeatsBeforeDrop;
            try
            {
                while (!session.Token.IsCancellationRequested)
                {
                    await connection.SendAsync(new HeartbeatMessage(++seq, _time.GetUtcNow(), helperStatus), session.Token).ConfigureAwait(false);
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

                if (message is VideoFrameMessage vframe)
                {
                    _viewer?.OnUnicast(vframe);
                }
                else if (message is ThumbnailMessage frame)
                {
                    var present = Presentation;
                    if (present is not null && frame.Stream == present.Stream) PresentationFrame?.Invoke(frame);
                }
                else if (message is BlobChunkMessage blob)
                {
                    ReceiveBlob(blob); // ghi ngay trên vòng nhận: lệnh dùng file luôn tới sau các gói của nó
                }
                else if (message is Classroom.SubmitAckMessage ack)
                {
                    ReceiveSubmitAck(ack);
                }
                else if (message is Classroom.QuizAckMessage quizAck)
                {
                    ReceiveQuizAck(quizAck);
                }
                else if (message is Classroom.QuizLobbyMessage lobby)
                {
                    ReceiveQuizLobby(lobby);
                }
                else if (message is Classroom.AssignmentResultMessage result)
                {
                    ReceiveResult(connection, result);
                }
                else if (message is Classroom.ReturnStateMessage returnState)
                {
                    ReturnStateChanged?.Invoke(returnState);
                }
                else if (message is Classroom.QuizReviewMessage review)
                {
                    ReceiveQuizReview(review);
                }
                else if (message is InputMessage input)
                {
                    HandleInput(input); // xử lý ngay trên vòng nhận để giữ đúng thứ tự sự kiện
                }
                else if (message is CommandMessage command)
                {
                    _ = Task.Run(() => HandleCommandAsync(connection, command, session.Token), CancellationToken.None);
                }
                else if (message is ByeMessage b)
                {
                    reason = "teacher:" + b.Reason;
                    _log.LogInformation("GV đóng phiên: {Reason}", b.Reason);
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException or SocketException)
        {
            if (ct.IsCancellationRequested) throw;
            if (reason == "closed") reason = "connection-error";
        }
        finally
        {
            _connection = null;
            StopThumbnails();
            StopControl();
            _transfers.AbortAll();
            SetPresentation(null);
            SetBlank(null); // failsafe: không bao giờ để máy HS bị khóa khi GV không còn kết nối
            session.Cancel();
            try { await Task.WhenAll(heartbeat, helperProbe).ConfigureAwait(false); } catch { }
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

    /// <summary>Khóa của GV đang kết nối (lúc đổi khóa có thể là khóa mới), chưa kết nối thì khóa hiện tại.</summary>
    private string TeacherKey => _serverFingerprint ?? _options.Config.TeacherFingerprint;

    private CommandVerifier BuildVerifier() =>
        new(_options.Config.TrustedTeacherFingerprints(), _options.Config.RoomId, _options.MachineName, _replay, _time);

    private Audit.AuditAnchor? _witness;
    private readonly object _witnessLock = new();

    /// <summary>Mốc nhật ký GV lớn nhất đã thấy: ưu tiên bản Helper lưu (bền, HS không xóa được), không có thì bản trong bộ nhớ.</summary>
    private async Task<Audit.AuditAnchor?> CurrentWitnessAsync(CancellationToken ct)
    {
        Audit.AuditAnchor? fromHelper = null;
        try { fromHelper = await _helper.GetWitnessAsync(TeacherKey, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        lock (_witnessLock)
            return fromHelper is not null && (_witness is null || fromHelper.Seq >= _witness.Seq) ? fromHelper : _witness;
    }

    private void Witness(CommandBody body, SignedCommand signed)
    {
        if (body.AuditSeq is not > 0 || !Fingerprint.IsValid(body.AuditHash)) return;
        lock (_witnessLock)
            if (_witness is null || body.AuditSeq > _witness.Seq) _witness = new Audit.AuditAnchor(body.AuditSeq.Value, body.AuditHash!);
        _ = Task.Run(() => _helper.WitnessAsync(signed, CancellationToken.None));
    }

    private async Task<MachineAuthMessage> ProveMachineAsync(string nonce, CancellationToken ct)
    {
        var request = new MachineAuthRequest(nonce, _options.Config.RoomId, TeacherKey, _options.MachineName);
        (MachineAuthProof? proof, string? error) result;
        try
        {
            result = _options.MachineSigner is { } signer
                ? await signer(request, ct).ConfigureAwait(false)
                : await _helper.AuthAsync(request, TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            result = (null, "signer-error");
        }
        if (result.proof is null) _log.LogWarning("Không xác thực được khóa máy: {Error}", result.error);
        return result.proof is { } p ? new MachineAuthMessage(p.PublicKey, p.Signature) : new MachineAuthMessage(null, null, result.error ?? "unknown");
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
            Witness(body, message.Command);
            _log.LogInformation("Nhận lệnh {Type} ({Id}).", body.Type, body.Id);
            try
            {
                result = body.Type switch
                {
                    CommandTypes.AgentPing => Ok(body, new { machine = _options.MachineName, user = _options.UserName, time = _time.GetUtcNow() }),
                    CommandTypes.ScreenThumbsStart => StartThumbnails(body, connection, ct),
                    CommandTypes.ScreenThumbsStop => StopThumbnailsCommand(body),
                    CommandTypes.MessageShow => ShowMessage(body),
                    CommandTypes.HandLower => await LowerHandAsync(body).ConfigureAwait(false),
                    CommandTypes.ScreenBlank => Blank(body),
                    CommandTypes.ScreenUnblank => Unblank(body),
                    CommandTypes.ControlStart => StartControl(body, connection, ct),
                    CommandTypes.ControlStop => StopControlCommand(body),
                    CommandTypes.PresentStart => StartPresentation(body),
                    CommandTypes.PresentStop => StopPresentation(body),
                    CommandTypes.AssignmentGive => GiveAssignment(body),
                    CommandTypes.AssignmentCollect => Collect(body),
                    CommandTypes.AssignmentUpdate => UpdateAssignment(body),
                    CommandTypes.AssignmentReturnOpen => OpenReturn(body),
                    CommandTypes.AssignmentReturnClose => CloseReturn(body),
                    CommandTypes.QuizStart => StartQuiz(body, message.Command),
                    CommandTypes.QuizStop => StopQuiz(body, message.Command),
                    CommandTypes.QuizLobby => OpenQuizLobby(body),
                    CommandTypes.QuizExtend => ExtendQuiz(body, message.Command),
                    CommandTypes.QuizPause => PauseQuiz(body, message.Command),
                    CommandTypes.LessonOpen => OpenLesson(body),
                    CommandTypes.LessonClose => CloseLesson(body),
                    CommandTypes.FilesPush => PushFiles(body),
                    CommandTypes.BrowserClose => await CloseBrowsersAsync(body).ConfigureAwait(false),
                    CommandTypes.Spotlight => Spotlight(body),
                    CommandTypes.AgentInventory => await InventoryAsync(body, ct).ConfigureAwait(false),
                    CommandTypes.AgentWake => await WakeOthersAsync(body, ct).ConfigureAwait(false),
                    CommandTypes.HelperRoomMove => await MoveRoomAsync(body, message.Command, ct).ConfigureAwait(false),
                    CommandTypes.HelperTrustRotate => await RotateTrustAsync(body, message.Command, ct).ConfigureAwait(false),
                    CommandTypes.HelperDeploy => await ForwardDeployAsync(body, message.Command, ct).ConfigureAwait(false),
                    var t when CommandTypes.IsHelperCommand(t) => await ForwardToHelperAsync(body, message.Command, ct).ConfigureAwait(false),
                    _ => new CommandResultMessage(body.Id, false, "unknown-command"),
                };
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Lệnh {Type} lỗi.", body.Type);
                result = new CommandResultMessage(body.Id, false, "handler-error");
            }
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

    private static async Task SendQuietlyAsync(FramedConnection conn, Message message)
    {
        try { await conn.SendAsync(message, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    /// <summary>Số liệu buổi chiếu H.264 (để chẩn đoán): khung nhận qua multicast, đã xin unicast chưa.</summary>
    public (long MulticastFrames, bool Unicast)? VideoStats => _viewer is { } v ? (v.MulticastFrames, v.UnicastRequested) : null;

    private static CommandResultMessage Ok(CommandBody body, object? data = null) =>
        new(body.Id, true, null, data is null ? null : JsonSerializer.SerializeToElement(data, QlpmJson.Options));

    private CommandResultMessage StartThumbnails(CommandBody body, FramedConnection connection, CancellationToken sessionToken)
    {
        var settings = (CommandArgs.Read<ThumbnailSettings>(body.Args) ?? new ThumbnailSettings()).Clamp();
        CancellationTokenSource cts;
        lock (_thumbLock)
        {
            _thumbCts?.Cancel();
            cts = _thumbCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        }
        SetMonitoring(true);

        var streamer = new ThumbnailStreamer(_capturer, (m, t) => connection.SendAsync(m, t), _log, _time);
        _ = Task.Run(async () =>
        {
            try { await streamer.RunAsync(settings, cts.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            catch (Exception ex) { _log.LogError(ex, "Luồng ảnh màn hình lỗi."); }
            finally
            {
                lock (_thumbLock)
                {
                    if (ReferenceEquals(_thumbCts, cts)) { _thumbCts = null; SetMonitoring(false); }
                }
            }
        }, CancellationToken.None);
        return Ok(body, new { settings.MaxWidth, settings.IntervalMs });
    }

    private CommandResultMessage StopThumbnailsCommand(CommandBody body)
    {
        StopThumbnails();
        return Ok(body);
    }

    private void StopThumbnails()
    {
        lock (_thumbLock)
        {
            _thumbCts?.Cancel();
            _thumbCts = null;
        }
        SetMonitoring(false);
    }

    private CommandResultMessage ShowMessage(CommandBody body)
    {
        var args = CommandArgs.Read<MessageArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        MessageReceived?.Invoke(args! with { Text = args!.Text ?? "" });
        return Ok(body);
    }

    private async Task<CommandResultMessage> LowerHandAsync(CommandBody body)
    {
        await SetHandRaisedAsync(false).ConfigureAwait(false);
        return Ok(body);
    }

    private async Task<CommandResultMessage> ForwardToHelperAsync(CommandBody body, SignedCommand signed, CancellationToken ct)
    {
        var response = await _helper.ExecAsync(signed, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        return new CommandResultMessage(body.Id, response.Ok, response.Error, response.Data);
    }

    private CommandResultMessage StartControl(CommandBody body, FramedConnection connection, CancellationToken sessionToken)
    {
        var args = CommandArgs.Read<ControlArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        args = args!.Clamp();

        var cts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        ControlSession? previous;
        lock (_controlLock)
        {
            previous = _control;
            _control = new ControlSession(args, cts);
        }
        if (previous is not null) { previous.Cts.Cancel(); _injector.ReleaseAll(); }
        _log.LogInformation("GV mở phiên {Mode} {Stream} ({Width}px, {Interval} ms).",
            args.ViewOnly ? "xem" : "điều khiển", args.Stream, args.MaxWidth, args.IntervalMs);
        ControlChanged?.Invoke(args);

        string? display = args.Display;
        var streamer = new ThumbnailStreamer(_capturer, (m, t) => connection.SendAsync(m, t), _log, _time)
        {
            QualityRange = (args.MinQuality, args.MaxQuality),
            Region = () => ControlRegion(display),
        };
        _ = Task.Run(async () =>
        {
            try { await streamer.RunAsync(args.MaxWidth, TimeSpan.FromMilliseconds(args.IntervalMs), args.Stream, cts.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            catch (Exception ex) { _log.LogError(ex, "Luồng hình điều khiển lỗi."); }
        }, CancellationToken.None);

        // Báo danh sách màn hình để Console cho chọn (chỉ hiện khi có từ 2 màn hình).
        var displays = _displays();
        var chosen = display is null || displays.Count <= 1 ? null : Agent.Displays.Resolve(displays, display);
        return Ok(body, new
        {
            args.Stream, args.MaxWidth, args.IntervalMs, args.ViewOnly, args.Projected,
            display = chosen?.Id ?? Agent.Displays.All,
            displays = displays.Select((d, i) => new DisplayChoice(d.Id, Agent.Displays.Label(d, i), d.Width, d.Height, d.Primary)).ToList(),
        });
    }

    private CommandResultMessage StopControlCommand(CommandBody body)
    {
        var stats = StopControl();
        return Ok(body, new { input = stats?.Snapshot(), orphanPackets = Interlocked.Exchange(ref _orphanInputPackets, 0) });
    }

    private InputStats? StopControl()
    {
        ControlSession? current;
        lock (_controlLock)
        {
            current = _control;
            _control = null;
        }
        if (current is null) return null;
        current.Cts.Cancel();
        _injector.ReleaseAll();
        var s = current.Stats;
        _log.LogInformation("Kết thúc phiên điều khiển {Stream}: {Packets} gói, {Events} sự kiện, phát {Injected}, lỗi {Failed}, không hợp lệ {Invalid}.",
            current.Args.Stream, s.Packets, s.Events, s.Injected, s.Failed, s.Invalid);
        ControlChanged?.Invoke(null);
        return s;
    }

    private void HandleInput(InputMessage input)
    {
        ControlSession? session;
        lock (_controlLock) session = _control;
        var args = session?.Args;
        if (args is null || args.ViewOnly || args.Stream != input.Stream || input.Events is null)
        {
            // không có phiên tương ứng: bỏ
            if (Interlocked.Increment(ref _orphanInputPackets) == 1)
                _log.LogWarning("Bỏ gói input không thuộc phiên điều khiển nào (stream {Stream}, phiên hiện tại {Current}, chỉ xem {ViewOnly}).",
                    input.Stream, args?.Stream ?? "-", args?.ViewOnly);
            return;
        }
        var stats = session!.Stats;
        if (++stats.Packets == 1) _log.LogInformation("Nhận gói input đầu tiên của phiên {Stream}.", args.Stream);
        // Chụp riêng một màn hình: tọa độ trên ảnh → tọa độ trên toàn màn hình ảo.
        ScreenRect? region = null;
        ScreenRect desk = default;
        if (args.Display is not null && input.Events.Any(e => e?.Kind == InputKinds.Move))
        {
            var list = _displays();
            if (list.Count > 1 && Agent.Displays.Resolve(list, args.Display) is { } d) { region = d.Bounds; desk = Agent.Displays.VirtualBounds(list); }
        }
        foreach (var raw in input.Events.Take(InputMessage.MaxEvents))
        {
            var e = raw;
            stats.Events++;
            if (e is null || !InputValidation.IsValid(e)) { stats.Invalid++; continue; }
            if (region is { } r && e.Kind == InputKinds.Move)
            {
                var (x, y) = Agent.Displays.MapToVirtualDesk(e.X, e.Y, r, desk);
                e = e with { X = x, Y = y };
            }
            if (_injector.Inject(e)) stats.Injected++;
            else if (++stats.Failed <= 3) _log.LogWarning("SendInput thất bại cho {Kind} (lỗi Win32 {Error}).", e.Kind, System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
        }
    }

    private void ReceiveBlob(BlobChunkMessage blob)
    {
        byte[] data;
        try { data = Convert.FromBase64String(blob.Data ?? ""); }
        catch (FormatException) { return; }
        string? error = _transfers.Write(blob.TransferId, blob.Offset, blob.Total, data);
        if (error is not null) _log.LogWarning("Bỏ gói file {Id} @{Offset}: {Error}", blob.TransferId, blob.Offset, error);
    }

    /// <summary>Chuyển lệnh cài kèm đường dẫn file đã nhận cho Helper; chờ tới khi cài xong.</summary>
    private async Task<CommandResultMessage> ForwardDeployAsync(CommandBody body, SignedCommand signed, CancellationToken ct)
    {
        var args = CommandArgs.Read<Admin.DeployArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        string? path = _transfers.Complete(args!.TransferId, args.Size);
        if (path is null) return new CommandResultMessage(body.Id, false, "file-incomplete");
        try
        {
            _log.LogInformation("Chuyển gói {File} ({Size} byte) cho Helper cài.", args.FileName, args.Size);
            var response = await _helper.ExecAsync(signed, TimeSpan.FromMinutes(args.TimeoutMinutes + 2), ct, path).ConfigureAwait(false);
            return new CommandResultMessage(body.Id, response.Ok, response.Error, response.Data);
        }
        finally
        {
            _transfers.Delete(args.TransferId);
        }
    }

    private CommandResultMessage StartPresentation(CommandBody body)
    {
        var args = CommandArgs.Read<PresentArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        SetPresentation(args);
        return Ok(body, new { presenting = true });
    }

    private CommandResultMessage StopPresentation(CommandBody body)
    {
        SetPresentation(null);
        return Ok(body, new { presenting = false });
    }

    private static readonly Lazy<bool> CanDecodeH264 = new(() =>
    {
        try { using var d = Media.H264Decoder.TryCreate(); return d is not null; }
        catch (Exception) { return false; }
    });

    private IReadOnlyList<string> Caps() => _options.Caps ?? (CanDecodeH264.Value
        ? [AgentCaps.H264, AgentCaps.Multicast, AgentCaps.RichQuiz, AgentCaps.QuizLobby, AgentCaps.Assignments2, AgentCaps.Assignments3]
        : [AgentCaps.RichQuiz, AgentCaps.QuizLobby, AgentCaps.Assignments2, AgentCaps.Assignments3]);

    private IPAddress? _localAddress;
    private Media.VideoViewer? _viewer;

    /// <summary>Ảnh đã giải nén của buổi chiếu H.264 (BGRA).</summary>
    public event Action<Media.H264Decoder.DecodedFrame>? PresentationPicture;

    private void SetPresentation(PresentArgs? args)
    {
        Media.VideoViewer? oldViewer;
        lock (_presentLock)
        {
            if (args == _present) return;
            _present = args;
            oldViewer = _viewer;
            _viewer = null;
            var conn = _connection;
            if (args is { Codec: AgentCaps.H264 } && conn is not null)
            {
                var viewer = new Media.VideoViewer(args, fb => SendQuietlyAsync(conn, fb), _log, _localAddress, _options.DecoderFactory)
                {
                    MulticastTimeout = _options.MulticastTimeout,
                };
                viewer.Picture += p => PresentationPicture?.Invoke(p);
                _viewer = viewer;
                viewer.Start();
            }
        }
        oldViewer?.Dispose();
        _log.LogInformation(args is null ? "Dừng chiếu màn hình GV." : "GV bắt đầu chiếu màn hình.");
        PresentationChanged?.Invoke(args);
    }

    private CommandResultMessage Blank(CommandBody body)
    {
        var args = CommandArgs.Read<BlankArgs>(body.Args) ?? new BlankArgs();
        string? error = args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        SetBlank(args);
        return Ok(body, new { blanked = true });
    }

    private CommandResultMessage Unblank(CommandBody body)
    {
        SetBlank(null);
        return Ok(body, new { blanked = false });
    }

    private void SetBlank(BlankArgs? args)
    {
        lock (_blankLock)
        {
            if (args is null && _blank is null) return;
            _blank = args;
        }
        _log.LogInformation(args is null ? "Mở khóa màn hình." : "Khóa màn hình theo lệnh GV.");
        BlankChanged?.Invoke(args);
    }

    private void SetMonitoring(bool value)
    {
        if (Monitoring == value) return;
        Monitoring = value;
        MonitoringChanged?.Invoke(value);
    }

    private void SetState(AgentState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(state);
    }
}
