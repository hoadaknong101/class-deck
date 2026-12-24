# Hợp đồng giao diện: Giao bài

Chữ trong bảng là chữ hiển thị chính xác. Quy ước chung ở nguyên tắc VI của constitution và [002-giao-dien](../../002-giao-dien/spec.md).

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
│ ┌──────────────────────┐ │ [Đã nhận 27/28] [Đã nộp 12] [Nộp muộn 1]           │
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

- Cột trái rộng 300 px. Cột phải lấy phần còn lại. Vùng trang hẹp hơn 900 px thì cột trái còn 240 px, hàng nút tự xuống dòng (`WrapPanel`), hai ô lọc xếp dọc.
- Từ đợt E, cạnh nút Soạn bài mới có nút `Bài mẫu` mở kho (mục 10).
- Soạn bài thì form thay toàn bộ phần bên phải. Danh sách bên trái vẫn dùng được. Bấm một bài khi đang soạn dở thì xem bài đó, và nút trên cùng bên trái đổi thành `Tiếp tục soạn`.

## 3. Danh sách bài

| Phần | Chữ |
| --- | --- |
| Nút | `Soạn bài mới` (`SuccessButton`, icon `Add24`) |
| Ô tìm | gợi ý `Tìm tên bài, lớp` |
| Lọc trạng thái | `Tất cả`, `Đang nhận bài`, `Đã đóng` |
| Lọc trạng thái, từ đợt E | thêm `Bản nháp (<n>)`, chỉ hiện khi có bản nháp |
| Lọc phòng | `Phòng này`, `Mọi phòng` |
| Dòng 1 | tên bài, cắt bằng dấu ba chấm, tên đầy đủ khi rê chuột |
| Dòng 2 | `<lớp> · HH:mm dd/MM`. Không lớp thì bỏ phần lớp. `Mọi phòng` thì thêm tên phòng |
| Dòng 3 | `<đã nộp>/<tổng> đã nộp`, có hạn thì thêm ` · hạn HH:mm` (khác ngày thì thêm `dd/MM`) |
| Dòng 3, từ đợt D | thêm ` · đã chấm <n>` khi có bài đã chấm |
| Dòng bản nháp | tên hoặc `(chưa đặt tên)`, `Lưu lúc HH:mm dd/MM`, nhãn `Bản nháp` |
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

`Tên bài` và `Lớp` nằm cùng một hàng. Chưa có file kèm thì ẩn khung danh sách. Trong dãy nút của chi tiết bài chỉ `Thu bài` và `Thêm` có icon, để dãy nút vừa một dòng.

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

Hủy khi form đã có nội dung khác lúc mở: `Bỏ bài đang soạn?`, nút `Bỏ` (đỏ) và `Soạn tiếp`. Từ đợt E thay bằng hộp ở mục 10.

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

**Dải số liệu:** nút chọn một, kiểu `ThemeChoice`: `Tất cả <n>`, `Đã nhận <a>/<n>`, `Đã nộp <n>`, `Nộp muộn <n>`, `Chưa nộp <n>`, `Có lỗi <n>`. `Tất cả` để bỏ lọc.

**Dòng dưới hàng nút:** bài của phòng khác thì ghi lý do ở trên; đang chọn dòng thì `Đang chọn <n> máy. Bấm Esc để bỏ chọn.`; không thì kết quả thao tác gần nhất (`Đã nhắc 12 máy lúc 08:20.`).

**Bảng:** cột `Máy` 110, `Học sinh` 170, `Trạng thái` 200, `Lúc` 80, `File` phần còn lại, `Mã kiểm tra` 150 (đủ hiện cả mã để đối chiếu). Thu bài xong, dòng chữ trên bảng ghi `Đã yêu cầu thu bài từ <n> máy lúc HH:mm. Xem cột Trạng thái để biết máy nào đã gửi về.` Cột `Lúc` ghi `HH:mm`, khác ngày thì `dd/MM`. Chọn nhiều dòng được. Máy không trực tuyến thêm chữ `(tắt)` sau tên máy khi bài thuộc phòng đang mở. Chữ trạng thái theo `data-model.md` mục 4, màu chữ phụ trợ lấy từ `TagSubjectTextBrush` (đã nộp) và bút mới `TagWarnTextBrush`, `TagErrorTextBrush` khai báo đủ sáng và tối trong `TableTheme.cs`.

Chữ `Nộp muộn 7 phút` dùng `TagWarnTextBrush`, `Chưa nộp, quá hạn` dùng `TagErrorTextBrush`. Không chỉ dựa vào màu: chữ luôn đủ nghĩa.

Từ đợt C, dòng theo máy có hai em ghi `Ng. Văn A, Trần Thị B (muộn)`. Dòng theo học sinh có cột `STT`, `Học sinh`, `Máy`, rồi các cột như trên. Bài nộp chung thêm dòng `chung với <tên>` dưới tên máy ở cột Máy, tên dài thì xuống dòng chứ không cắt. Hai nhóm cuối bảng ghi ngay ở cột Học sinh: `<tên> (ngoài danh sách)` và `Chưa rõ học sinh`. Bấm `Đã nhận` hoặc `Có lỗi` thì chuyển sang Theo máy, vì hai số này đếm máy.

Từ đợt B, chữ trạng thái của dòng GV thu có `WorkFiles = 0` thêm ` · chưa có file mới hoặc bị sửa`. `Skipped > 0` thì thêm ` · bỏ <n> file không đọc được`.

**Menu chuột phải của dòng:** `Mở thư mục bài nộp`, `Các lần nộp…`, `Thu bài`, `Nhắc nộp bài`, từ đợt C thêm `Gán cho học sinh…`.

**Các lần nộp:** cửa sổ bảng `Lần`, `Lúc`, `Kiểu` (`Tự nộp`, `GV thu`), `Học sinh`, `File`, `Dung lượng`, `Mã kiểm tra`. Nhấp đúp mở thư mục.

## 6. Hộp thoại

| Khi | Tiêu đề | Nội dung | Nút |
| --- | --- | --- | --- |
| Thu bài | `Thu bài` | `Thu bài "<tên>" từ <n> máy?` / `Máy học sinh nén cả thư mục bài và gửi về. Học sinh thấy thông báo đã thu bài.` Có máy tắt thì thêm `<m> máy không trực tuyến sẽ không thu được.` | `Thu bài`, `Hủy` |
| Nhắc | `Nhắc nộp bài` | ô chữ có sẵn `Các em nộp bài "<tên>" nhé.` Có hạn thì thêm ` Hạn nộp: HH:mm.` | `Gửi cho <n> máy`, `Hủy` |
| Giao tiếp có máy mới | `Giao tiếp` | `<a> máy chưa nhận được bài và <b> máy mới vào phòng.` kèm danh sách máy mới | `Giao tất cả`, `Chỉ máy chưa nhận`, `Hủy` |
| Đóng | `Đóng nhận bài` | `Đóng nhận bài "<tên>"?` / `Còn <n> máy chưa nộp. Học sinh sẽ không tự nộp được nữa, anh/chị vẫn thu bài được.` | `Đóng nhận bài`, `Hủy` |
| Đặt hạn | `Đặt lại hạn nộp` | ba cách như form. Tới hết đợt A có dòng `Máy học sinh vẫn hiện hạn cũ. Anh/chị nhắn cho các em biết hạn mới.` | `Lưu`, `Hủy` |
| Xóa | `Xóa bài` | `Xóa bài "<tên>" khỏi danh sách?` / `<n> lần nộp trong thư mục <đường dẫn> vẫn được giữ. Bản chép file kèm (<m> MB) sẽ bị xóa.` | `Xóa` (đỏ), `Hủy` |
| Thư mục không còn | `Mở thư mục` | `Không còn thư mục bài nộp này. Có thể nó đã bị xóa hoặc chuyển đi.` | `Đóng` |

`FluentMessageBox` hiện có hai lựa chọn ở `Confirm`. `Show` với `YesNoCancel` thì chữ nút cố định là Có, Không, Hủy. Hộp Giao tiếp cần ba nút có tên riêng, nên thêm hàm `Choose` vào `FluentMessageBox` (T017).

## 7. Máy học sinh

| Chỗ | Đổi gì | Đợt |
| --- | --- | --- |
| Bảng Bài được giao | cột `Đã nộp`: `✔ <mã>` lấy từ dữ liệu đã lưu. Bài đóng: `đã đóng` nếu chưa nộp | B |
| Cửa sổ Nộp bài | bài đã đóng: nút `Nộp bài` khóa, dòng `Giáo viên đã đóng nhận bài này.` | B |
| Cửa sổ Nộp bài | mở từ bài khác thì chuyển sang bài đó, bỏ danh sách file đang chọn. Đang gửi thì không chuyển | B |
| Cửa sổ Nộp bài | mỗi file hai dòng: tên file, rồi thư mục chữ nhỏ; rê chuột thấy đủ đường dẫn | B |
| Gia hạn, đóng | bóng thông báo: `Bài "<tên>": hạn nộp mới HH:mm.`, `Bài "<tên>" đã đóng nhận bài.` | B |
| Cửa sổ bài mới và Nộp bài | `Họ tên của em`: bấm vào ô thì mở hộp chọn tên có ô tìm (gõ có dấu hay không dấu đều được), danh sách `<số>. <tên>` và ô `Tên em không có ở đây` để gõ tay. Bài không có danh sách lớp thì gõ thẳng vào ô. Mở lại sau khi một em đã nộp riêng thì điền sẵn em chưa nộp. Bên dưới có nút `Bạn ngồi cùng máy`, bấm thì hiện ô thứ hai và nút `Bỏ` | C |
| Cửa sổ Nộp bài | trên nút nộp ghi rõ: `Bài này nộp cho: <tên 1>` hoặc `<tên 1> và <tên 2>` | C |
| Cửa sổ Nộp bài | chọn cùng một tên hai lần: `Hai bạn phải khác nhau.`, nút nộp khóa | C |
| Hết giờ | cửa sổ thông báo có sẵn (`NoticeWindow`), chữ ở `giao-thuc.md` mục 10 | A |
| Nhận bài đã chấm | cửa sổ mới, mục 9 | D |

Lý do lỗi thu chỉ hiện cho HS như hiện nay. Không thêm cửa sổ.

## 8. Bàn phím và trợ năng

- Tab đi theo thứ tự: danh sách, hàng nút, bảng. Trong form theo thứ tự ở mục 4.
- `Ctrl+N` trong trang mở form. `F5` không làm gì vì bảng tự cập nhật.
- `Enter` trên một dòng bảng mở thư mục, như nhấp đúp. `Esc` trong bảng bỏ chọn mọi dòng.
- Hộp Thu bài, Giao tiếp, Nhắc, Đóng nhận bài: gõ `Enter` không làm nút chính.
- Mọi nút chỉ có icon phải có `AutomationProperties.Name`. Ô số liệu là nút bấm được, tên đọc là cả chữ lẫn số.
- Trong khung chấm: `Enter` ở ô Điểm lưu và sang em kế. `Ctrl+Enter` trong ô Nhận xét cũng vậy. `Alt+↑`, `Alt+↓` chuyển em.

## 9. Chấm và trả bài (D)

**Khung chấm.** Chi tiết bài có nút `Chấm bài` (mặc định, bấm được khi có dòng). Bấm thì khung rộng 320 px mở bên phải bảng, theo dòng đang chọn. Khung luôn nằm bên phải và cao hết trang. Trong lúc chấm, dải số liệu, các nút thu, nhắc, giao tiếp, đóng, cột Lúc, File và Mã kiểm tra tạm ẩn, cột Chấm giãn hết phần còn lại. Trang hẹp hơn 1560 px thì ẩn cả danh sách bài. Đóng khung thì hiện lại. (Bản đầu đặt khung dưới bảng khi trang hẹp: chụp thử ở 880 px thì bảng bị ép còn một vạch.)

```
┌ Chấm bài ──────────────────── ✕ ┐
│ 12. Nguyễn Văn A                 │
│ Nộp chung với 13. Trần Thị B     │
│ [ ] Chấm riêng từng em           │
│ Nộp muộn 7 phút · PC05 · lần 2   │
│ [Mở bài nộp]                     │
│ Điểm (0 đến 10)  [ 8,5 ]         │
│ Nhận xét                         │
│ [                              ] │
│ File đã chữa  [Thêm file…]       │
│ Đã lưu 09:12 · Đã chấm           │
│ [◀ Em trước]        [Em sau ▶]   │
└──────────────────────────────────┘
```

| Phần | Chữ |
| --- | --- |
| Cột mới trong bảng | `Điểm` 70, `Chấm` 150 (chữ trạng thái ở `data-model.md` mục 8) |
| Lọc bảng | `Mọi trạng thái chấm`, `Chưa chấm`, `Đã chấm, chưa trả`, `Đã trả`, `Có bài mới sau khi chấm` |
| Điểm sai | `Điểm từ 0 đến 10, tối đa hai số lẻ.` Không lưu, không sang em khác khi bấm Enter |
| Quá cỡ file chữa | `Tối đa 5 file, tổng 50 MB.` |
| Bài mới sau khi chấm | `Em đã nộp lại lúc HH:mm, sau khi anh/chị chấm.` |
| Giữ điểm khi có bài mới | nút `Giữ kết quả này` dưới dòng trên |
| Nút | `Trả bài` hoặc `Trả bài <n> em` (Primary), `Nhận theo tên` / `Dừng nhận theo tên`, trong `Thêm`: `Xuất bảng điểm…` |

`Chấm riêng từng em` tắt đi khi hai em đang khác điểm thì hỏi: `Dùng điểm của <tên đang chọn> cho cả hai em?`

**Hộp Trả bài:** tiêu đề `Trả bài`.

```
Trả kết quả bài "<tên>" cho <n> em ngay bây giờ?
Kết quả hiện trên máy các em vừa nộp. Chỉ trả khi lớp <lớp> còn ngồi ở máy.
<m> em chưa nhận được: <k> em máy không kết nối, <k> em đã nộp quá 60 phút, …
<c> em chưa chấm.
```

Nút `Trả bài <n> em`, `Nhận theo tên` (chỉ khi bài có danh sách), `Hủy`. n = 0 thì không có nút đầu.

**Nhận theo tên:** dải trên bảng ghi `Đang cho nhận bài theo tên: <n>/<tổng> em đã nhận.` và nút `Dừng`. Menu chuột phải của em đang giữ tên có `Gỡ khỏi máy <máy>`. Bắt đầu thì hỏi: `Mọi máy trực tuyến sẽ hiện danh sách tên của lớp <lớp>. Tiếp tục?`

**Máy học sinh**

| Màn hình | Nội dung |
| --- | --- |
| Chọn tên | `Bài "<tên>" đã chấm xong. Em chọn tên mình để xem.` Danh sách tên, ô tìm, tên có máy khác giữ thì mờ và ghi `đang xem ở máy khác`. Chọn được tối đa hai tên. Nút `Xem kết quả` |
| Che trước | `Kết quả bài "<tên>" của <tên HS>`, nút `Xem`, nút `Không phải em` (đóng, với nhận theo tên thì nhả tên) |
| Kết quả | tên HS, `Điểm: 8,5`, nhận xét, danh sách file với nút `Lưu…`, nút `Đóng`. Không có điểm thì bỏ dòng Điểm |

Đóng cửa sổ kết quả khi GV còn cho nhận theo tên thì quay về danh sách tên, để em khác dùng máy. Đóng cả danh sách tên thì mở lại từ icon khay, mục `Xem kết quả bài…`.

Lỗi chọn tên: `taken`: `Tên này đang được xem ở máy khác. Nếu không phải bạn em, hãy báo thầy cô.` `closed`: `Thầy cô đã dừng nhận bài theo tên.`

**Bảng điểm Excel:** trang `Bảng điểm`, cột `STT`, `Họ và tên`, `Máy`, `Trạng thái nộp`, `Muộn (phút)`, `Điểm`, `Nhận xét`, `Trạng thái chấm`. Bài không có danh sách thì mỗi máy một dòng. Tên file gợi ý `Bảng điểm - <bài> - <lớp>.xlsx`. Điểm ghi dạng số. Ô bắt đầu bằng `=`, `+`, `-`, `@` ghi dạng chữ.

## 10. Bản nháp và bài mẫu (E)

| Chỗ | Chữ |
| --- | --- |
| Dưới ô lọc danh sách | nút `<n> bản nháp chưa giao`, không tính bản đang mở, ẩn khi không có. Bấm thì lọc Bản nháp. Có nút này để GV thấy ngay bài soạn dở sau khi Console bị tắt |
| Mở form khác khi đang soạn dở (nhân bản, bản nháp khác, bài mẫu) | không hỏi, form cũ được lưu thành bản nháp. Không lưu được thì ở lại form cũ |
| Dưới form | `Đã lưu nháp HH:mm:ss`, lỗi thì `Chưa lưu được bản nháp: <lý do>.` |
| Hủy form | chưa đổi gì so với lúc mở thì đóng luôn. Đã đổi thì hỏi `Giữ bản nháp "<tên>" để soạn tiếp sau?`, nút `Giữ bản nháp`, `Bỏ bản nháp`, `Soạn tiếp` |
| Xóa nháp | `Xóa bản nháp "<tên>"?`, nút `Xóa` (đỏ), `Hủy` |
| File không còn | `Không tìm thấy "<đường dẫn>". Cắm lại USB hoặc bỏ file này.`, nút `Tìm lại` cạnh file |
| Hạn đã qua | `Giờ hết hạn trong bản nháp đã qua, hãy chọn lại.` |
| Quá 100 bản nháp | `Đã có 100 bản nháp. Hãy xóa bớt để bản này được lưu.` |
| Nút trong form và trong `Thêm` của chi tiết bài | `Cất thành bài mẫu…` |
| Hộp cất bài mẫu | ô `Tên bài mẫu`, `Khối`, `Môn`, dòng `Chép <n> file, <m> MB vào kho.`, nút `Cất`, `Hủy` |
| Trùng tên | `Đã có bài mẫu "<tên>".`, nút `Thay bản cũ`, `Cất thành bản riêng`, `Hủy`. Bản riêng thêm ` (2)` vào tên |
| Kho bài mẫu | cột `Tên`, `Khối`, `Môn`, `File`, `Dung lượng`, `Sửa lúc`. Ô tìm, lọc khối, lọc môn. Nút `Dùng bài mẫu` (Primary), `Sửa…`, `Xóa` (đỏ), `Xem mục đã xóa` |
| Kho trống | `Chưa có bài mẫu. Mở một bài đã giao rồi chọn Thêm, Cất thành bài mẫu.` |
| Mẫu hỏng | nhãn `Thiếu file: <tên>`, nút Dùng bị khóa, vẫn sửa và xóa được |

Kho bài mẫu mở ở phần bên phải của trang, như form. Khối và môn lấy từ các giá trị trong Quản lý lớp học, gõ thêm được.
