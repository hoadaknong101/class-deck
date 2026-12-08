using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using QLPM.Core.Helper;

namespace QLPM.Core.Admin;

/// <summary>Phần phụ thuộc hệ điều hành của việc cài gói (để thử nghiệm được bằng bản giả).</summary>
public interface IPackageBackend
{
    /// <summary>Tạo thư mục chỉ SYSTEM và Administrators truy cập được.</summary>
    void CreateSecureDirectory(string path);

    /// <summary>Kiểm chữ ký Authenticode. Trả null nếu hợp lệ (kèm tên người ký), ngược lại mã lỗi.</summary>
    string? VerifySignature(string path, out string? signer);

    /// <summary>Chạy tiến trình, trả exit code. Hết <paramref name="timeout"/> thì giết cả cây và ném <see cref="TimeoutException"/>.</summary>
    /// <param name="interactive">true: chạy (quyền SYSTEM) trên màn hình của người dùng đang ngồi máy để bấm Next được.</param>
    Task<int> RunAsync(string fileName, string arguments, TimeSpan timeout, bool interactive, CancellationToken ct);

    /// <summary>
    /// Chuẩn bị cài có giao diện: bật bộ phát input quyền SYSTEM trong phiên HS (GV điều khiển bấm được cửa sổ bộ cài),
    /// chặn chuột/phím thật của HS nếu <paramref name="lockLocalInput"/>. Trả null nếu không có ai đăng nhập máy.
    /// Dispose để tắt.
    /// </summary>
    IDisposable? BeginInteractive(string holder, bool lockLocalInput);

    /// <summary>Kiểm chữ ký và đọc người ký (vân tay khóa công khai), tên sản phẩm, phiên bản của file.</summary>
    PackageInfo Inspect(string path);

    /// <summary>Chạy tiến trình tách rời (không chờ, không giết khi Helper dừng): bộ cài cập nhật sẽ dừng chính Helper.</summary>
    void StartDetached(string fileName, string arguments);
}

/// <summary>
/// Helper cài gói GV gửi: sao chép file Agent đã nhận vào thư mục riêng của SYSTEM (Agent/người dùng không sửa được nữa),
/// băm lại và so với SHA-256 trong lệnh ký, kiểm chữ ký Authenticode (trừ khi GV cho phép), rồi chạy im lặng.
/// Mỗi lúc chỉ cài một gói (msiexec cũng không cho chạy song song).
/// </summary>
public sealed class PackageInstaller(string workRoot, IPackageBackend backend, ILogger log)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _currentLock = new();
    private (string TransferId, CancellationTokenSource Cts)? _current;

    /// <summary>Người ký được phép và phiên bản đang cài; null = máy không nhận cập nhật QLPM.</summary>
    public Func<AgentUpdateContext?>? UpdateContext { get; set; }

    /// <summary>Chờ trước khi chạy bộ cài cập nhật, để kết quả kịp về tới GV (bộ cài sẽ dừng Helper và Agent).</summary>
    public TimeSpan UpdateStartDelay { get; init; } = TimeSpan.FromSeconds(3);

    public const string UpdateDirPrefix = "update-";

    /// <summary>GV bấm "Dừng cài": giết bộ cài đang chạy của đúng lần chuyển đó.</summary>
    public bool Cancel(string transferId)
    {
        lock (_currentLock)
        {
            if (_current is not { } current || current.TransferId != transferId) return false;
            current.Cts.Cancel();
            return true;
        }
    }

    public static bool IsSuccess(int exitCode, out bool rebootRequired)
    {
        rebootRequired = exitCode is 3010 or 1641;
        return exitCode is 0 or 3010 or 1641;
    }

    public static (string FileName, string Arguments) CommandLine(DeployArgs args, string packagePath, string logPath)
    {
        string extra = string.IsNullOrWhiteSpace(args.Arguments) ? "" : " " + args.Arguments.Trim();
        return args.Kind == PackageKinds.Msi
            ? (Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                $"/i \"{packagePath}\" {(args.Interactive ? "" : "/qn ")}/norestart /l*v \"{logPath}\"{extra}")
            : (packagePath, extra.TrimStart());
    }

    public async Task<PipeResponse> InstallAsync(DeployArgs args, string? sourcePath, CancellationToken ct)
    {
        string? error = args.Validate();
        if (error is not null) return PipeResponse.Fail(error);
        if (string.IsNullOrEmpty(sourcePath) || !Path.IsPathFullyQualified(sourcePath)) return PipeResponse.Fail("no-file");
        if (args.AgentUpdate) return await UpdateAsync(args, sourcePath, ct).ConfigureAwait(false);

        if (!await _gate.WaitAsync(TimeSpan.FromMinutes(5), ct).ConfigureAwait(false)) return PipeResponse.Fail("busy");
        string dir = Path.Combine(workRoot, args.TransferId);
        try
        {
            backend.CreateSecureDirectory(dir);
            string package = Path.Combine(dir, args.FileName);
            string? copyError = await CopyAndHashAsync(sourcePath, package, args, ct).ConfigureAwait(false);
            if (copyError is not null)
            {
                log.LogWarning("Từ chối gói {File}: {Error}", args.FileName, copyError);
                return PipeResponse.Fail(copyError);
            }

            string? signer = null;
            string? trust = backend.VerifySignature(package, out signer);
            if (trust is not null && !args.AllowUnsigned)
            {
                log.LogWarning("Từ chối gói {File}: chữ ký {Trust}.", args.FileName, trust);
                return PipeResponse.Fail("untrusted-" + trust);
            }

            string logPath = Path.Combine(dir, "install.log");
            var (exe, arguments) = CommandLine(args, package, logPath);
            using var interactive = args.Interactive ? backend.BeginInteractive("deploy:" + args.TransferId, args.LockLocalInput) : null;
            if (args.Interactive && interactive is null) return PipeResponse.Fail("no-user-session");
            log.LogWarning("Cài gói {File} ({Size} byte, người ký: {Signer}): {Exe} {Args}",
                args.FileName, args.Size, signer ?? "(không ký)", exe, arguments);
            var watch = Stopwatch.StartNew();
            int code;
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_currentLock) _current = (args.TransferId, cancel);
            try
            {
                code = await backend.RunAsync(exe, arguments, TimeSpan.FromMinutes(args.TimeoutMinutes), args.Interactive, cancel.Token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                log.LogError("Cài gói {File} quá {Minutes} phút, đã dừng.", args.FileName, args.TimeoutMinutes);
                return PipeResponse.Fail("timeout");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                log.LogWarning("GV dừng cài gói {File} sau {Seconds:0}s.", args.FileName, watch.Elapsed.TotalSeconds);
                return PipeResponse.Fail("cancelled");
            }
            finally
            {
                lock (_currentLock) _current = null;
            }
            log.LogInformation("Cài gói {File} xong sau {Seconds:0}s, exit code {Code}.", args.FileName, watch.Elapsed.TotalSeconds, code);
            if (!IsSuccess(code, out bool reboot)) return PipeResponse.Fail("exit-code-" + code);
            return PipeResponse.Success(new
            {
                exitCode = code,
                rebootRequired = reboot,
                signer,
                signed = trust is null,
                seconds = (int)watch.Elapsed.TotalSeconds,
            });
        }
        finally
        {
            _gate.Release();
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogDebug("Không xóa được {Dir}: {Message}", dir, ex.Message); }
        }
    }

    /// <summary>
    /// Cập nhật QLPM: chép + băm như gói thường, rồi đòi chữ ký của người ký đã pin và phiên bản mới hơn.
    /// Bộ cài chạy tách rời sau <see cref="UpdateStartDelay"/> (nó sẽ dừng Helper), nên thư mục được giữ lại
    /// và chỉ dọn ở lần Helper khởi động sau (<see cref="CleanupUpdates"/>).
    /// </summary>
    private async Task<PipeResponse> UpdateAsync(DeployArgs args, string sourcePath, CancellationToken ct)
    {
        if (UpdateContext?.Invoke() is not { } context) return PipeResponse.Fail("not-supported");
        if (!await _gate.WaitAsync(TimeSpan.FromMinutes(5), ct).ConfigureAwait(false)) return PipeResponse.Fail("busy");
        string dir = Path.Combine(workRoot, UpdateDirPrefix + args.TransferId);
        bool keep = false;
        try
        {
            backend.CreateSecureDirectory(dir);
            string package = Path.Combine(dir, args.FileName);
            string? error = await CopyAndHashAsync(sourcePath, package, args, ct).ConfigureAwait(false);
            if (error is not null)
            {
                log.LogWarning("Từ chối bản cập nhật {File}: {Error}", args.FileName, error);
                return PipeResponse.Fail(error);
            }
            var info = backend.Inspect(package);
            error = AgentUpdatePolicy.Check(info, context, args.AllowDowngrade);
            if (error is not null)
            {
                log.LogWarning("Từ chối bản cập nhật {File} (phiên bản {Version}, người ký {Signer} {Fp}): {Error}",
                    args.FileName, info.Version, info.SignerName ?? "(không)", info.SignerFingerprint ?? "", error);
                return PipeResponse.Fail(error);
            }

            string arguments = $"{AgentUpdatePolicy.Arguments} /LOG=\"{Path.Combine(dir, "setup.log")}\"";
            log.LogWarning("Cập nhật QLPM {From} → {To} (người ký {Signer}{SelfSigned}). Chạy bộ cài sau {Delay}s.",
                context.CurrentVersion, info.Version, info.SignerName, info.Trust is null ? "" : ", tự ký", UpdateStartDelay.TotalSeconds);
            var delay = UpdateStartDelay;
            _ = Task.Run(async () =>
            {
                await Task.Delay(delay).ConfigureAwait(false);
                try { backend.StartDetached(package, arguments); }
                catch (Exception ex) { log.LogError(ex, "Không chạy được bộ cài cập nhật {File}.", package); }
            });
            keep = true;
            return PipeResponse.Success(new
            {
                scheduled = true,
                from = context.CurrentVersion.ToString(),
                to = info.Version!.ToString(),
                signer = info.SignerName,
                selfSigned = info.Trust is not null,
            });
        }
        finally
        {
            _gate.Release();
            if (!keep)
            {
                try { Directory.Delete(dir, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogDebug("Không xóa được {Dir}: {Message}", dir, ex.Message); }
            }
        }
    }

    /// <summary>Xóa thư mục cập nhật đã chạy xong (cũ hơn <paramref name="olderThan"/>). Gọi lúc Helper khởi động.</summary>
    public int CleanupUpdates(TimeSpan olderThan)
    {
        int removed = 0;
        if (!Directory.Exists(workRoot)) return 0;
        foreach (var dir in Directory.EnumerateDirectories(workRoot, UpdateDirPrefix + "*"))
        {
            try
            {
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) < olderThan) continue;
                Directory.Delete(dir, recursive: true);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogDebug("Không xóa được {Dir}: {Message}", dir, ex.Message); }
        }
        return removed;
    }

    /// <summary>Sao chép nhưng không quá Size byte; băm trên chính bản sao để Agent không đổi được file sau khi kiểm.</summary>
    private static async Task<string?> CopyAndHashAsync(string source, string target, DeployArgs args, CancellationToken ct)
    {
        try
        {
            var info = new FileInfo(source);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return "no-file";
            if (info.Length != args.Size) return "size-mismatch";
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true))
            await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > args.Size) return "size-mismatch";
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
                if (total != args.Size) return "size-mismatch";
            }
            string actual = Convert.ToHexString(hash.GetHashAndReset());
            return string.Equals(actual, args.Sha256, StringComparison.OrdinalIgnoreCase) ? null : "hash-mismatch";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "no-file";
        }
    }
}
