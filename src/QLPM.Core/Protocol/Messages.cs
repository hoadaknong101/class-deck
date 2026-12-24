using System.Text.Json;
using System.Text.Json.Serialization;
using QLPM.Core.Security;

namespace QLPM.Core.Protocol;

/// <summary>Thông điệp trên kênh TLS Console↔Agent. Trường "t" là kiểu.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "t")]
[JsonDerivedType(typeof(HelloMessage), "hello")]
[JsonDerivedType(typeof(WelcomeMessage), "welcome")]
[JsonDerivedType(typeof(HeartbeatMessage), "hb")]
[JsonDerivedType(typeof(CommandMessage), "cmd")]
[JsonDerivedType(typeof(CommandResultMessage), "result")]
[JsonDerivedType(typeof(ByeMessage), "bye")]
[JsonDerivedType(typeof(ThumbnailMessage), "thumb")]
[JsonDerivedType(typeof(HandMessage), "hand")]
[JsonDerivedType(typeof(InputMessage), "input")]
[JsonDerivedType(typeof(BlobChunkMessage), "blob")]
[JsonDerivedType(typeof(Classroom.SubmitMessage), "submit")]
[JsonDerivedType(typeof(Classroom.SubmitAckMessage), "submit-ack")]
[JsonDerivedType(typeof(Classroom.CollectReportMessage), "collect-report")]
[JsonDerivedType(typeof(Classroom.AssignmentNamesMessage), "assignment-names")]
[JsonDerivedType(typeof(Classroom.AssignmentResultMessage), "assignment-result")]
[JsonDerivedType(typeof(Classroom.AssignmentResultAckMessage), "assignment-result-ack")]
[JsonDerivedType(typeof(Classroom.ReturnPickMessage), "return-pick")]
[JsonDerivedType(typeof(Classroom.ReturnStateMessage), "return-state")]
[JsonDerivedType(typeof(Classroom.QuizAnswerMessage), "quiz-answer")]
[JsonDerivedType(typeof(Classroom.QuizAckMessage), "quiz-ack")]
[JsonDerivedType(typeof(Classroom.QuizJoinMessage), "quiz-join")]
[JsonDerivedType(typeof(Classroom.QuizLobbyMessage), "quiz-lobby")]
[JsonDerivedType(typeof(Classroom.QuizReviewMessage), "quiz-review")]
[JsonDerivedType(typeof(Classroom.LessonReportMessage), "lesson-report")]
[JsonDerivedType(typeof(MachineAuthMessage), "machine-auth")]
[JsonDerivedType(typeof(VideoFrameMessage), "vframe")]
[JsonDerivedType(typeof(PresentFeedbackMessage), "present-fb")]
[JsonDerivedType(typeof(Classroom.ExamEventMessage), "exam-event")]
public abstract record Message;

/// <summary>Agent → Console, thông điệp đầu tiên sau khi bắt tay TLS.</summary>
public sealed record HelloMessage(
    int ProtocolVersion,
    string RoomId,
    string MachineName,
    string UserName,
    string AgentVersion,
    string OsVersion,
    /// <summary>MAC các card mạng vật lý (để Wake-on-LAN khi máy tắt). Thêm từ M1, có thể null.</summary>
    IReadOnlyList<string>? MacAddresses = null,
    /// <summary>Mốc nhật ký GV lớn nhất máy này từng thấy (Helper lưu). Console đối chiếu để phát hiện nhật ký bị cắt/sửa.</summary>
    Audit.AuditAnchor? AuditWitness = null,
    /// <summary>Khả năng của Agent (<see cref="AgentCaps"/>), để Console chọn cách gửi. Agent cũ: null.</summary>
    IReadOnlyList<string>? Caps = null) : Message;

public static class AgentCaps
{
    /// <summary>Giải nén được H.264 (Media Foundation có bộ giải nén).</summary>
    public const string H264 = "h264";
    /// <summary>Nhận được luồng chiếu qua multicast UDP.</summary>
    public const string Multicast = "mcast";
    /// <summary>Thi đề đủ dạng: Đúng/Sai, trả lời ngắn, ảnh, công thức (bản 0.2). Máy chưa có thì phải cài lại bản Học sinh mới.</summary>
    public const string RichQuiz = "quiz2";
    /// <summary>Thi theo ca: phòng chờ chọn tên (quiz.lobby), cộng giờ (quiz.extend), tạm dừng (quiz.pause), mã đề, bài chữa (quiz-review). Máy chưa có thì phải cài lại bản Học sinh mới.</summary>
    public const string QuizLobby = "quiz3";
    /// <summary>Giao bài đợt B: hiểu assignment.update, báo lý do thu lỗi (collect-report), mỗi bài một thư mục riêng.</summary>
    public const string Assignments2 = "assign2";
    /// <summary>Giao bài đợt D: nhận điểm, nhận xét, file đã chữa và chọn tên để xem (assignment.return-open).</summary>
    public const string Assignments3 = "assign3";
}

/// <summary>
/// Khung H.264 (Annex B, base64) của luồng <see cref="Stream"/>: Console → Agent khi chiếu mà máy không nhận được
/// multicast. Khung khóa mang kèm SPS/PPS.
/// </summary>
public sealed record VideoFrameMessage(string Stream, long Seq, bool Key, int Width, int Height, string Data) : Message;

/// <summary>
/// Agent → Console trong buổi chiếu H.264: xin khung khóa (vừa mất gói, mới vào) và/hoặc xin chuyển sang nhận
/// unicast qua TLS (không nhận được multicast: switch chặn, khác VLAN…).
/// </summary>
public sealed record PresentFeedbackMessage(string Stream, bool KeyRequest = false, bool Unicast = false, long MulticastFrames = 0) : Message;

/// <summary>Console → Agent, chấp nhận phiên. <see cref="AuthNonce"/>: thách thức xác thực máy (Agent mới trả machine-auth).</summary>
public sealed record WelcomeMessage(int ProtocolVersion, string TeacherName, int HeartbeatSeconds, string? AuthNonce = null) : Message;

/// <summary>
/// Agent → Console, ngay sau welcome: chữ ký khóa máy trên thách thức (<see cref="MachineAuth"/>). Không có khóa
/// (Helper không chạy) thì chỉ có <see cref="Error"/>.
/// </summary>
public sealed record MachineAuthMessage(string? PublicKey, string? Signature, string? Error = null) : Message;

/// <summary>Hai chiều. Agent gửi kèm trạng thái Helper.</summary>
public sealed record HeartbeatMessage(long Seq, DateTimeOffset SentAt, string? HelperStatus = null) : Message;

/// <summary>Console → Agent: lệnh đã ký bằng khóa riêng GV.</summary>
public sealed record CommandMessage(SignedCommand Command) : Message;

/// <summary>Agent → Console: kết quả thực thi lệnh.</summary>
public sealed record CommandResultMessage(string CommandId, bool Ok, string? Error = null, JsonElement? Data = null) : Message;

/// <summary>Đóng phiên có lý do.</summary>
public sealed record ByeMessage(string Reason) : Message;

public static class HelperStatuses
{
    public const string Ok = "ok";
    public const string Unreachable = "unreachable";
}

/// <summary>
/// Agent → Console: ảnh màn hình thu nhỏ (JPEG, base64). <see cref="Jpeg"/> null khi không chụp được,
/// lý do ở <see cref="Unavailable"/> (ví dụ "locked": màn hình khóa / secure desktop).
/// </summary>
/// <remarks><see cref="Stream"/> null = ảnh thu nhỏ của lưới; khác null = khung hình của phiên điều khiển có id đó (M2).</remarks>
public sealed record ThumbnailMessage(long Seq, int Width, int Height, int Quality, string? Jpeg, string? Unavailable = null, string? Stream = null) : Message;

/// <summary>
/// Console → Agent: sự kiện chuột/bàn phím cho phiên điều khiển <see cref="Stream"/>. Không ký từng gói
/// (quá nhiều): phiên chỉ được mở bằng lệnh ký control.start, và gói input chỉ được nhận trên chính kết nối TLS
/// đã pin vân tay GV, với đúng id phiên đang mở.
/// </summary>
/// <summary>
/// Console → Agent: một đoạn file (base64) của lần chuyển <see cref="TransferId"/>, gửi nối tiếp trước lệnh ký
/// dùng tới file đó (helper.deploy). Nội dung không cần tin: Helper đối chiếu SHA-256 trong lệnh ký.
/// </summary>
public sealed record BlobChunkMessage(string TransferId, long Offset, long Total, string Data) : Message
{
    public const int ChunkBytes = 256 * 1024;
}

public sealed record InputMessage(string Stream, IReadOnlyList<InputEvent> Events) : Message
{
    public const int MaxEvents = 256;
}

/// <param name="Kind">Một trong <see cref="InputKinds"/>.</param>
/// <param name="X">move: 0..65535 trên toàn màn hình ảo (khớp vùng ảnh đã chụp).</param>
/// <param name="Button">btn: 0 trái, 1 phải, 2 giữa.</param>
/// <param name="Delta">wheel: bội số 120, dương = cuộn lên.</param>
/// <param name="Vk">key: mã phím ảo Windows (1..254).</param>
public sealed record InputEvent(string Kind, int X = 0, int Y = 0, int Button = 0, int Delta = 0, int Vk = 0, bool Down = false);

public static class InputKinds
{
    public const string Move = "move", Button = "btn", Wheel = "wheel", Key = "key";
}

/// <summary>Agent → Console: học sinh giơ tay (true) hoặc hạ tay (false).</summary>
public sealed record HandMessage(bool Raised) : Message;
