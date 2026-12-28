# Dữ liệu

## 1. File `.qlpmbackup`

Là file zip, gồm `manifest.json` và các mục dữ liệu.

| Đường dẫn trong zip | Về đâu | Kiểu thay |
| --- | --- | --- |
| `data/classes/`, `data/assignments/`, `data/quizzes/`, `data/rooms/` | thư mục dữ liệu GV | thay |
| `data/teacher.json` | thư mục dữ liệu GV | thay |
| `files/Đề thi/`, `files/Bài mẫu/`, `files/Bài giảng AI/` | `C:\QLPM` | thay |
| `files/Bài nộp/` | thư mục bài nộp đang dùng ([005](../005-thu-muc-bai-nop/data-model.md)) | chỉ thêm |

`manifest.json`:

| Trường | Nghĩa |
| --- | --- |
| `format` | 1. Số lớn hơn thì bản này từ chối |
| `appVersion` | bản QLPM tạo file |
| `createdAt`, `computer` | lúc tạo (UTC), tên máy GV |
| `units` | các mục có mặt lúc sao lưu. Mục trống vẫn ghi, để khôi phục ra đúng là trống |
| `counts` | số lớp, học sinh, đề, bài thi, bài đã giao |
| `files` | mỗi file một dòng: đường dẫn, dung lượng, SHA-256 |

Bỏ qua khi sao lưu: `*.tmp`, `~$*` (file khóa của Word), chính file đang ghi. Thư mục là liên kết (junction) thì không đi vào và tính là file bị thiếu.

## 2. Thư mục làm việc

| Đường dẫn | Chứa |
| --- | --- |
| `%LocalAppData%\QLPM\backups\` | bản tự lưu trước khi khôi phục, `last.json` (lần sao lưu gần nhất) |
| `%LocalAppData%\QLPM\restore\pending.json` | lần khôi phục đang chờ |
| `%LocalAppData%\QLPM\restore\new\`, `old\` | phần dữ liệu GV: bản mới đã kiểm, bản cũ vừa dời ra |
| `C:\QLPM\.khoi-phuc\new\`, `old\` | như trên cho phần ở `C:\QLPM` |

## 3. Trạng thái khôi phục

| `state` | Nghĩa | Lần mở Console kế tiếp |
| --- | --- | --- |
| không có file | không có gì chờ | dọn phần chép dở, mở bình thường |
| `ready` | đã chép và kiểm xong, chưa đổi gì | dưới 30 phút: tự lưu bản hiện tại, chuyển `swapping`. Quá 30 phút: bỏ, vì GV có thể đã làm việc tiếp |
| `swapping` | đã tự lưu, đang đổi từng mục | làm tiếp |

Đổi một mục: dời bản đang dùng sang `old`, rồi dời bản ở `new` vào chỗ. Bản ở `new` không còn nghĩa là mục đó đã xong, nên chạy lại bao nhiêu lần cũng ra một kết quả. Một mục lỗi thì đổi ngược các mục đã xong. Không đổi ngược được thì giữ nguyên `pending.json`, không mở Console, để lần sau làm tiếp.
