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

; Script đứng đầu: trang chọn thư mục cần nó trước khi cài, nén liền khối thì file đứng sau phải giải nén cả Console
[Files]
Source: "scripts\teacher-setup.ps1"; DestDir: "{app}\uninstall\{#ProductSlug}"; Flags: ignoreversion
Source: "{#PublishDir}\Console\*"; DestDir: "{app}\Console"; Flags: ignoreversion recursesubdirs createallsubdirs

; Bài HS nộp mặc định ở C:\QLPM\Bài nộp (Documents hay bị OneDrive/Controlled Folder Access chặn ghi), đổi được ở trang chọn thư mục.
; Thư mục khác do teacher-setup.ps1 tạo và chỉ cấp quyền khi vừa tạo. Gỡ cài đặt không xóa. Cài im lặng: /BAINOP="D:\QLPM\Bài nộp"
[Dirs]
Name: "{sd}\QLPM"; Flags: uninsneveruninstall
Name: "{sd}\QLPM\Bài nộp"; Permissions: users-modify; Flags: uninsneveruninstall; Check: UsesDefaultFolder

[Icons]
Name: "{autodesktop}\QLPM - Bài nộp"; Filename: "{app}\Console\QLPM.Console.exe"; Parameters: "--open-submissions"; IconFilename: "{sys}\shell32.dll"; IconIndex: 3; Comment: "Bài học sinh đã nộp"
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
var
  FolderPage: TInputDirWizardPage;
  { Thư mục đang dùng lúc mở trình cài. Không đổi thì không kiểm, không ghi lại thiết lập: nâng cấp phải giữ nguyên lựa chọn của GV }
  CurrentFolder: String;

function DefaultFolder(): String;
begin
  Result := ExpandConstant('{sd}\QLPM\Bài nộp');
end;

function ChosenFolder(): String;
begin
  Result := Trim(FolderPage.Values[0]);
end;

function FolderChanged(): Boolean;
begin
  Result := CompareText(RemoveBackslashUnlessRoot(ChosenFolder()), CurrentFolder) <> 0;
end;

function UsesDefaultFolder(): Boolean;
begin
  Result := CompareText(RemoveBackslashUnlessRoot(ChosenFolder()), DefaultFolder()) = 0;
end;

{ Chạy teacher-setup.ps1 trước khi cài. Đường dẫn đưa qua file, không ghép vào dòng lệnh. }
function RunFolderAction(const Action, Folder: String; var Text: String): Integer;
var
  Script, FolderFile, SummaryFile, LogFile: String;
  Lines: TArrayOfString;
begin
  ExtractTemporaryFile('teacher-setup.ps1');
  Script := ExpandConstant('{tmp}\teacher-setup.ps1');
  FolderFile := ExpandConstant('{tmp}\thu-muc.txt');
  SummaryFile := ExpandConstant('{tmp}\thu-muc-ket-qua.txt');
  LogFile := ExpandConstant('{tmp}\thu-muc.log');
  DeleteFile(SummaryFile);
  DeleteFile(LogFile);
  SetArrayLength(Lines, 1);
  Lines[0] := Folder;
  SaveStringsToUTF8File(FolderFile, Lines, False);
  Result := RunSetupScript(Script, '-Action ' + Action + ' -FolderFile ' + PsQuote(FolderFile) + ' -Summary ' + PsQuote(SummaryFile) + ' -Log ' + PsQuote(LogFile));
  Text := Trim(ReadSummary(SummaryFile));
  Log(ReadSummary(LogFile)); { chữ lỗi gốc của Windows, xem bằng /LOG }
end;

procedure InitializeWizard();
var
  Text: String;
begin
  CreateResultPage();
  CurrentFolder := DefaultFolder();
  if (RunFolderAction('ReadFolder', '', Text) = 0) and (Text <> '') then
    CurrentFolder := RemoveBackslashUnlessRoot(Text);
  FolderPage := CreateInputDirPage(wpWelcome, 'Thư mục lưu bài nộp', 'Bài học sinh nộp sẽ được lưu ở đâu?',
    'Nên chọn ổ khác ổ C nếu ổ C hay bị chặn ghi hoặc bị đóng băng. Đổi lại được trong QLPM Console, mục Cài đặt.'
    + #13#10#13#10 + 'Bài đã nộp ở thư mục cũ (nếu có) vẫn ở nguyên chỗ và vẫn mở được.', False, 'Bài nộp');
  FolderPage.Add('');
  FolderPage.Values[0] := ExpandConstant('{param:BAINOP|}');
  if FolderPage.Values[0] = '' then
    FolderPage.Values[0] := CurrentFolder;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Text: String;
  Code, Split: Integer;
begin
  Result := True;
  if (CurPageID <> FolderPage.ID) or WizardSilent() or not FolderChanged() then Exit;
  if Length(ChosenFolder()) <= 3 then
  begin
    { Gốc một ổ: để GV thấy đường dẫn đầy đủ rồi bấm Tiếp lần nữa }
    FolderPage.Values[0] := AddBackslash(ChosenFolder()) + 'QLPM\Bài nộp';
    Result := False;
    Exit;
  end;
  Code := RunFolderAction('CheckFolder', ChosenFolder(), Text);
  if Code = 0 then Exit;
  if Code = 2 then
  begin
    Split := Pos(#13#10, Text); { dòng đầu là đường dẫn }
    Result := MsgBox(Copy(Text, Split + 2, Length(Text)) + #13#10#13#10 + 'Vẫn dùng "' + ChosenFolder() + '"?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
    Exit;
  end;
  if Text = '' then Text := 'Không kiểm tra được thư mục này. Hãy chọn thư mục khác.';
  MsgBox(Text, mbError, MB_OK);
  Result := False;
end;

{ Tạo thư mục và ghi thử trước khi chép bất cứ gì. Trả chữ lỗi thì trình cài dừng, cài im lặng thì thoát với mã khác 0. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Text: String;
begin
  KillProcess('QLPM.Console.exe');
  Result := '';
  if not FolderChanged() then Exit;
  if RunFolderAction('PrepareFolder', ChosenFolder(), Text) = 0 then
    FolderPage.Values[0] := Text
  else if Text <> '' then
    Result := Text
  else
    Result := 'Không đặt được thư mục lưu bài nộp "' + ChosenFolder() + '".';
end;

{ Ghi thử bằng tài khoản đã mở trình cài: admin ghi được không có nghĩa là giáo viên ghi được. }
function ProbeResult(): String;
var
  Cmd: String;
  Code: Integer;
begin
  Cmd := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "$sb = [scriptblock]::Create([IO.File]::ReadAllText('
    + PsQuote(ExpandConstant('{app}\uninstall\{#ProductSlug}\teacher-setup.ps1')) + ')); & $sb -Action ProbeFolder; exit $LASTEXITCODE"';
  if not ExecAsOriginalUser(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Cmd, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Result := 'chưa ghi thử được, Console sẽ kiểm tra khi mở phòng'
  else if Code = 0 then
    Result := 'đã ghi thử được'
  else
    Result := 'CẢNH BÁO: tài khoản này không ghi được. Hãy đổi thư mục trong QLPM Console, mục Cài đặt';
  Log('Ghi thử thư mục bài nộp: ' + Result);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  SummaryFile, Text: String;
  Code: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    WizardForm.StatusLabel.Caption := 'Đang cấu hình tường lửa và kiểm tra mạng...';
    SummaryFile := ExpandConstant('{tmp}\ket-qua.txt');
    Code := RunSetupScript(ExpandConstant('{app}\uninstall\{#ProductSlug}\teacher-setup.ps1'),
      '-Action Install -AppDir ' + PsQuote(ExpandConstant('{app}')) + ' -Summary ' + PsQuote(SummaryFile) +
      ' -Log ' + PsQuote(SetupLogPath()));
    Text := ReadSummary(SummaryFile);
    if Trim(Text) <> '' then { trống nghĩa là script không chạy được, ShowResult tự báo }
      Text := 'Thư mục bài nộp: ' + ChosenFolder() + ' (' + ProbeResult() + ').' + #13#10 + Text;
    ShowResult(Text, Code = 0);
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

{ Xóa dữ liệu Console nhưng giữ bài nộp đang lưu tạm: đó là bài của học sinh, không phải thiết lập. }
procedure DeleteConsoleData(const Dir: String);
var
  Item: TFindRec;
begin
  if FindFirst(Dir + '\*', Item) then
  try
    repeat
      if (Item.Name <> '.') and (Item.Name <> '..') and (CompareText(Item.Name, 'bai-nop-tam') <> 0) then
        DelTree(Dir + '\' + Item.Name, True, True, True);
    until not FindNext(Item);
  finally
    FindClose(Item);
  end;
  RemoveDir(Dir + '\bai-nop-tam'); { chỉ xóa được khi rỗng }
  RemoveDir(Dir);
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
    DeleteConsoleData(ExpandConstant('{localappdata}\QLPM'));
end;
