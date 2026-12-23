# Kế hoạch: Giao bài

**Đặc tả**: [spec.md](spec.md) · **Nghiên cứu**: [research.md](research.md) · **Ngày**: 2026-12-23

## 1. Tóm tắt

Đưa luật nghiệp vụ của giao và thu bài từ `MainWindow` xuống `QLPM.Core` để test được, rồi dựng một trang WPF mới thay cho hai trang cũ. Sau đó mới sửa máy HS.

## 2. Bối cảnh kỹ thuật

| | |
| --- | --- |
| Ngôn ngữ | C#, .NET 10, Nullable bật |
| Giao diện | WPF, WPF-UI, code-behind (dự án không dùng MVVM framework, giữ như vậy) |
| Lưu trữ | File JSON theo máy GV |
| Test | xUnit, `tests/QLPM.Tests` |
| Nền chạy | Windows. Biên dịch được trên Linux |
| Quy mô | 40 đến 50 máy một phòng, vài trăm bài mỗi năm học |
| Thư viện mới | Không |

## 3. Đối chiếu constitution

| Nguyên tắc | Đạt | Ghi chú |
| --- | --- | --- |
| I. Đặc tả trước | Có | Tài liệu này |
| II. Máy HS không đáng tin | Có | Lệnh mới đều ký. `collect-report` sau `IsAuthorized` và chỉ nhận mã lỗi trong danh sách |
| III. Tương thích | Có | Cờ `report`, mã `assign2`, trường tùy chọn |
| IV. Không mất dữ liệu | Có | Xóa bài giữ thư mục nộp, thu lại không ghi đè |
| V. Riêng tư | Có | Chỉ gửi tên và số thứ tự. Tên cả lớp vẫn hiện trên máy HS, như phần thi hiện nay |
| VI. Giao diện | Có | Thêm hai bút màu vào `TableTheme` |
| VII. Luật ở Core | Có | `AssignmentStatus`, `AssignmentDispatcher` |
| VIII. Báo đúng | Có | `quickstart.md` có phần phải thử trên phòng thật |

Không có vi phạm cần giải trình.

## 4. Kiến trúc

```mermaid
flowchart LR
    subgraph Console
        P[AssignmentsPage] --> H[IHost: MainWindow]
        P --> B
        H --> D
    end
    subgraph Core
        D[AssignmentDispatcher] --> B[AssignmentBook]
        D --> T[TeacherServer]
        T -- SubmissionHandler --> B
        S[AssignmentStatus] 
        P --> S
        R[ReportWorkbook] --> S
    end
    T <-- TLS --> A[AgentClient]
    A --> U[Cửa sổ học sinh]
```

| Thành phần | Trách nhiệm | Không làm |
| --- | --- | --- |
| `AssignmentBook` | Lưu, đọc, đổi trạng thái bài. An toàn đa luồng | Gửi mạng |
| `AssignmentStatus` | Hàm thuần: dòng, số liệu, chữ lỗi | Đọc đĩa |
| `AssignmentDispatcher` | Gửi file, lệnh giao, thu, cập nhật. Giới hạn 5 máy. Ghi kết quả vào sổ, ghi nhật ký | Hỏi người dùng |
| `AssignmentsPage` | Hiển thị, nhập liệu, hỏi xác nhận | Gọi `TeacherServer` |
| `MainWindow` | Cung cấp phòng, máy trực tuyến, máy đang chọn, lớp | Luật giao và thu |

**Chữ ký chính**

```csharp
// src/QLPM.Core/Teacher/AssignmentDispatcher.cs
public sealed class AssignmentDispatcher(AssignmentBook book, Func<TeacherServer?> server, AuditLog audit, ILogger log)
{
    public bool IsGiving { get; }
    public IReadOnlySet<string> SendingMachines(string assignmentId);   // bản sao
    public event Action<string>? Changed;                               // id bài, luồng bất kỳ
    public Task<(int Ok, int Total)> GiveAsync(string id, IReadOnlyList<string> machines, bool resend, CancellationToken ct = default);
    public Task CollectAsync(string id, IReadOnlyList<string> machines);
    public Task RemindAsync(string id, IReadOnlyList<string> machines, string text);
    public Task PushUpdateAsync(string id);                             // đợt B
}

// src/QLPM.Core/Classroom/AssignmentStatus.cs
public static class AssignmentStatus
{
    public static IReadOnlyList<AssignmentRow> Rows(AssignmentRecord record, DateTimeOffset now, IReadOnlySet<string>? sending = null);
    public static AssignmentCounts Count(IReadOnlyList<AssignmentRow> rows);
    public static string ErrorText(string? code, int maxSubmitMB);
}

// src/QLPM.Console/Features/Assignments/AssignmentsPage.xaml.cs
public interface IHost
{
    string? CurrentRoomId { get; }                       // null khi chưa mở phòng
    IReadOnlyList<string> OnlineMachines();
    IReadOnlyList<string> SelectedMachines();
    IReadOnlyList<SchoolClass> Classes();
    string DefaultClassName { get; }
    string DefaultTitle { get; }
    event Action? MachinesChanged;                       // luồng giao diện
}
```

`MainWindow` đã có `OnlineMachines`, `SelectedMachines`, `Classes` cho trang Thi. Dùng lại. `CurrentRoomId` phải trả `null` khi `_server` là null, không trả thẳng `_settings.RoomId`.

**Luồng**

- `AssignmentBook` và `AssignmentDispatcher` bắn sự kiện ở luồng bất kỳ. Trang nhận bằng `Dispatcher.BeginInvoke` và gộp các lần trong 200 ms thành một lần vẽ.
- Trang có `DispatcherTimer` 5 giây để cập nhật quá hạn và quá giờ thu. Dừng khi trang không hiện.
- Vẽ lại bảng thì cập nhật từng dòng theo tên máy (`ObservableCollection`), không gán lại `ItemsSource`, để giữ dòng đang chọn và vị trí cuộn.
- `GiveAsync` không ném lỗi mạng. Lỗi từng máy thành `Delivery = failed`.

**Vòng đời trang**

- Mở bằng `OpenPage("give", …)`, không dùng `ShowPageAsync` vì trang không đóng sau khi giao.
- `SelectPage` giữ đúng một thể hiện nên FR-007 có sẵn.
- `CloseRoomRecords` không đóng trang này. Trang nghe `MachinesChanged` để tính lại khi đổi phòng.
- Gỡ mọi đăng ký sự kiện trong `Closed`.

## 5. Ba đợt

| Đợt | Nội dung | Yêu cầu | Phải cài lại |
| --- | --- | --- | --- |
| **A** | Gom màn hình, trạng thái từng máy, giao tiếp, đóng, gia hạn, xóa | FR-001 đến FR-063 | Máy GV |
| **B** | Thư mục riêng, báo lỗi thu, trạng thái trên máy HS | FR-070 đến FR-077 | Máy GV và máy HS |
| **C** | Theo dõi theo học sinh | FR-080 đến FR-087 | Máy GV và máy HS |

Mỗi đợt là một PR chạy được. Gộp B và C vào một lần cài máy HS nếu Andy duyệt C trước khi B phát hành.

## 6. File thay đổi

| File | Đợt | Việc |
| --- | --- | --- |
| `src/QLPM.Core/Classroom/Assignments.cs` | A, B, C | Kiểu và `AssignmentBook` |
| `src/QLPM.Core/Classroom/AssignmentStatus.cs` | A, C | Mới |
| `src/QLPM.Core/Teacher/AssignmentDispatcher.cs` | A, B | Mới |
| `src/QLPM.Console/Features/Assignments/AssignmentsPage.xaml(.cs)` | A, B, C | Mới: khung, danh sách, chi tiết |
| `src/QLPM.Console/Features/Assignments/AssignmentComposer.xaml(.cs)` | A | Mới: form, `UserControl` |
| `src/QLPM.Console/Features/Assignments/SubmissionHistoryWindow.cs` | A | Mới: các lần nộp |
| `GiveAssignmentPage.*`, `SubmissionsPage.*` | A | **Xóa** |
| `src/QLPM.Console/Shell/MainWindow.xaml(.cs)` | A | Bỏ mục Bài nộp, gỡ luật giao thu, làm `IHost` |
| `src/QLPM.Console/Common/TableTheme.cs`, `App.xaml` | A | Hai bút màu |
| `src/Shared/FluentMessageBox.cs` | A | Hàm `Choose` ba nút |
| `src/QLPM.Reports/ReportWorkbook.cs` | A, C | Dùng `AssignmentStatus` |
| `src/QLPM.Core/Protocol/Messages.cs`, `Security/SignedCommand.cs` | B | Thông điệp, lệnh, mã khả năng |
| `src/QLPM.Core/Teacher/TeacherServer.cs` | B | Nhận `collect-report` |
| `src/QLPM.Core/Agent/AgentClient.Classroom.cs`, `AgentClient.cs` | B, C | Thư mục, thu, cập nhật |
| `src/QLPM.Agent/Assignments.cs`, `AgentTray.cs`, `Ui/*` | B, C | Giao diện HS |
| `tests/QLPM.Tests/AssignmentFlowTests.cs` | A, B, C | Mới |
| `tests/QLPM.Tests/EndToEndTests.cs` | A, B, C | Thêm test |
| `docs/protocol.md`, `README.md` | A, B, C | Cập nhật |
| `docs/ban-giao/QLPM-Huong-dan-cai-dat.docx` | A | Kiểm xem có nhắc màn hình Bài nộp không, có thì sửa |

## 7. Rủi ro

| Rủi ro | Khả năng | Giảm bằng |
| --- | --- | --- |
| Gỡ code trong `MainWindow` làm hỏng chức năng khác dùng chung | Vừa | T015 chỉ chuyển, chưa đổi hành vi, chạy test rồi mới làm tiếp |
| Trường chỉ cập nhật Console rồi quên máy HS, P2 còn nguyên | Cao | Trang hiện cảnh báo khi có máy thiếu `assign2` (làm ở đợt B) |
| Hai phiên AI sửa cùng `MainWindow.xaml.cs` | Vừa | Làm đợt A trong một nhánh, gộp `main` trước khi mở PR |
| Bài 200 MB qua Wi-Fi quá 5 phút, hiện "quá giờ" dù đang gửi | Vừa | Bài về sau vẫn được nhận và dòng tự đổi. Hạn nhận khi đã đóng là 10 phút |
| Đường dẫn quá dài khi tên lớp, tên bài, tên HS đều dài | Thấp | Mỗi phần bị cắt 60 ký tự. Lỗi thì trả `io-error`, không mất bài trên máy HS |

## 8. Quay lui

- Đợt A: cài lại Console 0.2.0. JSON mới vẫn đọc được vì `Machines` và `Submissions` giữ nguyên, trạng thái đóng và nhận bị bỏ qua. Console cũ lưu lại bài thì mất các trường mới.
- Đợt B, C: cài lại Agent 0.2.0. Bài đã nhận nằm ở thư mục có id vẫn nộp được vì đường dẫn lưu trong file trạng thái.
