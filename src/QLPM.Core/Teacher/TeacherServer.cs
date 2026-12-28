using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Discovery;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Teacher;

/// <summary>
/// Phía Console: nghe TLS, nhận Agent, theo dõi heartbeat, gửi lệnh đã ký, ghi audit.
/// Không phụ thuộc UI để test được.
/// </summary>
public sealed class TeacherServer : IAsyncDisposable
{
    private const int MaxSessions = 512;

    private readonly TeacherIdentity _identity;
    private readonly TeacherSettings _settings;
    private readonly AuditLog _audit;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;
    private TeacherDiscoveryResponder? _discovery;
    private readonly List<Task> _loops = [];

    public TeacherServer(TeacherIdentity identity, TeacherSettings settings, AuditLog audit, ILogger log, TimeProvider? time = null)
    {
        _identity = identity;
        _settings = settings;
        _audit = audit;
        _log = log;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Có máy mới kết nối hoặc trạng thái (heartbeat, Helper) thay đổi.</summary>
    public event Action<StudentInfo>? StudentChanged;
    /// <summary>Máy rớt kết nối (Online = false).</summary>
    public event Action<StudentInfo>? StudentDisconnected;
    /// <summary>Ảnh màn hình thu nhỏ mới (tên máy, thông điệp). Gọi trên luồng mạng.</summary>
    public event Action<string, ThumbnailMessage>? ThumbnailReceived;
    /// <summary>Máy HS phản hồi buổi chiếu H.264 (xin khung khóa / xin unicast).</summary>
    public event Action<string, PresentFeedbackMessage>? PresentFeedback;
    /// <summary>Khung hình của phiên điều khiển (thumb có Stream).</summary>
    public event Action<string, ThumbnailMessage>? ScreenFrameReceived;

    /// <summary>
    /// Lưu bài nộp đã kiểm SHA-256: (máy, thông điệp, file tạm theo thứ tự Files) → (lỗi, mã kiểm tra).
    /// Không gán thì mọi bài nộp bị từ chối.
    /// </summary>
    public Func<string, Classroom.SubmitMessage, IReadOnlyList<string>, (string? Error, string? Receipt)>? SubmissionHandler { get; set; }

    /// <summary>Máy HS không gửi được bài GV yêu cầu thu, hoặc bài thu gửi tới bị từ chối (<c>rejected</c>, mã do Console đặt).</summary>
    public Action<string, Classroom.CollectReportMessage, bool>? CollectReportHandler { get; set; }

    /// <summary>HS chọn tên cho một bài.</summary>
    public Action<string, Classroom.AssignmentNamesMessage>? AssignmentNamesHandler { get; set; }

    /// <summary>Máy HS đã nhận (hoặc không nhận được) kết quả chấm.</summary>
    public Action<string, Classroom.AssignmentResultAckMessage>? ResultAckHandler { get; set; }

    /// <summary>HS chọn tên để xem kết quả.</summary>
    public Func<string, Classroom.ReturnPickMessage, Task>? ReturnPickHandler { get; set; }

    /// <summary>Ghi câu trả lời bài thi/bình chọn; trả ack để gửi lại máy HS (null: không trả lời, vd. lưu tạm).</summary>
    public Func<string, Classroom.QuizAnswerMessage, Classroom.QuizAckMessage?>? QuizHandler { get; set; }

    /// <summary>HS chọn tên ở phòng chờ ca thi; trả trạng thái phòng chờ gửi lại máy đó.</summary>
    public Func<string, Classroom.QuizJoinMessage, Classroom.QuizLobbyMessage?>? QuizJoinHandler { get; set; }

    /// <summary>Dữ liệu trang bài giảng gửi về (máy, thông điệp).</summary>
    public Action<string, Classroom.LessonReportMessage>? LessonReportHandler { get; set; }
    /// <summary>Sự kiện thi nghiêm ngặt từ máy HS (rời cửa sổ thi, đóng ứng dụng cấm…). Trả bản ghi đã nhận hoặc null nếu bỏ.</summary>
    public Func<string, Classroom.ExamEventMessage, Classroom.ExamEventRecord?>? ExamEventHandler { get; set; }

    /// <summary>Giới hạn một file HS gửi lên (Console còn kiểm theo bài).</summary>
    public const long MaxInboundFileBytes = (long)Classroom.AssignmentLimits.MaxSubmitMBLimit << 20;

    /// <summary>
    /// Máy có được nhận lệnh và gửi dữ liệu lên (bài nộp, bài thi…) không. Console đặt theo duyệt máy + xác thực khóa
    /// máy; null = mọi máy (test). Kiểm lại ở đây để máy chưa duyệt không bao giờ nhận lệnh dù UI có sót.
    /// </summary>
    public Func<StudentInfo, bool>? Authorize { get; set; }

    /// <summary>Nhật ký bị cắt hoặc bị sửa (phát hiện nhờ mốc máy HS báo lại). Tham số: máy báo, kết quả, mốc.</summary>
    public event Action<string, AnchorCheck, AuditAnchor>? AuditTamperDetected;

    private bool IsAuthorized(Session s) => Authorize is not { } f || f(s.Snapshot());

    /// <summary>Nếu khác null: tự gửi lệnh bắt đầu xem màn hình cho mỗi máy vừa kết nối.</summary>
    public ThumbnailSettings? AutoThumbnails { get; set; }

    public int TlsPort => ((IPEndPoint?)_listener?.LocalEndpoint)?.Port ?? 0;
    public int DiscoveryPort => _discovery?.LocalPort ?? 0;
    public string Fingerprint => _identity.Fingerprint;
    public TimeSpan HeartbeatInterval => TimeSpan.FromSeconds(Math.Clamp(_settings.HeartbeatSeconds, 1, 60));

    public IReadOnlyList<StudentInfo> Students => _sessions.Values.Select(s => s.Snapshot()).ToList();

    public void Start()
    {
        var bind = IPAddress.Parse(_settings.ListenAddress);
        var listener = StartTcpListener(bind, _settings.TlsPort);

        TeacherDiscoveryResponder discovery;
        try
        {
            discovery = new TeacherDiscoveryResponder(bind, _settings.DiscoveryPort, () => new DiscoveryPacket
            {
                T = DiscoveryPacket.TeacherType,
                Room = _settings.RoomId,
                Port = TlsPort,
                Fp = _identity.Fingerprint,
                Name = _settings.TeacherName,
            }, _log);
        }
        catch (SocketException ex)
        {
            listener.Stop(); // không để TCP mở dở khi UDP lỗi
            if (IsPortConflict(ex)) throw PortDiagnostics.Diagnose(ProtocolType.Udp, _settings.DiscoveryPort, ex, "discoveryPort");
            throw;
        }
        _listener = listener;
        _discovery = discovery;

        _loops.Add(Task.Run(() => AcceptLoopAsync(_cts.Token)));
        _loops.Add(Task.Run(() => _discovery.RunAsync(_cts.Token)));

        _audit.Append("console.start", new { room = _settings.RoomId, fingerprint = _identity.Fingerprint, tlsPort = TlsPort, discoveryPort = DiscoveryPort });
        _log.LogInformation("Console nghe TLS {Address}:{Port}, discovery UDP {DPort}, phòng {Room}.",
            bind, TlsPort, DiscoveryPort, _settings.RoomId);
    }

    /// <summary>
    /// Mở cổng TCP ở chế độ độc quyền (SO_EXCLUSIVEADDRUSE). Không có nó, Windows cho chương trình mở sau nghe cùng cổng
    /// trên một IP cụ thể (vd. 192.168.1.10:cổng) trong khi Console nghe 0.0.0.0: kết nối từ máy HS tới IP đó sẽ vào
    /// chương trình kia, Console vẫn "đang chạy" nhưng mất máy. Không bật ReuseAddress: cổng đã có người giữ thì báo rõ,
    /// không chen vào cổng của họ.
    /// </summary>
    private TcpListener StartTcpListener(IPAddress bind, int port)
    {
        var listener = new TcpListener(bind, port) { ExclusiveAddressUse = true };
        try
        {
            listener.Start();
            return listener;
        }
        catch (SocketException ex) when (IsPortConflict(ex))
        {
            listener.Stop();
            // Không ai đang nghe cổng này: lỗi do kết nối cũ của chính Console (TIME_WAIT sau khi dừng phòng) chặn bind
            // độc quyền. Mở lại kiểu thường để GV không phải đợi vài phút; chỉ trường hợp này mới mất bảo vệ độc quyền.
            if (OperatingSystem.IsWindows() && port != 0 &&
                PortDiagnostics.FindOwners(ProtocolType.Tcp, port).All(o => o.ProcessId == Environment.ProcessId))
            {
                var fallback = new TcpListener(bind, port);
                try
                {
                    fallback.Start();
                    _log.LogWarning("Cổng TCP {Port}: không mở độc quyền được (còn kết nối cũ), đã mở kiểu thường.", port);
                    return fallback;
                }
                catch (SocketException ex2) when (IsPortConflict(ex2))
                {
                    fallback.Stop();
                    throw PortDiagnostics.Diagnose(ProtocolType.Tcp, port, ex2, "tlsPort");
                }
            }
            throw PortDiagnostics.Diagnose(ProtocolType.Tcp, port, ex, "tlsPort");
        }
    }

    private static bool IsPortConflict(SocketException ex) =>
        ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied;

    /// <summary>Gửi một file tới máy HS thành các gói blob nối tiếp (TCP tự điều tiết tốc độ).</summary>
    public async Task<bool> SendFileAsync(string machineName, string transferId, string path, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        if (!_sessions.TryGetValue(machineName, out var session)) return false;
        await using var file = File.OpenRead(path);
        long total = file.Length, offset = 0;
        var buffer = new byte[BlobChunkMessage.ChunkBytes];
        try
        {
            int read;
            while ((read = await file.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await session.Connection.SendAsync(new BlobChunkMessage(transferId, offset, total, Convert.ToBase64String(buffer, 0, read)), ct).ConfigureAwait(false);
                offset += read;
                progress?.Report(offset);
            }
            return offset == total;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>Máy đang kết nối và được phép nhận dữ liệu của lớp.</summary>
    public bool IsApproved(string machineName) => _sessions.TryGetValue(machineName, out var session) && IsAuthorized(session);

    /// <summary>Gửi một gói riêng cho một máy đã duyệt. False: không kết nối, chưa duyệt hoặc mất mạng.</summary>
    public async Task<bool> SendPrivateAsync(string machineName, Message message, CancellationToken ct = default) =>
        IsApproved(machineName) && await SendToManyAsync([machineName], message, ct).ConfigureAwait(false) == 1;

    /// <summary>Gửi cùng một gói tới nhiều máy song song (khung chiếu màn hình). Trả số máy gửi được.</summary>
    public async Task<int> SendToManyAsync(IEnumerable<string> machineNames, Message message, CancellationToken ct = default)
    {
        byte[] bytes = FramedConnection.Serialize(message); // mã hóa một lần cho mọi máy
        var tasks = machineNames.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(m => _sessions.TryGetValue(m, out var s) ? s : null)
            .Where(s => s is not null)
            .Select(async s =>
            {
                try { await s!.Connection.SendSerializedAsync(bytes, ct).ConfigureAwait(false); return 1; }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { return 0; }
            });
        return (await Task.WhenAll(tasks).ConfigureAwait(false)).Sum();
    }

    /// <summary>Gửi thông điệp đã mã hóa sẵn (<see cref="FramedConnection.Serialize"/>) tới một máy. False nếu máy không còn kết nối.</summary>
    public async Task<bool> SendSerializedAsync(string machineName, byte[] payload, CancellationToken ct = default)
    {
        if (!_sessions.TryGetValue(machineName, out var session)) return false;
        try
        {
            await session.Connection.SendSerializedAsync(payload, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Gửi gói chuột/bàn phím của phiên điều khiển. False nếu máy không còn kết nối.</summary>
    public async Task<bool> SendInputAsync(string machineName, InputMessage input, CancellationToken ct = default)
    {
        if (!_sessions.TryGetValue(machineName, out var session)) return false;
        try
        {
            await session.Connection.SendAsync(input, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<CommandResultMessage> SendCommandAsync(string machineName, string type, JsonElement? args = null,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (!_sessions.TryGetValue(machineName, out var session))
            return new CommandResultMessage("", false, "offline");

        if (!IsAuthorized(session)) return new CommandResultMessage("", false, "not-approved");

        var body = _identity.Signer.CreateBody(type, _settings.RoomId, session.MachineName, args);
        // Ghi nhật ký TRƯỚC khi ký, rồi gắn mốc (seq, hash) của chính dòng đó vào lệnh: máy HS giữ mốc làm nhân chứng.
        var issued = _audit.Append("command.issued", new { id = body.Id, type, target = session.MachineName, args = AuditArgs(args) });
        body = body with { AuditSeq = issued.Seq, AuditHash = issued.Hash };
        var signed = _identity.Signer.Sign(body);
        var tcs = new TaskCompletionSource<CommandResultMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Pending[body.Id] = tcs;

        try
        {
            await session.Connection.SendAsync(new CommandMessage(signed), ct).ConfigureAwait(false);
            var result = await tcs.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            _audit.Append("command.result", new { id = body.Id, ok = result.Ok, error = result.Error });
            return result;
        }
        catch (TimeoutException)
        {
            _audit.Append("command.result", new { id = body.Id, ok = false, error = "timeout" });
            return new CommandResultMessage(body.Id, false, "timeout");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _audit.Append("command.result", new { id = body.Id, ok = false, error = "send-failed" });
            return new CommandResultMessage(body.Id, false, "send-failed");
        }
        finally
        {
            session.Pending.TryRemove(body.Id, out _);
        }
    }

    private const int MaxAuditArgsChars = 32_000;

    /// <summary>
    /// Tham số ghi vào nhật ký. Đề thi có ảnh dài tới vài MB: ghi nguyên cho từng máy thì mỗi ca thi làm nhật ký phình cả trăm MB, nên chỉ ghi
    /// độ dài và SHA-256 (đủ để đối chiếu với đề đã lưu).
    /// </summary>
    private static JsonElement? AuditArgs(JsonElement? args)
    {
        if (args is not { } a || a.GetRawText() is not { Length: > MaxAuditArgsChars } text) return args;
        return JsonSerializer.SerializeToElement(new
        {
            id = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("id", out var id) ? id.ToString() : null,
            length = text.Length, sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))),
        }, QlpmJson.Options);
    }

    /// <summary>Gửi cùng một lệnh (ký riêng cho từng máy) tới các máy chỉ định, hoặc mọi máy đang kết nối nếu null.</summary>
    public async Task<IReadOnlyDictionary<string, CommandResultMessage>> SendCommandToManyAsync(IEnumerable<string>? machines, string type,
        JsonElement? args = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var targets = (machines ?? _sessions.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var tasks = targets.Select(m => SendCommandAsync(m, type, args, timeout, ct)).ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return targets.Zip(results).ToDictionary(p => p.First, p => p.Second, StringComparer.OrdinalIgnoreCase);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex)
            {
                _log.LogWarning("Accept lỗi: {Code}", ex.SocketErrorCode);
                continue;
            }

            if (_sessions.Count >= MaxSessions)
            {
                client.Dispose();
                continue;
            }
            _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        client.NoDelay = true;
        string remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
        Session? session = null;

        try
        {
            await using var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshake.CancelAfter(ProtocolConstants.HandshakeTimeout);

            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _identity.Certificate,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificateRequired = false,
                CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
            }, handshake.Token).ConfigureAwait(false);

            var connection = new FramedConnection(ssl);
            var first = await connection.ReceiveAsync(handshake.Token).ConfigureAwait(false);
            if (first is not HelloMessage hello)
            {
                _log.LogWarning("{Remote}: thông điệp đầu không phải hello, đóng.", remote);
                return;
            }

            string? reject = ValidateHello(hello);
            if (reject is not null)
            {
                _log.LogWarning("{Remote}: từ chối {Machine}: {Reason}", remote, hello.MachineName, reject);
                await connection.SendAsync(new ByeMessage(reject), handshake.Token).ConfigureAwait(false);
                return;
            }

            CheckWitness(hello, remote);

            string nonce = MachineAuth.NewNonce();
            await connection.SendAsync(new WelcomeMessage(ProtocolConstants.Version, _settings.TeacherName,
                (int)HeartbeatInterval.TotalSeconds, nonce), handshake.Token).ConfigureAwait(false);

            // Agent mới trả machine-auth ngay sau welcome; Agent cũ gửi heartbeat. Chờ tối đa hết hạn bắt tay.
            var firstAfter = await connection.ReceiveAsync(handshake.Token).ConfigureAwait(false);
            if (firstAfter is null) return;
            string authStatus = MachineAuthStatus.Unsupported;
            string? machineKey = null;
            Message? pending = firstAfter;
            if (firstAfter is MachineAuthMessage auth)
            {
                pending = null;
                if (auth.PublicKey is null)
                    authStatus = MachineAuthStatus.UnavailablePrefix + (auth.Error is { Length: > 0 and <= 64 } e ? e : "unknown");
                else
                {
                    machineKey = MachineAuth.Verify(new MachineAuthRequest(nonce, hello.RoomId, _identity.Fingerprint, hello.MachineName),
                        new MachineAuthProof(auth.PublicKey, auth.Signature ?? ""));
                    authStatus = machineKey is null ? MachineAuthStatus.Failed : MachineAuthStatus.Verified;
                }
            }
            if (authStatus != MachineAuthStatus.Verified)
                _log.LogWarning("{Remote}: máy {Machine} không xác thực được khóa máy ({Status}).", remote, hello.MachineName, authStatus);

            session = new Session(hello, remote, connection, client, _time.GetUtcNow(), ct) { AuthStatus = authStatus, MachineKey = machineKey };
            if (_sessions.TryGetValue(hello.MachineName, out var old))
            {
                // Máy chưa được tin (sai khóa, không chứng minh được khóa) từ địa chỉ khác không được đá máy thật đang kết nối ra:
                // nếu không, HS chỉ cần báo trùng tên là làm bạn mất kết nối giữa giờ thi.
                if (old.Online && remote != old.Remote && IsAuthorized(old) && !IsAuthorized(session))
                {
                    _log.LogWarning("{Remote}: tự xưng là {Machine} nhưng chưa xác thực được, trong khi máy đó đang kết nối từ {Old}. Đã từ chối.",
                        remote, hello.MachineName, old.Remote);
                    _audit.Append("student.reject", new { machine = hello.MachineName, remote, reason = "name-in-use", auth = authStatus });
                    session = null;
                    await connection.SendAsync(new ByeMessage("name-in-use"), handshake.Token).ConfigureAwait(false);
                    return;
                }
                _log.LogInformation("{Machine} kết nối lại, đóng phiên cũ.", hello.MachineName);
                await old.CloseAsync("replaced").ConfigureAwait(false);
            }
            _sessions[hello.MachineName] = session;

            _log.LogInformation("Máy {Machine} ({User}) đã kết nối từ {Remote}.", hello.MachineName, hello.UserName, remote);
            _audit.Append("student.connect", new { machine = hello.MachineName, user = hello.UserName, remote, version = hello.AgentVersion, auth = authStatus, machineKey });
            StudentChanged?.Invoke(session.Snapshot());
            if (AutoThumbnails is { } thumbs)
                Task.Run(() => SendCommandAsync(hello.MachineName, CommandTypes.ScreenThumbsStart, CommandArgs.ToElement(thumbs)), CancellationToken.None).Forget();

            var heartbeat = Task.Run(() => HeartbeatLoopAsync(session), CancellationToken.None);
            await ReceiveLoopAsync(session, pending).ConfigureAwait(false);
            await session.CloseAsync(null).ConfigureAwait(false);
            await heartbeat.ConfigureAwait(false);
        }
        catch (AuthenticationException ex)
        {
            _log.LogWarning("{Remote}: bắt tay TLS thất bại: {Message}", remote, ex.Message);
        }
        catch (OperationCanceledException) when (session is null && !ct.IsCancellationRequested)
        {
            _log.LogWarning("{Remote}: quá thời gian bắt tay.", remote);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            _log.LogDebug("{Remote}: kết nối kết thúc: {Message}", remote, ex.Message);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "{Remote}: lỗi không mong đợi.", remote);
        }
        finally
        {
            if (session is not null)
            {
                session.Online = false;
                session.FailPending();
                session.DisposeInbound();
                _sessions.TryRemove(new KeyValuePair<string, Session>(session.MachineName, session));
                _log.LogInformation("Máy {Machine} mất kết nối.", session.MachineName);
                _audit.Append("student.disconnect", new { machine = session.MachineName, reason = session.CloseReason ?? "closed" });
                StudentDisconnected?.Invoke(session.Snapshot());
            }
        }
    }

    private string? ValidateHello(HelloMessage hello)
    {
        if (hello.ProtocolVersion != ProtocolConstants.Version) return "protocol-version";
        if (!string.Equals(hello.RoomId, _settings.RoomId, StringComparison.OrdinalIgnoreCase)) return "wrong-room";
        if (string.IsNullOrWhiteSpace(hello.MachineName) || hello.MachineName.Length > 64) return "bad-machine-name";
        if ((hello.UserName?.Length ?? 0) > 256) return "bad-user-name";
        if ((hello.MacAddresses?.Count ?? 0) > 16) return "bad-mac-list";
        return null;
    }

    private readonly HashSet<string> _tamperReported = [];

    /// <summary>Đối chiếu mốc nhật ký máy HS báo với nhật ký trên đĩa; lệch thì báo động (mỗi kiểu một lần mỗi lần chạy).</summary>
    private void CheckWitness(HelloMessage hello, string remote)
    {
        if (hello.AuditWitness is not { } anchor) return;
        AnchorCheck check;
        try { check = _audit.CheckAnchor(anchor); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { check = AnchorCheck.Truncated; }
        if (check == AnchorCheck.Ok) return;
        var head = _audit.Head;
        _log.LogError("NHẬT KÝ GV BỊ {Kind}: máy {Machine} ({Remote}) đã nhận lệnh ở dòng {Seq} nhưng nhật ký hiện chỉ tới dòng {Head}.",
            check == AnchorCheck.Truncated ? "CẮT/XÓA" : "SỬA", hello.MachineName, remote, anchor.Seq, head.Seq);
        _audit.Append("audit.tamper", new { kind = check.ToString().ToLowerInvariant(), machine = hello.MachineName, witnessSeq = anchor.Seq, witnessHash = anchor.Hash, headSeq = head.Seq });
        bool first;
        lock (_tamperReported) first = _tamperReported.Add(check + ":" + anchor.Seq);
        if (first) AuditTamperDetected?.Invoke(hello.MachineName, check, anchor);
    }

    private async Task ReceiveLoopAsync(Session session, Message? first = null)
    {
        while (true)
        {
            var message = first ?? await session.Connection.ReceiveAsync(session.Token).ConfigureAwait(false);
            first = null;
            if (message is null) return;
            session.LastSeen = _time.GetUtcNow();
            // Máy chưa được duyệt / chưa xác thực: chỉ giữ kết nối, bỏ mọi dữ liệu gửi lên.
            if (message is Classroom.SubmitMessage or Classroom.QuizAnswerMessage or Classroom.LessonReportMessage or BlobChunkMessage
                    or Classroom.ExamEventMessage or Classroom.QuizJoinMessage or Classroom.CollectReportMessage
                    or Classroom.AssignmentNamesMessage or Classroom.AssignmentResultAckMessage or Classroom.ReturnPickMessage
                && !IsAuthorized(session))
            {
                if (message is Classroom.SubmitMessage s)
                    _ = session.Connection.SendAsync(new Classroom.SubmitAckMessage(s.SubmissionId, false, "not-approved"), CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
                continue;
            }

            switch (message)
            {
                case HeartbeatMessage hb:
                    bool helperChanged = hb.HelperStatus != session.HelperStatus;
                    session.HeartbeatSeq = hb.Seq;
                    session.HelperStatus = hb.HelperStatus;
                    StudentChanged?.Invoke(session.Snapshot());
                    if (helperChanged)
                        _log.LogInformation("{Machine}: Helper = {Status}", session.MachineName, hb.HelperStatus ?? "?");
                    break;
                case CommandResultMessage result:
                    if (session.Pending.TryRemove(result.CommandId, out var tcs)) tcs.TrySetResult(result);
                    break;
                case ThumbnailMessage thumb when thumb.Stream is not null:
                    ScreenFrameReceived?.Invoke(session.MachineName, thumb);
                    break;
                case ThumbnailMessage thumb:
                    ThumbnailReceived?.Invoke(session.MachineName, thumb);
                    break;
                case BlobChunkMessage blob:
                    ReceiveBlob(session, blob);
                    break;
                case Classroom.QuizAnswerMessage answer:
                    var quizAck = QuizHandler?.Invoke(session.MachineName, answer)
                                  ?? (answer.Final ? new Classroom.QuizAckMessage(answer.QuizId, false, "not-accepting") : null);
                    if (quizAck is not null) _ = session.Connection.SendAsync(quizAck, CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
                    if (answer.Final) _audit.Append("quiz.submit", new { machine = session.MachineName, quiz = answer.QuizId, student = answer.StudentName, ok = quizAck?.Ok, score = quizAck?.Score });
                    break;
                case Classroom.QuizJoinMessage join:
                    var lobbyReply = QuizJoinHandler?.Invoke(session.MachineName, join);
                    if (lobbyReply is not null) _ = session.Connection.SendAsync(lobbyReply, CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
                    _audit.Append("quiz.join", new { machine = session.MachineName, quiz = join.QuizId, student = join.StudentName, error = lobbyReply?.Error });
                    break;
                case Classroom.ExamEventMessage exam:
                    if (ExamEventHandler?.Invoke(session.MachineName, exam) is { } accepted && Classroom.ExamEventKinds.IsViolation(accepted.Kind))
                        _audit.Append("exam.violation", new { machine = session.MachineName, quiz = exam.QuizId, kind = exam.Kind, detail = exam.Detail, count = exam.Count });
                    break;
                case Classroom.LessonReportMessage report:
                    LessonReportHandler?.Invoke(session.MachineName, report);
                    break;
                case Classroom.SubmitMessage submit:
                    _ = Task.Run(() => HandleSubmitAsync(session, submit), CancellationToken.None);
                    break;
                case Classroom.AssignmentResultAckMessage resultAck:
                    ResultAckHandler?.Invoke(session.MachineName, resultAck);
                    break;
                case Classroom.ReturnPickMessage pick:
                    // Trả kết quả phải chờ máy này xác nhận, nên không được chạy trên vòng nhận
                    _ = Task.Run(async () =>
                    {
                        try { if (ReturnPickHandler is { } handler) await handler(session.MachineName, pick).ConfigureAwait(false); }
                        catch (Exception ex) { _log.LogError("{Machine}: xử lý chọn tên nhận bài lỗi: {Error}", session.MachineName, ex.Message); }
                    }, CancellationToken.None);
                    break;
                case Classroom.AssignmentNamesMessage names:
                    AssignmentNamesHandler?.Invoke(session.MachineName, names);
                    break;
                case Classroom.CollectReportMessage report:
                    CollectReportHandler?.Invoke(session.MachineName, report, false);
                    break;
                case PresentFeedbackMessage fb:
                    PresentFeedback?.Invoke(session.MachineName, fb);
                    break;
                case HandMessage hand:
                    if (session.HandRaised != hand.Raised)
                    {
                        session.HandRaised = hand.Raised;
                        _audit.Append(hand.Raised ? "student.hand.raise" : "student.hand.lower", new { machine = session.MachineName });
                        _log.LogInformation(hand.Raised ? "✋ {Machine} giơ tay." : "{Machine} hạ tay.", session.MachineName);
                        StudentChanged?.Invoke(session.Snapshot());
                    }
                    break;
                case ByeMessage bye:
                    session.CloseReason = "agent:" + bye.Reason;
                    return;
            }
        }
    }

    private void ReceiveBlob(Session session, BlobChunkMessage blob)
    {
        byte[] data;
        try { data = Convert.FromBase64String(blob.Data ?? ""); }
        catch (FormatException) { return; }
        string? error = session.Inbound.Write(blob.TransferId, blob.Offset, blob.Total, data);
        if (error is not null && blob.Offset == 0)
            _log.LogWarning("{Machine}: bỏ file gửi lên {Id}: {Error}", session.MachineName, blob.TransferId, error);
    }

    private async Task HandleSubmitAsync(Session session, Classroom.SubmitMessage submit)
    {
        var paths = new List<string>();
        string? error = null, receipt = null;
        try
        {
            if (submit.Files is not { Count: > 0 } || submit.Files.Count > Classroom.AssignmentLimits.MaxFiles) error = "bad-files";
            foreach (var file in submit.Files ?? [])
            {
                if (error is not null) break;
                string? path = file.Size == 0 ? session.Inbound.CompleteEmpty(file.TransferId) : session.Inbound.Complete(file.TransferId, file.Size);
                if (path is null) { error = "file-incomplete"; break; }
                paths.Add(path);
                if (!string.Equals(Admin.DeployArgs.HashFile(path), file.Sha256, StringComparison.OrdinalIgnoreCase)) error = "hash-mismatch";
            }
            if (error is null)
            {
                var handler = SubmissionHandler;
                (error, receipt) = handler is null ? ("not-accepting", null) : handler(session.MachineName, submit, paths);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "io-error";
            _log.LogError("{Machine}: lưu bài nộp lỗi: {Message}", session.MachineName, ex.Message);
        }
        finally
        {
            foreach (var p in paths) { try { File.Delete(p); } catch (IOException) { } }
            // Bài bị từ chối giữa chừng: trả chỗ của các file chưa ghép xong, nếu không lần nộp lại sẽ bị "too-many-transfers".
            foreach (var file in submit.Files ?? []) if (file is not null) session.Inbound.Abort(file.TransferId);
        }
        _audit.Append("assignment.submit", new
        {
            machine = session.MachineName, assignment = submit.AssignmentId, submission = submit.SubmissionId,
            student = submit.StudentName, files = submit.Files?.Select(f => new { f.Name, f.Size, f.Sha256 }), submit.Collected, ok = error is null, error, receipt,
        });
        if (error is null) _log.LogInformation("{Machine}: nhận bài nộp của {Student} ({Count} file), mã {Receipt}.", session.MachineName, submit.StudentName, submit.Files!.Count, receipt);
        else _log.LogWarning("{Machine}: từ chối bài nộp: {Error}", session.MachineName, error);
        if (error is not null && submit.Collected) CollectReportHandler?.Invoke(session.MachineName, new Classroom.CollectReportMessage(submit.AssignmentId,
            error == "io-error" ? Classroom.AssignmentStatus.TeacherIo : error), true); // io-error ở đây là máy GV không ghi được
        try { await session.Connection.SendAsync(new Classroom.SubmitAckMessage(submit.SubmissionId, error is null, error, receipt), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    private async Task HeartbeatLoopAsync(Session session)
    {
        long seq = 0;
        var interval = HeartbeatInterval;
        var dropAfter = interval * ProtocolConstants.MissedHeartbeatsBeforeDrop;
        try
        {
            while (!session.Token.IsCancellationRequested)
            {
                await Task.Delay(interval, _time, session.Token).ConfigureAwait(false);
                if (_time.GetUtcNow() - session.LastSeen > dropAfter)
                {
                    _log.LogWarning("{Machine}: mất heartbeat quá {Seconds}s, ngắt.", session.MachineName, dropAfter.TotalSeconds);
                    await session.CloseAsync("heartbeat-timeout").ConfigureAwait(false);
                    return;
                }
                // Máy HS treo trong lúc đang nhận hình thì lượt gửi này chờ mãi: có hạn, để vòng sau còn kiểm được LastSeen mà ngắt máy
                using var sending = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                sending.CancelAfter(dropAfter);
                try { await session.Connection.SendAsync(new HeartbeatMessage(++seq, _time.GetUtcNow()), sending.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!session.Token.IsCancellationRequested) { }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // phiên đã đóng
        }
    }

    private int _disposed;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _cts.Cancel();
        _listener?.Stop();
        _discovery?.Dispose();
        foreach (var s in _sessions.Values) await s.CloseAsync("console-stop").ConfigureAwait(false);
        try { await Task.WhenAll(_loops).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (Exception) { /* đã dừng */ }
        _audit.Append("console.stop", new { room = _settings.RoomId });
        _cts.Dispose();
    }

    private sealed class Session
    {
        private readonly TcpClient _client;
        private readonly CancellationTokenSource _cts;
        private int _closed;

        public Session(HelloMessage hello, string remote, FramedConnection connection, TcpClient client, DateTimeOffset now, CancellationToken serverToken)
        {
            Id = Guid.NewGuid().ToString("N");
            Hello = hello;
            Remote = remote;
            Connection = connection;
            _client = client;
            ConnectedAt = now;
            LastSeen = now;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        }

        public string Id { get; }
        public HelloMessage Hello { get; }

        private Admin.TransferStore? _inbound;
        /// <summary>File HS gửi lên (bài nộp), thư mục tạm riêng của phiên; xóa khi phiên kết thúc.</summary>
        public Admin.TransferStore Inbound => _inbound ??= new Admin.TransferStore(
            Path.Combine(Path.GetTempPath(), "QLPM-inbound", Id), MaxInboundFileBytes);
        public void DisposeInbound() => _inbound?.DeleteDirectory();
        public string MachineName => Hello.MachineName;
        public string Remote { get; }
        public FramedConnection Connection { get; }
        public DateTimeOffset ConnectedAt { get; }
        public DateTimeOffset LastSeen { get; set; }
        public long HeartbeatSeq { get; set; }
        public string? HelperStatus { get; set; }
        public bool Online { get; set; } = true;
        public bool HandRaised { get; set; }
        public string? CloseReason { get; set; }
        public string AuthStatus { get; init; } = MachineAuthStatus.Pending;
        public string? MachineKey { get; init; }
        public CancellationToken Token => _cts.Token;
        public ConcurrentDictionary<string, TaskCompletionSource<CommandResultMessage>> Pending { get; } = new();

        public StudentInfo Snapshot() => new(Id, Hello.MachineName, Hello.UserName, Remote, Hello.AgentVersion,
            Hello.OsVersion, ConnectedAt, LastSeen, HeartbeatSeq, HelperStatus, Online, HandRaised, Hello.MacAddresses, AuthStatus, MachineKey,
            Hello.Caps?.Take(16).Where(c => c is { Length: <= 32 }).ToList());

        public async Task CloseAsync(string? reason)
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1) return;
            CloseReason ??= reason;
            if (reason is not null)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await Connection.SendAsync(new ByeMessage(reason), cts.Token).ConfigureAwait(false);
                }
                catch (Exception) { /* có thể đã đứt */ }
            }
            _cts.Cancel();
            _client.Close(); // buộc ReadAsync đang chờ phải thoát
        }

        public void FailPending()
        {
            foreach (var (id, tcs) in Pending)
                tcs.TrySetResult(new CommandResultMessage(id, false, "disconnected"));
            Pending.Clear();
        }
    }
}
