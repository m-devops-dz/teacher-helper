; Teacher PC installer: teacher app + Sunshine (configured for the classroom) + firewall + autostart.
;
; Asks one question (the class password) and writes class.json next to itself, so that copying the
; whole folder to a USB stick lets every student installer run without any question.

#include "common.iss"

[Setup]
AppId={{A3F09C61-2D4B-4C77-8E15-3B9D6A0F7E22}
AppName=مساعد الأستاذ - الأستاذ
AppVersion={#AppVersion}
AppPublisher=Teacher Helper
DefaultDirName={autopf}\TeacherHelper\Teacher
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=TeacherHelper-Teacher-Setup
SetupIconFile=..\assets\teacher.ico
UninstallDisplayIcon={app}\TeacherHelper.Teacher.exe
UninstallDisplayName=مساعد الأستاذ - الأستاذ
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; The old version is closed in PrepareToInstall: no "applications in use" page.
CloseApplications=no

[Files]
Source: "..\publish\teacher\TeacherHelper.Teacher.exe"; DestDir: "{app}"; Flags: ignoreversion
#if FileExists(SourcePath + "tools\SunshineSetup.msi")
Source: "tools\SunshineSetup.msi"; DestDir: "{tmp}"; Flags: deleteafterinstall
#endif

[Icons]
Name: "{autodesktop}\مساعد الأستاذ"; Filename: "{app}\TeacherHelper.Teacher.exe"
Name: "{autoprograms}\مساعد الأستاذ"; Filename: "{app}\TeacherHelper.Teacher.exe"

[Run]
#if FileExists(SourcePath + "tools\SunshineSetup.msi")
Filename: "{sys}\msiexec.exe"; Parameters: "/i ""{tmp}\SunshineSetup.msi"" /qn /norestart"; StatusMsg: "تثبيت Sunshine..."; Check: SunshineSupported and not SunshineInstalled; Flags: waituntilterminated
#endif
Filename: "{app}\TeacherHelper.Teacher.exe"; Parameters: "--configure-sunshine admin ""{code:SunshinePassword}"""; StatusMsg: "إعداد Sunshine للقسم..."; Check: SunshineSupported and SunshineInstalled; Flags: waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Teacher"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TeacherHelper Teacher"" dir=in action=allow protocol=TCP localport=47701 program=""{app}\TeacherHelper.Teacher.exe"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Sunshine"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TeacherHelper Sunshine"" dir=in action=allow program=""{commonpf64}\Sunshine\sunshine.exe"""; Flags: runhidden
Filename: "{app}\TeacherHelper.Teacher.exe"; Parameters: "--register-autostart"; Flags: runasoriginaluser waituntilterminated
Filename: "{app}\TeacherHelper.Teacher.exe"; Flags: nowait runasoriginaluser

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM TeacherHelper.Teacher.exe"; Flags: runhidden; RunOnceId: "KillTeacher"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Teacher"""; Flags: runhidden; RunOnceId: "DeleteFirewall"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Sunshine"""; Flags: runhidden; RunOnceId: "DeleteFirewallSunshine"

[Code]
var
  ClassPage: TInputQueryWizardPage;
  GeneratedSunshinePassword: String;

function SunshineInstalled: Boolean;
begin
  Result := FileExists(ExpandConstant('{commonpf64}\Sunshine\sunshine.exe'));
end;

{ Current Sunshine builds need Windows 10 1809 (build 17763) or newer: on 2016 LTSB (14393) sunshine.exe
  fails with "api-ms-win-core-console-l3-2-0.dll is missing" (seen in testing). }
function SunshineSupported: Boolean;
var
  V: TWindowsVersion;
begin
  GetWindowsVersionEx(V);
  Result := V.Build >= 17763;
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  if not SunshineSupported and not WizardSilent then
    Result := MsgBox('نسخة ويندوز على هذا الحاسوب قديمة جداً لبرنامج Sunshine (يلزم ويندوز 10 إصدار 1809 أو أحدث، ويُنصح بـ 22H2 أو ويندوز 11).' + #13#10#13#10 +
      'سيعمل القفل والتنظيف، لكن «عرض شاشتي» لن يعمل على هذا الحاسوب.' + #13#10#13#10 +
      'هل تريد متابعة التثبيت؟', mbConfirmation, MB_YESNO) = IDYES;
end;

function RandomPassword: String;
var
  I: Integer;
  Chars: String;
begin
  Chars := 'abcdefghjkmnpqrstuvwxyz23456789';
  Result := '';
  for I := 1 to 12 do
    Result := Result + Chars[Random(Length(Chars)) + 1];
end;

{ Sunshine web-UI account used by the app for pairing; stored in %ProgramData%\TeacherHelper\sunshine.json. }
function SunshinePassword(Param: String): String;
begin
  Result := GeneratedSunshinePassword;
end;

procedure InitializeWizard;
var
  Password, Host: String;
begin
  GeneratedSunshinePassword := RandomPassword;
  Password := ExpandConstant('{param:password|}');
  if Password = '' then
    if not ReadClassFile(SetupFolderClassFile, Password, Host) then
      Password := 'teacher-helper';

  ClassPage := CreateInputQueryPage(wpWelcome, 'إعدادات القسم', 'كلمة سر القسم',
    'اختر كلمة سر للقسم (حروف لاتينية وأرقام). ستُحفظ في ملف class.json بجانب هذا المثبّت:' + #13#10 +
    'انسخ المجلد كاملاً إلى مفتاح USB، وسيُثبَّت برنامج التلميذ على كل حاسوب دون أي سؤال.');
  ClassPage.Add('كلمة سر القسم:', False);
  ClassPage.Values[0] := Password;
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
  KillProcess('TeacherHelper.Teacher.exe');
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Password: String;
begin
  if CurStep = ssPostInstall then
  begin
    Password := Trim(ClassPage.Values[0]);
    WriteMachineClassFile(Password, '');
    { For the student installers; ignored if the setup runs from a read-only place. }
    try
      WriteClassJson(SetupFolderClassFile, Password, '');
    except
      Log('Could not write class.json next to the setup: ' + GetExceptionMessage);
    end;
  end;
end;
