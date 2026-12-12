; Shared by student.iss and teacher.iss
; The version lives in Directory.Build.props only: build.ps1 passes it as /DAppVersion=...
#ifndef AppVersion
  #error Build with build.ps1 (it passes /DAppVersion from Directory.Build.props)
#endif
; Offline .NET Framework installer, used only on PCs without .NET 4.5+ (Windows 7). Lives next to the setups.
#define DotNetSetup "ndp48-x86-x64-allos-enu.exe"
; /DWin7 builds the "-Win7" setups: they alone install .NET (and the Microsoft roots it needs, certs\). The normal
; setups (Windows 8 → 11, and every update sent from the teacher) carry none of that and expect .NET to be there.
#ifdef Win7
  #define SetupSuffix "-Win7"
#else
  #define SetupSuffix ""
#endif

[Languages]
; Arabic first: the default when Windows speaks none of these. A setup run again (an update) keeps the language
; picked the first time (UsePreviousLanguage, on by default).
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

#include "messages.iss"

[Code]
const
  ClassFileName = 'class.json';
  { Optional: the class password alone, typed by the teacher in Notepad, next to the student setup. }
  PasswordFileName = 'password.txt';
  { Longer passwords work, but must be typed on every PC to uninstall: the installers recommend this length. }
  ShortPasswordLength = 3;
  { Inno Setup's uninstall entries of the two programs (AppId + "_is1") }
  StudentUninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6C1E2F4A-5B7D-4E8F-9A21-7D3C5B8E4F10}_is1';
  TeacherUninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{A3F09C61-2D4B-4C77-8E15-3B9D6A0F7E22}_is1';

{ The teacher program is installed: this is the teacher's PC, where the student agent does not belong. }
function TeacherInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM, TeacherUninstallKey);
end;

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

{ The teacher's public key in a class.json (added by the teacher program), '' when the file has none. }
function ReadClassAdminKey(FileName: String): String;
var
  Lines: TArrayOfString;
  I: Integer;
  Json: String;
begin
  Result := '';
  if not FileExists(FileName) then Exit;
  if not LoadStringsFromFile(FileName, Lines) then Exit;
  Json := '';
  for I := 0 to GetArrayLength(Lines) - 1 do
    Json := Json + Lines[I];
  Result := JsonValue(Json, 'AdminKey');
end;

procedure WriteClassJson(FileName, Password, TeacherHost, Language: String);
var
  Json: String;
  Lines: TArrayOfString;
begin
  Json := '{ "ClassPassword": "' + JsonEscape(Password) + '"';
  if Trim(TeacherHost) <> '' then
    Json := Json + ', "TeacherHost": "' + JsonEscape(Trim(TeacherHost)) + '"';
  { The teacher's language (1.3.69+): the student setups take it from here, so the PCs speak it before connecting. }
  if Language <> '' then
    Json := Json + ', "Language": "' + Language + '"';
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
  WriteClassJson(Dir + '\' + ClassFileName, Password, TeacherHost, '');
end;

{ The language of a class.json, '' when it has none (written before 1.3.69). }
function ReadClassLanguage(FileName: String): String;
var
  Lines: TArrayOfString;
  I: Integer;
  Json: String;
begin
  Result := '';
  if not FileExists(FileName) then Exit;
  if not LoadStringsFromFile(FileName, Lines) then Exit;
  Json := '';
  for I := 0 to GetArrayLength(Lines) - 1 do
    Json := Json + Lines[I];
  Result := JsonValue(Json, 'Language');
end;

{ %ProgramData%\TeacherHelper\language.txt: the language the programs use until another is chosen (L10n.cs). }
procedure WriteLanguageFile(Language: String);
var
  Dir: String;
begin
  if Language = '' then Exit;
  Dir := ExpandConstant('{commonappdata}\TeacherHelper');
  ForceDirectories(Dir);
  if not SaveStringToFile(Dir + '\language.txt', Language, False) then
    Log('Could not write language.txt');
end;

{ password.txt: the first non-empty line, without spaces around it. False when there is none. }
function ReadPasswordFile(FileName: String; var Password: String): Boolean;
var
  Lines: TArrayOfString;
  I: Integer;
  Line: String;
begin
  Result := False;
  if not FileExists(FileName) then Exit;
  if not LoadStringsFromFile(FileName, Lines) then Exit;
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    Line := Lines[I];
    { Notepad's UTF-8 mark, when it was not recognised as such }
    if Copy(Line, 1, 2) = #$EF#$BB then Line := Copy(Line, 4, MaxInt); { read as ANSI: 1252 and 1256 agree on these two }
    if Copy(Line, 1, 1) = #$FEFF then Line := Copy(Line, 2, MaxInt);
    Line := Trim(Line);
    if Line <> '' then
    begin
      Password := Line;
      Result := True;
      Exit;
    end;
  end;
end;

{ password.txt next to the setup program (USB stick), if there is one. }
function SetupFolderPasswordFile: String;
begin
  Result := ExpandConstant('{src}\' + PasswordFileName);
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

{ Upgrade: taskkill returns before the process is gone, and Windows keeps a running program's file locked, so the
  copy failed with "DeleteFile failed; code 5". Kills ExeName in the install folder until its old file can be deleted (it is
  copied again right after), up to about 10 seconds. False if it is still locked. }
function StopProgram(ExeName: String): Boolean;
var
  FileName: String;
  I: Integer;
begin
  FileName := ExpandConstant('{app}\') + ExeName;
  for I := 1 to 40 do
  begin
    KillProcess(ExeName);
    if not FileExists(FileName) then
    begin
      Result := True;
      Exit;
    end;
    if DeleteFile(FileName) then
    begin
      Result := True;
      Exit;
    end;
    Sleep(250);
  end;
  Log('Still locked: ' + FileName);
  Result := False;
end;

{ .NET Framework 4.5 or newer: built into Windows 8 / 8.1 / 10 / 11; Windows 7 may need it. }
function DotNet45Installed: Boolean;
var
  Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release)
    and (Release >= 378389);
end;

{ Windows 7 without SP1: .NET Framework 4.5–4.8 refuse to install on Windows 7 RTM.
  Tell the user upfront instead of letting .NET setup start and fail. }
function CheckWindows7SP1: Boolean;
var
  Ver: TWindowsVersion;
begin
  GetWindowsVersionEx(Ver);
  Result := not ((Ver.Major = 6) and (Ver.Minor = 1) and (Ver.ServicePackMajor < 1));
  if not Result then
    SuppressibleMsgBox(CustomMessage('NeedSP1'), mbError, MB_OK, IDOK);
end;

#ifdef Win7
function DotNetSetupPath: String;
begin
  Result := ExpandConstant('{src}\{#DotNetSetup}');
end;

{ Refuses to continue when .NET is missing and its installer is not next to the setup (no Internet in class). }
function CheckDotNet: Boolean;
begin
  if not CheckWindows7SP1 then
  begin
    Result := False;
    Exit;
  end;
  Result := DotNet45Installed or FileExists(DotNetSetupPath);
  if not Result then
    SuppressibleMsgBox(FmtMessage(CustomMessage('NeedDotNetFile'), ['{#DotNetSetup}']), mbError, MB_OK, IDOK);
end;
#else
{ Windows 8 and newer have .NET 4.5+; a Windows 7 PC without it needs the "-Win7" setup once. }
function CheckDotNet: Boolean;
begin
  if not CheckWindows7SP1 then
  begin
    Result := False;
    Exit;
  end;
  Result := DotNet45Installed;
  if not Result then
    SuppressibleMsgBox(FmtMessage(CustomMessage('NeedWin7Setup'), ['{#DotNetSetup}']), mbError, MB_OK, IDOK);
end;

function InstallDotNetIfNeeded: Boolean;
begin
  Result := DotNet45Installed;
end;
#endif

#ifdef Win7
{ The .NET 4.8 installer is time-stamped under "Microsoft Root Certificate Authority 2010". Windows 7 downloads
  Microsoft roots only when first needed, so an offline PC lacks it and the .NET setup fails with 0x80096005.
  Adds the 2010 and 2011 roots (certs\, [Files] dontcopy) first, the way Windows' own root update does: into the
  machine's AuthRoot store, through crypt32 in this process (running certutil -addstore looks like malware to
  antivirus heuristics). A root already there is left as it is. }
function CertOpenStore(Provider: Longint; Encoding: DWORD; CryptProv: Longint; Flags: DWORD; StoreName: String): Longint;
  external 'CertOpenStore@crypt32.dll stdcall delayload';
function CertAddEncodedCertificateToStore(Store: Longint; Encoding: DWORD; Encoded: AnsiString; EncodedLength: DWORD;
  Disposition: DWORD; Context: Longint): BOOL;
  external 'CertAddEncodedCertificateToStore@crypt32.dll stdcall delayload';
function CertCloseStore(Store: Longint; Flags: DWORD): BOOL;
  external 'CertCloseStore@crypt32.dll stdcall delayload';

procedure AddMicrosoftRoots;
var
  Name: String;
  Cert: AnsiString;
  Store, I: Longint;
begin
  { CERT_STORE_PROV_SYSTEM_W, CERT_SYSTEM_STORE_LOCAL_MACHINE }
  Store := CertOpenStore(10, 0, 0, $20000, 'AuthRoot');
  if Store = 0 then
  begin
    Log('Root certificates: cannot open the AuthRoot store, error ' + IntToStr(DLLGetLastError));
    Exit;
  end;
  for I := 0 to 1 do
  begin
    if I = 0 then Name := 'MicrosoftRootCA2010.cer' else Name := 'MicrosoftRootCA2011.cer';
    ExtractTemporaryFile(Name);
    if not LoadStringFromFile(ExpandConstant('{tmp}\') + Name, Cert) then
      Log('Root certificate ' + Name + ': cannot read it')
    { X509_ASN_ENCODING or PKCS_7_ASN_ENCODING, CERT_STORE_ADD_USE_EXISTING }
    else if CertAddEncodedCertificateToStore(Store, $10001, Cert, Length(Cert), 2, 0) then
      Log('Root certificate ' + Name + ': in AuthRoot')
    else
      Log('Root certificate ' + Name + ': not added, error ' + IntToStr(DLLGetLastError));
  end;
  CertCloseStore(Store, 0);
end;

{ Installs .NET from the file next to the setup; returns False if that failed. }
function InstallDotNetIfNeeded: Boolean;
var
  Code: Integer;
begin
  Result := True;
  if DotNet45Installed then Exit;
  WizardForm.StatusLabel.Caption := CustomMessage('InstallingDotNet');
  AddMicrosoftRoots;
  { /passive: the .NET setup shows its own progress bar (several minutes on a slow hard disk) but asks nothing. }
  Exec(DotNetSetupPath, '/passive /norestart', '', SW_SHOW, ewWaitUntilTerminated, Code);
  Log('.NET Framework setup exit code: ' + IntToStr(Code));
  Result := DotNet45Installed;
end;
#endif