# Kịch bản thử

Dùng dữ liệu giả. Chặn ghi để thử: `icacls "D:\Thu" /deny "%USERNAME%:(OI)(CI)W"`, gỡ bằng `icacls "D:\Thu" /remove:d "%USERNAME%"`.

| Mã | Các bước | Phải thấy |
| --- | --- | --- |
| **K1** | Mở phòng, đổi sang `D:\QLPM\Bài nộp`, một máy nộp bài. | Bài ở ổ D, phòng không đóng |
| **K2** | Mở, chấm một bài nộp trước K1. | Mở được bài ở ổ C |
| **K3** | Chọn `D:\`, `C:\Windows\Temp`, Documents, thư mục đã chặn ghi. | Thêm `\QLPM\Bài nộp`; từ chối; cảnh báo; từ chối kèm lý do |
| **K4** | Chặn ghi thư mục đang dùng, hai máy nộp bài. | Học sinh có mã kiểm tra. Giáo viên thấy cảnh báo và số 2 |
| **K5** | Gỡ chặn, chờ một phút, bấm Chuyển vào thư mục bài nộp. | Đủ bài ở thư mục đang dùng, hết cảnh báo |
| **K6** | Chặn ghi, soạn và giao một bài. | Giao được, danh sách có đúng một bài |
| **K7** | Sao lưu kèm bài nộp sau K1, khôi phục sang máy không có ổ D. | Có cả bài cũ và mới. Máy kia vẫn dùng thư mục của nó, mở được bài |
| **K8** | Cài mới, chọn ổ D, mở Console bằng tài khoản thường. | Cài đặt hiện ổ D và "Ghi được" |
| **K9** | Đổi thư mục trong Cài đặt, cài đè, bấm Tiếp hết. Làm lại với `/VERYSILENT`. | Thư mục không đổi |
| **K10** | Cài với `/VERYSILENT /BAINOP="D:\Bài nộp lớp 10"`, rồi với đường dẫn sai. | Dùng đúng thư mục; dừng với mã lỗi |
| **K11** | Đổi thư mục, bấm lối tắt ngoài Desktop. Gỡ cài đặt. | Mở đúng thư mục mới. Bài còn nguyên |
| **K12** | Chuyển bài cũ, bấm Hủy giữa chừng, chuyển lại. | Đủ số file, bài nào cũng mở được |
| **K13** | Chuyển khi một file đang mở trong Word. | File đó để nguyên, có tên trong thông báo |
