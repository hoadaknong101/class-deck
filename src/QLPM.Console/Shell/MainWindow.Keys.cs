using QLPM.Ui;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using QLPM.Core.Admin;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;
using QLPM.Console.Features.Classroom;

namespace QLPM.Console.Shell;

/// <summary>
/// Khóa GV: đổi khóa qua mạng (hai bước), xuất/nhập khóa dạng .pfx có mật khẩu.
/// Đổi khóa: (1) khóa hiện tại ký lệnh helper.trust.rotate giới thiệu khóa mới, từng máy đang bật nhận và tin cả hai;
/// (2) GV bấm Hoàn tất: Console mở lại phòng bằng khóa mới, lệnh đầu tiên ký bằng khóa mới làm máy thôi tin khóa cũ.
/// </summary>
public partial class MainWindow
{
    private KeyRotationState? _rotation;
    private TeacherIdentity? _nextIdentity;
    private readonly HashSet<string> _rotationSending = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Sau khi hoàn tất đổi khóa: máy vào phòng sẽ nhận một lệnh ký bằng khóa mới để Helper chuyển hẳn.</summary>
    private readonly HashSet<string> _promoted = new(StringComparer.OrdinalIgnoreCase);
    private bool _rotationFinishedThisSession;

    /// <summary>Nạp lần đổi khóa còn dở (Console bị tắt giữa chừng).</summary>
    private void LoadRotation()
    {
        var state = KeyRotationState.Load(KeyRotationState.DefaultPath);
        if (state is null || !File.Exists(KeyRotationState.PendingIdentityPath)) { UpdateRotationUi(); return; }
        try
        {
            var next = TeacherIdentity.LoadOrCreate(KeyRotationState.PendingIdentityPath, out _);
            if (!Fingerprint.Matches(next.Fingerprint, state.NextFingerprint))
            {
                next.Dispose();
                _logger.LogError("Khóa mới đang chờ không khớp trạng thái đổi khóa: bỏ lần đổi khóa này.");
                return;
            }
            _rotation = state;
            _nextIdentity = next;
        }
        catch (CryptographicException ex)
        {
            _logger.LogError("Không nạp được khóa mới đang chờ: {Message}", ex.Message);
        }
        finally { UpdateRotationUi(); }
    }

    private void UpdateRotationUi()
    {
        RotationPanel.Visibility = _rotation is null ? Visibility.Collapsed : Visibility.Visible;
        RotateKeyButton.IsEnabled = _rotation is null && _identity is not null;
        ImportKeyButton.IsEnabled = _rotation is null;
        if (_rotation is null) return;
        string room = _settings.RoomId;
        var machines = _rowsByMachine.Keys.ToList();
        var missing = _rotation.Missing(room, machines);
        string list = missing.Count == 0 ? "" : " Chưa nhận: " + string.Join(", ", missing.Take(8)) + (missing.Count > 8 ? $" và {missing.Count - 8} máy khác." : ".");
        RotationText.Text = $"Khóa mới: {Fingerprint.Pretty(_rotation.NextFingerprint)[..23]}… "
            + (_server is null
                ? $"Mở phòng để gửi khóa mới tới các máy. Đã có {_rotation.Confirmed.Count} máy (mọi phòng) nhận."
                : $"Phòng {room}: {machines.Count - missing.Count}/{machines.Count} máy đã nhận.{list}")
            + " Máy đang bật tự nhận khi vào phòng. Đổi khóa ở từng phòng rồi mới bấm Hoàn tất; máy chưa nhận sẽ phải cài lại student.json.";
        RotationSendButton.IsEnabled = _server is not null;
    }

    private void RotateKey_Click(object sender, RoutedEventArgs e)
    {
        if (_identity is null || _rotation is not null) return;
        if (!FluentMessageBox.Confirm(this, "Đổi khóa giáo viên",
                "Tạo khóa giáo viên mới và chuyển các máy học sinh sang khóa mới qua mạng.\n\n"
                + "1. Mỗi máy học sinh đang bật nhận khóa mới (lệnh ký bằng khóa hiện tại). Trong lúc đổi, máy tin cả hai khóa.\n"
                + "2. Mở lần lượt từng phòng để các máy nhận khóa mới.\n"
                + "3. Bấm \"Hoàn tất đổi khóa\": Console dùng khóa mới. Máy nhận lệnh đầu tiên ký bằng khóa mới sẽ thôi tin khóa cũ.\n\n"
                + "Máy tắt trong suốt quá trình (hoặc ở phòng không mở) sẽ không nhận được, phải cài lại student.json mới. Tiếp tục?",
                "Tạo khóa mới", enterConfirms: false)) return;
        try
        {
            var next = TeacherIdentity.CreateNew();
            next.SaveProtected(KeyRotationState.PendingIdentityPath);
            var state = new KeyRotationState { NextFingerprint = next.Fingerprint, StartedAt = DateTimeOffset.UtcNow };
            state.Save(KeyRotationState.DefaultPath);
            _nextIdentity = next;
            _rotation = state;
            _audit.Append("identity.rotation.started", new { from = _identity.Fingerprint, to = next.Fingerprint });
            _logger.LogWarning("Bắt đầu đổi khóa GV: khóa mới {Fp}.", Fingerprint.Pretty(next.Fingerprint));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            FluentMessageBox.Show(this, "Không tạo được khóa mới: " + ex.Message, "Đổi khóa giáo viên", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        UpdateRotationUi();
        _ = RotationSendAllAsync();
    }

    private void RotationSend_Click(object sender, RoutedEventArgs e) => _ = RotationSendAllAsync();

    private async Task RotationSendAllAsync()
    {
        if (_server is not { } server || _rotation is null) return;
        var targets = server.Students.Where(s => s.Online && s.HelperStatus == HelperStatuses.Ok).Select(s => s.MachineName).ToList();
        await Task.WhenAll(targets.Select(RotationSendOneAsync));
    }

    /// <summary>Gọi khi một máy đổi trạng thái: gửi khóa mới nếu máy chưa nhận, hoặc (đã hoàn tất) cho máy chuyển hẳn.</summary>
    private void OnMachineReadyForKeys(StudentInfo info, MachineTrust trust)
    {
        if (!info.Online || trust != MachineTrust.Trusted || info.HelperStatus != HelperStatuses.Ok) return;
        if (_rotation is not null && !_rotation.IsConfirmed(_settings.RoomId, info.MachineName)) _ = RotationSendOneAsync(info.MachineName);
        else if (_rotationFinishedThisSession && _promoted.Add(info.MachineName) && _server is { } server)
            _ = server.SendCommandAsync(info.MachineName, CommandTypes.HelperStatus); // lệnh ký bằng khóa mới: Helper thôi tin khóa cũ
    }

    private async Task RotationSendOneAsync(string machine)
    {
        if (_server is not { } server || _rotation is not { } rotation || rotation.IsConfirmed(_settings.RoomId, machine)) return;
        if (!_rotationSending.Add(machine)) return;
        try
        {
            var result = await server.SendCommandAsync(machine, CommandTypes.HelperTrustRotate,
                CommandArgs.ToElement(new TrustRotateArgs(rotation.NextFingerprint)));
            if (_rotation != rotation) return;
            if (result.Ok)
            {
                if (rotation.Confirm(_settings.RoomId, machine)) rotation.Save(KeyRotationState.DefaultPath);
                _audit.Append("identity.rotation.machine", new { machine, room = _settings.RoomId, to = rotation.NextFingerprint });
            }
            else
            {
                _logger.LogWarning("{Machine}: chưa nhận khóa GV mới ({Error}).", machine, result.Error);
            }
        }
        catch (IOException ex)
        {
            _logger.LogWarning("{Machine}: gửi khóa GV mới lỗi: {Message}", machine, ex.Message);
        }
        finally
        {
            _rotationSending.Remove(machine);
            await Dispatcher.InvokeAsync(UpdateRotationUi);
        }
    }

    private async void RotationFinish_Click(object sender, RoutedEventArgs e)
    {
        if (_rotation is null || _nextIdentity is null || _identity is null) return;
        var missing = _server is null ? [] : _rotation.Missing(_settings.RoomId, _rowsByMachine.Keys);
        string warn = missing.Count == 0
            ? $"Đã có {_rotation.Confirmed.Count} máy nhận khóa mới."
            : $"{missing.Count} máy của phòng {_settings.RoomId} CHƯA nhận khóa mới ({string.Join(", ", missing.Take(10))}{(missing.Count > 10 ? ", …" : "")}). "
              + "Sau khi hoàn tất, các máy này không nhận lệnh nữa tới khi được cài lại student.json mới.";
        if (!FluentMessageBox.Confirm(this, "Hoàn tất đổi khóa",
                warn + "\n\nCác phòng khác: chỉ những máy đã nhận khóa mới mới vào được.\n\nConsole sẽ dùng khóa mới và mở lại phòng. Khóa cũ được cất vào file sao lưu trên máy này. Hoàn tất?",
                "Hoàn tất đổi khóa", image: missing.Count == 0 ? MessageBoxImage.Question : MessageBoxImage.Warning, enterConfirms: false)) return;

        var old = _identity;
        try
        {
            ArchiveIdentity(old);
            _nextIdentity.SaveProtected(TeacherIdentity.DefaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            FluentMessageBox.Show(this, "Không lưu được khóa mới: " + ex.Message, "Hoàn tất đổi khóa", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _audit.Append("identity.rotated", new { from = old.Fingerprint, to = _nextIdentity.Fingerprint, confirmed = _rotation.Confirmed.Count, missing });
        var next = _nextIdentity;
        _nextIdentity = null;
        _rotation = null;
        TryDelete(KeyRotationState.DefaultPath);
        TryDelete(KeyRotationState.PendingIdentityPath);
        _rotationFinishedThisSession = true;
        await SwitchIdentityAsync(next, "Đã chuyển sang khóa GV mới");
    }

    private void RotationCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_rotation is null) return;
        if (!FluentMessageBox.Confirm(this, "Hủy đổi khóa",
                $"Hủy đổi khóa? Khóa mới sẽ bị xóa. {_rotation.Confirmed.Count} máy đã nhận vẫn giữ nó trong danh sách tin tới khi đổi khóa lần sau, nhưng không ai còn giữ khóa riêng đó.",
                "Hủy đổi khóa", FluentMessageBox.Kind.Danger, cancelText: "Không hủy")) return;
        _audit.Append("identity.rotation.cancelled", new { next = _rotation.NextFingerprint, confirmed = _rotation.Confirmed.Count });
        _nextIdentity?.Dispose();
        _nextIdentity = null;
        _rotation = null;
        TryDelete(KeyRotationState.DefaultPath);
        TryDelete(KeyRotationState.PendingIdentityPath);
        UpdateRotationUi();
    }

    private void ExportKey_Click(object sender, RoutedEventArgs e)
    {
        if (_identity is null) return;
        var dialog = new SaveFileDialog { FileName = "khoa-giao-vien.pfx", Filter = "Khóa GV (*.pfx)|*.pfx", Title = "Xuất khóa giáo viên" };
        if (dialog.ShowDialog(this) != true) return;
        var prompt = new PasswordWindow("Xuất khóa giáo viên",
            "Đặt mật khẩu cho file khóa. Ai có file và mật khẩu là ra lệnh được cho mọi máy học sinh tin khóa này: cất file ở nơi an toàn, không gửi qua mạng xã hội.",
            confirm: true, TeacherIdentity.MinExportPasswordLength) { Owner = this };
        if (prompt.ShowDialog() != true) return;
        try
        {
            _identity.ExportPfx(dialog.FileName, prompt.Password!);
            _audit.Append("identity.exported", new { fingerprint = _identity.Fingerprint, path = dialog.FileName });
            _logger.LogWarning("Đã xuất khóa GV ra {Path}.", dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            FluentMessageBox.Show(this, "Không xuất được khóa: " + ex.Message, "Xuất khóa giáo viên", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ImportKey_Click(object sender, RoutedEventArgs e)
    {
        if (_identity is null || _rotation is not null) return;
        var dialog = new OpenFileDialog { Filter = "Khóa GV (*.pfx)|*.pfx", Title = "Nhập khóa giáo viên" };
        if (dialog.ShowDialog(this) != true) return;
        var prompt = new PasswordWindow("Nhập khóa giáo viên", "Mật khẩu đã đặt khi xuất file khóa này.", confirm: false) { Owner = this };
        if (prompt.ShowDialog() != true) return;
        TeacherIdentity imported;
        try { imported = TeacherIdentity.ImportPfx(dialog.FileName, prompt.Password!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            FluentMessageBox.Show(this, "Không nạp được khóa (sai mật khẩu hoặc không phải file khóa GV): " + ex.Message, "Nhập khóa giáo viên", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (Fingerprint.Matches(imported.Fingerprint, _identity.Fingerprint))
        {
            imported.Dispose();
            FluentMessageBox.Show(this, "Console đang dùng đúng khóa này rồi.", "Nhập khóa giáo viên", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!FluentMessageBox.Confirm(this, "Nhập khóa giáo viên",
                $"Dùng khóa {Fingerprint.Pretty(imported.Fingerprint)[..23]}… thay cho khóa hiện tại?\n\n"
                + "Chỉ máy học sinh đã cài student.json có vân tay này mới nhận lệnh. Khóa hiện tại được cất vào file sao lưu trên máy này.",
                "Dùng khóa này", image: MessageBoxImage.Warning, enterConfirms: false))
        {
            imported.Dispose();
            return;
        }
        try
        {
            ArchiveIdentity(_identity);
            imported.SaveProtected(TeacherIdentity.DefaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            imported.Dispose();
            FluentMessageBox.Show(this, "Không lưu được khóa: " + ex.Message, "Nhập khóa giáo viên", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _audit.Append("identity.imported", new { from = _identity.Fingerprint, to = imported.Fingerprint, path = dialog.FileName });
        await SwitchIdentityAsync(imported, "Đã dùng khóa GV đã nhập");
    }

    /// <summary>Đổi khóa đang dùng; phòng đang mở thì mở lại bằng khóa mới.</summary>
    private async Task SwitchIdentityAsync(TeacherIdentity next, string what)
    {
        string room = _settings.RoomId;
        bool running = _server is not null;
        foreach (var w in _controlWindows.Values.ToList()) w.Close();
        await StopServerAsync();
        var old = _identity;
        _identity = next;
        old?.Dispose();
        FingerprintBox.Text = Fingerprint.Pretty(next.Fingerprint);
        _logger.LogWarning("{What}: {Fp}. Nhớ xuất lại student.json cho máy cài mới.", what, Fingerprint.Pretty(next.Fingerprint));
        if (running && await StartRoomAsync(room) is { } error)
        {
            Hide();
            ShowLogin(error);
        }
        UpdateRotationUi();
    }

    /// <summary>Cất khóa cũ (vẫn mã hóa DPAPI) cạnh file khóa, để còn quay lại được nếu cần.</summary>
    private static void ArchiveIdentity(TeacherIdentity identity)
    {
        string dir = Path.GetDirectoryName(TeacherIdentity.DefaultPath)!;
        string target = Path.Combine(dir, $"teacher-identity.{identity.Fingerprint[..12]}.{DateTime.Now:yyyyMMdd-HHmmss}.bak");
        if (File.Exists(TeacherIdentity.DefaultPath)) File.Copy(TeacherIdentity.DefaultPath, target, overwrite: false);
        else identity.SaveProtected(target);
    }

    private void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning("Không xóa được {Path}: {Message}", path, ex.Message); }
    }
}
