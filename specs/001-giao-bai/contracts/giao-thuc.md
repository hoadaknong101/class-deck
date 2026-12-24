# Hợp đồng giao thức: Giao bài

Bổ sung cho mục 11 của `docs/protocol.md`. Khi làm xong đợt nào thì chép phần của đợt đó sang `docs/protocol.md`.

**Đợt A và E không đổi giao thức.** Chỉ dùng lại `assignment.give`, `assignment.collect`, `msg.show`, `submit`, `submit-ack`.

## 1. Giao và giao tiếp (A)

Với mỗi máy: các gói `blob`, mỗi file một `transferId` riêng, rồi lệnh ký `assignment.give` với hạn chờ 60 giây. Giao tiếp gửi đúng `id` của bài cũ và `due` hiện hành.

Agent 0.2.0 nhận lại một `id` đã có thì chép thêm file "(2)". Vì vậy Console KHÔNG ĐƯỢC gửi lại máy đang ở `delivered`.

## 2. Mã khả năng mới (B)

`AgentCaps.Assignments2 = "assign2"`, Agent báo trong `hello.caps`. Có mã này nghĩa là Agent hiểu mục 3, 4 và 6.

`AgentCaps.Assignments3 = "assign3"` (đợt D): Agent hiểu mục 11.

Danh sách `caps` bị cắt ở 16 mục (`TeacherServer.cs`, hàm `Snapshot`). Hiện có 4.

## 3. Lệnh `assignment.update` (B)

```csharp
public sealed record AssignmentUpdateArgs(string Id, DateTimeOffset? Due, bool Closed);
```

- Chỉ gửi tới máy có `assign2`, đang trực tuyến, đã nhận bài.
- Máy vừa vào lại phòng thì được gửi lại một lần cho mỗi bài giao trong 24 giờ mà máy còn giữ. Thiếu bước này, máy mất mạng đúng lúc GV mở lại nhận bài sẽ khóa nút nộp mãi.
- `Due` là hạn mới đầy đủ, `null` là không hạn. Gửi lại nhiều lần cho kết quả như nhau.
- Agent: không có bài thì trả `unknown-assignment`. Có thì cập nhật, lưu, bắn sự kiện `AssignmentUpdated`.
- Đây chỉ để hiển thị. Máy GV luôn là nơi quyết có nhận bài hay không.

## 4. Thu bài (B)

`CollectArgs(string AssignmentId, bool Report = false)`. Console mới luôn đặt `Report = true`.

Thông điệp mới, Agent → Console, không ký, kiểu `"collect-report"`:

```csharp
public sealed record CollectReportMessage(string AssignmentId, string Error) : Message;
```

- Agent chỉ gửi khi lệnh thu có `Report = true` **và** không gửi được bài. Mỗi lệnh thu cho đúng một trong hai: một gói `submit` tới được Console, hoặc một `collect-report`. Mất kết nối giữa chừng thì không có gì, và hạn 5 phút của FR-042 lo phần đó.
- Console từ chối `submit` thì Console đã biết lỗi, Agent không gửi thêm `collect-report`. Console tự ghi mã lỗi đó vào dòng của máy.
- Console: thêm vào danh sách kiểm `IsAuthorized` của `ReceiveLoopAsync`. `Error` không nằm trong bảng mục 7 thì ghi `io-error`. Bỏ qua nếu không có yêu cầu thu đang chờ của máy đó.
- `SubmitMessage` thêm ở cuối `int Skipped = 0`, `int? WorkFiles = null`. Console kẹp `Skipped` và `WorkFiles` về khoảng 0 đến 100000.

**Đếm `WorkFiles`:** số file trong thư mục bài (bỏ file tạm Office) mà không trùng SHA-256 với file nào GV giao. Thư mục không có file nào thì báo `empty-folder`, không gửi zip.

## 5. Từ chối vì đã đóng (A)

`AssignmentBook.Accept` trả `assignment-closed`. `SubmissionHandler` trong Console đổi mã này thành `unknown-assignment` nếu máy chưa có `assign2`, vì Agent 0.2.0 dịch mã đó thành "giáo viên không còn nhận bài này". Nếu không đổi, HS thấy mã tiếng Anh.

Từ đợt B, `SubmitErrors.Text` có thêm `assignment-closed` cùng câu trên.

## 6. Danh sách lớp (C)

`AssignmentArgs` thêm ở cuối: `string? ClassName = null`, `List<RosterName>? Roster = null`.

```csharp
public sealed record RosterName(int No, string Name);
```

- Tối đa 200 mục, tên 1 đến 80 ký tự, `No` từ 1 đến 200 và không trùng. Sai thì `bad-roster`. Tên dài hơn 80 thì Console cắt trước khi gửi.
- Không gửi mã HS, ngày sinh, `StudentId`.
- `SubmitMessage` thêm ở cuối `List<Submitter>? Submitters = null`: một hoặc hai người, tên 1 đến 80 ký tự. Sai số lượng, trùng số thứ tự hoặc trùng cả hai tên tự gõ thì Console trả `bad-submitters`. `StudentName` vẫn được điền (`data-model.md` mục 2).
- `AssignmentArgs` thêm `bool ReportNames = false`, Console mới luôn đặt `true`. Khi có cờ này, mỗi lần HS chọn hoặc đổi tên, Agent gửi thông điệp mới `"assignment-names"`:

```csharp
public sealed record AssignmentNamesMessage(string AssignmentId, List<Submitter> Names) : Message;
```

- `assignment-names` nằm sau `IsAuthorized`. Console bỏ qua nếu máy không nhận bài đó hoặc danh sách sai. Agent gửi lại một lần sau mỗi lần kết nối lại cho các bài còn nhớ.
- Bài không có danh sách thì HS vẫn gõ được một hoặc hai tên.
- Console khớp từng người nộp: `No` có trong danh sách và tên khớp `QuizNames.Same`; rồi tên khớp đúng một HS. Không được thì đặt `No = null`. Hai người khớp vào cùng một HS thì giữ một.
- Agent cũ không có `Submitters`: tạo một người từ `StudentName`. Không tự tách chuỗi có dấu cộng hay dấu phẩy, vì dễ tách sai. GV gán hai em bằng tay (FR-085).
- Bài tự nộp mà không người nào khớp vào nhóm "Ngoài danh sách". Bài GV thu không khớp vào nhóm "Chưa rõ học sinh". Khớp một trong hai thì bài nằm ở dòng em khớp, tên kia nằm ở "Ngoài danh sách".

## 7. Mã lỗi

| Mã | Từ đâu | Chữ cho GV |
| --- | --- | --- |
| `offline` | Console | máy không kết nối |
| `not-approved` | Console | máy chưa được duyệt |
| `send-failed` | Console | mất kết nối khi gửi |
| `timeout` | Console | máy không trả lời |
| `collect-timeout` | Console | quá giờ |
| `missing-files` | Console | không còn bản chép file kèm trên máy giáo viên |
| `file-incomplete`, `hash-mismatch` | Agent | file bị lỗi khi gửi |
| `not-yet-valid`, `expired` | Agent | đồng hồ máy học sinh sai giờ |
| `unknown-assignment` | Agent | máy không còn giữ bài này |
| `handler-error`, `io-error` | Agent | máy học sinh không đọc hoặc ghi được file |
| `too-large` | Agent | thư mục bài vượt `<N>` MB |
| `empty-folder` | Agent, mới | chưa có file nào trong thư mục bài |
| `no-folder` | Agent, mới | không còn thư mục bài |
| `bad-submitters` | Console | tên người nộp không hợp lệ |
| `too-old` | Console, trả bài | đã nộp quá 60 phút, hãy mở nhận theo tên |
| `other-class` | Console, trả bài | máy đã nhận bài của lớp khác |
| `other-room` | Console, trả bài | bài của phòng khác |
| `in-exam` | Console, trả bài | máy đang thi |
| `old-version` | Console, trả bài | máy cần cài bản mới |
| `no-submission` | Console, trả bài | chưa nộp nên không biết máy, hãy mở nhận theo tên |
| `unknown-command` | Agent | máy học sinh cần cài bản mới |
| mã khác | | lỗi không rõ (`<mã>`) |

Bảng này nằm trong `AssignmentStatus.ErrorText(code, maxSubmitMB)` ở Core.

## 8. Tương thích

| Console | Agent | Kết quả |
| --- | --- | --- |
| Mới (A) | 0.2.0 | Mọi luồng US-1 đến US-4 chạy. Lỗi thu chỉ biết qua hạn 5 phút |
| Mới (B) | 0.2.0 | Như trên. Không gửi `assignment.update`. `Report` bị bỏ qua |
| 0.2.0 | Mới (B) | Không gửi `collect-report` vì không có cờ. Trường thêm trong `submit` bị bỏ qua |
| Mới (C) | 0.2.0 hoặc B | `roster` bị bỏ qua. HS gõ tên, Console khớp theo tên |
| Mới (C) | Mới (C) | Đủ |
| Mới (D) | Chưa có `assign3` | Không gửi gói nào ở mục 11. Trả bài ghi `old-version` |
| Cũ hơn D | Mới (D) | Không có lệnh mở nhận bài nên Agent không gửi `return-pick` |
| Trước C | Mới (C) | Không có `ReportNames` nên không gửi `assignment-names` |

## 9. Nhật ký hoạt động

| Sự kiện | Dữ liệu | Đợt |
| --- | --- | --- |
| `assignment.give` | có sẵn, thêm `resend: true` khi giao tiếp | A |
| `assignment.collect` | có sẵn | A |
| `assignment.submit` | có sẵn | |
| `assignment.close`, `assignment.reopen` | `id`, `title` | A |
| `assignment.due` | `id`, `due` | A |
| `assignment.remind` | `id`, `machines` | A |
| `assignment.delete` | `id`, `title`, số lần nộp | A |
| `assignment.due-notice` | `id`, `due`, `machines` | A |
| `assignment.assign-student` | `id`, `submission`, `students` (số thứ tự) | C |
| `assignment.grade` | `id`, `key`, `old`, `new` (điểm), `commentChanged`, `filesChanged` | D |
| `assignment.return` | `id`, `key`, `machine`, `revision`, `ok`, `error` | D |
| `assignment.return-open`, `assignment.return-close` | `id` | D |
| `assignment.template-save`, `assignment.template-delete` | `id`, `title` | E |

`assignment.grade` ghi một dòng khi GV rời ô, không ghi từng phím. Nội dung nhận xét không bao giờ vào nhật ký.

## 10. Báo hết giờ (A)

Dùng `msg.show` có sẵn, nên Agent 0.2.0 hiện được. Lệnh gửi song song, không gửi lại khi lỗi.

| Bài | Chữ |
| --- | --- |
| Còn nhận sau hạn | `Đã hết giờ nộp bài "<tên>". Em nào chưa nộp thì nộp ngay, bài sẽ bị đánh dấu nộp muộn.` |
| Bật tự đóng | `Đã hết giờ nộp bài "<tên>". Bài đóng nhận sau 30 giây. Em nào chưa nộp được thì báo thầy cô.` |

Console kiểm bằng hẹn giờ 2 giây ở `MainWindow`, chạy cả khi trang Giao bài không mở. Chỉ báo cho bài thuộc phòng đang mở. Không gửi tới máy đang thi.

## 11. Trả bài (D)

Kết quả đi bằng thông điệp thường, **không** bằng lệnh ký. `SendCommandAsync` ghi nguyên `args` vào nhật ký GV, nên nhận xét sẽ nằm vĩnh viễn trong nhật ký. Phần thi đã làm như vậy với `quiz-review`. Đường truyền vẫn là TLS và Agent chỉ nhận từ Console đã xác thực.

```csharp
// Console → Agent, "assignment-result"
public sealed record AssignmentResultMessage(string DeliveryId, string AssignmentId, string Title, string? ClassName, List<ResultItem> Items) : Message;
public sealed record ResultItem(List<string> Names, decimal? Score, string? Comment, List<AssignmentFile> Files);

// Agent → Console, "assignment-result-ack"
public sealed record AssignmentResultAckMessage(string DeliveryId, bool Ok, string? Error = null) : Message;

// Agent → Console, "return-pick". Rỗng là bỏ chọn
public sealed record ReturnPickMessage(string AssignmentId, List<int> Nos) : Message;

// Console → Agent, "return-state"
public sealed record ReturnStateMessage(string AssignmentId, List<int> Mine, List<int> Taken, string? Error = null) : Message;
```

Lệnh ký: `assignment.return-open` với `ReturnOpenArgs(string AssignmentId, string Title, string? ClassName, List<RosterName> Roster)`, và `assignment.return-close` với `ReturnCloseArgs(string AssignmentId)`. `Roster` chỉ gồm các em đã có kết quả, không kèm điểm.

**Trả thẳng**

1. Console gom kết quả theo máy đích. Hai em cùng lần nộp và cùng kết quả thì một `ResultItem` hai tên, khác kết quả thì hai mục.
2. Gửi file đã chữa bằng `blob`, rồi `assignment-result`. `Items` từ 1 đến 2 mục.
3. Agent kiểm đủ file và SHA-256, mở cửa sổ, trả ack. Lỗi thì trả ack `file-incomplete` hoặc `hash-mismatch` và xóa file tạm.
4. Ack OK: `SetReturned`. Lỗi hoặc quá 60 giây kể từ lúc gửi xong: `SetReturnError`. `DeliveryId` lạ thì bỏ qua.

**Nhận theo tên**

```mermaid
sequenceDiagram
    participant GV as Console
    participant M as Máy học sinh
    GV->>M: assignment.return-open (tên các em có kết quả)
    M->>GV: return-pick [12]
    alt số 12 chưa máy nào giữ
        GV->>M: return-state mine=[12]
        GV->>M: blob, assignment-result (chỉ của số 12)
        M-->>GV: assignment-result-ack
    else đã có máy giữ
        GV->>M: return-state error=taken
    end
    GV->>M: assignment.return-close
```

- Console kiểm: phiên đang mở, máy đã duyệt và nằm trong số máy được mời, tối đa hai số, số có trong `Roster` đã gửi. Mã từ chối: `closed`, `taken`, `not-in-roster`, `too-many`.
- GV gỡ lượt chọn: Console gửi `return-state` với `Mine` rỗng. Agent đóng cửa sổ kết quả và quay về danh sách tên.
- Máy vào phòng khi phiên đang mở, hoặc mất kết nối rồi vào lại, thì được gửi lại `return-open` và `return-state`.
- Chọn được tên mà không gửi được kết quả thì Console gửi thêm `return-state` với `error=send-failed`, để em bấm lại.
- Mất kết nối không tự nhả tên, vì máy có thể vẫn đang hiện kết quả.

**Kiểm ở Agent:** `Items` quá 2, `Names` quá 2, điểm ngoài 0 đến 10, nhận xét quá 2000 ký tự, quá 5 file hoặc 50 MB thì bỏ gói và trả ack `bad-args`. Tên file kiểm như file giao bài.

**File trên máy HS:** nằm ở thư mục tạm của Agent, xóa khi đóng cửa sổ, khi có kết quả khác, và khi Agent khởi động. HS bấm Lưu thì mới chép ra nơi em chọn.
