# Hợp đồng: câu chữ

## 1. Từ dùng

| Dùng | Không dùng |
| --- | --- |
| file `[CẦN LÀM RÕ LR-3]` | tệp |
| em (nói với học sinh) `[CẦN LÀM RÕ LR-2]` | bạn, các bạn |
| anh/chị (nói với giáo viên), hoặc bỏ chủ ngữ | bạn, thầy/cô |
| muộn | trễ |
| máy trực tuyến | máy online, máy đang bật |
| Hủy | Huỷ, Cancel, Bỏ qua |
| Xóa | Xoá, Delete |
| Đóng | OK, Thoát (trừ thoát hẳn chương trình) |
| Đặt lại lọc | Làm mới lọc, Reset |
| Xuất Excel… | Export |
| lớp, khối, môn, năm học | class, grade |

Viết tắt chỉ được dùng ở chỗ hẹp (tiêu đề cột, nút trên thanh công cụ, nhãn): `GV`, `HS`, `STT`, `DS`. Câu đầy đủ, hộp thoại và mọi chữ trên máy học sinh viết đủ "giáo viên", "học sinh".

"Bạn" vẫn dùng khi nói về bạn cùng lớp: "Bạn ngồi cùng máy".

Tên kỹ thuật (Helper, Ping, Agent, SHA-256) chỉ hiện ở màn hình quản trị.

## 2. Dạng câu

| Loại | Mẫu | Ví dụ |
| --- | --- | --- |
| Nút | động từ, thêm danh từ khi cần | `Thu bài`, `Thêm học sinh` |
| Nút làm trên nhiều thứ | có số lượng | `Giao cho 28 máy` |
| Hỏi xác nhận | câu hỏi có tên và số lượng, đoạn sau là hậu quả | `Xóa bài "Bài 3"?` rồi `12 lần nộp vẫn được giữ.` |
| Lỗi | điều hỏng, rồi việc cần làm | `Không đọc được file "de.docx". Hãy đóng file rồi thử lại.` |
| Trống | vì sao trống, bấm gì | `Chưa giao bài nào. Bấm Soạn bài mới để bắt đầu.` |
| Đang chạy | đang làm gì, tới đâu | `Đang gửi 12/28 máy…` |
| Bị khóa | lý do, không phải tên nút | `Không có máy trực tuyến.` |

- Chi tiết lỗi của .NET để cuối câu sau dấu hai chấm, hoặc chỉ ghi log.
- Câu trọn có dấu chấm. Nút, nhãn, tiêu đề không có.
- Không dùng dấu chấm than, trừ lời gọi học sinh ("Giáo viên gọi em!"). Code còn hai chỗ: "Sai khóa máy!", "Cảm ơn!".

## 3. Số, ngày, giờ

| Thứ | Dạng |
| --- | --- |
| Giờ trong ngày | `HH:mm` |
| Giờ kèm ngày trong năm | `HH:mm dd/MM` |
| Ngày đủ | `dd/MM/yyyy` |
| Ngày giờ trong file xuất, nhật ký | `dd/MM/yyyy HH:mm` |
| Số lẻ | dấu phẩy, theo `vi-VN`: `8,5` |
| Tỉ lệ đếm | `12/28` |
| Dung lượng | `3,2 MB` |
| Nhiều mẩu trên một dòng | ngăn bằng ` · ` |

Giờ lưu theo UTC, hiện theo giờ máy (`ToLocalTime`).
