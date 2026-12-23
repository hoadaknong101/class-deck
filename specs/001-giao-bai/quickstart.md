# Kịch bản thử: Giao bài

Làm theo cách chạy thử trên một máy ở [README](../../README.md#chạy-thử-trên-một-máy). Các kịch bản ghi **Phòng thật** cần nhiều máy hoặc máy ảo. Dùng tên HS giả.

Muốn nhiều Agent trên một máy thì cần nhiều tên máy, mà Agent lấy tên máy thật. K2, K3, K4, K7, K8 vì vậy cần máy ảo hoặc phòng thật.

| Mã | Đợt | Các bước | Phải thấy |
| --- | --- | --- | --- |
| **K1** Giao nhanh | A | 1. Chưa mở phòng, bấm Giao bài. 2. Mở phòng, một máy trực tuyến. 3. Soạn bài mới, gõ tên, thêm một file, bấm giao. 4. Thử từng lỗi ở bảng lỗi của form. | Trang mở được ở bước 1, nút giao khóa và có lý do. Bước 3 không quá 4 lần bấm. Trang ở lại chi tiết bài. Không còn mục Bài nộp. |
| **K2** Máy lỗi | A | 1. Ba máy, giao file khoảng 200 MB. 2. Rút mạng PC02 giữa chừng. 3. Sửa file gốc trên máy GV. 4. Cắm lại PC02, bật PC04 chưa có trong bài, bấm giao tiếp. | PC02 "Lỗi giao". Hộp hỏi nhắc PC04. PC02 và PC04 nhận bản trước khi sửa. PC01, PC03 không có file "(2)". |
| **K3** Theo dõi | A | PC01 nộp hai lần, PC02 nộp sau hạn, PC03 không nộp. Chọn một dòng trong lúc máy khác nộp. | "Đã nộp (lần 2)", "Nộp trễ", "Chưa nộp". Dòng đang chọn không nhảy. Các lần nộp có đủ hai lần. Mã kiểm tra khớp máy HS. |
| **K4** Thu và nhắc | A | 1. Nhắc. 2. Thu các máy chưa nộp. 3. Chọn PC01 đã nộp, thu thêm. 4. Đặt giới hạn 1 MB, để file 5 MB trong thư mục bài, thu. | Máy HS thấy tin nhắc và thông báo đã thu. PC01 có thêm một lần. Bước 4: đợt A hiện "Lỗi thu: quá giờ" sau 5 phút, đợt B hiện lý do dung lượng trong vài giây. |
| **K5** Đóng, hạn, xóa | A, B | 1. Đóng, cho HS nộp. 2. Thu khi đã đóng. 3. Mở lại, đặt hạn 1 phút, bật tự đóng khi tạo bài khác, tắt Console, chờ 2 phút, mở lại. 4. Nhân bản. 5. Xóa. | HS thấy câu tiếng Việt. Thu được. Bài thành Đã đóng. Form nhân bản có file. Xóa xong thư mục nộp còn. Nhật ký có đủ sự kiện. |
| **K6** Dữ liệu cũ | A | Chép `assignments\*.json` từ bản 0.2.0, mở Console mới. Đang soạn dở thì sang Phòng máy rồi quay lại. | Bài và bài nộp cũ còn đủ. Máy chưa nộp hiện "Chưa nộp". Nội dung soạn còn nguyên. |
| **K7** Hai phòng | A | Giao ở PHONG-1 cho PC01. Đổi sang PHONG-2 cũng có PC01. | Mặc định không thấy bài của PHONG-1. Chọn Mọi phòng thì thấy, nút thu bị khóa và ghi tên phòng. |
| **K8** Cả phòng | A | **Phòng thật**, từ 30 máy: cùng bấm Nộp bài trong khoảng 10 giây. | Đủ bài, trang không treo. Ghi lại thời gian từ lúc bấm tới dòng cuối cùng. |
| **K9** Không lẫn bài | B | 1. Giao "Bài 3", làm, giao tiếp một "Bài 3" khác. 2. Thu bài sau. 3. Khởi động lại Agent. 4. Mở Nộp bài ở bài đầu, bấm Nộp bài ở bài sau. | Hai thư mục. File zip chỉ có bài sau. Trạng thái đã nộp còn. Cửa sổ chuyển đúng bài. |
| **K10** Lỗi thu, bản cũ mới | B | 1. Thu thư mục rỗng, thư mục đã xóa, thư mục chưa sửa gì. 2. Console mới với Agent 0.2.0. 3. Console 0.2.0 với Agent mới. | Lý do đúng cho từng ca. Không cặp nào bị ngắt kết nối khi giao, nộp, thu. |
| **K11** Theo học sinh | C | Lớp giả 5 HS, hai HS trùng tên. Ba em chọn tên và nộp, một em nộp ở hai máy. | Năm dòng. Hai em trùng tên tách riêng. Em nộp hai máy có một dòng. |
| **K12** Ngoài danh sách | C | Một HS gõ tên lạ. Thu một máy chưa chọn tên. Gán bài đó cho một HS. Xuất báo cáo. | Đúng nhóm. Gán xong về đúng dòng. Excel có cả HS chưa nộp. |

## Ghi kết quả

Mỗi lần chạy, ghi trong PR: ngày, bản Console, bản Agent, Windows bản nào, số máy, kịch bản đạt hoặc không đạt. Kịch bản chưa chạy thì ghi là chưa chạy.
