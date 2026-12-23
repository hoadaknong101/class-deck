# Danh sách việc: Giao bài

**Đọc trước**: [spec.md](spec.md), [plan.md](plan.md), [data-model.md](data-model.md), [contracts/](contracts/)

## Cách dùng

- Làm theo thứ tự số. `[P]` là làm song song được với việc `[P]` liền kề.
- Việc có chữ **Test** làm trước. Phải thấy test đỏ vì đúng lý do rồi mới viết code.
- Xong thì đổi `[ ]` thành `[x]` trong cùng commit với code.
- Kẹt vì đặc tả thiếu hoặc sai thì ghi vào phần "Làm rõ" của `spec.md` rồi hỏi Andy. Không tự chọn.
- Không bắt đầu đợt sau khi điểm dừng của đợt trước chưa đạt.
- Cột "Nơi chạy" của test: Linux chạy được test Core không dính tên file Windows. Test đầu-cuối cần Windows.

---

# Đợt A. Gom màn hình (chỉ cập nhật Console)

## A1. Nền

- [ ] **T001** Chạy build và test ở mốc hiện tại, ghi số test đạt và lỗi vào mô tả PR.
  - Xong khi: có con số để so sau này. Số trên Linux có sẵn ở `research.md` mục 6.
- [ ] **T002** **Test** Tạo `tests/QLPM.Tests/AssignmentFlowTests.cs`: mở JSON của bản 0.2.0. (FR-060)
  - Viết tay một file JSON đúng dạng bản 0.2.0 (không có `Recipients`, `RoomId`), hai máy, một máy đã nộp.
  - Xong khi: khẳng định `unknown` cho máy chưa nộp, `delivered` cho máy đã nộp, bài nộp còn đủ.
- [ ] **T003** Thêm kiểu và trường đợt A vào `src/QLPM.Core/Classroom/Assignments.cs` theo `data-model.md` mục 1 đến 3. (FR-022, FR-036, FR-060)
  - Xong khi: T002 xanh, test `AssignmentTests` cũ không đổi kết quả so với T001.
- [ ] **T004** **Test** Đọc và ghi đồng thời. (FR-061)
  - 40 luồng, mỗi luồng `Accept` 5 lần, trong khi một luồng liên tục `Get(id)` rồi duyệt `Submissions` và `Recipients`.
  - Xong khi: test đỏ trên code cũ với `InvalidOperationException`.
- [ ] **T005** Cho `All`, `Get`, `Add`, sự kiện trả bản sao. Thêm sự kiện `Changed`. (FR-061)
  - Xong khi: T004 xanh. Sửa bản sao không làm đổi sổ.
- [ ] **T006** **Test** rồi code `Close`, `Reopen`, `SetDue`, `IsClosed` theo `data-model.md` mục 5. (FR-050, FR-053, FR-054)
  - Ca test với `TimeProvider` giả: đúng hạn, hạn + 30 giây (còn nhận), hạn + 31 giây (đóng), mở lại, đặt hạn trong quá khứ (lỗi), đặt hạn cho bài đã đóng (lỗi), đọc lại từ đĩa.
- [ ] **T007** **Test** rồi code `Accept` theo `data-model.md` mục 7. (FR-044, FR-051, FR-052, FR-062)
  - Ca test: đóng thì từ chối tự nộp; đóng mà có yêu cầu thu 9 phút trước thì nhận; 11 phút trước thì từ chối; thu lần hai còn đủ hai lần; file tạm thứ hai không tồn tại thì không còn thư mục dở và không có lần nộp; máy `failed` nộp bài thì thành `delivered`.
- [ ] **T008** **Test** rồi code `SaveFiles`, `FilePaths`, `AddRecipients`, `SetDelivery`, `MarkCollect`, `SetCollectError`, `Delete`. (FR-019, FR-023, FR-055)
  - Ca test: sửa file gốc sau `SaveFiles` không đổi bản chép; xóa bài thì JSON sang `deleted\`, thư mục nộp còn; `delivered` không xuống `failed`; mở lại sổ không nạp bài trong `deleted\`.
- [ ] **T009** [P] **Test** rồi code `src/QLPM.Core/Classroom/AssignmentStatus.cs`. (FR-031, FR-033)
  - Một ca `[Theory]` cho mỗi dòng của bảng ở `data-model.md` mục 4, thêm ca "(lần N)", ca đang thu mà đã có bài cũ, và mọi mã lỗi ở `contracts/giao-thuc.md` mục 7.
- [ ] **T010** [P] Đổi `src/QLPM.Reports/ReportWorkbook.cs` dùng `AssignmentStatus.Rows`. (FR-031)
  - Xong khi: test báo cáo cũ xanh, bốn chữ trạng thái cũ giữ nguyên, tên trang vẫn là "Bài nộp". Máy lỗi giao ghi "Lỗi giao: …" thay vì "Chưa nộp".

## A2. Gửi và thu

- [ ] **T011** **Test** đầu-cuối cho `AssignmentDispatcher` trong `EndToEndTests.cs`. (FR-020, FR-021, FR-022, FR-023)
  - Giao cho PC01 đang kết nối và PC99 không có: PC01 `delivered`, PC99 `failed` với `offline`. Bật PC99 rồi giao tiếp: PC99 nhận, PC01 không nhận thêm lệnh nào, vẫn một bài.
  - Nơi chạy: Windows.
- [ ] **T012** Viết `src/QLPM.Core/Teacher/AssignmentDispatcher.cs`, chuyển luật từ `GiveOneAsync` và `CollectAsync`. (FR-019 đến FR-023, FR-040, FR-043, FR-045, FR-063)
  - Gửi từ `FilePaths`. Mỗi máy một bộ `TransferId`. Đang gửi thì `IsGiving`. Lệnh thu lỗi thì `SetCollectError`.
  - Nhắc dùng `CommandTypes.MessageShow`.
  - Xong khi: T011 xanh trên Windows.
- [ ] **T013** **Test** tải: 40 máy nộp đồng thời, mỗi máy 3 file, một luồng đọc `Rows` liên tục. (FR-061, SC-003)
  - Xong khi: đủ 40 bài, mỗi thư mục 3 file, không lỗi. Gọi thẳng `Accept`, không cần mạng.

## A3. Màn hình

- [ ] **T014** Thêm bút `TagWarnBrush`, `TagWarnTextBrush`, `TagErrorBrush`, `TagErrorTextBrush` vào `Common/TableTheme.cs` và `App.xaml`, đủ sáng và tối.
  - Xong khi: chữ trên nền tương phản ít nhất 4,5:1 ở cả hai giao diện.
- [ ] **T015** Trong `MainWindow.xaml.cs`: tạo `AssignmentDispatcher`, cho `MainWindow` làm `AssignmentsPage.IHost`, `Give_Click` và `CollectAsync` cũ gọi dispatcher. Chưa bỏ trang nào. Ghi `RoomId` khi tạo bài.
  - Bắn `MachinesChanged` ở nơi đang gọi `UpdateCommandButtons`.
  - Đổi `assignment-closed` thành `unknown-assignment` trong `SubmissionHandler` theo `contracts/giao-thuc.md` mục 5. Đợt A chưa có mã `assign2` nên đổi cho mọi máy.
  - Xong khi: hai trang cũ vẫn chạy như trước.
- [ ] **T016** Viết `AssignmentComposer.xaml(.cs)`. (FR-010 đến FR-018, FR-026)
  - Đầu vào: giá trị ban đầu hoặc bài để nhân bản. Đầu ra: sự kiện `Submitted(ComposeResult)` và `Cancelled`.
  - `ComposeResult`: `Args`, đường dẫn file, `CloseAtDue`, `ClassName`, danh sách máy đã chốt.
  - Tính SHA-256 ngoài luồng giao diện, từ bản chép.
  - Xong khi: mọi dòng ở bảng lỗi `contracts/giao-dien.md` mục 4 thử ra đúng chữ.
- [ ] **T017** [P] Thêm `FluentMessageBox.Choose` trong `src/Shared`: hai lựa chọn có tên riêng và Hủy. (FR-024)
- [ ] **T018** Viết `AssignmentsPage.xaml(.cs)`: khung, danh sách, tìm, lọc, chọn sẵn, màn hình trống, giữ form. (FR-003 đến FR-008)
- [ ] **T019** Chi tiết: tiêu đề, dải số liệu, bảng cập nhật theo dòng, hẹn giờ 5 giây. (FR-030 đến FR-036)
- [ ] **T020** Thao tác: Thu bài, Nhắc, Giao tiếp, Mở thư mục. (FR-017, FR-023 đến FR-025, FR-034, FR-035, FR-040 đến FR-045)
- [ ] **T021** Thao tác: Đóng, Mở lại, Đặt hạn, Nhân bản, Xem hướng dẫn, Xóa. (FR-026, FR-050 đến FR-056)
- [ ] **T022** [P] `SubmissionHistoryWindow.cs` cho Các lần nộp. (FR-034)
- [ ] **T023** Menu: `Give_Click` chỉ mở trang. Bỏ `GiveButton.IsEnabled`, `SubmissionsButton`, `Submissions_Click`, khóa `submissions` trong `SyncNav`. Xóa bốn file của hai trang cũ và code thừa trong `MainWindow`. (FR-001, FR-002)
  - Xong khi: `git grep -nE "SubmissionsPage|GiveAssignmentPage|SubmissionsButton|\"submissions\"" -- src` không ra gì, và mục 2 của `research.md` đối chiếu đủ.

## A4. Hoàn tất đợt A

- [ ] **T024** [P] Cập nhật `docs/protocol.md` mục 11 (đóng nhận bài, giao tiếp, lưu trữ) và `README.md` (Chức năng, bảng Dữ liệu). Kiểm tài liệu Word bàn giao.
- [ ] **T025** Chạy toàn bộ test trên Windows. So với T001.
- [ ] **T026** Chạy `quickstart.md` K1 đến K7 bằng một Console và ít nhất một Agent 0.2.0. Chụp trang ở giao diện sáng, tối, và cửa sổ 1100 × 660. Ảnh không có tên HS thật.
- [ ] **T027** Cập nhật trạng thái ở `specs/README.md`. Mở PR.

**Điểm dừng A:** SC-001, SC-002, SC-003, SC-005 đạt. Một mục menu, không mất chức năng cũ, Agent 0.2.0 vẫn chạy.

---

# Đợt B. Máy học sinh

- [ ] **T030** **Test** đầu-cuối: hai bài cùng tên khác `id` nằm ở hai thư mục, thu bài sau không có file của bài trước. (FR-070, SC-006)
- [ ] **T031** **Test** đầu-cuối: giao lại cùng `id` khi HS đã sửa một file: file sửa còn nguyên, bản gốc thêm dưới tên "(2)", file chưa sửa không nhân đôi. Một file sai SHA-256 thì không file nào vào thư mục. (FR-071)
- [ ] **T032** Sửa `GiveAssignment` trong `AgentClient.Classroom.cs`. (FR-070, FR-071)
  - Thư mục: `SafeFolderName(Title) + " (" + Id[..6] + ")"`. `Id` ngắn hơn 6 ký tự thì dùng cả `Id`.
  - Đã có bài cùng `id` thì dùng thư mục đã lưu, kể cả thư mục kiểu cũ, và giữ các trường trạng thái đã nộp.
  - Kiểm hết file rồi mới chuyển. Lỗi thì xóa mọi file tạm của lệnh.
- [ ] **T033** Thêm `AgentCaps.Assignments2`, `CommandTypes.AssignmentUpdate`, `AssignmentUpdateArgs`, `CollectReportMessage`, trường mới của `CollectArgs`, `SubmitMessage`. (FR-072, FR-073, FR-075, FR-077)
  - Hàm `Caps()` trong `AgentClient.cs` có hai nhánh, thêm mã mới vào cả hai.
- [ ] **T034** **Test** tuần tự hóa: JSON của bản 0.2.0 đọc được ở kiểu mới; JSON mới có trường lạ đọc được ở kiểu cũ (khai báo bản sao kiểu cũ trong test). (FR-077)
- [ ] **T035** **Test** đầu-cuối thu lỗi: quá dung lượng, thư mục rỗng, thư mục bị xóa. Có `Report` thì đúng một `collect-report`. Không có cờ thì không gửi. (FR-072)
- [ ] **T036** Sửa `Collect` và `ZipFolder`: đếm `Skipped`, `WorkFiles`, báo lỗi. (FR-072, FR-073)
- [ ] **T037** `TeacherServer`: nhận `collect-report` sau `IsAuthorized`, thêm `CollectReportHandler`, ghi `assignment.collect-failed` vào nhật ký. Khi `submit` có `Collected` bị từ chối thì ghi `SetCollectError`. (FR-072)
  - Ca test: máy chưa duyệt gửi `collect-report` thì bị bỏ; mã lạ thành `io-error`.
- [ ] **T038** Agent lưu `LastReceipt`, `LastSubmittedAt`, `Closed`. `StudentHomeWindow` bỏ `_receipts`. (FR-074)
  - Ca test: nộp, dựng lại `AgentClient`, vẫn thấy mã.
- [ ] **T039** Lệnh `assignment.update` ở Agent, `PushUpdateAsync` ở dispatcher, gọi sau Đóng, Mở lại, Đặt hạn. (FR-075)
- [ ] **T040** `SubmitWindow`, `StudentHomeWindow`, `SubmitErrors`, `AgentTray.OpenSubmit` theo `contracts/giao-dien.md` mục 7. (FR-074 đến FR-076)
- [ ] **T041** Console: hiện `WorkFiles`, `Skipped`. `SubmissionHandler` chỉ đổi mã `assignment-closed` cho máy thiếu `assign2`. Có máy nhận thiếu `assign2` thì hiện dòng `<n> máy chạy bản Học sinh cũ: bài trùng tên có thể lẫn thư mục. Cài bản mới cho các máy này.` (FR-073, FR-077)
- [ ] **T042** Cập nhật `docs/protocol.md`, `README.md`. Tăng phiên bản trong `Directory.Build.props` nếu Andy đồng ý.
- [ ] **T043** Test trên Windows, `quickstart.md` K1 đến K10, gồm Console mới với Agent 0.2.0 và Console 0.2.0 với Agent mới. Mở PR.

**Điểm dừng B:** SC-004, SC-006 đạt. Bảng tương thích đã thử đủ.

---

# Đợt C. Theo học sinh

Andy đã chọn theo học sinh ngày 2026-12-23 (mục Làm rõ của `spec.md`). Làm sau điểm dừng B.

- [ ] **T050** **Test** rồi code `Roster` trong `AssignmentRecord` và `AssignmentArgs`, `Validate` thêm `bad-roster`. (FR-080, FR-086)
  - Ca test: sửa lớp sau khi giao không đổi bài; JSON gửi máy HS không có `StudentId`, mã, ngày sinh.
- [ ] **T051** **Test** rồi code khớp HS theo `contracts/giao-thuc.md` mục 6. (FR-083, FR-084, FR-086)
  - Ca test: hai HS trùng tên có `StudentNo`; trùng tên mà không có số thì không khớp; tên gõ Unicode tổ hợp; số đúng mà tên khác.
- [ ] **T052** `AssignmentStatus.StudentRows`: một dòng mỗi HS, hai nhóm cuối bảng. (FR-082 đến FR-084)
  - HS chưa nộp không có máy, nên trạng thái giao từng máy chỉ xem ở Theo máy. Dải số liệu Đã nhận vẫn đếm máy.
- [ ] **T053** Form gửi `ClassId` và danh sách khi lớp chọn từ `ClassBook` có HS. Lớp gõ tay thì không có danh sách. (FR-080)
- [ ] **T054** Agent: lưu tên theo bài, ô chọn tên ở `NoticeWindow` và `SubmitWindow`, bài GV thu dùng tên đã chọn. (FR-081)
- [ ] **T055** Console: nút chuyển Theo học sinh và Theo máy, `Gán cho học sinh…`, nhật ký. (FR-082, FR-085)
  - Ở Theo học sinh, Thu bài khi không chọn dòng vẫn nhắm các máy chưa nộp như FR-040. Chọn dòng HS chưa có máy thì bỏ qua và nói rõ.
- [ ] **T056** Báo cáo Excel có HS chưa nộp. (FR-087)
- [ ] **T057** Tài liệu, test Windows, `quickstart.md` K11, K12. Mở PR.

**Điểm dừng C:** US-6 đạt đủ năm kịch bản.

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
| FR-040 đến FR-045 | T007, T012, T020 | K4 |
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
    T022 --> T023 --> A((Điểm dừng A)) --> B((Đợt B)) --> C((Đợt C))
```
