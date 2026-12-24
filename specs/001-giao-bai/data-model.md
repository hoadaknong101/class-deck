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
| `DueNoticeFor` | `DateTimeOffset?` | A | Hạn đã báo hết giờ. Khác `Args.Due` thì hạn hiện hành chưa báo |
| `ClassId` | `string?` | C | Id lớp trong `ClassBook` |
| `Roster` | `List<AssignmentStudent>` | C | Danh sách lớp chụp lúc giao |
| `Grades` | `List<AssignmentGrade>` | D | Kết quả chấm |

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
    public List<Submitter> Names { get; set; } = [];         // đợt C: các em đã chọn tên trên máy này, 0 đến 2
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

/// Đợt C. Một người nộp. No = null là tên tự gõ hoặc chưa khớp danh sách.
public sealed record Submitter(string Name, int? No = null);

/// Đợt D. Kết quả chấm của một đích chấm.
public sealed class AssignmentGrade
{
    public required string Key { get; init; }              // mục 8
    public decimal? Score { get; set; }                    // 0..10, tối đa 2 số lẻ
    public string? Comment { get; set; }                   // tối đa 2000 ký tự
    public List<AssignmentFile> Files { get; set; } = [];  // file đã chữa, bản chép ở graded\
    public string? SubmissionId { get; set; }              // lần nộp được chấm, null là chấm khi chưa nộp
    public bool Split { get; set; }                        // đã tách khỏi bạn nộp chung
    public DateTimeOffset GradedAt { get; set; }
    public int Revision { get; set; }                      // tăng mỗi lần đổi điểm, nhận xét, file
    public int ReturnedRevision { get; set; }              // 0 là chưa trả
    public DateTimeOffset? ReturnedAt { get; set; }
    public string? ReturnedMachine { get; set; }
    public string? ReturnError { get; set; }
}
```

"Đang gửi" không lưu xuống đĩa. Nó nằm trong bộ nhớ của `AssignmentDispatcher`.

`SubmissionRecord` thêm trường tùy chọn ở cuối:

| Trường | Kiểu | Đợt | Ý nghĩa |
| --- | --- | --- | --- |
| `Skipped` | `int` = 0 | B | Số file không đọc được khi thu |
| `WorkFiles` | `int?` = null | B | Số file mới hoặc bị sửa. `null` là không biết |
| `Submitters` | `List<Submitter>?` = null | C | Một hoặc hai người nộp. `null` là bài cũ, dùng `StudentName` |

`ReceivedAssignment` trên máy HS thêm ở cuối: `string? LastReceipt = null`, `DateTimeOffset? LastSubmittedAt = null`, `bool Closed = false` (đợt B), `List<Submitter>? Submitters = null` (các em đã chọn tên) và `List<Submitter>? Submitted = null` (các em đã đứng tên một lần nộp, để lần sau điền sẵn em còn lại) (đợt C). Điểm và nhận xét KHÔNG BAO GIỜ có trong file trạng thái này.

`StudentName` của lần nộp có hai người là `"<tên 1> + <tên 2>"`, để thư mục bài nộp và Console bản cũ vẫn đọc được. Mỗi tên cắt còn 28 ký tự khi đặt tên thư mục.

## 3. Lưu trữ

```
%LocalAppData%\QLPM\assignments\
  <id>.json                 bản ghi bài
  files\<id>\00-<tên file>  bản chép file kèm, tiền tố là thứ tự trong Args.Files
  deleted\<id>.json         bài đã xóa, còn cả điểm
  graded\<id>\<id file>-<tên file>  file đã chữa (đợt D)
  deleted\graded\<id>\       file đã chữa của bài đã xóa (đợt D)
  drafts\<id nháp>.json      bản nháp (đợt E)
C:\QLPM\Bài nộp\[<lớp>\]<bài> (<6 ký tự id>)\<máy> - <HS> - <giờ>\   không đổi
C:\QLPM\Bài tập\<bài> (<6 ký tự id>)\                                 máy HS, từ đợt B
C:\QLPM\Bài mẫu\<tên> (<6 ký tự id>)\bai-mau.json                    máy GV, đợt E
C:\QLPM\Bài mẫu\<tên> (<6 ký tự id>)\files\00-<tên file>
C:\QLPM\Bài mẫu\Đã xóa\<tên> (<6 ký tự id>)\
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
| 5 | Lần nộp cuối do HS tự nộp, sau hạn | `late` | Nộp muộn `<bao lâu>` | Đã nộp, Nộp muộn |
| 6 | Có lần nộp | `submitted` | Đã nộp | Đã nộp |
| 7 | Máy nằm trong `sending` | `sending` | Đang gửi | không |
| 8 | `failed` | `failed` | Lỗi giao: `<lý do>` | Có lỗi |
| 9 | `pending` | `pending` | Chờ giao | không |
| 10 | `delivered` hoặc `unknown`, đã qua hạn | `overdue` | Chưa nộp, quá hạn | Chưa nộp |
| 11 | `delivered` hoặc `unknown` | `not-submitted` | Chưa nộp | Chưa nộp |

- Số liệu "Đã nhận" là số máy `delivered` trên tổng máy nhận.
- Nơi nào nói "máy đã nhận bài" để thu, nhắc hay cập nhật thì gồm cả `delivered` và `unknown`, để bài từ bản 0.2.0 vẫn thu được. Riêng "Đã nhận" trong dải số liệu chỉ đếm `delivered`.
- Từ hai lần nộp thì thêm " (lần N)" vào các mã `collected`, `late`, `submitted`.
- Muộn: `ReceivedAt > Args.Due`. Không cộng 30 giây ân hạn.
- `<bao lâu>`: dưới 60 phút ghi `7 phút` (làm tròn lên, ít nhất 1). Dưới 24 giờ ghi `1 giờ 05 phút`. Từ 24 giờ ghi `2 ngày` (làm tròn xuống). Hàm `AssignmentStatus.LateText(TimeSpan)`.
- Báo cáo Excel gọi cùng hàm với `sending` rỗng. Chữ "Nộp trễ" của bản 0.2.0 đổi thành "Nộp muộn" ở mọi nơi. "Đã nộp", "GV thu", "Chưa nộp" giữ nguyên.
- **Theo học sinh (C):** một dòng mỗi HS trong `Roster`. Lấy lần nộp mới nhất mà `Submitters` có `No` của em đó, rồi xét dòng 4, 5, 6. Không có lần nào thì xét dòng 10, 11 (coi như đã nhận bài). Một lần nộp hai người cho ra hai dòng giống trạng thái, file, mã.
- **Theo máy (C):** trạng thái máy lấy lần nộp mới nhất của máy. Cột Học sinh liệt kê hợp của `Recipient.Names` và mọi `Submitters` của máy, em nộp muộn có thêm `(muộn)`, em chưa đứng tên lần nào có thêm `(chưa nộp)`.
- **Máy còn thiếu bài** (hàm `NeedsSubmission`): chưa có lần nộp nào, hoặc có em trong `Names` chưa đứng tên lần nộp nào. Thu bài, Nhắc và báo hết giờ dùng chung hàm này.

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
| Báo hết giờ | `DueNoticeFor = Args.Due`, ghi trước khi gửi. Chỉ khi `now >= Due`, `DueNoticeFor != Due`, `ClosedAt` là null. Quá 2 phút thì chỉ ghi, không gửi |
| Đặt hạn | `Args.Due = hạn mới hoặc null`. Hạn mới phải sau `now`. Bài phải đang nhận. Đặt null thì `CloseAtDue = false` |

## 6. AssignmentBook

Mọi hàm trả bản ghi đều trả **bản sao** (gồm bản sao các danh sách bên trong). Trong bảng này "lỗi" là mã chuỗi, `null` là thành công.

| Hàm | Đợt | Hành vi |
| --- | --- | --- |
| `Add(args, machines, className, roomId, closeAtDue)` | A | Thêm ba tham số tùy chọn ở cuối để test cũ còn chạy. Tạo `Recipients` ở `pending` |
| `SaveFiles(id, [(path, name)])` | A | Chép vào kho dưới tên `name`, trả đường dẫn bản chép. Lỗi thì xóa phần dở và ném `IOException` |
| `FilePaths(record)` | A | Đường dẫn bản chép theo thứ tự `Args.Files`. Thiếu file thì trả `null` |
| `AddRecipients(id, machines)` | A | Thêm máy chưa có, bỏ trùng không phân biệt hoa thường |
| `SetDelivery(id, machine, state, error)` | A | Không hạ `delivered` xuống `failed` |
| `MarkCollect(id, machines)` | A | Đặt `CollectRequestedAt = now`, xóa `CollectError` |
| `SetCollectError(id, machine, error)` | A | |
| `Close`, `Reopen`, `SetDue` | A | Mục 5 |
| `Delete(id)` | A | Chuyển JSON sang `deleted\`, xóa `files\<id>`. Từ đợt D chuyển `graded\<id>` sang `deleted\graded\<id>` |
| `Accept(machine, message, tempPaths)` | sửa ở A | Mục 7 |
| `DiscardFiles(id)` | A | Bỏ bản chép của bài chưa giao được |
| `BrokenFiles` | A | Tên các file JSON không đọc được khi mở sổ, để ghi nhật ký |
| `TakeDueNotices(roomId)` | A | Trả các bài của phòng cần báo hết giờ và đánh dấu đã báo trong cùng một lần khóa |
| `SetNames(id, machine, submitters)` | C | Tối đa hai, không trùng |
| `AssignSubmitters(id, submissionId, nos)` | C | Một hoặc hai số thứ tự có trong `Roster` |
| `SetGrade(id, key, score, comment)`, `AddGradedFiles`, `RemoveGradedFile`, `SplitGrade` | D | Mục 8 |
| `SetReturned(id, key, revision, machine)`, `SetReturnError(id, key, error)` | D | Mục 8 |
| Sự kiện `Changed(string id)` | A | Bắn sau mọi thay đổi, ngoài `_lock`. `SubmissionAdded` giữ nguyên |

## 7. Accept, theo thứ tự

1. Không có bài: `unknown-assignment`.
2. File không hợp lệ hoặc quá dung lượng: mã của `ValidateFiles`. `SubmissionId` sai: `bad-id`.
3. Bài đã đóng: nhận nếu `message.Collected` và `CollectRequestedAt` của máy đó trong 10 phút gần nhất. Còn lại trả `assignment-closed`.
4. Tạo thư mục, chuyển file. Lỗi thì xóa thư mục vừa tạo rồi ném lại, `HandleSubmitAsync` đổi thành `io-error`.
5. Thêm lần nộp, đặt `Delivery = delivered`, xóa `CollectError`. Máy chưa có trong `Recipients` thì thêm vào.
6. Lưu. Bắn `SubmissionAdded` rồi `Changed`.

Bài tự nộp đến trong lúc đang thu: `CollectRequestedAt` cũ hơn lần nộp nên dòng thành "Đã nộp". Bài thu đến sau thêm một lần nữa. Không mất gì.

## 8. Chấm và trả bài (D)

**Khóa chấm**

| Bài | Khóa | Ghi chú |
| --- | --- | --- |
| Có `Roster` | `hs:<No>` | Lần nộp ngoài danh sách phải gán cho HS trước, hoặc chấm bằng `nop:<SubmissionId>` |
| Không có `Roster` | `may:<TÊN MÁY>` | Viết hoa để so khớp |

**`SetGrade`**

1. Kiểm điểm: 0 đến 10, tối đa hai số lẻ. Sai thì trả `bad-score`, không đổi gì. Nhận xét quá 2000 ký tự thì `bad-comment`.
2. Tìm bạn nộp chung: HS khác đứng tên cùng lần nộp mới nhất, và cả hai đều không `Split`. Có thì ghi giống nhau cho cả hai.
3. Giá trị mới giống giá trị cũ thì không tăng `Revision`. Khác thì tăng, đặt `GradedAt`, `SubmissionId` là lần nộp mới nhất, xóa `ReturnError`.
4. Điểm, nhận xét, file đều trống thì xóa bản ghi chấm, trừ khi đã trả. Đã trả thì giữ và coi là đã sửa.

**Trạng thái chấm**, xét từ trên xuống:

| Điều kiện | Mã | Chữ |
| --- | --- | --- |
| Không có bản ghi chấm | `ungraded` | Chưa chấm |
| `ReturnError` khác null | `return-failed` | Lỗi trả: `<lý do>` |
| `ReturnedRevision = Revision` | `returned` | Đã trả HH:mm dd/MM |
| `ReturnedRevision > 0` | `changed` | Đã sửa, chưa trả lại |
| còn lại | `graded` | Đã chấm |

Cờ `có bài mới sau khi chấm` hiện thêm khi lần nộp mới nhất của em khác `Grade.SubmissionId`. Cờ này không đổi trạng thái chấm.

`SetReturned` nhận số `revision` lúc gửi. GV sửa điểm trong khi đang gửi thì trạng thái đúng là `changed`.

**Trả thẳng về máy** (`ReturnTargets(record, allRecords, onlineMachines, roomId, now)`, hàm thuần): lần nộp mới nhất của em trong 60 phút, máy trực tuyến có `assign3`, `RoomId` trùng, không đang thi, và không có bài nào khác lớp giao cho máy đó sau lần nộp. Không đạt thì trả lý do: `too-old`, `offline`, `old-version`, `other-room`, `in-exam`, `other-class`, `seat-changed`, `no-submission`.

`seat-changed`: từ ba em trở lên nộp lần cuối ở cùng một máy thì chỉ hai em nộp sau cùng được trả thẳng, vì em nộp trước chắc đã đổi chỗ.

**Giữ kết quả cũ khi có bài mới** (`KeepGrade`): GV đã xem bài mới và không đổi điểm thì gắn kết quả với lần nộp mới nhất, không tăng `Revision`. Không có thao tác này thì cờ "có bài mới" hiện mãi, vì lưu lại giá trị cũ không ghi gì.

**Dòng ngoài danh sách** dùng khóa `nop:` của lần nộp đã chấm gần nhất, nên em nộp lại thì điểm còn. Gán bài đó cho HS thì kết quả chuyển sang khóa `hs:` của các em, trừ em đã có kết quả riêng.

**Phiên nhận theo tên** chỉ nằm trong bộ nhớ (`ReturnSession`): id bài, máy nào giữ những số thứ tự nào. Đóng Console thì phiên kết thúc.

## 9. Bản nháp và bài mẫu (E)

```csharp
public sealed record AssignmentDraft(string Id, DateTimeOffset SavedAt, string Title, string? ClassName, string? ClassId, string Instructions,
    List<DraftFile> Files, string DueKind, int? DueMinutes, DateTimeOffset? DueAt, bool CloseAtDue, int MaxSubmitMB, string? FromTemplate);

public sealed record DraftFile(string Path, string Name); // tên gửi cho HS có thể khác tên trên đĩa khi nhân bản

public sealed record AssignmentTemplate(string Id, string Title, string Instructions, List<AssignmentFile> Files, int MaxSubmitMB,
    int? DueMinutes, string? Grade, string? Subject, DateTimeOffset UpdatedAt, int Version = 1);
```

- `DueKind`: `none`, `after`, `at`.
- Bản nháp cho phép giá trị chưa hợp lệ (tên trống, dung lượng gõ sai thì lưu 50). Kiểm khi giao, không kiểm khi lưu.
- `AssignmentDraftStore`: `All`, `Save`, `Delete`. Ghi qua file `.tmp`. File hỏng thì bỏ qua và ghi cảnh báo.
- Nhân bản hoặc dùng bài mẫu: đường dẫn file trong bản nháp trỏ vào kho của bài gốc hoặc bài mẫu. Bài gốc bị xóa thì xử lý như file không còn (FR-123).
- `AssignmentTemplateLibrary`: `All`, `Save`, `SaveFrom(record)`, `Update`, `Delete`, `Restore`. Ghi vào thư mục tạm cạnh đó rồi đổi tên, lỗi thì xóa thư mục tạm.
- Bài mẫu thiếu file, sai cỡ hoặc sai SHA-256 vẫn hiện, có `Problem` ghi lý do, không dùng được cho tới khi sửa. Mở kho chỉ kiểm file còn và đúng cỡ; SHA-256 kiểm lúc bấm Dùng, vì kho có thể tới hàng trăm GB.
- `bai-mau.json` không đọc được thì mục đó mang tên thư mục, chỉ xóa được.
- Sửa bài mẫu giữ nguyên id và không để bản cũ vào "Đã xóa". Chỉ thay bản trùng tên mới làm vậy.
- Tạo mẫu từ bài đã giao: `DueMinutes` là số phút từ `GivenAt` tới hạn, làm tròn, chỉ lấy khi từ 1 đến 1440.
