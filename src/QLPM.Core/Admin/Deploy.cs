using System.Security.Cryptography;

namespace QLPM.Core.Admin;

public static class PackageKinds
{
    public const string Msi = "msi", Exe = "exe";
}

public sealed record DeployCancelArgs(string TransferId);

/// <summary>
/// GV bật bộ phát input quyền SYSTEM trên máy HS (để bấm được cửa sổ admin/SYSTEM/UAC khi điều khiển).
/// Có hạn thuê: Console gửi lại mỗi 20 giây; không gia hạn thì Helper tắt. <see cref="LockLocalInput"/>: chặn
/// chuột/phím thật của HS trong lúc bật, chỉ input của GV đi qua.
/// </summary>
public sealed record ElevatedInputArgs(int LeaseSeconds = 60, bool LockLocalInput = true, bool Stop = false)
{
    public string? Validate() => LeaseSeconds is < 10 or > 300 ? "bad-lease" : null;
}

/// <summary>
/// Đoán loại bộ cài .exe từ dấu hiệu trong file để gợi ý tham số cài im lặng. Chỉ là gợi ý cho GV, không ảnh hưởng an toàn.
/// </summary>
public static class InstallerDetect
{
    public sealed record Guess(string Name, string? SilentArguments);

    private static readonly (string Marker, Guess Guess)[] Markers =
    [
        ("Nullsoft Install System", new("NSIS", "/S")),
        ("NullsoftInst", new("NSIS", "/S")),
        ("Inno Setup Setup Data", new("Inno Setup", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-")),
        ("Inno Setup", new("Inno Setup", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-")),
        (".wixburn", new("WiX Burn", "/quiet /norestart")),
        ("Squirrel", new("Squirrel", "--silent")),
        ("Advanced Installer", new("Advanced Installer", "/exenoui /qn /norestart")),
        ("InstallShield", new("InstallShield", null)), // tham số tùy bản, phải xem tài liệu của gói
    ];

    /// <summary>Đọc tối đa 8 MB đầu và 1 MB cuối của file (dấu hiệu nằm ở stub hoặc phần cuối).</summary>
    public static Guess? Detect(string path)
    {
        using var stream = File.OpenRead(path);
        var head = new byte[(int)Math.Min(stream.Length, 8 << 20)];
        stream.ReadExactly(head);
        var guess = Find(head);
        if (guess is not null || stream.Length <= head.Length) return guess;
        long tailStart = Math.Max(head.Length, stream.Length - (1 << 20));
        stream.Position = tailStart;
        var tail = new byte[(int)(stream.Length - tailStart)];
        stream.ReadExactly(tail);
        return Find(tail);
    }

    public static Guess? Find(ReadOnlySpan<byte> data)
    {
        foreach (var (marker, guess) in Markers)
            if (data.IndexOf(System.Text.Encoding.ASCII.GetBytes(marker)) >= 0) return guess;
        return null;
    }
}

/// <summary>
/// Tham số helper.deploy. File đã được gửi trước qua các gói <c>blob</c> có cùng <see cref="TransferId"/>.
/// <see cref="Sha256"/> nằm trong lệnh ký: Helper chỉ chạy đúng file GV đã chọn. Mặc định còn đòi chữ ký
/// Authenticode hợp lệ; <see cref="AllowUnsigned"/> chỉ dùng khi GV chủ động chấp nhận rủi ro.
/// </summary>
public sealed record DeployArgs(
    string TransferId,
    string FileName,
    long Size,
    string Sha256,
    string Kind,
    string? Arguments = null,
    bool AllowUnsigned = false,
    int TimeoutMinutes = 30,
    bool Interactive = false,
    bool LockLocalInput = true,
    bool AgentUpdate = false,
    bool AllowDowngrade = false)
{
    public const long MaxSize = 1L << 30; // 1 GiB

    public string? Validate()
    {
        if (!Protocol.StreamIds.IsValid(TransferId)) return "bad-transfer-id";
        if (Size is <= 0 or > MaxSize) return "bad-size";
        if (Sha256 is not { Length: 64 } || !Sha256.All(Uri.IsHexDigit)) return "bad-sha256";
        if (Kind is not (PackageKinds.Msi or PackageKinds.Exe)) return "bad-kind";
        string ext = Path.GetExtension(FileName ?? "").ToLowerInvariant();
        if (ext != "." + Kind || FileName!.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || FileName.Length > 120) return "bad-file-name";
        if ((Arguments?.Length ?? 0) > 1000 || (Arguments?.IndexOfAny(['\r', '\n', '\0']) ?? -1) >= 0) return "bad-arguments";
        if (TimeoutMinutes is < 1 or > 60) return "bad-timeout";
        if (AgentUpdate)
        {
            // Bản cập nhật QLPM: chỉ bộ cài .exe, tham số cố định, luôn kiểm chữ ký, không có giao diện.
            if (Kind != PackageKinds.Exe) return "bad-kind";
            if (AllowUnsigned) return "unsigned-update";
            if (Interactive || !string.IsNullOrWhiteSpace(Arguments)) return "bad-arguments";
        }
        else if (AllowDowngrade) return "bad-arguments";
        return null;
    }

    public static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

/// <summary>
/// Agent ghép các gói blob thành file tạm trong thư mục tạm của người dùng. Chỉ nhận gói nối tiếp đúng offset,
/// tổng ≤ 1 GiB, tối đa <c>maxOpen</c> file đang nhận; file bị xóa sau khi Helper cài xong hoặc khi mất kết nối.
/// Agent không cần tin nội dung: Helper sẽ băm lại và so với SHA-256 trong lệnh ký.
/// <para>
/// Một bài giao/bài nộp gửi hết các file trước rồi mới gửi lệnh, nên <c>maxOpen</c> phải ≥ số file của một bài
/// (<see cref="Classroom.AssignmentLimits.MaxFiles"/>). File nhận dở bị bỏ rơi (bên gửi lỗi giữa chừng) được dọn khi
/// không có gói mới quá <see cref="IdleTimeout"/>, để không chiếm chỗ mãi.
/// </para>
/// </summary>
public sealed class TransferStore : IDisposable
{
    /// <summary>Đủ cho một bài 20 file và vài file dư lúc nộp lại.</summary>
    public const int DefaultMaxOpen = Classroom.AssignmentLimits.MaxFiles + 4;
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(2);
    private readonly string _dir;
    private readonly Dictionary<string, Entry> _open = new(StringComparer.Ordinal);
    private readonly object _lock = new();
    private readonly long _maxSize;
    private readonly int _maxOpen;
    private readonly TimeProvider _time;

    private sealed class Entry(FileStream stream, long total)
    {
        public FileStream Stream { get; } = stream;
        public long Total { get; } = total;
        public DateTimeOffset LastWrite { get; set; }
    }

    public TransferStore(string? dir = null, long maxSize = DeployArgs.MaxSize, int maxOpen = DefaultMaxOpen, TimeProvider? time = null)
    {
        _maxSize = maxSize;
        _maxOpen = maxOpen;
        _time = time ?? TimeProvider.System;
        _dir = dir ?? Path.Combine(Path.GetTempPath(), "QLPM-transfers");
        Directory.CreateDirectory(_dir);
    }

    public string PathOf(string transferId) => Path.Combine(_dir, transferId + ".part");

    /// <returns>null nếu nhận được; mã lỗi nếu bỏ gói.</returns>
    public string? Write(string transferId, long offset, long total, byte[] data)
    {
        if (!Protocol.StreamIds.IsValid(transferId)) return "bad-transfer-id";
        if (total is < 0 or > DeployArgs.MaxSize || total > _maxSize) return "bad-size";
        lock (_lock)
        {
            if (!_open.TryGetValue(transferId, out var entry))
            {
                if (offset != 0) return "bad-offset";
                if (_open.Count >= _maxOpen) DropIdle();
                if (_open.Count >= _maxOpen) return "too-many-transfers";
                try { entry = new Entry(new FileStream(PathOf(transferId), FileMode.Create, FileAccess.Write, FileShare.Read), total); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "io-error"; }
                _open[transferId] = entry;
            }
            if (entry.Total != total || offset != entry.Stream.Position || offset + data.Length > total) return "bad-offset";
            entry.LastWrite = _time.GetUtcNow();
            try
            {
                entry.Stream.Write(data);
                if (entry.Stream.Position == total) entry.Stream.Flush();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Đĩa đầy: chỉ hỏng file này (lệnh đi kèm sẽ báo thiếu file), không để lỗi làm đứt kết nối giữa hai máy
                _open.Remove(transferId);
                try { entry.Stream.Dispose(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                TryDelete(PathOf(transferId));
                return "io-error";
            }
            return null;
        }
    }

    /// <summary>Đóng file và trả đường dẫn nếu đã nhận đủ <paramref name="size"/> byte.</summary>
    public string? Complete(string transferId, long size)
    {
        lock (_lock)
        {
            if (!_open.Remove(transferId, out var entry)) return null;
            long length = entry.Stream.Position;
            entry.Stream.Dispose();
            if (length == size && entry.Total == size) return PathOf(transferId);
            TryDelete(PathOf(transferId));
            return null;
        }
    }

    public void Delete(string transferId) => TryDelete(PathOf(transferId));

    /// <summary>Bỏ một file đang nhận dở (vd. bài nộp bị từ chối giữa chừng) để trả chỗ.</summary>
    public void Abort(string transferId)
    {
        if (!Protocol.StreamIds.IsValid(transferId)) return;
        lock (_lock)
        {
            if (!_open.Remove(transferId, out var entry)) return;
            entry.Stream.Dispose();
            TryDelete(PathOf(transferId));
        }
    }

    /// <summary>Số file đang nhận dở (test/chẩn đoán).</summary>
    public int OpenCount { get { lock (_lock) return _open.Count; } }

    // Gọi trong _lock.
    private void DropIdle()
    {
        foreach (var (id, entry) in _open.ToList())
        {
            if (_time.GetUtcNow() - entry.LastWrite < IdleTimeout) continue;
            entry.Stream.Dispose();
            TryDelete(PathOf(id));
            _open.Remove(id);
        }
    }

    /// <summary>File rỗng (0 byte) không có gói blob nào: tạo sẵn để Complete trả đường dẫn.</summary>
    public string? CompleteEmpty(string transferId)
    {
        if (!Protocol.StreamIds.IsValid(transferId)) return null;
        lock (_lock)
        {
            if (_open.ContainsKey(transferId)) return null;
            File.WriteAllBytes(PathOf(transferId), []);
            return PathOf(transferId);
        }
    }

    public void DeleteDirectory()
    {
        AbortAll();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Hủy mọi file đang nhận dở (mất kết nối).</summary>
    public void AbortAll()
    {
        lock (_lock)
        {
            foreach (var (id, entry) in _open)
            {
                entry.Stream.Dispose();
                TryDelete(PathOf(id));
            }
            _open.Clear();
        }
    }

    public void Dispose() => AbortAll();

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
