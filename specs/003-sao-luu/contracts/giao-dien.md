# Hợp đồng: giao diện

Thẻ **Sao lưu dữ liệu** trong trang Cài đặt, ngay sau thẻ Khóa giáo viên.

| Phần | Nội dung |
| --- | --- |
| Dòng đầu | `Sao lưu gần nhất: 08:15 24/12/2026 (E:\…)`, hoặc `Chưa sao lưu lần nào.` Dòng nhắc bên dưới: chưa sao lưu thì `Nên sao lưu ngay…`, quá 30 ngày thì `Đã quá 30 ngày. Nên sao lưu lại…` |
| Mô tả | có gì trong file, khóa GV phải xuất riêng, file không có mật khẩu |
| Ô đánh dấu | `Kèm bài học sinh đã nộp`, mặc định bật |
| Nút | `Sao lưu…` (`PrimaryButton`), `Khôi phục…`, `Mở bản tự lưu…` (khóa khi chưa có bản nào) |
| Đang chạy | thanh tiến độ, `Đang sao lưu 120/400 file…`, nút `Hủy`. Các nút khác khóa |

## Hộp hỏi khôi phục

Nút `Khôi phục` kiểu `Kind.Danger`, Enter là Hủy. Danh sách: ngày và máy sao lưu, số lớp và học sinh, số đề, số bài thi, số bài đã giao, có bài nộp hay không.

> Thay dữ liệu hiện tại bằng bản sao lưu lúc 08:15 24/12/2026?
>
> Lớp học, đề thi, kết quả thi, bài đã giao, điểm và thiết lập hiện tại sẽ được thay. Dữ liệu hiện tại được tự lưu trước, lấy lại được ở nút Mở bản tự lưu. Bài học sinh đã nộp không bị xóa.
>
> QLPM sẽ đóng phòng và mở lại.

## Sau khi mở lại

- Xong: `Đã khôi phục từ bản sao lưu lúc …` kèm nơi để bản tự lưu và số bài nộp đã thêm, số giữ nguyên.
- Lỗi: nói lý do và `Dữ liệu vẫn như trước.`
- Đổi dở mà không lùi được: nói mở lại QLPM để làm tiếp, rồi thoát.
