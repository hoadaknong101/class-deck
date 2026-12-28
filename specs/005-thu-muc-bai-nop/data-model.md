# Dữ liệu

## 1. Thiết lập của máy

`%ProgramData%\QLPM\giao-vien\bai-nop.json`. Trình cài tạo thư mục `giao-vien` với quyền ghi cho Users (đặt riêng, vì trình cài học sinh khóa quyền ghi ở `%ProgramData%\QLPM`). Ghi `.tmp` rồi đổi tên. UTF-8.

| Trường | Nghĩa |
| --- | --- |
| `format` | 1 |
| `folder` | thư mục đang dùng, đường dẫn đầy đủ |
| `previous` | các thư mục từng dùng, mới nhất trước, không trùng. Đổi thư mục thì thêm thư mục cũ vào đây, kể cả thư mục mặc định. Chỉ bỏ ra khi đã chuyển hết bài |
| `changedAt`, `changedBy` | lúc đổi (UTC), `setup` hoặc `console` |

- Không có file: thư mục mặc định, `previous` rỗng.
- File hỏng hoặc `folder` không qua được FR-021: dùng thư mục mặc định, báo giáo viên, không ghi đè file hỏng tới khi giáo viên chọn lại. `previous` có mục không qua được FR-021 thì bỏ qua mục đó.
- Đặt `QLPM_DATA_DIR` thì file nằm trong thư mục thử, như mọi dữ liệu khác.
- Console đọc lại file khi mở phòng, không giữ khóa file.

## 2. Các nơi chứa bài nộp

| Nơi | Đường dẫn | Ghi bài mới |
| --- | --- | --- |
| Đang dùng | `folder` | có |
| Lưu tạm | `%LocalAppData%\QLPM\bai-nop-tam` | khi nơi đang dùng lỗi |
| Từng dùng | `previous[]` | không |

Bố cục bên trong giống nhau, giữ như 001: `[<lớp>\]<bài> (<6 ký tự id>)\<máy> - <HS> - <giờ>\`. Lúc đang ghi, thư mục lần nộp mang tên `~dang-nhan-<id lần nộp>` và được đổi tên khi đủ file. Lúc chuyển bài, bản cũ được đổi tên thành `~da-chuyen-*` rồi mới xóa. Thư mục `~dang-nhan-*` cũ hơn một ngày thì dọn khi mở phòng, ở thư mục đang dùng và nơi lưu tạm.

`SubmissionRecord.Folder` không đổi kiểu, vẫn là đường dẫn đầy đủ lúc lưu. Khi mở: có thư mục đó thì dùng, không thì lấy phần tương đối. Phần tương đối là phần sau thư mục gốc đã biết; không khớp gốc nào thì lấy ba cấp cuối (bài có lớp) hoặc hai cấp cuối.

## 3. Trạng thái thư mục đang dùng

| Trạng thái | Khi nào | Bài mới vào đâu |
| --- | --- | --- |
| `ok` | lần kiểm hoặc lần ghi gần nhất đạt | thư mục đang dùng |
| `failed` (kèm lý do) | kiểm hoặc ghi lỗi | nơi lưu tạm, không thử nơi đang dùng cho từng bài, để ổ mạng treo không làm các máy chờ |

`failed` về `ok` khi một lần kiểm đạt: tự động mỗi 60 giây, khi bấm Kiểm tra lại, hoặc khi đổi thư mục.

## 4. Mã kết quả kiểm thư mục

| Mã | Mức |
| --- | --- |
| `not-absolute`, `too-long`, `system-folder`, `nested` (nằm trong hoặc chứa thư mục bài nộp khác), `cannot-create`, `cannot-write` | từ chối |
| `personal-folder`, `removable`, `network`, `low-space` | cảnh báo. Trình cài từ chối `removable`, `network` |

## 5. Mã lỗi thu bài mới

`teacher-io`: máy giáo viên không ghi được. Chỉ dùng trong Console (`CollectError`), không gửi qua mạng. Máy học sinh vẫn nhận `io-error`. Mã này đến từ máy học sinh thì coi là mã lạ.
