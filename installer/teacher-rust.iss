; Minimal Rust Teacher PC installer (Windows 7 SP0 -> 11, zero .NET dependency, fully offline).
; Bundles 32-bit (i686) Rust Teacher + 32-bit ffmpeg.exe + ffplay.exe by default so one small installer
; runs on both 32-bit and 64-bit Windows 7 SP0 -> 11. Pass /DArch=x64 to build a 64-bit-only setup.
;
; Asks one question (the class password) and writes class.json next to itself, so copying the folder to a
; USB stick lets every student installer run without any question.

#ifndef Arch
  #define Arch "x86"
#endif

#include "common.iss"

[Setup]
AppId={{8E4B21D9-5F14-4C8A-9B33-2A7E1C4D6F05}
AppName=قاعتي - الأستاذ (Win7 SP0)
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
#if Arch == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#else
ArchitecturesAllowed=x86compatible
#endif
; Windows 7 SP0 (RTM, build 7600) and newer — no SP1 or .NET required!
MinVersion=6.1
OutputDir=..\dist
OutputBaseFilename=MyClassRoom-Teacher-Setup-Win7SP0-{#Arch}
VersionInfoOriginalFileName=MyClassRoom-Teacher-Setup.exe
SetupIconFile=..\assets\teacher.ico
UninstallDisplayIcon={app}\TeacherHelper.Teacher.exe
UninstallDisplayName=قاعتي - الأستاذ (Win7 SP0)
; The Rust programs speak Arabic only: their setups too (common.iss lists several languages).
ShowLanguageDialog=no
LanguageDetectionMethod=none
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
WizardSizePercent=100

[Files]
#if Arch == "x64"
Source: "..\publish\teacher-rust\TeacherHelper.Teacher.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "tools\ffmpeg.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "tools\ffplay.exe"; DestDir: "{app}"; Flags: ignoreversion
#else
Source: "..\publish\teacher-rust-x86\TeacherHelper.Teacher.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "tools\x86\ffmpeg.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "tools\x86\ffplay.exe"; DestDir: "{app}"; Flags: ignoreversion
#endif
Source: "..\THIRD-PARTY.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autodesktop}\قاعتي - الأستاذ"; Filename: "{app}\TeacherHelper.Teacher.exe"
Name: "{autoprograms}\قاعتي - الأستاذ"; Filename: "{app}\TeacherHelper.Teacher.exe"

[Run]
; Allow incoming student connections (TCP 47701 control, 47702 relay, 47703 files, 47704 view)
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Teacher"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=all program=""{app}\TeacherHelper.Teacher.exe"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TeacherHelper Teacher"" dir=in action=allow program=""{app}\TeacherHelper.Teacher.exe"" profile=any enable=yes"; Flags: runhidden
; Launch immediately in the current user's desktop session
Filename: "{app}\TeacherHelper.Teacher.exe"; Flags: nowait runasoriginaluser

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM TeacherHelper.Teacher.exe"; Flags: runhidden; RunOnceId: "KillTeacher"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM ffmpeg.exe"; Flags: runhidden; RunOnceId: "KillFfmpeg"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM ffplay.exe"; Flags: runhidden; RunOnceId: "KillFfplay"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Teacher"""; Flags: runhidden; RunOnceId: "DeleteFirewall"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=all program=""{app}\TeacherHelper.Teacher.exe"""; Flags: runhidden; RunOnceId: "DeleteFirewallProgram"

[Code]
var
  ClassPage: TInputQueryWizardPage;

function InitializeSetup: Boolean;
begin
  { No .NET or SP1 check: the Rust teacher console runs natively on Windows 7 SP0+ }
  Result := True;
end;

procedure InitializeWizard;
var
  Password, Host: String;
begin
  Password := ExpandConstant('{param:password|}');
  if Password = '' then
    if not ReadClassFile(SetupFolderClassFile, Password, Host) then
      if not ReadClassFile(ExpandConstant('{commonappdata}\TeacherHelper\' + ClassFileName), Password, Host) then
        Password := 'tp';

  ClassPage := CreateInputQueryPage(wpWelcome, 'إعدادات القسم', 'كلمة سر القسم',
    'اختر كلمة سر للقسم (حروف لاتينية وأرقام). ستُحفظ في ملف class.json بجانب هذا المثبّت:' + #13#10 +
    'انسخ المجلد إلى مفتاح USB، وسيُثبَّت برنامج التلميذ على كل حاسوب دون أي سؤال.' + #13#10#13#10 +
    'نصيحة: اختر كلمة سر قصيرة (3 أحرف على الأكثر، مثل tp).');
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
  Result := '';
  if not (StopProgram('TeacherHelper.Teacher.exe') and StopProgram('ffmpeg.exe') and StopProgram('ffplay.exe')) then
    Result := 'تعذر إغلاق برنامج الأستاذ القديم. أعد تشغيل الحاسوب ثم أعد المحاولة.';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Password: String;
begin
  if CurStep = ssPostInstall then
  begin
    Password := Trim(ClassPage.Values[0]);
    if Password = '' then Password := 'tp';
    WriteMachineClassFile(Password, '');
    try
      WriteClassJson(SetupFolderClassFile, Password, '', '');
    except
      Log('Could not write class.json next to setup: ' + GetExceptionMessage);
    end;
  end;
end;
