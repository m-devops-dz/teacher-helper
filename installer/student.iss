; Student PC installer: agent + ffplay (shows the teacher's screen) + firewall + start at logon for every user.
; Works on Windows 7 SP1 → 11 (64-bit), fully offline.
;
; Designed for 15 PCs: put class.json (written by the teacher installer) next to this setup on the USB stick,
; then on each PC: double-click -> "Yes" on the Windows prompt -> done. No page, no question.
; Without class.json a single page asks for the class password.
; Windows 7 without .NET 4.5+: ndp48-x86-x64-allos-enu.exe must also be next to the setup.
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
MinVersion=6.1sp1
OutputDir=..\dist
OutputBaseFilename=TeacherHelper-Student-Setup
SetupIconFile=..\assets\student.ico
UninstallDisplayIcon={app}\TeacherHelper.Student.exe
UninstallDisplayName=مساعد الأستاذ - التلميذ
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
Source: "tools\ffplay.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY.txt"; DestDir: "{app}"; Flags: ignoreversion

[Run]
; One rule for the agent: discovery beacons (UDP 47700) and the class-wide screen stream (multicast UDP 47710).
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Student"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TeacherHelper Student"" dir=in action=allow program=""{app}\TeacherHelper.Student.exe"" enable=yes"; Flags: runhidden
; The agent registers its own scheduled task (Task Scheduler API): stripped-down Windows 7 builds have no PowerShell.
Filename: "{app}\TeacherHelper.Student.exe"; Parameters: "--register-task"; StatusMsg: "تسجيل التشغيل التلقائي..."; Flags: waituntilterminated
; Start the agent right away (no "Finish" page to click), through the task so it runs as the signed-in user, not elevated.
Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""TeacherHelper Student"""; Flags: runhidden

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""TeacherHelper Student"" /F"; Flags: runhidden; RunOnceId: "DeleteTask"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM TeacherHelper.Student.exe"; Flags: runhidden; RunOnceId: "KillAgent"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM ffplay.exe"; Flags: runhidden; RunOnceId: "KillPlayer"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Student"""; Flags: runhidden; RunOnceId: "DeleteFirewall"

[Code]
var
  ClassPage: TInputQueryWizardPage;
  KnownPassword, KnownTeacher: String;

{ Password from the command line, else class.json next to the setup, else the one already installed (upgrade). }
procedure FindClassSettings;
begin
  KnownPassword := ExpandConstant('{param:password|}');
  KnownTeacher := ExpandConstant('{param:teacher|}');
  if KnownPassword <> '' then Exit;
  if ReadClassFile(SetupFolderClassFile, KnownPassword, KnownTeacher) then Exit;
  ReadClassFile(ExpandConstant('{commonappdata}\TeacherHelper\' + ClassFileName), KnownPassword, KnownTeacher);
end;

function InitializeSetup: Boolean;
begin
  Result := CheckDotNet;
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
  Result := '';
  KillProcess('TeacherHelper.Student.exe');
  KillProcess('ffplay.exe');
  if not InstallDotNetIfNeeded then
    Result := 'تعذر تثبيت .NET Framework. أعد تشغيل الحاسوب ثم أعد المحاولة.';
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
