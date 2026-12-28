# Đặc tả: Sao lưu và khôi phục dữ liệu giáo viên

**Số**: 003 · **Trạng thái**: Đang làm · **Ngày**: 2026-12-24

**Yêu cầu gốc** (Andy, 2026-12-24): "làm luôn những tính năng còn thiếu đảm bảo không lỗi". Sao lưu và khôi phục nằm trong danh sách đề xuất ngày 2026-12-20.

## Vấn đề

Lớp học, đề thi, kết quả thi, bài đã giao và điểm chỉ có một bản trên máy giáo viên, nằm ở hai nơi khác nhau. Hỏng ổ, cài lại Windows hoặc đổi máy là mất hết. Chép tay cả hai thư mục thì dễ sót, và chép đè lúc Console đang mở có thể mất phần vừa ghi.

## Luồng người dùng

### US-1. Sao lưu ra một file (P1)

- **Cho** giáo viên có lớp, đề và điểm, **khi** bấm Sao lưu và chọn chỗ lưu, **thì** có một file `.qlpmbackup` chứa đủ dữ liệu, phòng máy vẫn chạy bình thường.
- **Cho** có một file không đọc được, **khi** sao lưu xong, **thì** giáo viên thấy tên file bị thiếu.

### US-2. Khôi phục trên máy này hoặc máy mới (P1)

- **Cho** một file sao lưu tốt, **khi** giáo viên chọn file, xem nội dung và đồng ý, **thì** Console mở lại với dữ liệu của file đó.
- **Cho** một file hỏng hoặc bị sửa, **khi** chọn file đó, **thì** dữ liệu đang có không thay đổi.

### US-3. Quay lại sau khi khôi phục nhầm (P1)

- **Cho** vừa khôi phục nhầm file cũ, **khi** chọn bản tự lưu trước lúc khôi phục, **thì** lấy lại được dữ liệu cũ.

## Yêu cầu

### Sao lưu

- **FR-001** Hệ thống PHẢI sao lưu: lớp học và học sinh, bài đã giao cùng điểm và bản nháp, kết quả thi, danh sách máy và sơ đồ phòng, thiết lập Console, thư viện đề, bài mẫu, bài giảng AI.
- **FR-002** Giáo viên PHẢI chọn được có kèm bài học sinh đã nộp hay không. Mặc định là có.
- **FR-003** File sao lưu KHÔNG ĐƯỢC chứa khóa giáo viên, khóa API của AI, nhật ký hoạt động và log. Màn hình PHẢI nói rõ khóa giáo viên phải xuất riêng.
- **FR-004** Khi ghi dở (hết chỗ, bấm Hủy, mất điện), hệ thống KHÔNG ĐƯỢC để lại file mang tên file sao lưu hoàn chỉnh, và KHÔNG ĐƯỢC làm hỏng file sao lưu cũ cùng tên.
- **FR-005** Khi ghi xong, hệ thống PHẢI đọc lại file và đối chiếu SHA-256 từng mục trước khi báo thành công.
- **FR-006** Khi có file không đọc được, hệ thống PHẢI báo tên các file đó, không báo là đã sao lưu đủ.
- **FR-007** Màn hình PHẢI hiện lần sao lưu gần nhất, và nhắc khi chưa sao lưu lần nào hoặc đã quá 30 ngày.
- **FR-008** Màn hình PHẢI cảnh báo file có tên, điểm của học sinh và không có mật khẩu.

### Khôi phục

- **FR-020** Trước khi đổi dữ liệu, hệ thống PHẢI kiểm toàn bộ file: dạng file, phiên bản, đường dẫn trong file, dung lượng, SHA-256. Sai một mục thì từ chối cả file.
- **FR-021** Hệ thống PHẢI từ chối file tạo bởi bản QLPM mới hơn bản đang chạy, vì bản cũ có thể bỏ mất trường nó không biết.
- **FR-022** Trước khi giáo viên đồng ý, hệ thống PHẢI hiện ngày sao lưu, số lớp, học sinh, đề, bài thi, bài đã giao, và nói rõ cái gì bị thay, cái gì giữ nguyên.
- **FR-023** Ngay trước khi thay dữ liệu, hệ thống PHẢI tự lưu dữ liệu đang có ra một file sao lưu khác. Không lưu được đủ thì dừng, không thay gì.
- **FR-024** Các mục ở FR-001 PHẢI được thay trọn vẹn: hoặc mọi mục đều là bản của file sao lưu, hoặc mọi mục đều như cũ. Mất điện giữa chừng thì lần mở sau PHẢI làm tiếp cho xong.
- **FR-025** Bài học sinh đã nộp chỉ được thêm phần còn thiếu. KHÔNG ĐƯỢC xóa hay ghi đè bài đang có trên máy. File trùng tên khác nội dung thì giữ bản đang có và báo số lượng.
- **FR-026** Khóa giáo viên, khóa API và nhật ký hoạt động trên máy KHÔNG ĐƯỢC thay đổi khi khôi phục.
- **FR-027** Đang có ca thi chưa thu bài thì hệ thống PHẢI không cho khôi phục và nói lý do.
- **FR-028** Sao lưu, khôi phục thành công và khôi phục lỗi PHẢI ghi vào nhật ký hoạt động.
- **FR-029** Bản tự lưu trước khi khôi phục PHẢI mở được từ màn hình này. Hệ thống không tự xóa các bản đó.

## Tiêu chí thành công

- **SC-001** Sao lưu rồi khôi phục vào hai thư mục trống cho ra đúng từng byte của mọi file ở FR-001.
- **SC-002** Dừng ở bất kỳ bước nào của lúc thay dữ liệu rồi chạy lại đều ra dữ liệu mới trọn vẹn.
- **SC-003** Khôi phục nhầm rồi khôi phục bản tự lưu cho ra đúng dữ liệu ban đầu.

## Ngoài phạm vi

- Tự sao lưu theo lịch, sao lưu lên mạng.
- Chọn khôi phục từng mục riêng, hoặc gộp hai bộ dữ liệu.
- Sao lưu dữ liệu trên máy học sinh.

## Giả định

Các điều dưới đây do người viết đặc tả chọn, Andy chưa xác nhận. Đổi được mà không hỏng file đã sao lưu.

1. Khôi phục là **thay thế**, không gộp. Gộp hai bộ lớp và điểm lệch nhau thì không đoán được bản nào đúng.
2. File sao lưu **không có mật khẩu**. Đặt mật khẩu mà quên thì mất cả bản sao lưu.
   - `[CẦN LÀM RÕ: có cần mật khẩu cho file sao lưu không, khi giáo viên hay để file ở USB dùng chung?]`
3. Chỉ một Console chạy trên tài khoản Windows đó lúc khôi phục.
4. Thư mục bài nộp ở máy mới vẫn là `C:\QLPM`. Bài đã giao nhớ đường dẫn đầy đủ tới từng lần nộp, nên máy có ổ hệ thống khác C thì nút mở thư mục bài nộp cũ không tìm thấy. [005](../005-thu-muc-bai-nop/spec.md) đã thay giả định này: bài được tìm trong mọi thư mục bài nộp của máy (FR-042, FR-050, FR-051 của 005).
