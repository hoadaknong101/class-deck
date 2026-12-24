using Microsoft.Extensions.Logging;
using QLPM.Core.Classroom;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Agent;

/// <summary>Kết quả GV trả cho các em ở máy này. <see cref="Paths"/>: file đã chữa của từng mục, cùng thứ tự với <c>Items[i].Files</c>.</summary>
public sealed record ReceivedResult(AssignmentResultMessage Message, IReadOnlyList<IReadOnlyList<string>> Paths);

/// <summary>
/// Nhận điểm, nhận xét và file đã chữa. Điểm và nhận xét chỉ nằm trong bộ nhớ, không ghi xuống đĩa hay log.
/// File chữa nằm ở thư mục tạm, xóa khi đóng cửa sổ, khi có kết quả khác và khi Agent khởi động.
/// </summary>
public sealed partial class AgentClient
{
    private readonly object _resultLock = new();

    public event Action<ReceivedResult>? ResultReceived;
    /// <summary>GV mở nhận kết quả theo tên.</summary>
    public event Action<ReturnOpenArgs>? ReturnOpened;
    /// <summary>Em nào đang được giữ ở máy này, em nào ở máy khác; hoặc lý do không chọn được tên.</summary>
    public event Action<ReturnStateMessage>? ReturnStateChanged;
    /// <summary>GV dừng nhận theo tên (id bài).</summary>
    public event Action<string>? ReturnClosed;

    private string ResultRoot => _options.ResultRoot ?? Path.Combine(Path.GetTempPath(), "QLPM-results");

    /// <summary>Xóa bản tạm của file đã chữa. Gọi khi HS đóng cửa sổ kết quả, với đúng lần gửi của cửa sổ đó: kết quả mới có thể đã tới.</summary>
    /// <param name="deliveryId">Null: xóa của mọi lần.</param>
    public void ClearResults(string? deliveryId = null)
    {
        lock (_resultLock)
        {
            if (!Directory.Exists(ResultRoot)) return;
            foreach (string dir in Directory.GetDirectories(ResultRoot, deliveryId is null ? "*" : deliveryId + "-*"))
                try { Directory.Delete(dir, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogWarning("Chưa xóa được file chữa tạm: {Message}", ex.Message); }
        }
    }

    private void ReceiveResult(FramedConnection connection, AssignmentResultMessage message)
    {
        string? error = message.Validate();
        IReadOnlyList<AssignmentFile> files = error is null ? message.Items.SelectMany(i => i.Files).ToList() : [];
        var paths = new List<IReadOnlyList<string>>();
        try
        {
            if (error is null)
            {
                ClearResults();
                for (int i = 0; i < message.Items.Count && error is null; i++)
                {
                    // Hai em khác kết quả có thể có file trùng tên: mỗi mục một thư mục
                    string dir = Path.Combine(ResultRoot, message.DeliveryId + "-" + i);
                    var list = new List<string>();
                    foreach (var file in message.Items[i].Files)
                    {
                        string? temp = file.Size == 0 ? _transfers.CompleteEmpty(file.TransferId) : _transfers.Complete(file.TransferId, file.Size);
                        if (temp is null) { error = "file-incomplete"; break; }
                        if (!string.Equals(Admin.DeployArgs.HashFile(temp), file.Sha256, StringComparison.OrdinalIgnoreCase)) { error = "hash-mismatch"; break; }
                        Directory.CreateDirectory(dir);
                        string path = Path.Combine(dir, file.Name);
                        File.Move(temp, path);
                        list.Add(path);
                    }
                    paths.Add(list);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning("Không lưu được file chữa: {Message}", ex.Message);
            error = "io-error";
        }
        if (error is not null)
        {
            foreach (var file in files) { _transfers.Abort(file.TransferId); _transfers.Delete(file.TransferId); }
            if (paths.Count > 0) ClearResults();
        }
        else ResultReceived?.Invoke(new ReceivedResult(message, paths));
        _log.LogInformation("Nhận kết quả bài đã chấm: {Result}", error ?? "OK");
        Send(connection, new AssignmentResultAckMessage(message.DeliveryId ?? "", error is null, error));
    }

    private CommandResultMessage OpenReturn(CommandBody body)
    {
        var args = CommandArgs.Read<ReturnOpenArgs>(body.Args);
        if ((args is null ? "bad-args" : args.Validate()) is { } error) return new CommandResultMessage(body.Id, false, error);
        ReturnOpened?.Invoke(args!);
        return Ok(body, new { });
    }

    private CommandResultMessage CloseReturn(CommandBody body)
    {
        var args = CommandArgs.Read<ReturnCloseArgs>(body.Args);
        if (args?.AssignmentId is null) return new CommandResultMessage(body.Id, false, "bad-args");
        ReturnClosed?.Invoke(args.AssignmentId);
        return Ok(body, new { });
    }

    /// <summary>Chọn một hoặc hai em để xem kết quả trên máy này, rỗng là bỏ chọn. False: chưa kết nối.</summary>
    public bool PickReturn(string assignmentId, IReadOnlyList<int> nos)
    {
        if (_connection is not { } connection) return false;
        Send(connection, new ReturnPickMessage(assignmentId, [.. nos]));
        return true;
    }

    private static void Send(FramedConnection connection, Message message) =>
        _ = connection.SendAsync(message, CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
}
