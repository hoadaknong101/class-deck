# Hợp đồng: giao diện

## 1. Thẻ Thư mục bài nộp (Cài đặt)

Ngay trước thẻ Sao lưu dữ liệu. Kiểu `SettingsCard`, icon `FolderOpen24`.

| Phần | Nội dung |
| --- | --- |
| Đường dẫn | `D:\QLPM\Bài nộp`, chữ chọn được, xuống dòng khi dài |
| Trạng thái | `Ghi được · còn 120 GB trống`, `Đang kiểm tra…`, hoặc lý do lỗi bằng `ErrorText` |
| Mô tả | `Bài học sinh nộp được lưu ở đây, dùng chung cho mọi tài khoản trên máy này. Điểm và danh sách bài vẫn lưu trong hồ sơ Windows của giáo viên: hãy sao lưu riêng.` |
| Nút | `Đổi thư mục…` (`PrimaryButton`), `Mở thư mục`, `Dùng mặc định…` (khóa khi đang là mặc định) |
| Bài cũ (đợt C) | `Còn bài ở 1 thư mục cũ: C:\QLPM\Bài nộp`, nút `Chuyển sang thư mục này…` |

`Đổi thư mục…` mở hộp chọn thư mục của Windows. Chọn gốc ổ thì hộp hỏi dưới đây hiện đường dẫn đã thêm `\QLPM\Bài nộp`.

> Lưu bài nộp vào "D:\QLPM\Bài nộp"?
>
> Bài nộp từ bây giờ sẽ vào thư mục này. Bài đã nộp vẫn ở chỗ cũ và vẫn mở được.

Có cảnh báo thì thêm vào đoạn sau. Nút: `Đổi thư mục`, `Hủy`.

| Mã | Chữ |
| --- | --- |
| `not-absolute` | `Đường dẫn không hợp lệ. Hãy chọn một thư mục trên máy, ví dụ D:\QLPM\Bài nộp.` |
| `too-long` | `Đường dẫn dài quá 100 ký tự. Hãy chọn thư mục gần gốc ổ hơn.` |
| `system-folder` | `Đây là thư mục của Windows hoặc của phần mềm. Hãy chọn thư mục khác.` |
| `nested` | `Thư mục này nằm trong, hoặc chứa, một thư mục bài nộp khác. Hãy chọn thư mục tách riêng.` |
| `cannot-create` | `Không tạo được thư mục "…": <lý do>. Hãy chọn ổ hoặc thư mục khác.` |
| `cannot-write` | `Không ghi được vào "…": <lý do>. Hãy chọn thư mục khác.` |
| `personal-folder` | `Windows hay chặn ghi vào Documents, Desktop và OneDrive. Nên chọn thư mục khác, ví dụ D:\QLPM\Bài nộp.` |
| `removable` | `Đây là ổ tháo được. Rút ra giữa giờ thì bài mới được lưu tạm trên máy này.` |
| `network` | `Đây là ổ mạng. Mất mạng thì bài mới được lưu tạm trên máy này. Người khác mở được ổ này sẽ thấy tên và bài của học sinh.` |
| `low-space` | `Ổ này chỉ còn 1,2 GB trống.` |

## 2. Cảnh báo trên trang Giao bài

Một dải ngang ở trên cùng trang, phía trên bộ lọc. Viền và chữ màu cảnh báo theo `mau-sac.md`, có icon, có chữ. Không dùng hộp thoại: cả lớp nộp cùng lúc sẽ chồng hộp.

| Lúc | Chữ | Nút |
| --- | --- | --- |
| Lỗi, chưa có bài lưu tạm | `Không ghi được vào "D:\QLPM\Bài nộp": ổ đĩa đầy. Bài nộp mới sẽ được lưu tạm trên máy này.` | `Kiểm tra lại`, `Đổi thư mục` |
| Lỗi, có bài lưu tạm | `Không ghi được vào "…": …. 12 lần nộp đang lưu tạm trên máy này, không mất bài.` | như trên |
| Hết lỗi, còn bài lưu tạm | `Thư mục bài nộp đã ghi được. Còn 12 lần nộp đang lưu tạm.` | `Chuyển vào thư mục bài nộp` |
| Nơi lưu tạm cũng lỗi | `Không lưu được bài của MAY-05, MAY-09. Hãy đổi thư mục hoặc dọn ổ đĩa, rồi cho học sinh nộp lại.` | `Kiểm tra lại`, `Đổi thư mục` |

`Đổi thư mục` mở Cài đặt tại thẻ ở mục 1. Mục menu Giao bài có dấu cảnh báo kèm tooltip khi dải này đang hiện, để thấy được từ trang khác.

Lỗi thu bài `teacher-io`: `máy giáo viên không ghi được bài`.

## 3. Nút Mở thư mục của một bài

Chỉ một nơi có bài thì mở luôn. Nhiều nơi thì bấm ra danh sách, mỗi mục là đường dẫn và số lần nộp: `D:\QLPM\Bài nộp · 8 lần nộp`.

## 4. Hộp chuyển bài

> Chuyển 240 file (1,3 GB) từ "C:\QLPM\Bài nộp" sang "D:\QLPM\Bài nộp"?
>
> Mỗi bài được chép và kiểm tra trước khi xóa bản cũ. Phòng máy vẫn dùng được trong lúc chuyển.

Nút `Chuyển`, `Hủy`. Đang chạy: thanh tiến độ, `Đang chuyển 120/240 file…`, nút `Hủy`. Xong: `Đã chuyển 238 file vào "D:\QLPM\Bài nộp".` Bài để nguyên vì trùng tên khác nội dung, hoặc vì có file đang mở, được đếm và liệt kê.

## 5. Trình cài giáo viên

Trang sau trang Chào mừng (tiêu đề `Thư mục lưu bài nộp`, dòng phụ `Bài học sinh nộp sẽ được lưu ở đâu?`), một ô đường dẫn và nút `Chọn…`.

| Phần | Nội dung |
| --- | --- |
| Mô tả | `Nên chọn ổ khác ổ C nếu ổ C hay bị chặn ghi hoặc bị đóng băng. Đổi lại được trong QLPM Console, mục Cài đặt.` |
| Điền sẵn | thư mục đang dùng, hoặc `C:\QLPM\Bài nộp` |
| Bấm Tiếp | kiểm theo mục 4 của `data-model.md`. Lỗi thì ở lại trang, chữ như bảng trên |
| Trang Kết quả | `Thư mục bài nộp: D:\QLPM\Bài nộp (đã ghi thử được).` |
| Dòng lệnh | `/BAINOP="D:\QLPM\Bài nộp"`. Đường dẫn sai khi cài im lặng thì dừng cài với mã lỗi, không tự dùng thư mục khác |
