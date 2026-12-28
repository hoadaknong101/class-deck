# Đặc tả: Giao bài (gom Giao bài và Bài nộp)

| | |
| --- | --- |
| **Mã** | 001-giao-bai |
| **Trạng thái** | Đã duyệt. Andy duyệt bản 2 ngày 2026-12-23. Cả năm đợt đã code, còn thử với máy học sinh thật, xem `tasks.md` |
| **Ngày** | 2026-12-23 |
| **Dựa trên code** | `main` tại `ee752a1` (bản 0.2.0) |
| **Yêu cầu gốc** | "Hiện tại nó đang được chia ra thành 2 màn hình, Giao bài và Bài nộp. Bây giờ tôi muốn gom nó thành một màn hình thành chức năng "Giao bài", bỏ màn hình Bài nộp đi." (Andy, 2026-12-23) |

## 1. Vấn đề

Giao bài và thu bài là một việc, nhưng giáo viên (GV) phải làm ở hai nơi:

- Giao xong thì trang Giao bài tự đóng, về Phòng máy. GV phải tự mở Bài nộp để theo dõi.
- Máy không nhận được bài vẫn hiện "chưa nộp" ở Bài nộp, giống hệt máy đã nhận mà học sinh (HS) chưa làm. Không có cách gửi lại cho riêng máy đó.
- Không có máy trực tuyến thì mục Giao bài bị khóa.
- Thu bài lỗi thì chỉ máy HS thấy. GV tưởng HS chưa nộp.

Ngoài ra, chấm và trả bài hiện làm hoàn toàn ngoài phần mềm, và bài soạn dở mất khi tắt Console.

Gom hai trang vào một chỗ mà giữ nguyên các điểm trên thì chỉ đỡ một lần bấm. Vì vậy đặc tả này gồm cả phần sửa luồng.

## 2. Mục tiêu và phạm vi

**Mục tiêu.** Một màn hình "Giao bài" cho cả vòng đời một bài: soạn, giao, theo dõi, nhắc, thu, đóng, chấm, trả bài.

**Trong phạm vi**

- Màn hình Giao bài trên Console, bỏ trang và mục menu Bài nộp.
- Luồng nhận và nộp bài trên máy HS, chỉ những chỗ cần cho luồng trên chạy đúng.
- Phần giao thức mà hai điều trên cần.
- Chấm điểm, nhận xét, trả bài cho HS. *(Andy thêm, 2026-12-23)*
- Đánh dấu máy và học sinh nộp muộn, kể cả khi hai HS ngồi chung một máy. Hiện thông báo cho HS khi hết giờ. *(Andy thêm)*
- Lưu bản nháp qua lần mở Console sau. Kho bài mẫu. *(Andy thêm)*

**Ngoài phạm vi** (muốn làm thì mở đặc tả riêng)

- Tự giao cho máy vào phòng sau, tự thu bài khi hết giờ, hẹn giờ giao. Máy vào sau vẫn nhận được khi GV bấm giao tiếp (FR-023).
- Phát hiện chép bài. Xem trước nội dung bài nộp trong Console: GV mở file bằng Word, Excel như hiện nay.
- Bài về nhà nhiều ngày. Máy HS chỉ nhớ bài 24 giờ.
- Tự dọn bài làm của lớp trước trên máy HS.
- Thang điểm khác 10, tiêu chí chấm (rubric), hệ số, chấm tự động, đưa điểm thẳng lên vnEdu, gộp với Tiến bộ HS của phần thi.
- Nhóm từ ba HS trở lên trên một máy.
- Chia sẻ kho bài mẫu giữa các máy GV.
- Gửi tệp (`FilePushWindow`), Thi trắc nghiệm, Bình chọn: giữ nguyên.

**Không đổi:** thư mục `C:\QLPM\Bài nộp` (sẽ là thư mục mặc định, đổi được, khi [005](../005-thu-muc-bai-nop/spec.md) được duyệt và làm xong), lối tắt "QLPM - Bài nộp" ngoài Desktop, tên trang "Bài nộp" trong file Excel báo cáo. Đó là nơi chứa dữ liệu, không phải màn hình.

## 3. Từ dùng trong tài liệu

| Từ | Nghĩa |
| --- | --- |
| Bài | Một lần giao: tên, hướng dẫn, file kèm, hạn, lớp, các máy nhận |
| Máy nhận | Máy HS nằm trong danh sách giao của bài |
| Đã nhận | Máy HS đã xác nhận có đủ file và hiện bài cho HS |
| Tự nộp | HS bấm Nộp bài |
| GV thu | GV yêu cầu máy HS nén thư mục bài và gửi về |
| Lần nộp | Một lượt tự nộp hoặc GV thu. Một máy có thể có nhiều lần |
| Người nộp | Một hoặc hai HS đứng tên một lần nộp |
| Nộp muộn | Lần nộp cuối do HS tự nộp, máy GV nhận sau hạn |
| Bản nháp | Bài đang soạn, chưa giao |
| Bài mẫu | Nội dung bài cất lại để dùng nhiều lần, không gắn lớp hay máy |
| Trả bài | Cho HS xem điểm, nhận xét và file đã chữa của chính mình |
| Đang nhận bài / Đã đóng | Bài còn hay hết nhận bài tự nộp |

## 4. Luồng tổng thể

```mermaid
flowchart TD
    A[Bấm Giao bài ở menu] --> B[Danh sách bài và chi tiết bài mới nhất]
    B --> C[Soạn bài mới, mở bản nháp hoặc bài mẫu]
    B --> D[Chọn một bài cũ]
    C --> E{Hợp lệ và có máy nhận?}
    E -- Không --> C
    E -- Có --> F[Giao cho N máy]
    F --> G[Chi tiết bài: tiến độ từng máy]
    D --> G
    G --> H{Máy nào lỗi hoặc thiếu?}
    H -- Có --> I[Giao tiếp cho các máy đó]
    I --> G
    H -- Không --> J[HS làm bài và nộp]
    J --> G
    G --> K[Nhắc máy chưa nộp]
    K --> J
    G --> L[Thu bài]
    L --> G
    G --> M[Đóng nhận bài]
    G --> Q[Hết giờ: báo HS chưa nộp, đánh dấu nộp muộn]
    Q --> J
    M --> N[Chấm điểm, nhận xét]
    L --> N
    N --> O[Trả bài cho HS]
    O --> R[Xuất bảng điểm, cất thành bài mẫu, xóa]
```

Trên máy HS:

```mermaid
sequenceDiagram
    participant GV as Console (GV)
    participant HS as Agent (máy HS)
    participant S as Học sinh
    GV->>HS: Các file của bài
    GV->>HS: Lệnh giao bài
    HS-->>GV: Đã nhận, hoặc lỗi
    HS->>S: Cửa sổ "Bài tập mới"
    S->>HS: Làm bài, bấm Nộp bài
    HS->>GV: File bài làm và tên HS
    GV-->>HS: Mã kiểm tra, hoặc lý do từ chối
    opt GV bấm Thu bài
        GV->>HS: Lệnh thu bài
        HS->>GV: Thư mục bài đã nén, hoặc lý do không thu được
        HS->>S: Báo giáo viên đã thu bài
    end
    opt Hết giờ mà còn em chưa nộp
        GV->>HS: Thông báo hết giờ
        HS->>S: Hiện thông báo
    end
    opt GV trả bài
        GV->>HS: Kết quả của người nộp trên máy này
        HS->>S: Điểm, nhận xét, file đã chữa
        HS-->>GV: Đã hiện cho học sinh
    end
```

## 5. Luồng người dùng

### US-1. Một màn hình cho giao và nhận bài (P1)

GV mở một mục duy nhất để giao bài mới và xem bài đã giao.

**Vì sao P1:** đây là yêu cầu gốc.
**Thử riêng:** mở Console, chưa mở phòng, bấm Giao bài, xem lại bài hôm qua.

1. **Cho** Console đang mở, **khi** GV nhìn menu trái, **thì** nhóm DẠY HỌC có Giao bài và không còn Bài nộp.
2. **Cho** không có máy nào trực tuyến, **khi** GV bấm Giao bài, **thì** trang mở, xem được bài cũ, và nút giao bị khóa kèm lý do.
3. **Cho** đã có bài, **khi** GV mở trang, **thì** bài mới nhất còn nhận bài được chọn sẵn, chi tiết hiện bên phải.
4. **Cho** chưa có bài nào, **khi** GV mở trang, **thì** thấy lời hướng dẫn và nút Soạn bài mới.
5. **Cho** GV đang soạn dở, **khi** sang trang Phòng máy rồi quay lại, **thì** nội dung còn nguyên.

### US-2. Giao bài và biết máy nào đã nhận (P1)

GV soạn, chọn máy, giao, rồi thấy ngay kết quả từng máy và gửi lại được cho máy lỗi.

**Vì sao P1:** không biết máy nào nhận được thì bảng "chưa nộp" gây hiểu nhầm.
**Thử riêng:** giao cho ba máy, rút mạng một máy giữa chừng, cắm lại rồi giao tiếp.

1. **Cho** 28 máy trực tuyến và không chọn máy nào, **khi** GV mở form, **thì** phạm vi là cả phòng và nút ghi "Giao cho 28 máy".
2. **Cho** GV đang chọn 3 máy ở Phòng máy, **khi** mở form, **thì** phạm vi mặc định là "Máy đang chọn (3)".
3. **Cho** form hợp lệ, **khi** GV bấm giao, **thì** trang chuyển sang chi tiết bài đó, không về Phòng máy.
4. **Cho** một máy rớt mạng khi đang gửi, **khi** gửi xong, **thì** máy đó hiện "Lỗi giao" kèm lý do, các máy khác "Đã nhận".
5. **Cho** có máy lỗi đã trực tuyến lại, **khi** GV bấm giao tiếp, **thì** chỉ các máy chưa nhận được gửi và vẫn là bài cũ.
6. **Cho** một máy vào phòng muộn, **khi** GV bấm giao tiếp, **thì** máy đó cũng nhận và vào danh sách của bài.
7. **Cho** thiếu tên bài hoặc file quá lớn, **khi** GV bấm giao, **thì** lỗi hiện trong form và không máy nào nhận gì.

### US-3. Theo dõi và thu bài (P1)

GV nhìn một bảng để biết ai đã nộp, nộp muộn, chưa nộp, rồi thu bài các máy còn lại.

**Vì sao P1:** thay thế trang Bài nộp, không được mất chức năng nào của trang đó.
**Thử riêng:** giao cho ba máy, một máy tự nộp, một máy được thu, một máy tắt.

1. **Cho** đang mở chi tiết bài, **khi** một HS nộp, **thì** dòng của máy đó và số liệu tự cập nhật.
2. **Cho** hạn đã qua, **khi** HS nộp, **thì** dòng hiện "Nộp muộn" kèm giờ nộp và số phút muộn.
3. **Cho** 5 máy trực tuyến đã nhận mà chưa nộp, **khi** GV bấm Thu bài và xác nhận, **thì** 5 dòng hiện "Đang thu", rồi từng dòng thành "GV thu" hoặc "Lỗi thu".
4. **Cho** GV chọn một máy đã nộp, **khi** bấm Thu bài, **thì** máy đó được thu thêm một lần, lần nộp cũ còn nguyên.
5. **Cho** một máy có 3 lần nộp, **khi** GV mở "Các lần nộp", **thì** thấy đủ 3 lần với giờ, kiểu, file, mã kiểm tra và mở được từng thư mục.
6. **Cho** còn 4 máy trực tuyến chưa nộp, **khi** GV bấm Nhắc, **thì** 4 máy đó hiện tin nhắn nhắc nộp bài.

### US-4. Đóng, mở lại, gia hạn, nhân bản, xóa (P2)

1. **Cho** bài đang nhận, **khi** GV đóng nhận bài, **thì** HS tự nộp sau đó bị từ chối với câu "giáo viên không còn nhận bài này".
2. **Cho** bài đã đóng, **khi** GV thu bài, **thì** vẫn thu được.
3. **Cho** bài bật "Tự đóng khi hết hạn", **khi** qua hạn, **thì** bài thành Đã đóng, kể cả khi Console bị tắt lúc đó.
4. **Cho** bài sắp hết hạn, **khi** GV gia hạn 10 phút, **thì** bài nộp trong 10 phút thêm không bị tính là muộn.
5. **Cho** GV dạy lớp sau cùng bài đó, **khi** bấm Nhân bản, **thì** form có sẵn tên, hướng dẫn, file kèm. Giao xong là một bài mới.
6. **Cho** GV xóa bài, **khi** xác nhận, **thì** bài biến khỏi danh sách, thư mục bài nộp trên đĩa còn nguyên.

### US-5. Máy học sinh không lẫn bài, không nuốt lỗi (P2)

**Vì sao cần:** hai lớp nhận bài trùng tên trên cùng một máy hiện dùng chung một thư mục. HS lớp sau thấy bài lớp trước, và Thu bài gom cả bài của lớp trước.

1. **Cho** lớp 10A1 đã làm "Bài 3" trên PC01, **khi** lớp 10A2 nhận bài khác cũng tên "Bài 3", **thì** hai bài nằm ở hai thư mục và Thu bài chỉ lấy đúng thư mục.
2. **Cho** thư mục bài nặng hơn giới hạn, **khi** GV thu, **thì** GV thấy "Lỗi thu" kèm lý do trên bảng.
3. **Cho** HS chưa sửa gì, **khi** GV thu, **thì** dòng ghi rõ chưa có file nào mới hoặc bị sửa.
4. **Cho** HS đã nộp, **khi** Agent khởi động lại, **thì** cửa sổ HS vẫn ghi đã nộp kèm mã kiểm tra.
5. **Cho** GV đóng hoặc gia hạn, **khi** máy HS đang kết nối, **thì** cửa sổ HS hiện trạng thái và hạn mới.
6. **Cho** cửa sổ Nộp bài đang mở ở bài A, **khi** HS bấm Nộp bài ở bài B, **thì** cửa sổ chuyển sang bài B.

### US-6. Theo dõi theo học sinh (P3)

GV chọn lớp có danh sách thì bảng liệt kê theo tên HS, không theo máy.

**Vì sao P3:** cần cài lại máy HS và HS phải chọn tên. Các luồng trên chạy được khi chưa có phần này.

1. **Cho** bài gắn lớp 10A1 có 40 HS, **khi** GV mở chi tiết, **thì** bảng có 40 dòng, HS chưa nộp ghi "Chưa nộp".
2. **Cho** HS mở bài lần đầu, **khi** cửa sổ bài mới hiện, **thì** HS chọn tên mình trong danh sách lớp. Các lần nộp và thu sau dùng tên đó.
3. **Cho** HS không có trong danh sách, **khi** HS tự gõ tên, **thì** bài nằm ở nhóm "Ngoài danh sách".
4. **Cho** GV thu bài của máy chưa chọn tên, **khi** bài về, **thì** bài nằm ở nhóm "Chưa rõ học sinh" và GV gán được cho một HS.
5. **Cho** lớp chưa có danh sách, **khi** GV giao, **thì** bảng theo máy như US-3.

### US-7. Nộp muộn, hết giờ, hai học sinh một máy (P1 phần theo máy, P2 phần theo học sinh)

GV biết máy nào và em nào nộp muộn, kể cả khi hai em ngồi chung. HS biết đã hết giờ.

**Thử riêng:** giao bài hạn 2 phút cho hai máy, một máy nộp đúng giờ, một máy nộp sau hạn với hai tên.

1. **Cho** hạn 08:45, **khi** PC02 nộp lúc 08:52, **thì** dòng PC02 hiện "Nộp muộn 7 phút".
2. **Cho** hạn đã tới và PC03 chưa nộp, **khi** đồng hồ máy GV qua hạn, **thì** máy PC03 hiện thông báo hết giờ, còn máy đã nộp thì không.
3. **Cho** bài bật tự đóng, **khi** hết giờ, **thì** thông báo nói bài sắp đóng và em nào chưa nộp được thì báo giáo viên.
4. **Cho** An và Bình ngồi chung PC05, **khi** nộp một bài đứng tên cả hai lúc đã quá hạn, **thì** cả An và Bình đều hiện "Nộp muộn".
5. **Cho** An và Bình ngồi chung PC05 nhưng làm hai bài riêng, **khi** An nộp đúng giờ và Bình nộp sau hạn, **thì** An "Đã nộp", Bình "Nộp muộn".
6. **Cho** An nộp mà chỉ ghi tên mình, **khi** GV xem, **thì** Bình vẫn "Chưa nộp".
7. **Cho** GV gia hạn sau khi đã báo hết giờ, **khi** hạn mới tới, **thì** HS chưa nộp được báo lại một lần.

### US-8. Chấm và trả bài (P2)

GV chấm từng em ngay trên bảng bài nộp, rồi trả điểm, nhận xét và file đã chữa.

**Thử riêng:** chấm ba bài, trả hai bài trong buổi, trả bài còn lại ở buổi sau trên máy khác.

1. **Cho** An đã nộp, **khi** GV chọn An, mở file, nhập 8,5 và nhận xét, **thì** dòng An hiện 8,5 và "Đã chấm", HS chưa thấy gì.
2. **Cho** An và Bình nộp chung, **khi** GV nhập điểm cho An, **thì** Bình nhận cùng điểm và nhận xét. GV tách riêng được.
3. **Cho** An nộp lại sau khi đã chấm, **khi** GV xem, **thì** dòng An ghi "Có bài mới sau khi chấm", điểm cũ còn nguyên.
4. **Cho** đang trong buổi học, **khi** GV bấm Trả bài, **thì** kết quả hiện trên máy em đó vừa nộp.
5. **Cho** buổi học sau, An ngồi máy khác, **khi** GV mở nhận bài và An chọn tên mình, **thì** máy đó hiện kết quả của An, không hiện của em khác.
6. **Cho** An nộp đã quá 60 phút hoặc máy đó đã nhận bài của lớp khác, **khi** GV bấm Trả bài, **thì** kết quả không tự gửi về máy đó, và GV được gợi ý mở nhận theo tên.
7. **Cho** GV sửa điểm sau khi trả, **khi** xem bảng, **thì** dòng ghi "Đã sửa, chưa trả lại".
8. **Cho** GV cần nộp điểm, **khi** bấm Xuất bảng điểm, **thì** có file Excel đủ cả em chưa nộp.

### US-9. Bản nháp và kho bài mẫu (P2)

**Thử riêng:** chỉ cần Console, không cần máy HS.

1. **Cho** GV đang soạn dở, **khi** Console bị tắt đột ngột rồi mở lại, **thì** bản nháp còn, thiếu nhiều nhất 3 giây gõ cuối.
2. **Cho** có ba bản nháp, **khi** mở một bản và giao, **thì** bản đó thành bài đã giao, hai bản kia còn nguyên.
3. **Cho** file kèm của bản nháp nằm ở USB đã rút, **khi** mở bản nháp, **thì** file đó ghi "không tìm thấy" và nút giao bị khóa tới khi bỏ hoặc chọn lại.
4. **Cho** một bài đã giao, **khi** GV cất thành bài mẫu, **thì** kho có tên, hướng dẫn, file kèm, và không có tên HS, máy hay bài nộp.
5. **Cho** năm sau dạy lại, **khi** GV chọn bài mẫu, **thì** form mở với đủ nội dung. Sửa trong form không đổi bài mẫu.

## 6. Yêu cầu chức năng

Cột Đợt: A và E chỉ cập nhật Console. B, C, D cần cài lại máy HS (xem `plan.md`).

### Màn hình

| Mã | Yêu cầu | Đợt |
| --- | --- | --- |
| FR-001 | Menu trái PHẢI có đúng một mục "Giao bài" cho cả giao và nhận bài. Mục, trang và mã nguồn của "Bài nộp" PHẢI bị bỏ. | A |
| FR-002 | Mục Giao bài PHẢI luôn bấm được, kể cả khi chưa mở phòng, không có máy trực tuyến hoặc đang giao dở. | A |
| FR-003 | Trang PHẢI có danh sách bài bên trái. Bên phải là chi tiết bài đang chọn hoặc form soạn bài. | A |
| FR-004 | Mỗi dòng danh sách PHẢI có tên bài, lớp, giờ giao, hạn, số đã nộp trên tổng máy nhận, trạng thái. Bài mới giao đứng trước. | A |
| FR-005 | Danh sách PHẢI lọc được theo chữ (tên bài, lớp), trạng thái (Tất cả, Đang nhận bài, Đã đóng) và phòng (Phòng này, Mọi phòng). Mặc định: Tất cả, Phòng này. Chưa mở phòng thì mặc định Mọi phòng. | A |
| FR-006 | Lần đầu mở trang, hệ thống PHẢI chọn bài mới nhất đang nhận bài. Không có thì chọn bài mới nhất. Chưa có bài nào thì hiện màn hình trống kèm nút Soạn bài mới. | A |
| FR-007 | Chuyển sang trang khác rồi quay lại KHÔNG ĐƯỢC làm mất nội dung đang soạn, bài đang chọn và bộ lọc. | A |
| FR-008 | Khi GV bấm Hủy mà form đã có nội dung, hệ thống PHẢI hỏi lại. | A |

### Soạn và giao

| Mã | Yêu cầu | Đợt |
| --- | --- | --- |
| FR-010 | Form PHẢI có: tên bài, lớp, hướng dẫn, file kèm, hạn nộp, dung lượng nộp tối đa, phạm vi máy. Giới hạn ở mục 7. | A |
| FR-011 | Tên bài PHẢI điền sẵn bằng ô Mã bài ở Phòng máy, trống thì "Bài dd/MM HHhmm". Lớp PHẢI điền sẵn bằng ô Lớp ở Phòng máy. Đổi trong form không đổi hai ô đó. | A |
| FR-012 | Ô Lớp PHẢI cho chọn lớp trong Quản lý lớp học, gõ tên khác, hoặc để trống. | A |
| FR-013 | Hạn nộp PHẢI có ba cách: không hạn, sau N phút, đến giờ HH:mm trong ngày (phải sau giờ hiện tại). | A |
| FR-014 | Khi có hạn, form PHẢI có tùy chọn "Tự đóng nhận bài khi hết hạn", mặc định tắt. | A |
| FR-015 | Phạm vi PHẢI gồm "Cả phòng" và "Máy đang chọn". Mở form khi đang chọn máy trực tuyến thì mặc định là máy đang chọn. | A |
| FR-016 | Nút giao PHẢI ghi số máy sẽ nhận, cập nhật theo máy trực tuyến. Danh sách máy PHẢI chốt lúc bấm nút, không phải lúc mở form. | A |
| FR-017 | Nút giao PHẢI bị khóa kèm lý do bằng chữ khi: chưa mở phòng, không có máy nhận, hoặc đang giao một bài khác. | A |
| FR-018 | Lỗi nhập liệu PHẢI hiện trong form, giữ nguyên nội dung, và không gửi gì tới máy HS. | A |
| FR-019 | Khi giao, hệ thống PHẢI chép file kèm vào kho riêng trên máy GV trước, rồi gửi từ bản chép. GV sửa hay xóa file gốc sau đó không ảnh hưởng việc giao. | A |
| FR-020 | Bài PHẢI được lưu trước khi gửi byte đầu tiên, và trang PHẢI chuyển ngay sang chi tiết bài. | A |
| FR-021 | Hệ thống PHẢI gửi tối đa 5 máy cùng lúc và hiện trạng thái từng máy. | A |
| FR-022 | Kết quả nhận bài của từng máy PHẢI được lưu, mở lại Console vẫn còn. | A |
| FR-023 | GV PHẢI giao tiếp được cho máy trực tuyến chưa nhận: máy lỗi, máy chưa gửi, và máy trong phòng chưa có trong bài. Việc này KHÔNG ĐƯỢC tạo bài mới hay gửi lại máy đã nhận. | A |
| FR-024 | Khi giao tiếp có máy chưa thuộc bài, hộp xác nhận PHẢI liệt kê các máy đó và cho bỏ qua chúng. | A |
| FR-025 | Bài đã đóng thì nút giao tiếp PHẢI bị khóa kèm lý do "Mở lại nhận bài để giao tiếp". | A |
| FR-026 | Nhân bản PHẢI mở form với tên, hướng dẫn, file kèm, dung lượng của bài cũ. Hạn để trống, lớp lấy theo FR-011. | A |

### Theo dõi

| Mã | Yêu cầu | Đợt |
| --- | --- | --- |
| FR-030 | Bảng PHẢI có mọi máy nhận và mọi máy đã nộp, với cột: Máy, Học sinh, Trạng thái, Lúc, File, Mã kiểm tra. | A |
| FR-031 | Trạng thái PHẢI theo bảng ưu tiên ở `data-model.md` mục 4, tính tại một nơi duy nhất, dùng chung cho màn hình và báo cáo Excel. | A |
| FR-032 | Dòng PHẢI cập nhật trong 2 giây sau khi có bài nộp hoặc kết quả giao, và giữ nguyên dòng đang chọn, vị trí cuộn. | A |
| FR-033 | Chi tiết PHẢI có dải số liệu: Đã nhận, Đã nộp, Nộp muộn, Chưa nộp, Có lỗi. Bấm một số thì bảng lọc theo nhóm đó. | A |
| FR-034 | GV PHẢI xem được mọi lần nộp của một máy và mở thư mục từng lần. Nhấp đúp một dòng mở thư mục lần mới nhất. | A |
| FR-035 | GV PHẢI mở được thư mục bài nộp của cả bài. | A |
| FR-036 | Trạng thái trực tuyến và các thao tác tới máy PHẢI chỉ áp dụng khi phòng đang mở là phòng của bài. Bài cũ không ghi phòng thì coi như thuộc phòng đang mở. | A |
| FR-037 | Trạng thái Nộp muộn PHẢI ghi số phút muộn so với hạn hiện hành, làm tròn lên. Từ 60 phút ghi giờ và phút, từ 24 giờ ghi số ngày. | A |
| FR-038 | Quá hạn mà chưa nộp thì trạng thái PHẢI là "Chưa nộp, quá hạn", để phân biệt với bài còn giờ. | A |

### Thu và nhắc

| Mã | Yêu cầu | Đợt |
| --- | --- | --- |
| FR-040 | Không chọn dòng nào thì Thu bài PHẢI nhắm tới mọi máy trực tuyến đã nhận bài và chưa nộp. Có chọn dòng thì nhắm tới các máy đang chọn, kể cả máy đã nộp. Từ đợt C, máy có em đã chọn tên mà chưa đứng tên lần nộp nào cũng tính là chưa nộp. | A, C |
| FR-041 | Trước khi thu, hệ thống PHẢI hỏi lại, ghi số máy và số máy bị bỏ qua vì không trực tuyến. | A |
| FR-042 | Máy đang thu PHẢI hiện "Đang thu". Sau 5 phút không có kết quả thì hiện "Lỗi thu: quá giờ". | A |
| FR-043 | Lỗi từ lệnh thu PHẢI hiện trên dòng của máy đó. | A |
| FR-044 | Thu thêm KHÔNG ĐƯỢC ghi đè hay xóa lần nộp trước. | A |
| FR-045 | Nhắc nộp bài PHẢI gửi tin nhắn tới các máy trực tuyến đã nhận mà chưa nộp. GV sửa được nội dung trước khi gửi. | A |
| FR-046 | Khi tới hạn, Console PHẢI gửi thông báo hết giờ trong 5 giây tới các máy trực tuyến đã nhận mà chưa nộp. Từ đợt C gồm cả máy còn em chưa nộp. | A |
| FR-047 | Mỗi hạn chỉ báo một lần cho mỗi bài. Đặt lại hạn thì hạn mới được báo. Console mở lại sau hạn quá 2 phút thì KHÔNG báo bù. | A |
| FR-048 | Nội dung thông báo PHẢI nói rõ em còn nộp được (bị tính nộp muộn) hay bài sẽ đóng sau 30 giây. | A |

### Đóng, gia hạn, xóa

| Mã | Yêu cầu | Đợt |
| --- | --- | --- |
| FR-050 | GV PHẢI đóng và mở lại nhận bài được. Mở lại thì tắt "Tự đóng khi hết hạn" của bài đó. | A |
| FR-051 | Bài đã đóng PHẢI từ chối bài tự nộp. Máy HS PHẢI hiện "giáo viên không còn nhận bài này", kể cả Agent bản cũ. | A |
| FR-052 | Bài đã đóng PHẢI vẫn nhận bài GV thu, nếu GV đã yêu cầu thu máy đó trong 10 phút gần nhất. | A |
| FR-053 | Bài bật tự đóng PHẢI đóng sau hạn 30 giây, tính theo giờ máy GV, không phụ thuộc Console có đang mở lúc đó. 30 giây là để bài nộp sát giờ kịp truyền xong. | A |
| FR-054 | GV PHẢI đặt lại được hạn của bài đang nhận. Nộp muộn PHẢI tính lại theo hạn mới. | A |
| FR-055 | Xóa bài PHẢI hỏi lại và nói rõ thư mục bài nộp không bị xóa. Bản ghi chuyển vào nơi lưu bài đã xóa. Bản chép file kèm bị xóa. | A |
| FR-056 | Không xóa được bài khi đang giao hoặc đang thu bài đó. | A |

### Dữ liệu và an toàn

| Mã | Yêu cầu | Đợt |
| --- | --- | --- |
| FR-060 | Bài đã lưu từ bản 0.2.0 PHẢI mở được, đủ bài nộp. Máy chưa nộp của bài đó hiện "Chưa nộp", không đoán là đã nhận. | A |
| FR-061 | Nhiều máy nộp cùng lúc khi GV đang xem bảng KHÔNG ĐƯỢC gây lỗi hay sai số liệu. | A |
| FR-062 | Lưu bài nộp lỗi giữa chừng (đầy đĩa) PHẢI xóa phần dở dang, trả lỗi cho máy HS, và không ghi là đã nộp. | A |
| FR-063 | Giao, giao tiếp, thu, nhắc, đóng, mở lại, gia hạn, xóa PHẢI ghi vào nhật ký hoạt động. | A |

### Máy học sinh

| Mã | Yêu cầu | Đợt |
| --- | --- | --- |
| FR-070 | Mỗi bài PHẢI có thư mục riêng trên máy HS, không trùng dù tên bài giống nhau. | B |
| FR-071 | Máy HS PHẢI kiểm đủ mọi file rồi mới chép vào thư mục bài. Nhận lại đúng bài cũ thì không nhân đôi file còn nguyên và không ghi đè file HS đã sửa. | B |
| FR-072 | Thu bài lỗi trên máy HS PHẢI báo về GV kèm lý do. | B |
| FR-073 | Bài GV thu PHẢI kèm số file không đọc được và số file mới hoặc bị sửa so với file GV giao. | B |
| FR-074 | Trạng thái đã nộp và mã kiểm tra trên máy HS PHẢI còn sau khi Agent khởi động lại. | B |
| FR-075 | Đóng, mở lại, gia hạn PHẢI được gửi tới máy HS đang kết nối. Máy không kết nối lúc đó thì được gửi khi vào lại phòng. Việc nhận bài luôn do máy GV quyết. | B |
| FR-076 | Bấm Nộp bài ở bài nào thì cửa sổ Nộp bài PHẢI chuyển sang bài đó, kể cả khi đang mở. | B |
| FR-077 | Console mới PHẢI làm việc được với Agent 0.2.0 và ngược lại, theo bảng tương thích ở `contracts/giao-thuc.md`. | B |

### Theo học sinh

| Mã | Yêu cầu | Đợt |
| --- | --- | --- |
| FR-080 | Giao bài cho lớp có danh sách thì hệ thống PHẢI chụp lại danh sách lúc đó vào bài. Sửa lớp sau này không đổi bài đã giao. | C |
| FR-081 | Máy HS PHẢI cho chọn tên từ danh sách ở cửa sổ bài mới và cửa sổ Nộp bài, nhớ tên theo từng bài, và cho tự gõ tên nếu không có trong danh sách. | C |
| FR-082 | Bảng PHẢI có hai cách xem: Theo học sinh (mặc định khi bài có danh sách) và Theo máy. | C |
| FR-083 | HS có nhiều lần nộp ở nhiều máy PHẢI gộp về một dòng, lấy lần mới nhất. | C |
| FR-084 | Bài nộp không khớp danh sách PHẢI hiện ở nhóm "Ngoài danh sách" hoặc "Chưa rõ học sinh", không bị giấu. | C |
| FR-085 | GV PHẢI gán được một lần nộp cho HS khác. Việc này ghi vào nhật ký và không đổi tên thư mục đã lưu. | C |
| FR-086 | HS trùng họ tên trong lớp PHẢI phân biệt được bằng số thứ tự. Máy HS KHÔNG ĐƯỢC nhận mã học sinh hay ngày sinh. | C |
| FR-087 | Báo cáo Excel PHẢI có cả HS chưa nộp khi bài có danh sách. | C |
| FR-088 | Khi nộp và khi chọn tên, HS PHẢI ghi được một hoặc hai người nộp. Người thứ hai là tùy chọn. KHÔNG ĐƯỢC trùng một người hai lần. | C |
| FR-089 | Mỗi người nộp của một lần nộp PHẢI nhận cùng trạng thái, số phút muộn, file và mã kiểm tra của lần nộp đó. | C |
| FR-090 | Hai HS chung máy nộp hai bài riêng thì mỗi em PHẢI có trạng thái riêng. Em không đứng tên lần nộp nào PHẢI hiện "Chưa nộp". | C |
| FR-091 | Bảng theo máy PHẢI hiện đủ tên các em đã chọn tên hoặc đã nộp ở máy đó, và ghi rõ em nào nộp muộn. | C |
| FR-092 | Bài GV thu PHẢI đứng tên các em đã chọn tên trên máy đó mà chưa nộp. Nếu các em đó đều đã nộp thì đứng tên tất cả. | C |

### Chấm và trả bài

| Mã | Yêu cầu | Đợt |
| --- | --- | --- |
| FR-100 | GV PHẢI chấm được từng HS khi bài có danh sách, từng máy khi bài không có danh sách. Chấm được cả em chưa nộp. | D |
| FR-101 | Điểm PHẢI từ 0 đến 10, tối đa hai chữ số lẻ, nhận cả dấu phẩy và dấu chấm. Được để trống điểm nếu có nhận xét hoặc file chữa. | D |
| FR-102 | Hai em nộp chung thì mặc định PHẢI nhận cùng điểm, nhận xét và file chữa. GV PHẢI tách riêng được từng em. | D |
| FR-103 | Điểm và nhận xét PHẢI tự lưu khi rời ô, khi sang em khác và khi rời trang. | D |
| FR-104 | Kết quả chấm PHẢI gắn với lần nộp được chấm. Có lần nộp mới hơn thì PHẢI báo "Có bài mới sau khi chấm" và giữ điểm cũ. | D |
| FR-105 | Mỗi dòng PHẢI có trạng thái chấm: Chưa chấm, Đã chấm, Đã trả, Đã sửa chưa trả lại, Lỗi trả. Lọc được theo trạng thái này. | D |
| FR-106 | GV PHẢI đính kèm được file đã chữa: tối đa 5 file, tổng 50 MB, chép vào kho riêng lúc chọn. | D |
| FR-107 | HS KHÔNG ĐƯỢC thấy điểm, nhận xét, file chữa trước khi GV bấm trả bài. | D |
| FR-108 | Trước khi trả, hệ thống PHẢI hỏi lại và ghi: số em sẽ nhận ngay, số em chưa nhận được và lý do, số em chưa chấm. | D |
| FR-109 | Một máy HS chỉ được nhận kết quả của các em nhận bài trên máy đó. Hai em nộp chung mà cùng kết quả thì hiện chung, khác kết quả thì mỗi em một phần có tên. | D |
| FR-110 | Trả ngay về máy em đó nộp gần nhất chỉ được phép khi: lần nộp đó trong 60 phút gần nhất, máy trực tuyến, đúng phòng, và máy chưa nhận bài của lớp khác kể từ lần nộp. Máy HS PHẢI hiện tên người nhận trước, bấm Xem mới thấy điểm. | D |
| FR-111 | Buổi khác hoặc máy khác, GV PHẢI mở được nhận bài theo tên: máy trong phòng hiện danh sách các em đã được chấm, HS chọn tên thì chỉ máy đó hiện kết quả của em đó. Chỉ dùng cho bài có danh sách. | D |
| FR-112 | Khi nhận theo tên, mỗi em chỉ nhận trên một máy tại một thời điểm. GV PHẢI thấy em nào nhận ở máy nào và gỡ được lượt chọn nhầm. Một máy nhận được cho hai em. | D |
| FR-113 | Điểm và nhận xét KHÔNG ĐƯỢC ghi xuống đĩa máy HS. File chữa chỉ được lưu khi HS bấm lưu. Đóng cửa sổ thì bản tạm bị xóa. | D |
| FR-114 | Kết quả trả từng em PHẢI được lưu trên máy GV. Trả lỗi thì hiện lý do và trả lại được. | D |
| FR-115 | GV PHẢI xuất được bảng điểm Excel của một bài: STT, họ tên, máy, trạng thái nộp, số phút muộn, điểm, nhận xét. Báo cáo Excel chung có thêm cột Điểm và Nhận xét. | D |
| FR-116 | Chấm, sửa điểm, trả bài PHẢI ghi nhật ký: bài, em, điểm cũ, điểm mới. Không ghi nội dung nhận xét. | D |
| FR-117 | Xóa bài đã chấm PHẢI cảnh báo số em đã chấm. Điểm đi theo bản ghi bài đã xóa. | D |
| FR-118 | Máy HS chưa có bản mới thì KHÔNG ĐƯỢC gửi kết quả tới. Hộp hỏi ở FR-108 ghi lý do "máy cần cài bản mới". | D |

### Bản nháp và kho bài mẫu

| Mã | Yêu cầu | Đợt |
| --- | --- | --- |
| FR-120 | Form có nội dung PHẢI tự lưu thành bản nháp trong 3 giây sau thay đổi cuối. Form chưa ai sửa gì thì không tạo bản nháp. | E |
| FR-121 | GV PHẢI có nhiều bản nháp cùng lúc, xem ở bộ lọc "Bản nháp" trong danh sách bài, mở và xóa được từng bản. | E |
| FR-122 | Mở bản nháp PHẢI đủ mọi ô của form, trừ phạm vi máy, vốn tính lại theo máy trực tuyến. Hạn dạng "đến giờ" đã qua thì để trống và báo. | E |
| FR-123 | Bản nháp lưu đường dẫn file kèm, không chép file. File không còn thì PHẢI ghi rõ và khóa nút giao. | E |
| FR-124 | Giao thành công thì bản nháp đó PHẢI bị xóa. Tạo bài lỗi thì bản nháp còn nguyên. | E |
| FR-125 | Từ đợt E, Hủy form PHẢI hỏi: giữ bản nháp hay bỏ. Mặc định là giữ. Thay cho câu hỏi của FR-008. | E |
| FR-130 | GV PHẢI cất được bài mẫu từ form đang soạn và từ bài đã giao. | E |
| FR-131 | Bài mẫu PHẢI có: tên, hướng dẫn, file kèm (bản chép), dung lượng nộp, số phút làm bài nếu có, khối và môn (tùy chọn). KHÔNG ĐƯỢC có lớp, máy, HS, bài nộp, điểm. | E |
| FR-132 | Kho PHẢI tìm được theo tên, lọc theo khối và môn, và ghi dung lượng từng bài. | E |
| FR-133 | Dùng bài mẫu PHẢI mở form có sẵn nội dung. Sửa trong form không đổi bài mẫu. | E |
| FR-134 | GV PHẢI sửa và xóa được bài mẫu. Xóa thì chuyển vào thư mục "Đã xóa" và lấy lại được. | E |
| FR-135 | Tên bài mẫu trùng thì PHẢI hỏi: thay bản cũ, hoặc cất thành bản riêng. Thay thì bản cũ vào "Đã xóa". | E |
| FR-136 | Bài mẫu hỏng hoặc thiếu file PHẢI bị đánh dấu, không làm hỏng cả kho. | E |

## 7. Giới hạn

| Mục | Giá trị | Nguồn |
| --- | --- | --- |
| Tên bài | 1 đến 100 ký tự | đang có |
| Hướng dẫn | tối đa 4000 ký tự | đang có |
| File kèm | tối đa 20 file, tổng 500 MB | đang có |
| File một lần nộp | tối đa 20 file | đang có |
| Dung lượng nộp | 1 đến 200 MB, mặc định 50 | đang có |
| Hạn sau N phút | 1 đến 1440 | đang có |
| Máy HS nhớ bài đã nhận | 24 giờ | đang có |
| Danh sách lớp | tối đa 200 HS | đang có |
| Gửi song song | 5 máy | đang có |
| Tên lớp | tối đa 40 ký tự | mới, theo Quản lý lớp học |
| Người nộp một lần | 1 đến 2 HS | mới, theo yêu cầu của Andy |
| Điểm | 0 đến 10, hai chữ số lẻ | mới |
| Nhận xét | tối đa 2000 ký tự | mới |
| Trả thẳng về máy | trong 60 phút sau lần nộp | mới |
| File đã chữa | tối đa 5 file, tổng 50 MB mỗi em | mới |
| Bản nháp | tối đa 100 bản | mới |
| Bài mẫu | tối đa 1000 bài, file kèm như bài thường | mới |

## 8. Trường hợp biên

| Tình huống | Hệ thống phải làm |
| --- | --- |
| Tắt Console khi đang giao | Mở lại thấy máy chưa xong là "Chờ giao" hoặc "Lỗi giao". GV bấm giao tiếp. Không tự gửi lại. |
| Đổi phòng hoặc dừng phòng khi đang giao | Máy chưa xong thành "Lỗi giao: mất kết nối". Trang vẫn mở. |
| Hai phòng cùng có PC01 | Bài của phòng khác không hiện trực tuyến và không thu được từ PC01 của phòng này (FR-036). |
| Máy đổi tên sau khi nhận bài | Bài nộp về tên mới, thêm một dòng mới. Dòng tên cũ vẫn "Chưa nộp". |
| HS nộp rồi mất mạng trước khi có mã | Máy HS báo chưa nộp được. HS nộp lại thành lần mới. GV có thể thấy hai lần. |
| Nộp đúng lúc GV bấm Đóng | Xét theo lúc máy GV nhận xong file. |
| Đồng hồ máy HS sai | Trễ hay không tính theo giờ máy GV. Lệch quá 5 phút thì lệnh giao bị từ chối và hiện lý do lệch giờ. |
| Đĩa máy GV đầy khi giao | Form báo lỗi, không tạo bài. |
| File bản chép bị xóa tay | Giao tiếp báo lỗi, khuyên Nhân bản rồi chọn lại file. |
| Thư mục bài nộp bị xóa tay | Dòng vẫn ghi đã nộp. Mở thư mục thì báo không còn. |
| HS xóa thư mục bài rồi GV thu | Lỗi thu: không còn thư mục bài. |
| Thư mục bài rỗng khi thu | Lỗi thu: chưa có file nào. Không tạo lần nộp rỗng. |
| Máy chưa được duyệt | Không nằm trong số máy nhận. |
| Hai em chung máy, một em nộp rồi về | Em kia "Chưa nộp". Máy vẫn được nhắc, được báo hết giờ và thu được. |
| Em nộp đúng giờ rồi nộp lại sau hạn | Tính theo lần cuối: "Nộp muộn". Các lần nộp vẫn cho thấy lần đúng giờ. |
| Bình nộp chung với An, rồi tự nộp riêng | Bình theo lần riêng, An theo lần chung. |
| GV thu sau hạn | "GV thu", không tính nộp muộn, vì không biết em làm xong lúc nào. |
| HS đang mở cửa sổ khác khi hết giờ | Cửa sổ thông báo nằm trên cùng, như tin nhắn GV hiện nay. |
| Máy HS tắt lúc hết giờ | Không nhận thông báo. Không gửi bù khi máy bật lại. |
| Em nghỉ học được GV chấm 0 | Được. Trạng thái nộp vẫn "Chưa nộp". |
| Trả bài khi máy HS đang trong ca thi | Không gửi tới máy đang thi. Ghi lý do "đang thi". |
| HS chọn nhầm tên khi nhận bài | GV gỡ lượt chọn, cửa sổ trên máy đó đóng lại. Nội dung đã lỡ xem thì không rút lại được. |
| HS đang gửi bài dở đúng lúc hết hạn | Vẫn có thể thấy thông báo hết giờ. Bài tới sau hạn thì tính nộp muộn, kể cả muộn vài giây. |
| Đĩa đầy khi lưu nháp hoặc điểm | Hiện lỗi ngay trên form hoặc ô chấm, giữ nội dung trên màn hình, thử lại ở lần sửa sau. |

## 9. Tiêu chí thành công

| Mã | Tiêu chí | Cách đo |
| --- | --- | --- |
| SC-001 | Từ Phòng máy, giao một bài có một file kèm trong tối đa 4 lần bấm, không tính gõ chữ và hộp chọn file. | Đếm khi chạy `quickstart.md` K1 |
| SC-002 | Sau khi giao, GV biết máy nào chưa nhận mà không phải mở trang khác. | `quickstart.md` K2 |
| SC-003 | 40 máy nộp cùng lúc, mỗi máy 3 file: đủ 40 bài, không lỗi giao diện. | Test tải trong `tasks.md` T013, thử thật ở K8 |
| SC-004 | Mọi lần thu bài kết thúc bằng một trạng thái rõ ràng trên bảng trong tối đa 5 phút. | `quickstart.md` K4 |
| SC-005 | Mọi việc làm được ở trang Bài nộp cũ vẫn làm được ở trang mới. | Bảng đối chiếu ở `research.md` mục 2 |
| SC-006 | Hai lớp nhận bài trùng tên trên một máy: bài thu của lớp sau không có file của lớp trước. | Test đầu-cuối ở đợt B |

| SC-007 | GV nhìn bảng biết đúng em nào, máy nào nộp muộn và muộn bao lâu, kể cả máy có hai em. | `quickstart.md` K13 |
| SC-008 | Máy HS chưa nộp hiện thông báo trong 5 giây sau hạn. | `quickstart.md` K13 |
| SC-009 | Chấm một em (chọn, nhập điểm, sang em kế) làm được chỉ bằng bàn phím. | `quickstart.md` K14 |
| SC-010 | Trong mọi kịch bản trả bài, không máy nào hiện kết quả của em không nhận bài ở máy đó. | Test đợt D, K14, K15 |
| SC-011 | Tắt ngang Console khi đang soạn: mất tối đa 3 giây gõ cuối. | `quickstart.md` K16 |

SC-001 đến SC-004 là mục tiêu đặt ra, chưa có số đo của bản hiện tại để so.

## 10. Giả định

- G1. Mỗi máy có một hoặc hai HS tại một thời điểm (Andy, 2026-12-23).
- G2. Một GV dùng một Console. Không có hai Console cùng giữ một bài.
- G3. HS chọn nhầm tên là lỗi của HS, không cần chặn (Andy chốt ngày 2026-12-21 cho phần thi, áp dụng lại ở đây).
- G4. GV chấp nhận bài nộp muộn có đánh dấu, trừ khi bật tự đóng (khớp với yêu cầu đánh dấu nộp muộn của Andy).
- G5. Máy GV có đủ đĩa cho bản chép file kèm, tối đa 500 MB mỗi bài.
- G6. Thang điểm 10, giống phần thi.
- G7. Hai em nộp chung thì thường cùng điểm. Tách riêng là ngoại lệ.
- G8. Chọn tên không phải đăng nhập. Một em có thể cố ý chọn tên bạn để xem điểm. Phần mềm giảm rủi ro bằng cách mỗi tên một máy và GV thấy ai ở máy nào, không chặn được hẳn.
- G9. Trong 60 phút sau khi nộp, lớp đó thường còn ngồi ở máy. Con số này là ước đoán, chưa đo ở trường. Đổi tiết mà lớp sau chưa nhận bài nào thì vẫn có thể gửi nhầm chỗ, nên hộp xác nhận hỏi lại và máy HS hiện tên trước, điểm sau.
- G10. Thông báo hết giờ chỉ gửi khi Console đang mở và máy HS đang kết nối.

G2, G5, G6, G7, G9 chưa được Andy xác nhận riêng.

## 11. Làm rõ

| Ngày | Câu hỏi | Trả lời |
| --- | --- | --- |
| 2026-12-23 | Theo dõi theo học sinh hay chỉ theo máy? | Andy chọn **theo học sinh, làm sau**: US-6, FR-080 đến FR-087 nằm ở đợt C, làm sau khi gom màn hình. |
| 2026-12-23 | Phạm vi ở mục 2? | Andy: đưa vào chấm điểm, nhận xét, trả bài; đánh dấu máy và học sinh nộp muộn (một máy có thể có hai HS), báo HS khi hết giờ; bản nháp và kho bài mẫu. Phần còn lại đồng ý. |
| 2026-12-23 | Tự giao cho máy vào sau, tự thu khi hết giờ, hẹn giờ giao? | Hiểu theo lời Andy "sửa lại như sau": ba việc này được thay bằng đánh dấu nộp muộn và thông báo, nên vẫn ngoài phạm vi. |
| 2026-12-23 | Hai HS chung máy nộp chung hay nộp riêng? | Không hỏi, hỗ trợ cả hai (FR-088 đến FR-090). |
| 2026-12-23 | Buổi sau HS nhận kết quả bằng cách nào? | Andy chọn **học sinh chọn tên** (FR-111, FR-112). Trong buổi thì vẫn gửi thẳng về máy vừa nộp. |
| 2026-12-23 | Duyệt bản 2? | Andy duyệt. |
