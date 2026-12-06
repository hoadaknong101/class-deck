using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace QLPM.Core.Security;

/// <summary>
/// Vân tay = SHA-256 của SubjectPublicKeyInfo (khóa công khai), dạng 64 ký tự hex in hoa.
/// Pin theo khóa chứ không theo chứng chỉ, nên gia hạn chứng chỉ cùng khóa không làm đổi vân tay.
/// </summary>
public static class Fingerprint
{
    public static string Of(ReadOnlySpan<byte> subjectPublicKeyInfo) =>
        Convert.ToHexString(SHA256.HashData(subjectPublicKeyInfo));

    public static string Of(X509Certificate2 certificate) =>
        Of(certificate.PublicKey.ExportSubjectPublicKeyInfo());

    /// <summary>Bỏ dấu ':', '-', khoảng trắng; đổi in hoa.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var sb = new StringBuilder(64);
        foreach (char c in value)
        {
            if (Uri.IsHexDigit(c)) sb.Append(char.ToUpperInvariant(c));
            else if (c is ':' or '-' or ' ') continue;
            else return string.Empty; // ký tự lạ → không hợp lệ
        }
        return sb.ToString();
    }

    public static bool IsValid(string? value) => Normalize(value).Length == 64;

    /// <summary>So sánh thời gian hằng định. Vân tay không hợp lệ thì luôn trả về false.</summary>
    public static bool Matches(string? a, string? b)
    {
        string x = Normalize(a), y = Normalize(b);
        if (x.Length != 64 || y.Length != 64) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(x), Encoding.ASCII.GetBytes(y));
    }

    /// <summary>Hiển thị dạng nhóm 4 ký tự cho dễ đọc/đối chiếu bằng mắt.</summary>
    public static string Pretty(string value)
    {
        string n = Normalize(value);
        return string.Join(' ', Enumerable.Range(0, n.Length / 4).Select(i => n.Substring(i * 4, 4)));
    }
}
