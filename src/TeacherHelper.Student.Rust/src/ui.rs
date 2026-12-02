use std::sync::atomic::{AtomicBool, AtomicIsize, Ordering};
use std::sync::Mutex;

use crate::actions::{kill_by_name, to_wide};
use crate::config::{log_info, APP_NAME, APP_VERSION};
use crate::protocol::{LockPayload, PointerPayload};

use windows_sys::Win32::Foundation::{COLORREF, HWND, LPARAM, LRESULT, POINT, RECT, WPARAM};
use windows_sys::Win32::Graphics::Gdi::{
    BeginPaint, CreateFontW, CreateSolidBrush, DeleteObject, DrawTextW, Ellipse, EndPaint,
    FillRect, InvalidateRect, SelectObject, SetBkMode, SetTextColor, DT_CENTER, DT_VCENTER,
    DT_WORDBREAK, FW_BOLD, PAINTSTRUCT, TRANSPARENT,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Shell::{
    Shell_NotifyIconW, NIF_ICON, NIF_MESSAGE, NIF_TIP, NIM_ADD, NIM_DELETE, NIM_MODIFY,
    NOTIFYICONDATAW,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    AppendMenuW, CallNextHookEx, CreatePopupMenu, CreateWindowExW, DefWindowProcW, DestroyMenu,
    DestroyWindow, DispatchMessageW, GetCursorPos, GetMessageW, GetSystemMetrics, LoadIconW,
    PostMessageW, PostQuitMessage, RegisterClassW, SetForegroundWindow, SetLayeredWindowAttributes,
    SetTimer, SetWindowPos, SetWindowsHookExW, ShowWindow, TrackPopupMenu, TranslateMessage,
    UnhookWindowsHookEx, CW_USEDEFAULT, HHOOK, HWND_TOPMOST, IDI_APPLICATION, KBDLLHOOKSTRUCT,
    LWA_COLORKEY, MF_GRAYED, MF_SEPARATOR, MF_STRING, MSG, MSLLHOOKSTRUCT, SM_CXVIRTUALSCREEN,
    SM_CYVIRTUALSCREEN, SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN, SWP_NOACTIVATE, SWP_NOMOVE,
    SWP_NOSIZE, SWP_SHOWWINDOW, SW_HIDE, SW_SHOW, TPM_BOTTOMALIGN, TPM_RIGHTALIGN, WH_KEYBOARD_LL,
    WH_MOUSE_LL, WM_APP, WM_CLOSE, WM_COMMAND, WM_DESTROY, WM_LBUTTONDBLCLK, WM_MOUSEMOVE,
    WM_PAINT, WM_RBUTTONUP, WM_TIMER, WNDCLASSW, WS_EX_LAYERED, WS_EX_LAYOUTRTL, WS_EX_NOACTIVATE,
    WS_EX_TOOLWINDOW, WS_EX_TOPMOST, WS_EX_TRANSPARENT, WS_POPUP,
};

const WM_TRAY: u32 = WM_APP + 1;
const WM_UI_CMD: u32 = WM_APP + 2;
const TIMER_REASSERT: usize = 1;

const MENU_HELP: usize = 1001;
const MENU_EXIT: usize = 1002;

const LLKHF_INJECTED: u32 = 0x10;
const LLMHF_INJECTED: u32 = 0x01;

pub enum UiCommand {
    SetStatus { text: String, connected: bool },
    SetHelp { raised: bool },
    Lock(LockPayload),
    Unlock,
    SetInputBlock { active: bool },
    SetAllowInjected { allow: bool },
    Pointer(PointerPayload),
    HidePointer,
}

static MAIN_HWND: AtomicIsize = AtomicIsize::new(0);
static LOCK_HWND: AtomicIsize = AtomicIsize::new(0);
static PTR_HWND: AtomicIsize = AtomicIsize::new(0);

static BLOCK_ACTIVE: AtomicBool = AtomicBool::new(false);
static ALLOW_INJECTED: AtomicBool = AtomicBool::new(false);
static KB_HOOK: AtomicIsize = AtomicIsize::new(0);
static MOUSE_HOOK: AtomicIsize = AtomicIsize::new(0);

struct UiState {
    status_text: String,
    connected: bool,
    help_raised: bool,
    locked: bool,
    lock_text: String,
    lock_font_size: i32,
    ptr_color: COLORREF,
    on_help_toggle: Option<Box<dyn Fn() + Send>>,
    on_exit_request: Option<Box<dyn Fn() + Send>>,
}

static UI_STATE: Mutex<Option<UiState>> = Mutex::new(None);
static CMD_QUEUE: Mutex<Vec<UiCommand>> = Mutex::new(Vec::new());

pub fn post_ui(cmd: UiCommand) {
    if let Ok(mut q) = CMD_QUEUE.lock() {
        q.push(cmd);
    }
    let hwnd = MAIN_HWND.load(Ordering::Relaxed);
    if hwnd != 0 {
        unsafe {
            PostMessageW(hwnd as HWND, WM_UI_CMD, 0, 0);
        }
    }
}

pub fn run_ui_loop<H, E>(on_help_toggle: H, on_exit_request: E)
where
    H: Fn() + Send + 'static,
    E: Fn() + Send + 'static,
{
    *UI_STATE.lock().unwrap() = Some(UiState {
        status_text: "غير متصل بالأستاذ".to_string(),
        connected: false,
        help_raised: false,
        locked: false,
        lock_text: "الشاشة مقفلة من طرف الأستاذ".to_string(),
        lock_font_size: 42,
        ptr_color: 0x002222EE, // red BGR
        on_help_toggle: Some(Box::new(on_help_toggle)),
        on_exit_request: Some(Box::new(on_exit_request)),
    });

    unsafe {
        let hinst = GetModuleHandleW(std::ptr::null());

        // 1) Hidden message/tray window
        let main_cls = to_wide("TeacherHelperRustMain");
        let wc_main = WNDCLASSW {
            lpfnWndProc: Some(main_wnd_proc),
            hInstance: hinst,
            lpszClassName: main_cls.as_ptr(),
            ..std::mem::zeroed()
        };
        RegisterClassW(&wc_main);
        let main_hwnd = CreateWindowExW(
            0,
            main_cls.as_ptr(),
            to_wide(APP_NAME).as_ptr(),
            0,
            CW_USEDEFAULT, CW_USEDEFAULT, 0, 0,
            0, 0, hinst, std::ptr::null(),
        );
        MAIN_HWND.store(main_hwnd as isize, Ordering::Relaxed);

        // 2) Fullscreen lock window (created once, shown/hidden on lock/unlock)
        let lock_cls = to_wide("TeacherHelperRustLock");
        let wc_lock = WNDCLASSW {
            lpfnWndProc: Some(lock_wnd_proc),
            hInstance: hinst,
            lpszClassName: lock_cls.as_ptr(),
            ..std::mem::zeroed()
        };
        RegisterClassW(&wc_lock);
        let vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        let vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        let vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        let vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        let lock_hwnd = CreateWindowExW(
            WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_LAYOUTRTL,
            lock_cls.as_ptr(),
            to_wide(APP_NAME).as_ptr(),
            WS_POPUP,
            vx, vy, vw, vh,
            0, 0, hinst, std::ptr::null(),
        );
        LOCK_HWND.store(lock_hwnd as isize, Ordering::Relaxed);

        // 3) Teacher pointer overlay (48x48 click-through circle)
        let ptr_cls = to_wide("TeacherHelperRustPtr");
        let wc_ptr = WNDCLASSW {
            lpfnWndProc: Some(ptr_wnd_proc),
            hInstance: hinst,
            lpszClassName: ptr_cls.as_ptr(),
            ..std::mem::zeroed()
        };
        RegisterClassW(&wc_ptr);
        let ptr_hwnd = CreateWindowExW(
            WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE,
            ptr_cls.as_ptr(),
            to_wide("Ptr").as_ptr(),
            WS_POPUP,
            0, 0, 48, 48,
            0, 0, hinst, std::ptr::null(),
        );
        SetLayeredWindowAttributes(ptr_hwnd, 0x00FF00FF, 0, LWA_COLORKEY); // magenta transparent key
        PTR_HWND.store(ptr_hwnd as isize, Ordering::Relaxed);

        // Add tray icon & start reassert timer
        tray_add(main_hwnd, "غير متصل بالأستاذ");
        SetTimer(main_hwnd, TIMER_REASSERT, 500, None);

        // Drain any commands queued before window creation
        process_commands();

        let mut msg: MSG = std::mem::zeroed();
        while GetMessageW(&mut msg, 0, 0, 0) > 0 {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        set_hooks(false);
        tray_remove(main_hwnd);
        DestroyWindow(ptr_hwnd);
        DestroyWindow(lock_hwnd);
    }
}

unsafe fn process_commands() {
    let cmds: Vec<UiCommand> = {
        let mut q = CMD_QUEUE.lock().unwrap();
        std::mem::take(&mut *q)
    };
    let main_hwnd = MAIN_HWND.load(Ordering::Relaxed) as HWND;
    let lock_hwnd = LOCK_HWND.load(Ordering::Relaxed) as HWND;
    let ptr_hwnd = PTR_HWND.load(Ordering::Relaxed) as HWND;

    for cmd in cmds {
        match cmd {
            UiCommand::SetStatus { text, connected } => {
                if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
                    st.status_text = text.clone();
                    st.connected = connected;
                }
                tray_update_tip(main_hwnd, &text);
            }
            UiCommand::SetHelp { raised } => {
                if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
                    st.help_raised = raised;
                }
            }
            UiCommand::Lock(payload) => {
                if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
                    st.locked = true;
                    st.lock_text = if payload.text.trim().is_empty() {
                        "الشاشة مقفلة من طرف الأستاذ".to_string()
                    } else {
                        payload.text
                    };
                    st.lock_font_size = if payload.font_size >= 16.0 {
                        payload.font_size.min(96.0) as i32
                    } else {
                        42
                    };
                }
                let vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
                let vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
                let vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
                let vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
                SetWindowPos(lock_hwnd, HWND_TOPMOST, vx, vy, vw, vh, SWP_SHOWWINDOW);
                ShowWindow(lock_hwnd, SW_SHOW);
                SetForegroundWindow(lock_hwnd);
                InvalidateRect(lock_hwnd, std::ptr::null(), 1);
            }
            UiCommand::Unlock => {
                if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
                    st.locked = false;
                }
                ShowWindow(lock_hwnd, SW_HIDE);
            }
            UiCommand::SetInputBlock { active } => {
                BLOCK_ACTIVE.store(active, Ordering::Relaxed);
                set_hooks(active);
            }
            UiCommand::SetAllowInjected { allow } => {
                ALLOW_INJECTED.store(allow, Ordering::Relaxed);
            }
            UiCommand::Pointer(p) => {
                if !p.visible {
                    ShowWindow(ptr_hwnd, SW_HIDE);
                } else {
                    let (sw, sh) = crate::watch::primary_screen_size();
                    let x = (p.x.clamp(0.0, 1.0) * sw as f64).round() as i32 - 24;
                    let y = (p.y.clamp(0.0, 1.0) * sh as f64).round() as i32 - 24;
                    if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
                        st.ptr_color = match p.button.as_str() {
                            "left" => 0x0000A5FF,  // orange BGR
                            "right" => 0x00FF8000, // blue BGR
                            _ => 0x002222EE,       // red BGR
                        };
                    }
                    SetWindowPos(ptr_hwnd, HWND_TOPMOST, x, y, 48, 48, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                    InvalidateRect(ptr_hwnd, std::ptr::null(), 1);
                }
            }
            UiCommand::HidePointer => {
                ShowWindow(ptr_hwnd, SW_HIDE);
            }
        }
    }
}

unsafe extern "system" fn main_wnd_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    match msg {
        WM_UI_CMD => {
            process_commands();
            0
        }
        WM_TIMER if wparam == TIMER_REASSERT => {
            let locked = UI_STATE.lock().unwrap().as_ref().map(|s| s.locked).unwrap_or(false);
            if locked {
                let lock_hwnd = LOCK_HWND.load(Ordering::Relaxed) as HWND;
                SetWindowPos(lock_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
                SetForegroundWindow(lock_hwnd);
                kill_by_name("Taskmgr");
            }
            0
        }
        WM_TRAY => {
            let ev = (lparam & 0xFFFF) as u32;
            if ev == WM_RBUTTONUP {
                show_tray_menu(hwnd);
            } else if ev == WM_LBUTTONDBLCLK {
                if let Some(ref st) = *UI_STATE.lock().unwrap() {
                    if let Some(ref cb) = st.on_help_toggle {
                        cb();
                    }
                }
            }
            0
        }
        WM_COMMAND => {
            let id = wparam & 0xFFFF;
            if id == MENU_HELP {
                if let Some(ref st) = *UI_STATE.lock().unwrap() {
                    if let Some(ref cb) = st.on_help_toggle {
                        cb();
                    }
                }
            } else if id == MENU_EXIT {
                if let Some(ref st) = *UI_STATE.lock().unwrap() {
                    if let Some(ref cb) = st.on_exit_request {
                        cb();
                    }
                }
            }
            0
        }
        WM_DESTROY => {
            PostQuitMessage(0);
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

unsafe extern "system" fn lock_wnd_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    match msg {
        WM_CLOSE => 0, // Refuse Alt+F4 / user close
        WM_PAINT => {
            let mut ps: PAINTSTRUCT = std::mem::zeroed();
            let hdc = BeginPaint(hwnd, &mut ps);
            let bg = CreateSolidBrush(0x002B1B14); // dark navy BGR
            FillRect(hdc, &ps.rcPaint, bg);
            DeleteObject(bg);

            let (text, font_px) = {
                let g = UI_STATE.lock().unwrap();
                match g.as_ref() {
                    Some(st) => (st.lock_text.clone(), st.lock_font_size),
                    None => (String::new(), 42),
                }
            };
            let font = CreateFontW(
                -font_px, 0, 0, 0, FW_BOLD as i32, 0, 0, 0, 1, 0, 0, 0, 0,
                to_wide("Segoe UI").as_ptr(),
            );
            let old = SelectObject(hdc, font);
            SetBkMode(hdc, TRANSPARENT as i32);
            SetTextColor(hdc, 0x00FFFFFF);
            let mut rc: RECT = ps.rcPaint;
            let wide = to_wide(&text);
            DrawTextW(hdc, wide.as_ptr(), (wide.len() - 1) as i32, &mut rc, DT_CENTER | DT_VCENTER | DT_WORDBREAK);
            SelectObject(hdc, old);
            DeleteObject(font);

            EndPaint(hwnd, &ps);
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

unsafe extern "system" fn ptr_wnd_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    match msg {
        WM_PAINT => {
            let mut ps: PAINTSTRUCT = std::mem::zeroed();
            let hdc = BeginPaint(hwnd, &mut ps);
            let key_bg = CreateSolidBrush(0x00FF00FF);
            FillRect(hdc, &ps.rcPaint, key_bg);
            DeleteObject(key_bg);

            let color = UI_STATE.lock().unwrap().as_ref().map(|s| s.ptr_color).unwrap_or(0x002222EE);
            let brush = CreateSolidBrush(color);
            let old = SelectObject(hdc, brush);
            Ellipse(hdc, 4, 4, 44, 44);
            SelectObject(hdc, old);
            DeleteObject(brush);
            EndPaint(hwnd, &ps);
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

unsafe fn show_tray_menu(hwnd: HWND) {
    let (status, help_raised) = {
        let g = UI_STATE.lock().unwrap();
        match g.as_ref() {
            Some(st) => (st.status_text.clone(), st.help_raised),
            None => (String::new(), false),
        }
    };
    let menu = CreatePopupMenu();
    AppendMenuW(menu, MF_STRING | MF_GRAYED, 0, to_wide(&status).as_ptr());
    AppendMenuW(menu, MF_SEPARATOR, 0, std::ptr::null());
    let help_label = if help_raised {
        "إلغاء طلب المساعدة"
    } else {
        "طلب مساعدة من الأستاذ"
    };
    AppendMenuW(menu, MF_STRING, MENU_HELP, to_wide(help_label).as_ptr());
    AppendMenuW(menu, MF_SEPARATOR, 0, std::ptr::null());
    AppendMenuW(menu, MF_STRING, MENU_EXIT, to_wide("خروج (للأستاذ فقط)").as_ptr());

    let mut pt = POINT { x: 0, y: 0 };
    GetCursorPos(&mut pt);
    SetForegroundWindow(hwnd);
    TrackPopupMenu(menu, TPM_RIGHTALIGN | TPM_BOTTOMALIGN, pt.x, pt.y, 0, hwnd, std::ptr::null());
    DestroyMenu(menu);
}

unsafe fn tray_add(hwnd: HWND, status: &str) {
    let mut nid = make_nid(hwnd, status);
    nid.uFlags = NIF_ICON | NIF_MESSAGE | NIF_TIP;
    nid.uCallbackMessage = WM_TRAY;
    nid.hIcon = LoadIconW(0, IDI_APPLICATION);
    Shell_NotifyIconW(NIM_ADD, &nid);
}

unsafe fn tray_update_tip(hwnd: HWND, status: &str) {
    let mut nid = make_nid(hwnd, status);
    nid.uFlags = NIF_TIP;
    Shell_NotifyIconW(NIM_MODIFY, &nid);
}

unsafe fn tray_remove(hwnd: HWND) {
    let nid = make_nid(hwnd, "");
    Shell_NotifyIconW(NIM_DELETE, &nid);
}

fn make_nid(hwnd: HWND, status: &str) -> NOTIFYICONDATAW {
    let mut nid: NOTIFYICONDATAW = unsafe { std::mem::zeroed() };
    nid.cbSize = std::mem::size_of::<NOTIFYICONDATAW>() as u32;
    nid.hWnd = hwnd;
    nid.uID = 1;
    let tip = format!("{APP_NAME} — {status} (v{APP_VERSION}-rust)");
    let wide: Vec<u16> = tip.encode_utf16().take(127).collect();
    for (i, &c) in wide.iter().enumerate() {
        nid.szTip[i] = c;
    }
    nid
}

unsafe fn set_hooks(enable: bool) {
    let old_kb = KB_HOOK.swap(0, Ordering::Relaxed) as HHOOK;
    if old_kb != 0 {
        UnhookWindowsHookEx(old_kb);
    }
    let old_m = MOUSE_HOOK.swap(0, Ordering::Relaxed) as HHOOK;
    if old_m != 0 {
        UnhookWindowsHookEx(old_m);
    }
    if !enable {
        return;
    }
    let hmod = GetModuleHandleW(std::ptr::null());
    let kb = SetWindowsHookExW(WH_KEYBOARD_LL, Some(kb_hook_proc), hmod, 0);
    let m = SetWindowsHookExW(WH_MOUSE_LL, Some(mouse_hook_proc), hmod, 0);
    KB_HOOK.store(kb as isize, Ordering::Relaxed);
    MOUSE_HOOK.store(m as isize, Ordering::Relaxed);
    log_info("Low-level input hooks installed");
}

unsafe extern "system" fn kb_hook_proc(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code >= 0 && BLOCK_ACTIVE.load(Ordering::Relaxed) {
        let info = &*(lparam as *const KBDLLHOOKSTRUCT);
        let injected = ALLOW_INJECTED.load(Ordering::Relaxed) && (info.flags & LLKHF_INJECTED) != 0;
        if !injected {
            return 1;
        }
    }
    CallNextHookEx(KB_HOOK.load(Ordering::Relaxed) as HHOOK, code, wparam, lparam)
}

unsafe extern "system" fn mouse_hook_proc(code: i32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if code >= 0 && BLOCK_ACTIVE.load(Ordering::Relaxed) && (wparam as u32) != WM_MOUSEMOVE {
        let info = &*(lparam as *const MSLLHOOKSTRUCT);
        let injected = ALLOW_INJECTED.load(Ordering::Relaxed) && (info.flags & LLMHF_INJECTED) != 0;
        if !injected {
            return 1;
        }
    }
    CallNextHookEx(MOUSE_HOOK.load(Ordering::Relaxed) as HHOOK, code, wparam, lparam)
}

pub fn request_quit() {
    let hwnd = MAIN_HWND.load(Ordering::Relaxed);
    if hwnd != 0 {
        unsafe {
            PostMessageW(hwnd as HWND, WM_DESTROY, 0, 0);
        }
    }
}
