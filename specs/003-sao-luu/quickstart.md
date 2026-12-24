# Kịch bản thử

Dùng dữ liệu giả và biến `QLPM_DATA_DIR` trỏ vào thư mục thử.

| Mã | Các bước | Phải thấy |
| --- | --- | --- |
| **K1** | Tạo 2 lớp, 1 đề, 1 bài đã giao. Sao lưu. | Có file, dòng Sao lưu gần nhất đổi ngay |
| **K2** | Xóa một lớp, sửa tên lớp kia. Khôi phục file K1. | Hộp hỏi đúng số lượng. Console tự mở lại. Hai lớp như lúc sao lưu |
| **K3** | Bấm Mở bản tự lưu, chọn bản mới nhất, khôi phục. | Về đúng trạng thái trước K2 |
| **K4** | Chép file K1 sang máy khác chưa có dữ liệu, khôi phục. Nhập khóa đã xuất. | Đủ lớp, đề, điểm. Máy học sinh cũ nhận lệnh |
| **K5** | Sửa vài byte giữa file bằng trình soạn hex, khôi phục. | Báo file hỏng. Dữ liệu không đổi |
| **K6** | Tắt nguồn máy ảo lúc đang hiện "Đang khôi phục". Mở lại. | Dữ liệu trọn vẹn của một trong hai bản |
| **K7** | Sao lưu ra USB, rút USB giữa chừng. | Báo lỗi, Console vẫn chạy |
