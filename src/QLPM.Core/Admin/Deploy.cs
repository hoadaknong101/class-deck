using System.Security.Cryptography;

namespace QLPM.Core.Admin;

public static class PackageKinds
{
    public const string Msi = "msi", Exe = "exe";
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
    int TimeoutMinutes = 30)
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
/// tổng ≤ 1 GiB, tối đa 2 file đang nhận; file bị xóa sau khi Helper cài xong hoặc khi mất kết nối.
/// Agent không cần tin nội dung: Helper sẽ băm lại và so với SHA-256 trong lệnh ký.
/// </summary>
public sealed class TransferStore : IDisposable
{
    private const int MaxOpen = 2;
    private readonly string _dir;
    private readonly Dictionary<string, (FileStream Stream, long Total)> _open = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public TransferStore(string? dir = null)
    {
        _dir = dir ?? Path.Combine(Path.GetTempPath(), "QLPM-transfers");
        Directory.CreateDirectory(_dir);
    }

    public string PathOf(string transferId) => Path.Combine(_dir, transferId + ".part");

    /// <returns>null nếu nhận được; mã lỗi nếu bỏ gói.</returns>
    public string? Write(string transferId, long offset, long total, byte[] data)
    {
        if (!Protocol.StreamIds.IsValid(transferId)) return "bad-transfer-id";
        if (total is <= 0 or > DeployArgs.MaxSize) return "bad-size";
        lock (_lock)
        {
            if (!_open.TryGetValue(transferId, out var entry))
            {
                if (offset != 0) return "bad-offset";
                if (_open.Count >= MaxOpen) return "too-many-transfers";
                entry = (new FileStream(PathOf(transferId), FileMode.Create, FileAccess.Write, FileShare.Read), total);
                _open[transferId] = entry;
            }
            if (entry.Total != total || offset != entry.Stream.Position || offset + data.Length > total) return "bad-offset";
            entry.Stream.Write(data);
            if (entry.Stream.Position == total) entry.Stream.Flush();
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
