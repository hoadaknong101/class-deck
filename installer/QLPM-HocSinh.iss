; Trình cài QLPM Học sinh (Agent + Helper Service). Build: installer\build-installers.ps1
;
; Cài hàng loạt (im lặng), đặt student.json cạnh file cài hoặc chỉ đường dẫn:
;   QLPM-HocSinh-Setup-x.y.z.exe /VERYSILENT /SUPPRESSMSGBOXES /CONFIG="\\may-gv\share\student.json"
;   QLPM-HocSinh-Setup-x.y.z.exe /VERYSILENT /ROOM=PHONG-1 /FP=<64 hex> [/HOST=192.168.1.10]
; Không có student.json (chỉ cần tên phòng): máy HS tự ghép với máy GV duy nhất đang mở phòng đó (lần đầu).
;   QLPM-HocSinh-Setup-x.y.z.exe /VERYSILENT /ROOM=PHONG-TIN-1
;   QLPM-HocSinh-Setup-x.y.z.exe /VERYSILENT            (không ghi phòng: PHONG-1; trình cài không dò máy GV)
; Gỡ im lặng: "%ProgramFiles%\QLPM\uninstall\hoc-sinh\unins000.exe" /VERYSILENT [/KEEPDATA]
#define ProductName "QLPM Học sinh"
#define ProductSlug "hoc-sinh"
#define SideImage "side-hs"
#define OutputName "QLPM-HocSinh-Setup"
#define AppIdGuid "B4C2E8A1-5D7F-4A39-8E26-1F0C9D3B7A52"
#include "common.iss"

[Setup]
UninstallDisplayIcon={app}\Agent\QLPM.Agent.exe

[Files]
Source: "{#PublishDir}\Agent\*"; DestDir: "{app}\Agent"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PublishDir}\Helper\*"; DestDir: "{app}\Helper"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "scripts\student-setup.ps1"; DestDir: "{app}\uninstall\{#ProductSlug}"; Flags: ignoreversion

; Bài được giao và tệp GV gửi nằm ở C:\QLPM, không ở Documents/Desktop (OneDrive và Controlled Folder Access chặn Agent ghi).
; Mọi tài khoản HS được ghi. Gỡ cài đặt không xóa: trong đó là bài làm của HS.
[Dirs]
Name: "{sd}\QLPM"; Permissions: users-modify; Flags: uninsneveruninstall
Name: "{sd}\QLPM\Bài tập"; Permissions: users-modify; Flags: uninsneveruninstall
Name: "{sd}\QLPM\Tệp từ giáo viên"; Permissions: users-modify; Flags: uninsneveruninstall

[Icons]
Name: "{commondesktop}\QLPM - Bài tập"; Filename: "{sd}\QLPM"; Comment: "Bài giáo viên giao và tệp giáo viên gửi"

[UninstallDelete]
Type: files; Name: "{app}\uninstall\{#ProductSlug}\cai-dat.log"
Type: dirifempty; Name: "{app}\uninstall\{#ProductSlug}"
Type: dirifempty; Name: "{app}\uninstall"
Type: dirifempty; Name: "{app}\Agent"
Type: dirifempty; Name: "{app}\Helper"
Type: dirifempty; Name: "{app}"

[Messages]
WelcomeLabel2=Trình cài sẽ cài [name/ver] lên máy học sinh: chương trình chạy khi học sinh đăng nhập và dịch vụ QLPM Helper.%n%nChỉ cần gõ tên phòng (giống tên phòng mở trên Console giáo viên). Không cần bật máy giáo viên khi cài: máy học sinh tự tìm và ghép với máy giáo viên khi giáo viên mở phòng. File student.json (Console > Cài đặt > Xuất student.json) không bắt buộc.%n%nPhần mềm đã kèm sẵn .NET, không cần cài thêm. Tài khoản học sinh nên là tài khoản thường (không phải admin).
FinishedLabel=Đã cài xong [name].%n%nQLPM tự chạy mỗi khi học sinh đăng nhập và tự tìm máy giáo viên của phòng.

[Code]
var
  ConfigPage: TWizardPage;
  FileEdit, RoomEdit: TNewEdit;
  { Phòng và vân tay GV lấy từ student.json / cấu hình cũ: gõ tên phòng khác thì bỏ vân tay (máy tự ghép với GV phòng mới) }
  KnownRoom, KnownFp: String;
  TeacherPort, DiscoveryPort: Integer;
  KeepData: Boolean;

{ ───── Đọc student.json (file do Console xuất, giá trị chỉ là ASCII) ───── }

function JsonValue(const Json, Key: String): String;
var
  L: String;
  P, N: Integer;
begin
  Result := '';
  L := Lowercase(Json);
  P := Pos('"' + Lowercase(Key) + '"', L);
  if P = 0 then Exit;
  P := P + Length(Key) + 2;
  N := Length(Json);
  while (P <= N) and ((Json[P] = ' ') or (Json[P] = #9) or (Json[P] = #13) or (Json[P] = #10) or (Json[P] = ':')) do
    P := P + 1;
  if P > N then Exit;
  if Json[P] = '"' then
  begin
    P := P + 1;
    while (P <= N) and (Json[P] <> '"') do
    begin
      Result := Result + Json[P];
      P := P + 1;
    end;
  end
  else
    while (P <= N) and (Json[P] >= '0') and (Json[P] <= '9') do
    begin
      Result := Result + Json[P];
      P := P + 1;
    end;
end;

function NormalizeFp(const S: String): String;
begin
  Result := Uppercase(Trim(S));
  StringChangeEx(Result, ':', '', True);
  StringChangeEx(Result, '-', '', True);
  StringChangeEx(Result, ' ', '', True);
end;

function IsValidRoom(const S: String): Boolean;
var
  I: Integer;
  C: Char;
begin
  Result := (Length(S) >= 1) and (Length(S) <= 32);
  for I := 1 to Length(S) do
  begin
    C := S[I];
    if not (((C >= 'A') and (C <= 'Z')) or ((C >= 'a') and (C <= 'z')) or ((C >= '0') and (C <= '9')) or (C = '_') or (C = '-')) then
      Result := False;
  end;
end;

function IsValidFp(const S: String): Boolean;
var
  I: Integer;
  C: Char;
begin
  Result := Length(S) = 64;
  for I := 1 to Length(S) do
  begin
    C := S[I];
    if not (((C >= '0') and (C <= '9')) or ((C >= 'A') and (C <= 'F'))) then
      Result := False;
  end;
end;

function IsValidHost(const S: String): Boolean;
var
  I: Integer;
  C: Char;
begin
  Result := Length(S) <= 253;
  for I := 1 to Length(S) do
  begin
    C := S[I];
    if not (((C >= 'A') and (C <= 'Z')) or ((C >= 'a') and (C <= 'z')) or ((C >= '0') and (C <= '9')) or (C = '.') or (C = '-')) then
      Result := False;
  end;
end;

var
  CfgRoom, CfgFp, CfgHost, CfgFile, CfgHint: String;

{ Nạp student.json vào CfgRoom/CfgFp/CfgHost và cổng. Trả False nếu không đọc được hoặc thiếu trường. }
function LoadConfigFile(const FileName: String): Boolean;
var
  Raw: AnsiString;
  Json, V: String;
begin
  Result := False;
  if (FileName = '') or not FileExists(FileName) then Exit;
  if not LoadStringFromFile(FileName, Raw) then Exit;
  Json := String(Raw);
  if JsonValue(Json, 'roomId') = '' then Exit;
  CfgRoom := JsonValue(Json, 'roomId');
  CfgFp := NormalizeFp(JsonValue(Json, 'teacherFingerprint'));
  CfgHost := JsonValue(Json, 'teacherHost');
  V := JsonValue(Json, 'teacherPort');
  if V <> '' then TeacherPort := StrToIntDef(V, 47743);
  V := JsonValue(Json, 'discoveryPort');
  if V <> '' then DiscoveryPort := StrToIntDef(V, 47744);
  CfgFile := FileName;
  Result := True;
  Log('Đã đọc cấu hình từ ' + FileName);
end;

{ Nguồn cấu hình ban đầu: /CONFIG=, student.json cạnh file cài, cấu hình đang dùng (nâng cấp); rồi /ROOM /FP /HOST ghi đè. }
function InitialConfigFile(): String;
begin
  Result := ExpandConstant('{param:CONFIG|}');
  if (Result <> '') and FileExists(Result) then Exit;
  Result := ExpandConstant('{src}\student.json');
  if FileExists(Result) then Exit;
  Result := ExpandConstant('{commonappdata}\QLPM\student.json');
  if FileExists(Result) then Exit;
  Result := '';
end;

function InitializeSetup(): Boolean;
begin
  TeacherPort := 47743;
  DiscoveryPort := 47744;
  LoadConfigFile(InitialConfigFile());
  { Bản 0.1.0 dùng 7443/7444, trùng TCP 7443 của phần mềm quản lý phòng máy khác: nâng cấp thì chuyển sang cổng mới }
  if (TeacherPort = 7443) and (DiscoveryPort = 7444) then
  begin
    TeacherPort := 47743;
    DiscoveryPort := 47744;
    Log('Chuyển cổng cũ 7443/7444 sang 47743/47744.');
  end;
  if ExpandConstant('{param:ROOM|}') <> '' then CfgRoom := ExpandConstant('{param:ROOM|}');
  if ExpandConstant('{param:FP|}') <> '' then CfgFp := NormalizeFp(ExpandConstant('{param:FP|}'));
  if ExpandConstant('{param:HOST|}') <> '' then CfgHost := ExpandConstant('{param:HOST|}');
  Result := True;
end;

{ ───── Trang "Chọn phòng máy" ─────
  Không dò máy GV lúc cài (máy GV có thể đang tắt, dò tốn thời gian): chỉ ghi tên phòng; dịch vụ Helper tự tìm và ghép
  với máy GV duy nhất đang mở đúng tên phòng, mỗi 10 giây một lần cho tới khi thấy. }

procedure BrowseClick(Sender: TObject);
var
  FileName: String;
begin
  FileName := FileEdit.Text;
  if GetOpenFileName('Chọn file student.json do Console giáo viên xuất ra', FileName, ExtractFileDir(FileName),
                     'Cấu hình QLPM (*.json)|*.json|Tất cả tệp|*.*', 'json') then
  begin
    if LoadConfigFile(FileName) then
    begin
      FileEdit.Text := FileName;
      KnownRoom := CfgRoom;
      KnownFp := CfgFp;
      RoomEdit.Text := CfgRoom;
      CfgHint := '';
    end
    else
      MsgBox('File này không phải student.json của QLPM (không thấy roomId).', mbError, MB_OK);
  end;
end;

function AddLabel(const Caption: String; Top: Integer): TNewStaticText;
begin
  Result := TNewStaticText.Create(ConfigPage);
  Result.Parent := ConfigPage.Surface;
  Result.Caption := Caption;
  Result.Top := Top;
  Result.Left := 0;
end;

function AddEdit(Top, Width: Integer): TNewEdit;
begin
  Result := TNewEdit.Create(ConfigPage);
  Result.Parent := ConfigPage.Surface;
  Result.Top := Top;
  Result.Left := 0;
  Result.Width := Width;
end;

procedure InitializeWizard();
var
  W, Y: Integer;
  Browse: TNewButton;
  Lbl: TNewStaticText;
begin
  ConfigPage := CreateCustomPage(wpWelcome, 'Chọn phòng máy',
    'Gõ tên phòng của máy này, giống tên phòng mở trên Console giáo viên.');
  W := ConfigPage.SurfaceWidth;
  Y := 0;
  KnownRoom := CfgRoom;
  KnownFp := CfgFp;

  AddLabel('Tên phòng:', Y);
  RoomEdit := AddEdit(Y + ScaleY(18), ScaleX(200));
  RoomEdit.Text := CfgRoom;
  if RoomEdit.Text = '' then RoomEdit.Text := 'PHONG-1';

  Y := Y + ScaleY(56);
  AddLabel('Hoặc dùng file student.json xuất từ Console (không bắt buộc):', Y);
  FileEdit := AddEdit(Y + ScaleY(18), W - ScaleX(96));
  FileEdit.ReadOnly := True;
  FileEdit.Text := CfgFile;
  Browse := TNewButton.Create(ConfigPage);
  Browse.Parent := ConfigPage.Surface;
  Browse.Caption := 'Chọn file...';
  Browse.Left := W - ScaleX(88);
  Browse.Top := Y + ScaleY(17);
  Browse.Width := ScaleX(88);
  Browse.Height := FileEdit.Height + ScaleY(2);
  Browse.OnClick := @BrowseClick;

  Y := Y + ScaleY(56);
  Lbl := AddLabel('Không cần bật máy giáo viên khi cài. Máy học sinh tự tìm và ghép với máy giáo viên khi Console mở đúng tên phòng '
    + '(trong mạng chỉ có một máy giáo viên mở phòng đó). Giáo viên vẫn phải bấm Duyệt máy trên Console lần đầu.', Y);
  Lbl.AutoSize := False;
  Lbl.WordWrap := True;
  Lbl.Width := W;
  Lbl.Height := ScaleY(44);
  Lbl.Font.Color := clGrayText;

  CreateResultPage();
end;

{ Lấy giá trị từ các ô (khi có giao diện) và kiểm tra. Trả '' nếu hợp lệ, ngược lại là thông báo lỗi. }
function CollectAndValidate(): String;
begin
  if not WizardSilent() then
  begin
    CfgRoom := Trim(RoomEdit.Text);
    if CompareText(CfgRoom, KnownRoom) = 0 then
      CfgFp := KnownFp
    else
    begin
      { Phòng khác: vân tay và địa chỉ cố định của máy GV phòng cũ đều không dùng nữa }
      CfgFp := '';
      CfgHost := '';
    end;
  end;
  Result := '';
  if CfgRoom = '' then
    Result := 'Chưa có tên phòng. Gõ tên phòng giống tên phòng mở trên Console giáo viên.'
  else if not IsValidRoom(CfgRoom) then
    Result := 'Tên phòng chỉ gồm chữ không dấu, số, "-" và "_", tối đa 32 ký tự.'
  else if (CfgFp <> '') and not IsValidFp(CfgFp) then
    Result := 'Vân tay máy giáo viên phải gồm đúng 64 ký tự hex (0-9, A-F), hoặc để trống để tự ghép.'
  else if not IsValidHost(CfgHost) then
    Result := 'Địa chỉ máy giáo viên không hợp lệ. Để trống hoặc điền IP, ví dụ 192.168.1.10.';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Err: String;
begin
  Result := True;
  if CurPageID = ConfigPage.ID then
  begin
    Err := CollectAndValidate();
    if Err <> '' then
    begin
      MsgBox(Err, mbError, MB_OK);
      Result := False;
    end;
  end;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo,
  MemoGroupInfo, MemoTasksInfo: String): String;
var
  HostText, FpText: String;
begin
  if CfgHost <> '' then HostText := CfgHost
  else HostText := 'tự dò trong mạng';
  if CfgFp = '' then FpText := 'chưa có: tự ghép khi máy giáo viên mở phòng ' + CfgRoom
  else FpText := CfgFp;
  Result := 'Phòng máy:' + NewLine + Space + CfgRoom + NewLine + NewLine
    + 'Vân tay máy giáo viên:' + NewLine + Space + FpText + NewLine + NewLine
    + 'Máy giáo viên:' + NewLine + Space + HostText + NewLine + NewLine
    + 'Cài vào:' + NewLine + Space + ExpandConstant('{app}') + NewLine + NewLine
    + 'Sẽ tạo:' + NewLine + Space + 'Dịch vụ QLPM Helper (LocalSystem), tác vụ chạy QLPM Agent khi đăng nhập,' + NewLine
    + Space + 'luật tường lửa cho Agent (mọi loại mạng, chỉ dải IP nội bộ).';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  { Cài im lặng không ghi tên phòng: dùng PHONG-1 (không dò mạng) }
  if WizardSilent() and (CfgRoom = '') then CfgRoom := 'PHONG-1';
  Result := CollectAndValidate();
  if Result <> '' then Exit;
  { Bản cũ đang chạy giữ file: dừng Agent, Helper, xóa task trước khi chép }
  ExtractTemporaryFile('student-setup.ps1');
  RunSetupScript(ExpandConstant('{tmp}\student-setup.ps1'), '-Action Stop');
  KillProcess('QLPM.Agent.exe');
  KillProcess('QLPM.Helper.exe');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  SummaryFile: String;
  Code: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    WizardForm.StatusLabel.Caption := 'Đang tạo dịch vụ và tường lửa...';
    SummaryFile := ExpandConstant('{tmp}\ket-qua.txt');
    Code := RunSetupScript(ExpandConstant('{app}\uninstall\{#ProductSlug}\student-setup.ps1'),
      '-Action Install -AppDir ' + PsQuote(ExpandConstant('{app}'))
      + ' -RoomId ' + PsQuote(CfgRoom) + ' -Fingerprint ' + PsQuote(CfgFp) + ' -TeacherHost ' + PsQuote(CfgHost) + ' -SourceConfig ' + PsQuote(CfgFile)
      + ' -TeacherHints ' + PsQuote(CfgHint)
      + ' -TeacherPort ' + IntToStr(TeacherPort) + ' -DiscoveryPort ' + IntToStr(DiscoveryPort)
      + ' -Summary ' + PsQuote(SummaryFile) + ' -Log ' + PsQuote(SetupLogPath()));
    ShowResult(ReadSummary(SummaryFile), Code = 0);
    if (Code <> 0) and not WizardSilent() then
      MsgBox('Đã chép chương trình nhưng cấu hình chưa xong:' + #13#10#13#10 + ReadSummary(SummaryFile)
        + #13#10 + 'Nhật ký: ' + SetupLogPath(), mbError, MB_OK);
  end;
end;

{ ───── Gỡ cài đặt ───── }

function InitializeUninstall(): Boolean;
begin
  KeepData := ExpandConstant('{param:KEEPDATA|0}') <> '0';
  if Pos('/KEEPDATA', Uppercase(GetCmdTail())) > 0 then KeepData := True;
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Args: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    Args := '-Action Uninstall -AppDir ' + PsQuote(ExpandConstant('{app}')) + ' -Log ' + PsQuote(SetupLogPath());
    if KeepData then Args := Args + ' -KeepData';
    RunSetupScript(ExpandConstant('{app}\uninstall\{#ProductSlug}\student-setup.ps1'), Args);
    KillProcess('QLPM.Agent.exe');
    KillProcess('QLPM.Helper.exe');
  end;
end;
