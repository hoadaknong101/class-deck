; Trình cài QLPM Học sinh (Agent + Helper Service). Build: installer\build-installers.ps1
;
; Cài hàng loạt (im lặng), đặt student.json cạnh file cài hoặc chỉ đường dẫn:
;   QLPM-HocSinh-Setup-x.y.z.exe /VERYSILENT /SUPPRESSMSGBOXES /CONFIG="\\may-gv\share\student.json"
;   QLPM-HocSinh-Setup-x.y.z.exe /VERYSILENT /ROOM=PHONG-1 /FP=<64 hex> [/HOST=192.168.1.10]
; Không có student.json (chỉ cần tên phòng): máy HS tự ghép với máy GV duy nhất đang mở phòng đó (lần đầu).
;   QLPM-HocSinh-Setup-x.y.z.exe /VERYSILENT /ROOM=PHONG-TIN-1
;   QLPM-HocSinh-Setup-x.y.z.exe /VERYSILENT            (mạng chỉ có một phòng đang mở thì lấy phòng đó, không thì PHONG-1)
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
Source: "scripts\find-rooms.ps1"; Flags: dontcopy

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
WelcomeLabel2=Trình cài sẽ cài [name/ver] lên máy học sinh: chương trình chạy khi học sinh đăng nhập và dịch vụ QLPM Helper.%n%nChỉ cần chọn tên phòng: trình cài tự tìm các phòng đang mở trong mạng. Máy giáo viên đang tắt thì gõ tên phòng, máy học sinh tự ghép với máy giáo viên khi giáo viên mở phòng. File student.json (Console > Cài đặt > Xuất student.json) không bắt buộc.%n%nPhần mềm đã kèm sẵn .NET, không cần cài thêm. Tài khoản học sinh nên là tài khoản thường (không phải admin).
FinishedLabel=Đã cài xong [name].%n%nQLPM tự chạy mỗi khi học sinh đăng nhập và tự tìm máy giáo viên của phòng.

[Code]
var
  ConfigPage: TWizardPage;
  FileEdit, RoomEdit, FpEdit: TNewEdit;
  RoomList: TNewListBox;
  FindStatus: TNewStaticText;
  FoundRoom, FoundName, FoundIp, FoundFp: TArrayOfString;
  RoomsSearched: Boolean;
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

{ ───── Tìm các phòng đang mở trong mạng (find-rooms.ps1) ───── }

{ Cắt trường đầu tiên trước dấu '|' khỏi S. }
function NextField(var S: String): String;
var
  P: Integer;
begin
  P := Pos('|', S);
  if P = 0 then
  begin
    Result := S;
    S := '';
  end
  else
  begin
    Result := Copy(S, 1, P - 1);
    S := Copy(S, P + 1, Length(S));
  end;
end;

{ Chạy find-rooms.ps1, nạp kết quả vào FoundRoom/FoundName/FoundIp/FoundFp. Trả số phòng tìm thấy. }
function FindRooms(): Integer;
var
  OutFile, Line: String;
  Lines: TArrayOfString;
  I, N: Integer;
begin
  Result := 0;
  SetArrayLength(FoundRoom, 0);
  SetArrayLength(FoundName, 0);
  SetArrayLength(FoundIp, 0);
  SetArrayLength(FoundFp, 0);
  ExtractTemporaryFile('find-rooms.ps1');
  OutFile := ExpandConstant('{tmp}\phong.txt');
  DeleteFile(OutFile);
  RunSetupScript(ExpandConstant('{tmp}\find-rooms.ps1'),
    '-Port ' + IntToStr(DiscoveryPort) + ' -Seconds 2 -Out ' + PsQuote(OutFile));
  if not LoadStringsFromFile(OutFile, Lines) then Exit;
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    Line := Trim(Lines[I]);
    if Line = '' then Continue;
    N := GetArrayLength(FoundRoom);
    SetArrayLength(FoundRoom, N + 1);
    SetArrayLength(FoundName, N + 1);
    SetArrayLength(FoundIp, N + 1);
    SetArrayLength(FoundFp, N + 1);
    FoundRoom[N] := NextField(Line);
    FoundName[N] := NextField(Line);
    FoundIp[N] := NextField(Line);
    NextField(Line); { cổng TLS: Agent lấy lại khi dò }
    FoundFp[N] := NormalizeFp(NextField(Line));
    Log('Thấy phòng ' + FoundRoom[N] + ' (' + FoundName[N] + ', ' + FoundIp[N] + ')');
  end;
  Result := GetArrayLength(FoundRoom);
end;

{ Số máy GV tìm thấy đang mở phòng Room (không phân biệt hoa thường). }
function CountRoom(const Room: String): Integer;
var
  I: Integer;
begin
  Result := 0;
  for I := 0 to GetArrayLength(FoundRoom) - 1 do
    if CompareText(FoundRoom[I], Room) = 0 then Result := Result + 1;
end;

function IndexOfRoom(const Room: String): Integer;
var
  I: Integer;
begin
  Result := -1;
  for I := 0 to GetArrayLength(FoundRoom) - 1 do
    if CompareText(FoundRoom[I], Room) = 0 then
    begin
      Result := I;
      Exit;
    end;
end;

{ ───── Trang "Cấu hình phòng máy" ───── }

procedure RoomListClick(Sender: TObject);
var
  I: Integer;
begin
  I := RoomList.ItemIndex;
  if (I < 0) or (I >= GetArrayLength(FoundRoom)) then Exit;
  RoomEdit.Text := FoundRoom[I];
  FpEdit.Text := FoundFp[I];
  CfgHint := FoundIp[I];
end;

procedure FillRoomList();
var
  I, Sel: Integer;
  Item: String;
begin
  RoomList.Items.Clear;
  Sel := -1;
  for I := 0 to GetArrayLength(FoundRoom) - 1 do
  begin
    Item := FoundRoom[I] + '   —   ' + FoundName[I] + ' (' + FoundIp[I] + ')   mã ' + Copy(FoundFp[I], 1, 4) + ' ' + Copy(FoundFp[I], 5, 4);
    if CountRoom(FoundRoom[I]) > 1 then Item := Item + '   [TRÙNG TÊN PHÒNG]';
    RoomList.Items.Add(Item);
    if (Sel < 0) and (CompareText(FoundRoom[I], RoomEdit.Text) = 0) and
       (((FpEdit.Text = '') and (CountRoom(FoundRoom[I]) = 1)) or (CompareText(FoundFp[I], NormalizeFp(FpEdit.Text)) = 0)) then Sel := I;
  end;
  { Chưa có cấu hình nào và mạng chỉ có một phòng đang mở: chọn sẵn phòng đó. }
  if (Sel < 0) and (GetArrayLength(FoundRoom) = 1) and (CfgRoom = '') then Sel := 0;
  if Sel >= 0 then
  begin
    RoomList.ItemIndex := Sel;
    RoomListClick(RoomList);
  end;
  if GetArrayLength(FoundRoom) = 0 then
    FindStatus.Caption := 'Không thấy phòng nào đang mở. Máy giáo viên đang tắt thì gõ tên phòng bên dưới và để trống vân tay.'
  else
    FindStatus.Caption := 'Thấy ' + IntToStr(GetArrayLength(FoundRoom)) + ' phòng đang mở. Bấm chọn phòng của máy này:';
end;

procedure SearchRooms();
begin
  FindStatus.Caption := 'Đang tìm các phòng đang mở trong mạng...';
  RoomList.Items.Clear;
  WizardForm.Refresh;
  FindRooms();
  RoomsSearched := True;
  FillRoomList();
end;

procedure SearchClick(Sender: TObject);
begin
  SearchRooms();
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = ConfigPage.ID) and not RoomsSearched then SearchRooms();
end;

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
      RoomList.ItemIndex := -1;
      RoomEdit.Text := CfgRoom;
      FpEdit.Text := CfgFp;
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

{ Gõ tên phòng khác phòng đang chọn trong danh sách: bỏ vân tay đã tự điền (máy sẽ tự ghép với máy GV của phòng mới). }
procedure RoomEditChange(Sender: TObject);
var
  I: Integer;
begin
  I := RoomList.ItemIndex;
  if (I >= 0) and (I < GetArrayLength(FoundRoom)) and (CompareText(Trim(RoomEdit.Text), FoundRoom[I]) <> 0) then
  begin
    RoomList.ItemIndex := -1;
    FpEdit.Text := '';
    CfgHint := '';
  end;
end;

procedure InitializeWizard();
var
  W, Y: Integer;
  Browse, Search: TNewButton;
  Lbl: TNewStaticText;
begin
  ConfigPage := CreateCustomPage(wpWelcome, 'Chọn phòng máy',
    'Chọn phòng của máy này trong danh sách các phòng đang mở, hoặc gõ tên phòng.');
  W := ConfigPage.SurfaceWidth;
  Y := 0;

  FindStatus := AddLabel('Đang tìm các phòng đang mở trong mạng...', Y + ScaleY(4));
  Search := TNewButton.Create(ConfigPage);
  Search.Parent := ConfigPage.Surface;
  Search.Caption := 'Tìm lại';
  Search.Left := W - ScaleX(88);
  Search.Top := Y;
  Search.Width := ScaleX(88);
  Search.Height := ScaleY(23);
  Search.OnClick := @SearchClick;

  Y := Y + ScaleY(27);
  RoomList := TNewListBox.Create(ConfigPage);
  RoomList.Parent := ConfigPage.Surface;
  RoomList.Top := Y;
  RoomList.Left := 0;
  RoomList.Width := W;
  RoomList.Height := ScaleY(72);
  RoomList.OnClick := @RoomListClick;

  Y := Y + ScaleY(80);
  AddLabel('Tên phòng:', Y);
  RoomEdit := AddEdit(Y + ScaleY(18), ScaleX(150));
  RoomEdit.Text := CfgRoom;
  if RoomEdit.Text = '' then RoomEdit.Text := 'PHONG-1';
  RoomEdit.OnChange := @RoomEditChange;
  Lbl := AddLabel('Vân tay máy giáo viên (tự điền khi chọn phòng):', Y);
  Lbl.Left := ScaleX(162);
  FpEdit := AddEdit(Y + ScaleY(18), W - ScaleX(162));
  FpEdit.Left := ScaleX(162);
  FpEdit.Text := CfgFp;

  Y := Y + ScaleY(48);
  Lbl := AddLabel('Hoặc dùng file student.json xuất từ Console (không bắt buộc):', Y);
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

  Y := Y + ScaleY(46);
  Lbl := AddLabel('Để trống vân tay khi máy giáo viên đang tắt: máy học sinh tự ghép với máy giáo viên đang mở đúng tên phòng '
    + '(lần đầu, chỉ khi trong mạng có duy nhất một máy mở phòng đó). Giáo viên vẫn phải bấm Duyệt máy trên Console.', Y);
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
    CfgFp := NormalizeFp(FpEdit.Text);
  end;
  Result := '';
  if CfgRoom = '' then
    Result := 'Chưa có tên phòng. Chọn phòng trong danh sách hoặc gõ tên phòng (giống tên phòng mở trên Console giáo viên).'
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
  else if CfgHint <> '' then HostText := 'tự dò (hiện ở ' + CfgHint + ')'
  else HostText := 'tự dò trong mạng';
  if CfgFp = '' then FpText := 'chưa có: tự ghép với máy giáo viên duy nhất đang mở phòng ' + CfgRoom
  else FpText := CfgFp;
  Result := 'Phòng máy:' + NewLine + Space + CfgRoom + NewLine + NewLine
    + 'Vân tay máy giáo viên:' + NewLine + Space + FpText + NewLine + NewLine
    + 'Máy giáo viên:' + NewLine + Space + HostText + NewLine + NewLine
    + 'Cài vào:' + NewLine + Space + ExpandConstant('{app}') + NewLine + NewLine
    + 'Sẽ tạo:' + NewLine + Space + 'Dịch vụ QLPM Helper (LocalSystem), tác vụ chạy QLPM Agent khi đăng nhập,' + NewLine
    + Space + 'luật tường lửa cho Agent (mọi loại mạng, chỉ dải IP nội bộ).';
end;

{ Cài im lặng không có vân tay: dò phòng một lần. Không ghi tên phòng: mạng chỉ có một phòng đang mở thì lấy phòng đó,
  không thì PHONG-1. Phòng đã chọn có đúng một máy GV đang mở thì lấy luôn vân tay (không phải chờ Helper ghép). }
procedure SilentPickRoom();
var
  I: Integer;
begin
  if CfgFp <> '' then Exit;
  FindRooms();
  if CfgRoom = '' then
  begin
    if GetArrayLength(FoundRoom) = 1 then CfgRoom := FoundRoom[0] else CfgRoom := 'PHONG-1';
  end;
  if CountRoom(CfgRoom) = 1 then
  begin
    I := IndexOfRoom(CfgRoom);
    CfgFp := FoundFp[I];
    CfgHint := FoundIp[I];
    Log('Cài im lặng: phòng ' + CfgRoom + ', máy GV ' + FoundName[I] + ' (' + CfgHint + ')');
  end
  else
    Log('Cài im lặng: phòng ' + CfgRoom + ' chưa có vân tay GV (' + IntToStr(CountRoom(CfgRoom)) + ' máy GV đang mở), Helper sẽ tự ghép.');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if WizardSilent() then SilentPickRoom();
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
    WizardForm.StatusLabel.Caption := 'Đang tạo dịch vụ, tường lửa và dò thử máy giáo viên...';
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
