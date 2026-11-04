/*
 * dfctl - thaw / freeze Deep Freeze Standard from a command line and restart.
 *
 * Deep Freeze Standard has no command-line tool (DFC.exe is Enterprise only), so this drives its own window:
 * Ctrl+Alt+Shift+F6, password, "Boot Thawed"/"Boot Frozen", OK, then restarts Windows itself.
 *
 * MUST RUN AS SYSTEM. Deep Freeze shows that window at SYSTEM integrity on purpose, so a normal user - even an
 * elevated administrator - cannot type into it (Windows UIPI drops the input). Only a SYSTEM process can. So a
 * classroom manager has to launch this from its own SYSTEM service/agent. Started in session 0 (a service), it
 * relaunches a copy, still SYSTEM, on the signed-in user's desktop; "status" works from anywhere.
 *
 *   dfctl 0 <password>     restart Thawed
 *   dfctl 1 <password>     restart Frozen
 *   dfctl status           prints Frozen / Thawed (exit code 1 = frozen, 0 = thawed)
 *   add /noreboot to change the setting without restarting.
 *
 * Exit codes: 0 done, 1 frozen (status), 2 bad arguments, 3 Deep Freeze not installed / not running as SYSTEM /
 *             its window did not open, 4 wrong password, 6 could not drive the Deep Freeze window.
 *
 * Build (MSYS2 mingw32): see build.sh. One 32-bit exe for Windows 7-11, 32 and 64-bit.
 */
#define WIN32_LEAN_AND_MEAN
#define _WIN32_WINNT 0x0601
#include <windows.h>
#include <shellapi.h>
#include <stdio.h>
#include <stdarg.h>
#include <wchar.h>

enum { EXIT_OK = 0, EXIT_FROZEN = 1, EXIT_USAGE = 2, EXIT_NO_DF = 3, EXIT_BAD_PASSWORD = 4, EXIT_NO_ADMIN = 5, EXIT_UI = 6 };

/* A line to %ProgramData%\TeacherHelper\dfctl.log, to see why a thaw/freeze did nothing (never the password). */
static void DfLog(const wchar_t *fmt, ...)
{
    wchar_t path[MAX_PATH];
    DWORD n = GetEnvironmentVariableW(L"ProgramData", path, MAX_PATH);
    if (n == 0 || n >= MAX_PATH - 32) return;
    wcscat(path, L"\\TeacherHelper");
    CreateDirectoryW(path, NULL);
    wcscat(path, L"\\dfctl.log");
    FILE *f = _wfopen(path, L"a, ccs=UTF-8");
    if (!f) return;
    SYSTEMTIME t;
    GetLocalTime(&t);
    fwprintf(f, L"%04d-%02d-%02d %02d:%02d:%02d  ", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond);
    va_list ap;
    va_start(ap, fmt);
    vfwprintf(f, fmt, ap);
    va_end(ap);
    fputwc(L'\n', f);
    fclose(f);
}

/* ------------------------------------------------------------------ status */

/* "Frozen" / "Thawed" for the running boot, or 0 when Deep Freeze is not installed. Deep Freeze Standard is a
   32-bit program, so on 64-bit Windows its key may be under Wow6432Node: look in both the 64-bit and the 32-bit
   registry views (this process is 32-bit, so neither is the implicit one on every Windows). */
static int ReadStatus(wchar_t *out, DWORD size)
{
    static const REGSAM views[] = { KEY_WOW64_64KEY, KEY_WOW64_32KEY };
    HKEY key = NULL;
    for (int i = 0; i < 2; i++)
        if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Faronics\\Deep Freeze 6", 0, KEY_READ | views[i], &key) == ERROR_SUCCESS)
            break;
        else
            key = NULL;
    if (!key) return 0;
    DWORD type, bytes = size * sizeof(wchar_t);
    LONG r = RegQueryValueExW(key, L"DF Status", NULL, &type, (BYTE *)out, &bytes);
    RegCloseKey(key);
    if (r != ERROR_SUCCESS || type != REG_SZ) return 0;
    out[size - 1] = 0;
    return 1;
}

/* ------------------------------------------------------------------ elevation / session */

static DWORD WaitExit(HANDLE process)
{
    DWORD code = EXIT_UI;
    WaitForSingleObject(process, INFINITE);
    GetExitCodeProcess(process, &code);
    CloseHandle(process);
    return code;
}

/* Started as SYSTEM in session 0 (a service): the Deep Freeze window lives on the signed-in user's desktop,
   so run a copy of this program there, still as SYSTEM. */
static int RunInUserSession(const wchar_t *args)
{
    /* 0xFFFFFFFF = no console session; 0 = session 0 is active, i.e. nobody is signed in. Either way there is
       no user desktop to show Deep Freeze on, so stop here rather than launch a copy that would land back in
       session 0 and hop again forever. */
    DWORD session = WTSGetActiveConsoleSessionId();
    DfLog(L"hop: active console session=%lu", session);
    if (session == 0xFFFFFFFF || session == 0) return EXIT_NO_DF;
    HANDLE self, token;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ALL_ACCESS, &self)) return EXIT_UI;
    BOOL ok = DuplicateTokenEx(self, MAXIMUM_ALLOWED, NULL, SecurityIdentification, TokenPrimary, &token);
    CloseHandle(self);
    if (!ok) return EXIT_UI;
    if (!SetTokenInformation(token, TokenSessionId, &session, sizeof session)) { CloseHandle(token); return EXIT_UI; }

    wchar_t exe[MAX_PATH], cmd[2048];
    GetModuleFileNameW(NULL, exe, MAX_PATH);
    /* /hopped marks the copy as already moved to a user desktop: if it still finds itself in session 0 it
       gives up instead of hopping again (belt-and-braces against an infinite relaunch). */
    _snwprintf(cmd, 2048, L"\"%s\" %s /hopped", exe, args);
    cmd[2047] = 0;
    STARTUPINFOW si = { sizeof si };
    si.lpDesktop = L"winsta0\\default";
    si.dwFlags = STARTF_USESHOWWINDOW;
    si.wShowWindow = SW_HIDE;
    /* Pass our environment on, so a password handed to us in DFCTL_PW reaches the copy that types it,
       instead of ever appearing on a command line. */
    wchar_t *env = GetEnvironmentStringsW();
    PROCESS_INFORMATION pi;
    ok = CreateProcessAsUserW(token, exe, cmd, NULL, NULL, FALSE, CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT, env, NULL, &si, &pi);
    if (env) FreeEnvironmentStringsW(env);
    CloseHandle(token);
    if (!ok) { DfLog(L"hop: CreateProcessAsUser failed, error %lu", GetLastError()); return EXIT_UI; }
    CloseHandle(pi.hThread);
    return (int)WaitExit(pi.hProcess);
}

/* ------------------------------------------------------------------ Deep Freeze window */

typedef struct { const wchar_t *cls; HWND found[16]; int count; } Search;

static BOOL CALLBACK CollectChild(HWND h, LPARAM l)
{
    Search *s = (Search *)l;
    wchar_t cls[64];
    GetClassNameW(h, cls, 64);
    if (IsWindowVisible(h) && wcscmp(cls, s->cls) == 0 && s->count < 16) s->found[s->count++] = h;
    return TRUE;
}

static int Children(HWND parent, const wchar_t *cls, Search *s)
{
    s->cls = cls;
    s->count = 0;
    EnumChildWindows(parent, CollectChild, (LPARAM)s);
    return s->count;
}

static int Top(HWND h) { RECT r; GetWindowRect(h, &r); return r.top; }
static int Left(HWND h) { RECT r; GetWindowRect(h, &r); return r.left; }

/* Delphi forms of FrzState2k: TFormLogon (password) and TFormEntry (Boot Control). */
static HWND WaitForm(const wchar_t *cls, int ms)
{
    for (int t = 0; t <= ms; t += 100)
    {
        HWND h = FindWindowW(cls, NULL);
        if (h && IsWindowVisible(h)) return h;
        Sleep(100);
    }
    return NULL;
}

static void Click(HWND button) { PostMessageW(button, BM_CLICK, 0, 0); }

/* A button by its caption (without &), else NULL. Captions are only a first choice: positions are the fallback,
   so a translated Deep Freeze still works. */
static HWND ButtonByText(Search *s, const wchar_t *text)
{
    for (int i = 0; i < s->count; i++)
    {
        wchar_t t[64], clean[64];
        int k = 0;
        GetWindowTextW(s->found[i], t, 64);
        for (int j = 0; t[j] && k < 63; j++) if (t[j] != L'&') clean[k++] = t[j];
        clean[k] = 0;
        if (_wcsicmp(clean, text) == 0) return s->found[i];
    }
    return NULL;
}

static void SendHotkey(void)
{
    static const BYTE keys[] = { VK_CONTROL, VK_MENU, VK_SHIFT, VK_F6 };
    for (int i = 0; i < 4; i++) keybd_event(keys[i], 0, 0, 0);
    for (int i = 3; i >= 0; i--) keybd_event(keys[i], 0, KEYEVENTF_KEYUP, 0);
}

/* Type like a real user: synthesized keystrokes to the focused control of the foreground window.
   Deep Freeze ignores WM_SETTEXT on its password box, and WM_CHAR posted to the control can be dropped
   by UIPI when this process and the dialog run at different integrity levels. Injected input isn't. */
static void TapVk(WORD vk)
{
    INPUT in[2] = { { 0 } };
    in[0].type = in[1].type = INPUT_KEYBOARD;
    in[0].ki.wVk = in[1].ki.wVk = vk;
    in[1].ki.dwFlags = KEYEVENTF_KEYUP;
    SendInput(2, in, sizeof(INPUT));
    Sleep(15);
}

static void TypeText(const wchar_t *s)
{
    for (const wchar_t *c = s; *c; c++)
    {
        INPUT in[2] = { { 0 } };
        in[0].type = in[1].type = INPUT_KEYBOARD;
        in[0].ki.wScan = in[1].ki.wScan = *c;
        in[0].ki.dwFlags = KEYEVENTF_UNICODE;
        in[1].ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
        SendInput(2, in, sizeof(INPUT));
        Sleep(8);
    }
}

/* Message boxes that follow OK ("will be Thawed on all future starts", maybe "Reboot now?"): accept the first,
   answer No to a reboot question (this program restarts Windows itself; Deep Freeze's own restart can hang). */
static BOOL CALLBACK AnswerBox(HWND h, LPARAM l)
{
    DWORD pid = 0;
    GetWindowThreadProcessId(h, &pid);
    if (pid != (DWORD)l || !IsWindowVisible(h)) return TRUE;
    wchar_t cls[64];
    GetClassNameW(h, cls, 64);
    if (wcscmp(cls, L"TFormLogon") == 0 || wcscmp(cls, L"TFormEntry") == 0 || wcscmp(cls, L"TApplication") == 0) return TRUE;
    if (wcscmp(cls, L"#32770") == 0)
    {
        HWND no = GetDlgItem(h, IDNO), ok = GetDlgItem(h, IDOK);
        if (no) Click(no); else if (ok) Click(ok); else PostMessageW(h, WM_CLOSE, 0, 0);
        return TRUE;
    }
    Search s;
    if (Children(h, L"TButton", &s) > 0 || Children(h, L"TBitBtn", &s) > 0) Click(s.found[0]);
    return TRUE;
}

static int SetBootState(const wchar_t *password, BOOL frozen)
{
    /* Work on the desktop the user sees (not possible while Windows shows the lock / sign-in screen). */
    HDESK desk = OpenInputDesktop(0, FALSE, GENERIC_ALL);
    if (desk) SetThreadDesktop(desk);

    DfLog(L"drive: on input desktop, looking for the Deep Freeze window");
    HWND entry = WaitForm(L"TFormEntry", 0);
    if (!entry)
    {
        HWND logon = WaitForm(L"TFormLogon", 0);
        if (!logon)
        {
            SendHotkey();
            logon = WaitForm(L"TFormLogon", 6000);
            if (!logon) { DfLog(L"drive: no Deep Freeze window after the hotkey (EXIT_NO_DF)"); return EXIT_NO_DF; }
        }
        DfLog(L"drive: password window open, typing");
        Search s;
        if (Children(logon, L"TEdit", &s) < 1) return EXIT_UI; /* confirm the password box is there */
        Sleep(500); /* the form clears the box while it finishes opening */
        /* Bring the dialog forward (the hotkey already made Deep Freeze show it) and type like a user. */
        SetForegroundWindow(logon);
        Sleep(250);
        for (int i = 0; i < 40; i++) TapVk(VK_BACK); /* clear anything already in the box */
        TypeText(password);
        Sleep(200);
        if (Children(logon, L"TButton", &s) < 2) return EXIT_UI;
        HWND ok = ButtonByText(&s, L"OK"), cancel = ButtonByText(&s, L"Cancel");
        if (!ok || !cancel) /* fallback: OK is left of Cancel */
        {
            ok = Left(s.found[0]) < Left(s.found[1]) ? s.found[0] : s.found[1];
            cancel = ok == s.found[0] ? s.found[1] : s.found[0];
        }
        Click(ok);
        entry = WaitForm(L"TFormEntry", 4000);
        if (!entry)
        {
            /* Wrong password: Deep Freeze says nothing, it just empties the box. Close it. */
            DfLog(L"drive: Boot Control did not open after the password (wrong password, EXIT_BAD_PASSWORD)");
            if (IsWindow(logon)) Click(cancel);
            return EXIT_BAD_PASSWORD;
        }
    }
    DfLog(L"drive: Boot Control open; setting %s", frozen ? L"Boot Frozen" : L"Boot Thawed");

    /* Boot Control tab: three radio buttons, top to bottom Boot Frozen / Boot Thawed on next / Boot Thawed. */
    Search r;
    if (Children(entry, L"TRadioButton", &r) < 3) return EXIT_UI;
    HWND want = ButtonByText(&r, frozen ? L"Boot Frozen" : L"Boot Thawed");
    if (!want)
    {
        HWND top = r.found[0], bottom = r.found[0];
        for (int i = 1; i < r.count; i++)
        {
            if (Top(r.found[i]) < Top(top)) top = r.found[i];
            if (Top(r.found[i]) > Top(bottom)) bottom = r.found[i];
        }
        want = frozen ? top : bottom;
    }
    SendMessageW(want, BM_CLICK, 0, 0);
    if (SendMessageW(want, BM_GETCHECK, 0, 0) != BST_CHECKED) return EXIT_UI;

    /* Bottom row: OK, Cancel, Apply and Reboot (left to right). OK saves without Deep Freeze's restart. */
    Search b;
    Children(entry, L"TButton", &b);
    HWND ok = ButtonByText(&b, L"OK");
    if (!ok)
    {
        int bottomTop = -100000;
        for (int i = 0; i < b.count; i++) if (Top(b.found[i]) > bottomTop) bottomTop = Top(b.found[i]);
        for (int i = 0; i < b.count; i++)
            if (Top(b.found[i]) == bottomTop && (!ok || Left(b.found[i]) < Left(ok))) ok = b.found[i];
    }
    if (!ok) return EXIT_UI;
    DWORD pid = 0;
    GetWindowThreadProcessId(entry, &pid);
    Click(ok);

    /* Answer the boxes that follow until the Boot Control window has closed. */
    for (int t = 0; t < 8000; t += 300)
    {
        Sleep(300);
        EnumWindows(AnswerBox, (LPARAM)pid);
        if (!IsWindow(entry) || !IsWindowVisible(entry)) { Sleep(600); EnumWindows(AnswerBox, (LPARAM)pid); DfLog(L"drive: applied (EXIT_OK)"); return EXIT_OK; }
    }
    DfLog(L"drive: Boot Control stayed open after OK (EXIT_UI)");
    return EXIT_UI;
}

static void Restart(void)
{
    HANDLE token;
    TOKEN_PRIVILEGES tp = { 1 };
    if (OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, &token))
    {
        LookupPrivilegeValueW(NULL, SE_SHUTDOWN_NAME, &tp.Privileges[0].Luid);
        tp.Privileges[0].Attributes = SE_PRIVILEGE_ENABLED;
        AdjustTokenPrivileges(token, FALSE, &tp, 0, NULL, NULL);
        CloseHandle(token);
    }
    if (!ExitWindowsEx(EWX_REBOOT | EWX_FORCE, SHTDN_REASON_MAJOR_APPLICATION | SHTDN_REASON_FLAG_PLANNED))
        _wsystem(L"shutdown.exe /r /f /t 0");
}

/* ------------------------------------------------------------------ main */

static int Usage(void)
{
    fputws(L"dfctl - Deep Freeze Standard from the command line\n"
           L"  dfctl 0 <password>   restart Thawed\n"
           L"  dfctl 1 <password>   restart Frozen\n"
           L"  dfctl status         Frozen/Thawed (exit code 1 = frozen, 0 = thawed)\n"
           L"  /noreboot            only change the setting\n", stdout);
    return EXIT_USAGE;
}

static int Report(int code)
{
    static const wchar_t *text[] = {
        L"OK", L"Frozen", L"bad arguments", L"Deep Freeze is not installed, not running, or its window did not open",
        L"wrong Deep Freeze password", L"administrator approval refused", L"the Deep Freeze window was not as expected" };
    if (code >= 0 && code <= EXIT_UI && code != EXIT_FROZEN) fwprintf(code ? stderr : stdout, L"%ls\n", text[code]);
    return code;
}

int wmain(int argc, wchar_t **argv)
{
    BOOL noReboot = FALSE, hopped = FALSE;
    const wchar_t *a[4] = { 0 };
    int n = 0;
    for (int i = 1; i < argc; i++)
    {
        if (_wcsicmp(argv[i], L"/noreboot") == 0 || _wcsicmp(argv[i], L"-noreboot") == 0) noReboot = TRUE;
        else if (_wcsicmp(argv[i], L"/hopped") == 0) hopped = TRUE; /* internal: set by the SYSTEM session hop */
        else if (n < 4) a[n++] = argv[i];
    }
    if (n == 0) return Usage();

    if (_wcsicmp(a[0], L"status") == 0)
    {
        wchar_t s[64];
        if (!ReadStatus(s, 64)) return Report(EXIT_NO_DF);
        fwprintf(stdout, L"%ls\n", s);
        return _wcsicmp(s, L"Frozen") == 0 ? EXIT_FROZEN : EXIT_OK;
    }

    if (n != 2 || (wcscmp(a[0], L"0") != 0 && wcscmp(a[0], L"1") != 0)) return Usage();
    BOOL frozen = a[0][0] == L'1';
    /* The password is given on the command line, or, when the caller does not want it there (the TeacherHelper
       SYSTEM helper), the literal "-env" and the password itself in the DFCTL_PW environment variable, which a
       student cannot read from a SYSTEM process. "-env" is what travels on the hop's command line; DFCTL_PW
       rides along in the environment, so the password is only ever read just before it is typed. */
    const wchar_t *pwArg = a[1];

    wchar_t status[64];
    if (!ReadStatus(status, 64)) { DfLog(L"start: Deep Freeze registry key not found (EXIT_NO_DF)"); return Report(EXIT_NO_DF); }

    /* Same work, run again where it can be done; the copy reports through its exit code. */
    wchar_t args[1024];
    _snwprintf(args, 1024, L"%d \"%ls\"%ls", frozen ? 1 : 0, pwArg, noReboot ? L" /noreboot" : L"");
    args[1023] = 0;
    DWORD session = 0;
    ProcessIdToSessionId(GetCurrentProcessId(), &session);
    DfLog(L"start: session=%lu hopped=%d action=%s reboot=%d", session, hopped, frozen ? L"freeze" : L"thaw", !noReboot);
    /* Deep Freeze's dialog runs as SYSTEM, so only a SYSTEM process can drive it (a normal user, even an
       elevated admin, is blocked). When launched by a service in session 0 there is no desktop, so run a copy
       on the signed-in user's desktop (still SYSTEM). The /hopped copy must never hop again. */
    if (session == 0 && !hopped) return Report(RunInUserSession(args));
    if (session == 0) { DfLog(L"start: in session 0 with nobody signed in (EXIT_NO_DF)"); return Report(EXIT_NO_DF); }

    const wchar_t *password = pwArg;
    wchar_t envpw[256];
    if (wcscmp(pwArg, L"-env") == 0)
    {
        if (GetEnvironmentVariableW(L"DFCTL_PW", envpw, 256) == 0) { DfLog(L"start: DFCTL_PW not set (EXIT_BAD_PASSWORD)"); return Report(EXIT_BAD_PASSWORD); }
        password = envpw;
    }

    int code = SetBootState(password, frozen);
    if (code == EXIT_OK && !noReboot)
    {
        Report(code);
        fflush(stdout);
        DfLog(L"restarting the PC");
        Restart();
        return code;
    }
    DfLog(L"done: exit=%d%s", code, noReboot ? L" (no reboot requested)" : L"");
    return Report(code);
}
