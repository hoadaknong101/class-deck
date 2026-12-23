# Mô hình dữ liệu: Giao bài

Mọi kiểu nằm trong `QLPM.Core.Classroom`. Trường mới đều có giá trị mặc định để JSON cũ đọc được.

## 1. AssignmentRecord (bài, lưu trên máy GV)

| Trường | Kiểu | Đợt | Ý nghĩa |
| --- | --- | --- | --- |
| `Args` | `AssignmentArgs` | có sẵn, đổi thành `get; set;` | Nội dung bài. `Args.Due` là hạn hiện hành |
| `GivenAt` | `DateTimeOffset` | có sẵn | Lúc giao lần đầu |
| `ClassName` | `string?` | có sẵn | Tên lớp, quyết định thư mục bài nộp |
| `Machines` | `List<string>` | có sẵn | Tên mọi máy nhận. Luôn ghi khớp với `Recipients` |
| `Submissions` | `List<SubmissionRecord>` | có sẵn | Mọi lần nộp |
| `RoomId` | `string?` | A | Phòng lúc giao. `null` là bài cũ |
| `Recipients` | `List<AssignmentRecipient>` | A | Trạng thái nhận từng máy |
| `CloseAtDue` | `bool` | A | Tự đóng khi hết hạn |
| `ClosedAt` | `DateTimeOffset?` | A | Lúc GV đóng. `null` là GV chưa đóng |
| `ClassId` | `string?` | C | Id lớp trong `ClassBook` |
| `Roster` | `List<AssignmentStudent>` | C | Danh sách lớp chụp lúc giao |

`SubmissionsFolder` KHÔNG lưu. `AssignmentBook.FolderOf` vẫn tính từ `ClassName`, `Args.Title`, `Args.Id`, nên tên bài và lớp không được sửa sau khi giao.

## 2. Kiểu mới

```csharp
/// Trạng thái nhận bài của một máy.
public sealed class AssignmentRecipient
{
    public required string Machine { get; init; }
    public string Delivery { get; set; } = DeliveryStates.Pending;
    public string? Error { get; set; }                       // mã lỗi giao, khi Delivery = failed
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset? CollectRequestedAt { get; set; }  // lần yêu cầu thu gần nhất
    public string? CollectError { get; set; }                // mã lỗi của lần thu gần nhất
}

public static class DeliveryStates
{
    public const string Pending = "pending";      // chưa gửi, hoặc Console tắt giữa chừng
    public const string Delivered = "delivered";  // máy HS xác nhận
    public const string Failed = "failed";
    public const string Unknown = "unknown";      // bài từ bản 0.2.0, không biết đã nhận chưa
}

/// Đợt C. No = số thứ tự trong lớp, từ 1. Đây là khóa gửi cho máy HS.
public sealed record AssignmentStudent(int No, string StudentId, string FullName);
```

"Đang gửi" không lưu xuống đĩa. Nó nằm trong bộ nhớ của `AssignmentDispatcher`.

`SubmissionRecord` thêm trường tùy chọn ở cuối:

| Trường | Kiểu | Đợt | Ý nghĩa |
| --- | --- | --- | --- |
| `Skipped` | `int` = 0 | B | Số file không đọc được khi thu |
| `WorkFiles` | `int?` = null | B | Số file mới hoặc bị sửa. `null` là không biết |
| `StudentNo` | `int?` = null | C | Số thứ tự trong `Roster`. `null` là chưa khớp |

`ReceivedAssignment` trên máy HS thêm ở cuối: `string? LastReceipt = null`, `DateTimeOffset? LastSubmittedAt = null`, `bool Closed = false` (đợt B), `string? StudentName = null`, `int? StudentNo = null` (đợt C).

## 3. Lưu trữ

```
%LocalAppData%\QLPM\assignments\
  <id>.json                 bản ghi bài
  files\<id>\00-<tên file>  bản chép file kèm, tiền tố là thứ tự trong Args.Files
  deleted\<id>.json         bài đã xóa
C:\QLPM\Bài nộp\[<lớp>\]<bài> (<6 ký tự id>)\<máy> - <HS> - <giờ>\   không đổi
C:\QLPM\Bài tập\<bài> (<6 ký tự id>)\                                 máy HS, từ đợt B
```

- `AssignmentBook` chỉ đọc `*.json` ngay trong `assignments\`, không vào thư mục con.
- Mở sổ: bản ghi không có `Recipients` thì tạo từ `Machines` với `Delivery = unknown`. Máy đã có bài nộp thì `delivered`.
- Bản ghi hỏng thì bỏ qua và ghi cảnh báo, không xóa file.
- Mọi lần đổi bản ghi ghi xuống đĩa trong `_lock`, qua file `.tmp`.

## 4. Trạng thái hiển thị của một dòng

`AssignmentStatus.Rows(record, now, sending)` trong Core trả các dòng. Xét từ trên xuống, gặp điều kiện đúng đầu tiên thì dừng.

| Ưu tiên | Điều kiện | Mã | Chữ hiển thị | Nhóm số liệu |
| --- | --- | --- | --- | --- |
| 1 | `CollectRequestedAt` sau lần nộp cuối, chưa có `CollectError`, chưa quá 5 phút | `collecting` | Đang thu | giữ nhóm của trạng thái bên dưới |
| 2 | Như trên nhưng có `CollectError` | `collect-failed` | Lỗi thu: `<lý do>` | Có lỗi, thêm Đã nộp nếu có lần nộp, không thì thêm Chưa nộp |
| 3 | Như trên nhưng quá 5 phút | `collect-failed` | Lỗi thu: quá giờ | như trên |
| 4 | Lần nộp cuối là GV thu | `collected` | GV thu | Đã nộp |
| 5 | Lần nộp cuối sau hạn | `late` | Nộp trễ | Đã nộp, Nộp trễ |
| 6 | Có lần nộp | `submitted` | Đã nộp | Đã nộp |
| 7 | Máy nằm trong `sending` | `sending` | Đang gửi | không |
| 8 | `failed` | `failed` | Lỗi giao: `<lý do>` | Có lỗi |
| 9 | `pending` | `pending` | Chờ giao | không |
| 10 | `delivered` hoặc `unknown` | `not-submitted` | Chưa nộp | Chưa nộp |

- Số liệu "Đã nhận" là số máy `delivered` trên tổng máy nhận.
- Nơi nào nói "máy đã nhận bài" để thu, nhắc hay cập nhật thì gồm cả `delivered` và `unknown`, để bài từ bản 0.2.0 vẫn thu được. Riêng "Đã nhận" trong dải số liệu chỉ đếm `delivered`.
- Từ hai lần nộp thì thêm " (lần N)" vào các mã `collected`, `late`, `submitted`.
- Trễ: `ReceivedAt > Args.Due`. Không cộng 30 giây ân hạn.
- Báo cáo Excel gọi cùng hàm với `sending` rỗng. Bốn chữ cũ (Đã nộp, Nộp trễ, GV thu, Chưa nộp) giữ nguyên.

```mermaid
stateDiagram-v2
    [*] --> pending: GV bấm Giao
    pending --> delivered: máy HS xác nhận
    pending --> failed: lỗi gửi
    failed --> delivered: giao tiếp
    failed --> delivered: máy này nộp bài
    pending --> delivered: máy này nộp bài
    unknown --> delivered: máy này nộp bài
```

Máy trả lời quá chậm có thể bị ghi `failed` dù đã nhận. Vì vậy có bài nộp thì chắc chắn là đã nhận.

## 5. Đóng nhận bài

```csharp
public static readonly TimeSpan DueGrace = TimeSpan.FromSeconds(30);

public bool IsClosed(DateTimeOffset now) =>
    ClosedAt is not null || (CloseAtDue && Args.Due is { } due && now > due + DueGrace);
```

| Thao tác | Đổi gì |
| --- | --- |
| Đóng | `ClosedAt = now` |
| Mở lại | `ClosedAt = null`, `CloseAtDue = false` |
| Đặt hạn | `Args.Due = hạn mới hoặc null`. Hạn mới phải sau `now`. Bài phải đang nhận. Đặt null thì `CloseAtDue = false` |

## 6. AssignmentBook

Mọi hàm trả bản ghi đều trả **bản sao** (gồm bản sao các danh sách bên trong). Trong bảng này "lỗi" là mã chuỗi, `null` là thành công.

| Hàm | Đợt | Hành vi |
| --- | --- | --- |
| `Add(args, machines, className, roomId, closeAtDue)` | A | Thêm ba tham số tùy chọn ở cuối để test cũ còn chạy. Tạo `Recipients` ở `pending` |
| `SaveFiles(id, paths)` | A | Chép vào kho. Lỗi thì xóa phần dở và ném `IOException` |
| `FilePaths(record)` | A | Đường dẫn bản chép theo thứ tự `Args.Files`. Thiếu file thì trả `null` |
| `AddRecipients(id, machines)` | A | Thêm máy chưa có, bỏ trùng không phân biệt hoa thường |
| `SetDelivery(id, machine, state, error)` | A | Không hạ `delivered` xuống `failed` |
| `MarkCollect(id, machines)` | A | Đặt `CollectRequestedAt = now`, xóa `CollectError` |
| `SetCollectError(id, machine, error)` | A | |
| `Close`, `Reopen`, `SetDue` | A | Mục 5 |
| `Delete(id)` | A | Chuyển JSON sang `deleted\`, xóa `files\<id>` |
| `Accept(machine, message, tempPaths)` | sửa ở A | Mục 7 |
| `AssignStudent(id, submissionId, studentNo)` | C | |
| Sự kiện `Changed(string id)` | A | Bắn sau mọi thay đổi, ngoài `_lock`. `SubmissionAdded` giữ nguyên |

## 7. Accept, theo thứ tự

1. Không có bài: `unknown-assignment`.
2. File không hợp lệ hoặc quá dung lượng: mã của `ValidateFiles`. `SubmissionId` sai: `bad-id`.
3. Bài đã đóng: nhận nếu `message.Collected` và `CollectRequestedAt` của máy đó trong 10 phút gần nhất. Còn lại trả `assignment-closed`.
4. Tạo thư mục, chuyển file. Lỗi thì xóa thư mục vừa tạo rồi ném lại, `HandleSubmitAsync` đổi thành `io-error`.
5. Thêm lần nộp, đặt `Delivery = delivered`, xóa `CollectError`. Máy chưa có trong `Recipients` thì thêm vào.
6. Lưu. Bắn `SubmissionAdded` rồi `Changed`.

Bài tự nộp đến trong lúc đang thu: `CollectRequestedAt` cũ hơn lần nộp nên dòng thành "Đã nộp". Bài thu đến sau thêm một lần nữa. Không mất gì.
