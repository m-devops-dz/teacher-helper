; Shared by student.iss and teacher.iss
#define AppVersion "1.0.0"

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
  Password := JsonValue(Json, 'classPassword');
  TeacherHost := JsonValue(Json, 'teacherHost');
  Result := Password <> '';
end;

procedure WriteClassJson(FileName, Password, TeacherHost: String);
var
  Json: String;
  Lines: TArrayOfString;
begin
  Json := '{ "classPassword": "' + JsonEscape(Password) + '"';
  if Trim(TeacherHost) <> '' then
    Json := Json + ', "teacherHost": "' + JsonEscape(Trim(TeacherHost)) + '"';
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
