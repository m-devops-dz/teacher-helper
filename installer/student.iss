; Student PC installer: agent + Moonlight + firewall + start at logon for every user.
;
; Designed for 15 PCs: put class.json (written by the teacher installer) next to this setup on the USB stick,
; then on each PC: double-click -> "Yes" on the Windows prompt -> done. No page, no question.
; Without class.json a single page asks for the class password.
; Fully silent alternative: TeacherHelper-Student-Setup.exe /VERYSILENT /password=CLASS_PASSWORD [/teacher=IP]

#include "common.iss"

[Setup]
AppId={{6C1E2F4A-5B7D-4E8F-9A21-7D3C5B8E4F10}
AppName=مساعد الأستاذ - التلميذ
AppVersion={#AppVersion}
AppPublisher=Teacher Helper
DefaultDirName={autopf}\TeacherHelper\Student
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=TeacherHelper-Student-Setup
SetupIconFile=..\assets\student.ico
UninstallDisplayIcon={app}\TeacherHelper.Student.exe
UninstallDisplayName=مساعد الأستاذ - التلميذ
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; The old version is closed in PrepareToInstall: no "applications in use" page (one more click per PC).
CloseApplications=no
WizardSizePercent=100

[Files]
Source: "..\publish\student\TeacherHelper.Student.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "scripts\student-task.ps1"; DestDir: "{app}"; Flags: ignoreversion
#if FileExists(SourcePath + "tools\MoonlightSetup.exe")
Source: "tools\MoonlightSetup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
#endif
#if FileExists(SourcePath + "tools\VC_redist.x64.exe")
Source: "tools\VC_redist.x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
#endif

[Run]
; Moonlight's own setup downloads the Visual C++ runtime from the Internet; install it first so no Internet is needed.
#if FileExists(SourcePath + "tools\VC_redist.x64.exe")
Filename: "{tmp}\VC_redist.x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "تثبيت مكتبات Visual C++..."; Check: not MoonlightInstalled; Flags: waituntilterminated
#endif
#if FileExists(SourcePath + "tools\MoonlightSetup.exe")
Filename: "{tmp}\MoonlightSetup.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "تثبيت Moonlight..."; Check: not MoonlightInstalled; Flags: waituntilterminated
#endif
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Student"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TeacherHelper Student"" dir=in action=allow protocol=UDP localport=47700 program=""{app}\TeacherHelper.Student.exe"""; Flags: runhidden
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\student-task.ps1"" -Exe ""{app}\TeacherHelper.Student.exe"""; StatusMsg: "تسجيل التشغيل التلقائي..."; Flags: runhidden
; Start the agent right away (no "Finish" page to click), through the task so it runs as the signed-in user, not elevated.
Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""TeacherHelper Student"""; Flags: runhidden

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""TeacherHelper Student"" /F"; Flags: runhidden; RunOnceId: "DeleteTask"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM TeacherHelper.Student.exe"; Flags: runhidden; RunOnceId: "KillAgent"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Student"""; Flags: runhidden; RunOnceId: "DeleteFirewall"

[Code]
var
  ClassPage: TInputQueryWizardPage;
  KnownPassword, KnownTeacher: String;

function MoonlightInstalled: Boolean;
begin
  Result := FileExists(ExpandConstant('{commonpf64}\Moonlight Game Streaming\Moonlight.exe'))
    or FileExists(ExpandConstant('{commonpf32}\Moonlight Game Streaming\Moonlight.exe'));
end;

{ Password from the command line, else class.json next to the setup, else the one already installed (upgrade). }
procedure FindClassSettings;
begin
  KnownPassword := ExpandConstant('{param:password|}');
  KnownTeacher := ExpandConstant('{param:teacher|}');
  if KnownPassword <> '' then Exit;
  if ReadClassFile(SetupFolderClassFile, KnownPassword, KnownTeacher) then Exit;
  ReadClassFile(ExpandConstant('{commonappdata}\TeacherHelper\' + ClassFileName), KnownPassword, KnownTeacher);
end;

{ When the password is already known there is nothing to ask. Inno Setup still insists on showing the
  "Ready to install" page when no other page was shown, so press its Install button automatically. }
procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpReady) and (KnownPassword <> '') then
    PostMessage(WizardForm.NextButton.Handle, $00F5 { BM_CLICK }, 0, 0);
end;

procedure InitializeWizard;
begin
  FindClassSettings;
  ClassPage := CreateInputQueryPage(wpWelcome, 'إعدادات القسم', 'كلمة سر القسم',
    'أدخل نفس كلمة سر القسم المستعملة عند تثبيت برنامج الأستاذ.' + #13#10 +
    'نصيحة: ضع ملف class.json (يُنشئه مثبّت الأستاذ) بجانب هذا المثبّت ولن يُطرح هذا السؤال.');
  ClassPage.Add('كلمة سر القسم:', False);
  ClassPage.Add('عنوان IP لحاسوب الأستاذ (اختياري، اتركه فارغاً):', False);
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
    MsgBox('كلمة سر القسم مطلوبة.', mbError, MB_OK);
    Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  KillProcess('TeacherHelper.Student.exe');
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Password: String;
begin
  if CurStep = ssPostInstall then
  begin
    Password := Trim(ClassPage.Values[0]);
    { Silent installs never show the page: fall back to the default password. }
    if Password = '' then Password := 'teacher-helper';
    WriteMachineClassFile(Password, ClassPage.Values[1]);
  end;
end;
