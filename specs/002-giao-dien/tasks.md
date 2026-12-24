# Danh sách việc: Quy tắc giao diện

**Đọc trước**: [spec.md](spec.md), [plan.md](plan.md), [contracts/](contracts/)

Làm theo thứ tự. Xong thì đổi `[ ]` thành `[x]` trong cùng commit.

## Đợt A. Nền

- [x] **T001** **Test** Viết `tests/QLPM.Tests/UiStyleTests.cs` theo `plan.md`. (FR-002, FR-010, FR-011, FR-044, FR-048)
  - Đếm theo file: màu ghi cứng ngoài danh sách ở `mau-sac.md` mục 6; gán `FindResource("…Brush")`; `x:Key` ở trang trùng tên với `App.xaml`; `MessageBox.Show` không phải `FluentMessageBox`; emoji trong `Content`, `Text`, `Header`.
  - Test nữa: mọi khóa trong `TableTheme.Palette` có trong `App.xaml` với cùng giá trị sáng.
  - Xong khi: xanh trên `main` với bảng nợ hiện tại; thêm thử một `Foreground="#FF0000"` vào một trang thì đỏ.
- [x] **T002** Thêm `FieldLabel`, `StatValue`, `FilterLabel`, `FilterBox` vào `App.xaml` và bút `TagWarn*`, `TagError*`, `TagNeutral*` vào `App.xaml`, `TableTheme.cs`, với giá trị ở `contracts/`. Phần nào 001 đã thêm thì bỏ qua. (FR-001, FR-012, FR-014)
  - Xong khi: build được, màn hình cũ không đổi.
- [x] **T003** Thêm `PrimaryButton`, `SuccessButton`, `DangerButton`, `DialogButton` vào `src/QLPM.Agent/Ui/Theme.xaml`, đổi bốn chỗ `Appearance="Primary"` trong Agent. (FR-004, FR-040)
  - Xong khi: nút Nộp bài cùng màu với nút Lưu của Console; `FluentMessageBox` trên máy HS dùng cùng kiểu.

## Đợt B. Đọc được ở giao diện tối

- [x] **T004** Sửa mọi dòng ở `research.md` mục 2: đồng hồ dùng `AccentTextFillColorPrimaryBrush`, còn dưới 5 phút dùng `SystemFillColorCriticalBrush`; cột Cảnh báo dùng `TagErrorTextBrush`; dòng lỗi dùng `ErrorText`; số thống kê dùng màu chữ thường, chỉ icon có màu; các chỗ còn lại theo `mau-sac.md` mục 1. (FR-010, FR-013)
  - Xong khi: chụp ca thi đang chạy ở sáng và tối, có một dòng cảnh báo và một dòng đang chọn, đọc được hết.
- [x] **T005** Thay `FindResource("…Brush")` bằng `SetResourceReference` ở các file Exams của Console. (FR-011)
  - Xong khi: mở từng cửa sổ, đổi sáng sang tối, chữ đổi theo ngay.
- [x] **T006** Cố định màu nhấn theo `mau-sac.md` mục 2. (FR-010)
  - Xong khi: đặt Windows màu hồng, mở Console ở Sáng, Tối, Theo Windows, đổi qua lại, nút lọc vẫn xanh.

## Đợt C. Gom kiểu

- [x] **T007** Xóa `FieldLabel`, `StatValue`, `FilterLabel`, `FilterBox` ở trang, dùng bản chung. Gom các kiểu nút nhỏ, nút công cụ. (FR-001 đến FR-003, FR-020, FR-022)
  - Xong khi: chụp trước và sau từng trang, không nút nào bị cắt ở 1100 × 660.
- [x] **T008** Đổi nhãn trạng thái thi sang nhóm `Tag*`, bỏ `Brush` khỏi lớp dữ liệu. Ô icon thống kê, dải tiêu đề nhóm dùng nền trong suốt theo màu icon. (FR-013 đến FR-015)
- [x] **T009** Đổi 22 chỗ hỏi Có / Không sang `Confirm` với tên hành động. Chỗ cần ba lựa chọn đợi hàm `Choose` của 001 T017. (FR-042, FR-045)
  - Xong khi: không còn `MessageBoxButton.YesNo` trong `src/QLPM.Console`, trừ chỗ có ghi lý do.
- [x] **T010** Thay emoji trên nút bằng `SymbolIcon`, sửa thứ tự nút ở Nhập đề, Sơ đồ phòng, Chọn máy chiếu, chỉ giữ một nút xanh dương mỗi hàng. (FR-041, FR-048)
- [x] **T011** Sửa các chỗ ghi T011 trong bảng "Luật cố ý khác giao diện hiện tại" ở `research.md` và màu icon ngoài bảng. Rà mọi trang bằng `quickstart.md` mục 2, sửa chỗ lệch nhỏ, chỗ lớn ghi thành việc mới. (FR-021 đến FR-023, FR-030 đến FR-033, FR-040, FR-042, FR-043, FR-046, FR-047, FR-052, FR-060 đến FR-063)
- [x] **T013** Đặt `MinHeight="0"` cho mọi cửa sổ cao theo nội dung, thêm test. (FR-034)
  - Xong khi: test FR-034 xanh với nợ bằng 0, hộp ngắn trên Windows không còn khoảng trống dưới hàng nút.

## Đợt D. Câu chữ

- [x] **T012** Thống nhất từ theo `cau-chu.md`. Không đổi tên thư mục, tên file, khóa JSON đã lưu trên máy (ví dụ `C:\QLPM\Tệp từ giáo viên`). (FR-050 đến FR-054)
  - Xong khi: test hiện có vẫn xanh. Test nào so chuỗi hiển thị thì sửa theo và ghi trong PR.
