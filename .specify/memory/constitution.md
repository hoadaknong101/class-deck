# Constitution của QLPM

Các nguyên tắc dưới đây áp dụng cho mọi đặc tả và mọi thay đổi code. PHẢI và KHÔNG ĐƯỢC là bắt buộc. NÊN là mặc định, làm khác thì ghi lý do trong `plan.md`.

## I. Đặc tả có trước

- Tính năng mới hoặc thay đổi hành vi PHẢI có thư mục trong `specs/` trước khi sửa code.
- Mỗi yêu cầu PHẢI có mã (FR-xxx), kiểm chứng được, và có ít nhất một việc trong `tasks.md` thực hiện nó.
- Điều chưa chốt PHẢI ghi `[CẦN LÀM RÕ: …]`, không tự đoán rồi viết như đã chốt.
- PR làm lệch đặc tả PHẢI sửa đặc tả trong cùng PR.

## II. Máy học sinh không đáng tin

- Mọi lệnh Console gửi máy HS PHẢI đi qua lệnh ký (`TeacherServer.SendCommandAsync`). KHÔNG ĐƯỢC mở thêm đường lệnh nào không ký.
- Mọi dữ liệu máy HS gửi lên PHẢI được Console kiểm lại (độ dài, tên file, dung lượng, SHA-256, id) kể cả khi Agent đã kiểm.
- Loại dữ liệu mới máy HS gửi lên PHẢI nằm sau bước kiểm `IsAuthorized` trong `TeacherServer.ReceiveLoopAsync`.
- Tên file, thư mục lấy từ người dùng hoặc máy HS PHẢI qua `AssignmentLimits.IsSafeName` hoặc `SafeFolderName`.

## III. Bản cũ và bản mới phải nói chuyện được

Trường học không cập nhật mọi máy cùng lúc, nên Console mới gặp Agent cũ là chuyện bình thường.

- Trường mới trong thông điệp hay args PHẢI là tùy chọn, có giá trị mặc định giữ hành vi cũ. Bên cũ bỏ qua trường lạ.
- Kiểu thông điệp mới (`JsonDerivedType` trong `Messages.cs`) PHẢI chỉ được gửi khi bên kia đã báo hiểu nó. Bên cũ nhận kiểu lạ sẽ ném `InvalidDataException` và đóng kết nối.
- Lệnh mới PHẢI kiểm khả năng (`AgentCaps`) trước khi gửi, và tính năng PHẢI xuống cấp nhẹ nhàng khi máy HS chưa có khả năng đó.
- File JSON đã lưu trên máy GV PHẢI đọc được ở bản mới mà không cần chuyển đổi tay.

## IV. Không làm mất bài và dữ liệu

- KHÔNG ĐƯỢC ghi đè hay tự xóa bài làm, bài nộp của học sinh.
- Ghi file trạng thái PHẢI theo kiểu ghi `.tmp` rồi đổi tên.
- Thao tác xóa của GV PHẢI hỏi lại, nói rõ cái gì bị xóa và cái gì còn lại.
- Lỗi PHẢI hiện cho đúng người cần biết. Thao tác do GV bấm mà lỗi thì GV phải thấy, không chỉ học sinh hay file log.

## V. Riêng tư và minh bạch

- Học sinh PHẢI biết khi giáo viên xem, điều khiển hoặc lấy bài trên máy mình.
- Dữ liệu học sinh thật KHÔNG ĐƯỢC có trong repo.
- Chỉ gửi tới máy HS phần thông tin cần cho việc đó. Không gửi mã học sinh, ngày sinh khi chỉ cần tên.

## VI. Giao diện thống nhất

- Bảng PHẢI dùng kiểu chung trong `App.xaml` (`TableHeader`, `DataGrid` mặc định) và bút `Table*`, `Tag*` của `Common/TableTheme.cs`. KHÔNG ĐƯỢC ghi cứng màu trong bảng.
- Nút theo vai trò: `SuccessButton` để thêm, tạo mới; `DangerButton` để xóa; `PrimaryButton` cho hành động chính. Nút khác dùng kiểu mặc định.
- Hộp thoại PHẢI dùng `QLPM.Ui.FluentMessageBox` (xóa dùng `Kind.Danger`). KHÔNG ĐƯỢC dùng `MessageBox` của Windows. Hộp chọn file của Windows được phép.
- Màn hình Console PHẢI đọc được ở giao diện sáng và tối, và ở cửa sổ rộng 1100 px. Màn hình máy HS chỉ có giao diện sáng.
- Trạng thái PHẢI có chữ, không chỉ phân biệt bằng màu hay ký hiệu.

## VII. Luật nghiệp vụ nằm ở Core và có test

- Luật tính trạng thái, quyền nhận bài, lưu trữ PHẢI nằm ở `QLPM.Core`. Code-behind WPF chỉ hiển thị và gọi Core.
- Mỗi luật mới PHẢI có test đơn vị. Luồng qua mạng PHẢI có test đầu-cuối trong `EndToEndTests.cs`.
- KHÔNG ĐƯỢC bỏ qua, xóa hay nới test để có kết quả xanh.
- Đối tượng dùng chung giữa luồng mạng và luồng giao diện PHẢI trả bản sao, không trả tham chiếu đang bị sửa.

## VIII. Báo đúng những gì đã kiểm

- PR PHẢI ghi test nào đã chạy, trên hệ điều hành nào, và phần nào chưa thử trên phòng thật.
- Thao tác của GV làm thay đổi máy HS PHẢI ghi vào nhật ký hoạt động (`AuditLog`).
- Đổi giao thức PHẢI cập nhật `docs/protocol.md` trong cùng PR.

## Sửa constitution

Chỉ sửa khi Andy đồng ý. Tăng số bản: số đầu khi bỏ hoặc đảo nguyên tắc, số giữa khi thêm nguyên tắc, số cuối khi sửa câu chữ. Sau khi sửa, rà lại các đặc tả đang làm dở.

**Bản**: 1.0.1 · **Lập ngày**: 2026-12-23 · **Trạng thái**: chờ Andy duyệt
