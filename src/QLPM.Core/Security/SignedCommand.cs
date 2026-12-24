using System.Text.Json;

namespace QLPM.Core.Security;

/// <summary>Nội dung lệnh được ký. Được tuần tự hóa một lần thành byte và ký trên đúng các byte đó.</summary>
public sealed record CommandBody(
    string Id,
    string Type,
    string RoomId,
    /// <summary>Tên máy đích (so khớp không phân biệt hoa thường) hoặc "*" cho cả phòng.</summary>
    string Target,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    JsonElement? Args = null,
    /// <summary>Mốc nhật ký GV lúc ký (dòng "command.issued" của chính lệnh này). Máy HS lưu làm nhân chứng.</summary>
    long? AuditSeq = null,
    string? AuditHash = null);

/// <summary>
/// Lệnh đã ký. <see cref="Body"/> = base64 của JSON CommandBody; <see cref="SignerKey"/> = base64 SPKI của GV;
/// <see cref="Signature"/> = ECDSA P-256/SHA-256 (định dạng IEEE P1363) trên "QLPM-CMD-v1\n" + byte của Body.
/// </summary>
public sealed record SignedCommand(string Body, string SignerKey, string Signature);

public static class CommandTypes
{
    /// <summary>Agent tự trả lời; dùng để thử đường lệnh ký đầu-cuối.</summary>
    public const string AgentPing = "agent.ping";
    /// <summary>Agent chuyển cho Helper; Helper tự verify chữ ký rồi trả trạng thái dịch vụ.</summary>
    public const string HelperStatus = "helper.status";

    /// <summary>Bắt đầu gửi ảnh thu nhỏ. Args: <see cref="ThumbnailSettings"/>.</summary>
    public const string ScreenThumbsStart = "screen.thumbs.start";
    public const string ScreenThumbsStop = "screen.thumbs.stop";
    /// <summary>Hiện tin nhắn (có thể kèm link) trên máy HS. Args: <see cref="MessageArgs"/>.</summary>
    public const string MessageShow = "msg.show";
    /// <summary>GV hạ tay giúp học sinh.</summary>
    public const string HandLower = "hand.lower";
    /// <summary>Che toàn bộ màn hình HS và chặn chuột/bàn phím. Args: <see cref="BlankArgs"/>. Tự mở khi mất kết nối GV.</summary>
    public const string ScreenBlank = "screen.blank";
    public const string ScreenUnblank = "screen.unblank";
    /// <summary>Mở phiên điều khiển/xem chi tiết một máy. Args: <see cref="ControlArgs"/>. HS thấy chỉ báo riêng.</summary>
    public const string ControlStart = "control.start";
    public const string ControlStop = "control.stop";
    /// <summary>Hiện luồng hình GV gửi (chiếu màn hình). Args: <see cref="PresentArgs"/>. Tự dừng khi mất kết nối.</summary>
    public const string PresentStart = "present.start";
    public const string PresentStop = "present.stop";

    /// <summary>Helper tắt máy / khởi động lại / đăng xuất / hủy hẹn giờ. Args: <see cref="Admin.PowerArgs"/>.</summary>
    public const string HelperPower = "helper.power";
    /// <summary>Helper áp chính sách lọc web có thời hạn thuê. Args: <see cref="Admin.WebPolicyArgs"/>.</summary>
    public const string HelperWebPolicy = "helper.web.policy";
    /// <summary>Helper đổi IPv4/DNS tạm thời, tự hoàn tác nếu không được xác nhận. Args: <see cref="Admin.NetConfigArgs"/>.</summary>
    public const string HelperNetConfig = "helper.net.config";
    /// <summary>Xác nhận giữ cấu hình mạng mới. Args: <see cref="Admin.NetConfirmArgs"/>.</summary>
    public const string HelperNetConfirm = "helper.net.confirm";
    /// <summary>Helper cài gói .msi/.exe đã chuyển qua blob. Args: <see cref="Admin.DeployArgs"/>.</summary>
    public const string HelperDeploy = "helper.deploy";
    /// <summary>Giao bài (file đã gửi trước qua blob). Args: <see cref="Classroom.AssignmentArgs"/>.</summary>
    public const string AssignmentGive = "assignment.give";
    /// <summary>Thu bài: Agent nén thư mục bài làm và nộp. Args: <see cref="Classroom.CollectArgs"/>.</summary>
    public const string AssignmentCollect = "assignment.collect";
    /// <summary>Báo hạn mới, đóng hoặc mở lại nhận bài. Chỉ gửi tới máy có <see cref="AgentCaps.Assignments2"/>. Args: <see cref="Classroom.AssignmentUpdateArgs"/>.</summary>
    public const string AssignmentUpdate = "assignment.update";
    /// <summary>Mời chọn tên để xem kết quả bài đã chấm. Chỉ gửi tới máy có <see cref="AgentCaps.Assignments3"/>. Args: <see cref="Classroom.ReturnOpenArgs"/>.</summary>
    public const string AssignmentReturnOpen = "assignment.return-open";
    /// <summary>Dừng nhận theo tên. Args: <see cref="Classroom.ReturnCloseArgs"/>.</summary>
    public const string AssignmentReturnClose = "assignment.return-close";
    /// <summary>Mở bài thi / bình chọn trên máy HS. Args: <see cref="Classroom.QuizStartArgs"/> (không có đáp án).</summary>
    public const string QuizStart = "quiz.start";
    /// <summary>Kết thúc: máy HS nộp ngay câu trả lời hiện có. Args: <see cref="Classroom.QuizStopArgs"/>.</summary>
    public const string QuizStop = "quiz.stop";
    /// <summary>Mở phòng chờ của một ca thi: máy HS hiện danh sách tên để chọn. Args: <see cref="Classroom.QuizLobbyArgs"/>.</summary>
    public const string QuizLobby = "quiz.lobby";
    /// <summary>Cộng thêm giờ cho bài thi đang làm. Args: <see cref="Classroom.QuizExtendArgs"/>.</summary>
    public const string QuizExtend = "quiz.extend";
    /// <summary>Tạm dừng / tiếp tục bài thi. Args: <see cref="Classroom.QuizPauseArgs"/>.</summary>
    public const string QuizPause = "quiz.pause";
    /// <summary>Mở bài giảng/game HTML (gói gửi trước qua blob). Args: <see cref="Classroom.LessonArgs"/>.</summary>
    public const string LessonOpen = "lesson.open";
    /// <summary>Đóng bài giảng trên máy HS. Args: <see cref="Classroom.LessonCloseArgs"/>.</summary>
    public const string LessonClose = "lesson.close";
    /// <summary>Dừng bộ cài đang chạy của lần chuyển đó. Args: <see cref="Admin.DeployCancelArgs"/>.</summary>
    public const string HelperDeployCancel = "helper.deploy.cancel";
    /// <summary>Bật/gia hạn/tắt bộ phát input quyền SYSTEM trong phiên HS. Args: <see cref="Admin.ElevatedInputArgs"/>.</summary>
    public const string HelperElevatedInput = "helper.input.elevate";

    /// <summary>Gửi tệp tới máy HS (C:\QLPM\Tệp từ giáo viên) (file đã gửi trước qua blob). Args: <see cref="Classroom.FilePushArgs"/>.</summary>
    public const string FilesPush = "files.push";
    /// <summary>Đóng mọi trình duyệt trong phiên của HS. Args: <see cref="Classroom.BrowserCloseArgs"/>.</summary>
    public const string BrowserClose = "app.browser.close";
    /// <summary>Gọi ngẫu nhiên: máy HS hiện thông báo "Giáo viên gọi bạn". Args: <see cref="Classroom.SpotlightArgs"/>.</summary>
    public const string Spotlight = "spotlight.show";
    /// <summary>Đọc cấu hình phần cứng và kiểm tra mạng của máy HS (chỉ đọc). Kết quả: <see cref="Admin.InventoryReport"/>.</summary>
    public const string AgentInventory = "agent.inventory";
    /// <summary>Wake-proxy: máy HS đang bật phát gói đánh thức trong mạng của nó. Args: <see cref="Net.AgentWakeArgs"/>.</summary>
    public const string AgentWake = "agent.wake";
    /// <summary>Helper đổi phòng trong student.json; máy sẽ vào phòng mới. Args: <see cref="Admin.RoomMoveArgs"/>.</summary>
    public const string HelperRoomMove = "helper.room.move";
    /// <summary>
    /// Đổi khóa GV, bước 1: ký bằng khóa hiện tại, giới thiệu khóa mới. Máy HS tin cả hai tới khi nhận lệnh đầu tiên
    /// ký bằng khóa mới. Args: <see cref="Admin.TrustRotateArgs"/>.
    /// </summary>
    public const string HelperTrustRotate = "helper.trust.rotate";

    public const string AllTargets = "*";

    public static bool IsHelperCommand(string type) => type.StartsWith("helper.", StringComparison.Ordinal);
}
