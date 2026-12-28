# Danh sách việc

Viết test trước. Andy duyệt cả ba đợt ngày 2026-12-28, làm chung trong PR #31. Việc chưa đánh dấu là còn phải chạy trình cài thật hoặc máy học sinh thật.

## Đợt A. Cài đặt và nhận bài

- [x] **T001** **Test** rồi code `SubmissionFolders`: đọc, ghi, đổi thư mục, danh sách từng dùng, tìm bài. (FR-003, FR-004, FR-041, FR-042)
  - Xong khi: không có file thì ra mặc định; file hỏng không bị ghi đè; đổi qua lại không có mục trùng; bài chép tay sang thư mục mới vẫn tìm ra.
- [x] **T002** **Test** rồi code `FolderCheck`. (FR-008, FR-020 đến FR-022)
  - Xong khi: có test cho từng mã ở `data-model.md` mục 4, junction trỏ vào Windows bị từ chối, file thử không còn lại, kiểm quá 10 giây thì trả lỗi.
- [x] **T003** **Test** rồi sửa `AssignmentBook.Accept`: chép, đổi tên khi đủ, lưu tạm khi lỗi. (FR-006, FR-030, FR-032, FR-034, FR-037)
  - Xong khi: lỗi ở file thứ hai của ba file vẫn lưu đủ ba file ở nơi tạm; đổi thư mục giữa hai lần nộp thì mỗi lần nằm trọn một nơi; gửi trùng không tạo hai lần nộp dù khác nơi.
- [x] **T004** **Test** rồi sửa `AssignmentBook.Add`. (FR-036)
  - Xong khi: thư mục bị chặn thì vẫn giao được và chỉ có một bài trong sổ.
- [x] **T005** **Test** rồi thêm mã `teacher-io` khi thu bài. (FR-035)
  - Xong khi: bảng ghi lỗi ở máy giáo viên, máy HS vẫn nhận `io-error`.
- [x] **T006** **Test** rồi sửa sao lưu, khôi phục. (FR-050, FR-051)
  - Xong khi: bài ở ba nơi đều có trong file; thư mục không tới được có tên trong danh sách thiếu; khôi phục không đổi `bai-nop.json`; file sao lưu cũ vẫn khôi phục được.
- [x] **T007** Thẻ Thư mục bài nộp. Ghi nhật ký `submissions.folder`. (FR-001, FR-006, FR-007)
- [x] **T008** Dải cảnh báo, kiểm khi mở phòng và khi soạn bài, chuyển bài lưu tạm, chọn nơi khi mở thư mục. (FR-025, FR-031, FR-033, FR-043)
  - Chuyển bài lưu tạm dùng `SubmissionMover`, viết ở việc này kèm test: chép, đối chiếu SHA-256, xóa bản cũ.
- [x] **T009** Test đầu-cuối: thư mục bị chặn, học sinh nộp, có mã kiểm tra. (SC-001, SC-005)
- [ ] **T010** Sửa đường dẫn trong `README.md`, `docs/protocol.md`, 001, 003. Test Windows, `quickstart.md` K1 đến K7, kiểm theo 002.

## Đợt B. Trình cài

- [x] **T020** `teacher-setup.ps1`: thêm việc đọc, kiểm, ghi thiết lập; tạo thư mục `giao-vien`. (FR-003, FR-005, FR-023, FR-024)
  - Xong khi: đường dẫn có dấu, dấu nháy đơn, khoảng trắng đều đúng; thư mục có sẵn không bị đổi quyền (so `icacls` trước và sau).
- [ ] **T021** Trang chọn thư mục, tham số `/BAINOP`. (FR-002, FR-005)
- [ ] **T022** `--open-submissions` và lối tắt. (FR-052)
  - Xong khi: bấm lối tắt lúc Console đang mở không mở thêm Console.
- [ ] **T023** Gỡ cài đặt giữ bài ở mọi thư mục. (FR-053)
- [ ] **T024** Sửa `installer/README.md`. Đóng bộ cài, chạy K8 đến K11 trên máy ảo.

## Đợt C. Chuyển bài cũ

- [x] **T030** **Test** rồi mở rộng `SubmissionMover`: nhiều thư mục nguồn, hủy, chạy lại. (FR-044, FR-045, SC-004)
  - Xong khi: test dừng ở từng file rồi chạy lại ra đủ file; trùng tên khác nội dung không mất bản nào; hết bài thì thư mục cũ ra khỏi `previous`.
- [x] **T031** Hộp chuyển bài, tiến độ, nhật ký `submissions.move`. (FR-040, FR-044, FR-045)
- [ ] **T032** Test Windows, K12, K13.
