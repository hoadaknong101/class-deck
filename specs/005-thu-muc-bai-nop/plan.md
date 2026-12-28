# Kế hoạch

Ba đợt, mỗi đợt một PR chạy được. Chỉ cài lại máy giáo viên, máy học sinh giữ nguyên.

| Đợt | Nội dung | FR |
| --- | --- | --- |
| **A** | Thiết lập, Cài đặt, kiểm thư mục, lưu tạm, cảnh báo, mở bài cũ, sao lưu | 001, 003 đến 008, 020 đến 022, 025, 030 đến 037, 040 đến 043, 050, 051 |
| **B** | Trang trong trình cài, lối tắt | 002, 005, 023, 024, 052, 053 |
| **C** | Chuyển bài cũ (P2) | 044, 045 |

Đợt A có luôn sao lưu và mở bài cũ, vì phát hành đổi thư mục mà thiếu hai phần đó là mất bài một cách âm thầm.

| Phần | File |
| --- | --- |
| Thiết lập, danh sách nơi chứa bài, tìm bài | `src/QLPM.Core/Classroom/SubmissionFolders.cs` (mới) |
| Kiểm thư mục | `src/QLPM.Core/Classroom/FolderCheck.cs` (mới). Dùng lại `QlpmPaths.IsInProtectedFolder` |
| Chép, kiểm, xóa khi chuyển bài | `src/QLPM.Core/Classroom/SubmissionMover.cs` (mới) |
| Nhận bài, giao bài | `src/QLPM.Core/Classroom/Assignments.cs` |
| Báo lỗi thu bài | `src/QLPM.Core/Teacher/TeacherServer.cs`, `Classroom/AssignmentStatus.cs` |
| Sao lưu, khôi phục | `src/QLPM.Core/Backup/BackupArchive.cs`, `RestoreJob.cs` |
| Chuyển bài, dùng chung cho hai màn hình | `src/QLPM.Console/Features/Assignments/SubmissionMoves.cs` (mới) |
| Thẻ Cài đặt | `src/QLPM.Console/Features/Assignments/SubmissionFolderCard.xaml` (mới) |
| Cảnh báo, nút Mở thư mục | `src/QLPM.Console/Features/Assignments/AssignmentsPage.xaml` |
| `--open-submissions` | `src/QLPM.Console/App.xaml.cs`, xử lý trước bước khôi phục và trước khi tạo cửa sổ chính, xong thì thoát |
| Trình cài | `installer/QLPM-GiaoVien.iss`, `installer/scripts/teacher-setup.ps1` |

## Điểm cần cẩn thận

- `AssignmentBook` nhận một `SubmissionFolders` thay cho chuỗi `submissionsRoot`. Thư mục được lấy một lần ở đầu `Accept`, nên đổi giữa chừng không tách một lần nộp ra hai nơi.
- Lưu bài: chép vào `~dang-nhan-<id>`, đối chiếu dung lượng, đổi tên, rồi mới ghi sổ. Lỗi I/O ở thư mục đang dùng thì chuyển `failed` và làm lại từ đầu ở nơi lưu tạm. Lỗi khi ghi sổ không phải lỗi thư mục: không thử lại, xóa thư mục vừa tạo như hiện nay.
- Kiểm tra gửi trùng ("bad-id") xét theo id lần nộp trong sổ, không chỉ theo thư mục, vì lần gửi trước có thể nằm ở nơi khác.
- `AssignmentBook.Add` bỏ bước tạo thư mục. Thư mục được tạo khi có bài nộp đầu tiên hoặc khi giáo viên bấm mở.
- Kiểm ổ mạng có thể treo hàng chục giây: chạy ở luồng nền, có giới hạn 10 giây, quá giờ là `cannot-write`.
- Trình cài đưa đường dẫn cho PowerShell qua file, không ghép vào dòng lệnh: thiết lập cũ do tài khoản thường ghi được.
- Trình cài thử ghi bằng `ExecAsOriginalUser`, vì tài khoản admin ghi được không có nghĩa là giáo viên ghi được. Không chạy được bằng tài khoản gốc thì bỏ bước thử và ghi vào trang Kết quả. Console vẫn kiểm lại khi mở phòng.
- `RestoreJob.CheckSpace` đang coi mọi thứ cùng ổ. Thêm phần kiểm chỗ trống cho ổ chứa bài nộp.

## Đối chiếu constitution

| Nguyên tắc | Cách đáp ứng |
| --- | --- |
| II | Tên file, thư mục từ máy HS vẫn qua `IsSafeName`, `SafeFolderName`. Mã `teacher-io` không nhận từ máy HS |
| III | Không đổi thông điệp. Bản ghi bài cũ đọc được nguyên trạng |
| IV | Không tự chuyển, không tự xóa bài. Chuyển thì đối chiếu SHA-256 trước khi xóa bản cũ. Lỗi ghi hiện cho GV |
| V | Cảnh báo khi chọn ổ mạng hoặc ổ tháo được, vì có tên và bài của học sinh |
| VII | Luật chọn, kiểm, tìm, chuyển ở Core, có test |
| VIII | Đổi thư mục và chuyển bài có trong nhật ký hoạt động |
