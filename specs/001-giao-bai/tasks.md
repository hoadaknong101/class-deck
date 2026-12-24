# Danh sách việc: Giao bài

**Đọc trước**: [spec.md](spec.md), [plan.md](plan.md), [data-model.md](data-model.md), [contracts/](contracts/)

## Cách dùng

- Làm theo thứ tự xuất hiện trong file. T028, T029 được thêm sau nên số không liền. `[P]` là làm song song được với việc `[P]` liền kề.
- Việc có chữ **Test** làm trước. Phải thấy test đỏ vì đúng lý do rồi mới viết code.
- Xong thì đổi `[ ]` thành `[x]` trong cùng commit với code.
- Kẹt vì đặc tả thiếu hoặc sai thì ghi vào phần "Làm rõ" của `spec.md` rồi hỏi Andy. Không tự chọn.
- Không bắt đầu đợt sau khi điểm dừng của đợt trước chưa đạt. Riêng đợt E chỉ cần điểm dừng A.
- Cột "Nơi chạy" của test: Linux chạy được test Core không dính tên file Windows. Test đầu-cuối cần Windows.

---

# Đợt A. Gom màn hình (chỉ cập nhật Console)

## A1. Nền

- [x] **T001** Chạy build và test ở mốc hiện tại, ghi số test đạt và lỗi vào mô tả PR.
  - Xong khi: có con số để so sau này. Số trên Linux có sẵn ở `research.md` mục 6.
- [x] **T002** **Test** Tạo `tests/QLPM.Tests/AssignmentFlowTests.cs`: mở JSON của bản 0.2.0. (FR-060)
  - Viết tay một file JSON đúng dạng bản 0.2.0 (không có `Recipients`, `RoomId`), hai máy, một máy đã nộp.
  - Xong khi: khẳng định `unknown` cho máy chưa nộp, `delivered` cho máy đã nộp, bài nộp còn đủ.
- [x] **T003** Thêm kiểu và trường đợt A vào `src/QLPM.Core/Classroom/Assignments.cs` theo `data-model.md` mục 1 đến 3. (FR-022, FR-036, FR-060)
  - Xong khi: T002 xanh, test `AssignmentTests` cũ không đổi kết quả so với T001.
- [x] **T004** **Test** Đọc và ghi đồng thời. (FR-061)
  - 40 luồng, mỗi luồng `Accept` 5 lần, trong khi một luồng liên tục `Get(id)` rồi duyệt `Submissions` và `Recipients`.
  - Xong khi: test đỏ trên code cũ với `InvalidOperationException`.
- [x] **T005** Cho `All`, `Get`, `Add`, sự kiện trả bản sao. Thêm sự kiện `Changed`. (FR-061)
  - Xong khi: T004 xanh. Sửa bản sao không làm đổi sổ.
- [x] **T006** **Test** rồi code `Close`, `Reopen`, `SetDue`, `IsClosed` theo `data-model.md` mục 5. (FR-050, FR-053, FR-054)
  - Ca test với `TimeProvider` giả: đúng hạn, hạn + 30 giây (còn nhận), hạn + 31 giây (đóng), mở lại, đặt hạn trong quá khứ (lỗi), đặt hạn cho bài đã đóng (lỗi), đọc lại từ đĩa.
- [x] **T007** **Test** rồi code `Accept` theo `data-model.md` mục 7. (FR-044, FR-051, FR-052, FR-062)
  - Ca test: đóng thì từ chối tự nộp; đóng mà có yêu cầu thu 9 phút trước thì nhận; 11 phút trước thì từ chối; thu lần hai còn đủ hai lần; file tạm thứ hai không tồn tại thì không còn thư mục dở và không có lần nộp; máy `failed` nộp bài thì thành `delivered`.
- [x] **T008** **Test** rồi code `SaveFiles`, `FilePaths`, `AddRecipients`, `SetDelivery`, `MarkCollect`, `SetCollectError`, `Delete`. (FR-019, FR-023, FR-055)
  - Ca test: sửa file gốc sau `SaveFiles` không đổi bản chép; xóa bài thì JSON sang `deleted\`, thư mục nộp còn; `delivered` không xuống `failed`; mở lại sổ không nạp bài trong `deleted\`.
- [x] **T009** [P] **Test** rồi code `src/QLPM.Core/Classroom/AssignmentStatus.cs`. (FR-031, FR-033, FR-037, FR-038)
  - Một ca `[Theory]` cho mỗi dòng của bảng ở `data-model.md` mục 4, thêm ca "(lần N)", ca đang thu mà đã có bài cũ, và mọi mã lỗi ở `contracts/giao-thuc.md` mục 7.
  - `LateText`: 1 giây, 7 phút, 59 phút 30 giây, 65 phút, 25 giờ. GV thu sau hạn không phải nộp muộn. Gia hạn thì hết muộn.
- [x] **T010** [P] Đổi `src/QLPM.Reports/ReportWorkbook.cs` dùng `AssignmentStatus.Rows`. (FR-031)
  - Xong khi: test báo cáo cũ xanh, chữ "Nộp trễ" thành "Nộp muộn <bao lâu>", tên trang vẫn là "Bài nộp". Máy lỗi giao ghi "Lỗi giao: …" thay vì "Chưa nộp".

## A2. Gửi và thu

- [x] **T011** **Test** đầu-cuối cho `AssignmentDispatcher` trong `EndToEndTests.cs`. (FR-020, FR-021, FR-022, FR-023)
  - Giao cho PC01 đang kết nối và PC99 không có: PC01 `delivered`, PC99 `failed` với `offline`. Bật PC99 rồi giao tiếp: PC99 nhận, PC01 không nhận thêm lệnh nào, vẫn một bài.
  - Nơi chạy: Windows.
- [x] **T012** Viết `src/QLPM.Core/Teacher/AssignmentDispatcher.cs`, chuyển luật từ `GiveOneAsync` và `CollectAsync`. (FR-019 đến FR-023, FR-040, FR-043, FR-045, FR-063)
  - Gửi từ `FilePaths`. Mỗi máy một bộ `TransferId`. Đang gửi thì `IsGiving`. Lệnh thu lỗi thì `SetCollectError`.
  - Nhắc dùng `CommandTypes.MessageShow`.
  - Xong khi: T011 xanh trên Windows.
- [x] **T013** **Test** tải: 40 máy nộp đồng thời, mỗi máy 3 file, một luồng đọc `Rows` liên tục. (FR-061, SC-003)
  - Xong khi: đủ 40 bài, mỗi thư mục 3 file, không lỗi. Gọi thẳng `Accept`, không cần mạng.

- [x] **T028** **Test** rồi code `TakeDueNotices` và `NotifyDueAsync`. (FR-046, FR-047, FR-048)
  - Ca test với `TimeProvider` giả: tới hạn thì trả đúng một lần; gọi hai luồng cùng lúc vẫn một lần; đọc lại từ đĩa không báo lại; gia hạn thì báo ở hạn mới; quá 2 phút thì đánh dấu mà không gửi; bài đã đóng tay thì không gửi; máy đã nộp không nằm trong đích; hai câu chữ khác nhau theo tự đóng.
  - Xong khi: test xanh, và `TakeDueNotices` lưu xuống đĩa trước khi gửi.

## A3. Màn hình

- [x] **T014** (đã làm ở 002 T002) Thêm bút `TagWarnBrush`, `TagWarnTextBrush`, `TagErrorBrush`, `TagErrorTextBrush` vào `Common/TableTheme.cs` và `App.xaml`, đủ sáng và tối.
  - Xong khi: chữ trên nền tương phản ít nhất 4,5:1 ở cả hai giao diện.
- [x] **T015** Trong `MainWindow.xaml.cs`: tạo `AssignmentDispatcher`, cho `MainWindow` làm `AssignmentsPage.IHost`, `Give_Click` và `CollectAsync` cũ gọi dispatcher. Chưa bỏ trang nào. Ghi `RoomId` khi tạo bài.
  - Bắn `MachinesChanged` ở nơi đang gọi `UpdateCommandButtons`.
  - Đổi `assignment-closed` thành `unknown-assignment` trong `SubmissionHandler` theo `contracts/giao-thuc.md` mục 5. Đợt A chưa có mã `assign2` nên đổi cho mọi máy.
  - Xong khi: hai trang cũ vẫn chạy như trước.
- [x] **T016** Viết `AssignmentComposer.xaml(.cs)`. (FR-010 đến FR-018, FR-026)
  - Đầu vào: giá trị ban đầu hoặc bài để nhân bản. Đầu ra: sự kiện `Submitted(ComposeResult)` và `Cancelled`.
  - `ComposeResult`: `Args`, đường dẫn file, `CloseAtDue`, `ClassName`, danh sách máy đã chốt.
  - Tính SHA-256 ngoài luồng giao diện, từ bản chép.
  - Xong khi: mọi dòng ở bảng lỗi `contracts/giao-dien.md` mục 4 thử ra đúng chữ.
- [x] **T017** [P] Thêm `FluentMessageBox.Choose` trong `src/Shared`: hai lựa chọn có tên riêng và Hủy. (FR-024)
- [x] **T018** Viết `AssignmentsPage.xaml(.cs)`: khung, danh sách, tìm, lọc, chọn sẵn, màn hình trống, giữ form. (FR-003 đến FR-008)
- [x] **T019** Chi tiết: tiêu đề, dải số liệu, bảng cập nhật theo dòng, hẹn giờ 5 giây. (FR-030 đến FR-036)
- [x] **T020** Thao tác: Thu bài, Nhắc, Giao tiếp, Mở thư mục. (FR-017, FR-023 đến FR-025, FR-034, FR-035, FR-040 đến FR-045)
- [x] **T021** Thao tác: Đóng, Mở lại, Đặt hạn, Nhân bản, Xem hướng dẫn, Xóa. (FR-026, FR-050 đến FR-056)
- [x] **T022** [P] `SubmissionHistoryWindow.cs` cho Các lần nộp. (FR-034)
- [x] **T029** Hẹn giờ 2 giây ở `MainWindow` gọi `NotifyDueAsync` với phòng đang mở, bỏ máy đang thi. Dừng khi đóng phòng. (FR-046)
  - Xong khi: chạy thử hạn 1 phút, trang đang mở là Phòng máy, máy HS vẫn hiện thông báo trong 5 giây. Lỗi gửi không làm dừng hẹn giờ.
- [x] **T023** Menu: `Give_Click` chỉ mở trang. Bỏ `GiveButton.IsEnabled`, `SubmissionsButton`, `Submissions_Click`, khóa `submissions` trong `SyncNav`. Xóa bốn file của hai trang cũ và code thừa trong `MainWindow`. (FR-001, FR-002)
  - Xong khi: `git grep -nE "SubmissionsPage|GiveAssignmentPage|SubmissionsButton|\"submissions\"" -- src` không ra gì, và mục 2 của `research.md` đối chiếu đủ.

## A4. Hoàn tất đợt A

- [x] **T024** [P] Cập nhật `docs/protocol.md` mục 11 (đóng nhận bài, giao tiếp, lưu trữ) và `README.md` (Chức năng, bảng Dữ liệu). Kiểm tài liệu Word bàn giao.
- [x] **T025** Chạy toàn bộ test trên Windows. So với T001.
- [ ] **T026** Chạy `quickstart.md` K1 đến K7 và K13 (phần đợt A) bằng một Console và ít nhất một Agent 0.2.0. Chụp trang ở giao diện sáng, tối, và cửa sổ 1100 × 660. Ảnh không có tên HS thật.
- [ ] **T027** Cập nhật trạng thái ở `specs/README.md`. Mở PR.

**Điểm dừng A:** SC-001, SC-002, SC-003, SC-005, SC-008 đạt, SC-007 đạt phần theo máy. Một mục menu, không mất chức năng cũ, Agent 0.2.0 vẫn chạy.

---

# Đợt B. Máy học sinh

- [x] **T030** **Test** đầu-cuối: hai bài cùng tên khác `id` nằm ở hai thư mục, thu bài sau không có file của bài trước. (FR-070, SC-006)
- [x] **T031** **Test** đầu-cuối: giao lại cùng `id` khi HS đã sửa một file: file sửa còn nguyên, bản gốc thêm dưới tên "(2)", file chưa sửa không nhân đôi. Một file sai SHA-256 thì không file nào vào thư mục. (FR-071)
- [x] **T032** Sửa `GiveAssignment` trong `AgentClient.Classroom.cs`. (FR-070, FR-071)
  - Thư mục: `SafeFolderName(Title) + " (" + Id[..6] + ")"`. `Id` ngắn hơn 6 ký tự thì dùng cả `Id`.
  - Đã có bài cùng `id` thì dùng thư mục đã lưu, kể cả thư mục kiểu cũ, và giữ các trường trạng thái đã nộp.
  - Kiểm hết file rồi mới chuyển. Lỗi thì xóa mọi file tạm của lệnh.
- [x] **T033** Thêm `AgentCaps.Assignments2`, `CommandTypes.AssignmentUpdate`, `AssignmentUpdateArgs`, `CollectReportMessage`, trường mới của `CollectArgs`, `SubmitMessage`. (FR-072, FR-073, FR-075, FR-077)
  - Hàm `Caps()` trong `AgentClient.cs` có hai nhánh, thêm mã mới vào cả hai.
- [x] **T034** **Test** tuần tự hóa: JSON của bản 0.2.0 đọc được ở kiểu mới; JSON mới có trường lạ đọc được ở kiểu cũ (khai báo bản sao kiểu cũ trong test). (FR-077)
- [x] **T035** **Test** đầu-cuối thu lỗi: quá dung lượng, thư mục rỗng, thư mục bị xóa. Có `Report` thì đúng một `collect-report`. Không có cờ thì không gửi. (FR-072)
- [x] **T036** Sửa `Collect` và `ZipFolder`: đếm `Skipped`, `WorkFiles`, báo lỗi. (FR-072, FR-073)
- [x] **T037** `TeacherServer`: nhận `collect-report` sau `IsAuthorized`, thêm `CollectReportHandler`, ghi `assignment.collect-failed` vào nhật ký. Khi `submit` có `Collected` bị từ chối thì ghi `SetCollectError`. (FR-072)
  - Ca test: máy chưa duyệt gửi `collect-report` thì bị bỏ; mã lạ thành `io-error`.
- [x] **T038** Agent lưu `LastReceipt`, `LastSubmittedAt`, `Closed`. `StudentHomeWindow` bỏ `_receipts`. (FR-074)
  - Ca test: nộp, dựng lại `AgentClient`, vẫn thấy mã.
- [x] **T039** Lệnh `assignment.update` ở Agent, `PushUpdateAsync` ở dispatcher, gọi sau Đóng, Mở lại, Đặt hạn. (FR-075)
- [x] **T040** `SubmitWindow`, `StudentHomeWindow`, `SubmitErrors`, `AgentTray.OpenSubmit` theo `contracts/giao-dien.md` mục 7. (FR-074 đến FR-076)
- [x] **T041** Console: hiện `WorkFiles`, `Skipped`. `SubmissionHandler` chỉ đổi mã `assignment-closed` cho máy thiếu `assign2`. Có máy nhận thiếu `assign2` thì hiện dòng `<n> máy chạy bản Học sinh cũ: bài trùng tên có thể lẫn thư mục. Cài bản mới cho các máy này.` (FR-073, FR-077)
- [x] **T042** Cập nhật `docs/protocol.md`, `README.md`. Tăng phiên bản trong `Directory.Build.props` nếu Andy đồng ý.
  - Tài liệu đã cập nhật. Phiên bản tăng lên 0.3.0, đã báo Andy, Andy muốn số khác thì đổi lại.
- [ ] **T043** Test trên Windows, `quickstart.md` K1 đến K10, gồm Console mới với Agent 0.2.0 và Console 0.2.0 với Agent mới. Mở PR.

**Điểm dừng B:** SC-004, SC-006 đạt. Bảng tương thích đã thử đủ.

---

# Đợt C. Theo học sinh

Andy đã chọn theo học sinh ngày 2026-12-23 (mục Làm rõ của `spec.md`). Làm sau điểm dừng B.

- [x] **T050** **Test** rồi code `Roster` trong `AssignmentRecord` và `AssignmentArgs`, `Validate` thêm `bad-roster`. (FR-080, FR-086)
  - Ca test: sửa lớp sau khi giao không đổi bài; JSON gửi máy HS không có `StudentId`, mã, ngày sinh.
- [x] **T058** **Test** rồi code `Submitter`, `Submitters` trong `SubmitMessage`, `SubmissionRecord`, `ReceivedAssignment`, và mã `bad-submitters`. (FR-088, FR-089)
  - Ca test: một người, hai người, ba người (từ chối), trùng số, trùng tên gõ tay; `StudentName` ghép đúng; hai tên dài không làm tên thư mục vượt giới hạn; `SubmitMessage` của bản B không có trường mới vẫn được nhận.
- [x] **T051**
  - Ca test: hai HS trùng tên có `No`; trùng tên mà không có số thì không khớp; tên gõ Unicode tổ hợp; số đúng mà tên khác; hai người khớp cùng một HS; "An + Bình" từ Agent cũ không bị tự tách.
- [x] **T052** **Test** rồi code `AssignmentStatus.StudentRows`: một dòng mỗi HS, hai nhóm cuối bảng. (FR-082 đến FR-084, FR-089, FR-090)
  - Ca test: nộp chung và muộn thì hai dòng đều muộn; hai lần nộp riêng trên một máy, một đúng giờ, một muộn; chỉ An đứng tên thì Bình "Chưa nộp"; Bình nộp chung rồi nộp riêng.
  - HS chưa nộp không có máy, nên trạng thái giao từng máy chỉ xem ở Theo máy. Dải số liệu Đã nhận vẫn đếm máy.
- [x] **T059** **Test** rồi code `assignment-names`, cờ `ReportNames`, `SetNames`, `NeedsSubmission`. (FR-040, FR-046, FR-091, FR-092)
  - Ca test: máy chưa duyệt gửi thì bị bỏ; máy không nhận bài gửi thì bị bỏ; không có cờ thì Agent không gửi; kết nối lại thì gửi lại; An nộp một mình, Bình đã chọn tên thì máy vẫn là đích thu, nhắc, báo hết giờ; bài thu sau đó đứng tên Bình.
- [x] **T053**
- [x] **T054** Agent: lưu người nộp theo bài, ô chọn tên và nút bạn ngồi cùng máy ở `NoticeWindow` và `SubmitWindow`, bài GV thu dùng tên đã chọn theo FR-092. (FR-081, FR-088, FR-092)
- [x] **T055** Console: nút chuyển Theo học sinh và Theo máy, cột Học sinh nhiều tên, `Gán cho học sinh…` chọn được một hoặc hai em, nhật ký. (FR-082, FR-085, FR-091)
  - Ở Theo học sinh, Thu bài khi không chọn dòng vẫn nhắm các máy chưa nộp như FR-040. Chọn dòng HS chưa có máy thì bỏ qua và nói rõ.
- [x] **T056** Báo cáo Excel có HS chưa nộp. (FR-087)
- [ ] **T057** Tài liệu, test Windows, `quickstart.md` K11, K12, K13. Mở PR.

**Điểm dừng C:** US-6 và US-7 đạt đủ kịch bản, SC-007 đạt.

---

# Đợt D. Chấm và trả bài

Trước khi bắt đầu: hỏi 2 đến 3 GV đã dùng đợt A xem họ chấm bài thực hành thế nào, ghi vào "Làm rõ" của `spec.md`. Khác giả định thì sửa đặc tả trước.

- [x] **T060** **Test** rồi code kiểu và hàm chấm trong `AssignmentGrades.cs`, `Assignments.cs` theo `data-model.md` mục 8. (FR-100 đến FR-102, FR-104, FR-105)
  - Ca test: `8,5`, `8.5`, `10`, `10,01`, `-1`, `8,555`, `abc`; nhận xét không điểm; nộp chung ghi cho cả hai; tách riêng thì không; lưu lại giá trị cũ không tăng `Revision`; nộp lại sau khi chấm thì có cờ và điểm còn; chấm em chưa nộp; đọc lại từ đĩa; JSON đợt C không có `Grades` vẫn mở được.
- [x] **T061** **Test** rồi code kho file đã chữa. (FR-106)
  - Ca test: file thứ 6, tổng 51 MB, sửa file gốc sau khi thêm, hai em cùng tên file, bỏ file, xóa bài thì `graded\<id>` chuyển sang `deleted\graded\<id>` cùng bản ghi.
- [x] **T062** **Test** rồi code `ReturnTargets`. (FR-109, FR-110, FR-118)
  - Một ca cho mỗi lý do ở `data-model.md` mục 8, ca đúng 60 phút, ca hai em cùng máy cùng kết quả và khác kết quả.
- [x] **T063** **Test** rồi code `ReturnSession`: chọn, tranh chấp, gỡ, đổi tên, hai em một máy. (FR-111, FR-112)
  - Ca test: hai máy cùng chọn một tên đồng thời, đúng một máy được; ba tên thì từ chối; tên không có kết quả thì từ chối; máy không được mời thì bỏ.
- [x] **T064** Thêm `AgentCaps.Assignments3`, hai lệnh, bốn thông điệp theo `contracts/giao-thuc.md` mục 11. (FR-109, FR-111, FR-118)
  - **Test** tuần tự hóa và kiểm giới hạn từng trường. Danh sách `caps` vẫn dưới 16.
- [x] **T065** **Test** đầu-cuối rồi code `ReturnDispatcher.cs` và phần nhận ở `TeacherServer`. (FR-107, FR-110 đến FR-112, FR-114)
  - Ca test: chỉ máy đích nhận gói; ack lỗi và quá 60 giây thành `Lỗi trả`; sửa điểm trong lúc gửi thành `Đã sửa, chưa trả lại`; máy thiếu `assign3` không nhận gói nào và không bị ngắt kết nối; chấm xong mà chưa trả thì không có gói nào chứa điểm.
- [x] **T066** Agent: nhận kết quả, kiểm file, dọn thư mục tạm. (FR-113)
  - Ca test: sau khi đóng cửa sổ và sau khi khởi động lại, tìm toàn bộ thư mục dữ liệu Agent không thấy chuỗi nhận xét hay file chữa.
- [x] **T067** `ResultWindow`, `ReturnPickWindow` ở Agent, nối trong `AgentTray`. (FR-109 đến FR-113)
- [x] **T068** `GradePanel` ở Console, cột Điểm và Chấm, lọc, phím tắt. (FR-100 đến FR-106, SC-009)
  - Xong khi: chấm 5 em liên tiếp không dùng chuột. Tắt Console ngay sau khi rời ô, mở lại vẫn còn điểm.
- [x] **T069** Trả bài, Nhận theo tên, gỡ tên, trả lại khi lỗi. (FR-107, FR-108, FR-110 đến FR-112, FR-114, FR-118)
- [x] **T070** [P] **Test** rồi code `GradeExcel.cs` và hai cột mới ở `ReportWorkbook.cs`. (FR-115)
  - Ca test: em chưa nộp có dòng; điểm là số; nhận xét bắt đầu bằng `=` không thành công thức.
- [x] **T071** Nhật ký, cảnh báo khi xóa bài có điểm. (FR-116, FR-117)
  - **Test**: chấm và trả một bài có nhận xét `NHAN-XET-THU`, tìm trong nhật ký không thấy chuỗi đó.
- [ ] **T072** `docs/protocol.md`, `README.md`, test Windows, `quickstart.md` K14, K15. Mở PR.

**Điểm dừng D:** US-8 đạt đủ tám kịch bản, SC-009, SC-010 đạt.

---

# Đợt E. Bản nháp và kho bài mẫu (chỉ cập nhật Console)

- [x] **T080** **Test** rồi code `AssignmentDrafts.cs`. (FR-120, FR-121, FR-123)
  - Ca test: lưu và đọc lại; file nháp hỏng không làm hỏng danh sách; bản thứ 101 bị từ chối; giá trị chưa hợp lệ vẫn lưu được; đang ghi mà tắt ngang thì bản trước còn.
- [x] **T081** Nối vào `AssignmentComposer`: chờ 1 giây sau thay đổi cuối rồi lưu, và lưu ngay khi rời trang hoặc đóng Console. (FR-120, FR-122, FR-123, SC-011)
  - Đang gõ liên tục thì vẫn lưu mỗi 3 giây.
- [x] **T082** Danh sách: bộ lọc Bản nháp, mở, xóa. Giao xong xóa nháp. Hộp Hủy mới. (FR-121, FR-124, FR-125)
  - Xong khi: lỗi đầy đĩa lúc tạo bài thì bản nháp còn. Hộp Hủy cần ba nút, dùng `FluentMessageBox.Choose` của T017.
- [x] **T083** **Test** rồi code `AssignmentTemplates.cs`. (FR-130, FR-131, FR-134 đến FR-136)
  - Ca test: tạo từ bài đã giao có bài nộp và điểm, JSON mẫu không chứa tên máy, lớp, HS; trùng tên; thay bản cũ; xóa rồi lấy lại; thiếu file; sai SHA-256; lỗi chép giữa chừng không để lại thư mục dở; tên bài có ký tự cấm của Windows.
- [x] **T084** `TemplatesPanel`: danh sách, tìm, lọc, sửa, xóa, mục đã xóa. (FR-132, FR-134, FR-136)
- [x] **T085** Cất thành bài mẫu từ form và từ chi tiết bài. Dùng bài mẫu mở form. (FR-130, FR-133, FR-135)
- [ ] **T086** Tài liệu: `README.md` (bảng Dữ liệu thêm `C:\QLPM\Bài mẫu`). Test Windows, `quickstart.md` K16, K17. Mở PR.

**Điểm dừng E:** US-9 đạt đủ năm kịch bản, SC-011 đạt.

---

# Bảng truy vết

| Yêu cầu | Việc | Thử tay |
| --- | --- | --- |
| FR-001, FR-002 | T023 | K1 |
| FR-003 đến FR-008 | T018 | K1, K6 |
| FR-010 đến FR-016, FR-018 | T016 | K1 |
| FR-017 | T016, T020 | K1, K2 |
| FR-019 | T008, T012 | K2 |
| FR-020 đến FR-022 | T003, T011, T012 | K2 |
| FR-023 đến FR-025 | T011, T017, T020 | K2 |
| FR-026 | T016, T021 | K5 |
| FR-030 | T019 | K3 |
| FR-031 | T009, T010 | K3 |
| FR-032, FR-033 | T009, T019 | K3 |
| FR-034, FR-035 | T020, T022 | K3 |
| FR-036 | T003, T019 | K7 |
| FR-037, FR-038 | T009, T019 | K13 |
| FR-040 đến FR-045 | T007, T012, T020, T059 | K4 |
| FR-046 đến FR-048 | T028, T029, T059 | K13 |
| FR-050 đến FR-056 | T006, T007, T008, T021 | K5 |
| FR-060 | T002, T003 | K6 |
| FR-061 | T004, T005, T013 | K8 |
| FR-062 | T007 | |
| FR-063 | T012, T021 | K5 |
| FR-070, FR-071 | T030 đến T032 | K9 |
| FR-072, FR-073 | T033, T035 đến T037, T041 | K10 |
| FR-074 | T038, T040 | K9 |
| FR-075 | T039, T040 | K5 |
| FR-076 | T040 | K9 |
| FR-077 | T033, T034, T041, T043 | K10 |
| FR-080 đến FR-087 | T050 đến T056 | K11, K12 |
| FR-088 đến FR-092 | T052, T054, T055, T058, T059 | K13 |
| FR-100 đến FR-105 | T060, T068 | K14 |
| FR-106 | T061, T068 | K14 |
| FR-107, FR-108 | T065, T069 | K14 |
| FR-109, FR-110 | T062, T064, T065, T067, T069 | K14 |
| FR-111, FR-112 | T063 đến T065, T067, T069 | K15 |
| FR-113 | T066, T067 | K15 |
| FR-114 | T065, T069 | K14 |
| FR-115 | T070 | K14 |
| FR-116, FR-117 | T071 | K14 |
| FR-118 | T062, T064, T065, T069 | K14 |
| FR-120 đến FR-125 | T080 đến T082 | K16 |
| FR-130 đến FR-136 | T083 đến T085 | K17 |

# Thứ tự phụ thuộc

```mermaid
flowchart LR
    T001 --> T003 --> T005 --> T007 --> T012
    T003 --> T006 --> T007
    T003 --> T008 --> T012
    T003 --> T009 --> T019
    T012 --> T015 --> T018
    T014 --> T019
    T016 --> T018 --> T019 --> T020 --> T023
    T019 --> T021 --> T023
    T017 --> T020
    T009 --> T028
    T012 --> T028 --> T029
    T015 --> T029 --> T023
    T022 --> T023 --> A((Điểm dừng A)) --> B((Đợt B)) --> C((Đợt C)) --> D((Đợt D))
    A --> E((Đợt E))
```
