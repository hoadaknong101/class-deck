# Đặc tả: Chọn thư mục lưu bài nộp

**Số**: 005 · **Trạng thái**: Đang làm. Andy duyệt ngày 2026-12-28 · **Ngày**: 2026-12-28 · **Dựa trên code**: `main` tại `16c5470` (bản 0.3.2)

**Yêu cầu gốc** (Andy, 2026-12-28): "Hiện tại tôi thấy ổ đĩa này thường sẽ chặn quyền ghi, nên sẽ gặp lỗi khi học sinh nộp bài […] tôi mong muốn có thể đặt đường dẫn trên trình cài đặt ứng dụng ở máy giáo viên và trong phần setting của ứng dụng."

## Vấn đề

Bài học sinh nộp luôn vào `C:\QLPM\Bài nộp` trên máy giáo viên. Không ghi được vào đó thì:

- giáo viên không có cách đổi sang ổ khác;
- học sinh bị từ chối bài, và máy học sinh báo "không đọc/ghi được file bài làm" dù lỗi ở máy giáo viên;
- giáo viên không được báo, chỉ có một dòng trong nhật ký. Khi thu bài, bảng còn ghi lỗi là của máy học sinh.

Chỉ cho đổi đường dẫn thì chưa hết: ổ mới cũng có thể đầy, bị rút hoặc mất mạng giữa giờ.

## Luồng người dùng

### US-1. Đổi trong Cài đặt (P1)

- **Cho** Console đang mở phòng, **khi** giáo viên chọn `D:\QLPM\Bài nộp` và thư mục ghi được, **thì** bài nộp kế tiếp vào đó, không phải mở lại phòng.
- **Cho** thư mục không ghi được, **khi** giáo viên chọn nó, **thì** thấy lý do và thư mục cũ vẫn được dùng.

### US-2. Chọn khi cài (P1)

- **Cho** máy chưa cài QLPM, **khi** chạy trình cài giáo viên, **thì** có trang chọn thư mục, điền sẵn `C:\QLPM\Bài nộp`.
- **Cho** máy đã đổi thư mục trong Cài đặt, **khi** cài bản mới, **thì** trang này điền sẵn đúng thư mục đang dùng, bấm Tiếp là giữ nguyên.

### US-3. Thư mục hỏng giữa giờ (P1)

- **Cho** ổ chứa bài nộp vừa đầy hoặc mất kết nối, **khi** học sinh nộp, **thì** học sinh vẫn nhận mã kiểm tra, bài nằm ở nơi lưu tạm, giáo viên thấy cảnh báo.

### US-4. Bài đã nộp trước khi đổi (P1 mở được, P2 chuyển)

- **Cho** bài nộp nằm ở thư mục cũ, **khi** đổi thư mục, **thì** vẫn mở, chấm và sao lưu được.
- **Cho** giáo viên muốn gom một chỗ, **khi** bấm Chuyển bài cũ, **thì** bài sang thư mục đang dùng, không mất file nào.

## Yêu cầu

### Thiết lập

- **FR-001** Giáo viên PHẢI đổi được thư mục lưu bài nộp trong trang Cài đặt.
- **FR-002** Trình cài giáo viên PHẢI có trang chọn thư mục này, và tham số dòng lệnh cho cài im lặng.
- **FR-003** Trình cài và Cài đặt PHẢI đọc, ghi cùng một thiết lập của máy, dùng chung cho mọi tài khoản Windows trên máy đó. Lần đổi sau cùng là lần có hiệu lực, dù làm ở đâu.
- **FR-004** Chưa từng chọn thì hệ thống PHẢI dùng `<ổ hệ thống>\QLPM\Bài nộp` như hiện nay.
- **FR-005** Cài lại hoặc nâng cấp mà không đổi gì ở trang chọn thư mục (kể cả cài im lặng không có tham số) PHẢI giữ thư mục đang dùng.
- **FR-006** Đổi thư mục PHẢI có hiệu lực với lần nộp kế tiếp mà không cần mở lại phòng hay Console. Lần nộp đang lưu dở thì xong ở thư mục cũ.
- **FR-007** Đổi trong Cài đặt PHẢI ghi vào nhật ký hoạt động, có thư mục cũ và mới.
- **FR-008** Chọn gốc một ổ (`D:\`) thì hệ thống PHẢI đổi thành `D:\QLPM\Bài nộp` và cho giáo viên thấy trước khi lưu.

### Kiểm thư mục

- **FR-020** Trước khi nhận thư mục mới, hệ thống PHẢI thử tạo thư mục, ghi, đọc lại, đổi tên và xóa một file thử, bằng tài khoản Windows của giáo viên. Bước nào hỏng thì không nhận.
- **FR-021** Hệ thống PHẢI từ chối: đường dẫn không đầy đủ, dài quá 100 ký tự, thư mục Windows, Program Files, thư mục dữ liệu riêng của QLPM và mọi thư mục con của chúng, thư mục nằm trong hoặc chứa một thư mục bài nộp khác, thư mục đi qua liên kết (junction) trỏ tới các nơi đó.
- **FR-022** Hệ thống PHẢI cảnh báo và để giáo viên quyết định khi thư mục nằm ở Documents, Desktop, OneDrive hoặc thư mục cá nhân khác mà Windows hay chặn; ở ổ tháo được; ở ổ mạng; hoặc ổ còn dưới 2 GB trống.
- **FR-023** Trình cài PHẢI từ chối ổ mạng và ổ tháo được. Hai loại này chỉ chọn được trong Cài đặt.
- **FR-024** Trình cài chỉ được cấp quyền ghi cho mọi tài khoản trên thư mục mặc định và thư mục do chính nó vừa tạo. KHÔNG ĐƯỢC đổi quyền của thư mục đã có sẵn do người dùng chọn.
- **FR-025** Khi mở phòng và khi soạn bài để giao, hệ thống PHẢI kiểm lại thư mục đang dùng. Kiểm tra không được làm đứng màn hình.

### Khi không ghi được

- **FR-030** Không ghi được vào thư mục đang dùng thì hệ thống PHẢI lưu bài vào nơi lưu tạm trên máy giáo viên và trả mã kiểm tra cho học sinh như bình thường.
- **FR-031** Khi có bài phải lưu tạm, hoặc thư mục đang dùng không ghi được, trang Giao bài PHẢI hiện cảnh báo tới khi hết lỗi: thư mục nào, vì sao, bao nhiêu lần nộp đang lưu tạm, nút Kiểm tra lại và nút tới Cài đặt.
- **FR-032** Thư mục ghi được trở lại thì bài nộp sau đó PHẢI vào đúng thư mục. Hệ thống PHẢI tự thử lại ít nhất mỗi phút khi đang lỗi.
- **FR-033** Bài đang lưu tạm PHẢI chuyển được vào thư mục đang dùng bằng một nút trong cảnh báo.
- **FR-034** Cả nơi lưu tạm cũng không ghi được thì hệ thống PHẢI từ chối bài và báo giáo viên ngay, nêu tên máy.
- **FR-035** Thu bài lỗi vì máy giáo viên không ghi được thì bảng PHẢI ghi là lỗi ở máy giáo viên, không ghi là lỗi ở máy học sinh.
- **FR-036** Thư mục bài nộp không ghi được KHÔNG ĐƯỢC làm hỏng việc giao bài, và KHÔNG ĐƯỢC để lại bài giao dở trong danh sách.
- **FR-037** Mất điện hoặc mất ổ giữa lúc lưu KHÔNG ĐƯỢC để lại thư mục trông như một lần nộp đủ file.

### Bài đã nộp từ trước

- **FR-040** Đổi thư mục KHÔNG ĐƯỢC tự di chuyển hay xóa bài đã nộp.
- **FR-041** Bài nộp ở thư mục cũ PHẢI vẫn mở và chấm được.
- **FR-042** Bài không còn ở chỗ đã ghi thì hệ thống PHẢI tìm theo cùng tên thư mục con trong thư mục đang dùng, các thư mục từng dùng và nơi lưu tạm, rồi mới báo không tìm thấy.
- **FR-043** Một bài có lần nộp ở nhiều thư mục thì nút Mở thư mục PHẢI cho chọn thư mục nào.
- **FR-044** Giáo viên PHẢI chuyển được toàn bộ bài ở các thư mục từng dùng sang thư mục đang dùng. Mỗi lần nộp được chuyển trọn: chép, đối chiếu SHA-256 từng file rồi mới xóa bản cũ. Trùng tên khác nội dung, hoặc có file đang mở, thì cả lần nộp ở nguyên chỗ và được báo tên.
- **FR-045** Chuyển bài PHẢI hỏi trước, hiện tiến độ, hủy được, và chạy lại được sau khi dừng giữa chừng.

### Liên quan tới chức năng khác

- **FR-050** Sao lưu có kèm bài nộp PHẢI gồm bài ở thư mục đang dùng, các thư mục từng dùng và nơi lưu tạm. Thư mục không tới được thì báo tên, không báo là đã sao lưu đủ.
- **FR-051** Khôi phục PHẢI đưa bài nộp vào thư mục đang dùng của máy đó. File sao lưu KHÔNG ĐƯỢC đổi thư mục của máy đang khôi phục.
- **FR-052** Lối tắt "QLPM - Bài nộp" ngoài Desktop PHẢI mở đúng thư mục đang dùng, kể cả sau khi đổi trong Cài đặt.
- **FR-053** Gỡ cài đặt KHÔNG ĐƯỢC xóa bài nộp, dù ở thư mục nào.

## Tiêu chí thành công

- **SC-001** Với thư mục bị chặn ghi, 100% bài hợp lệ gửi lên vẫn được lưu và có mã kiểm tra, miễn là nơi lưu tạm ghi được.
- **SC-002** Đổi sang ổ D khi phòng đang mở: lần nộp kế tiếp nằm ở ổ D, bài cũ vẫn mở được.
- **SC-003** Đổi trong Cài đặt rồi cài đè bản mới, bấm Tiếp hết: thư mục không đổi.
- **SC-004** Dừng việc chuyển bài ở bất kỳ file nào rồi chạy lại: số file và nội dung bằng lúc đầu.
- **SC-005** Máy học sinh bản 0.3.2 nộp bài bình thường mà không phải cài lại.

## Ngoài phạm vi

- Đổi chỗ đề thi, bài mẫu, bài giảng AI (vẫn ở `C:\QLPM`) và điểm, danh sách bài, kết quả thi (vẫn ở `%LocalAppData%\QLPM`). Vì vậy đổi bài nộp sang ổ D **không** cứu được điểm khi hỏng ổ C hoặc khi ổ C bị đóng băng (Deep Freeze và tương tự). Việc đó cần sao lưu (003).
- Thư mục lưu trên máy học sinh.
- Thư mục khác nhau theo lớp hoặc theo bài.
- Tự dọn bài nộp cũ.

## Giả định

Andy duyệt cùng đặc tả ngày 2026-12-28:

1. Bài vẫn được nhận vào nơi lưu tạm khi thư mục hỏng, thay vì từ chối. Lý do: học sinh hết giờ là rời máy, từ chối thì dễ mất bài.
2. Bài cũ ở nguyên chỗ khi đổi thư mục, chỉ chuyển khi giáo viên bấm.
3. Mặc định vẫn là ổ C. Trình cài không tự chọn ổ D, vì ổ D có thể là phân vùng khôi phục hoặc ổ tháo được.
4. Mọi giáo viên dùng chung một máy thì dùng chung một thư mục bài nộp.

## Làm rõ

| Ngày | Câu hỏi | Trả lời |
| --- | --- | --- |
| 2026-12-28 | Duyệt đặc tả? | Andy: "Tôi duyệt, hãy bắt đầu cả 3 đợt". |
| | `[CẦN LÀM RÕ: lỗi Andy từng gặp hiện ở máy giáo viên hay máy học sinh, chữ báo lỗi là gì, bản QLPM nào?]` Lỗi ngày 2026-12-07 là ở máy học sinh (ghi vào Documents). Nếu là lỗi đó thì tính năng này không liên quan. | |
| | `[CẦN LÀM RÕ: có trường nào cần lưu lên ổ mạng hoặc USB không?]` Chưa trả lời, nên giữ như FR-022: cảnh báo rồi cho chọn. | |
