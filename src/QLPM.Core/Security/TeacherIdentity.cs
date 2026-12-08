using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace QLPM.Core.Security;

/// <summary>
/// Danh tính GV: một cặp khóa ECDSA P-256 trong chứng chỉ tự ký, dùng cho cả TLS server lẫn ký lệnh.
/// Lưu dạng PFX được mã hóa DPAPI theo tài khoản Windows của GV (CurrentUser).
/// </summary>
public sealed class TeacherIdentity : IDisposable
{
    private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("QLPM.TeacherIdentity.v1");
    private readonly ECDsa _privateKey;

    private TeacherIdentity(X509Certificate2 certificate)
    {
        Certificate = certificate;
        _privateKey = certificate.GetECDsaPrivateKey()
                      ?? throw new CryptographicException("Chứng chỉ GV không có khóa riêng ECDSA.");
        Fingerprint = Security.Fingerprint.Of(certificate);
        Signer = new CommandSigner(_privateKey);
    }

    public X509Certificate2 Certificate { get; }
    public string Fingerprint { get; }
    public CommandSigner Signer { get; }

    public static string DefaultPath => Path.Combine(QlpmPaths.UserDataDir, "teacher-identity.bin");

    /// <summary>Nạp khóa GV; nếu chưa có thì tạo mới. created = true khi vừa tạo.</summary>
    public static TeacherIdentity LoadOrCreate(string path, out bool created)
    {
        created = false;
        if (File.Exists(path))
        {
            byte[] pfx = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            return FromPfx(pfx);
        }

        byte[] newPfx = CreatePfx(Environment.MachineName);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, ProtectedData.Protect(newPfx, Entropy, DataProtectionScope.CurrentUser));
        created = true;
        return FromPfx(newPfx);
    }

    /// <summary>Tạo khóa mới (chưa lưu): dùng khi GV đổi khóa.</summary>
    public static TeacherIdentity CreateNew(string? name = null) => FromPfx(CreatePfx(name ?? Environment.MachineName));

    /// <summary>Lưu khóa (mã hóa DPAPI theo tài khoản Windows hiện tại), ghi file tạm rồi thay.</summary>
    public void SaveProtected(string path)
    {
        byte[] pfx = Certificate.Export(X509ContentType.Pkcs12);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string temp = path + ".tmp";
            File.WriteAllBytes(temp, ProtectedData.Protect(pfx, Entropy, DataProtectionScope.CurrentUser));
            File.Move(temp, path, overwrite: true);
        }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    public const int MinExportPasswordLength = 10;

    /// <summary>
    /// Xuất khóa ra PFX có mật khẩu (AES-256, PBKDF2 SHA-256) để chép sang máy GV khác hoặc cất dự phòng.
    /// Ai có file và mật khẩu là ra lệnh được cho mọi máy HS tin khóa này.
    /// </summary>
    public void ExportPfx(string path, string password)
    {
        if (password is null || password.Length < MinExportPasswordLength)
            throw new ArgumentException($"Mật khẩu phải có ít nhất {MinExportPasswordLength} ký tự.", nameof(password));
        File.WriteAllBytes(path, Certificate.ExportPkcs12(Pkcs12ExportPbeParameters.Pbes2Aes256Sha256, password));
    }

    /// <summary>Nạp khóa từ PFX đã xuất. Sai mật khẩu hoặc file không phải khóa GV ECDSA thì ném <see cref="CryptographicException"/>.</summary>
    public static TeacherIdentity ImportPfx(string path, string password)
    {
        var cert = X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
        try
        {
            using var key = cert.GetECDsaPrivateKey() ?? throw new CryptographicException("File không chứa khóa riêng ECDSA của GV.");
            // Nạp lại theo cách TLS server dùng được (UserKeySet), giống khóa tạo trên máy.
            byte[] pfx = cert.Export(X509ContentType.Pkcs12);
            try { return FromPfx(pfx); }
            finally { CryptographicOperations.ZeroMemory(pfx); }
        }
        finally { cert.Dispose(); }
    }

    /// <summary>Tạo chứng chỉ mới trong bộ nhớ (dùng cho test).</summary>
    public static TeacherIdentity CreateEphemeral(string name = "test") => FromPfx(CreatePfx(name));

    internal static byte[] CreatePfx(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN=QLPM Teacher {name}, O=QLPM", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false)); // serverAuth
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(Protocol.ProtocolConstants.TlsTargetHost);
        request.CertificateExtensions.Add(san.Build());

        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        return cert.Export(X509ContentType.Pkcs12);
    }

    private static TeacherIdentity FromPfx(byte[] pfx)
    {
        // SChannel (TLS server trên Windows) không dùng được khóa EphemeralKeySet → để mặc định UserKeySet.
        // Exportable: để GV xuất khóa ra PFX có mật khẩu (khóa vốn đã nằm trong file DPAPI của chính GV).
        var cert = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
        return new TeacherIdentity(cert);
    }

    public void Dispose()
    {
        _privateKey.Dispose();
        Certificate.Dispose();
    }
}
