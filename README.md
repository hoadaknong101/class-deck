# QLPM — Phần mềm quản lý phòng máy (viết lại)

Mốc hiện tại: **M0 xong, M1 đang làm** (lưới màn hình, giơ tay, tin nhắn/link, bật máy WOL đã chạy; còn chờ thử trên máy ảo).

**M0 — Khung.** Console giáo viên ↔ Agent máy học sinh ↔ Helper Service. Có TLS với vân tay GV được pin, dò phòng qua UDP, giao thức theo khung, heartbeat hai chiều, lệnh ký bằng khóa riêng GV, và cài/gỡ máy HS bằng `student.json`.

Nền tảng là **.NET 10 (LTS, hỗ trợ tới 11/2028)**. Kế hoạch gốc ghi .NET 8, nhưng .NET 8 đã hết hỗ trợ từ 10/11/2026 nên dự án chuyển sang .NET 10.

## Cấu trúc

```
src/QLPM.Core      Thư viện dùng chung: giao thức, ký/verify lệnh, pin vân tay, discovery, audit, server GV, client Agent, pipe Helper
src/QLPM.Console   Console giáo viên (WPF)
src/QLPM.Agent     Agent máy HS (chạy trong phiên người dùng, quyền thường)
src/QLPM.Helper    Helper Service (Windows Service, LocalSystem)
tests/QLPM.Tests   62 test: đơn vị + đầu-cuối Console↔Agent↔Helper qua loopback
tools/             build, ký mã, cài/gỡ máy HS, firewall máy GV
docs/protocol.md   Đặc tả giao thức v1 và giới hạn đã biết
```

NuGet cache nằm trong `.nuget/` của repo (cấu hình ở `nuget.config`) để không chiếm ổ C:.

## Build và test

```powershell
dotnet build QLPM.sln
dotnet test QLPM.sln
.\tools\build.ps1            # test + publish exe tự chứa vào artifacts\publish
```

## Chạy thử trên một máy (không cần admin, không mở cổng ra mạng)

Mỗi lệnh dưới đây chạy trong một cửa sổ PowerShell riêng, đứng ở thư mục `D:\QLPM`. Biến `QLPM_DATA_DIR` đưa toàn bộ dữ liệu vào thư mục thử, để không đụng tới ProgramData hay LocalAppData thật.

1. Mở Console, nghe trên loopback, và xuất `student.json`:
   ```powershell
   $env:QLPM_DATA_DIR="D:\qlpm-dev\gv"; .\src\QLPM.Console\bin\Debug\net10.0-windows\QLPM.Console.exe --listen 127.0.0.1 --room PHONG-DEV --export-student D:\qlpm-dev\student.json --autostart
   ```
2. Mở `D:\qlpm-dev\student.json` và đặt `"teacherHost": "127.0.0.1"`.
3. Chạy Helper ở chế độ console (không phải service):
   ```powershell
   $env:QLPM_DATA_DIR="D:\qlpm-dev\may"; .\src\QLPM.Helper\bin\Debug\net10.0-windows\QLPM.Helper.exe --config D:\qlpm-dev\student.json
   ```
4. Chạy Agent:
   ```powershell
   $env:QLPM_DATA_DIR="D:\qlpm-dev\hs"; .\src\QLPM.Agent\bin\Debug\net10.0-windows\QLPM.Agent.exe --config D:\qlpm-dev\student.json
   ```
5. Máy hiện ra trong Console, cột heartbeat tăng dần. Chọn máy rồi bấm **Ping Agent** hoặc **Kiểm tra Helper**. Ảnh minh họa: `docs/m0-console.png`.

## Triển khai thật

**Máy GV.** Chép `artifacts\publish\Console` vào `C:\Program Files\QLPM\Console`. Chạy `tools\teacher-firewall.ps1` (cần admin) để mở TCP 7443 và UDP 7444 cho mạng nội bộ. Mở Console, nhập tên phòng, bấm **Xuất student.json…**.

**Máy HS.** Chép thư mục `artifacts\publish` (gồm Agent và Helper), `tools\install-student.ps1` và `student.json` sang máy HS, rồi chạy bằng quyền admin:
```powershell
.\install-student.ps1 -Config .\student.json -Source .\publish
```
Gỡ bằng `.\uninstall-student.ps1`. Thêm `-KeepData` nếu muốn giữ `student.json`.

**Tiền đề:** học sinh dùng tài khoản standard user, không có quyền admin. Mạng phòng máy ở chế độ Private hoặc Domain. Các máy được đồng bộ giờ (lệnh ký chỉ chấp nhận lệch tối đa ±5 phút).

**Ký mã.** Bản phát hành phải ký Authenticode: `.\tools\build.ps1 -CertThumbprint <thumbprint>`. Muốn thử trên máy dev thì tạo chứng chỉ tạm bằng `.\tools\new-dev-codesign-cert.ps1`.

## Dữ liệu và log

| Gì | Ở đâu |
| --- | --- |
| Khóa GV (DPAPI) | `%LocalAppData%\QLPM\teacher-identity.bin` |
| Thiết lập Console | `%LocalAppData%\QLPM\teacher.json` |
| Audit Console (hash chain) | `%LocalAppData%\QLPM\audit\console-audit.jsonl` |
| Log Console / Agent | `%LocalAppData%\QLPM\logs\` |
| Cấu hình máy HS | `%ProgramData%\QLPM\student.json` (chỉ Admin/SYSTEM ghi được) |
| Log Helper | `%ProgramData%\QLPM\logs\helper.log` và Event Log Application |
