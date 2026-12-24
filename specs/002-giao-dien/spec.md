# Đặc tả: Quy tắc giao diện

| | |
| --- | --- |
| **Mã** | 002-giao-dien |
| **Trạng thái** | Đang làm: cả bốn đợt đã code (Andy cho triển khai ngày 2026-12-23), còn chờ Andy xem |
| **Ngày** | 2026-12-23 |
| **Dựa trên code** | `main` tại `39af7c7` (bản 0.2.0), WPF-UI 4.3.0 |
| **Yêu cầu gốc** | "Hãy tạo thêm spec về theme giao diện, tất cả quy tắc về của giao diện để triển khai code không bị sai style của giao diện." (Andy, 2026-12-23) |

Đặc tả này khác 001: nó không mô tả một tính năng mà là luật dùng lâu dài cho mọi màn hình. Đặc tả tính năng chỉ ghi phần riêng của mình và trỏ về đây.

## 1. Vấn đề

Quy tắc giao diện hiện nằm rải ở nguyên tắc VI của constitution, chú thích trong `App.xaml` và các lần Andy góp ý. Người hoặc AI viết màn hình mới phải tự đoán phần còn lại, nên cùng một thứ đã có nhiều kiểu: nhãn ô nhập có 5 định nghĩa, nhãn trạng thái có hai kiểu, và nhiều chữ màu chỉ được chọn cho giao diện sáng. Số đo ở [research.md](research.md).

## 2. Phạm vi

**Trong phạm vi:** Console (máy giáo viên) và các cửa sổ WPF của Agent (máy học sinh): màu, chữ, khoảng cách, bố cục, thành phần, câu chữ, bàn phím, độ tương phản.

**Ngoài phạm vi:**

- Trình cài đặt, Helper (không có giao diện).
- Màn hình khóa, banner "GV đang xem", menu khay của Agent (WinForms). Chỉ FR-050 đến FR-054 về câu chữ áp dụng cho chúng.
- Bản in, file Word, Excel xuất ra. Vùng xem trước trang in luôn nền trắng chữ đen.
- Sơ đồ phòng: hình vẽ bàn, cửa, bảng. Khung, nút, bảng thuộc tính quanh sơ đồ vẫn theo đặc tả này.
- Đổi sang bộ giao diện khác WPF-UI, vẽ lại logo.

## 3. Cách đọc mức độ

Mỗi luật ghi nguồn, vì không phải luật nào cũng đã được Andy quyết:

| Ký hiệu | Nghĩa |
| --- | --- |
| **[Andy]** | Andy đã chốt trước đây |
| **[Code]** | Phần lớn màn hình đang làm vậy, đặc tả ghi lại thành luật |
| **[Mới]** | Đề xuất của đặc tả này, có hiệu lực khi Andy duyệt |

Code mới PHẢI theo cả ba loại sau khi đặc tả được duyệt. Code cũ đang lệch thì sửa theo `tasks.md`, không sửa kèm vào PR của tính năng khác. Màn hình nào được viết lại thì viết theo đặc tả này.

## 4. Yêu cầu

### Dùng lại trước khi tạo mới

- **FR-001** [Mới] Màn hình PHẢI dùng kiểu và lớp có sẵn ở [contracts/thanh-phan.md](contracts/thanh-phan.md). Chỉ tạo `Style` riêng trong một trang khi thành phần đó chỉ có ở trang này.
- **FR-002** [Mới] KHÔNG ĐƯỢC đặt cho kiểu riêng một tên đã có trong `App.xaml` hoặc `Theme.xaml`. Kiểu cần ở trang thứ hai thì chuyển vào `App.xaml`.
- **FR-003** [Code] Kiểu riêng PHẢI có `BasedOn` trỏ tới kiểu chung, trừ khi thay cả `Template`.
- **FR-004** [Code] Sửa kiểu có ở cả hai ứng dụng (`PageTitle`, `CardTitle`, `HintText`, `ErrorText`, thẻ, bảng) thì PHẢI sửa cả `src/QLPM.Console/App.xaml` và `src/QLPM.Agent/Ui/Theme.xaml` trong cùng PR.

### Màu

- **FR-010** [Andy, mở rộng] KHÔNG ĐƯỢC ghi cứng màu (`#RRGGBB`, `Brushes.*`, `Color.FromRgb`) cho chữ, nền, viền, ở cả XAML và C#. Dùng bút trong [contracts/mau-sac.md](contracts/mau-sac.md). Ngoại lệ là danh sách ở mục 6 của file đó.
- **FR-011** [Mới] Bút PHẢI gắn bằng `DynamicResource` trong XAML và `SetResourceReference` trong C#. KHÔNG ĐƯỢC gán kết quả `FindResource("…Brush")`: màu đó đứng yên khi người dùng đổi sáng, tối.
- **FR-012** [Mới] Bút mới PHẢI có đủ giá trị sáng và tối trong `Common/TableTheme.cs`, và giá trị sáng trong `App.xaml`.
- **FR-013** [Mới] Chữ PHẢI đạt tương phản 4,5:1 với nền ở cả sáng và tối (máy HS chỉ cần sáng), kể cả trên dòng bảng đang chọn. Icon không có chữ đi kèm và viền của ô nhập PHẢI đạt 3:1. Phần tử bị khóa được miễn.
- **FR-014** [Andy] Bảng, nhãn PHẢI dùng bút `Table*`, `Tag*`.
- **FR-015** [Code] Trạng thái PHẢI đọc được khi bỏ màu đi: luôn có chữ.

### Chữ và khoảng cách

- **FR-020** [Mới] Cỡ chữ PHẢI nằm trong thang của [contracts/thanh-phan.md](contracts/thanh-phan.md) mục 1. Có kiểu chữ chung thì dùng kiểu, không đặt `FontSize`.
- **FR-021** [Code] KHÔNG ĐƯỢC đặt `FontFamily`, trừ `Consolas` cho mã, vân tay khóa, nội dung cần thẳng cột.
- **FR-022** [Mới] Lề và khoảng cách PHẢI lấy trong thang ở `thanh-phan.md` mục 2.
- **FR-023** [Code] Chữ có độ dài không biết trước PHẢI xuống dòng (`TextWrapping`) hoặc cắt bằng dấu ba chấm kèm `ToolTip` chứa đủ chữ.

### Bố cục

- **FR-030** [Code] Trang mới trong Console PHẢI kế thừa `HostedPage` và mở bằng `OpenPage`. Trang KHÔNG tự vẽ tiêu đề trang, vì `OpenPage` đã vẽ. Phòng máy, Nhật ký, Cài đặt nằm sẵn trong `MainWindow.xaml` và tự đặt `PageTitle`; giữ nguyên, không thêm trang kiểu này.
- **FR-031** [Andy] Cửa sổ chính rộng 1100 × 660 vẫn PHẢI dùng được hết chức năng: không nút nào bị cắt, hàng nút tự xuống dòng, vùng dài có thanh cuộn.
- **FR-032** [Code] Cửa sổ PHẢI là `FluentWindow` có `TitleBar`, nền Mica, góc bo. Cửa sổ có chủ thì mở giữa cửa sổ chủ.
- **FR-033** [Code] Nhóm nội dung PHẢI nằm trong thẻ (`SettingsCard`, trên Agent là `Card`). KHÔNG lồng thẻ trong thẻ.
- **FR-034** [Andy] Cửa sổ KHÔNG ĐƯỢC thừa khoảng trống dưới hàng nút cuối: từ nút tới mép dưới chỉ là lề nội dung (24 trên Agent, 20 trên Console, 24 với trang chạy trong `PageWindow`). Cửa sổ cao theo nội dung (`SizeToContent="Height"`) vì vậy PHẢI đặt `MinHeight="0"`, do WPF-UI đặt sẵn 320 cho mọi `FluentWindow`. Test `UiStyleTests` chặn chỗ thiếu.

### Thành phần

- **FR-040** [Andy] Nút theo vai trò: thêm, tạo mới là `SuccessButton`; xóa dữ liệu là `DangerButton`; hành động (lưu, gửi, xuất, nhập, giao, thu, mở) là `PrimaryButton`; còn lại để mặc định. Ngoại lệ đang có ở `thanh-phan.md` mục 5.
- **FR-041** [Mới] Một hàng nút NÊN có tối đa một `PrimaryButton`. Nhiều nút cùng vai trò thì chỉ nút dùng thường xuyên nhất được tô.
- **FR-042** [Code] Nút xóa, bỏ KHÔNG ĐƯỢC là nút mặc định khi gõ Enter.
- **FR-043** [Andy] Bảng PHẢI là `DataGrid` với kiểu chung, tiêu đề xanh đậm chữ trắng, dòng xen kẽ.
- **FR-044** [Andy] Hộp thoại PHẢI dùng `FluentMessageBox`. KHÔNG dùng `MessageBox` của Windows. Hộp chọn file của Windows được dùng.
- **FR-045** [Mới] Hộp hỏi PHẢI dùng `Confirm` với nút mang tên hành động ("Thu bài", "Xóa"), không dùng cặp Có, Không.
- **FR-046** [Mới] Thao tác bị khóa mà người dùng không tự thấy lý do PHẢI ghi lý do trong `ToolTip`. Đặt bằng `ButtonGate.Allow(điều kiện, lý do)`: nút bị khóa vẫn hiện tooltip, bấm được thì lý do tự mất.
- **FR-047** [Mới] Danh sách, bảng khi trống PHẢI có một câu nói vì sao trống và bấm gì tiếp. Việc chạy lâu hơn 1 giây PHẢI có chữ báo đang làm gì.
- **FR-048** [Mới] Icon PHẢI là `SymbolIcon`. KHÔNG dùng emoji hay ký tự hình (📂, ✕, ⏹) thay icon trên nút, tiêu đề. Ký tự `✔`, `✗`, `⚠` được đứng đầu một câu trạng thái có chữ ("✔ đã nộp"), như code đang làm.

### Câu chữ

- **FR-050** [Andy] Chữ trên màn hình viết tiếng Việt có dấu.
- **FR-051** [Code] Dùng đúng từ trong [contracts/cau-chu.md](contracts/cau-chu.md). Một khái niệm một từ.
- **FR-052** [Code] Viết hoa chữ đầu câu, không viết hoa từng từ. Chỉ nhãn nhóm ở menu (`SectionHeader`), nhãn trạng thái và nhãn đồng hồ của ca thi viết hoa hết.
- **FR-053** [Code] Nút mở thêm hộp hoặc chọn file có dấu `…` ở cuối. Dùng ký tự `…`, không dùng ba dấu chấm.
- **FR-054** [Mới] Báo lỗi PHẢI nói điều gì hỏng và làm gì tiếp. Không chỉ in thông báo lỗi của .NET.

### Bàn phím và trợ năng

- **FR-060** [Code] Nút chỉ có icon PHẢI có `AutomationProperties.Name` và `ToolTip`. Ô chọn PHẢI có `AutomationProperties.Name`.
- **FR-061** [Code] Hộp thoại nhập PHẢI đặt con trỏ vào ô đầu tiên khi mở, Esc là hủy.
- **FR-062** [Mới] Mọi thao tác bằng chuột PHẢI làm được bằng bàn phím. KHÔNG xóa khung focus, trừ vùng nhận phím trực tiếp là sơ đồ phòng và màn hình điều khiển từ xa.
- **FR-063** [Mới] Ô nhập, ô mật khẩu, bảng PHẢI có `AutomationProperties.Name`. Test `UiStyleTests` chặn chỗ thiếu trong XAML; điều khiển tạo bằng code thì tự đặt `AutomationProperties.SetName`.

## 5. Làm rõ

| Mã | Câu hỏi | Kết quả | Ghi ở |
| --- | --- | --- | --- |
| LR-1 | Màu nhấn (nút lọc đang chọn, công tắc, vạch menu) theo màu Windows của từng máy hay cố định xanh QLPM? | Cố định `#1D4ED8` (Andy, 2026-12-23) | `mau-sac.md` mục 2, T006 |
| LR-2 | Gọi học sinh là "em" hay "bạn"? | "em" (Andy, 2026-12-23) | `cau-chu.md` mục 1, T012 |
| LR-3 | "file" hay "tệp"? | "file" (Andy, 2026-12-23) | `cau-chu.md` mục 1, T012 |
| LR-4 | Máy HS có cần giao diện tối không? | Không, chỉ giao diện sáng. Nguyên tắc VI của constitution đã sửa theo, bản 1.0.1 (Andy, 2026-12-23) | FR-013, constitution |
| LR-5 | Gọi giáo viên là "anh/chị" hay "bạn"? Console hiện gọi "bạn" 4 chỗ, "anh/chị" 1 chỗ | "anh/chị", hoặc bỏ chủ ngữ (Andy, 2026-12-23) | `cau-chu.md` mục 1, T012 |

## 6. Tiêu chí thành công

- **SC-001** Trong PR mới, lệnh tự kiểm ở [quickstart.md](quickstart.md) mục 1 không in ra dòng nào, hoặc mọi dòng có lý do trong PR.
- **SC-002** Chụp mỗi màn hình mới ở sáng, tối và 1100 × 660: không có chữ nào dưới 4,5:1, không nút nào bị cắt.
- **SC-003** Xong đợt B của `tasks.md` thì không còn chữ nào trong bảng nợ ở `research.md` mục 2.
