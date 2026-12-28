# Đặc tả tính năng

Mỗi tính năng một thư mục `specs/<số 3 chữ số>-<tên-ngắn>/`. Bố cục theo [GitHub Spec Kit](https://github.com/github/spec-kit), nên sau này cài công cụ đó thì dùng tiếp được. Hiện repo chỉ dùng bố cục, không cần cài gì.

## Danh sách

| Số | Tính năng | Trạng thái |
| --- | --- | --- |
| [001](001-giao-bai/spec.md) | Giao bài: gom Giao bài và Bài nộp vào một màn hình, nộp muộn, chấm và trả bài, bản nháp, bài mẫu | Đang làm. Cả năm đợt đã code, còn chạy thử `quickstart.md` với máy học sinh thật |
| [002](002-giao-dien/spec.md) | Quy tắc giao diện cho mọi màn hình: màu, chữ, bố cục, thành phần, câu chữ | Đang làm: cả bốn đợt đã code, còn chờ Andy xem |
| [003](003-sao-luu/spec.md) | Sao lưu dữ liệu giáo viên ra một file và khôi phục, tự lưu trước khi khôi phục | Đang làm, Andy chưa duyệt đặc tả |
| [004](004-len-lop/spec.md) | Lên lớp đầu năm: tạo lớp của năm học mới từ lớp cũ | Đang làm, Andy chưa duyệt đặc tả |
| [005](005-thu-muc-bai-nop/spec.md) | Chọn thư mục lưu bài nộp ở trình cài và Cài đặt, lưu tạm khi thư mục không ghi được | Đang làm: cả ba đợt đã code, còn chạy thử `quickstart.md` |

Trạng thái đi theo thứ tự: Bản nháp, Đã duyệt, Đang làm, Xong. Chỉ Andy chuyển sang Đã duyệt.

## Các file trong một đặc tả

| File | Trả lời câu hỏi | Không chứa |
| --- | --- | --- |
| `spec.md` | Ai cần gì, thế nào là đúng? | Tên lớp, tên hàm |
| `research.md` | Hiện trạng ra sao, vì sao chọn cách này? | Yêu cầu mới |
| `plan.md` | Làm bằng cách nào, chia mấy đợt? | Mã đầy đủ |
| `data-model.md` | Dữ liệu và trạng thái nào? | Bố cục màn hình |
| `contracts/` | Giao thức, màn hình, chữ hiển thị chính xác? | Lý do |
| `tasks.md` | Làm gì, theo thứ tự nào, xong khi nào? | Quyết định chưa có ở file khác |
| `quickstart.md` | Thử bằng tay thế nào? | |

Các file mâu thuẫn nhau thì `spec.md` đúng. Constitution đứng trên `spec.md`.

Riêng 002 áp dụng cho mọi màn hình. Phần giao diện của đặc tả khác chỉ ghi điều riêng của tính năng. Khác với 002 thì phải nói rõ là ngoại lệ và lý do.

## Quy trình

1. **Đặc tả.** Viết `spec.md` từ yêu cầu của Andy. Điều chưa rõ ghi `[CẦN LÀM RÕ: …]`.
2. **Làm rõ.** Hỏi Andy các mục đó, ghi câu trả lời kèm ngày vào phần "Làm rõ" của `spec.md`.
3. **Kế hoạch.** Đọc code thật, viết `research.md`, `plan.md`, `data-model.md`, `contracts/`. Đối chiếu constitution.
4. **Chia việc.** Viết `tasks.md`. Mỗi việc có đường dẫn file, mã FR và điều kiện "Xong khi".
5. **Duyệt.** Andy duyệt, đổi trạng thái.
6. **Làm.** Mỗi đợt trong `tasks.md` là một PR chạy được. Viết test trước, thấy test đỏ rồi mới viết code.
7. **Nghiệm thu.** Chạy `quickstart.md`, đối chiếu tiêu chí thành công, đổi trạng thái sang Xong.

## Cách viết yêu cầu

- `FR-xxx`: yêu cầu chức năng. Số không dùng lại. Yêu cầu bỏ đi thì gạch và ghi lý do.
- `US-x`: luồng người dùng, có ưu tiên P1 (bắt buộc), P2, P3 và kịch bản Cho / Khi / Thì.
- `SC-xxx`: tiêu chí thành công đo được.
- Mẫu câu: "Khi `<điều kiện>`, hệ thống PHẢI `<hành vi>`". Mỗi yêu cầu một hành vi.
