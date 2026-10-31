; Shared by student.iss and teacher.iss
#define AppVersion "1.1.0"
; Offline .NET Framework installer, used only on PCs without .NET 4.5+ (Windows 7). Lives next to the setups.
#define DotNetSetup "ndp48-x86-x64-allos-enu.exe"

[Languages]
#if FileExists(CompilerPath + "Languages\Arabic.isl")
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"
#else
Name: "en"; MessagesFile: "compiler:Default.isl"
#endif

[Code]
const
  ClassFileName = 'class.json';

function JsonEscape(S: String): String;
begin
  StringChangeEx(S, '\', '\\', True);
  StringChangeEx(S, '"', '\"', True);
  Result := S;
end;

{ Minimal reader for the flat class.json we write ourselves: returns the string value of Key, or ''. }
function JsonValue(Json, Key: String): String;
var
  P: Integer;
  C: String;
begin
  Result := '';
  P := Pos('"' + Key + '"', Json);
  if P = 0 then Exit;
  Json := Copy(Json, P + Length(Key) + 2, MaxInt);
  P := Pos('"', Json);
  if P = 0 then Exit;
  Json := Copy(Json, P + 1, MaxInt);
  while Length(Json) > 0 do
  begin
    C := Copy(Json, 1, 1);
    if C = '"' then Exit;
    if C = '\' then
    begin
      Json := Copy(Json, 2, MaxInt);
      C := Copy(Json, 1, 1);
    end;
    Result := Result + C;
    Json := Copy(Json, 2, MaxInt);
  end;
end;

{ Reads class.json; False when the file does not exist or has no password. }
function ReadClassFile(FileName: String; var Password, TeacherHost: String): Boolean;
var
  Lines: TArrayOfString;
  I: Integer;
  Json: String;
begin
  Result := False;
  if not FileExists(FileName) then Exit;
  if not LoadStringsFromFile(FileName, Lines) then Exit;
  Json := '';
  for I := 0 to GetArrayLength(Lines) - 1 do
    Json := Json + Lines[I];
  Password := JsonValue(Json, 'ClassPassword');
  if Password = '' then Password := JsonValue(Json, 'classPassword'); { files written by version 1.0 }
  TeacherHost := JsonValue(Json, 'TeacherHost');
  if TeacherHost = '' then TeacherHost := JsonValue(Json, 'teacherHost');
  Result := Password <> '';
end;

procedure WriteClassJson(FileName, Password, TeacherHost: String);
var
  Json: String;
  Lines: TArrayOfString;
begin
  Json := '{ "ClassPassword": "' + JsonEscape(Password) + '"';
  if Trim(TeacherHost) <> '' then
    Json := Json + ', "TeacherHost": "' + JsonEscape(Trim(TeacherHost)) + '"';
  Json := Json + ' }';
  SetArrayLength(Lines, 1);
  Lines[0] := Json;
  SaveStringsToUTF8File(FileName, Lines, False);
end;

{ %ProgramData%\TeacherHelper\class.json, read by both programs. }
procedure WriteMachineClassFile(Password, TeacherHost: String);
var
  Dir: String;
begin
  Dir := ExpandConstant('{commonappdata}\TeacherHelper');
  ForceDirectories(Dir);
  WriteClassJson(Dir + '\' + ClassFileName, Password, TeacherHost);
end;

{ class.json next to the setup program (USB stick), if there is one. }
function SetupFolderClassFile: String;
begin
  Result := ExpandConstant('{src}\' + ClassFileName);
end;

procedure KillProcess(ExeName: String);
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ' + ExeName, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

{ .NET Framework 4.5 or newer: built into Windows 8 / 8.1 / 10 / 11; Windows 7 may need it. }
function DotNet45Installed: Boolean;
var
  Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release)
    and (Release >= 378389);
end;

function DotNetSetupPath: String;
begin
  Result := ExpandConstant('{src}\{#DotNetSetup}');
end;

{ Refuses to continue when .NET is missing and its installer is not next to the setup (no Internet in class). }
function CheckDotNet: Boolean;
begin
  Result := DotNet45Installed or FileExists(DotNetSetupPath);
  if not Result then
    SuppressibleMsgBox('هذا الحاسوب يحتاج .NET Framework 4.5 أو أحدث.' + #13#10#13#10 +
      'ضع الملف {#DotNetSetup} بجانب هذا المثبّت ثم أعد المحاولة.', mbError, MB_OK, IDOK);
end;

{ Installs .NET from the file next to the setup; returns False if that failed. }
function InstallDotNetIfNeeded: Boolean;
var
  Code: Integer;
begin
  Result := True;
  if DotNet45Installed then Exit;
  WizardForm.StatusLabel.Caption := 'تثبيت .NET Framework (قد يستغرق بضع دقائق)...';
  Exec(DotNetSetupPath, '/q /norestart', '', SW_SHOW, ewWaitUntilTerminated, Code);
  Log('.NET Framework setup exit code: ' + IntToStr(Code));
  Result := DotNet45Installed;
end;