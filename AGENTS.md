# Hướng dẫn cho AI Agent làm việc trong repo QLPM

QLPM là phần mềm quản lý phòng máy cho trường học: Console (máy giáo viên), Agent và Helper (máy học sinh), chạy trong mạng LAN, viết trên .NET 10 và WPF. Tổng quan ở [README.md](README.md), giao thức ở [docs/protocol.md](docs/protocol.md).

## Trước khi sửa code

Dự án làm theo Spec-Driven: đặc tả có trước, code làm theo đặc tả.

1. Đọc [.specify/memory/constitution.md](.specify/memory/constitution.md). Đây là các luật không được vi phạm.
2. Đọc [specs/README.md](specs/README.md) để biết quy trình và tìm thư mục đặc tả của tính năng.
3. Đọc trong thư mục đó theo thứ tự: `spec.md`, `plan.md`, `research.md`, `data-model.md`, `contracts/`, `tasks.md`, `quickstart.md`.
4. Làm từng việc trong `tasks.md` theo thứ tự, đánh dấu `[x]` khi việc đó đạt điều kiện "Xong khi".
5. Việc có đụng tới giao diện thì đọc thêm [specs/002-giao-dien](specs/002-giao-dien/spec.md) trước khi viết XAML, và kiểm theo [quickstart.md](specs/002-giao-dien/quickstart.md) của nó trước khi mở PR.
6. Code và đặc tả lệch nhau thì dừng lại. Sửa đặc tả trước (hoặc hỏi Andy nếu là thay đổi hành vi), rồi mới sửa code.

Sửa lỗi nhỏ không đổi hành vi đã đặc tả thì không cần tạo đặc tả mới.

## Lệnh

Trên Windows (đủ mọi test):

```powershell
dotnet build QLPM.sln
dotnet test QLPM.sln
.\installer\build-installers.ps1
```

Trên Linux hoặc container (chỉ để biên dịch và chạy test không phụ thuộc Windows):

```bash
sudo apt-get install -y dotnet-sdk-10.0
dotnet build QLPM.sln -p:EnableWindowsTargeting=true
dotnet test tests/QLPM.Tests -p:EnableWindowsTargeting=true --no-build --filter "FullyQualifiedName~AssignmentTests"
```

Trên Linux, phần lớn `EndToEndTests` và vài test về tên file, đường dẫn đã lỗi sẵn vì cần Windows. Không sửa hay bỏ qua chúng để có kết quả xanh. Ghi rõ trong PR test nào chưa chạy được và cần chạy trên Windows.

## Code nằm ở đâu

| Cần sửa | Ở đâu |
| --- | --- |
| Luật nghiệp vụ, lưu trữ, giao thức | `src/QLPM.Core` (không tham chiếu WPF, test được) |
| Màn hình giáo viên | `src/QLPM.Console/Features/<Nhóm>/`, khung và menu ở `src/QLPM.Console/Shell/` |
| Màn hình học sinh | `src/QLPM.Agent/Ui/`, nối sự kiện ở `src/QLPM.Agent/AgentTray.cs` |
| Hộp thoại dùng chung | `src/Shared/FluentMessageBox.cs` |
| Xuất nhập Excel, Word | `src/QLPM.Reports` |
| Test | `tests/QLPM.Tests` (xUnit); phần dựng phần tử WPF thật ở `tests/QLPM.UiTests`, chỉ chạy trên Windows |

## Quy ước hay bị quên

- Giao diện: không ghi cứng màu, không tự tạo kiểu khi đã có kiểu chung. Tra ở [màu](specs/002-giao-dien/contracts/mau-sac.md), [thành phần](specs/002-giao-dien/contracts/thanh-phan.md), [câu chữ](specs/002-giao-dien/contracts/cau-chu.md).
- Chữ trên giao diện, chú thích code, commit và PR viết tiếng Việt có dấu.
- Một số file có BOM UTF-8. Giữ nguyên mã hóa và kiểu xuống dòng của file đang sửa.
- Thêm kiểu thông điệp mới thì bên bản cũ sẽ **ngắt kết nối** khi nhận nó. Xem nguyên tắc III của constitution.
- Không đưa dữ liệu học sinh thật vào repo, test, ảnh chụp hay PR.
