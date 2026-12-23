# Hợp đồng: màu sắc

Tên bút là hợp đồng. Mã màu ghi để kiểm tra và để thêm vào `TableTheme.cs`, không để chép vào màn hình.

## 1. Chọn bút nào

| Cần tô | Bút | Ghi chú |
| --- | --- | --- |
| Chữ thường | không đặt gì | kế thừa `TextFillColorPrimaryBrush` |
| Chữ phụ, mô tả | kiểu `HintText`, hoặc `TextFillColorSecondaryBrush` | không dùng `Opacity` để làm nhạt chữ, trừ trong dòng `ListBox` có thể được chọn |
| Chữ lỗi | kiểu `ErrorText` | |
| Chữ thành công | `SystemFillColorSuccessBrush` | |
| Chữ cảnh báo | `SystemFillColorCautionBrush` | |
| Chữ nhấn (đồng hồ, liên kết, số nổi bật) | `AccentTextFillColorPrimaryBrush` | |
| Nền thẻ, viền thẻ | kiểu `SettingsCard` / `Card` | |
| Nền dải cảnh báo, lỗi, thành công | `SystemFillColorCautionBackgroundBrush`, `…Critical…`, `…Success…` | chữ trên đó dùng màu chữ thường |
| Viền ô nhập tự dựng | `ControlStrokeColorDefaultBrush`, nền `ControlFillColorDefaultBrush` | |
| Đường kẻ | `DividerStrokeColorDefaultBrush` | |
| Nền rê chuột, nhấn của phần tử trong suốt | `SubtleFillColorSecondaryBrush`, `SubtleFillColorTertiaryBrush` | |
| Nền phần đang chọn | `AccentFillColorDefaultBrush`, chữ `TextOnAccentFillColorPrimaryBrush` | |
| Bảng | `Table*`, có sẵn trong kiểu chung | không gắn lại |
| Chữ màu và nhãn trong bảng | `Tag*TextBrush` | mục 4. Không dùng `SystemFillColor*` cho chữ trong bảng, vì dòng đang chọn có nền khác |
| Chấm trạng thái (`Ellipse`), kể cả trong bảng | `SystemFillColorSuccessBrush`, `…Caution…`, `…Critical…`, `…Neutral…` | luôn có chữ đứng cạnh |

`TextFillColorTertiaryBrush` và `TextFillColorDisabledBrush` không đủ tương phản cho chữ cần đọc. Chỉ dùng cho icon trang trí và phần tử bị khóa.

## 2. Màu nhấn

Cố định xanh QLPM trong Console, không theo màu Windows. Khai báo ở `Common/AccentTheme.cs`, được gọi lại mỗi lần đổi giao diện.

| Dùng cho | Sáng | Tối |
| --- | --- | --- |
| Nền nhấn (`AccentFillColorDefaultBrush`) | `#1D4ED8`, chữ trắng | `#93C5FD`, chữ đen |
| Chữ nhấn (`AccentTextFillColorPrimaryBrush`) | `#1E40AF` | `#93C5FD` |

Chế độ tương phản cao của Windows thì vẫn theo màu Windows. Mọi chỗ gọi `ApplicationThemeManager.Apply`, `ApplySystemTheme`, `SystemThemeWatcher.Watch` PHẢI truyền `false` cho tham số màu nhấn.

## 3. Nút theo vai trò

Nền đậm cố định ở cả hai giao diện, chữ trắng. Chỉ khai báo trong `App.xaml`.

| Kiểu | Nền | Rê chuột | Nhấn | Chữ trắng trên nền |
| --- | --- | --- | --- | --- |
| `PrimaryButton` | `#1D4ED8` | `#1E40AF` | `#1E3A8A` | 6,7:1 |
| `SuccessButton` | `#15803D` | `#166534` | `#14532D` | 5,0:1 |
| `DangerButton` | `#B91C1C` | `#991B1B` | `#7F1D1D` | 6,5:1 |
| `AmberButton` (riêng Thi trắc nghiệm) | `#B45309` | `#92400E` | `#78350F` | 5,0:1 |

`AmberButton` khai báo trong `QuizPage.xaml`, chỉ cho nút `Thống kê & xếp hạng`. Không dùng ở nút khác.

Máy HS có cùng ba kiểu trong `src/QLPM.Agent/Ui/Theme.xaml`. Sửa màu thì sửa cả hai nơi.

## 4. Bảng và nhãn

| Bút | Sáng | Tối |
| --- | --- | --- |
| `TableHeaderBrush` | `#1E3A8A` | `#1E3A70` |
| `TableHeaderLineBrush` | `#3B5BB5` | `#34508F` |
| `TableHeaderTextBrush` | `#FFFFFF` | `#F1F5F9` |
| `TableRowBrush` | `#FFFFFF` | `#1F232B` |
| `TableAltRowBrush` | `#EFF4FF` | `#262C38` |
| `TableHoverBrush` | `#E0EAFF` | `#2E3647` |
| `TableSelectedBrush` | `#C7D7FE` | `#29437A` |
| `TableTextBrush` | `#1F2937` | `#E5E7EB` |
| `TableLineBrush` | `#E5E7EB` | `#343B48` |

Nhãn gồm nền và chữ cùng nhóm. Chữ của nhóm cũng dùng được trực tiếp trên dòng bảng, không cần nền.

| Nhóm | Dùng cho | Nền sáng / chữ sáng | Nền tối / chữ tối | Có chưa |
| --- | --- | --- | --- | --- |
| `TagGrade` | Khối | `#EDE9FE` / `#5B21B6` | `#3B2F6B` / `#DDD6FE` | có |
| `TagClass` | Lớp; trạng thái đang diễn ra | `#DBEAFE` / `#1E40AF` | `#1E3A5F` / `#BFDBFE` | có |
| `TagSubject` | Môn; trạng thái xong, tốt | `#DCFCE7` / `#166534` | `#1A4330` / `#BBF7D0` | có |
| `TagWarn` | muộn, chờ, cần để ý | `#FEF3C7` / `#92400E` | `#4A3410` / `#FDE68A` | có |
| `TagError` | lỗi, vi phạm, mất kết nối | `#FEE2E2` / `#991B1B` | `#551F1F` / `#FECACA` | có |
| `TagNeutral` | chưa bắt đầu, đã đóng | `#E2E8F0` / `#334155` | `#374151` / `#E2E8F0` | có |

Tên bút là `<Nhóm>Brush` (nền) và `<Nhóm>TextBrush` (chữ). Chữ trên nền nhãn của mọi nhóm đạt từ 6,3:1. Chữ `TagWarn`, `TagError`, `TagSubject` đặt thẳng trên dòng bảng đạt từ 4,9:1 ở mọi trạng thái dòng.

## 5. Màu icon theo chức năng

Icon tô đặc (`Filled="True"`), mỗi chức năng một màu, giống nhau ở menu, thanh công cụ và thẻ. Màu này dùng cho icon có chữ đi kèm, KHÔNG dùng cho chữ, vì phần lớn không đủ tương phản. Nền ô icon là chính màu đó với độ trong 22% (tiền tố `#38`).

| Chức năng | Màu | Chức năng | Màu |
| --- | --- | --- | --- |
| Phòng máy, quét phòng | `#0EA5E9` | Báo cáo, gửi file, cho phép | `#16A34A` |
| Giao bài, điều khiển | `#2563EB` | Khóa, dừng, xóa | `#DC2626` |
| Thi trắc nghiệm, chiếu màn hình GV | `#7C3AED` | Giơ tay, bài giảng, gọi tên | `#D97706` |
| Thư viện đề, Helper | `#4F46E5` | Sửa chữa, đóng trình duyệt | `#EA580C` |
| Lớp học, nhắn tin, Internet | `#0891B2` | Cài phần mềm | `#DB2777` |
| Thiết bị, mạng, chuyển phòng | `#0284C7` | Nguồn | `#E11D48` |
| Chiếu máy HS, ping | `#0D9488` | Bật máy, khóa giáo viên | `#CA8A04` |
| AI, nhật ký | `#9333EA` | Cài đặt, việc phụ | `#64748B` |

Chức năng mới chọn màu của nhóm gần nghĩa nhất. Không thêm màu. Code đang có vài màu ngoài bảng (`#0F766E`, `#6366F1`, `#6B7280`, `#F59E0B`, `#059669`), sửa ở T011.

## 6. Chỗ được ghi cứng màu

1. `App.xaml`, `Common/TableTheme.cs`, `Common/AccentTheme.cs`, `src/QLPM.Agent/Ui/Theme.xaml`: nơi khai báo.
2. Màu icon và nền ô icon lấy đúng bảng mục 5.
3. Chữ trắng trên nền đậm cố định: dải đầu cửa sổ Theo dõi bài thi, lớp phủ trên ảnh màn hình.
4. Nền quanh ảnh màn hình học sinh (`#0F172A`, `#202020`).
5. Vùng xem trước trang in: nền trắng, chữ đen.
6. `FluentMessageBox`: bốn màu ô icon theo loại thông báo.
7. `AmberButton` trong `QuizPage.xaml`.

Ngoài danh sách này thì phải thêm vào đây trước, trong cùng PR, kèm lý do.

## 7. Sáng, tối

- Console có Sáng, Tối, Theo Windows, đổi ngay khi đang mở. Màn hình phải đúng ngay sau khi đổi, không cần mở lại (FR-011).
- Agent chỉ có giao diện sáng (LR-4). Vẫn dùng bút, không ghi màu, để sau này bật được giao diện tối.
- Kiểm tương phản ở bốn nền: thẻ, dòng bảng thường, dòng xen kẽ, dòng đang chọn.
