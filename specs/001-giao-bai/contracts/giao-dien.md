# Hợp đồng giao diện: Giao bài

Chữ trong bảng là chữ hiển thị chính xác. Quy ước chung ở nguyên tắc VI của constitution.

## 1. Menu

Một `NavItem` trong nhóm DẠY HỌC, tên `GiveButton`, khóa trang `give`, icon `BookOpen24` màu `#2563EB`.

- Chữ: `Giao bài`
- Mô tả khi rê chuột: `Giao bài cho học sinh, xem bài đã nộp và thu bài`
- Không đặt `IsEnabled` ở đâu cả.

## 2. Khung trang

```
Giao bài
┌──────────────────────────┬───────────────────────────────────────────────────┐
│ [+ Soạn bài mới]         │ Bài 3 - Tính tổng dãy số            [Đang nhận bài]│
│ [Tìm tên bài, lớp      ] │ Lớp 10A1 · giao 08:05 23/12 · hạn 08:45            │
│ [Tất cả ▾] [Phòng này ▾] │                                                   │
│ ┌──────────────────────┐ │ [Đã nhận 27/28] [Đã nộp 12] [Nộp trễ 1]           │
│ │ Bài 3 - Tính tổng…   │ │ [Chưa nộp 15] [Có lỗi 1]                          │
│ │ 10A1 · 08:05 23/12   │ │                                                   │
│ │ 12/28 đã nộp         │ │ [Thu bài] [Nhắc nộp bài] [Giao tiếp cho 1 máy]    │
│ │ Đang nhận bài        │ │ [Đóng nhận bài] [Mở thư mục] [Thêm ▾]             │
│ ├──────────────────────┤ │ ┌──────┬───────────┬──────────┬─────┬──────┬────┐ │
│ │ Bài 2 - Trang trình… │ │ │ Máy  │ Học sinh  │ Trạng thái│ Lúc │ File │ Mã │ │
│ │ 10A2 · 07:10 22/12   │ │ ├──────┼───────────┼──────────┼─────┼──────┼────┤ │
│ │ 30/30 đã nộp         │ │ │ PC01 │ Ng. Văn A │ Đã nộp   │08:31│ …    │ …  │ │
│ │ Đã đóng              │ │ │ PC02 │           │ Chưa nộp │     │      │    │ │
│ └──────────────────────┘ │ └──────┴───────────┴──────────┴─────┴──────┴────┘ │
└──────────────────────────┴───────────────────────────────────────────────────┘
```

- Cột trái rộng 300 px. Cột phải lấy phần còn lại. Vùng trang hẹp hơn 900 px thì cột trái còn 240 px, hàng nút tự xuống dòng (`WrapPanel`).
- Soạn bài thì form thay toàn bộ phần bên phải. Danh sách bên trái vẫn dùng được. Bấm một bài khi đang soạn dở thì xem bài đó, và nút trên cùng bên trái đổi thành `Tiếp tục soạn`.

## 3. Danh sách bài

| Phần | Chữ |
| --- | --- |
| Nút | `Soạn bài mới` (`SuccessButton`, icon `Add24`) |
| Ô tìm | gợi ý `Tìm tên bài, lớp` |
| Lọc trạng thái | `Tất cả`, `Đang nhận bài`, `Đã đóng` |
| Lọc phòng | `Phòng này`, `Mọi phòng` |
| Dòng 1 | tên bài, cắt bằng dấu ba chấm, tên đầy đủ khi rê chuột |
| Dòng 2 | `<lớp> · HH:mm dd/MM`. Không lớp thì bỏ phần lớp. `Mọi phòng` thì thêm tên phòng |
| Dòng 3 | `<đã nộp>/<tổng> đã nộp` |
| Trạng thái | `Đang giao`, `Đang nhận bài`, `Quá hạn` (qua hạn mà còn nhận), `Đã đóng` |
| Lọc không ra gì | `Không có bài nào khớp.` kèm nút `Bỏ lọc` |
| Chưa có bài | `Chưa giao bài nào. Bấm Soạn bài mới để bắt đầu.` |

`Quá hạn` thuộc bộ lọc `Đang nhận bài`.

## 4. Form soạn bài

| Thứ tự | Nhãn | Điều khiển |
| --- | --- | --- |
| 1 | `Tên bài` | ô chữ, `MaxLength=100`, bôi đen sẵn khi mở |
| 2 | `Lớp` | `ComboBox IsEditable`, mục là lớp trong Quản lý lớp học (`SchoolClass.Describe()`), giá trị là `Name` |
| 3 | `Hướng dẫn cho học sinh` | ô nhiều dòng, `MaxLength=4000` |
| 4 | `File gửi kèm (có thể để trống)` | danh sách có tên và cỡ, nút `Thêm file…`, `Bỏ file đã chọn`, nhận kéo thả file |
| 5 | `Hạn nộp` | `Không hạn`, `Sau [40] phút`, `Đến giờ [HH:mm] hôm nay` |
| 6 | | ô chọn `Tự đóng nhận bài khi hết hạn`, chỉ hiện khi có hạn |
| 7 | `Dung lượng bài nộp tối đa (MB)` | ô số, mặc định 50 |
| 8 | `Giao cho` | `Cả phòng (<n> máy trực tuyến)`, `Máy đang chọn (<n>)`, kèm danh sách tên máy |
| 9 | | `Giao cho <n> máy` (`PrimaryButton`), `Hủy` |

`Máy đang chọn` bị khóa khi không có máy trực tuyến nào được chọn. `IsDefault` KHÔNG đặt cho nút giao: gõ Enter trong ô tên không được giao nhầm.

**Lỗi trong form** (hiện dưới ô sai, và đưa con trỏ tới ô đầu tiên sai):

| Khi | Chữ |
| --- | --- |
| Thiếu tên | `Hãy đặt tên bài (tối đa 100 ký tự).` |
| File trùng tên hoặc tên lạ | `File "<tên>" trùng tên hoặc có tên không hợp lệ.` |
| Quá số file | `Tối đa 20 file. Hãy nén lại thành một file .zip.` |
| Quá cỡ | `Tổng file gửi kèm vượt 500 MB.` |
| Không đọc được | `Không đọc được file "<tên>". Hãy đóng file rồi thử lại.` |
| Sai số phút | `Nhập số phút từ 1 đến 1440.` |
| Giờ đã qua | `Giờ hết hạn phải sau giờ hiện tại.` |
| Sai dung lượng | `Nhập số từ 1 đến 200.` |
| Đầy đĩa | `Máy giáo viên không đủ chỗ để lưu file kèm (cần <n> MB).` |

**Lý do khóa nút giao:** `Chưa mở phòng.`, `Không có máy trực tuyến.`, `Đang giao bài khác, chờ xong rồi giao tiếp.`

Hủy khi form đã có nội dung khác lúc mở: `Bỏ bài đang soạn?`, nút `Bỏ` (đỏ) và `Soạn tiếp`.

## 5. Chi tiết bài

**Nút**

| Nút | Kiểu | Bấm được khi | Không bấm được thì mô tả ghi |
| --- | --- | --- | --- |
| `Thu bài`, có chọn dòng thì `Thu bài <n> máy` | Primary | có máy đích theo FR-040 | `Không có máy trực tuyến nào để thu.` |
| `Nhắc nộp bài` | mặc định | có máy trực tuyến đã nhận mà chưa nộp | `Không có máy trực tuyến nào chưa nộp.` |
| `Giao tiếp cho <n> máy` | mặc định | bài đang nhận, n > 0, không đang giao | `Mọi máy trực tuyến đã nhận bài.` hoặc `Mở lại nhận bài để giao tiếp.` |
| `Đóng nhận bài` / `Mở lại nhận bài` | mặc định | luôn | |
| `Mở thư mục` | mặc định | luôn | |
| `Thêm` | mặc định | luôn | mở menu: `Đặt lại hạn nộp…`, `Nhân bản…`, `Xem hướng dẫn và file kèm`, `Xóa bài…` |

Bài không thuộc phòng đang mở: các nút tới máy bị khóa, có dòng `Bài này của phòng <tên>. Mở phòng đó để thu bài hoặc giao tiếp.`

**Bảng:** cột `Máy` 110, `Học sinh` 170, `Trạng thái` 200, `Lúc` 80, `File` phần còn lại, `Mã kiểm tra` 130. Chọn nhiều dòng được. Máy không trực tuyến thêm chữ `(tắt)` sau tên máy khi bài thuộc phòng đang mở. Chữ trạng thái theo `data-model.md` mục 4, màu chữ phụ trợ lấy từ `TagSubjectTextBrush` (đã nộp) và bút mới `TagWarnTextBrush`, `TagErrorTextBrush` khai báo đủ sáng và tối trong `TableTheme.cs`.

Từ đợt B, dòng GV thu có `WorkFiles = 0` thêm ` · chưa có file mới hoặc bị sửa`. `Skipped > 0` thì thêm ` · bỏ <n> file không đọc được`.

**Menu chuột phải của dòng:** `Mở thư mục bài nộp`, `Các lần nộp…`, `Thu bài`, `Nhắc nộp bài`, từ đợt C thêm `Gán cho học sinh…`.

**Các lần nộp:** cửa sổ bảng `Lần`, `Lúc`, `Kiểu` (`Tự nộp`, `GV thu`), `Học sinh`, `File`, `Dung lượng`, `Mã kiểm tra`. Nhấp đúp mở thư mục.

## 6. Hộp thoại

| Khi | Tiêu đề | Nội dung | Nút |
| --- | --- | --- | --- |
| Thu bài | `Thu bài` | `Thu bài "<tên>" từ <n> máy?` / `Máy học sinh nén cả thư mục bài và gửi về. Học sinh thấy thông báo đã thu bài.` Có máy tắt thì thêm `<m> máy không trực tuyến sẽ không thu được.` | `Thu bài`, `Hủy` |
| Nhắc | `Nhắc nộp bài` | ô chữ có sẵn `Các em nộp bài "<tên>" nhé.` Có hạn thì thêm ` Hạn nộp: HH:mm.` | `Gửi cho <n> máy`, `Hủy` |
| Giao tiếp có máy mới | `Giao tiếp` | `<a> máy chưa nhận được bài và <b> máy mới vào phòng.` kèm danh sách máy mới | `Giao tất cả`, `Chỉ máy chưa nhận`, `Hủy` |
| Đóng | `Đóng nhận bài` | `Đóng nhận bài "<tên>"?` / `Còn <n> máy chưa nộp. Học sinh sẽ không tự nộp được nữa, anh/chị vẫn thu bài được.` | `Đóng nhận bài`, `Hủy` |
| Đặt hạn | `Đặt lại hạn nộp` | ba cách như form | `Lưu`, `Hủy` |
| Xóa | `Xóa bài` | `Xóa bài "<tên>" khỏi danh sách?` / `<n> lần nộp trong thư mục <đường dẫn> vẫn được giữ. Bản chép file kèm (<m> MB) sẽ bị xóa.` | `Xóa` (đỏ), `Hủy` |
| Thư mục không còn | `Mở thư mục` | `Không còn thư mục bài nộp này. Có thể nó đã bị xóa hoặc chuyển đi.` | `Đóng` |

`FluentMessageBox` hiện có hai lựa chọn ở `Confirm`. `Show` với `YesNoCancel` thì chữ nút cố định là Có, Không, Hủy. Hộp Giao tiếp cần ba nút có tên riêng, nên thêm hàm `Choose` vào `FluentMessageBox` (T017).

## 7. Máy học sinh

| Chỗ | Đổi gì | Đợt |
| --- | --- | --- |
| Bảng Bài được giao | cột `Đã nộp`: `✔ <mã>` lấy từ dữ liệu đã lưu. Bài đóng: `đã đóng` nếu chưa nộp | B |
| Cửa sổ Nộp bài | bài đã đóng: nút `Nộp bài` khóa, dòng `Giáo viên đã đóng nhận bài này.` | B |
| Cửa sổ Nộp bài | mở từ bài khác thì chuyển sang bài đó, bỏ danh sách file đang chọn. Đang gửi thì không chuyển | B |
| Gia hạn, đóng | bóng thông báo: `Bài "<tên>": hạn nộp mới HH:mm.`, `Bài "<tên>" đã đóng nhận bài.` | B |
| Cửa sổ bài mới và Nộp bài | `Họ tên của em`: ô chọn `<số>. <tên>`, gõ để tìm, mục cuối `Tên em không có ở đây` mở ô gõ tay | C |

Lý do lỗi thu chỉ hiện cho HS như hiện nay. Không thêm cửa sổ.

## 8. Bàn phím và trợ năng

- Tab đi theo thứ tự: danh sách, hàng nút, bảng. Trong form theo thứ tự ở mục 4.
- `Ctrl+N` trong trang mở form. `F5` không làm gì vì bảng tự cập nhật.
- `Enter` trên một dòng bảng mở thư mục, như nhấp đúp.
- Mọi nút chỉ có icon phải có `AutomationProperties.Name`. Ô số liệu là nút bấm được, tên đọc là cả chữ lẫn số.
