; Student PC installer: agent + ffplay (shows the teacher's screen) + ffmpeg (sends this screen when the teacher
; watches it) + firewall + start at logon for every user.
; Works on Windows 7 SP1 → 11 (32- and 64-bit), fully offline.
;
; Designed for 15 PCs: put class.json (written by the teacher installer) next to this setup on the USB stick,
; then on each PC: double-click -> "Yes" on the Windows prompt -> done. No page, no question.
; password.txt (the class password alone, written in Notepad) can be used instead of class.json, or with it: it wins.
; Without either, a single page asks for the class password.
; Windows 7 without .NET 4.5+: use MyClassRoom-Student-Setup-Win7.exe (build.ps1, /DWin7) with
; ndp48-x86-x64-allos-enu.exe next to it; it also adds the Microsoft roots the .NET installer needs offline.
; Fully silent alternative: MyClassRoom-Student-Setup.exe /VERYSILENT /password=CLASS_PASSWORD [/teacher=IP]
;
; Later versions are installed from the teacher app ("update the student program"). The agent runs as administrator
; for students whose account is an administrator (see StudentTask), which updates and full remote control need.
;
; Uninstalling asks for the class password (students must not remove the agent). With the original setup:
; MyClassRoom-Student-Setup.exe /uninstall takes it from password.txt or class.json next to the setup (or /password=...).
; That is why the installers recommend a short class password (3 characters, like the default "tp").
;
; Never on the teacher's PC: this setup refuses to run there, and the teacher setup removes an agent installed by
; mistake (no password asked when the teacher program is installed).

#include "common.iss"

[Setup]
AppId={{6C1E2F4A-5B7D-4E8F-9A21-7D3C5B8E4F10}
AppName={cm:StudentAppName}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=MyClassRoom
DefaultDirName={autopf}\TeacherHelper\Student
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
OutputBaseFilename=MyClassRoom-Student-Setup{#SetupSuffix}
; The teacher app checks this before sending a setup to the students.
VersionInfoOriginalFileName=MyClassRoom-Student-Setup.exe
SetupIconFile=..\assets\student.ico
UninstallDisplayIcon={app}\TeacherHelper.Student.exe
UninstallDisplayName={cm:StudentAppName}
; Each PC: no language question (one click less on 15 PCs); the language comes from class.json, see CurStepChanged.
ShowLanguageDialog=no
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; The old version is closed in PrepareToInstall: no "applications in use" page (one more click per PC).
CloseApplications=no
WizardSizePercent=100

[InstallDelete]
; Version 1.0 registered the task with this PowerShell script
Type: files; Name: "{app}\student-task.ps1"

[Files]
Source: "..\publish\student\TeacherHelper.Student.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\publish\student\TeacherHelper.Student.exe.config"; DestDir: "{app}"; Flags: ignoreversion
; ffplay/ffmpeg matching Windows: tools\x86 holds the 32-bit build (build-ffmpeg.sh from a MINGW32 shell)
Source: "tools\ffplay.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: Is64BitInstallMode
Source: "tools\ffmpeg.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: Is64BitInstallMode
Source: "tools\x86\ffplay.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: not Is64BitInstallMode
Source: "tools\x86\ffmpeg.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: not Is64BitInstallMode
Source: "tools\dfctl.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
#ifdef Win7
; Only used before installing .NET on Windows 7 (common.iss AddMicrosoftRoots)
Source: "certs\*.cer"; Flags: dontcopy
#endif

[Icons]
Name: "{usersendto}\إرسال إلى الأستاذ"; Filename: "{app}\TeacherHelper.Student.exe"; Parameters: "--send-to"; WorkingDir: "{app}"; IconFilename: "{app}\TeacherHelper.Student.exe"

[Registry]
; No "Switch user" on the Ctrl+Alt+Del screen or in the Start menu. Machine-wide, so the installer sets it (the agent
; is not elevated); left alone when the administrator already chose a value, removed on uninstall otherwise.
Root: HKLM; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"; ValueType: dword; ValueName: "HideFastUserSwitching"; ValueData: 1; Flags: uninsdeletevalue; Check: not HideFastUserSwitchingSet
; The agent at every sign-in, in every session: the seats of a multiseat PC too (the task's logon trigger is skipped
; while another seat's agent runs). Windows starts it, without elevation; the task's administrator agent wins (App.TakeInstance).
Root: HKLM; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "TeacherHelper Student"; ValueData: """{app}\TeacherHelper.Student.exe"" --logon"; Flags: uninsdeletevalue

[Run]
; One rule for the agent: discovery beacons (UDP 47700) and the class-wide screen stream (multicast UDP 47710).
; Also delete any rules by program path so duplicate/blocking "TeacherHelper.Student" rules created by Windows Firewall are removed.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Student"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=all program=""{app}\TeacherHelper.Student.exe"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TeacherHelper Student"" dir=in action=allow program=""{app}\TeacherHelper.Student.exe"" profile=any enable=yes"; Flags: runhidden
; The agent registers its own scheduled task (Task Scheduler API): stripped-down Windows 7 builds have no PowerShell.
Filename: "{app}\TeacherHelper.Student.exe"; Parameters: "--register-task{code:AdminKeyArg}"; StatusMsg: "{cm:RegisteringAutostart}"; Flags: waituntilterminated
; Disabled during an upgrade (PrepareToInstall); re-registering enables it, this covers a failed registration.
Filename: "{sys}\schtasks.exe"; Parameters: "/Change /TN ""TeacherHelper Student"" /ENABLE"; Flags: runhidden
; Start the agent right away (no "Finish" page to click), in the session that runs this setup: the administrator seat for
; a remote update (the agent that started the setup), the person who installed it otherwise ("original user": not
; elevated; for an administrator account the task's elevated agent replaces it within a minute). Not "schtasks /Run":
; on a multiseat PC Windows may run it in another seat's session, and that instance keeps the task from restarting
; the administrator seat's agent.
Filename: "{app}\TeacherHelper.Student.exe"; Flags: nowait runasoriginaluser

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""TeacherHelper Student"" /F"; Flags: runhidden; RunOnceId: "DeleteTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""TeacherHelper Policies"" /F"; Flags: runhidden; RunOnceId: "DeletePolicyTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""TeacherHelper DeepFreeze"" /F"; Flags: runhidden; RunOnceId: "DeleteDeepFreezeTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""TeacherHelper Admin"" /F"; Flags: runhidden; RunOnceId: "DeleteAdminTask"
; Versions 1.3.5-1.3.7 only (removed on install since); kept for PCs uninstalled straight from those versions.
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""TeacherHelper Sessions"" /F"; Flags: runhidden; RunOnceId: "DeleteSessionsTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""TeacherHelper Upgrade"" /F"; Flags: runhidden; RunOnceId: "DeleteUpgradeTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""TeacherHelper Input"" /F"; Flags: runhidden; RunOnceId: "DeleteInputTask"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM TeacherHelper.Student.exe"; Flags: runhidden; RunOnceId: "KillAgent"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM ffplay.exe"; Flags: runhidden; RunOnceId: "KillPlayer"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM ffmpeg.exe"; Flags: runhidden; RunOnceId: "KillSender"
; Gives back Task Manager and the Ctrl+Alt+Del options on every account (only what the agent itself turned off).
Filename: "{app}\TeacherHelper.Student.exe"; Parameters: "--clear-restrictions"; Flags: waituntilterminated; RunOnceId: "ClearRestrictions"
Filename: "{app}\TeacherHelper.Student.exe"; Parameters: "--clear-sendto"; Flags: waituntilterminated; RunOnceId: "ClearSendTo"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Student"""; Flags: runhidden; RunOnceId: "DeleteFirewall"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=all program=""{app}\TeacherHelper.Student.exe"""; Flags: runhidden; RunOnceId: "DeleteFirewallProgram"

[UninstallDelete]
; Setups copied by the "TeacherHelper Upgrade" task
Type: filesandordirs; Name: "{commonappdata}\TeacherHelper\upgrade-*"
; Setups copied by the "TeacherHelper Admin" task (updates on standard accounts)
Type: filesandordirs; Name: "{app}\upgrade"

[Code]
var
  ClassPage: TInputQueryWizardPage;
  KnownPassword, KnownTeacher: String;

{ Password from the command line, else password.txt next to the setup, else class.json next to the setup, else the
  one already installed (upgrade). The teacher's IP, if any, still comes from class.json. }
{ [Run] "--register-task": the teacher's public key from the class.json next to the setup, stored on this PC by the
  agent (HKLM). No class.json there (password.txt only, or an update sent by the teacher): the key installed before
  stays. }
function AdminKeyArg(Param: String): String;
var
  Key: String;
begin
  Key := ReadClassAdminKey(SetupFolderClassFile);
  if Key = '' then Result := '' else Result := ' --admin-key=' + Key;
end;

procedure FindClassSettings;
var
  FilePassword, Ignored: String;
begin
  KnownPassword := ExpandConstant('{param:password|}');
  KnownTeacher := ExpandConstant('{param:teacher|}');
  if KnownPassword <> '' then Exit;
  if ReadPasswordFile(SetupFolderPasswordFile, FilePassword) then
  begin
    if KnownTeacher = '' then ReadClassFile(SetupFolderClassFile, Ignored, KnownTeacher);
    KnownPassword := FilePassword;
    Exit;
  end;
  if ReadClassFile(SetupFolderClassFile, KnownPassword, KnownTeacher) then Exit;
  ReadClassFile(ExpandConstant('{commonappdata}\TeacherHelper\' + ClassFileName), KnownPassword, KnownTeacher);
end;

function HideFastUserSwitchingSet: Boolean;
begin
  Result := RegValueExists(HKLM, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System', 'HideFastUserSwitching');
end;

{ "Setup.exe /uninstall": runs the installed uninstaller with the class password from password.txt or class.json next
  to the setup (or /password=...), so whoever holds the original USB stick removes the agent without typing anything. }
procedure UninstallWithSetup;
var
  Uninstaller, Password, Teacher: String;
  Code: Integer;
begin
  if not RegQueryStringValue(HKLM, StudentUninstallKey, 'UninstallString', Uninstaller) then
  begin
    SuppressibleMsgBox(CustomMessage('StudentNotInstalled'), mbInformation, MB_OK, IDOK);
    Exit;
  end;
  Password := ExpandConstant('{param:password|}');
  if Password = '' then ReadPasswordFile(SetupFolderPasswordFile, Password);
  if Password = '' then ReadClassFile(SetupFolderClassFile, Password, Teacher);
  if Password = '' then
    Exec(RemoveQuotes(Uninstaller), '', '', SW_SHOW, ewWaitUntilTerminated, Code)
  else
    Exec(RemoveQuotes(Uninstaller), '/SILENT /password="' + Password + '"', '', SW_SHOW, ewWaitUntilTerminated, Code);
end;

function HasSwitch(Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then Result := True;
end;

{ Inno Setup picks its language before any code runs (Windows' language, or the one of the previous install), and it
  cannot be changed afterwards. When the class.json next to this setup names another language, this run ends and the
  setup starts again with /LANG=<that language>, from a hidden cmd.exe that first waits for this run to close: Windows
  refuses to start (or even read) the setup's file while it runs. Elevated like this run, so no second Windows
  prompt. Not when silent (nothing to read; language.txt still comes from class.json). True when restarting. }
function RestartInClassLanguage: Boolean;
var
  Language, Params, P: String;
  I, Code: Integer;
begin
  Result := False;
  if WizardSilent or (ExpandConstant('{param:LANG|}') <> '') then Exit;
  Language := ReadClassLanguage(SetupFolderClassFile);
  if (Language = '') or (Language = ActiveLanguage) then Exit;
  if (Language <> 'ar') and (Language <> 'fr') and (Language <> 'en') and (Language <> 'ru') then Exit;
  Params := '';
  for I := 1 to ParamCount do
  begin
    P := ParamStr(I);
    { Setup's own switches between its two processes }
    if (Pos('/SL5=', Uppercase(P)) = 1) or (Pos('/SPAWNWND=', Uppercase(P)) = 1) or
       (Pos('/FIRSTWND=', Uppercase(P)) = 1) then Continue;
    Params := Params + ' "' + P + '"';
  end;
  Log('class.json language ' + Language + ', setup started in ' + ActiveLanguage + ': starting again with /LANG=' + Language);
  Result := Exec(ExpandConstant('{cmd}'), '/c ping -n 3 127.0.0.1 >nul & start "" "' + ExpandConstant('{srcexe}') +
    '" /LANG=' + Language + Params, ExpandConstant('{src}'), SW_HIDE, ewNoWait, Code);
  if not Result then Log('Could not start the setup again: ' + SysErrorMessage(Code));
end;

function InitializeSetup: Boolean;
begin
  if (not HasSwitch('/uninstall')) and RestartInClassLanguage then
  begin
    Result := False;
    Exit;
  end;
  if HasSwitch('/uninstall') then
  begin
    UninstallWithSetup;
    Result := False;
    Exit;
  end;
  if TeacherInstalled then
  begin
    SuppressibleMsgBox(CustomMessage('TeacherPcRefused'), mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;
  Result := CheckDotNet;
end;

{ When the password is already known there is nothing to ask. Inno Setup still insists on showing the
  "Ready to install" page when no other page was shown, so press its Install button automatically.
  Never when silent: Setup moves on by itself, and the queued click was then handled while PrepareToInstall waited
  on its first Exec, starting a second, nested installation before the old agent was closed and .NET installed. }
procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpReady) and (KnownPassword <> '') and not WizardSilent then
    PostMessage(WizardForm.NextButton.Handle, $00F5 { BM_CLICK }, 0, 0);
end;

procedure InitializeWizard;
begin
  FindClassSettings;
  ClassPage := CreateInputQueryPage(wpWelcome, CustomMessage('ClassSettings'), CustomMessage('ClassPasswordTitle'),
    CustomMessage('StudentClassPrompt'));
  ClassPage.Add(CustomMessage('ClassPasswordLabel'), False);
  ClassPage.Add(CustomMessage('TeacherIpLabel'), False);
  ClassPage.Values[0] := KnownPassword;
  ClassPage.Values[1] := KnownTeacher;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = ClassPage.ID) and (KnownPassword <> '');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = ClassPage.ID) and (Trim(ClassPage.Values[0]) = '') then
  begin
    MsgBox(CustomMessage('ClassPasswordRequired'), mbError, MB_OK);
    Result := False;
  end;
end;

procedure SetAgentTask(Enable: Boolean);
var
  Code: Integer;
  Switch: String;
begin
  if Enable then Switch := '/ENABLE' else Switch := '/DISABLE';
  Exec(ExpandConstant('{sys}\schtasks.exe'), '/Change /TN "TeacherHelper Student" ' + Switch, '', SW_HIDE,
    ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  { Upgrade: the task restarts the agent every minute; --register-task enables it again after the copy. }
  SetAgentTask(False);
  if not (StopProgram('TeacherHelper.Student.exe') and StopProgram('ffplay.exe') and StopProgram('ffmpeg.exe')) then
  begin
    SetAgentTask(True);
    Result := CustomMessage('StudentStopFailed');
    Exit;
  end;
  if not InstallDotNetIfNeeded then
    Result := CustomMessage('DotNetFailed');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Password: String;
begin
  if CurStep = ssPostInstall then
  begin
    Password := Trim(ClassPage.Values[0]);
    { Silent installs never show the page: fall back to the default password. }
    if Password = '' then Password := 'tp';
    WriteMachineClassFile(Password, ClassPage.Values[1]);
    { The teacher's language from the class.json next to the setup; else the setup's own (Windows' language), but
      not for an update sent by the teacher (silent): the PC already has one. }
    if ReadClassLanguage(SetupFolderClassFile) <> '' then
      WriteLanguageFile(ReadClassLanguage(SetupFolderClassFile))
    else if not WizardSilent then
      WriteLanguageFile(ActiveLanguage);
    { Closed with the class password earlier in this session: let the [Run] entry start the new agent. }
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\TeacherHelper\StudentExited');
  end;
end;

{ ---------------------------------------------------------------- uninstall: class password required }

{ Small password window (the uninstaller has no wizard pages). Returns '' when cancelled. }
function AskUninstallPassword: String;
var
  Form: TSetupForm;
  Prompt, Hint: TNewStaticText;
  Edit: TPasswordEdit;
  OkButton, CancelButton: TNewButton;
begin
  Result := '';
  Form := CreateCustomForm(ScaleX(460), ScaleY(176), False, False);
  try
    Form.Caption := CustomMessage('UninstallStudentTitle');

    Prompt := TNewStaticText.Create(Form);
    Prompt.Parent := Form;
    Prompt.Left := ScaleX(16);
    Prompt.Top := ScaleY(16);
    Prompt.Width := Form.ClientWidth - ScaleX(32);
    { Two lines when the language needs them (French and Russian are longer than Arabic) }
    Prompt.AutoSize := False;
    Prompt.WordWrap := True;
    Prompt.Height := ScaleY(32);
    Prompt.Caption := CustomMessage('UninstallPasswordPrompt');

    Edit := TPasswordEdit.Create(Form);
    Edit.Parent := Form;
    Edit.Left := ScaleX(16);
    Edit.Top := ScaleY(52);
    Edit.Width := Form.ClientWidth - ScaleX(32);

    Hint := TNewStaticText.Create(Form);
    Hint.Parent := Form;
    Hint.Left := ScaleX(16);
    Hint.Top := ScaleY(82);
    Hint.Width := Form.ClientWidth - ScaleX(32);
    Hint.AutoSize := False;
    Hint.Height := ScaleY(36);
    Hint.WordWrap := True;
    Hint.Font.Color := clGray;
    Hint.Caption := CustomMessage('UninstallHint');

    OkButton := TNewButton.Create(Form);
    OkButton.Parent := Form;
    OkButton.Caption := CustomMessage('Ok');
    OkButton.Width := ScaleX(90);
    OkButton.Height := ScaleY(26);
    OkButton.Left := Form.ClientWidth - ScaleX(16 + 90 + 8 + 90);
    OkButton.Top := ScaleY(134);
    OkButton.ModalResult := mrOk;
    OkButton.Default := True;

    CancelButton := TNewButton.Create(Form);
    CancelButton.Parent := Form;
    CancelButton.Caption := CustomMessage('Cancel');
    CancelButton.Width := ScaleX(90);
    CancelButton.Height := ScaleY(26);
    CancelButton.Left := Form.ClientWidth - ScaleX(16 + 90);
    CancelButton.Top := ScaleY(134);
    CancelButton.ModalResult := mrCancel;
    CancelButton.Cancel := True;

    Form.ActiveControl := Edit;
    if Form.ShowModal = mrOk then Result := Edit.Text;
  finally
    Form.Free;
  end;
end;

{ Students are often administrators on school PCs: removing the agent needs the class password, typed here or given
  as /password=... (silent uninstall, or "Setup.exe /uninstall" with class.json next to the setup). }
function InitializeUninstall: Boolean;
var
  Expected, Teacher, Given: String;
begin
  Result := True;
  { On the teacher's PC the agent was installed by mistake: no password (the teacher setup also removes it). }
  if TeacherInstalled then Exit;
  if not ReadClassFile(ExpandConstant('{commonappdata}\TeacherHelper\' + ClassFileName), Expected, Teacher) then
    Expected := 'tp';

  Given := ExpandConstant('{param:password|}');
  if Given = Expected then Exit;
  if Given <> '' then Log('Uninstall refused: wrong /password');

  Result := False;
  if UninstallSilent then Exit;
  repeat
    Given := AskUninstallPassword;
    if Given = '' then Exit;
    Result := Given = Expected;
    if not Result then MsgBox(CustomMessage('WrongPassword'), mbError, MB_OK);
  until Result;
end;
