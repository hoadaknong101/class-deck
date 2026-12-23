# Hợp đồng giao thức: Giao bài

Bổ sung cho mục 11 của `docs/protocol.md`. Khi làm xong đợt nào thì chép phần của đợt đó sang `docs/protocol.md`.

**Đợt A không đổi giao thức.** Chỉ dùng lại `assignment.give`, `assignment.collect`, `msg.show`, `submit`, `submit-ack`.

## 1. Giao và giao tiếp (A)

Với mỗi máy: các gói `blob`, mỗi file một `transferId` riêng, rồi lệnh ký `assignment.give` với hạn chờ 60 giây. Giao tiếp gửi đúng `id` của bài cũ và `due` hiện hành.

Agent 0.2.0 nhận lại một `id` đã có thì chép thêm file "(2)". Vì vậy Console KHÔNG ĐƯỢC gửi lại máy đang ở `delivered`.

## 2. Mã khả năng mới (B)

`AgentCaps.Assignments2 = "assign2"`, Agent báo trong `hello.caps`. Có mã này nghĩa là Agent hiểu mục 3, 4 và 6.

Danh sách `caps` bị cắt ở 16 mục (`TeacherServer.cs`, hàm `Snapshot`). Hiện có 4.

## 3. Lệnh `assignment.update` (B)

```csharp
public sealed record AssignmentUpdateArgs(string Id, DateTimeOffset? Due, bool Closed);
```

- Chỉ gửi tới máy có `assign2`, đang trực tuyến, đã nhận bài.
- `Due` là hạn mới đầy đủ, `null` là không hạn. Gửi lại nhiều lần cho kết quả như nhau.
- Agent: không có bài thì trả `unknown-assignment`. Có thì cập nhật, lưu, bắn sự kiện `AssignmentUpdated`.
- Đây chỉ để hiển thị. Máy GV luôn là nơi quyết có nhận bài hay không.

## 4. Thu bài (B)

`CollectArgs(string AssignmentId, bool Report = false)`. Console mới luôn đặt `Report = true`.

Thông điệp mới, Agent → Console, không ký, kiểu `"collect-report"`:

```csharp
public sealed record CollectReportMessage(string AssignmentId, string Error) : Message;
```

- Agent chỉ gửi khi lệnh thu có `Report = true` **và** không gửi được bài. Mỗi lệnh thu cho đúng một trong hai: một gói `submit` tới được Console, hoặc một `collect-report`. Mất kết nối giữa chừng thì không có gì, và hạn 5 phút của FR-042 lo phần đó.
- Console từ chối `submit` thì Console đã biết lỗi, Agent không gửi thêm `collect-report`. Console tự ghi mã lỗi đó vào dòng của máy.
- Console: thêm vào danh sách kiểm `IsAuthorized` của `ReceiveLoopAsync`. `Error` không nằm trong bảng mục 7 thì ghi `io-error`. Bỏ qua nếu không có yêu cầu thu đang chờ của máy đó.
- `SubmitMessage` thêm ở cuối `int Skipped = 0`, `int? WorkFiles = null`. Console kẹp `Skipped` và `WorkFiles` về khoảng 0 đến 100000.

**Đếm `WorkFiles`:** số file trong thư mục bài (bỏ file tạm Office) mà không trùng SHA-256 với file nào GV giao. Thư mục không có file nào thì báo `empty-folder`, không gửi zip.

## 5. Từ chối vì đã đóng (A)

`AssignmentBook.Accept` trả `assignment-closed`. `SubmissionHandler` trong Console đổi mã này thành `unknown-assignment` nếu máy chưa có `assign2`, vì Agent 0.2.0 dịch mã đó thành "giáo viên không còn nhận bài này". Nếu không đổi, HS thấy mã tiếng Anh.

Từ đợt B, `SubmitErrors.Text` có thêm `assignment-closed` cùng câu trên.

## 6. Danh sách lớp (C)

`AssignmentArgs` thêm ở cuối: `string? ClassName = null`, `List<RosterName>? Roster = null`.

```csharp
public sealed record RosterName(int No, string Name);
```

- Tối đa 200 mục, tên 1 đến 80 ký tự, `No` từ 1 đến 200 và không trùng. Sai thì `bad-roster`. Tên dài hơn 80 thì Console cắt trước khi gửi.
- Không gửi mã HS, ngày sinh, `StudentId`.
- `SubmitMessage` thêm ở cuối `int? StudentNo = null`.
- Console khớp HS theo thứ tự: `StudentNo` có trong danh sách và tên khớp `QuizNames.Same`; rồi tên khớp đúng một HS. Không được thì để `StudentNo = null`.
- Bài tự nộp không khớp vào nhóm "Ngoài danh sách". Bài GV thu không khớp vào nhóm "Chưa rõ học sinh".

## 7. Mã lỗi

| Mã | Từ đâu | Chữ cho GV |
| --- | --- | --- |
| `offline` | Console | máy không kết nối |
| `not-approved` | Console | máy chưa được duyệt |
| `send-failed` | Console | mất kết nối khi gửi |
| `timeout` | Console | máy không trả lời |
| `file-incomplete`, `hash-mismatch` | Agent | file bị lỗi khi gửi |
| `not-yet-valid`, `expired` | Agent | đồng hồ máy học sinh sai giờ |
| `unknown-assignment` | Agent | máy không còn giữ bài này |
| `handler-error`, `io-error` | Agent | máy học sinh không đọc hoặc ghi được file |
| `too-large` | Agent | thư mục bài vượt `<N>` MB |
| `empty-folder` | Agent, mới | chưa có file nào trong thư mục bài |
| `no-folder` | Agent, mới | không còn thư mục bài |
| `unknown-command` | Agent | máy học sinh cần cài bản mới |
| mã khác | | lỗi không rõ (`<mã>`) |

Bảng này nằm trong `AssignmentStatus.ErrorText(code, maxSubmitMB)` ở Core.

## 8. Tương thích

| Console | Agent | Kết quả |
| --- | --- | --- |
| Mới (A) | 0.2.0 | Mọi luồng US-1 đến US-4 chạy. Lỗi thu chỉ biết qua hạn 5 phút |
| Mới (B) | 0.2.0 | Như trên. Không gửi `assignment.update`. `Report` bị bỏ qua |
| 0.2.0 | Mới (B) | Không gửi `collect-report` vì không có cờ. Trường thêm trong `submit` bị bỏ qua |
| Mới (C) | 0.2.0 hoặc B | `roster` bị bỏ qua. HS gõ tên, Console khớp theo tên |
| Mới (C) | Mới (C) | Đủ |

## 9. Nhật ký hoạt động

| Sự kiện | Dữ liệu | Đợt |
| --- | --- | --- |
| `assignment.give` | có sẵn, thêm `resend: true` khi giao tiếp | A |
| `assignment.collect` | có sẵn | A |
| `assignment.submit` | có sẵn | |
| `assignment.close`, `assignment.reopen` | `id`, `title` | A |
| `assignment.due` | `id`, `due` | A |
| `assignment.remind` | `id`, `machines` | A |
| `assignment.delete` | `id`, `title`, số lần nộp | A |
| `assignment.assign-student` | `id`, `submission`, `studentNo` | C |
