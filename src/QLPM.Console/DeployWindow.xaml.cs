using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using Microsoft.Win32;
using QLPM.Core.Admin;
using QLPM.Core.Protocol;

namespace QLPM.Console;

public sealed record DeployRequest(string Path, DeployArgs Args, bool Canary, string? Signer);

public partial class DeployWindow : Window
{
    private string? _path, _hash, _signer;
    private long _size;

    public DeployWindow(IReadOnlyList<string> machines)
    {
        InitializeComponent();
        TargetText.Text = machines.Count == 1 ? $"Máy {machines[0]}"
            : $"{machines.Count} máy: {string.Join(", ", machines.Take(6))}{(machines.Count > 6 ? "…" : "")}";
        CanaryCheck.IsEnabled = machines.Count > 1;
        CanaryCheck.IsChecked = machines.Count > 1;
    }

    public DeployRequest? Result { get; private set; }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Gói cài đặt (*.msi;*.exe)|*.msi;*.exe" };
        if (dialog.ShowDialog(this) != true) return;
        string path = dialog.FileName;
        _path = _hash = _signer = null;
        InstallButton.IsEnabled = false;
        PathInput.Text = path;
        ErrorText.Text = "";
        InfoText.Text = "Đang tính SHA-256…";
        try
        {
            var info = new FileInfo(path);
            if (info.Length > DeployArgs.MaxSize) { InfoText.Text = ""; ErrorText.Text = "File lớn hơn 1 GB."; return; }
            var (hash, signer) = await Task.Run(() => (DeployArgs.HashFile(path), ReadSigner(path)));
            if (PathInput.Text != path) return; // đã chọn file khác
            (_path, _hash, _signer, _size) = (path, hash, signer, info.Length);
            InfoText.Text = $"{info.Length / 1024.0 / 1024.0:0.0} MB · SHA-256 {hash[..16]}… · " +
                            (signer is null ? "⚠ KHÔNG có chữ ký số" : $"ký bởi: {signer}");
            UnsignedCheck.IsChecked = false;
            InstallButton.IsEnabled = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            InfoText.Text = "";
            ErrorText.Text = "Không đọc được file: " + ex.Message;
        }
    }

    /// <summary>Chỉ để GV xem; máy HS tự kiểm chữ ký đầy đủ bằng WinVerifyTrust.</summary>
    private static string? ReadSigner(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return cert.GetNameInfo(X509NameType.SimpleName, false);
        }
        catch (CryptographicException) { return null; }
    }

    private void Unsigned_Changed(object sender, RoutedEventArgs e) => ErrorText.Text = "";

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_path is null || _hash is null) return;
        if (!int.TryParse(TimeoutInput.Text.Trim(), out int minutes)) minutes = -1;
        string kind = Path.GetExtension(_path).TrimStart('.').ToLowerInvariant();
        string fileName = Path.GetFileName(_path);
        if (fileName.Length > 120) fileName = "package." + kind;
        string? arguments = string.IsNullOrWhiteSpace(ArgsInput.Text) ? null : ArgsInput.Text.Trim();
        var args = new DeployArgs(StreamIds.New(), fileName, _size, _hash, kind, arguments, UnsignedCheck.IsChecked == true, minutes);
        string? error = args.Validate();
        if (error is not null)
        {
            ErrorText.Text = error switch
            {
                "bad-timeout" => "Thời gian phải từ 1 đến 60 phút.",
                "bad-arguments" => "Tham số quá dài hoặc có xuống dòng.",
                "bad-file-name" => "Tên file không hợp lệ.",
                _ => error,
            };
            return;
        }
        if (_signer is null && !args.AllowUnsigned)
        {
            ErrorText.Text = "Gói không có chữ ký số: máy học sinh sẽ từ chối. Đánh dấu ô cho phép nếu bạn tin nguồn của gói.";
            return;
        }
        if (kind == PackageKinds.Exe && arguments is null &&
            MessageBox.Show(this, "Chưa có tham số cài im lặng cho .exe. Bộ cài có thể treo tới khi hết giờ. Vẫn tiếp tục?",
                "Cài phần mềm", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        Result = new DeployRequest(_path, args, CanaryCheck.IsChecked == true, _signer);
        DialogResult = true;
    }
}
