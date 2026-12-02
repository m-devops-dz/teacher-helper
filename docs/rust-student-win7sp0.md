# Minimal Rust Student Agent (Windows 7 SP0+, Zero .NET)

Notes on the hybrid architecture (**Minimal Rust Student + Existing C# Teacher**), differences from the full `.NET 4.5` Student agent, and prioritized improvements for the next session.

---

## 1. Toolchain & Build (Zero `C:` Footprint)

* **Local Rust toolchain:** `H:\teacher-helper\.toolchain\` (gitignored)
  * `RUSTUP_HOME=H:\teacher-helper\.toolchain\rustup`
  * `CARGO_HOME=H:\teacher-helper\.toolchain\cargo`
  * `TEMP` / `TMP` -> `H:\teacher-helper\.toolchain\tmp`
* **Pinned Rust version:** **`1.77.2`** (last official Rust release supporting Windows 7; Rust 1.78+ calls Windows 10+ APIs).
* **Targets installed:**
  * `i686-pc-windows-gnu` (32-bit `pei-i386`, linked via `H:\msys64\mingw32\bin\gcc.exe` -> runs on **both** 32-bit & 64-bit Win7 SP0 → 11)
  * `x86_64-pc-windows-gnu` (64-bit `pei-x86-64`)
* **Verified Win7 SP0 DLL imports (`objdump -p`):**
  `ADVAPI32.dll`, `bcrypt.dll`, `KERNEL32.dll`, `msvcrt.dll`, `gdi32.dll`, `iphlpapi.dll`, `ntdll.dll`, `shell32.dll`, `user32.dll`, `ws2_32.dll`
  *(Zero `.NET`, zero `ucrtbase`/`api-ms-win-crt-*`, zero `libgcc`/`libwinpthread`, zero Win8+ symbols.)*

### Build Commands
```powershell
.\build-student-rust.ps1 -Test                  # Unit tests (crypto + real C# beacon)
.\build-student-rust.ps1 -Arch x86              # 32-bit release -> publish\student-rust-x86\
.\build-student-rust.ps1 -Arch x64              # 64-bit release -> publish\student-rust\
.\build-student-rust.ps1 -Arch x86 -Installer   # 32-bit release + Inno Setup -> dist\MyClassRoom-Student-Setup-Win7SP0-x86.exe
```

---

## 2. Differences vs Full C# Student (`TeacherHelper.Student`)

| Feature | C# Student (.NET 4.5) | Minimal Rust Student (Win7 SP0) |
|---|---|---|
| **OS Requirement** | Windows 7 **SP1** + SHA-2 + .NET 4.5/4.8 | Windows 7 **SP0 (RTM)**, zero runtime install |
| **Binary / RAM** | ~100 KB + 70 MB `.NET` installer; ~60–100 MB RAM | **684 KB** (32-bit) / **621 KB** (64-bit); **~7.6 MB RAM** |
| **Discovery + Signed Control** | UDP 47700 + TCP 47701 (PBKDF2 + HMAC-SHA256) | **100% compatible** (verified live against C# Teacher) |
| **Lock Screen + Input Block** | Fullscreen WPF per monitor + optional image + `WH_*_LL` | Fullscreen Win32 RTL (`WS_EX_LAYOUTRTL`) + `WH_*_LL` + Taskmgr kill *(text only so far)* |
| **Screen Share (Teacher → Student)** | Multicast + TCP relay → `ffplay.exe` + separate cursor | Multicast + TCP relay → `ffplay.exe` + watchdog *(no separate cursor overlay yet)* |
| **Thumbnails** | GDI+ `CopyFromScreen` → JPEG | Pure GDI `CreateDIBSection` + `StretchBlt` + pure-Rust `jpeg-encoder` |
| **Watch & Remote Control** | `ffmpeg.exe` → TCP 47704 + `SendInput` + pointer | **Implemented** (`ffmpeg.exe` + `SendInput` scan codes + circle pointer overlay) |
| **File Receive** | TCP 47703 resumable `.part` + SHA-256 + `CloseUsers` + multiseat mutex | Resumable `.part` + SHA-256 + overwrite/rename *(no `CloseUsers` or multiseat mutex yet)* |
| **Run / Power / Clean / Activity** | Full support | **Implemented** (`ShellExecuteW`, `shutdown.exe`, `EnumWindows` cleaner, `GetLastInputInfo`) |
| **Tray Icon & Help** | Custom colored icons + password-protected Exit + password-fix | System icon + Arabic RTL menu + double-click Help *(Exit does not ask password yet)* |
| **Quizzes & Quiz Review** | Full WPF UI + drag-and-drop | **Omitted** (intentionally minimal) |
| **To-Do List / Register Names** | WPF windows | **Omitted** |
| **Wi-Fi Guard / Restrictions / Keyboards / PowerKeeper** | `wlanapi`, registry policies, WMI | **Omitted** (`restrictions` msg ignored) |
| **Deep Freeze (`dfctl.exe`)** | Supported via SYSTEM task | **Omitted** |
| **Remote Upgrade (`upgrade`) / AdminRun / RDP Share / NetTest** | Supported | **Omitted** |

---

## 3. Improvements Backlog for Next Session

### High Priority (Classroom Readiness)
1. **Password-protected Tray Exit** (`ui.rs`):
   Currently clicking `خروج (للأستاذ فقط)` exits immediately. Add a small native Win32 password dialog (comparing against `ClassFile.ClassPassword`) so students cannot close the agent.
2. **Auto-unlock timer on disconnect** (`main.rs`):
   Honor `StudentConfig.AutoUnlockMinutes` (default 5 min) so if the teacher PC crashes or network drops while screens are locked/sharing, students aren't stuck locked out.
3. **Custom Tray Icons & Embedded `.ico`** (`ui.rs` + `build.rs`):
   Embed `assets/student.ico` via `windres` (from `H:\msys64\mingw32\bin\windres.exe`) and draw distinct online/offline/help-raised monitor icons (currently uses `IDI_APPLICATION`).
4. **Lock Screen Background Image** (`ui.rs`):
   Decode and draw `%LocalAppData%\TeacherHelper\lock-image.jpg` (already saved on `MsgType::LOCK_IMAGE`) behind the lock text, and cover multi-monitor setups cleanly.
5. **Multicast Interface Binding** (`share.rs`):
   Currently `join_multicast_v4(&group, &Ipv4Addr::UNSPECIFIED)` joins only the default route interface. On PCs with multiple NICs (VirtualBox / Wi-Fi + Ethernet), enumerate IPv4 adapters via `GetAdaptersInfo` and join multicast on every active LAN interface (matching C# `StreamReceiver.cs`).

### Medium Priority (Polish & Compatibility)
6. **Separate Cursor Overlay during Share** (`share.rs` + `ui.rs`):
   Handle `shareCursorShape` (PNG) and `shareCursor` when the teacher enables `SeparateCursor`.
7. **Status Sync on Transport Change** (`main.rs`):
   In `main.rs`, the `ScreenShare` `on_state_change` callback currently doesn't send `MsgType::STATUS` when switching from `multicast` → `unicast`; wire `build_state()` so the Teacher badge updates immediately.
8. **Foreign Teacher / Wrong Password Recovery** (`link.rs`):
   Match C#'s `TryReadUnverified` fallback so a PC with a wrong class password still connects to show up as "wrong password" on the teacher's dashboard.
9. **Test on a Real Windows 7 SP0 (Build 7600) VM**:
   Verify `TeacherHelper.Student.exe`, `ffplay.exe`, and `ffmpeg.exe` on a clean Win7 SP0 32-bit VM (especially SDL2/FFmpeg DLL imports and `gdigrab` performance).
10. **Optional Extras (if needed later)**:
    * `KeepAwake` (`SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED)` — 5 lines of Win32!).
    * Remote `upgrade` support (download installer via `FileReceiver`, verify SHA-256, run `/VERYSILENT`).
    * `DeepFreeze` (`dfctl.exe` invocation) if Win7 SP0 labs use Deep Freeze.
