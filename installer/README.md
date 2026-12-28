# Trình cài QLPM

Hai trình cài dạng wizard, làm bằng Inno Setup 6:

| File | Cài lên | Gồm |
|---|---|---|
| `QLPM-GiaoVien-Setup-<ver>.exe` | Máy giáo viên | Console, lối tắt Start/Desktop, luật firewall, thư mục bài nộp (mặc định `C:\QLPM\Bài nộp`) + lối tắt "QLPM - Bài nộp" |
| `QLPM-HocSinh-Setup-<ver>.exe` | Máy học sinh | Agent, Helper Service, Scheduled Task, student.json, luật firewall, thư mục `C:\QLPM` (Bài tập, Tệp từ giáo viên) + lối tắt "QLPM - Bài tập" trên Desktop chung |

Tệp lớp học để ở `C:\QLPM` chứ không ở Documents/Desktop: hai thư mục đó hay bị OneDrive chuyển hướng và được Controlled Folder Access (Windows Security) bảo vệ, khi đó Windows chặn Agent ghi ("Protected folder access blocked") mà tài khoản học sinh không bấm Cho phép được. Gỡ cài đặt không xóa `C:\QLPM`.

Chương trình được publish self-contained (kèm .NET 10), nên máy đích không cần cài .NET. Cả hai cài vào `%ProgramFiles%\QLPM` (thư mục cố định, vì Helper chỉ tin `..\Agent\QLPM.Agent.exe` và học sinh không được có quyền ghi vào đó). Mỗi sản phẩm có trình gỡ riêng ở `%ProgramFiles%\QLPM\uninstall\{giao-vien|hoc-sinh}\` và trong Settings > Apps.

## Build

```powershell
winget install JRSoftware.InnoSetup --scope user   # một lần
.\installer\build-installers.ps1                     # publish + build, ra artifacts\installer\
.\installer\build-installers.ps1 -SkipPublish        # chỉ đóng gói lại
.\installer\build-installers.ps1 -CertThumbprint <sha1> -TimestampUrl http://timestamp.digicert.com
```

`/DPreview` (ISCC) tạo bản xem thử giao diện không cần quyền admin; không dùng bản đó để cài. Ảnh wizard tạo bằng `make-images.ps1` từ logo. Bản dịch `Languages\Vietnamese.isl` là bản dịch không chính thức trong repo Inno Setup (Files/Languages/Unofficial).

Inno Setup miễn phí theo giấy phép của nó; từ 6.5 tác giả đề nghị (không bắt buộc) tổ chức dùng thương mại mua giấy phép.

## Firewall

Cổng lấy từ code (`ProtocolConstants`, `TeacherServer`, `TeacherDiscovery`) và `docs/protocol.md`:

| Máy | Luật (Name / tên hiển thị) | Giao thức | Chương trình |
|---|---|---|---|
| GV | `QLPM-Console-TCP-In` "QLPM Console - Kết nối máy học sinh (TCP 47743)" | TCP vào 47743 | `QLPM.Console.exe` |
| GV | `QLPM-Console-UDP-In` "QLPM Console - Dò phòng (UDP 47744)" | UDP vào 47744 | `QLPM.Console.exe` |
| HS | `QLPM-Agent-UDP-In` "QLPM Agent - Nhận trả lời dò máy GV (UDP)" | UDP vào, mọi cổng | `QLPM.Agent.exe` |

- Áp cho cả ba profile Domain, Private, Public; chỉ nhận từ `LocalSubnet` và các dải IP nội bộ 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16 (để máy HS ở Wi-Fi/VLAN khác vào được; chỉ muốn cùng mạng con thì chạy `teacher-setup.ps1 -RemoteAddress LocalSubnet`). Nhóm firewall: "QLPM Giáo viên" / "QLPM Học sinh".
- Agent không mở cổng nghe. Luật của Agent cho gói trả lời dò phòng (unicast từ GV về cổng tạm) đi qua cả khi Group Policy tắt "unicast response to broadcast".
- Wake-on-LAN (UDP 9) và kết nối TLS từ HS chỉ là chiều ra, không cần luật.
- Trình cài xóa: luật cũ của chính nó, nhóm `QLPM` (tools\teacher-firewall.ps1), nhóm tạm `QLPM-Dev`, và **mọi luật CHẶN** gắn với `QLPM.Console.exe` / `QLPM.Agent.exe` / `QLPM.Helper.exe`. Windows tự tạo luật chặn khi ai đó bấm Hủy ở hộp thoại "Windows Defender Firewall has blocked some features", và luật chặn thắng luật cho phép.
- Gỡ cài đặt xóa các luật của sản phẩm đó.
- Đổi cổng trong `teacher.json` thì phải sửa luật bằng tay (trình cài dùng 47743/47744). Bản 0.1.0 dùng 7443/7444, trùng TCP 7443 của phần mềm quản lý phòng máy khác: xem docs/protocol.md §0.

## Thư mục bài nộp trên máy giáo viên

Wizard có trang "Thư mục lưu bài nộp", điền sẵn thư mục đang dùng. Bấm Tiếp mà không đổi thì giữ nguyên. Cài im lặng:

```
QLPM-GiaoVien-Setup-<ver>.exe /VERYSILENT /SUPPRESSMSGBOXES /BAINOP="D:\QLPM\Bài nộp"
```

Không có `/BAINOP` thì giữ thư mục đang dùng. Đường dẫn không dùng được thì trình cài dừng trước khi chép gì và thoát với mã khác 0. Trình cài chỉ cấp quyền ghi cho Users trên thư mục mặc định và thư mục do nó vừa tạo; thư mục có sẵn giữ nguyên quyền. Lối tắt "QLPM - Bài nộp" gọi `QLPM.Console.exe --open-submissions` nên luôn mở thư mục đang dùng.

## Cài máy học sinh

Wizard có trang "Cấu hình phòng máy": chọn `student.json` (Console > Cài đặt > Xuất student.json). Trình cài tự điền nếu có `student.json` cạnh file cài, hoặc lấy cấu hình đang dùng khi nâng cấp. Ô "Địa chỉ IP máy giáo viên" để trống thì Agent tự dò.

Cài im lặng hàng loạt:

```
QLPM-HocSinh-Setup-0.2.0.exe /VERYSILENT /SUPPRESSMSGBOXES /CONFIG="\\may-gv\share\student.json"
QLPM-HocSinh-Setup-0.2.0.exe /VERYSILENT /ROOM=PHONG-1 /FP=<64 hex> /HOST=192.168.1.10
"%ProgramFiles%\QLPM\uninstall\hoc-sinh\unins000.exe" /VERYSILENT [/KEEPDATA]
```

Sau khi cài, trình cài kiểm tra Helper Service đang chạy rồi hiện kết quả ở trang "Kết quả cài đặt". Trình cài HS không dò máy GV (máy GV có thể đang tắt); muốn kiểm tra kết nối thì chạy `QLPM.Agent.exe --probe --out <file>`. Nhật ký: `%ProgramFiles%\QLPM\uninstall\<sản phẩm>\cai-dat.log`. Mark of the Web trên file đã cài được gỡ bằng `Unblock-File`.

## SmartScreen

File cài và exe **chưa ký Authenticode**. Windows SmartScreen sẽ hiện "Windows protected your PC" khi chạy file tải về; phải bấm "More info" > "Run anyway". Muốn hết cảnh báo cần chứng chỉ ký code (OV/EV hoặc Azure Trusted Signing) rồi build với `-CertThumbprint`. Chứng chỉ tự ký (`tools\new-dev-codesign-cert.ps1`) chỉ dùng thử nội bộ, không làm SmartScreen tin.

## Khi máy học sinh không thấy máy giáo viên

1. Chạy `"%ProgramFiles%\QLPM\Agent\QLPM.Agent.exe" --probe --out ket-qua.txt` trên máy HS (trình cài không dò thử nữa). `tcpfail` = thấy GV nhưng cổng TLS bị chặn (firewall máy GV).
2. Máy GV đã cài bằng trình cài Giáo viên (để có luật đúng), Console đang mở đúng phòng.
3. Hai máy cùng subnet. Card ảo Hyper-V/WSL trên máy GV không ảnh hưởng: Console nghe trên mọi card (0.0.0.0) và trả lời unicast theo bảng định tuyến.
4. Wi-Fi bật cách ly máy khách (AP/client isolation) thì máy HS không tới được máy GV, kể cả khi điền IP; phải tắt cách ly hoặc dùng mạng dây.
5. Mạng chặn broadcast nhưng không cách ly: cài lại máy HS và điền IP máy GV (IP nên cố định).
