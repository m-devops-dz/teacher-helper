# قاعتي / MyClassRoom (internal name: TeacherHelper)

Offline classroom manager for school computer rooms, in the style of NetSupport School: a teacher program and a student
agent talking over the LAN. Target: old, weak PCs, Windows 7 to 11, 32 and 64-bit, slow Wi-Fi, no Internet.
Features: [README.md](README.md). Release notes: [docs/CHANGELOG.md](docs/CHANGELOG.md).

## Layout

| Path | What it is |
|---|---|
| `src/TeacherHelper.Teacher` | Full teacher program (C#, WPF, net45) |
| `src/TeacherHelper.Student` | Full student agent (C#, WPF, net45) |
| `src/TeacherHelper.Shared` | Source compiled into both C# programs (no DLL): protocol, crypto, JSON, Win32, translations |
| `src/TeacherHelper.Teacher.Rust`, `src/TeacherHelper.Student.Rust` | Lite programs for Windows 7 SP0, no .NET. Same protocol, fewer features, Arabic only |
| `installer/` | Inno Setup scripts; `messages.iss` = installer texts in every language |
| `lang/` | Translations (`en`, `fr`, `ru`); the Arabic text is the key |
| `tools/` | `i18n` (translation scripts), `dfctl` (Deep Freeze control, C), `rdp-interop` (generates the RDP interop DLL) |
| `quiz/` | Sample quizzes shipped with the teacher program |
| `publish/`, `dist/`, `.toolchain/` | Build output and the local Rust toolchain; gitignored |

## Where to look

- Teacher logic: `TeacherController`, a partial class split by topic: `TeacherController.cs` (fields, startup, lock, run/power,
  thumbnails, Wi-Fi, help) and `TeacherController.{Connections,Share,Groups,Admin,Files,Quiz,Todo}.cs`. Put new code in the
  matching file. The dashboard is `MainWindow.xaml(.cs)`, tiles are `StudentItem.cs`.
- Student logic: `App.xaml.cs` (startup, command-line modes, message handling); connection in `TeacherLink.cs`.
- Messages, payloads and ports: `Shared/Protocol.cs`. Signed channel: `Shared/SecureChannel.cs`, `Crypto.cs`.
- Teacher's screen → students: `ScreenCaster.cs` / `RdpSharer.cs` → `StreamReceiver.cs` / `RdpView.cs`.
- Watch and control a student: `StudentViewer.cs` + `StudentViewWindow.cs` → `ScreenSender.cs`, `ViewerController.cs`, `InputInjector.cs`.
- Quizzes: teacher `Quiz*.cs` (model and marking in `Quiz.cs`); student `QuizWindow.cs`, `QuizDragQuestions.cs`.
  Those two student files are also compiled into the teacher program for the preview: keep them free of student-only code.
- Student restrictions: `Restrictions.cs`, `WifiGuard.cs`, `AirplaneMode.cs`, `PowerKeeper.cs`.
- Settings: `TeacherSettings.cs` (`%AppData%\TeacherHelper\teacher.json`), `StudentConfig.cs`; shared folders in `Shared/AppPaths.cs`.
- Logs: teacher `%AppData%\TeacherHelper\teacher.log`, student `%LocalAppData%\TeacherHelper\student.log`,
  elevated student actions `%ProgramData%\TeacherHelper\*.log`.

## Build and check

```powershell
.\build.ps1 -NoInstaller -NoBump   # compile check of both C# programs -> publish\
.\build.ps1                        # release: raises the version, then programs, installers and zips -> dist\
.\build-student-rust.ps1 -Test     # Rust unit tests (same for build-teacher-rust.ps1)
.\build-student-rust.ps1 -Arch x86 -Installer
```

- `build.ps1` raises the patch number in `Directory.Build.props` on every run: never raise it by hand as well.
  Student PCs refuse an update with the version they already have, so a build to hand out needs a new number.
- The C# programs have no automated tests. State what was only compiled and what was really run.

## Rules

**C# (.NET Framework 4.5)**
- `LangVersion` is latest but the runtime library is 4.5: no `ValueTuple`, no newer BCL APIs. Look in `Shared/` for
  existing replacements (`NetUtil`, `ProcessArgs`).
- No NuGet packages or extra DLLs: each program stays a single .exe. JSON goes through `Json` / `JsonFile`.
- Must work on Windows 7 and as a 32-bit process: check P/Invoke struct layouts, and guard newer Windows APIs.
- Windows must fit a 1366×768 screen.

**Protocol**
- Teacher and students are often on different versions. Add optional fields or new message types; never change the
  meaning of existing ones. Gate features old agents lack by version (see `QuizQuestion.KindsSince`).
- A protocol change may also concern both Rust programs (`protocol.rs` in each).

**Texts and languages**
- Write UI text in Arabic, wrapped: `L.T("نص {0}", x)` in C#, `{sh:T 'نص'}` in XAML. Then run
  `python tools\i18n\l10n.py extract`, fill in `lang/*.json`, and check with `python tools\i18n\l10n.py missing fr` (and `en`, `ru`).
- A translated text cannot be a `const`: use `static string X => L.T(...)`.
- Layout direction comes from `L.Flow`, never a hard-coded RightToLeft. Text typed by the teacher keeps its own
  direction (`L.FlowOf`, `L.FollowText`, `L.Iso`).
- Some Arabic strings are data, not UI (report folder names, quiz kinds, school marks file headers), marked
  `// no-l10n`: don't translate them.
- Code comments and commit messages are in English.

**Names**
- People see "قاعتي" / "MyClassRoom". Keep the internal `TeacherHelper` names (exe files, `%ProgramData%\TeacherHelper`,
  registry keys, tasks, mutexes, AppIds): installed PCs need them to update.

**Rust**
- Rust 1.77.2 and the exact dependency versions in `Cargo.toml` are pinned for Windows 7 SP0. The build scripts warn
  about DLL imports that Windows 7 SP0 lacks.
- Keep the Cargo version at 1.3.55: the C# teacher turns features on by the agent's version, and the lite agent lacks them.
- Video goes over TCP only, no multicast.

**FFmpeg**
- The bundled ffmpeg/ffplay are minimal builds. Before using a new filter, codec or format, check that
  `installer/tools/build-ffmpeg.sh` enables it.

**Student PCs**
- Wi-Fi guard: few, spaced and capped reconnect attempts. Repeated reconnecting breaks some Wi-Fi cards.
- Avoid what antivirus programs flag: no certutil, and no new SYSTEM components beyond the existing on-demand
  task (`AdminTask.cs`) without asking.

**Git**
- Work on `main`; `legacy-windows` and `exp/rdp-sharing` are already merged into it.
- Never commit student data (names, results, marks files) or the textbook PDF.
