# QLPM — Quản lý phòng máy

Phần mềm quản lý phòng máy tính cho trường học, chạy trong mạng LAN. Máy giáo viên cài QLPM Console, máy học sinh cài QLPM Agent và dịch vụ QLPM Helper. Phiên bản hiện tại là 0.4.0, viết trên .NET 10 (LTS, hỗ trợ tới 11/2028).

## Chức năng

Giáo viên làm việc trên một cửa sổ Console:

- Xem lưới màn hình cả phòng, xem theo danh sách hoặc theo sơ đồ chỗ ngồi. Học sinh giơ tay, giáo viên nhắn tin và gửi link.
- Khóa màn hình, điều khiển máy học sinh (có chế độ Quyền SYSTEM để thao tác với hộp UAC và màn hình khóa), chiếu màn hình giáo viên hoặc một máy học sinh cho cả lớp bằng H.264 qua multicast.
- Bật máy (Wake-on-LAN, kể cả qua VLAN), tắt, khởi động lại, đăng xuất. Lọc Internet, đóng trình duyệt, đổi IP/DNS, cài phần mềm từ xa.
- Giao bài: soạn, giao, xem máy nào đã nhận, đã nộp, nộp muộn, nhắc, thu và đóng nhận bài trên một màn hình. Chấm điểm, nhận xét, trả bài kèm file đã chữa về máy học sinh, xuất bảng điểm Excel. Tự lưu bản nháp khi soạn, cất bài hay dùng vào kho bài mẫu. Gửi tệp. Thi trắc nghiệm có chế độ thi nghiêm ngặt, bình chọn, bài giảng và game HTML, gọi học sinh ngẫu nhiên.
- Quản lý học sinh theo lớp, thiết bị, sổ sửa chữa, nhiệt độ máy và gợi ý bảo trì. Nhập, xuất Excel và báo cáo.
- Quản lý lớp học: lớp, khối, môn, năm học; học sinh (mã, họ tên, ngày sinh, giới tính); nhập danh sách xuất từ vnEdu (.xls) hoặc Excel, thêm nhanh nhiều học sinh, gộp hồ sơ trùng, chép một lớp sang phòng máy để xếp chỗ.
- Thư viện đề thi: nhập đề từ Word (đáp án tô đỏ hoặc gạch chân, hoặc bảng đáp án cuối đề) và Excel (trang `CauHoi`), soạn đề 3 dạng câu (nhiều lựa chọn, đúng/sai, trả lời ngắn), xem trước và in, nhân bản, xuất Word/Excel/gói `.qlpmexam`, đưa đề sang trang Thi. File mẫu Word và Excel xuất ngay trong trang.
- Lên lớp đầu năm: tạo lớp của năm học mới từ lớp cũ (6A1 thành 7A1), lớp và điểm năm trước giữ nguyên.
- Sao lưu toàn bộ dữ liệu giáo viên ra một file `.qlpmbackup` và khôi phục trên máy này hoặc máy mới, ở trang Cài đặt. Dữ liệu cũ được tự lưu trước mỗi lần khôi phục. Khóa giáo viên phải xuất riêng.
- Trợ lý AI chạy bằng Ollama trên máy hoặc Amazon Bedrock: trò chuyện ngay trong cửa sổ chính, soạn bài giảng HTML từ tài liệu tải lên.

Phần bảo mật:

- Agent chỉ nhận lệnh từ Console có đúng vân tay khóa giáo viên ghi trong `student.json`. Kênh TLS ghim vân tay, mọi lệnh đều ký bằng khóa riêng của giáo viên.
- Mỗi máy học sinh có khóa riêng do Helper giữ. Giáo viên duyệt máy một lần, máy khác mạo tên sẽ bị chặn.
- Nhật ký hoạt động của giáo viên có chuỗi băm, và máy học sinh giữ bản đối chiếu, nên Console không xóa bớt nhật ký mà không bị phát hiện.
- Học sinh thấy khi nào máy đang bị xem hay điều khiển.
- Khóa giáo viên đổi được qua mạng, xuất và nhập được bằng file `.pfx`. Bản cập nhật QLPM Học sinh phải có chữ ký hợp lệ mới được cài.

Đặc tả giao thức, cách từng chức năng chạy và các giới hạn đã biết nằm trong [docs/protocol.md](docs/protocol.md).

## Cấu trúc

```
src/QLPM.Core      Thư viện dùng chung: giao thức, ký và kiểm lệnh, ghim vân tay, dò phòng, nhật ký, server GV, client Agent, pipe Helper, AI
src/QLPM.Console   Console giáo viên (WPF, WPF-UI)
src/QLPM.Agent     Agent máy HS (chạy trong phiên học sinh, quyền thường)
src/QLPM.Helper    Helper Service (Windows Service, LocalSystem)
src/QLPM.Reports   Nhập, xuất Excel (ClosedXML)
tests/QLPM.Tests   262 test: đơn vị và đầu-cuối Console ↔ Agent ↔ Helper qua loopback
installer/         Hai trình cài Inno Setup (Giáo viên, Học sinh), xem installer/README.md
tools/             build, ký mã, script cài và gỡ máy HS bằng tay, firewall máy GV, máy ảo thử nghiệm
docs/protocol.md   Đặc tả giao thức và giới hạn đã biết
docs/ban-giao/     Tài liệu hướng dẫn cài đặt để bàn giao (Word)
specs/             Đặc tả tính năng theo Spec-Driven, xem specs/README.md. AI Agent đọc AGENTS.md trước
```

NuGet cache nằm trong `.nuget/` của repo (cấu hình ở `nuget.config`) để khỏi chiếm ổ C:.

## Build và test

```powershell
dotnet build QLPM.sln
dotnet test QLPM.sln
.\tools\build.ps1                       # test rồi publish exe tự chứa vào artifacts\publish
.\installer\build-installers.ps1        # publish và đóng gói hai trình cài vào artifacts\installer
```

Trình cài cần Inno Setup 6 (`winget install JRSoftware.InnoSetup --scope user`). Phiên bản lấy từ `<Version>` trong `Directory.Build.props`.

## Cài đặt

Dùng hai trình cài trong `artifacts\installer`:

1. Cài `QLPM-GiaoVien-Setup-0.4.0.exe` lên máy giáo viên. Trình cài mở cổng tường lửa TCP 47743 và UDP 47744 (bản 0.1.0 dùng 7443/7444, trùng cổng của phần mềm quản lý phòng máy khác nên đã đổi).
2. Mở Console, đặt tên phòng, vào Cài đặt bấm **Xuất student.json…**.
3. Đặt `student.json` cạnh `QLPM-HocSinh-Setup-0.4.0.exe` rồi cài lên từng máy học sinh. Cài hàng loạt thì dùng `/VERYSILENT` (xem [installer/README.md](installer/README.md)).

Hướng dẫn từng bước có hình nằm ở [docs/ban-giao/QLPM-Huong-dan-cai-dat.docx](docs/ban-giao/QLPM-Huong-dan-cai-dat.docx).

Tiền đề: học sinh dùng tài khoản thường, không có quyền admin. Các máy phải đồng bộ giờ, vì lệnh ký chỉ được chấp nhận khi lệch tối đa ±5 phút.

Trình cài và exe chưa ký Authenticode nên Windows SmartScreen sẽ cảnh báo. Bản phát hành chính thức thì build với `-CertThumbprint <thumbprint>`. Chứng chỉ tạm tạo bằng `.\tools\new-dev-codesign-cert.ps1` chỉ để thử trên máy dev.

## Chạy thử trên một máy

Không cần admin và không mở cổng ra mạng. Mỗi lệnh chạy trong một cửa sổ PowerShell riêng, đứng ở thư mục repo. Biến `QLPM_DATA_DIR` đưa toàn bộ dữ liệu vào thư mục thử, không đụng tới ProgramData hay LocalAppData thật.

1. Mở Console nghe trên loopback và xuất `student.json`:
   ```powershell
   $env:QLPM_DATA_DIR="D:\qlpm-dev\gv"; .\src\QLPM.Console\bin\Debug\net10.0-windows\QLPM.Console.exe --listen 127.0.0.1 --room PHONG-DEV --export-student D:\qlpm-dev\student.json --autostart
   ```
2. Mở `D:\qlpm-dev\student.json`, đặt `"teacherHost": "127.0.0.1"`.
3. Chạy Helper ở chế độ console (không phải service):
   ```powershell
   $env:QLPM_DATA_DIR="D:\qlpm-dev\may"; .\src\QLPM.Helper\bin\Debug\net10.0-windows\QLPM.Helper.exe --config D:\qlpm-dev\student.json
   ```
4. Chạy Agent:
   ```powershell
   $env:QLPM_DATA_DIR="D:\qlpm-dev\hs"; .\src\QLPM.Agent\bin\Debug\net10.0-windows\QLPM.Agent.exe --config D:\qlpm-dev\student.json
   ```
5. Máy hiện ra trong trang Phòng máy của Console. Chọn máy rồi bấm **Ping** hoặc **Helper** trên thanh công cụ để kiểm tra kết nối.

Đừng thử khóa màn hình, thi nghiêm ngặt hay Quyền SYSTEM theo cách này trên máy đang dùng làm việc: các chức năng đó chặn chuột, bàn phím của chính máy. Dùng máy ảo (`tools\vm`) hoặc máy học sinh thật.

## Dữ liệu và log

| Gì | Ở đâu |
| --- | --- |
| Khóa GV (DPAPI) | `%LocalAppData%\QLPM\teacher-identity.bin` |
| Thiết lập Console (kể cả AI) | `%LocalAppData%\QLPM\teacher.json` |
| Nhật ký hoạt động Console (chuỗi băm) | `%LocalAppData%\QLPM\audit\console-audit.jsonl` |
| Log Console và Agent | `%LocalAppData%\QLPM\logs\` |
| Cấu hình máy HS | `%ProgramData%\QLPM\student.json` (chỉ Admin và SYSTEM ghi được) |
| Log Helper | `%ProgramData%\QLPM\logs\helper.log` và Event Log Application |
| Lớp học, học sinh | `%LocalAppData%\QLPM\classes\classes.json` |
| Đề thi (máy GV) | `C:\QLPM\Đề thi\*.qlpmexam`, đề đã xóa ở `C:\QLPM\Đề thi\Đã xóa` |
| Bài nộp (máy GV) | `C:\QLPM\Bài nộp`, đổi được ở trình cài hoặc Cài đặt. Không ghi được thì lưu tạm ở `%LocalAppData%\QLPM\bai-nop-tam` |
| Thư mục bài nộp đang dùng và từng dùng (máy GV) | `%ProgramData%\QLPM\giao-vien\bai-nop.json` |
| Danh sách bài đã giao, điểm, bản chép file kèm và file đã chữa (máy GV) | `%LocalAppData%\QLPM\assignments\`, bài đã xóa ở `assignments\deleted\`, bản nháp ở `assignments\drafts\` |
| Kho bài mẫu (máy GV) | `C:\QLPM\Bài mẫu`, bài đã xóa ở `C:\QLPM\Bài mẫu\Đã xóa`. Chép cả thư mục một bài sang máy khác thì dùng được ở đó |
| Bài tập (mỗi bài một thư mục), tệp GV gửi (máy HS) | `C:\QLPM\Bài tập`, `C:\QLPM\Tệp từ giáo viên` |
| Bản tự lưu trước khi khôi phục (máy GV) | `%LocalAppData%\QLPM\backups\` |
| Nhật ký cài đặt | `C:\Program Files\QLPM\uninstall\<giao-vien hoặc hoc-sinh>\cai-dat.log` |
