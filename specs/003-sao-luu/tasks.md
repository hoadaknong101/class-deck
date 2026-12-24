# Danh sách việc

- [x] **T001** **Test** rồi code tạo file sao lưu. (FR-001 đến FR-006)
  - Xong khi: file có đủ mục, không có khóa và nhật ký, hủy giữa chừng không để lại gì, file thiếu được liệt kê.
- [x] **T002** **Test** rồi code đọc và kiểm file. (FR-020, FR-021)
  - Xong khi: từ chối file không phải zip, đường dẫn `..`, mục lạ, file bị sửa, bản mới hơn.
- [x] **T003** **Test** rồi code thay dữ liệu. (FR-023 đến FR-026, SC-001 đến SC-003)
  - Xong khi: dừng ở từng bước đổi tên rồi chạy lại đều ra dữ liệu mới, lỗi thì lùi về dữ liệu cũ, bài nộp không mất.
- [x] **T004** Thẻ Sao lưu dữ liệu trong Cài đặt. (FR-002, FR-003, FR-007, FR-008, FR-022, FR-029)
- [x] **T005** Đóng phòng, mở lại, báo kết quả, ghi nhật ký. (FR-027, FR-028)
- [x] **T006** Chạy test trên Windows, chụp thẻ theo `specs/002-giao-dien/quickstart.md`.
- [ ] **T007** Chạy `quickstart.md`. Đã đạt K1, K2, K3, K5 (2026-12-24, dữ liệu giả). Còn K4, K6, K7.
- [x] **T008** Nhật ký hoạt động không báo hỏng nhầm dòng có ngày giờ. (FR-028)
  - Xong khi: dòng `restore.requested` kiểm đúng sau khi mở lại, và dòng do bản 0.3.0 ghi cũng kiểm đúng.
