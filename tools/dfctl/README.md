# dfctl — Deep Freeze Standard from a command line

Deep Freeze **Standard** has no command-line tool (`DFC.exe` comes only with Enterprise). `dfctl.exe` does the same thing
a person would: it opens Deep Freeze's window (Ctrl+Alt+Shift+F6), types the password, picks **Boot Thawed** or
**Boot Frozen**, clicks OK and restarts the PC.

One small file (about 50 KB, 32-bit, no .NET), for Windows 7–11, 32 and 64-bit. Copy it to the PCs, or to a shared folder,
and start it from a classroom manager's "Run command".

## Must run as SYSTEM

Deep Freeze shows its window at **SYSTEM** integrity on purpose, so that ordinary tools can't automate it. Because of
that, dfctl **only works when it runs as SYSTEM** — a normal user, and even an elevated administrator, cannot type into
the Deep Freeze window (Windows silently drops the input). So launch dfctl from a classroom manager's own agent/service,
which runs as SYSTEM. Most do. If it is started by a service in session 0 (no desktop), dfctl relaunches itself — still
SYSTEM — on the signed-in user's desktop; if nobody is signed in it stops with exit code 3. `status` works from any
account.

```
dfctl 0 <password>     restart Thawed
dfctl 1 <password>     restart Frozen
dfctl status           prints Frozen / Thawed
... /noreboot          change the setting only, restart later
```

| Exit code | Meaning |
|---|---|
| 0 | done (status: Thawed) |
| 1 | status: Frozen |
| 2 | wrong arguments |
| 3 | Deep Freeze not installed, not running as SYSTEM, or its window did not open |
| 4 | wrong Deep Freeze password (the window is closed again) |
| 6 | could not drive the Deep Freeze window (other version?) |

- **Must run as SYSTEM** (see above). Started as SYSTEM in session 0, it runs itself on the signed-in user's desktop.
- **A user must be signed in** and at the desktop, with the Deep Freeze icon running. It cannot work on the sign-in or lock
  screen.
- The Deep Freeze window shows for about 2 seconds on the student's screen.
- A wrong password raises no message in Deep Freeze: dfctl notices that the window did not open and closes it.
- Tested with Deep Freeze Standard 8.30.020.4627 (English) on Windows 7 32-bit: thaw and freeze confirmed via a SYSTEM
  scheduled task; the pending boot state changed as expected.

Build: `H:\msys64\usr\bin\bash.exe -lc "/h/teacher-helper/tools/dfctl/build.sh"` (MSYS2 mingw32).
