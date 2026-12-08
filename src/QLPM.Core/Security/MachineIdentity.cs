using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace QLPM.Core.Security;

/// <summary>Yêu cầu Agent → Helper: ký thách thức của Console bằng khóa riêng của máy.</summary>
public sealed record MachineAuthRequest(string Nonce, string RoomId, string TeacherFingerprint, string MachineName);

/// <summary>Chữ ký trả lời thách thức. <see cref="PublicKey"/> = base64 SPKI khóa máy.</summary>
public sealed record MachineAuthProof(string PublicKey, string Signature);

/// <summary>
/// Xác thực máy HS. Mỗi máy có một cặp khóa ECDSA P-256 do Helper (SYSTEM) tạo và giữ; Agent (tài khoản HS)
/// không đọc được khóa riêng. Sau bắt tay TLS, Console gửi nonce ngẫu nhiên trong welcome; Agent nhờ Helper ký
/// "QLPM-MACHINE-v1\n" + nonce + vân tay GV + phòng + tên máy. GV duyệt vân tay khóa máy một lần; từ đó máy khác
/// mạo tên máy đó sẽ bị phát hiện.
/// </summary>
public static class MachineAuth
{
    private static readonly byte[] Context = Encoding.ASCII.GetBytes("QLPM-MACHINE-v1\n");
    public const int NonceBytes = 32;

    public static string NewNonce() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(NonceBytes));

    private static byte[] Material(MachineAuthRequest r) => CommandSigner.Concat(Context, Encoding.UTF8.GetBytes(string.Join('\n',
        r.Nonce, r.TeacherFingerprint.ToUpperInvariant(), r.RoomId.ToUpperInvariant(), r.MachineName.ToUpperInvariant())));

    public static MachineAuthProof Sign(ECDsa key, MachineAuthRequest request) => new(
        Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
        Convert.ToBase64String(key.SignData(Material(request), HashAlgorithmName.SHA256)));

    /// <summary>Trả vân tay khóa máy nếu chữ ký đúng, null nếu sai.</summary>
    public static string? Verify(MachineAuthRequest request, MachineAuthProof? proof)
    {
        if (proof is null) return null;
        try
        {
            byte[] spki = Convert.FromBase64String(proof.PublicKey ?? "");
            byte[] sig = Convert.FromBase64String(proof.Signature ?? "");
            if (spki.Length is 0 or > 1024 || sig.Length is 0 or > 256) return null;
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(spki, out _);
            if (key.KeySize != 256) return null;
            return key.VerifyData(Material(request), sig, HashAlgorithmName.SHA256) ? Fingerprint.Of(spki) : null;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>
/// Khóa riêng của máy HS, lưu ở %ProgramData%\QLPM\machine-key.bin: mã hóa DPAPI cấp máy và ACL chỉ SYSTEM,
/// Administrators đọc được. Học sinh (tài khoản thường) không đọc được nên không sao chép khóa sang máy khác.
/// </summary>
public static class MachineKeyStore
{
    private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("QLPM.MachineKey.v1");

    public static string DefaultPath => Path.Combine(QlpmPaths.MachineDataDir, "machine-key.bin");

    public static ECDsa LoadOrCreate(string path, out bool created)
    {
        created = false;
        if (File.Exists(path))
        {
            byte[] pkcs8 = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.LocalMachine);
            var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(pkcs8, out _);
            CryptographicOperations.ZeroMemory(pkcs8);
            return key;
        }

        var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] blob = ProtectedData.Protect(fresh.ExportPkcs8PrivateKey(), Entropy, DataProtectionScope.LocalMachine);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            file.Write(blob);
        Restrict(temp);
        File.Move(temp, path, overwrite: true);
        created = true;
        return fresh;
    }

    /// <summary>ACL: bỏ thừa kế, chỉ SYSTEM, Administrators (và tài khoản đang chạy, khi dev) có quyền.</summary>
    private static void Restrict(string path)
    {
        try
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
            using (var self = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new FileSystemAccessRule(self.User!, FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(security);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException) { }
    }
}
