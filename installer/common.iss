; Phần chung của hai trình cài QLPM (Giáo viên, Học sinh). Được #include từ QLPM-GiaoVien.iss và QLPM-HocSinh.iss.
; Trước khi include, file gọi phải #define: ProductName, ProductSlug, SideImage, OutputName, AppIdGuid.

#ifndef AppVersion
  #define AppVersion "0.3.2"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif

[Setup]
AppId={{{#AppIdGuid}}
AppName={#ProductName}
AppVersion={#AppVersion}
AppVerName={#ProductName} {#AppVersion}
AppPublisher=QLPM
AppComments=QLPM - Quản lý phòng máy
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#ProductName}
VersionInfoDescription=Trình cài {#ProductName}
VersionInfoCompany=QLPM
; Cả hai sản phẩm cài vào chung %ProgramFiles%\QLPM (Console\, Agent\, Helper\): Helper chỉ tin Agent ở ..\Agent.
; Thư mục cố định: thư mục do người dùng chọn có thể cho học sinh quyền ghi, phá vỡ giả định an toàn.
DefaultDirName={autopf}\QLPM
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
UninstallFilesDir={app}\uninstall\{#ProductSlug}
UninstallDisplayName={#ProductName}
OutputDir=..\artifacts\installer
#ifdef Preview
OutputBaseFilename={#OutputName}-{#AppVersion}-preview
#else
OutputBaseFilename={#OutputName}-{#AppVersion}
#endif
SetupIconFile=..\assets\branding\qlpm.ico
WizardStyle=modern windows11
WizardResizable=no
WizardImageFile=images\{#SideImage}-300.bmp
WizardSmallImageFile=images\small-100.bmp,images\small-125.bmp,images\small-150.bmp,images\small-175.bmp,images\small-200.bmp,images\small-225.bmp,images\small-250.bmp,images\small-300.bmp
#ifdef Preview
; Bản xem thử giao diện (không cần admin, không dùng để cài thật)
PrivilegesRequired=lowest
#else
PrivilegesRequired=admin
#endif
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
Compression=lzma2/ultra64
SolidCompression=yes
SetupLogging=yes
ShowLanguageDialog=no
CloseApplications=yes
RestartApplications=no
#ifdef Sign
; Lệnh ký truyền vào từ build-installers.ps1 (ISCC /Sqlpm=...). Ký file cài và trình gỡ cài đặt; thử lại khi file đang bị khóa.
SignTool=qlpm
SignedUninstaller=yes
SignToolRetryCount=10
SignToolRetryDelay=2000
#endif

[Languages]
Name: "vi"; MessagesFile: "Languages\Vietnamese.isl"

[Code]
var
  ResultPage: TOutputMsgMemoWizardPage;

{ Đặt chuỗi trong dấu nháy đơn của PowerShell }
function PsQuote(const S: String): String;
var
  T: String;
begin
  T := S;
  StringChangeEx(T, '''', '''''', True);
  Result := '''' + T + '''';
end;

{ Chạy một script .ps1 của QLPM với quyền hiện tại (admin). Không phụ thuộc Execution Policy kể cả khi bị khóa
  bằng Group Policy: nội dung script được nạp thành scriptblock thay vì chạy file. }
function RunSetupScript(const Script, Args: String): Integer;
var
  Cmd: String;
begin
  { Script lỗi cú pháp thì [scriptblock]::Create ném lỗi và $LASTEXITCODE rỗng: trước đây thành mã 0 (coi như thành công,
    trang kết quả trống). Bắt lỗi đó thành mã 98. }
  Cmd := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "try { $qlpmSb = [scriptblock]::Create([IO.File]::ReadAllText('
    + PsQuote(Script) + ')) } catch { Write-Error $_; exit 98 }; & $qlpmSb ' + Args + '; exit $LASTEXITCODE"';
  Log('PowerShell: ' + Cmd);
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Cmd, '', SW_HIDE,
              ewWaitUntilTerminated, Result) then
    Result := -1;
  Log(Format('PowerShell xong, mã %d', [Result]));
end;

function SetupLogPath(): String;
begin
  Result := ExpandConstant('{app}\uninstall\{#ProductSlug}\cai-dat.log');
end;

function ReadSummary(const FileName: String): String;
var
  Lines: TArrayOfString;
  I: Integer;
begin
  Result := '';
  if LoadStringsFromFile(FileName, Lines) then
    for I := 0 to GetArrayLength(Lines) - 1 do
      Result := Result + Lines[I] + #13#10;
end;

procedure CreateResultPage();
begin
  ResultPage := CreateOutputMsgMemoPage(wpInstalling, 'Kết quả cài đặt',
    'Trình cài đã cấu hình và kiểm tra máy này.', 'Chi tiết:', '');
end;

procedure ShowResult(const Text: String; Ok: Boolean);
begin
  if Trim(Text) = '' then
    ResultPage.RichEditViewer.Lines.Text := 'Script cấu hình không trả kết quả, có thể chưa chạy xong hoặc bị lỗi.' + #13#10
      + 'Tường lửa có thể chưa được mở. Nhật ký: ' + SetupLogPath()
  else if Ok then
    ResultPage.RichEditViewer.Lines.Text := Text
  else
    ResultPage.RichEditViewer.Lines.Text := Text + #13#10 + 'Có lỗi khi cấu hình. Nhật ký: ' + SetupLogPath();
end;

procedure KillProcess(const ExeName: String);
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM ' + ExeName, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;
