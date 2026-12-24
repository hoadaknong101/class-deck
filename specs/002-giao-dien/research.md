# Hiện trạng và lý do

Đo trên `main` tại `39af7c7` ngày 2026-12-23 bằng cách đọc mã nguồn và mã dịch ngược của WPF-UI 4.3.0. **Chưa chạy ứng dụng trên Windows.** Độ tương phản tính theo WCAG 2.1 trên nền thẻ `#FBFBFB` (sáng) và `#2B2B2B` (tối); nền Mica thật lệch chút ít theo hình nền máy.

## 1. Phần đã ổn

- Không còn `MessageBox` của Windows.
- Mọi cửa sổ WPF đều là `FluentWindow` có Mica, góc bo. 12 cửa sổ XAML của Console đều cỡ chữ 15.
- Mọi bảng Console dùng kiểu chung. `Table*`, `Tag*` có đủ sáng và tối.
- Phần lớn nút thêm, xóa, lưu đã đúng kiểu vai trò.

## 2. Chữ khó đọc ở giao diện tối

Số đo trước khi sửa. Đợt B đã sửa các chỗ trong hai bảng dưới.

| Chỗ | Màu ghi cứng | Tương phản ở tối | Ở sáng |
| --- | --- | --- | --- |
| Đồng hồ đếm ngược ca thi, `QuizPage.xaml` `ClockText` và `QuizPage.xaml.cs` | `#1E40AF` | **1,6:1** | 8,4 |
| Cột Cảnh báo (vi phạm khi thi), hai bảng trong `QuizPage.xaml` | `#B91C1C` | **1,5 đến 2,4:1** | 6,5 |
| Dòng "Tự động ngắt Internet suốt ca thi", `QuizPage.xaml` | `#B91C1C` | **2,2:1** | 6,3 |
| Số liệu buổi chiếu, `MainWindow.xaml` `PresentStatsText` | `#7C3AED` | **2,5:1** | 5,5 |
| Dòng lỗi ở Bình chọn, Đưa HS vào thi; số câu thiếu ở Nhập đề | `Brushes.Firebrick` | **2,1:1** | 6,5 |
| Số thống kê ca thi, `QuizPage.xaml.cs` | sáu màu | 2,3 đến 4,4:1 | 3,1 đến 6,1 |

Đồng hồ và cột Cảnh báo là hai thứ giáo viên nhìn nhiều nhất lúc coi thi.

Có chỗ kém cả ở giao diện sáng:

| Chỗ | Màu | Tương phản |
| --- | --- | --- |
| Cảnh báo ở trang Thiết bị | chữ `#F59E0B` trên trắng | 2,2:1 |
| Trạng thái ở Sổ sửa chữa | `#EA580C`, `#16A34A` trên trắng | 3,6 và 3,3:1 |
| Nhãn trạng thái thi, chữ trắng cỡ 12 | nền `#D97706`, `#16A34A`, `#059669` | 3,2 đến 3,8:1 |

Ngoài ra ô icon thống kê ở Quản lý lớp học và dải tiêu đề nhóm, khung nhật ký ở Thi trắc nghiệm có nền nhạt ghi cứng. Chúng đọc được nhưng thành mảng sáng chói trên giao diện tối.

## 3. Hai màu xanh, một màu theo Windows

Hiện trạng trước đợt B.

`ApplicationThemeManager.Apply(theme, backdrop, updateAccent = true)` lấy màu nhấn từ Windows. Nút lọc, công tắc, ô đánh dấu, vạch menu theo màu đó. `PrimaryButton` thì cố định `#1D4ED8`. Máy để Windows màu mặc định thì hai xanh chỉ hơi khác nhau nên khó thấy. Máy để màu khác thì hai thứ lệch hẳn. Ảnh chụp màn hình trên máy Andy không lộ lỗi này. (LR-1)

## 4. Cùng một thứ, nhiều kiểu

| Thứ | Hiện có |
| --- | --- |
| `FieldLabel` | 5 định nghĩa: bốn trang Console và Agent. Có nơi đậm, có nơi xám cỡ 12 hoặc 13 |
| `StatValue` | 3 định nghĩa, cỡ 22, 22, 30. Trang thi dùng 20, cửa sổ theo dõi dùng kiểu khác |
| `FilterLabel`, `FilterBox` | chép hai lần, rộng 160 và 170 |
| `SmallButton` | hai định nghĩa, thêm sáu biến thể nút công cụ, nút nhỏ |
| Nhãn trong bảng | nền nhạt chữ đậm (Lớp học), nền đậm chữ trắng (Thi) |
| Cỡ chữ và icon | khoảng 22 giá trị khác nhau, có 12,5 và 14,5 |
| Bo góc | 17 giá trị, từ 1 tới 17 |
| Hộp hỏi | 22 chỗ dùng Có / Không, 9 chỗ dùng nút có tên hành động |
| Thứ tự nút | đa số nút chính trước. Nhập đề, Sơ đồ phòng và Chọn máy chiếu để Hủy trước |
| Nút ghi emoji | `📂`, `📥` (Bài nộp), `⏹` (Bài giảng), `✕` (Trò chuyện AI) |
| Từ | "file" khoảng 129 lần, "tệp" 52 lần. Agent gọi học sinh lúc "bạn", lúc "em", có khi trong cùng một luồng thi |

Lần đếm từ là đếm thô trong chuỗi, gồm cả chuỗi ghi log.

Trang Giao bài và Bài nộp hiện lệch nhiều (nút thường, emoji). Hai trang này bị thay ở 001 nên không sửa riêng.

### Còn mờ sau đợt B

Đo trên Windows với dữ liệu giả, sửa ở T008: chữ A đến D trong vòng tròn ở Theo dõi bài thi (2,6 đến 3,3:1), "Chưa có ảnh màn hình" (3,75:1), chữ trên thanh cam ở giao diện tối (3,7:1); ở Soạn đề giao diện sáng, dòng thiếu đáp án (4,36:1) và dòng tên phần (4,45:1).

### Luật cố ý khác giao diện hiện tại

Đối chiếu lại từng luật với code (lần soát thứ hai, cùng ngày). Đây là chỗ luật đúng ý muốn nhưng màn hình cũ chưa theo vào ngày 2026-12-23. Đợt C và D (2026-12-24) đã sửa, cột cuối ghi cách sửa.

| Luật | Lúc soát | Đã sửa |
| --- | --- | --- |
| FR-040: thu, mở là xanh dương | Ở ca thi, `Kết thúc & thu bài`, `Đưa HS vào thi` là nút mặc định | T011: `Kết thúc & thu bài` xanh dương. `Đưa HS vào thi` để mặc định, vì cùng hàng thì chỉ tô một nút (FR-041) |
| FR-041: một nút xanh mỗi hàng | Thư viện đề, Phòng máy, Thi, Trình soạn đề có nhiều nút xanh trên một màn hình | T010: mỗi hàng tối đa một nút xanh dương |
| `IsDefault` không đặt cho việc gửi tới máy HS | Gửi tin, Gửi file, Giao bài, Cài phần mềm, Cấu hình mạng, Chặn web đều đang nhận Enter | T011: bỏ `IsDefault` |
| FR-046: nút khóa có lý do | 34 chỗ khóa sẵn trong XAML, một chỗ bật `ShowOnDisabled` | T011: bật chung cho mọi nút, lý do đặt bằng `ButtonGate.Allow` |
| FR-052: không viết hoa hết | "BẢNG GIÁM SÁT & THỐNG KÊ THÍ SINH…" | T011: "Giám sát thí sinh trong ca thi" |
| FR-063: tên trợ năng | thiếu ở 34/61 ô nhập, 11/13 bảng | T011: đủ tên, test FR-063 chặn chỗ mới trong XAML |
| Không đặt lại `ColumnHeaderStyle` | bốn bảng ở Thi trắc nghiệm đặt lại đúng giá trị chung, thừa nhưng không sai màu | T007: bỏ |
| Thang khoảng cách | khoảng 5% giá trị lệch: 5, 1, 9, 3, 7 | T011: về thang, trừ chi tiết 1 đến 7 px bên trong ô máy trên sơ đồ phòng, mẫu nút trong `App.xaml` và thanh tiến độ |
| FR-031: dùng được ở 1100 × 660 | Thư viện đề và Quản lý lớp học bị ép mất bảng và hàng nút; nhiều cột bảng cắt chữ (thấy khi mở trên Windows, 2026-12-24) | `PageFit` ẩn thẻ thống kê rồi cuộn trang; cột ngắn đổi sang `Width="Auto"` |

## 5. Va chạm giữa các luật có sẵn

- **Constitution VI và Agent.** Luật đòi mọi màn hình đọc được ở sáng và tối, còn `WpfHost.Init` cố định giao diện sáng. Andy chọn sửa luật. (LR-4)
- **"Xuất, nhập đều xanh dương" và một nút chính.** Theo đúng quy ước 22/12 thì Thư viện đề có bốn nút xanh dương cùng lúc (Nhập, Nạp gói đề, Xuất, Tổ chức thi), nên không nút nào nổi. FR-041 chỉ là NÊN để không đảo quyết định của Andy.
- **Tên bút `TagSubject` dùng cho "Đã nộp".** 001 đã chọn vậy. Tên không khớp nghĩa nhưng màu đúng, nên giữ thay vì thêm bút trùng màu.
- **`TableTheme` coi mọi chế độ tương phản cao là giao diện tối**, kể cả nền trắng. Hiếm gặp, ghi lại để biết, chưa có việc nào trong `tasks.md`.

## 6. Vì sao không sửa code trong đặc tả này

Quy tắc chỉ là chữ thì vẫn bị quên. `tasks.md` có một test đọc mã nguồn (T001) để chặn màu ghi cứng và kiểu trùng tên mới. Test chỉ chặn được thứ đếm được: độ đẹp, bố cục và tương phản trên nền Mica vẫn cần người xem ảnh chụp.

## 7. Phương án đã loại

| Phương án | Vì sao loại |
| --- | --- |
| Viết hết vào nguyên tắc VI của constitution | dài, và sửa constitution cần tăng bản, rà mọi đặc tả |
| Một thư viện XAML chung cho hai ứng dụng | đúng về lâu dài, nhưng phải đổi cấu trúc project. T003 chỉ thêm kiểu còn thiếu vào Agent |
| Bộ bút riêng thay `SystemFillColor*` | WPF-UI đã có đủ sáng, tối và đạt từ 5:1 trên thẻ |
