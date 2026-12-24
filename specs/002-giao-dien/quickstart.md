# Kiểm một màn hình

Làm cho mọi PR có sửa `.xaml` hoặc code dựng giao diện.

## 1. Tự kiểm bằng lệnh

Chạy ở gốc repo, trong Git Bash hoặc Linux, sau khi đã commit. Lệnh chỉ xét dòng mới thêm so với `main`.

```bash
bash specs/002-giao-dien/kiem-tra.sh
```

Rồi chạy test `UiStyleTests`. Nó đếm lỗi của từng file: màn hình mới phải bằng 0, file cũ không được vượt số trong `tests/QLPM.Tests/UiStyleDebt.txt`. Sửa bớt nợ thì hạ số trong file đó. Không nâng số để test xanh.

Mỗi dòng in ra là một chỗ nghi sai. Sửa, hoặc ghi lý do trong PR. Lệnh chỉ bắt lỗi viết trên một dòng, không thay mục 2.

## 2. Tự kiểm bằng mắt

- [ ] Dùng lại kiểu có sẵn, không tạo kiểu trùng tên (FR-001, FR-002)
- [ ] Mỗi nút đúng vai trò, một hàng không quá một nút xanh dương (FR-040, FR-041)
- [ ] Enter không kích hoạt việc xóa hay gửi tới máy học sinh (FR-042)
- [ ] Trạng thái có chữ, bảng trống có câu hướng dẫn, nút bị khóa có lý do (FR-015, FR-046, FR-047)
- [ ] Từ dùng đúng bảng ở `contracts/cau-chu.md` (FR-051)
- [ ] Hộp thoại với nội dung ngắn nhất không thừa khoảng trống dưới hàng nút (FR-034)
- [ ] Đi hết màn hình bằng Tab, Enter, Esc, luôn thấy đang ở đâu (FR-060 đến FR-063)

## 3. Chụp trên Windows

Linux biên dịch được nhưng không mở được cửa sổ WPF. PR làm trên Linux phải ghi rõ là chưa chụp.

| Ảnh | Giao diện | Cỡ |
| --- | --- | --- |
| 1 | Sáng | 1440 × 880 |
| 2 | Tối | 1440 × 880 |
| 3 | Sáng | 1100 × 660 |

Khi chụp phải có: một dòng đang chọn trong bảng, một dòng cảnh báo hoặc lỗi, một nút bị khóa. Đang mở màn hình thì đổi Sáng sang Tối: mọi chữ đổi theo ngay. Màn hình máy HS chỉ cần ảnh 1, theo cỡ thật của cửa sổ.

Ảnh không có tên học sinh thật.
