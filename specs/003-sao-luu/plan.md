# Kế hoạch

Một đợt, một PR. Chỉ cập nhật Console, không đổi giao thức với máy học sinh.

| Phần | File |
| --- | --- |
| Tạo, đọc, kiểm file | `src/QLPM.Core/Backup/BackupArchive.cs` |
| Chuẩn bị và thay dữ liệu | `src/QLPM.Core/Backup/RestoreJob.cs` |
| Thẻ trong Cài đặt | `src/QLPM.Console/Features/Backup/BackupCard.xaml` |
| Đóng phòng, mở lại, báo kết quả | `src/QLPM.Console/Shell/MainWindow.Backup.cs`, `App.xaml.cs` |

Mở lại: Console cũ đóng phòng, thoát, chạy Console mới với `--after <mã tiến trình>`. Console mới chờ tiến trình cũ thoát rồi mới thay dữ liệu, trước khi tạo cửa sổ chính.

## Đối chiếu constitution

| Nguyên tắc | Cách đáp ứng |
| --- | --- |
| II | File sao lưu cũng coi là không đáng tin: chỉ nhận đường dẫn trong danh sách mục đã biết |
| III | Không đổi thông điệp. File JSON khôi phục từ bản cũ đọc bằng đúng đường đọc hiện có |
| IV | Bài nộp chỉ thêm. Tự lưu trước khi thay. Mọi file trạng thái ghi `.tmp` rồi đổi tên |
| V | Cảnh báo file có tên học sinh. Không kèm khóa |
| VII | Toàn bộ luật ở Core, có test |
