using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Extensions.Hosting.WindowsServices;
using QLPM.Core;
using QLPM.Core.Admin;
using QLPM.Core.Config;
using QLPM.Core.Helper;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Helper;

public sealed class HelperOptions
{
    public required string ConfigPath { get; init; }
    public required string PipeName { get; init; }
}

public sealed class HelperWorker(HelperOptions options, WebPolicyManager web, Win32Power power, NetConfigManager net, PackageInstaller installer,
    IPackageBackend packages, InputProxyManager proxies, ExamSessionPolicy examPolicy, ILogger<HelperWorker> log) : BackgroundService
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
        _ = Task.Run(() => PairLoopAsync(stoppingToken), CancellationToken.None);

        // Lọc web: áp lại nếu còn hạn thuê, gỡ nếu đã hết (vd. máy tắt giữa giờ). Sau đó kiểm tra hạn mỗi 5s.
        try { web.Restore(); }
        catch (Exception ex) { log.LogError(ex, "Khôi phục chính sách web lỗi."); }
        try { examPolicy.Restore(); }
        catch (Exception ex) { log.LogError(ex, "Khôi phục chính sách thi lỗi."); }
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try { web.CheckExpiry(); }
                catch (Exception ex) { log.LogError(ex, "Gỡ chính sách web hết hạn lỗi."); }
                try { proxies.CheckExpiry(); }
                catch (Exception ex) { log.LogError(ex, "Kiểm tra bộ phát input SYSTEM lỗi."); }
                try { net.CheckExpiry(); }
                catch (Exception ex) { log.LogError(ex, "Hoàn tác cấu hình mạng lỗi."); }
                try { examPolicy.CheckExpiry(); }
                catch (Exception ex) { log.LogError(ex, "Trả lại màn hình Ctrl+Alt+Del lỗi."); }
            }
        }, CancellationToken.None);

        // Khóa máy: tạo lần đầu, chỉ SYSTEM/Admin đọc được. Agent nhờ Helper ký thách thức xác thực máy.
        System.Security.Cryptography.ECDsa? machineKey = null;
        try
        {
            machineKey = MachineKeyStore.LoadOrCreate(MachineKeyStore.DefaultPath, out bool created);
            log.LogInformation("{Action} khóa máy, vân tay {Fp}.", created ? "Đã tạo" : "Đã nạp",
                Fingerprint.Pretty(Fingerprint.Of(machineKey.ExportSubjectPublicKeyInfo())));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            log.LogError("Không nạp/tạo được khóa máy: {Message}. Máy sẽ không xác thực được với GV.", ex.Message);
        }

        // Cập nhật QLPM: tin người ký của chính bản đang chạy, cộng updatePublishers trong student.json.
        string? selfPublisher = SelfPublisher();
        var currentVersion = AgentUpdatePolicy.Normalize(typeof(HelperWorker).Assembly.GetName().Version ?? new Version(0, 0));
        installer.UpdateContext = () => LoadConfig() is { } c
            ? new AgentUpdateContext([.. c.UpdatePublishers ?? [], .. selfPublisher is null ? Array.Empty<string>() : [selfPublisher]], currentVersion)
            : null;
        try
        {
            int removed = installer.CleanupUpdates(TimeSpan.FromMinutes(30));
            if (removed > 0) log.LogInformation("Đã dọn {Count} thư mục cập nhật cũ.", removed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogDebug("Dọn thư mục cập nhật lỗi: {Message}", ex.Message); }

        var server = new HelperPipeServer(options.PipeName, LoadConfig, HandleAsync, log)
        {
            MachineKey = () => machineKey,
            Witness = QLPM.Core.Audit.AuditWitnessStore.ForMachine(),
            TeacherKeyUsed = PromoteTeacherKey,
        };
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

    private readonly object _configWrite = new();

    /// <summary>
    /// Sửa student.json: đọc lại từ đĩa, <paramref name="change"/> trả mã lỗi (không ghi) hoặc null (ghi file tạm rồi thay).
    /// </summary>
    private string? UpdateConfig(Func<StudentConfig, string?> change, string what)
    {
        lock (_configWrite)
        {
            try
            {
                var config = StudentConfig.Load(options.ConfigPath);
                if (change(config) is { } error) return error;
                if (config.Validate().Count > 0) return "bad-config";
                string temp = options.ConfigPath + ".tmp";
                config.Save(temp);
                File.Move(temp, options.ConfigPath, overwrite: true);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                log.LogError("Không ghi được student.json khi {What}: {Message}", what, ex.Message);
                return "io-error";
            }
        }
    }

    /// <summary>
    /// Máy cài chỉ với tên phòng (student.json chưa có vân tay GV): định kỳ tìm máy GV duy nhất của phòng và ghi khóa của
    /// nó vào student.json (xem <see cref="QLPM.Core.Discovery.TeacherPairing"/>). Đã ghép thì không làm gì nữa.
    /// </summary>
    private async Task PairLoopAsync(CancellationToken ct)
    {
        var pairing = new QLPM.Core.Discovery.TeacherPairing();
        string? lastStatus = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (LoadConfig() is { IsPaired: false } config)
                {
                    var result = await pairing.TryPairAsync(config, log, ct).ConfigureAwait(false);
                    if (result.Ok)
                    {
                        string room = config.RoomId;
                        string? error = UpdateConfig(c => QLPM.Core.Discovery.TeacherPairing.Apply(c, room, result.Teacher!), "ghép đôi máy GV");
                        if (error is null)
                            log.LogWarning("Đã ghép đôi với máy GV {Name} ({Address}) của phòng {Room}, vân tay {Fp}. Từ nay chỉ tin khóa này.",
                                result.Teacher!.Name, result.Teacher.Address, room, Fingerprint.Pretty(result.Teacher.Fingerprint));
                        else
                            log.LogWarning("Không ghi được kết quả ghép đôi: {Error}", error);
                    }
                    else if (result.Status != lastStatus)
                    {
                        log.LogInformation("Chưa ghép đôi với máy GV phòng {Room}: {Status}.", config.RoomId, result.Status);
                    }
                    lastStatus = result.Status;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or IOException or InvalidOperationException)
            {
                log.LogInformation("Ghép đôi lỗi: {Message}", ex.Message);
            }
            try { await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Ghi phòng mới vào student.json (giữ nguyên vân tay GV và cổng).</summary>
    private PipeResponse MoveRoom(RoomMoveArgs args, string commandId)
    {
        string old = "";
        string? error = UpdateConfig(c =>
        {
            old = c.RoomId;
            if (string.Equals(old, args.NewRoom, StringComparison.Ordinal)) return "same-room";
            c.RoomId = args.NewRoom;
            return null;
        }, "chuyển phòng");
        if (error is not null) return PipeResponse.Fail(error);
        log.LogWarning("GV chuyển máy từ phòng {Old} sang phòng {New} (lệnh {Id}).", old, args.NewRoom, commandId);
        return PipeResponse.Success(new { from = old, to = args.NewRoom });
    }

    /// <summary>Đổi khóa GV, bước 1: tin thêm khóa mới (lệnh đã được khóa hiện tại ký).</summary>
    private PipeResponse BeginRotation(TrustRotateArgs args, string commandId)
    {
        string? error = UpdateConfig(c => c.BeginTeacherRotation(args.NewFingerprint), "đổi khóa GV");
        if (error is not null) return PipeResponse.Fail(error);
        log.LogWarning("GV giới thiệu khóa mới {Fp} (lệnh {Id}): tin cả hai khóa tới khi khóa mới ký lệnh đầu tiên.",
            Fingerprint.Pretty(args.NewFingerprint), commandId);
        return PipeResponse.Success(new { next = Fingerprint.Normalize(args.NewFingerprint) });
    }

    /// <summary>Đổi khóa GV, bước 2: lệnh đầu tiên ký bằng khóa mới, khóa cũ thôi được tin.</summary>
    private void PromoteTeacherKey(string signer)
    {
        if (LoadConfig() is not { } current || !Fingerprint.Matches(signer, current.NextTeacherFingerprint)) return;
        bool promoted = false;
        if (UpdateConfig(c => (promoted = c.PromoteIfNext(signer)) ? null : "unchanged", "chuyển hẳn sang khóa GV mới") is null && promoted)
            log.LogWarning("Đã chuyển hẳn sang khóa GV mới {New}; khóa cũ {Old} không còn được tin.",
                Fingerprint.Pretty(signer), Fingerprint.Pretty(current.TeacherFingerprint));
    }

    /// <summary>Vân tay người ký của chính QLPM.Helper.exe (null nếu chưa ký hoặc chữ ký hỏng).</summary>
    private string? SelfPublisher()
    {
        try
        {
            if (Environment.ProcessPath is not { } path) return null;
            var info = packages.Inspect(path);
            if (info.Trust is not (null or "untrusted-root") || info.SignerFingerprint is null)
            {
                log.LogInformation("Helper chưa được ký ({Trust}): chỉ nhận bản cập nhật ký bởi người trong updatePublishers.", info.Trust ?? "?");
                return null;
            }
            log.LogInformation("Nhận bản cập nhật QLPM ký bởi {Signer} ({Fp}).", info.SignerName, Fingerprint.Pretty(info.SignerFingerprint));
            return info.SignerFingerprint;
        }
        catch (Exception ex)
        {
            log.LogWarning("Không đọc được chữ ký của Helper: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>Lệnh đặc quyền đã qua verify. M0 chỉ có helper.status; M3 thêm deploy, IP/DNS, shutdown…</summary>
    private Task<PipeResponse> HandleAsync(CommandBody command, string? filePath, CancellationToken ct)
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
            case CommandTypes.HelperPower:
            {
                var args = CommandArgs.Read<PowerArgs>(command.Args);
                string? error = args is null ? "bad-args" : args.Validate();
                if (error is not null) return Task.FromResult(PipeResponse.Fail(error));
                log.LogWarning("Lệnh nguồn {Action} (sau {Delay}s) từ GV, lệnh {Id}.", args!.Action, args.DelaySeconds, command.Id);
                return Task.FromResult(PipeResponse.Success(power.Execute(args)));
            }
            case CommandTypes.HelperWebPolicy:
            {
                var args = CommandArgs.Read<WebPolicyArgs>(command.Args);
                string? error = args is null ? "bad-args" : args.Validate();
                if (error is not null) return Task.FromResult(PipeResponse.Fail(error));
                return Task.FromResult(PipeResponse.Success(web.Set(args!)));
            }
            case CommandTypes.HelperNetConfig:
            {
                var args = CommandArgs.Read<NetConfigArgs>(command.Args);
                string? error = args is null ? "bad-args" : args.Validate();
                if (error is not null) return Task.FromResult(PipeResponse.Fail(error));
                if (net.PendingChangeId is not null) return Task.FromResult(PipeResponse.Fail("change-pending"));
                // Trả kết quả trước rồi mới áp: đổi IP sẽ cắt kết nối hiện tại của Agent.
                var data = net.Begin(args!, apply => Task.Run(async () => { await Task.Delay(1500).ConfigureAwait(false); apply(); }));
                return Task.FromResult(PipeResponse.Success(data));
            }
            case CommandTypes.HelperNetConfirm:
            {
                var args = CommandArgs.Read<NetConfirmArgs>(command.Args);
                if (args is null || string.IsNullOrEmpty(args.ChangeId)) return Task.FromResult(PipeResponse.Fail("bad-args"));
                return Task.FromResult(net.Confirm(args.ChangeId) ? PipeResponse.Success(new { confirmed = args.ChangeId }) : PipeResponse.Fail("no-such-change"));
            }
            case CommandTypes.HelperDeploy:
            {
                var args = CommandArgs.Read<DeployArgs>(command.Args);
                if (args is null) return Task.FromResult(PipeResponse.Fail("bad-args"));
                return installer.InstallAsync(args, filePath, ct);
            }
            case CommandTypes.HelperElevatedInput:
            {
                var args = CommandArgs.Read<ElevatedInputArgs>(command.Args);
                string? error = args is null ? "bad-args" : args.Validate();
                if (error is not null) return Task.FromResult(PipeResponse.Fail(error));
                if (args!.Stop)
                {
                    proxies.Release("teacher");
                    log.LogWarning("GV tắt quyền SYSTEM khi điều khiển (lệnh {Id}).", command.Id);
                    return Task.FromResult(PipeResponse.Success(new { active = proxies.Active }));
                }
                return ElevateAsync(args, command.Id, ct);
            }
            case CommandTypes.HelperRoomMove:
            {
                var args = CommandArgs.Read<RoomMoveArgs>(command.Args);
                string? error = args is null ? "bad-args" : args.Validate();
                if (error is not null) return Task.FromResult(PipeResponse.Fail(error));
                return Task.FromResult(MoveRoom(args!, command.Id));
            }
            case CommandTypes.QuizStart:
            {
                // Agent chuyển lệnh thi nghiêm ngặt đã ký sang: bỏ các lựa chọn của màn hình Ctrl+Alt+Del trong giờ thi.
                var args = CommandArgs.Read<QLPM.Core.Classroom.QuizStartArgs>(command.Args);
                if (args is null || args.Validate() is not null) return Task.FromResult(PipeResponse.Fail("bad-args"));
                if (args.Lockdown is not { LockSecureOptions: true }) return Task.FromResult(PipeResponse.Fail("not-strict"));
                // Hạn: thời gian làm bài + 10 phút (máy chậm, GV thu muộn); GV thu bài thì trả lại ngay.
                // Vào trễ / vào lại: phần còn lại của ca, cộng phút GV đã thêm và thời gian đã dừng.
                var lease = TimeSpan.FromMinutes(Math.Max(1, args.DurationMinutes) + args.ExtraMinutes + 10);
                string? error = examPolicy.Apply(args.Id, lease, args.ExtraMinutes);
                return Task.FromResult(error is null ? PipeResponse.Success(new { locked = true }) : PipeResponse.Fail(error));
            }
            case CommandTypes.QuizExtend:
            {
                // GV cộng giờ: giữ màn hình Ctrl+Alt+Del ở chế độ thi tới hết giờ mới
                var args = CommandArgs.Read<QLPM.Core.Classroom.QuizExtendArgs>(command.Args);
                if (args is null || args.Validate() is not null) return Task.FromResult(PipeResponse.Fail("bad-args"));
                return Task.FromResult(examPolicy.Extend(args.Id, args.ExtraMinutes) ? PipeResponse.Success(new { extended = args.ExtraMinutes }) : PipeResponse.Fail("not-strict"));
            }
            case CommandTypes.QuizPause:
            {
                var args = CommandArgs.Read<QLPM.Core.Classroom.QuizPauseArgs>(command.Args);
                if (args is null || args.Validate() is not null) return Task.FromResult(PipeResponse.Fail("bad-args"));
                return Task.FromResult(examPolicy.SetPaused(args.Id, args.Paused) ? PipeResponse.Success(new { paused = args.Paused }) : PipeResponse.Fail("not-strict"));
            }
            case CommandTypes.QuizStop:
            {
                var args = CommandArgs.Read<QLPM.Core.Classroom.QuizStopArgs>(command.Args);
                if (args is null) return Task.FromResult(PipeResponse.Fail("bad-args"));
                examPolicy.Release(args.Id);
                return Task.FromResult(PipeResponse.Success(new { released = args.Id }));
            }
            case CommandTypes.HelperTrustRotate:
            {
                var args = CommandArgs.Read<TrustRotateArgs>(command.Args);
                string? error = args is null ? "bad-args" : args.Validate();
                if (error is not null) return Task.FromResult(PipeResponse.Fail(error));
                return Task.FromResult(BeginRotation(args!, command.Id));
            }
            case CommandTypes.HelperDeployCancel:
            {
                var args = CommandArgs.Read<DeployCancelArgs>(command.Args);
                if (args is null || !StreamIds.IsValid(args.TransferId)) return Task.FromResult(PipeResponse.Fail("bad-args"));
                return Task.FromResult(installer.Cancel(args.TransferId) ? PipeResponse.Success(new { cancelled = args.TransferId }) : PipeResponse.Fail("not-running"));
            }
            default:
                return Task.FromResult(PipeResponse.Fail("unknown-command"));
        }
    }

    /// <summary>
    /// Bật/gia hạn bộ phát input SYSTEM cho GV. Lần bật đầu chờ một chút để chắc bộ phát không thoát ngay (sai phiên,
    /// thiếu quyền…): khi đó báo lỗi kèm mã thoát cho GV thay vì báo đã bật mà không có tác dụng.
    /// </summary>
    private async Task<PipeResponse> ElevateAsync(ElevatedInputArgs args, string commandId, CancellationToken ct)
    {
        bool wasActive = proxies.Active;
        string? error = proxies.Hold("teacher", DateTime.UtcNow.AddSeconds(args.LeaseSeconds), args.LockLocalInput);
        if (error is not null)
        {
            log.LogWarning("Không bật được quyền SYSTEM (lệnh {Id}): {Error}", commandId, error);
            return PipeResponse.Fail(error);
        }
        if (!wasActive)
        {
            await Task.Delay(1500, ct).ConfigureAwait(false);
            if (proxies.ExitedCode is { } code)
            {
                proxies.Release("teacher");
                log.LogError("Bộ phát input SYSTEM thoát ngay, mã {Code} (lệnh {Id}).", code, commandId);
                return PipeResponse.Fail("proxy-exited-" + code);
            }
            log.LogWarning("GV bật quyền SYSTEM khi điều khiển, khóa input HS: {Lock} (lệnh {Id}).", args.LockLocalInput, commandId);
        }
        return PipeResponse.Success(new { active = proxies.Active, leaseSeconds = args.LeaseSeconds });
    }
}
