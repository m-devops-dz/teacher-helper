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
| **Binary / RAM** | ~100 KB + 70 MB `.NET` installer; ~60–100 MB RAM | **696.5 KB** (32-bit) / **635.5 KB** (64-bit); **~7.6 MB RAM** |
| **Discovery + Signed Control** | UDP 47700 + TCP 47701 (PBKDF2 + HMAC-SHA256) | **100% compatible** (incl. foreign-teacher wrong-password fallback) |
| **Lock Screen + Input Block** | Fullscreen WPF per monitor + optional image + `WH_*_LL` | Fullscreen Win32 per-monitor image (`gdiplus.dll`) + RTL text + `WH_*_LL` + Taskmgr kill + auto-unlock timer |
| **Screen Share (Teacher → Student)** | Multicast + TCP relay → `ffplay.exe` + separate cursor | Multi-NIC multicast + TCP relay → `ffplay.exe` + topmost watchdog + live transport sync + per-pixel-alpha separate cursor overlay |
| **Thumbnails** | GDI+ `CopyFromScreen` → JPEG | Pure GDI `CreateDIBSection` + `StretchBlt` + pure-Rust `jpeg-encoder` |
| **Watch & Remote Control** | `ffmpeg.exe` → TCP 47704 + `SendInput` + pointer | **Implemented** (`ffmpeg.exe` + `SendInput` scan codes + circle pointer overlay) |
| **File Receive** | TCP 47703 resumable `.part` + SHA-256 + `CloseUsers` + multiseat mutex | Resumable `.part` + SHA-256 + overwrite/rename *(no `CloseUsers` or multiseat mutex yet)* |
| **Run / Power / Clean / Activity / KeepAwake** | Full support | **Implemented** (`ShellExecuteW`, `shutdown.exe`, `EnumWindows` cleaner, `GetLastInputInfo`, `SetThreadExecutionState`) |
| **Tray Icon & Help** | Custom colored icons + password-protected Exit + password-fix | Embedded `student.ico` + custom colored monitor icons (online/offline/help) + Arabic RTL menu + double-click Help + password-protected Exit |
| **Quizzes & Quiz Review** | Full WPF UI + drag-and-drop | **Omitted** (intentionally minimal) |
| **To-Do List / Register Names** | WPF windows | **Omitted** |
| **Wi-Fi Guard / Restrictions / Keyboards / PowerKeeper** | `wlanapi`, registry policies, WMI | **Omitted** (`restrictions` msg ignored) |
| **Deep Freeze (`dfctl.exe`)** | Supported via SYSTEM task | **Omitted** |
| **Remote Upgrade (`upgrade`) / AdminRun / RDP Share / NetTest** | Supported | **Omitted** |

---

## 3. Improvements Status & Remaining Backlog

### Completed (Classroom Readiness)
* [x] **Password-protected Tray Exit** (`ui.rs`, `main.rs`): Native Win32 RTL password dialog comparing against `ClassFile.ClassPassword` via constant-time check before allowing exit.
* [x] **Auto-unlock timer on disconnect** (`main.rs`): Honors `StudentConfig.AutoUnlockMinutes` (default 5 min) to automatically unlock and stop screen share if the teacher disconnects.
* [x] **Custom Tray Icons & Embedded `.ico`** (`ui.rs`, `build.rs`): Embeds `assets/student.ico` via `windres` (both `pe-i386` and `pe-x86-64`) and draws distinct 32×32 alpha monitor icons for online (blue), offline (gray), and help-raised (orange).
* [x] **Lock Screen Background Image & Multi-Monitor** (`ui.rs`, `main.rs`): Dynamically loads `gdiplus.dll` (built into Win7 SP0+) to decode `%LocalAppData%\TeacherHelper\lock-image.jpg`, darkens it ~45% for legibility, and enumerates monitors via `EnumDisplayMonitors` so each monitor gets its own aspect-fill image and centered RTL lock text.
* [x] **Multicast Interface Binding** (`share.rs`): Enumerates active non-loopback IPv4 adapters via `GetAdaptersInfo`, sets a 1 MB UDP receive buffer (`SO_RCVBUF`), and joins the multicast group on every active LAN interface (falling back to `0.0.0.0`).
* [x] **Status Sync on Transport Change** (`main.rs`, `share.rs`): `ScreenShare` callback now immediately sends `MsgType::STATUS` when switching between `multicast` and `unicast`.
* [x] **Foreign Teacher / Wrong Password Recovery** (`channel.rs`, `link.rs`, `ui.rs`, `config.rs`): Added `read_beacon_unverified` fallback, stopped `Disconnected` from overwriting `Rejected`, and added the tray **`إدخال كلمة سر القسم الصحيحة...`** password-fix dialog (verified against the teacher's signed beacon, saved to `class.json` with `%LocalAppData%` fallback, immediate reconnect).
* [x] **Screen Share Topmost Enforcement & Separate Cursor Overlay** (`share.rs`, `ui.rs`, `protocol.rs`, `main.rs`): Watchdog keeps `ffplay.exe` topmost and foregrounded (hiding the lock window while sharing), and renders `shareCursorShape` (PNG via `gdiplus.dll` `PixelFormat32bppPARGB`) + `shareCursor` positions in a tiny click-through `UpdateLayeredWindow` (`ULW_ALPHA`) overlay above `ffplay`.
* [x] **`KeepAwake`** (`main.rs`): Calls `SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED)` on startup.

### Remaining Backlog (Polish & Verification)
1. **Test on a Real Windows 7 SP0 (Build 7600) VM**:
   Verify `TeacherHelper.Student.exe`, `ffplay.exe`, and `ffmpeg.exe` on a clean Win7 SP0 32-bit VM (especially SDL2/FFmpeg DLL imports and `gdigrab` performance).
2. **Optional Extras (if needed later)**:
   * Remote `upgrade` support (download installer via `FileReceiver`, verify SHA-256, run `/VERYSILENT`).
   * `DeepFreeze` (`dfctl.exe` invocation) if Win7 SP0 labs use Deep Freeze.
