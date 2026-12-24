# Đặc tả: Lên lớp đầu năm học

**Số**: 004 · **Trạng thái**: Đang làm · **Ngày**: 2026-12-24

**Yêu cầu gốc** (Andy, 2026-12-24): "làm luôn những tính năng còn thiếu đảm bảo không lỗi". Lên lớp đầu năm nằm trong danh sách đề xuất ngày 2026-12-20.

## Vấn đề

Đầu năm học, giáo viên phải tạo lại từng lớp và nhập lại danh sách. Sửa thẳng lớp 6A1 thành 7A1 thì điểm và bài của năm lớp 6 bị gắn sang lớp 7, vì kết quả thi đi theo lớp.

## Luồng người dùng

### US-1. Lên lớp hàng loạt (P1)

- **Cho** các lớp 6A1, 7A2 năm học 2026-2027, **khi** bấm Lên lớp và đồng ý, **thì** có thêm lớp 7A1, 8A2 năm học 2027-2028 với đủ học sinh, còn 6A1, 7A2 cũ giữ nguyên.
- **Cho** lớp 9A1, **khi** mở hộp Lên lớp, **thì** lớp này không được đánh dấu sẵn và có ghi là lớp cuối cấp.

## Yêu cầu

- **FR-001** Lên lớp PHẢI tạo lớp mới. KHÔNG ĐƯỢC sửa hay xóa lớp cũ, kết quả thi, bài đã giao của lớp cũ.
- **FR-002** Lớp mới PHẢI có năm học kế tiếp, khối tăng một, tên lớp đổi số khối ở đầu (`6A1` thành `7A1`, `10/2` thành `11/2`), giữ môn, giáo viên, ghi chú và danh sách học sinh.
- **FR-003** Giáo viên PHẢI chọn được lớp nào lên lớp và sửa được tên lớp mới trước khi tạo.
- **FR-004** Lớp cuối cấp (khối 5, 9, 12), khối không phải số, và lớp có tên không khớp khối PHẢI không được đánh dấu sẵn, có ghi lý do.
- **FR-005** Lớp mới trùng tên, môn, năm học với lớp đã có thì hệ thống PHẢI không tạo và ghi rõ là đã có. Chạy lại lần hai KHÔNG ĐƯỢC tạo lớp trùng.
- **FR-006** Tạo nhiều lớp PHẢI trọn vẹn: một lớp có lỗi thì không tạo lớp nào.
- **FR-007** Năm học nguồn chọn sẵn PHẢI là năm có lớp chưa lên: từ tháng 8 đến tháng 12 ưu tiên năm học trước, các tháng khác ưu tiên năm học hiện tại.
- **FR-008** Nơi chọn lớp mà có hai lớp cùng tên PHẢI hiện thêm năm học.

## Ngoài phạm vi

- Xếp lại lớp (trộn học sinh giữa các lớp). Nhập danh sách mới từ vnEdu làm được việc này.
- Đánh dấu từng em lưu ban trong hộp Lên lớp. Giáo viên xóa em đó khỏi lớp mới rồi thêm vào lớp khối dưới.
- Biểu đồ tiến bộ nối qua nhiều năm học.

## Giả định

1. Đa số học sinh giữ nguyên lớp khi lên khối. Trường xếp lại lớp mỗi năm thì tính năng này ít giá trị, nên nhập từ vnEdu. `[CẦN LÀM RÕ: trường có xếp lại lớp đầu năm không?]`
2. Lớp cuối cấp là khối 5, 9, 12.
3. Lớp cũ vẫn hiện trong danh sách. Lọc theo năm học để khỏi lẫn.
