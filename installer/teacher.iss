; Teacher PC installer: teacher app + ffmpeg (captures and compresses the screen once) + firewall + autostart.
; Works on Windows 7 SP1 → 11 (32- and 64-bit), fully offline.
;
; Asks one question (the class password) and writes class.json next to itself, so that copying the
; whole folder to a USB stick lets every student installer run without any question.
; A student agent installed on this PC by mistake is removed first, without asking for its password.

#include "common.iss"

[Setup]
AppId={{A3F09C61-2D4B-4C77-8E15-3B9D6A0F7E22}
AppName={cm:TeacherAppName}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=MyClassRoom
DefaultDirName={autopf}\TeacherHelper\Teacher
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
PrivilegesRequired=admin
; 32-bit Windows too; 64-bit PCs still install in 64-bit mode (same folder as before)
ArchitecturesAllowed=x86compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Let Windows 7 RTM start so CheckWindows7SP1 (common.iss) shows a clear SP1 message instead of a generic OS error.
MinVersion=6.1
OutputDir=..\dist
OutputBaseFilename=MyClassRoom-Teacher-Setup{#SetupSuffix}
SetupIconFile=..\assets\teacher.ico
UninstallDisplayIcon={app}\TeacherHelper.Teacher.exe
UninstallDisplayName={cm:TeacherAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; The old version is closed in PrepareToInstall: no "applications in use" page.
CloseApplications=no

[Files]
Source: "..\publish\teacher\TeacherHelper.Teacher.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\publish\teacher\TeacherHelper.Teacher.exe.config"; DestDir: "{app}"; Flags: ignoreversion
; ffmpeg matching Windows: tools\x86 holds the 32-bit build (build-ffmpeg.sh from a MINGW32 shell)
Source: "tools\ffmpeg.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: Is64BitInstallMode
Source: "tools\x86\ffmpeg.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: not Is64BitInstallMode
Source: "..\THIRD-PARTY.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
; "تجميد قاعتي": sent to the student PCs from the power menu (add-on), never run on this PC
Source: "tools\FreezSetup.exe"; DestDir: "{app}"; Flags: ignoreversion
#ifdef Win7
; Only used before installing .NET on Windows 7 (common.iss AddMicrosoftRoots)
Source: "certs\*.cer"; Flags: dontcopy
#endif
; Ready-made quizzes: never overwritten (the teacher may have changed them) and kept on uninstall.
Source: "..\quiz\*.quiz"; DestDir: "{commonappdata}\TeacherHelper\quizzes"; Flags: onlyifdoesntexist uninsneveruninstall
; ...except these two when they are still exactly as shipped up to 1.3.80 (questions about CRT, CD, ball mouse replaced).
Source: "..\quiz\02 - تجميع الحاسوب 1.quiz"; DestDir: "{commonappdata}\TeacherHelper\quizzes"; Flags: ignoreversion uninsneveruninstall; Check: IsOldQuiz('02 - تجميع الحاسوب 1.quiz', 'fd3f4a3bef510194f5322ca145e24a492b40e4b4')
Source: "..\quiz\03 - تجميع الحاسوب 2.quiz"; DestDir: "{commonappdata}\TeacherHelper\quizzes"; Flags: ignoreversion uninsneveruninstall; Check: IsOldQuiz('03 - تجميع الحاسوب 2.quiz', '6ebafc7b3ae05ea8ed12a0efbe2bb415dfbdd48c')
Source: "..\quiz\مصادر الصور.txt"; DestDir: "{commonappdata}\TeacherHelper\quizzes"; Flags: ignoreversion uninsneveruninstall

[Dirs]
; Every account of the PC can add and change quizzes here (the program runs without administrator rights).
Name: "{commonappdata}\TeacherHelper\quizzes"; Permissions: users-modify; Flags: uninsneveruninstall

[InstallDelete]
; Shortcuts of the old name (مساعد الأستاذ, up to 1.3.27)
Type: files; Name: "{autodesktop}\مساعد الأستاذ.lnk"
Type: files; Name: "{autoprograms}\مساعد الأستاذ.lnk"
Type: files; Name: "{autoprograms}\اختبارات مساعد الأستاذ.lnk"
; The shortcuts are named in the setup's language (1.3.69+): those of another language go, one set is made again.
Type: files; Name: "{autodesktop}\قاعتي.lnk"
Type: files; Name: "{autoprograms}\قاعتي.lnk"
Type: files; Name: "{autoprograms}\اختبارات قاعتي.lnk"
Type: files; Name: "{autodesktop}\MyClassRoom.lnk"
Type: files; Name: "{autoprograms}\MyClassRoom.lnk"
Type: files; Name: "{autoprograms}\MyClassRoom quizzes.lnk"
Type: files; Name: "{autoprograms}\Tests MyClassRoom.lnk"
Type: files; Name: "{autoprograms}\Тесты MyClassRoom.lnk"

[Icons]
Name: "{autodesktop}\{cm:ShortcutName}"; Filename: "{app}\TeacherHelper.Teacher.exe"
Name: "{autoprograms}\{cm:ShortcutName}"; Filename: "{app}\TeacherHelper.Teacher.exe"
Name: "{autoprograms}\{cm:QuizzesShortcut}"; Filename: "{commonappdata}\TeacherHelper\quizzes"

[Run]
; Students connect in on TCP 47701 (control) and 47702 (personal copy of the screen stream).
; Also delete any rules by program path so duplicate/blocking "TeacherHelper.Teacher" rules created by Windows Firewall are removed.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Teacher"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=all program=""{app}\TeacherHelper.Teacher.exe"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TeacherHelper Teacher"" dir=in action=allow program=""{app}\TeacherHelper.Teacher.exe"" profile=any enable=yes"; Flags: runhidden
; Leftover of version 1.0
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Sunshine"""; Flags: runhidden
Filename: "{app}\TeacherHelper.Teacher.exe"; Parameters: "--register-autostart"; Flags: runasoriginaluser waituntilterminated
Filename: "{app}\TeacherHelper.Teacher.exe"; Flags: nowait runasoriginaluser

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM TeacherHelper.Teacher.exe"; Flags: runhidden; RunOnceId: "KillTeacher"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM ffmpeg.exe"; Flags: runhidden; RunOnceId: "KillFfmpeg"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Teacher"""; Flags: runhidden; RunOnceId: "DeleteFirewall"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=all program=""{app}\TeacherHelper.Teacher.exe"""; Flags: runhidden; RunOnceId: "DeleteFirewallProgram"

[Code]
var
  ClassPage: TInputQueryWizardPage;

{ The installed quiz is the one an earlier setup put there, untouched by the teacher. }
function IsOldQuiz(Name, Sha1: String): Boolean;
var
  Path: String;
begin
  Path := ExpandConstant('{commonappdata}\TeacherHelper\quizzes\') + Name;
  Result := False;
  if FileExists(Path) then
    try
      Result := CompareText(GetSHA1OfFile(Path), Sha1) = 0;
    except
      Log('Quiz not readable: ' + GetExceptionMessage);
    end;
end;

function InitializeSetup: Boolean;
begin
  Result := CheckDotNet;
end;

procedure InitializeWizard;
var
  Password, Host: String;
begin
  Password := ExpandConstant('{param:password|}');
  if Password = '' then
    if not ReadClassFile(SetupFolderClassFile, Password, Host) then
      Password := 'tp';

  ClassPage := CreateInputQueryPage(wpWelcome, CustomMessage('ClassSettings'), CustomMessage('ClassPasswordTitle'),
    CustomMessage('TeacherClassPrompt'));
  ClassPage.Add(CustomMessage('ClassPasswordLabel'), False);
  ClassPage.Values[0] := Password;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = ClassPage.ID) and (Trim(ClassPage.Values[0]) = '') then
  begin
    MsgBox(CustomMessage('ClassPasswordRequired'), mbError, MB_OK);
    Result := False;
  end
  else if (CurPageID = ClassPage.ID) and (Length(Trim(ClassPage.Values[0])) > ShortPasswordLength) then
    { Suppressible: a silent install (/SUPPRESSMSGBOXES) keeps the password it was given instead of waiting here. }
    Result := SuppressibleMsgBox(FmtMessage(CustomMessage('LongPassword'), [IntToStr(ShortPasswordLength)]),
      mbConfirmation, MB_YESNO, IDYES) = IDYES;
end;

{ The student agent installed on this PC by mistake: removed silently. On a first install the teacher program is not
  registered yet, so the student uninstaller still wants the class password: the one it was installed with. }
procedure RemoveStudentAgent;
var
  Uninstaller, Password, Teacher: String;
  Code, I: Integer;
begin
  if not RegQueryStringValue(HKLM, StudentUninstallKey, 'UninstallString', Uninstaller) then Exit;
  WizardForm.StatusLabel.Caption := CustomMessage('RemovingStudentHere');
  if not ReadClassFile(ExpandConstant('{commonappdata}\TeacherHelper\' + ClassFileName), Password, Teacher) then
    Password := 'tp';
  Exec(RemoveQuotes(Uninstaller), '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /password="' + Password + '"', '', SW_HIDE,
    ewWaitUntilTerminated, Code);
  { The uninstaller finishes from a copy of itself in TEMP: wait for its entry to go, up to about 30 seconds. }
  for I := 1 to 60 do
  begin
    if not RegKeyExists(HKLM, StudentUninstallKey) then Break;
    Sleep(500);
  end;
  if RegKeyExists(HKLM, StudentUninstallKey) then
    Log('Student agent still installed, uninstaller exit code ' + IntToStr(Code))
  else
    Log('Student agent removed');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  RemoveStudentAgent;
  if not (StopProgram('TeacherHelper.Teacher.exe') and StopProgram('ffmpeg.exe')) then
  begin
    Result := CustomMessage('TeacherStopFailed');
    Exit;
  end;
  if not InstallDotNetIfNeeded then
    Result := CustomMessage('DotNetFailed');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Password: String;
  Code: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    Password := Trim(ClassPage.Values[0]);
    WriteMachineClassFile(Password, '');
    { The language picked in this setup: the program's first language (a choice made in its settings wins). }
    if not WizardSilent then WriteLanguageFile(ActiveLanguage);
    { For the student installers; ignored if the setup runs from a read-only place. }
    try
      WriteClassJson(SetupFolderClassFile, Password, '', ActiveLanguage);
    except
      Log('Could not write class.json next to the setup: ' + GetExceptionMessage);
    end;
    { The teacher's public key into that file (and the package's other folder), by the teacher program: the key
      belongs to the teacher's Windows account, hence "original user". }
    if not ExecAsOriginalUser(ExpandConstant('{app}\TeacherHelper.Teacher.exe'),
      '--write-class-key "' + SetupFolderClassFile + '"', '', SW_HIDE, ewWaitUntilTerminated, Code) then
      Log('Could not add the teacher key to class.json');
  end;
end;
