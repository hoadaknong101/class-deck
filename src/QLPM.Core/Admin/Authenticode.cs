using System.Diagnostics;
using System.Runtime.InteropServices;
using QLPM.Core.Security;

namespace QLPM.Core.Admin;

/// <summary>
/// Kiểm chữ ký Authenticode bằng WinVerifyTrust (không kiểm thu hồi: phòng máy có thể không ra Internet)
/// và đọc người ký, tên sản phẩm, phiên bản của file cài.
/// </summary>
public static class Authenticode
{
    /// <summary>Trả null nếu chữ ký hợp lệ và Windows tin chuỗi chứng chỉ (kèm tên người ký), ngược lại mã lỗi.</summary>
    public static string? Verify(string path, out string? signer)
    {
        signer = null;
        var fileInfo = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,             // WTD_UI_NONE
                fdwRevocationChecks = 0,    // WTD_REVOKE_NONE: phòng máy có thể không ra Internet
                dwUnionChoice = 1,          // WTD_CHOICE_FILE
                pFile = pFile,
                dwProvFlags = 0x1000,       // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            int result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            if (result != 0)
            {
                return unchecked((uint)result) switch
                {
                    0x800B0100 => "no-signature",   // TRUST_E_NOSIGNATURE
                    0x80096010 => "bad-digest",     // TRUST_E_BAD_DIGEST
                    0x800B0109 => "untrusted-root", // CERT_E_UNTRUSTEDROOT
                    0x800B0101 => "expired",        // CERT_E_EXPIRED
                    0x800B0111 => "explicit-distrust",
                    _ => $"0x{result:X8}",
                };
            }
        }
        finally
        {
            Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(
                System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            signer = cert.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false);
        }
        catch (System.Security.Cryptography.CryptographicException) { }
        return null;
    }

    /// <summary>Kiểm chữ ký và đọc người ký (vân tay khóa công khai), tên sản phẩm, phiên bản.</summary>
    public static PackageInfo Inspect(string path)
    {
        string? trust = Verify(path, out string? signer);
        string? fingerprint = null;
        // Gốc chưa được Windows tin (chứng chỉ tự ký) vẫn đọc người ký: AgentUpdatePolicy so với vân tay đã pin.
        if (trust is null or "untrusted-root")
        {
            try
            {
#pragma warning disable SYSLIB0057
                using var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(
                    System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
                fingerprint = Fingerprint.Of(cert);
                signer ??= cert.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false);
            }
            catch (System.Security.Cryptography.CryptographicException) { }
        }
        var info = FileVersionInfo.GetVersionInfo(path);
        Version? version = info.FileMajorPart + info.FileMinorPart + info.FileBuildPart + info.FilePrivatePart > 0
            ? new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart)
            : null;
        return new PackageInfo(trust, signer, fingerprint, info.ProductName, version);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);
}
