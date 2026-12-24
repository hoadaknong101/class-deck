using System.Diagnostics;
using Microsoft.Extensions.Logging;
using QLPM.Core.Admin;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Agent;

/// <summary>Tệp GV gửi tới máy HS: thư mục chứa và các đường dẫn đã lưu.</summary>
public sealed record PushedFiles(FilePushArgs Args, string Folder, IReadOnlyList<string> Paths);

public sealed partial class AgentClient
{
    /// <summary>GV gửi tệp (đã lưu xong vào thư mục Tệp từ giáo viên).</summary>
    public event Action<PushedFiles>? FilesReceived;
    /// <summary>GV gọi ngẫu nhiên trúng máy này.</summary>
    public event Action<SpotlightArgs>? SpotlightReceived;
    /// <summary>Helper đã đổi phòng trong student.json: Agent phải khởi động lại để vào phòng mới.</summary>
    public event Action<string>? RoomMoved;

    private string TeacherFilesRoot => _options.TeacherFilesRoot ?? QlpmPaths.TeacherFilesDir;

    private CommandResultMessage PushFiles(CommandBody body)
    {
        var args = CommandArgs.Read<FilePushArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);

        string folder = args!.Folder is null ? TeacherFilesRoot : Path.Combine(TeacherFilesRoot, args.Folder);
        Directory.CreateDirectory(folder);
        var saved = new List<string>();
        foreach (var file in args.Files)
        {
            string? temp = file.Size == 0 ? _transfers.CompleteEmpty(file.TransferId) : _transfers.Complete(file.TransferId, file.Size);
            if (temp is null) return new CommandResultMessage(body.Id, false, "file-incomplete");
            if (!string.Equals(DeployArgs.HashFile(temp), file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                _transfers.Delete(file.TransferId);
                return new CommandResultMessage(body.Id, false, "hash-mismatch");
            }
            string path = UniquePath(folder, file.Name);
            File.Move(temp, path);
            saved.Add(path);
        }
        _log.LogInformation("GV gửi {Count} file ra {Folder}.", saved.Count, folder);
        FilesReceived?.Invoke(new PushedFiles(args, folder, saved));
        return Ok(body, new { folder, files = saved.Select(Path.GetFileName) });
    }

    /// <summary>Đóng trình duyệt của phiên này: xin đóng cửa sổ trước (trình duyệt tự lưu phiên), sau 3 giây thì buộc tắt.</summary>
    private async Task<CommandResultMessage> CloseBrowsersAsync(CommandBody body)
    {
        var args = CommandArgs.Read<BrowserCloseArgs>(body.Args) ?? new BrowserCloseArgs();
        int session = Process.GetCurrentProcess().SessionId;
        var targets = Process.GetProcesses().Where(p =>
        {
            try { return p.SessionId == session && BrowserProcesses.IsBrowser(p.ProcessName); }
            catch (InvalidOperationException) { return false; }
        }).ToList();
        var names = targets.Select(p => p.ProcessName.ToLowerInvariant()).Distinct().ToList();
        if (!args.Force)
        {
            foreach (var p in targets)
            {
                try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); }
                catch (InvalidOperationException) { }
            }
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline && targets.Any(Alive)) await Task.Delay(200).ConfigureAwait(false);
        }
        int killed = 0;
        foreach (var p in targets.Where(Alive))
        {
            try { p.Kill(entireProcessTree: true); killed++; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        foreach (var p in targets) p.Dispose();
        _log.LogInformation("Đóng trình duyệt theo lệnh GV: {Names} ({Killed} tiến trình phải buộc tắt).", string.Join(", ", names), killed);
        return Ok(body, new { browsers = names, forced = killed });

        static bool Alive(Process p)
        {
            try { return !p.HasExited; }
            catch (InvalidOperationException) { return false; }
        }
    }

    private CommandResultMessage Spotlight(CommandBody body)
    {
        var args = CommandArgs.Read<SpotlightArgs>(body.Args) ?? new SpotlightArgs();
        string? error = args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        _log.LogInformation("GV gọi ngẫu nhiên trúng máy này.");
        SpotlightReceived?.Invoke(args);
        return Ok(body, new { user = _options.UserName });
    }

    private async Task<CommandResultMessage> InventoryAsync(CommandBody body, CancellationToken ct)
    {
        var report = await InventoryCollector.CollectAsync(_options.MachineName, _options.UserName, ct).ConfigureAwait(false);
        return Ok(body, report);
    }

    /// <summary>
    /// Wake-proxy: phát gói đánh thức cho các máy cùng mạng (gói broadcast không qua router). Không cần quyền quản trị.
    /// </summary>
    private async Task<CommandResultMessage> WakeOthersAsync(CommandBody body, CancellationToken ct)
    {
        var args = CommandArgs.Read<QLPM.Core.Net.AgentWakeArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        // Gửi 2 lượt cách nhau 1 giây: card mạng vừa vào chế độ chờ đôi khi bỏ sót gói đầu.
        int sent = await QLPM.Core.Net.WakeOnLan.SendAsync(args!.Macs, ct: ct).ConfigureAwait(false);
        await Task.Delay(1000, ct).ConfigureAwait(false);
        sent += await QLPM.Core.Net.WakeOnLan.SendAsync(args.Macs, ct: ct).ConfigureAwait(false);
        _log.LogInformation("Phát hộ gói đánh thức cho {Count} MAC ({Sent} gói).", args.Macs.Count, sent);
        return Ok(body, new { sent });
    }

    /// <summary>
    /// GV (ký bằng khóa hiện tại) giới thiệu khóa mới. Helper ghi vào student.json trước; Agent chỉ tin thêm khóa mới
    /// khi Helper đã nhận, để hai bên luôn tin cùng một bộ khóa.
    /// </summary>
    private async Task<CommandResultMessage> RotateTrustAsync(CommandBody body, SignedCommand signed, CancellationToken ct)
    {
        var args = CommandArgs.Read<TrustRotateArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        var result = await ForwardToHelperAsync(body, signed, ct).ConfigureAwait(false);
        if (result.Ok && _options.Config.BeginTeacherRotation(args!.NewFingerprint) is null)
        {
            _verifier = BuildVerifier();
            _log.LogWarning("GV giới thiệu khóa mới {Fp}: tin cả khóa cũ lẫn khóa mới tới khi GV chuyển hẳn.", Fingerprint.Pretty(args.NewFingerprint));
        }
        return result;
    }

    /// <summary>Helper ghi phòng mới vào student.json; thành công thì báo để Agent khởi động lại vào phòng mới.</summary>
    private async Task<CommandResultMessage> MoveRoomAsync(CommandBody body, SignedCommand signed, CancellationToken ct)
    {
        var args = CommandArgs.Read<RoomMoveArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        var result = await ForwardToHelperAsync(body, signed, ct).ConfigureAwait(false);
        if (result.Ok)
        {
            _log.LogWarning("GV chuyển máy sang phòng {Room}: khởi động lại Agent.", args!.NewRoom);
            // gửi kết quả cho GV trước rồi mới khởi động lại
            _ = Task.Run(async () => { await Task.Delay(1500).ConfigureAwait(false); RoomMoved?.Invoke(args.NewRoom); });
        }
        return result;
    }
}
