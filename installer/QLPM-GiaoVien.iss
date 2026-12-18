; Trình cài QLPM Giáo viên (Console). Build: installer\build-installers.ps1
#define ProductName "QLPM Giáo viên"
#define ProductSlug "giao-vien"
#define SideImage "side-gv"
#define OutputName "QLPM-GiaoVien-Setup"
#define AppIdGuid "6E1B7D52-3C1A-4C5B-9C1E-7A3F0B2D4E61"
#include "common.iss"

[Setup]
UninstallDisplayIcon={app}\Console\QLPM.Console.exe

[Tasks]
Name: "desktopicon"; Description: "Tạo biểu tượng QLPM Console trên màn hình nền"; GroupDescription: "Biểu tượng:"

[Files]
Source: "{#PublishDir}\Console\*"; DestDir: "{app}\Console"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "scripts\teacher-setup.ps1"; DestDir: "{app}\uninstall\{#ProductSlug}"; Flags: ignoreversion

; Bài HS nộp nằm ở C:\QLPM\Bài nộp (Documents hay bị OneDrive/Controlled Folder Access chặn ghi). Gỡ cài đặt không xóa.
[Dirs]
Name: "{sd}\QLPM"; Flags: uninsneveruninstall
Name: "{sd}\QLPM\Bài nộp"; Permissions: users-modify; Flags: uninsneveruninstall

[Icons]
Name: "{autodesktop}\QLPM - Bài nộp"; Filename: "{sd}\QLPM\Bài nộp"; Comment: "Bài học sinh đã nộp"
Name: "{autoprograms}\QLPM Console"; Filename: "{app}\Console\QLPM.Console.exe"; Comment: "QLPM - Quản lý phòng máy (máy giáo viên)"
Name: "{autodesktop}\QLPM Console"; Filename: "{app}\Console\QLPM.Console.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Console\QLPM.Console.exe"; Description: "Mở QLPM Console ngay"; Flags: postinstall nowait skipifsilent runasoriginaluser

[UninstallDelete]
Type: files; Name: "{app}\uninstall\{#ProductSlug}\cai-dat.log"
Type: dirifempty; Name: "{app}\uninstall\{#ProductSlug}"
Type: dirifempty; Name: "{app}\uninstall"
Type: dirifempty; Name: "{app}\Console"
Type: dirifempty; Name: "{app}"

[Messages]
WelcomeLabel2=Trình cài sẽ cài [name/ver] lên máy giáo viên.%n%nTrình cài cũng mở cổng tường lửa cho Console (TCP 47743, UDP 47744) ở mọi loại mạng, chỉ cho dải IP nội bộ (mạng LAN, kể cả Wi-Fi/VLAN khác trong trường), để máy học sinh tìm thấy máy này.%n%nPhần mềm đã kèm sẵn .NET, không cần cài thêm.
FinishedLabel=Đã cài xong [name].%n%nMở Console, vào Cài đặt để đặt tên phòng và xuất file student.json, rồi dùng file đó khi cài QLPM Học sinh trên các máy học sinh.

[Code]
procedure InitializeWizard();
begin
  CreateResultPage();
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  KillProcess('QLPM.Console.exe');
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  SummaryFile: String;
  Code: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    WizardForm.StatusLabel.Caption := 'Đang cấu hình tường lửa và kiểm tra mạng...';
    SummaryFile := ExpandConstant('{tmp}\ket-qua.txt');
    Code := RunSetupScript(ExpandConstant('{app}\uninstall\{#ProductSlug}\teacher-setup.ps1'),
      '-Action Install -AppDir ' + PsQuote(ExpandConstant('{app}')) + ' -Summary ' + PsQuote(SummaryFile) +
      ' -Log ' + PsQuote(SetupLogPath()));
    ShowResult(ReadSummary(SummaryFile), Code = 0);
    if (Code <> 0) and WizardSilent() then
      Log('Cấu hình firewall lỗi, xem ' + SetupLogPath());
  end;
end;

{ ───── Gỡ cài đặt ───── }
var
  DeleteUserData: Boolean;

function InitializeUninstall(): Boolean;
begin
  DeleteUserData := False;
  if not UninstallSilent() then
    DeleteUserData := MsgBox('Xóa luôn dữ liệu của Console trên tài khoản này (khóa giáo viên, thiết lập, nhật ký, danh sách máy)?'
      + #13#10#13#10 + 'Nếu xóa khóa giáo viên, cài lại Console sẽ tạo khóa mới và mọi máy học sinh phải cài lại student.json.'
      + #13#10#13#10 + 'Chọn "No" để giữ dữ liệu (khuyên dùng khi cài lại hoặc nâng cấp).',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    KillProcess('QLPM.Console.exe');
    RunSetupScript(ExpandConstant('{app}\uninstall\{#ProductSlug}\teacher-setup.ps1'),
      '-Action Uninstall -AppDir ' + PsQuote(ExpandConstant('{app}')) + ' -Log ' + PsQuote(SetupLogPath()));
  end;
  if (CurUninstallStep = usPostUninstall) and DeleteUserData then
    DelTree(ExpandConstant('{localappdata}\QLPM'), True, True, True);
end;
