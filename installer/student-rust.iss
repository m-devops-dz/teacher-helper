; Minimal Rust Student PC installer (Windows 7 SP0 -> 11, zero .NET dependency, fully offline).
; Uses the 32-bit (i686) Rust agent + 32-bit ffplay/ffmpeg by default so one small installer runs on
; both 32-bit and 64-bit Windows 7 SP0 -> 11. Pass /DArch=x64 to build a 64-bit-only setup.
;
; Put class.json or password.txt next to this setup on the USB stick for zero-click install.
; Silent: MyClassRoom-Student-Setup-Win7SP0-x86.exe /VERYSILENT /password=CLASS_PASSWORD [/teacher=IP]

#ifndef Arch
  #define Arch "x86"
#endif

#include "common.iss"

[Setup]
AppId={{6C1E2F4A-5B7D-4E8F-9A21-7D3C5B8E4F10}
AppName=قاعتي - التلميذ (Win7 SP0)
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
#if Arch == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#else
ArchitecturesAllowed=x86compatible
#endif
; Windows 7 SP0 (RTM, build 7600) and newer — no SP1 or .NET required!
MinVersion=6.1
OutputDir=..\dist
OutputBaseFilename=MyClassRoom-Student-Setup-Win7SP0-{#Arch}
VersionInfoOriginalFileName=MyClassRoom-Student-Setup.exe
SetupIconFile=..\assets\student.ico
UninstallDisplayIcon={app}\TeacherHelper.Student.exe
UninstallDisplayName=قاعتي - التلميذ (Win7 SP0)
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
Source: "..\publish\student-rust\TeacherHelper.Student.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "tools\ffplay.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "tools\ffmpeg.exe"; DestDir: "{app}"; Flags: ignoreversion
#else
Source: "..\publish\student-rust-x86\TeacherHelper.Student.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "tools\x86\ffplay.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "tools\x86\ffmpeg.exe"; DestDir: "{app}"; Flags: ignoreversion
#endif
Source: "..\THIRD-PARTY.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{usersendto}\إرسال إلى الأستاذ"; Filename: "{app}\TeacherHelper.Student.exe"; Parameters: "--send-to"; WorkingDir: "{app}"; IconFilename: "{app}\TeacherHelper.Student.exe"

[Registry]
Root: HKLM; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"; ValueType: dword; ValueName: "HideFastUserSwitching"; ValueData: 1; Flags: uninsdeletevalue; Check: not HideFastUserSwitchingSet
; Start at logon for every Windows user (no Task Scheduler / PowerShell / .NET dependency)
Root: HKLM; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "TeacherHelper Student"; ValueData: """{app}\TeacherHelper.Student.exe"""; Flags: uninsdeletevalue

[Run]
; Firewall rule for UDP 47700 beacons and UDP 47710 multicast screen stream
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Student"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=all program=""{app}\TeacherHelper.Student.exe"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TeacherHelper Student"" dir=in action=allow program=""{app}\TeacherHelper.Student.exe"" profile=any enable=yes"; Flags: runhidden
; Start immediately in the current user's desktop session
Filename: "{app}\TeacherHelper.Student.exe"; Flags: nowait runasoriginaluser

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM TeacherHelper.Student.exe"; Flags: runhidden; RunOnceId: "KillAgent"
Filename: "{app}\TeacherHelper.Student.exe"; Parameters: "--clear-sendto"; Flags: waituntilterminated; RunOnceId: "ClearSendTo"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM ffplay.exe"; Flags: runhidden; RunOnceId: "KillPlayer"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM ffmpeg.exe"; Flags: runhidden; RunOnceId: "KillSender"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TeacherHelper Student"""; Flags: runhidden; RunOnceId: "DeleteFirewall"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=all program=""{app}\TeacherHelper.Student.exe"""; Flags: runhidden; RunOnceId: "DeleteFirewallProgram"

[Code]
var
  ClassPage: TInputQueryWizardPage;
  KnownPassword, KnownTeacher: String;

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

procedure UninstallWithSetup;
var
  Uninstaller, Password, Teacher: String;
  Code: Integer;
begin
  if not RegQueryStringValue(HKLM, StudentUninstallKey, 'UninstallString', Uninstaller) then
  begin
    SuppressibleMsgBox('برنامج التلميذ غير مثبت على هذا الحاسوب.', mbInformation, MB_OK, IDOK);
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

function InitializeSetup: Boolean;
begin
  if HasSwitch('/uninstall') then
  begin
    UninstallWithSetup;
    Result := False;
    Exit;
  end;
  if TeacherInstalled then
  begin
    SuppressibleMsgBox('برنامج الأستاذ مثبت على هذا الحاسوب: لا يُثبَّت برنامج التلميذ على حاسوب الأستاذ.', mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;
  { No .NET or SP1 check: the Rust student agent runs natively on Windows 7 SP0+ }
  Result := True;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpReady) and (KnownPassword <> '') and not WizardSilent then
    PostMessage(WizardForm.NextButton.Handle, $00F5 { BM_CLICK }, 0, 0);
end;

procedure InitializeWizard;
begin
  FindClassSettings;
  ClassPage := CreateInputQueryPage(wpWelcome, 'إعدادات القسم', 'كلمة سر القسم',
    'أدخل نفس كلمة سر القسم المستعملة عند تثبيت برنامج الأستاذ.' + #13#10 +
    'نصيحة: ضع بجانب هذا المثبّت ملف class.json (يُنشئه مثبّت الأستاذ)، أو ملف password.txt فيه كلمة السر فقط ' +
    '(اكتبه بالمفكرة Notepad)، ولن يُطرح هذا السؤال.');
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
  if not (StopProgram('TeacherHelper.Student.exe') and StopProgram('ffplay.exe') and StopProgram('ffmpeg.exe')) then
    Result := 'تعذر إغلاق برنامج التلميذ القديم. أعد تشغيل الحاسوب ثم أعد المحاولة.';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Password: String;
begin
  if CurStep = ssPostInstall then
  begin
    Password := Trim(ClassPage.Values[0]);
    if Password = '' then Password := 'tp';
    WriteMachineClassFile(Password, ClassPage.Values[1]);
  end;
end;

function AskUninstallPassword: String;
var
  Form: TSetupForm;
  Prompt, Hint: TNewStaticText;
  Edit: TPasswordEdit;
  OkButton, CancelButton: TNewButton;
begin
  Result := '';
  Form := CreateCustomForm(ScaleX(380), ScaleY(160), False, False);
  try
    Form.Caption := 'إلغاء تثبيت برنامج التلميذ';

    Prompt := TNewStaticText.Create(Form);
    Prompt.Parent := Form;
    Prompt.Left := ScaleX(16);
    Prompt.Top := ScaleY(16);
    Prompt.Width := Form.ClientWidth - ScaleX(32);
    Prompt.Caption := 'أدخل كلمة سر القسم لإلغاء تثبيت برنامج التلميذ:';

    Edit := TPasswordEdit.Create(Form);
    Edit.Parent := Form;
    Edit.Left := ScaleX(16);
    Edit.Top := ScaleY(40);
    Edit.Width := Form.ClientWidth - ScaleX(32);

    Hint := TNewStaticText.Create(Form);
    Hint.Parent := Form;
    Hint.Left := ScaleX(16);
    Hint.Top := ScaleY(70);
    Hint.Width := Form.ClientWidth - ScaleX(32);
    Hint.AutoSize := False;
    Hint.Height := ScaleY(36);
    Hint.WordWrap := True;
    Hint.Font.Color := clGray;
    Hint.Caption := 'بدون كتابة: شغّل مثبّت التلميذ بالأمر /uninstall وبجانبه password.txt أو class.json.';

    OkButton := TNewButton.Create(Form);
    OkButton.Parent := Form;
    OkButton.Caption := 'موافق';
    OkButton.Width := ScaleX(90);
    OkButton.Height := ScaleY(26);
    OkButton.Left := Form.ClientWidth - ScaleX(16 + 90 + 8 + 90);
    OkButton.Top := ScaleY(118);
    OkButton.ModalResult := mrOk;
    OkButton.Default := True;

    CancelButton := TNewButton.Create(Form);
    CancelButton.Parent := Form;
    CancelButton.Caption := 'إلغاء';
    CancelButton.Width := ScaleX(90);
    CancelButton.Height := ScaleY(26);
    CancelButton.Left := Form.ClientWidth - ScaleX(16 + 90);
    CancelButton.Top := ScaleY(118);
    CancelButton.ModalResult := mrCancel;
    CancelButton.Cancel := True;

    Form.ActiveControl := Edit;
    if Form.ShowModal = mrOk then Result := Edit.Text;
  finally
    Form.Free;
  end;
end;

function InitializeUninstall: Boolean;
var
  Expected, Teacher, Given: String;
begin
  Result := True;
  if TeacherInstalled then Exit;
  if not ReadClassFile(ExpandConstant('{commonappdata}\TeacherHelper\' + ClassFileName), Expected, Teacher) then
    Expected := 'tp';

  Given := ExpandConstant('{param:password|}');
  if Given = Expected then Exit;

  Result := False;
  if UninstallSilent then Exit;
  repeat
    Given := AskUninstallPassword;
    if Given = '' then Exit;
    Result := Given = Expected;
    if not Result then MsgBox('كلمة السر غير صحيحة.', mbError, MB_OK);
  until Result;
end;
