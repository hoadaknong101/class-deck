# Kế hoạch: Giao bài

**Đặc tả**: [spec.md](spec.md) · **Nghiên cứu**: [research.md](research.md) · **Ngày**: 2026-12-23

## 1. Tóm tắt

Đưa luật nghiệp vụ của giao và thu bài từ `MainWindow` xuống `QLPM.Core` để test được, rồi dựng một trang WPF mới thay cho hai trang cũ. Sau đó mới sửa máy HS, rồi thêm chấm và trả bài. Bản nháp và kho bài mẫu tách riêng vì chỉ cần Console.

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
| II. Máy HS không đáng tin | Có | Lệnh mới đều ký. `collect-report`, `assignment-names`, `return-pick`, `assignment-result-ack` nằm sau `IsAuthorized` và được kiểm. Kết quả chấm không ký, lý do ở `research.md` Q10 |
| III. Tương thích | Có | Cờ `report`, `ReportNames`, mã `assign2`, `assign3`, trường tùy chọn |
| IV. Không mất dữ liệu | Có | Xóa bài giữ thư mục nộp, thu lại không ghi đè |
| V. Riêng tư | Có, còn một điểm hở | Chỉ gửi tên và số thứ tự. Điểm không ghi đĩa máy HS, không vào kho bài mẫu, nhận xét không vào nhật ký. Điểm hở: chọn tên không phải đăng nhập (G8, Andy đã chọn cách này) |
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
| `ReturnDispatcher` (D) | Trả thẳng, phiên nhận theo tên, chờ ack | Quyết định ai đủ điều kiện (nằm ở hàm thuần `ReturnTargets`) |
| `AssignmentDraftStore`, `AssignmentTemplateLibrary` (E) | Đọc, ghi nháp và bài mẫu | Biết tới giao diện |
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
    public Task NotifyDueAsync(string roomId, IReadOnlyList<string> machines);  // gọi mỗi 2 giây
    public Task PushUpdateAsync(string id);                             // đợt B
}

// src/QLPM.Core/Classroom/AssignmentStatus.cs
public static class AssignmentStatus
{
    public static IReadOnlyList<AssignmentRow> Rows(AssignmentRecord record, DateTimeOffset now, IReadOnlySet<string>? sending = null);
    public static AssignmentCounts Count(IReadOnlyList<AssignmentRow> rows);
    public static string ErrorText(string? code, int maxSubmitMB);
    public static string LateText(TimeSpan late);
    public static bool NeedsSubmission(AssignmentRecord record, string machine);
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
- Trang có `DispatcherTimer` 5 giây để cập nhật quá hạn và quá giờ thu. Dừng khi trang không hiện. Hẹn giờ 2 giây cho báo hết giờ là cái khác, nằm ở `MainWindow` và chạy khi phòng đang mở.
- Vẽ lại bảng thì cập nhật từng dòng theo tên máy (`ObservableCollection`), không gán lại `ItemsSource`, để giữ dòng đang chọn và vị trí cuộn.
- `GiveAsync` không ném lỗi mạng. Lỗi từng máy thành `Delivery = failed`.

**Vòng đời trang**

- Mở bằng `OpenPage("give", …)`, không dùng `ShowPageAsync` vì trang không đóng sau khi giao.
- `SelectPage` giữ đúng một thể hiện nên FR-007 có sẵn.
- `CloseRoomRecords` không đóng trang này. Trang nghe `MachinesChanged` để tính lại khi đổi phòng.
- Gỡ mọi đăng ký sự kiện trong `Closed`.

## 5. Năm đợt

| Đợt | Nội dung | Yêu cầu | Phải cài lại |
| --- | --- | --- | --- |
| **A** | Gom màn hình, trạng thái từng máy, giao tiếp, đóng, gia hạn, xóa, số phút nộp muộn theo máy, báo hết giờ | FR-001 đến FR-063 | Máy GV |
| **B** | Thư mục riêng, báo lỗi thu, trạng thái trên máy HS | FR-070 đến FR-077 | Máy GV và máy HS |
| **C** | Theo dõi theo học sinh, một hoặc hai em một máy, nộp muộn từng em | FR-080 đến FR-092 | Máy GV và máy HS |
| **D** | Chấm điểm, nhận xét, trả bài | FR-100 đến FR-118 | Máy GV và máy HS |
| **E** | Bản nháp, kho bài mẫu | FR-120 đến FR-136 | Máy GV |

Mỗi đợt là một PR chạy được. D cần C. E chỉ cần A, nên làm được bất cứ lúc nào sau A.

Thứ tự đề nghị: A, cho GV dùng thử, rồi B, C, D. E chen vào lúc nào thuận tiện. Mỗi lần cài lại máy HS tốn công cả phòng, nên phát hành B và C trong một lần cài nếu được.

Nếu B và C phát hành riêng: `assign2` chỉ báo khả năng của B. Phần của C dùng trường tùy chọn và cờ `ReportNames` nên không cần mã riêng.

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
| `src/QLPM.Reports/GradeExcel.cs` | D | Mới: bảng điểm |
| `src/QLPM.Core/Teacher/ReturnDispatcher.cs` | D | Mới |
| `src/QLPM.Core/Classroom/AssignmentGrades.cs` | D | Mới: kiểu chấm, `ReturnTargets`, `ReturnSession` |
| `src/QLPM.Console/Features/Assignments/GradePanel.xaml(.cs)` | D | Mới: khung chấm |
| `src/QLPM.Agent/Ui/ResultWindow.xaml(.cs)`, `ReturnPickWindow.xaml(.cs)` | D | Mới |
| `src/QLPM.Core/Classroom/AssignmentDrafts.cs`, `AssignmentTemplates.cs` | E | Mới |
| `src/QLPM.Console/Features/Assignments/TemplatesPanel.xaml(.cs)` | E | Mới: kho bài mẫu |
| `src/QLPM.Core/Protocol/Messages.cs`, `Security/SignedCommand.cs` | B, C, D | Thông điệp, lệnh, mã khả năng |
| `src/QLPM.Core/Teacher/TeacherServer.cs` | B, C, D | Nhận `collect-report`, `assignment-names`, `return-pick`, `assignment-result-ack` |
| `src/QLPM.Core/Agent/AgentClient.Classroom.cs`, `AgentClient.cs` | B, C | Thư mục, thu, cập nhật |
| `src/QLPM.Agent/Assignments.cs`, `AgentTray.cs`, `Ui/*` | B, C | Giao diện HS |
| `tests/QLPM.Tests/AssignmentFlowTests.cs` | A, B, C | Mới |
| `tests/QLPM.Tests/AssignmentGradeTests.cs` | D | Mới |
| `tests/QLPM.Tests/AssignmentTemplateTests.cs` | E | Mới |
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
| Trả nhầm điểm cho lớp sau | Vừa | Giới hạn 60 phút, hộp xác nhận, máy HS hiện tên trước điểm |
| GV chấm trên Console cũ sau khi quay lui, mất điểm | Thấp | Ghi ở mục 8, xuất bảng điểm trước khi quay lui |
| Kho bài mẫu phình to | Vừa | Hiện dung lượng, giới hạn như bài thường |
| Làm D trước khi biết GV chấm thế nào | Vừa | Hỏi 2 đến 3 GV sau đợt A |

## 8. Quay lui

- Đợt A: cài lại Console 0.2.0. JSON mới vẫn đọc được vì `Machines` và `Submissions` giữ nguyên, trạng thái đóng và nhận bị bỏ qua. Console cũ lưu lại bài thì mất các trường mới.
- Đợt B, C: cài lại Agent 0.2.0. Bài đã nhận nằm ở thư mục có id vẫn nộp được vì đường dẫn lưu trong file trạng thái.
- Đợt D: Console cũ hơn đọc được bài nhưng lưu lại thì mất điểm. Xuất bảng điểm trước khi quay lui.
- Đợt E: Console cũ không thấy bản nháp và bài mẫu, file vẫn còn nguyên trên đĩa.
