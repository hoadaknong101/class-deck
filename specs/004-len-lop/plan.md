# Kế hoạch

Một đợt, chung PR với 003. Chỉ cập nhật Console.

| Phần | File |
| --- | --- |
| Lập danh sách lên lớp, đổi tên lớp, chọn năm học | `src/QLPM.Core/Classroom/ClassPromotion.cs` |
| Thêm nhiều lớp một lần | `ClassBook.AddClasses` |
| Hộp Lên lớp | `src/QLPM.Console/Features/Classes/PromoteWindow.xaml` |
| Nút mở, nhãn năm học | `ClassesPage`, ô chọn lớp ở mục Tiến bộ của `QuizPage` |

## Vì sao

- **Tạo lớp mới thay vì sửa lớp cũ.** `QuizRecord.ClassId` và `AssignmentRecord.ClassId` trỏ vào id lớp. Đổi tên lớp cũ thì điểm năm trước hiện dưới tên lớp mới. Tạo mới cũng làm việc quay lại đơn giản: xóa lớp vừa tạo.
- **Học sinh giữ nguyên id** ở lớp mới, để sau này nối được hồ sơ qua các năm.

## Hộp Lên lớp

Cửa sổ 760 px. Trên: ô chọn năm học nguồn và chữ năm học mới. Giữa: bảng có ô đánh dấu, lớp cũ, môn, số học sinh, ô tên lớp mới, ghi chú. Dưới: nút `Tạo 6 lớp` (`PrimaryButton`, khóa khi chưa chọn lớp nào) và `Hủy`. Lỗi hiện ngay trên hàng nút.
