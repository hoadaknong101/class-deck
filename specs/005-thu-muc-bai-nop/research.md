# Hiện trạng và lý do chọn

Đọc từ code tại `16c5470`. Chưa tái hiện lỗi trên máy Windows thật.

## Hiện trạng

| Gì | Ở đâu | Nhận xét |
| --- | --- | --- |
| Đường dẫn | `QlpmPaths.SubmissionsDir`, cố định | Chỉ biến `QLPM_DATA_DIR` (dùng khi thử) đổi được |
| Quyền ghi | `installer/QLPM-GiaoVien.iss`, mục `[Dirs]`: `users-modify` trên `Bài nộp` | Trong điều kiện thường, tài khoản giáo viên ghi được. Inno Setup không báo khi không đặt được quyền |
| Nhận file | `TeacherServer`: ghép vào `%TEMP%\QLPM-inbound`, kiểm SHA-256, rồi gọi `AssignmentBook.Accept` | File luôn qua ổ chứa `%TEMP%` trước. Ổ đó đầy thì đổi thư mục không giúp được |
| Lưu | `Accept` dùng `File.Move` từng file vào thư mục đích, lỗi thì xóa thư mục đích | Hỏng ở file thứ hai thì file thứ nhất, đã dời khỏi chỗ tạm, bị xóa theo: không còn gì để lưu lại chỗ khác. Mất điện giữa chừng để lại thư mục thiếu file |
| Báo lỗi | `HandleSubmitAsync` trả `io-error` | Máy HS dịch mã này thành "không đọc/ghi được file bài làm". Khi thu bài, `AssignmentStatus.KnownError` dịch thành "máy học sinh không đọc hoặc ghi được file". Cả hai đều sai chỗ. Tự nộp lỗi thì GV chỉ có một dòng log |
| Giao bài | `AssignmentBook.Add` lưu bản ghi rồi mới `CreateDirectory` | Thư mục bị chặn thì form báo "Không lưu được bài" và bỏ file kèm, nhưng bài đã nằm trong sổ. GV bấm lại là có hai bài |
| Mở bài cũ | `SubmissionRecord.Folder` là đường dẫn đầy đủ | Đổi thư mục thì bài cũ vẫn mở được. Chép tay sang ổ khác thì hỏng |
| Sao lưu | `BackupRoots.Resolve("files/Bài nộp")` | Chỉ biết một thư mục. Không sửa thì sau khi đổi, bản sao lưu thiếu bài cũ mà không báo |

## Vì sao ổ C có thể bị chặn

Các khả năng, chưa biết máy của Andy là cái nào: chính sách của trường siết quyền ổ C; phần mềm diệt virus; Controlled Folder Access có thêm `C:\QLPM` vào danh sách bảo vệ (mặc định Windows chỉ bảo vệ các thư mục cá nhân); thư mục bị xóa rồi tạo lại bằng tài khoản khác; ổ đầy. Controlled Folder Access chặn **theo chương trình**, nên file thử phải do chính Console ghi mới có ý nghĩa.

## Vì sao chọn cách này

- **Thiết lập theo máy, không để trong `teacher.json`.** Trình cài chạy bằng quyền admin, có thể là tài khoản khác tài khoản giáo viên, nên không biết chắc `%LocalAppData%` nào để ghi. Để hai nơi thì phải đặt luật nơi nào thắng, và cài đè dễ xóa mất lựa chọn trong Cài đặt. Một file chung ở `%ProgramData%` tránh cả hai. File này không nằm trong bản sao lưu, nên khôi phục sang máy không có ổ D không kéo theo đường dẫn sai.
- **Trình cài không cấp quyền trên thư mục có sẵn.** File thiết lập cho tài khoản thường ghi. Nếu trình cài tin nó và cấp quyền ghi cho mọi người, một tài khoản thường có thể trỏ vào thư mục hệ thống rồi chờ admin nâng cấp để chiếm quyền. Tài liệu Inno Setup cũng khuyên chỉ đặt quyền trên thư mục riêng của ứng dụng: <https://jrsoftware.org/ishelp/topic_dirssection.htm>.
- **Nơi lưu tạm là `%LocalAppData%\QLPM\bai-nop-tam`.** Sổ bài đã nằm cùng chỗ này: nếu không ghi được ở đây thì cũng không ghi được sổ, không thể nhận bài.
- **Chép thay vì dời file khi nhận bài.** Giữ bản tạm tới khi lưu xong thì mới còn file để lưu sang nơi khác. File chép cũng nhận quyền của thư mục đích, còn file dời trong cùng ổ mang theo quyền của `%TEMP%`.
- **Không đổi giao thức.** Bài lưu tạm vẫn là nộp thành công, nên máy HS không cần biết. Trường hợp hiếm còn lại (FR-034) vẫn trả `io-error`, vì mã mới sẽ hiện nguyên chữ mã trên máy HS bản cũ.
- **Lối tắt trỏ vào Console.** Lối tắt do trình cài tạo, tài khoản thường có thể không sửa được. Cho nó gọi `QLPM.Console.exe --open-submissions` thì không bao giờ phải sửa.

## Phương án đã bỏ

| Phương án | Vì sao bỏ |
| --- | --- |
| Đổi mặc định sang ổ D | Nhiều máy không có ổ D, hoặc ổ D là phân vùng khôi phục |
| Chuyển cả `C:\QLPM` sang ổ khác | Andy chỉ yêu cầu bài nộp. Khôi phục (003) dựa vào đổi tên trong cùng ổ, đụng vào rủi ro cao hơn |
| Từ chối bài khi thư mục hỏng | Đúng lỗi Andy đang gặp |
| Tự chuyển bài cũ khi đổi thư mục | Có thể nhiều GB, chạy giữa giờ học, lỗi giữa chừng khó giải thích |
