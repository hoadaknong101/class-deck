# Hợp đồng: thành phần và bố cục

## 1. Chữ

Cửa sổ Console đặt `FontSize="15"`, cửa sổ Agent `14`, riêng màn hình thi của HS `15`. Phông là mặc định của WPF-UI.

| Dùng cho | Kiểu | Cỡ | Đậm |
| --- | --- | --- | --- |
| Tiêu đề trang | `PageTitle` | 22 | SemiBold |
| Tiêu đề thẻ, tiêu đề phần | `CardTitle` | 16 | SemiBold |
| Nội dung | không đặt | 15 (Agent 14) | |
| Nhãn ô nhập | `FieldLabel` | theo nội dung | SemiBold |
| Mô tả, gợi ý | `HintText` | 13 | |
| Lỗi | `ErrorText` | theo nội dung | |
| Nhãn nhóm menu | `SectionHeader` | 13 | SemiBold |
| Nhãn trạng thái, chú thích trong thẻ nhỏ | | 12 | SemiBold |
| Số thống kê | `StatValue` | 22 | SemiBold |
| Đồng hồ, số lớn để nhìn từ xa | | 30 | Bold |

Thang chữ: **12, 13, 14, 15, 16, 20, 22, 30**. Icon: **18** (trong dòng), **20** (menu, đầu thẻ nhỏ), **22** (đầu thẻ), **24** (ô 44), **26** (ô số liệu ở cửa sổ theo dõi thi), **28** (ô 48). Icon trong `ui:Button` để mặc định. Màn hình trình chiếu cho cả lớp nhìn (Xếp hạng, Gọi ngẫu nhiên) được dùng cỡ lớn hơn.

`FieldLabel`, `StatValue`, `FilterLabel`, `FilterBox` có trong `App.xaml`. Không trang nào được khai báo bản riêng:

```xml
<Style x:Key="FieldLabel" TargetType="TextBlock">
    <Setter Property="FontWeight" Value="SemiBold"/>
    <Setter Property="Margin" Value="0,12,0,4"/>
    <Setter Property="TextWrapping" Value="Wrap"/>
</Style>
<Style x:Key="StatValue" TargetType="TextBlock">
    <Setter Property="FontSize" Value="22"/>
    <Setter Property="FontWeight" Value="SemiBold"/>
</Style>
<Style x:Key="FilterLabel" TargetType="TextBlock">
    <Setter Property="VerticalAlignment" Value="Center"/>
    <Setter Property="Margin" Value="0,0,8,8"/>
</Style>
<Style x:Key="FilterBox" TargetType="ComboBox" BasedOn="{StaticResource {x:Type ComboBox}}">
    <Setter Property="Width" Value="170"/>
    <Setter Property="Margin" Value="0,0,16,8"/>
</Style>
```

## 2. Khoảng cách và bo góc

Thang: **0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 24**, thêm **32** cho một chỗ duy nhất: thụt nội dung dưới tiêu đề thẻ có icon. Khoảng 95% giá trị trong XAML hiện có nằm trong thang này.

| Chỗ | Giá trị |
| --- | --- |
| Lề thân cửa sổ chính, khe giữa menu và trang | 12 |
| Khe giữa hai thẻ | 10 |
| Trong thẻ | `18,14` (có sẵn trong kiểu) |
| Lề nội dung hộp thoại Console | trái, phải, dưới 20 |
| Lề nội dung cửa sổ Agent | `24,4,24,24` |
| Nội dung dưới tiêu đề thẻ có icon 22 | thụt trái 32 (icon 22 + khe 10), như trang Cài đặt |
| Giữa hai nút | 8 |
| Hàng nút tự xuống dòng | mỗi nút `Margin="0,0,8,6"` trong `WrapPanel` |
| Nhãn tới ô nhập của nó | 4 |
| Ô nhập tới nhãn kế | 12 |
| Hàng `CheckBox`, `RadioButton` xếp dọc | 4 đến 6 |
| Trên hàng nút cuối hộp thoại | 12 (hộp thông báo trên Agent: 24) |
| Dưới hàng nút cuối hộp thoại | đúng bằng lề nội dung, không thêm: 20 trên Console, 24 trên Agent và trang trong `PageWindow` |

Nhiều hộp cũ đặt lề nhãn `0,12,0,0` và để ô nhập tự chừa 4 px phía trên. Nhìn giống nhau; khi đổi sang `FieldLabel` thì bỏ 4 px ở ô nhập, nếu không sẽ thành 8.

Bo góc: **2, 3** vạch, thanh mảnh; **4** nút, ô chọn; **6** khung danh sách, mục menu; **8** thẻ; **10** ô icon, nhãn trạng thái; **12** khung nổi bật lớn.

## 3. Trang trong Console

```xml
<local:HostedPage x:Class="QLPM.Console.Features.…"
        xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml"
        xmlns:local="clr-namespace:QLPM.Console.Shell">
    <DockPanel>
        <!-- thống kê (nếu có), bộ lọc: DockPanel.Dock="Top" -->
        <!-- nội dung: một thẻ, hoặc hai cột 300 | 10 | * -->
    </DockPanel>
</local:HostedPage>
```

- Mở bằng `OpenPage(khóa, tên, icon, trang)`. Trang không có tiêu đề riêng, không có lề trái.
- Thứ tự từ trên xuống: thống kê, bộ lọc, nội dung.
- Danh sách và chi tiết: danh sách bên trái 300 px. Vùng trang hẹp hơn 900 px thì còn 240 px.
- Biểu mẫu một cột: `MaxWidth="760"`, canh trái, trong `ScrollViewer`. Trang Cài đặt là 860.
- Ô tìm nằm bên phải tiêu đề thẻ, rộng 240, có icon `Search24` và `PlaceholderText`.
- Nhãn lọc đi cùng ô lọc trong một `StackPanel` ngang, các cặp nằm trong `WrapPanel`.
- Mục menu mới: `Button` kiểu `NavItem`, icon kiểu `NavIcon`, `ToolTip` mô tả một câu, `AutomationProperties.Name` trùng chữ hiển thị.

Trang mẫu để đối chiếu: `Features/Classes/ClassesPage.xaml`.

## 4. Cửa sổ và hộp thoại

| Cần | Dùng |
| --- | --- |
| Báo tin | `FluentMessageBox.Show(chủ, chữ, tiêu đề, OK, loại)` |
| Hỏi trước khi làm | `FluentMessageBox.Confirm(chủ, tiêu đề, chữ, tên nút, kiểu)` |
| Hỏi trước khi xóa | như trên với `Kind.Danger`, `details` liệt kê thứ bị xóa |
| Nhập vài ô | `FormDialog` |
| Trang chạy kiểu hộp thoại | `PageWindow` |
| Công cụ của đề thi | kế thừa `ExamToolWindow` |
| Tin tới học sinh | `NoticeWindow` |

Cần cửa sổ riêng thì theo khung này:

```xml
<ui:FluentWindow … Title="…" Width="520" SizeToContent="Height" MinHeight="0" ResizeMode="NoResize"
        WindowStartupLocation="CenterOwner" ShowInTaskbar="False" FontSize="15"
        ExtendsContentIntoTitleBar="True" WindowBackdropType="Mica" WindowCornerPreference="Round">
    <DockPanel>
        <ui:TitleBar DockPanel.Dock="Top" ShowMaximize="False" ShowMinimize="False"
                     Title="{Binding Title, RelativeSource={RelativeSource AncestorType=Window}}"/>
        <StackPanel Margin="20,8,20,20">
            …
            <StackPanel Orientation="Horizontal" HorizontalAlignment="Right" Margin="0,12,0,0">
                <ui:Button Style="{StaticResource PrimaryButton}" MinWidth="96" Content="Lưu" IsDefault="True"/>
                <Button Style="{StaticResource DialogButton}" Content="Hủy" IsCancel="True"/>
            </StackPanel>
        </StackPanel>
    </DockPanel>
</ui:FluentWindow>
```

- Chiều rộng hộp cố định: 480 (một, hai ô), 520, 560, 640, 760. Cửa sổ kéo được phải có `MinWidth` không quá 1040 và `MinHeight` không quá 660.
- Luôn viết `MinHeight="0"` cạnh `SizeToContent="Height"`. Thiếu nó, hộp thấp hơn 320 px bị WPF-UI kéo lên 320 và thừa một khúc trống dưới hàng nút.
- Hàng nút ở dưới, bên phải. Nút chính trước, `Hủy` hoặc `Đóng` sau cùng.
- Có thay đổi thì là `Hủy`, chỉ xem thì là `Đóng`.
- `IsDefault` chỉ đặt khi gõ Enter nhầm không gây hại. Gửi tới máy học sinh, xóa, thu bài thì không đặt.
- Trong chữ của `FluentMessageBox`, đoạn đầu là câu hỏi, cách một dòng trống rồi tới hậu quả.

## 5. Nút

| Việc | Kiểu | Icon thường dùng |
| --- | --- | --- |
| Thêm, soạn mới | `SuccessButton` | `Add24` |
| Xóa dữ liệu đã lưu | `DangerButton` | `Delete24` |
| Lưu, gửi, giao, thu, mở, áp dụng | `PrimaryButton` | `Save24`, `Send24`, `Play24` |
| Xuất, nhập | `PrimaryButton` | `DocumentTable24`, `ArrowImport24`, `ArrowExportLtr24` |
| Sửa, nhân bản, xem trước, đặt lại lọc, tải lại | mặc định | `Edit24`, `Copy24`, `Eye24`, `ArrowReset24`, `ArrowClockwise24` |
| Bỏ một mục khỏi danh sách chưa lưu | mặc định | `Dismiss24` |
| Hủy, đóng | `DialogButton` | không icon |
| Lệnh trên thanh công cụ | `ToolCommand` + `ToolIconTile` + `ToolLabel` | mục 5 của `mau-sac.md` |
| Lọc nhanh, đổi kiểu xem | `RadioButton` kiểu `ThemeChoice` | |
| Bắt đầu tính giờ ca thi | xanh lá (`SuccessButton`) | `Play24` |
| Thống kê & xếp hạng | `AmberButton` | `Trophy24` |
| Thoát QLPM, trong hộp hỏi | `Kind.Danger` | |

- Ba dòng cuối là ngoại lệ đang có, giữ nguyên và không mở rộng sang chỗ khác.
- Nút mở danh sách lệnh (`Khác`, `File mẫu`): `ui:Button` có `ContextMenu`, bấm chuột trái cũng mở. Chữ trên nút là danh từ hoặc động từ, không có `…`; từng mục trong danh sách theo FR-053.
- Thanh lệnh nhiều nhóm như ca thi: mỗi nhóm một nhãn bên trái và một `WrapPanel`.
- Nút có màu hoặc có icon phải là `ui:Button`. `Button` thường không nhận ba kiểu vai trò.
- Không dùng `Appearance="Primary|Success|Danger"` trong Console: màu khác với kiểu vai trò.
- FR-041 và FR-040 va nhau khi một hàng có cả xuất và nhập (đều là hành động). Khi đó tô nút dùng thường nhất, nút kia để mặc định.
- Nút có lúc bị khóa: gọi `nút.Allow(điều kiện, "lý do")` (`Common/ButtonGate.cs`) thay cho `IsEnabled`. Nút bị khóa vẫn hiện tooltip, lý do đứng đầu. Đổi lời giải thích lúc chạy thì dùng `SetTip`, không gán `ToolTip`.
- Nhãn trạng thái: `Border` kiểu `StatusTag` chứa `TextBlock` kiểu `StatusTagText`, màu lấy từ thuộc tính `Tone` (`StatusTone`) của dòng dữ liệu. Lớp dữ liệu không giữ `Brush`.
- Nút trong bảng, trong dòng: chỉnh `Padding="10,4"`, vẫn dùng kiểu vai trò. Không tạo kiểu nút nhỏ riêng.
- Không chỉnh `Height`. Cần bằng chiều cao ô chọn cạnh bên thì gắn `ActualHeight` như `ClassesPage`.

## 6. Bảng

```xml
<DataGrid AutoGenerateColumns="False" IsReadOnly="True" HeadersVisibility="Column"
          CanUserAddRows="False" AutomationProperties.Name="Danh sách …">
```

- Không đặt lại `ColumnHeaderStyle`, `CellStyle`, `RowStyle`, `AlternationCount`, `Background` trong Console. Trong Agent phải gắn tay `TableHeader`, `TableCell`, `TableRow` như `StudentHomeWindow`.
- `RowHeight` để mặc định. Bảng nhiều dòng phải nhìn hết cả lớp (giám sát thi, bảng điểm) được đặt 30 đến 34.
- Trạng thái đơn giản có thể dùng chấm tròn 8 px cạnh chữ như bảng Nhật ký. Trạng thái cần nổi bật thì dùng nhãn.
- Mỗi cột có `Width` và `MinWidth`. Đúng một cột chính dùng `Width="*"`. Tổng `MinWidth` lớn hơn chỗ trống thì cho cuộn ngang và đặt `FrozenColumnCount` cho các cột nhận diện.
- Cột ngắn (số, giờ, trạng thái, tên dạng) dùng `Width="Auto"` kèm `MinWidth`, để cỡ chữ hoặc tiêu đề dài hơn không bị cắt. Cột chữ dài dùng `ElementStyle="{StaticResource TrimCell}"` (ba chấm, rê chuột xem đủ).
- `TableFit.KeepAuto` (gắn sẵn cho mọi `DataGrid` trong `App.xaml`) giữ cột `Auto` đủ rộng khi bảng có cột `*`; cột cố định phải đặt `MinWidth` bằng `Width`, nếu không WPF ép về 20 px. Cột có nội dung giãn theo cột (thanh tỉ lệ) phải đặt `Width` cố định, không dùng `Auto`.
- Chữ có thể chứa công thức (`$…$`) gắn `common:MathBlock.Text` thay cho `Text`. Câu có công thức tự xuống dòng, không rút gọn bằng "…" (WPF vẽ các công thức bị rút gọn đè lên nhau), nên ô chứa nó dùng `MinHeight`, không dùng `Height`.
- Ô tích trong bảng dùng `TableCheck` (chỉ xem) và `TableCheckEdit` (bấm được). Ô mặc định của `DataGridCheckBoxColumn` trắng ở giao diện tối.
- Không dùng `ListView` với `GridView`: tiêu đề và nền không theo giao diện tối.
- Trang có bảng chiếm phần còn lại: bọc `ScrollViewer` và gọi `PageFit.Attach` (`Common/PageFit.cs`), để cửa sổ 1100 × 660 vẫn thấy bảng và hàng nút dưới bảng.
- Cột tên người `SemiBold`. Số, ngày, giờ để trái như chữ.
- Tiêu đề cột ngắn, không viết tắt trừ từ trong `cau-chu.md`.
- Nhãn trong ô:

```xml
<Border CornerRadius="10" Padding="8,2" Background="{DynamicResource TagSubjectBrush}"
        HorizontalAlignment="Left" VerticalAlignment="Center">
    <TextBlock Text="Đã nộp" FontSize="12" FontWeight="SemiBold" Foreground="{DynamicResource TagSubjectTextBrush}"/>
</Border>
```

- Màu nhãn đổi theo trạng thái thì dùng `DataTrigger` gắn `DynamicResource`. Không để lớp dữ liệu trả về `Brush`.
- Bảng tự cập nhật phải giữ dòng đang chọn và vị trí cuộn.

## 7. Ô nhập và danh sách

- Ô nhập có nhãn ở trên. Chữ gợi ý trong ô (`PlaceholderText`) là ví dụ, không thay nhãn.
- Ô có giới hạn phải đặt `MaxLength`. Đơn vị ghi ngay sau ô (`phút`, `MB`).
- Lỗi hiện dưới ô sai bằng `ErrorText`, và đưa con trỏ tới ô sai đầu tiên. Không báo lỗi nhập bằng hộp thoại.
- `ListBoxItem` tự dựng phải `BasedOn` kiểu mặc định và chừa 14 px bên phải cho thanh cuộn nổi.
- Chữ phụ trong dòng `ListBox` dùng `Opacity="0.85"` thay `HintText`, để đọc được trên nền đang chọn. Đây là chỗ duy nhất được làm nhạt chữ bằng `Opacity`.

- Chọn một trong vài lựa chọn: `RadioButton` thường khi mỗi lựa chọn là một câu, `ThemeChoice` khi là một, hai từ, `ComboBox` khi quá năm lựa chọn.
- Bật, tắt có hiệu lực ngay: `ToggleSwitch`, nằm bên phải thẻ. Đánh dấu rồi mới bấm nút để áp dụng: `CheckBox`.
- Ngày: `DatePicker` với `Language="vi-VN"` và `SelectedDateFormat="Short"`.
- Tab (`TabControl`) dùng để tách phần việc lớn trong một trang, như Thi trắc nghiệm. Không lồng quá hai tầng. Lọc dữ liệu của cùng một bảng thì dùng `ThemeChoice`, không dùng tab.
- Tiến độ đo được dùng `ProgressBar` và luôn kèm số.

## 8. Chuyển động

Chỉ có hiệu ứng rê chuột của thanh công cụ (0,12 giây). Không thêm hiệu ứng khác, trừ màn hình trình chiếu cho cả lớp.

## 9. Logo

Dùng `Assets/qlpm.ico` có sẵn trong hai ứng dụng. Không vẽ lại, không đổi màu. Tên hiển thị: `QLPM — Quản lý phòng máy` (Console), `QLPM — Học sinh` (Agent).
