# Nghiên cứu: Giao bài

Đọc code trên `main` tại `ee752a1` ngày 2026-12-23. Số dòng là của commit đó.

## 1. Code hiện tại

| Phần | Ở đâu | Việc |
| --- | --- | --- |
| Trang giao | `src/QLPM.Console/Features/Assignments/GiveAssignmentPage.xaml(.cs)` | Form kiểu hộp thoại, `Finish(true)` rồi đóng tab |
| Trang nộp | `src/QLPM.Console/Features/Assignments/SubmissionsPage.xaml(.cs)` | Ô chọn bài, bảng theo máy, thu bài, mở thư mục |
| Điều phối | `src/QLPM.Console/Shell/MainWindow.xaml.cs:1244` đến `1338` | `Give_Click`, `GiveOneAsync`, `Submissions_Click`, `CollectAsync` |
| Menu | `MainWindow.xaml:323` và `:330`, `SyncNav` ở `MainWindow.xaml.cs:492` | Khóa trang `give` và `submissions` |
| Lưu trữ | `src/QLPM.Core/Classroom/Assignments.cs` | `AssignmentArgs`, `AssignmentRecord`, `AssignmentBook` |
| Nhận bài nộp | `src/QLPM.Core/Teacher/TeacherServer.cs:550` | `HandleSubmitAsync` gọi `SubmissionHandler` |
| Máy HS | `src/QLPM.Core/Agent/AgentClient.Classroom.cs` | Nhận bài, thu bài, nộp bài |
| Giao diện HS | `src/QLPM.Agent/Ui/SubmitWindow`, `StudentHomeWindow`, `NoticeWindow`, nối ở `AgentTray.cs` | |
| Báo cáo | `src/QLPM.Reports/ReportWorkbook.cs:138` đến `157` | Tính trạng thái riêng, trùng luật với `SubmissionsPage.Refresh` |

`FilePushWindow` nằm cùng thư mục `Features/Assignments` nhưng là chức năng Gửi tệp. Không đụng tới.

## 2. Đối chiếu để không mất chức năng

| Trang cũ làm được | Trang mới | Yêu cầu |
| --- | --- | --- |
| Soạn tên, hướng dẫn, file, hạn, dung lượng | Form soạn bài | FR-010 |
| Giao cho máy đang chọn, không chọn thì cả phòng | Phạm vi máy, thấy và đổi được | FR-015, FR-016 |
| Điền sẵn tên bài, lớp | Giữ | FR-011 |
| Chọn bài trong ô thả xuống | Danh sách bên trái | FR-003 |
| Bảng máy, HS, trạng thái, file, mã | Giữ, thêm cột Lúc | FR-030 |
| Tự cập nhật khi có bài nộp | Giữ | FR-032 |
| Số lần nộp "(lần 2)" | Giữ, xem được từng lần | FR-034 |
| Thu bài các máy chưa nộp | Giữ, thêm thu máy đang chọn | FR-040 |
| Mở thư mục của bài, của máy | Giữ | FR-034, FR-035 |
| Xem được khi chưa mở phòng | Giữ | FR-002 |

## 3. Lỗi và điểm yếu tìm thấy

Cột "Chắc tới đâu": *Đã chạy* là có thử, *Đọc code* là suy từ code, chưa dựng lại trên máy thật.

| # | Vấn đề | Bằng chứng | Chắc tới đâu | Sửa ở |
| --- | --- | --- | --- | --- |
| P1 | Máy giao lỗi vẫn hiện "chưa nộp". Kết quả gửi chỉ nằm ở `row.LastResult` và log. | `MainWindow.xaml.cs:1258` ghi mọi máy vào bài trước khi gửi, sau đó không cập nhật | Đọc code | FR-021, FR-022 |
| P2 | Hai bài trùng tên dùng chung một thư mục trên máy HS. Thu bài nén cả thư mục nên gom cả bài của lớp trước. Tên hay trùng vì điền sẵn từ ô Mã bài. | `AgentClient.Classroom.cs:94` lấy tên thư mục từ `Title`, không có id. Phía GV thì có id (`Assignments.cs:170`) | Đọc code | FR-070 |
| P3 | Thu bài lỗi thì GV không biết. Lệnh thu trả OK ngay, lỗi nén hoặc quá dung lượng xảy ra sau và chỉ hiện bóng thông báo ở máy HS. | `AgentClient.Classroom.cs:129` đến `149`, `AgentTray.cs:144` | Đọc code | FR-042, FR-072 |
| P4 | Bảng có thể ném `InvalidOperationException` khi HS nộp đúng lúc trang đang vẽ lại. `Get` trả đối tượng đang bị luồng mạng thêm bài vào. | Vòng đọc liên tục trong khi 40 luồng ghi 200 bài: 45 lần văng lỗi | Đã chạy (test tạm trên Linux, đọc dày hơn thực tế nhiều) | FR-061 |
| P5 | Thư mục rỗng vẫn thành một file zip rỗng và được tính "GV thu". | `ZipFolder` không kiểm số file | Đọc code | FR-073, mục 8 của spec |
| P6 | Bài không ghi phòng. PC01 của phòng khác được coi là PC01 của bài. | `AssignmentRecord` không có trường phòng | Đọc code | FR-036 |
| P7 | HS nộp rồi mà Agent khởi động lại thì lại thấy "chưa nộp". | `StudentHomeWindow._receipts` chỉ trong bộ nhớ | Đọc code | FR-074 |
| P8 | Cửa sổ Nộp bài đang mở thì bấm nộp bài khác vẫn đứng ở bài cũ. | `AgentTray.OpenSubmit` chỉ gọi `Show` lại cửa sổ | Đọc code | FR-076 |
| P9 | Sửa file gốc giữa lúc tính SHA-256 và lúc gửi thì máy HS báo `hash-mismatch`. | `GiveOneAsync` gửi từ đường dẫn gốc | Đọc code | FR-019 |
| P10 | Danh sách máy chốt lúc mở form. Máy vào sau khi form đang mở thì bị sót, và GV không thấy mình đang giao cho ai ngoài một dòng chữ. | `MainWindow.xaml.cs:1251` đến `1255` | Đọc code | FR-016 |
| P11 | Bài GV thu mang tên `Environment.UserName` nếu HS chưa từng nhập tên. | `AgentClient.Classroom.cs:30` | Đọc code | FR-081, FR-085 |

## 4. Quyết định

### Q1. Một trang danh sách và chi tiết, không dùng hai tab bên trong

- **Chọn:** danh sách bài bên trái, bên phải là chi tiết hoặc form.
- **Vì sao:** giao xong thấy ngay tiến độ của chính bài đó.
- **Đã loại:** hai tab "Giao" và "Nộp" trong một trang. Chỉ đổi chỗ sự chia đôi, GV vẫn phải tự chuyển.
- **Đã loại:** form là cửa sổ riêng. Che bảng theo dõi và không giữ được nội dung khi GV cần nhìn Phòng máy.

### Q2. Chia ba đợt, đợt đầu không cần cài lại máy HS

- **Vì sao:** cài lại cả phòng máy là phần tốn công nhất với trường. Yêu cầu gốc làm xong được chỉ bằng Console.
- **Cái giá:** sau đợt A, P2 và P3 chưa hết. P3 được giảm nhẹ bằng hạn chờ 5 phút, P2 thì còn nguyên.

### Q3. Chép file kèm vào kho riêng

- **Vì sao:** giao tiếp và nhân bản cần file còn đúng như lúc giao. Lưu đường dẫn gốc thì USB rút ra là hỏng.
- **Cái giá:** tốn đĩa, tối đa 500 MB mỗi bài, tới khi GV xóa bài. Form và hộp xóa ghi dung lượng để GV biết.

### Q4. Trạng thái đóng tính từ dữ liệu, không dùng hẹn giờ

- **Chọn:** hàm thuần `IsClosed(now)` từ `ClosedAt`, `CloseAtDue`, `Args.Due`.
- **Vì sao:** Console tắt rồi mở lại vẫn đúng, test không cần chờ.

### Q5. Báo lỗi thu bài bằng thông điệp mới, chỉ gửi khi được hỏi

- **Vấn đề:** Console cũ nhận kiểu thông điệp lạ sẽ đóng kết nối (`FramedConnection.ReceiveAsync`).
- **Chọn:** Console mới đặt `report: true` trong lệnh thu. Agent chỉ gửi `collect-report` khi thấy cờ đó.
- **Đã loại:** giữ lệnh thu chờ tới khi gửi xong rồi mới trả kết quả. Bài 200 MB qua Wi-Fi có thể lâu hơn hạn chờ của lệnh, và Agent cũ vẫn trả OK ngay.

### Q6. Bản ghi `Machines` cũ được giữ

- **Chọn:** thêm `Recipients`, vẫn ghi `Machines`.
- **Vì sao:** Console bản cũ đọc lại được nếu phải quay về, và bài cũ không cần chuyển đổi.

### Q7. Theo học sinh dùng tên, không dùng mã học sinh

- **Chọn:** gửi máy HS số thứ tự và tên hiển thị. Ánh xạ về hồ sơ nằm trên máy GV.
- **Vì sao:** nguyên tắc V. HS trùng tên phân biệt bằng số thứ tự.
- **Khác phần thi:** Thi theo ca so khớp bằng tên (`QuizNames.Same`) nên hai HS trùng tên trong lớp không tách được. Đặc tả này không sửa phần thi.

## 5. Điểm yếu của việc gom màn hình

Để Andy cân nhắc khi duyệt:

- **Màn hình dày hơn.** Hai trang đơn giản thành một trang có danh sách, chi tiết và form. GV chỉ giao bài nhanh phải nhìn nhiều hơn. Giảm bằng cách form chiếm trọn bên phải và các thao tác ít dùng nằm trong nút "Thêm".
- **Mất lối tắt tới bài nộp.** GV quen mục Bài nộp sẽ tìm không ra ở lần đầu. Mô tả khi rê chuột của mục Giao bài phải nhắc tới bài nộp.
- **Chưa có số liệu dùng thật.** Repo không có ghi nhận nào về việc GV dùng hai trang này ra sao trong phòng thật. Các tiêu chí SC là mục tiêu, không phải so sánh.
- **Trùng một phần với Thi theo ca.** Danh sách lớp, chọn tên, theo dõi từng máy đã có bản riêng cho thi. Đợt C dùng lại `ClassBook` và `QuizNames` nhưng không gom hai luồng, vì gom sẽ kéo cả phần thi vào rủi ro.

## 6. Kiểm chứng môi trường

Trên container Ubuntu, .NET SDK 10.0.116, ngày 2026-12-23:

- `dotnet build QLPM.sln -p:EnableWindowsTargeting=true` biên dịch được cả solution, gồm Console.
- Lọc `AssignmentTests` và `Assignment_`: 14 đạt, 6 lỗi. Bốn test trong `AssignmentTests` lỗi vì luật tên file của Linux khác Windows, hai test đầu-cuối lỗi vì Agent không kết nối được trên Linux. Đây là mốc trước khi sửa, không phải lỗi mới.
