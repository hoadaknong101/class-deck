using System.IO;
using QLPM.Ui;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using Microsoft.Win32;
using QLPM.Core.Admin;
using QLPM.Core.Protocol;
using QLPM.Console.Common;
using QLPM.Console.Shell;

namespace QLPM.Console.Features.Machines;

public sealed record DeployRequest(string Path, DeployArgs Args, RolloutOptions Rollout, string? Signer);

public partial class DeployPage : HostedPage
{
    private string? _path, _hash, _signer, _guessedArgs;
    /// <summary>Phiên bản nếu file là bộ cài QLPM Học sinh: gửi dạng cập nhật QLPM.</summary>
    private Version? _update;
    private long _size;
    private readonly IReadOnlyList<string> _machines;

    private sealed record Choice(int Value, string Text) { public override string ToString() => Text; }

    public DeployPage(IReadOnlyList<string> machines)
    {
        InitializeComponent();
        UpdateLockCheck();
        _machines = machines;
        TargetText.Text = machines.Count == 1 ? $"Máy {machines[0]}"
            : $"{machines.Count} máy: {string.Join(", ", machines.Take(6))}{(machines.Count > 6 ? "…" : "")}";
        foreach (int n in new[] { 1, 2, 3, 5 }) CanaryBox.Items.Add(new Choice(n, n.ToString()));
        foreach (var c in new[] { new Choice(0, "cài cùng một đợt"), new Choice(5, "mỗi đợt 5 máy"), new Choice(10, "mỗi đợt 10 máy"),
                     new Choice(15, "mỗi đợt 15 máy"), new Choice(20, "mỗi đợt 20 máy") }) BatchBox.Items.Add(c);
        foreach (var c in new[] { new Choice(0, "không nghỉ"), new Choice(30, "30 giây"), new Choice(60, "1 phút"), new Choice(300, "5 phút") })
            PauseBox.Items.Add(c);
        CanaryBox.SelectedIndex = 0;
        // phòng lớn: mặc định chia đợt 10 máy để lỗi gói không lan cả phòng
        BatchBox.SelectedIndex = machines.Count > 12 ? 2 : 0;
        PauseBox.SelectedIndex = 0;
        CanaryCheck.IsChecked = machines.Count > 1;
        RolloutPanel.IsEnabled = machines.Count > 1;
        UpdateRolloutPreview();
        InstallButton.Allow(false, "Chọn gói cài đặt trước.");
    }

    private RolloutOptions Rollout => new(
        CanaryCheck.IsChecked == true ? (CanaryBox.SelectedItem as Choice)?.Value ?? 1 : 0,
        (BatchBox.SelectedItem as Choice)?.Value ?? 0,
        StopOnFailureCheck.IsChecked == true,
        (PauseBox.SelectedItem as Choice)?.Value ?? 0);

    private void Rollout_Changed(object sender, RoutedEventArgs e) => UpdateRolloutPreview();

    private void UpdateRolloutPreview()
    {
        if (RolloutPreview is null || PauseBox?.SelectedItem is null || BatchBox.SelectedItem is null || CanaryBox.SelectedItem is null) return;
        CanaryBox.IsEnabled = CanaryCheck.IsChecked == true;
        var waves = RolloutPlan.Waves(_machines, Rollout);
        RolloutPreview.Text = RolloutPlan.Describe(waves) + (waves.Count > 1 && waves[0].Canary ? $"\nMáy cài thử: {string.Join(", ", waves[0].Targets)}" : "");
    }

    public DeployRequest? Result { get; private set; }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Gói cài đặt (*.msi;*.exe)|*.msi;*.exe" };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        string path = dialog.FileName;
        _path = _hash = _signer = null;
        _update = null;
        ShowUpdateMode();
        InstallButton.Allow(false, "Chọn gói cài đặt trước.");
        PathInput.Text = path;
        ErrorText.Text = "";
        InfoText.Text = "Đang tính SHA-256…";
        try
        {
            var info = new FileInfo(path);
            if (info.Length > DeployArgs.MaxSize) { InfoText.Text = ""; ErrorText.Text = "File lớn hơn 1 GB."; return; }
            bool isExe = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            var (hash, signer, guess, update) = await Task.Run(() => (DeployArgs.HashFile(path), ReadSigner(path), isExe ? SafeDetect(path) : null, isExe ? QlpmUpdateVersion(path) : null));
            if (PathInput.Text != path) return; // đã chọn file khác
            (_path, _hash, _signer, _size, _update) = (path, hash, signer, info.Length, update);
            InfoText.Text = $"{info.Length / 1024.0 / 1024.0:0.0} MB · SHA-256 {hash[..16]}… · " +
                            (signer is null ? "⚠ KHÔNG có chữ ký số" : $"ký bởi: {signer}");
            UnsignedCheck.IsChecked = false;
            ShowUpdateMode();
            if (update is not null)
            {
                if (signer is not null && Authenticode.Inspect(path).SignerFingerprint is { } fp)
                    UpdateText.Text += $"\nVân tay khóa người ký (để điền updatePublishers nếu đổi chứng chỉ): {QLPM.Core.Security.Fingerprint.Pretty(fp)}";
                InstallButton.Allow(signer is not null, "Bộ cài QLPM chưa ký.");
                if (signer is null) ErrorText.Text = "Bộ cài QLPM chưa ký: máy học sinh sẽ từ chối. Build bằng installer\\build-installers.ps1 -CertThumbprint ….";
                return;
            }
            if (isExe)
            {
                _guessedArgs = guess?.SilentArguments;
                ArgsInput.Text = Interactive ? "" : guess?.SilentArguments ?? "";
                InfoText.Text += guess is null
                    ? "\nKhông nhận ra loại bộ cài: hãy nhập tham số cài im lặng của nó (xem tài liệu nhà phát hành)."
                    : guess.SilentArguments is null
                        ? $"\nBộ cài {guess.Name}: tham số im lặng tùy bản, hãy xem tài liệu của gói."
                        : $"\nBộ cài {guess.Name}: đã điền sẵn tham số cài im lặng.";
            }
            UpdateTimeoutDefault();
            InstallButton.Allow(true, "Chọn gói cài đặt trước.");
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

    /// <summary>Phiên bản nếu là bộ cài QLPM Học sinh (tên sản phẩm trong thông tin phiên bản của file).</summary>
    private static Version? QlpmUpdateVersion(string path)
    {
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
        if (!string.Equals(info.ProductName?.Trim(), AgentUpdatePolicy.ProductName, StringComparison.OrdinalIgnoreCase)) return null;
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
    }

    private void ShowUpdateMode()
    {
        bool update = _update is not null;
        UpdatePanel.Visibility = update ? Visibility.Visible : Visibility.Collapsed;
        NormalOptions.IsEnabled = !update;
        UnsignedCheck.IsEnabled = !update;
        DowngradeCheck.IsChecked = false;
        if (!update) return;
        UpdateText.Text = $"Đây là bộ cài QLPM Học sinh {_update!.ToString(3)}: gửi dạng CẬP NHẬT QLPM. Máy học sinh chỉ cài nếu bộ cài được ký bởi "
            + "đúng người ký của bản QLPM đang cài trên máy (hoặc người ký trong updatePublishers của student.json) và mới hơn bản đang cài. "
            + "Tham số cài cố định, cấu hình phòng và khóa giáo viên được giữ nguyên. Phần mềm học sinh sẽ tắt vài giây trong lúc cập nhật.";
    }

    private static InstallerDetect.Guess? SafeDetect(string path)
    {
        try { return InstallerDetect.Detect(path); }
        catch (IOException) { return null; }
    }

    /// <summary>.exe chưa có tham số im lặng gần như chắc chắn treo: chờ 5 phút thay vì 30.</summary>
    private void UpdateTimeoutDefault()
    {
        bool risky = !Interactive && _path?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true && string.IsNullOrWhiteSpace(ArgsInput.Text);
        if (TimeoutInput.Text is "30" or "5") TimeoutInput.Text = risky ? "5" : "30";
        TimeoutHint.Text = risky ? "(chưa có tham số im lặng: rút còn 5 phút)" : "";
    }

    private void Unsigned_Changed(object sender, RoutedEventArgs e) => ErrorText.Text = "";

    private bool Interactive => InteractiveMode.IsChecked == true;

    private void UpdateLockCheck() => LockLocalCheck.Allow(Interactive, "Chỉ dùng khi hiện bộ cài trên màn hình máy học sinh.");

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateLockCheck();
        if (Interactive && ArgsInput.Text == _guessedArgs) ArgsInput.Text = ""; // có giao diện: bỏ tham số im lặng đã điền sẵn
        else if (!Interactive && ArgsInput.Text == "" && _guessedArgs is not null) ArgsInput.Text = _guessedArgs;
        UpdateTimeoutDefault();
    }

    private void Args_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (IsLoaded) UpdateTimeoutDefault();
    }

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_path is null || _hash is null) return;
        if (!int.TryParse(TimeoutInput.Text.Trim(), out int minutes)) minutes = -1;
        string kind = Path.GetExtension(_path).TrimStart('.').ToLowerInvariant();
        string fileName = Path.GetFileName(_path);
        if (fileName.Length > 120) fileName = "package." + kind;
        string? arguments = string.IsNullOrWhiteSpace(ArgsInput.Text) ? null : ArgsInput.Text.Trim();
        var args = _update is not null
            ? new DeployArgs(StreamIds.New(), fileName, _size, _hash, kind, TimeoutMinutes: 10, AgentUpdate: true, AllowDowngrade: DowngradeCheck.IsChecked == true)
            : new DeployArgs(StreamIds.New(), fileName, _size, _hash, kind, arguments, UnsignedCheck.IsChecked == true, minutes,
                Interactive, LockLocalCheck.IsChecked == true);
        if (_update is not null)
        {
            Result = new DeployRequest(_path, args, Rollout, _signer);
            Finish(true);
            return;
        }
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
            ErrorText.Text = "Gói không có chữ ký số: máy học sinh sẽ từ chối. Đánh dấu ô cho phép nếu anh/chị tin nguồn của gói.";
            return;
        }
        if (Interactive && LockLocalCheck.IsChecked != true &&
            !FluentMessageBox.Confirm(OwnerWindow!, "Cài phần mềm",
                "Không khóa chuột/bàn phím học sinh: học sinh tự bấm được cửa sổ bộ cài, và có thể dùng hộp thoại của nó để mở chương trình quyền SYSTEM. Vẫn tiếp tục?",
                "Vẫn cài", image: MessageBoxImage.Warning, enterConfirms: false))
            return;
        if (!Interactive && kind == PackageKinds.Exe && arguments is null &&
            !FluentMessageBox.Confirm(OwnerWindow!, "Cài phần mềm",
                "Chưa có tham số cài im lặng cho .exe.\n\nBộ cài chạy ngầm, không ai thấy để bấm Next. Nếu đây là bộ cài nhiều bước, nó sẽ treo tới khi hết giờ rồi bị dừng. Vẫn tiếp tục?",
                "Vẫn cài", image: MessageBoxImage.Warning, enterConfirms: false))
            return;
        Result = new DeployRequest(_path, args, Rollout, _signer);
        Finish(true);
    }
}
