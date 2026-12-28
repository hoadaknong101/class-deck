# Hiện trạng và lý do chọn

## Dữ liệu đang nằm ở đâu

| Gì | Nơi lưu | Sao lưu |
| --- | --- | --- |
| Lớp, học sinh | `%LocalAppData%\QLPM\classes` | có |
| Bài đã giao, điểm, file kèm, bản nháp | `%LocalAppData%\QLPM\assignments` | có |
| Kết quả thi | `%LocalAppData%\QLPM\quizzes` | có |
| Danh sách máy, sơ đồ, sổ sửa chữa | `%LocalAppData%\QLPM\rooms` | có |
| Thiết lập | `%LocalAppData%\QLPM\teacher.json` | có |
| Đề thi, bài mẫu, bài giảng AI | `C:\QLPM\Đề thi`, `Bài mẫu`, `Bài giảng AI` | có |
| Bài nộp | `C:\QLPM\Bài nộp` hoặc thư mục đã chọn, cả thư mục từng dùng và nơi lưu tạm | tùy chọn, có thể rất lớn |
| Khóa GV | `teacher-identity*.bin`, `key-rotation.json` | không |
| Khóa API của AI | `bedrock-key.bin` | không |
| Nhật ký hoạt động, log | `audit`, `logs` | không |

## Vì sao

- **Không kèm khóa GV.** Khóa mã hóa bằng DPAPI theo tài khoản Windows, chép sang máy khác không mở được. Bỏ mã hóa để kèm vào thì ai có file là điều khiển được cả phòng. Đã có sẵn nút Xuất khóa có mật khẩu.
- **Không đụng nhật ký hoạt động.** Máy học sinh giữ mốc dòng cuối của nhật ký. Đưa nhật ký cũ về thì mọi máy báo "nhật ký bị xóa bớt".
- **Thay dữ liệu lúc khởi động, không thay lúc đang chạy.** Sổ lớp, sổ bài, sổ thi đọc file một lần lúc mở rồi giữ trong bộ nhớ. Thay file lúc đang chạy thì lần ghi kế tiếp đè lại dữ liệu cũ.
- **Chép ra chỗ tạm rồi đổi tên.** Đổi tên trong cùng ổ gần như tức thời, nên khoảng thời gian dữ liệu dở dang rất ngắn, và biết chắc mục nào đã đổi.
- **Bản tự lưu là một file sao lưu bình thường.** Quay lại dùng đúng chức năng khôi phục, không cần thêm đường riêng.
- **Zip có sẵn trong .NET**, không thêm thư viện. File mở được bằng Windows nếu QLPM hỏng.
