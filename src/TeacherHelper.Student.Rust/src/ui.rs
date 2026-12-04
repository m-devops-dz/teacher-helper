use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, AtomicIsize, Ordering};
use std::sync::{Arc, Mutex};

use crate::actions::{kill_by_name, to_wide};
use crate::config::{lock_image_path, log_error, log_info, APP_NAME, APP_VERSION};
use crate::protocol::{CursorShapePayload, LockPayload, PointerPayload, ShareCursorPayload};

use windows_sys::Win32::Foundation::{
    FreeLibrary, BOOL, COLORREF, HWND, LPARAM, LRESULT, POINT, RECT, SIZE, WPARAM,
};
use windows_sys::Win32::Graphics::Gdi::{
    BeginPaint, CreateBitmap, CreateCompatibleDC, CreateDIBSection, CreateFontW, CreateSolidBrush,
    DeleteDC, DeleteObject, DrawTextW, Ellipse, EndPaint, EnumDisplayMonitors, FillRect,
    GetDIBits, GetObjectW, IntersectClipRect, InvalidateRect, RestoreDC, SaveDC, SelectObject,
    SetBkMode, SetDIBits, SetStretchBltMode, SetTextColor, StretchBlt, AC_SRC_ALPHA, AC_SRC_OVER,
    BITMAP, BITMAPINFO, BITMAPINFOHEADER, BI_RGB, BLENDFUNCTION, COLOR_BTNFACE, DIB_RGB_COLORS,
    DT_CALCRECT, DT_CENTER, DT_RTLREADING, DT_WORDBREAK, FW_BOLD, FW_NORMAL, HALFTONE, HBITMAP,
    HBRUSH, HDC, HMONITOR, PAINTSTRUCT, SRCCOPY, TRANSPARENT,
};
use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress, LoadLibraryW};
use windows_sys::Win32::UI::Controls::Dialogs::{
    GetOpenFileNameW, OFN_ALLOWMULTISELECT, OFN_EXPLORER, OFN_FILEMUSTEXIST, OFN_PATHMUSTEXIST,
    OPENFILENAMEW,
};
use windows_sys::Win32::UI::Input::KeyboardAndMouse::SetFocus;
use windows_sys::Win32::UI::Shell::{
    Shell_NotifyIconW, NIF_ICON, NIF_INFO, NIF_MESSAGE, NIF_TIP, NIIF_INFO, NIM_ADD, NIM_DELETE,
    NIM_MODIFY, NOTIFYICONDATAW,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    AppendMenuW, CallNextHookEx, CreateIconIndirect, CreatePopupMenu, CreateWindowExW,
    DefWindowProcW, DestroyIcon, DestroyMenu, DestroyWindow, DispatchMessageW, GetCursorPos,
    GetMessageW, GetSystemMetrics, GetWindowTextLengthW, GetWindowTextW, IsDialogMessageW,
    LoadIconW, MessageBoxW, PostMessageW, PostQuitMessage, RegisterClassW, SendMessageW,
    SetForegroundWindow, SetLayeredWindowAttributes, SetTimer, SetWindowPos, SetWindowsHookExW,
    ShowWindow, TrackPopupMenu, TranslateMessage, UnhookWindowsHookEx, UpdateLayeredWindow,
    BS_DEFPUSHBUTTON, BS_PUSHBUTTON, CW_USEDEFAULT, ES_AUTOHSCROLL, ES_PASSWORD, HHOOK, HICON,
    HWND_TOPMOST, ICONINFO, IDCANCEL, IDI_APPLICATION, IDOK, KBDLLHOOKSTRUCT, LWA_COLORKEY,
    MB_ICONERROR, MB_OK, MB_RIGHT, MB_RTLREADING, MB_TOPMOST, MF_GRAYED, MF_SEPARATOR, MF_STRING,
    MSG, MSLLHOOKSTRUCT, SM_CXSCREEN, SM_CXVIRTUALSCREEN, SM_CYSCREEN, SM_CYVIRTUALSCREEN,
    SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN, SWP_NOACTIVATE, SWP_NOMOVE, SWP_NOSIZE, SWP_SHOWWINDOW,
    SW_HIDE, SW_SHOW, TPM_BOTTOMALIGN, TPM_RIGHTALIGN, ULW_ALPHA, WH_KEYBOARD_LL, WH_MOUSE_LL,
    WM_APP, WM_CLOSE, WM_COMMAND, WM_DESTROY, WM_LBUTTONDBLCLK, WM_MOUSEMOVE, WM_PAINT,
    WM_RBUTTONUP, WM_SETFONT, WM_TIMER, WNDCLASSW, WS_BORDER, WS_CAPTION, WS_CHILD,
    WS_EX_DLGMODALFRAME, WS_EX_LAYERED, WS_EX_LAYOUTRTL, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW,
    WS_EX_TOPMOST, WS_EX_TRANSPARENT, WS_OVERLAPPED, WS_POPUP, WS_SYSMENU, WS_TABSTOP, WS_VISIBLE,
};

const WM_TRAY: u32 = WM_APP + 1;
const WM_UI_CMD: u32 = WM_APP + 2;
const TIMER_REASSERT: usize = 1;

const MENU_HELP: usize = 1001;
const MENU_EXIT: usize = 1002;
const MENU_PASSWORD_FIX: usize = 1003;
const MENU_SEND_FILE: usize = 1004;

const LLKHF_INJECTED: u32 = 0x10;
const LLMHF_INJECTED: u32 = 0x01;

pub enum UiCommand {
    SetStatus { text: String, connected: bool },
    SetHelp { raised: bool },
    SetPasswordFix { visible: bool },
    SetViewing { viewing: bool },
    Lock { payload: LockPayload, use_image: bool },
    Unlock,
    ReloadLockImage { enable_if_locked: bool },
    SetInputBlock { active: bool },
    SetAllowInjected { allow: bool },
    Pointer(PointerPayload),
    HidePointer,
    ShareCursorBegin { teacher_w: i32, teacher_h: i32 },
    ShareCursorEnd,
    ShareCursorShape(CursorShapePayload),
    ShareCursor(ShareCursorPayload),
    RaiseShareCursor,
    ShowBalloon { title: String, body: String },
}

static MAIN_HWND: AtomicIsize = AtomicIsize::new(0);
static LOCK_HWND: AtomicIsize = AtomicIsize::new(0);
static PTR_HWND: AtomicIsize = AtomicIsize::new(0);
static SHARE_CUR_HWND: AtomicIsize = AtomicIsize::new(0);

static BLOCK_ACTIVE: AtomicBool = AtomicBool::new(false);
static ALLOW_INJECTED: AtomicBool = AtomicBool::new(false);
static KB_HOOK: AtomicIsize = AtomicIsize::new(0);
static MOUSE_HOOK: AtomicIsize = AtomicIsize::new(0);

static ICON_ONLINE: AtomicIsize = AtomicIsize::new(0);
static ICON_OFFLINE: AtomicIsize = AtomicIsize::new(0);
static ICON_HELP: AtomicIsize = AtomicIsize::new(0);

struct CursorShape {
    width: i32,
    height: i32,
    hot_x: i32,
    hot_y: i32,
    pargb: Vec<u8>,
}

struct UiState {
    status_text: String,
    connected: bool,
    help_raised: bool,
    password_fix_visible: bool,
    locked: bool,
    viewing: bool,
    lock_text: String,
    lock_font_size: i32,
    lock_use_image: bool,
    lock_bmp: HBITMAP,
    lock_bmp_w: i32,
    lock_bmp_h: i32,
    ptr_color: COLORREF,
    share_cursor_active: bool,
    share_cursor_visible: bool,
    share_teacher_w: i32,
    share_teacher_h: i32,
    share_cur_last_shape: String,
    share_cur_last_w: i32,
    share_cur_last_h: i32,
    cursor_shapes: HashMap<String, CursorShape>,
    on_help_toggle: Option<Arc<dyn Fn() + Send + Sync>>,
    on_send_file: Option<Arc<dyn Fn() + Send + Sync>>,
    on_password_fix: Option<Arc<dyn Fn() + Send + Sync>>,
    on_exit_request: Option<Arc<dyn Fn() + Send + Sync>>,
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

pub fn run_ui_loop<H, S, P, E>(on_help_toggle: H, on_send_file: S, on_password_fix: P, on_exit_request: E)
where
    H: Fn() + Send + Sync + 'static,
    S: Fn() + Send + Sync + 'static,
    P: Fn() + Send + Sync + 'static,
    E: Fn() + Send + Sync + 'static,
{
    *UI_STATE.lock().unwrap() = Some(UiState {
        status_text: "غير متصل بالأستاذ".to_string(),
        connected: false,
        help_raised: false,
        password_fix_visible: false,
        locked: false,
        viewing: false,
        lock_text: "الشاشة مقفلة من طرف الأستاذ".to_string(),
        lock_font_size: 42,
        lock_use_image: false,
        lock_bmp: 0,
        lock_bmp_w: 0,
        lock_bmp_h: 0,
        ptr_color: 0x002222EE, // red BGR
        share_cursor_active: false,
        share_cursor_visible: false,
        share_teacher_w: 1920,
        share_teacher_h: 1080,
        share_cur_last_shape: String::new(),
        share_cur_last_w: 0,
        share_cur_last_h: 0,
        cursor_shapes: HashMap::new(),
        on_help_toggle: Some(Arc::new(on_help_toggle)),
        on_send_file: Some(Arc::new(on_send_file)),
        on_password_fix: Some(Arc::new(on_password_fix)),
        on_exit_request: Some(Arc::new(on_exit_request)),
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
            WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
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

        // 4) Separate teacher cursor overlay during screen share (per-pixel alpha via UpdateLayeredWindow)
        let cur_cls = to_wide("TeacherHelperRustShareCur");
        let wc_cur = WNDCLASSW {
            lpfnWndProc: Some(DefWindowProcW),
            hInstance: hinst,
            lpszClassName: cur_cls.as_ptr(),
            ..std::mem::zeroed()
        };
        RegisterClassW(&wc_cur);
        let cur_hwnd = CreateWindowExW(
            WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE,
            cur_cls.as_ptr(),
            to_wide("ShareCur").as_ptr(),
            WS_POPUP,
            0, 0, 32, 32,
            0, 0, hinst, std::ptr::null(),
        );
        SHARE_CUR_HWND.store(cur_hwnd as isize, Ordering::Relaxed);

        // Create distinct monitor tray icons (matching C# TrayIcon.cs colors)
        ICON_ONLINE.store(make_monitor_icon(58, 160, 216) as isize, Ordering::Relaxed);
        ICON_OFFLINE.store(make_monitor_icon(140, 140, 140) as isize, Ordering::Relaxed);
        ICON_HELP.store(make_monitor_icon(230, 130, 0) as isize, Ordering::Relaxed);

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
        if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
            if st.lock_bmp != 0 {
                DeleteObject(st.lock_bmp);
                st.lock_bmp = 0;
            }
        }
        for ic in [&ICON_ONLINE, &ICON_OFFLINE, &ICON_HELP] {
            let h = ic.swap(0, Ordering::Relaxed) as HICON;
            if h != 0 {
                DestroyIcon(h);
            }
        }
        DestroyWindow(cur_hwnd);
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
    let cur_hwnd = SHARE_CUR_HWND.load(Ordering::Relaxed) as HWND;

    for cmd in cmds {
        match cmd {
            UiCommand::SetStatus { text, connected } => {
                let help_raised = {
                    let mut g = UI_STATE.lock().unwrap();
                    if let Some(ref mut st) = *g {
                        st.status_text = text.clone();
                        st.connected = connected;
                        st.help_raised
                    } else {
                        false
                    }
                };
                tray_update(main_hwnd, &text, connected, help_raised);
            }
            UiCommand::SetHelp { raised } => {
                let (text, connected) = {
                    let mut g = UI_STATE.lock().unwrap();
                    if let Some(ref mut st) = *g {
                        st.help_raised = raised;
                        (st.status_text.clone(), st.connected)
                    } else {
                        (String::new(), false)
                    }
                };
                tray_update(main_hwnd, &text, connected, raised);
            }
            UiCommand::SetPasswordFix { visible } => {
                if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
                    st.password_fix_visible = visible;
                }
            }
            UiCommand::SetViewing { viewing } => {
                let locked = {
                    let mut g = UI_STATE.lock().unwrap();
                    if let Some(ref mut st) = *g {
                        st.viewing = viewing;
                        st.locked
                    } else {
                        false
                    }
                };
                if viewing {
                    ShowWindow(lock_hwnd, SW_HIDE);
                } else if locked {
                    let vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
                    let vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
                    let vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
                    let vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
                    SetWindowPos(lock_hwnd, HWND_TOPMOST, vx, vy, vw, vh, SWP_SHOWWINDOW);
                    ShowWindow(lock_hwnd, SW_SHOW);
                    SetForegroundWindow(lock_hwnd);
                    InvalidateRect(lock_hwnd, std::ptr::null(), 1);
                }
            }
            UiCommand::Lock { payload, use_image } => {
                let (need_load, is_viewing) = {
                    let mut g = UI_STATE.lock().unwrap();
                    if let Some(ref mut st) = *g {
                        st.locked = true;
                        st.lock_use_image = use_image;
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
                        (use_image && st.lock_bmp == 0, st.viewing)
                    } else {
                        (false, false)
                    }
                };
                if need_load {
                    reload_lock_image();
                }
                if !is_viewing {
                    let vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
                    let vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
                    let vw = GetSystemMetrics(SM_CXVIRTUALSCREEN);
                    let vh = GetSystemMetrics(SM_CYVIRTUALSCREEN);
                    SetWindowPos(lock_hwnd, HWND_TOPMOST, vx, vy, vw, vh, SWP_SHOWWINDOW);
                    ShowWindow(lock_hwnd, SW_SHOW);
                    SetForegroundWindow(lock_hwnd);
                    InvalidateRect(lock_hwnd, std::ptr::null(), 1);
                }
            }
            UiCommand::Unlock => {
                if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
                    st.locked = false;
                }
                ShowWindow(lock_hwnd, SW_HIDE);
            }
            UiCommand::ReloadLockImage { enable_if_locked } => {
                reload_lock_image();
                let locked = {
                    let mut g = UI_STATE.lock().unwrap();
                    if let Some(ref mut st) = *g {
                        if enable_if_locked && st.lock_bmp != 0 {
                            st.lock_use_image = true;
                        }
                        st.locked
                    } else {
                        false
                    }
                };
                if locked {
                    InvalidateRect(lock_hwnd, std::ptr::null(), 1);
                }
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
            UiCommand::ShareCursorBegin { teacher_w, teacher_h } => {
                if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
                    st.share_cursor_active = true;
                    st.share_cursor_visible = false;
                    if teacher_w > 0 && teacher_h > 0 {
                        st.share_teacher_w = teacher_w;
                        st.share_teacher_h = teacher_h;
                    }
                    st.share_cur_last_shape.clear();
                    st.share_cur_last_w = 0;
                    st.share_cur_last_h = 0;
                }
                ShowWindow(cur_hwnd, SW_HIDE);
            }
            UiCommand::ShareCursorEnd => {
                if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
                    st.share_cursor_active = false;
                    st.share_cursor_visible = false;
                    st.share_cur_last_shape.clear();
                }
                ShowWindow(cur_hwnd, SW_HIDE);
            }
            UiCommand::ShareCursorShape(shape_payload) => {
                use base64::engine::general_purpose::STANDARD as B64;
                use base64::Engine;
                if let Ok(png_bytes) = B64.decode(&shape_payload.png) {
                    if let Some((w, h, pargb)) = decode_pargb_png_gdiplus(&png_bytes) {
                        if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
                            st.cursor_shapes.insert(
                                shape_payload.id,
                                CursorShape {
                                    width: w,
                                    height: h,
                                    hot_x: shape_payload.hot_x,
                                    hot_y: shape_payload.hot_y,
                                    pargb,
                                },
                            );
                        }
                    }
                }
            }
            UiCommand::ShareCursor(p) => {
                update_share_cursor(cur_hwnd, &p);
            }
            UiCommand::RaiseShareCursor => {
                let visible = UI_STATE
                    .lock()
                    .unwrap()
                    .as_ref()
                    .map(|s| s.share_cursor_active && s.share_cursor_visible)
                    .unwrap_or(false);
                if visible {
                    SetWindowPos(
                        cur_hwnd,
                        HWND_TOPMOST,
                        0,
                        0,
                        0,
                        0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW,
                    );
                }
            }
            UiCommand::ShowBalloon { title, body } => {
                tray_balloon(main_hwnd, &title, &body);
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
            let show_lock = UI_STATE
                .lock()
                .unwrap()
                .as_ref()
                .map(|s| s.locked && !s.viewing)
                .unwrap_or(false);
            if show_lock {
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
                let cb = UI_STATE.lock().unwrap().as_ref().and_then(|s| s.on_help_toggle.clone());
                if let Some(cb) = cb {
                    cb();
                }
            }
            0
        }
        WM_COMMAND => {
            let id = wparam & 0xFFFF;
            if id == MENU_HELP {
                let cb = UI_STATE.lock().unwrap().as_ref().and_then(|s| s.on_help_toggle.clone());
                if let Some(cb) = cb {
                    cb();
                }
            } else if id == MENU_SEND_FILE {
                let cb = UI_STATE.lock().unwrap().as_ref().and_then(|s| s.on_send_file.clone());
                if let Some(cb) = cb {
                    std::thread::spawn(move || cb());
                }
            } else if id == MENU_PASSWORD_FIX {
                let cb = UI_STATE.lock().unwrap().as_ref().and_then(|s| s.on_password_fix.clone());
                if let Some(cb) = cb {
                    cb();
                }
            } else if id == MENU_EXIT {
                let cb = UI_STATE.lock().unwrap().as_ref().and_then(|s| s.on_exit_request.clone());
                if let Some(cb) = cb {
                    cb();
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

            let (text, font_px, use_img, bmp, bmp_w, bmp_h) = {
                let g = UI_STATE.lock().unwrap();
                match g.as_ref() {
                    Some(st) => (
                        st.lock_text.clone(),
                        st.lock_font_size,
                        st.lock_use_image,
                        st.lock_bmp,
                        st.lock_bmp_w,
                        st.lock_bmp_h,
                    ),
                    None => (String::new(), 42, false, 0, 0, 0),
                }
            };

            // Enumerate all monitors so each monitor gets its own image framing and centered text.
            let vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
            let vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
            let mut monitors = enumerate_monitors();
            if monitors.is_empty() {
                monitors.push(RECT {
                    left: vx,
                    top: vy,
                    right: vx + GetSystemMetrics(SM_CXVIRTUALSCREEN),
                    bottom: vy + GetSystemMetrics(SM_CYVIRTUALSCREEN),
                });
            }

            let font = CreateFontW(
                -font_px, 0, 0, 0, FW_BOLD as i32, 0, 0, 0, 1, 0, 0, 0, 0,
                to_wide("Segoe UI").as_ptr(),
            );
            let old_font = SelectObject(hdc, font);
            SetBkMode(hdc, TRANSPARENT as i32);
            SetTextColor(hdc, 0x00FFFFFF);
            let wide = to_wide(&text);

            let mem_dc = if use_img && bmp != 0 && bmp_w > 0 && bmp_h > 0 {
                let dc = CreateCompatibleDC(hdc);
                if dc != 0 {
                    SelectObject(dc, bmp);
                }
                dc
            } else {
                0
            };

            for m in monitors {
                let mr = RECT {
                    left: m.left - vx,
                    top: m.top - vy,
                    right: m.right - vx,
                    bottom: m.bottom - vy,
                };
                let mw = mr.right - mr.left;
                let mh = mr.bottom - mr.top;
                if mw <= 0 || mh <= 0 {
                    continue;
                }

                // 1) Draw background image (UniformToFill / cover, clipped to monitor rect)
                if mem_dc != 0 {
                    let saved = SaveDC(hdc);
                    IntersectClipRect(hdc, mr.left, mr.top, mr.right, mr.bottom);
                    SetStretchBltMode(hdc, HALFTONE as i32);
                    let scale = (mw as f64 / bmp_w as f64).max(mh as f64 / bmp_h as f64);
                    let dw = (bmp_w as f64 * scale).round() as i32;
                    let dh = (bmp_h as f64 * scale).round() as i32;
                    let dx = mr.left + (mw - dw) / 2;
                    let dy = mr.top + (mh - dh) / 2;
                    StretchBlt(hdc, dx, dy, dw, dh, mem_dc, 0, 0, bmp_w, bmp_h, SRCCOPY);
                    RestoreDC(hdc, saved);
                }

                // 2) Draw centered multi-line RTL lock text inside this monitor
                if !text.is_empty() {
                    let pad = (mw / 12).clamp(24, 120);
                    let mut calc_rc = RECT {
                        left: mr.left + pad,
                        top: mr.top,
                        right: mr.right - pad,
                        bottom: mr.bottom,
                    };
                    let th = DrawTextW(
                        hdc,
                        wide.as_ptr(),
                        (wide.len() - 1) as i32,
                        &mut calc_rc,
                        DT_CALCRECT | DT_CENTER | DT_WORDBREAK | DT_RTLREADING,
                    );
                    let mut draw_rc = RECT {
                        left: mr.left + pad,
                        top: mr.top + ((mh - th) / 2).max(0),
                        right: mr.right - pad,
                        bottom: mr.bottom,
                    };
                    DrawTextW(
                        hdc,
                        wide.as_ptr(),
                        (wide.len() - 1) as i32,
                        &mut draw_rc,
                        DT_CENTER | DT_WORDBREAK | DT_RTLREADING,
                    );
                }
            }

            if mem_dc != 0 {
                DeleteDC(mem_dc);
            }
            SelectObject(hdc, old_font);
            DeleteObject(font);

            EndPaint(hwnd, &ps);
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

unsafe fn enumerate_monitors() -> Vec<RECT> {
    unsafe extern "system" fn cb(_hm: HMONITOR, _hdc: HDC, lprc: *mut RECT, data: LPARAM) -> BOOL {
        if !lprc.is_null() && data != 0 {
            let list = &mut *(data as *mut Vec<RECT>);
            list.push(*lprc);
        }
        1
    }
    let mut rects: Vec<RECT> = Vec::new();
    EnumDisplayMonitors(0, std::ptr::null(), Some(cb), &mut rects as *mut Vec<RECT> as LPARAM);
    rects
}

unsafe fn reload_lock_image() {
    let path = lock_image_path();
    let loaded = if path.exists() {
        load_darkened_bitmap_gdiplus(&path)
    } else {
        None
    };
    if let Some(ref mut st) = *UI_STATE.lock().unwrap() {
        if st.lock_bmp != 0 {
            DeleteObject(st.lock_bmp);
            st.lock_bmp = 0;
            st.lock_bmp_w = 0;
            st.lock_bmp_h = 0;
        }
        if let Some((hbmp, w, h)) = loaded {
            st.lock_bmp = hbmp;
            st.lock_bmp_w = w;
            st.lock_bmp_h = h;
        }
    }
}

/// Decodes JPEG/PNG/BMP via Windows built-in `gdiplus.dll` (present since WinXP / Win7 SP0),
/// darkens it ~45% so white lock text stays legible, and returns `(HBITMAP, width, height)`.
unsafe fn load_darkened_bitmap_gdiplus(path: &std::path::Path) -> Option<(HBITMAP, i32, i32)> {
    #[repr(C)]
    struct GdiplusStartupInput {
        version: u32,
        debug_event_callback: usize,
        suppress_background_thread: i32,
        suppress_external_codecs: i32,
    }

    type FnStartup = unsafe extern "system" fn(*mut usize, *const GdiplusStartupInput, *mut std::ffi::c_void) -> i32;
    type FnShutdown = unsafe extern "system" fn(usize);
    type FnCreateFromFile = unsafe extern "system" fn(*const u16, *mut *mut std::ffi::c_void) -> i32;
    type FnCreateHbitmap = unsafe extern "system" fn(*mut std::ffi::c_void, *mut HBITMAP, u32) -> i32;
    type FnDisposeImage = unsafe extern "system" fn(*mut std::ffi::c_void) -> i32;

    let hmod = LoadLibraryW(to_wide("gdiplus.dll").as_ptr());
    if hmod == 0 {
        return None;
    }

    let get_fn = |name: &[u8]| -> Option<*const std::ffi::c_void> {
        let p = GetProcAddress(hmod, name.as_ptr());
        p.map(|f| f as *const std::ffi::c_void)
    };

    let result = (|| -> Option<(HBITMAP, i32, i32)> {
        let startup: FnStartup = std::mem::transmute(get_fn(b"GdiplusStartup\0")?);
        let shutdown: FnShutdown = std::mem::transmute(get_fn(b"GdiplusShutdown\0")?);
        let from_file: FnCreateFromFile = std::mem::transmute(get_fn(b"GdipCreateBitmapFromFile\0")?);
        let to_hbm: FnCreateHbitmap = std::mem::transmute(get_fn(b"GdipCreateHBITMAPFromBitmap\0")?);
        let dispose: FnDisposeImage = std::mem::transmute(get_fn(b"GdipDisposeImage\0")?);

        let mut token: usize = 0;
        let input = GdiplusStartupInput {
            version: 1,
            debug_event_callback: 0,
            suppress_background_thread: 0,
            suppress_external_codecs: 0,
        };
        let st = startup(&mut token, &input, std::ptr::null_mut());
        if st != 0 {
            log_error(&format!("GdiplusStartup failed with status {st}"));
            return None;
        }

        let wide_path = to_wide(&path.to_string_lossy());
        let mut gp_bmp: *mut std::ffi::c_void = std::ptr::null_mut();
        let mut hbmp: HBITMAP = 0;
        let st_load = from_file(wide_path.as_ptr(), &mut gp_bmp);
        if st_load == 0 && !gp_bmp.is_null() {
            let st_hbm = to_hbm(gp_bmp, &mut hbmp, 0xFF141B2B);
            if st_hbm != 0 {
                log_error(&format!("GdipCreateHBITMAPFromBitmap failed with status {st_hbm}"));
            }
            dispose(gp_bmp);
        } else {
            log_error(&format!("GdipCreateBitmapFromFile failed with status {st_load} for {}", path.display()));
        }
        shutdown(token);

        if hbmp == 0 {
            return None;
        }

        let mut bm: BITMAP = std::mem::zeroed();
        if GetObjectW(hbmp, std::mem::size_of::<BITMAP>() as i32, &mut bm as *mut _ as *mut _) == 0
            || bm.bmWidth <= 0
            || bm.bmHeight <= 0
        {
            DeleteObject(hbmp);
            return None;
        }

        // Apply a ~45% dark shade in-place so the white lock text is always crisp.
        let mut bmi = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: bm.bmWidth,
                biHeight: -bm.bmHeight,
                biPlanes: 1,
                biBitCount: 32,
                biCompression: BI_RGB,
                ..std::mem::zeroed()
            },
            bmiColors: [std::mem::zeroed(); 1],
        };
        let mut pixels = vec![0u8; (bm.bmWidth as usize) * (bm.bmHeight as usize) * 4];
        let dc = CreateCompatibleDC(0);
        if dc != 0 {
            if GetDIBits(dc, hbmp, 0, bm.bmHeight as u32, pixels.as_mut_ptr() as *mut _, &mut bmi, DIB_RGB_COLORS) != 0 {
                for px in pixels.chunks_exact_mut(4) {
                    px[0] = ((px[0] as u16 * 140) >> 8) as u8;
                    px[1] = ((px[1] as u16 * 140) >> 8) as u8;
                    px[2] = ((px[2] as u16 * 140) >> 8) as u8;
                }
                SetDIBits(dc, hbmp, 0, bm.bmHeight as u32, pixels.as_ptr() as *const _, &bmi, DIB_RGB_COLORS);
            }
            DeleteDC(dc);
        }

        Some((hbmp, bm.bmWidth, bm.bmHeight))
    })();

    FreeLibrary(hmod);
    result
}

/// Decodes a PNG (e.g. teacher cursor shape) into 32-bit premultiplied BGRA (`PixelFormat32bppPARGB`)
/// via Windows built-in `gdiplus.dll` so `UpdateLayeredWindow` renders crisp per-pixel alpha on Win7 SP0+.
unsafe fn decode_pargb_png_gdiplus(png_bytes: &[u8]) -> Option<(i32, i32, Vec<u8>)> {
    #[repr(C)]
    struct GdiplusStartupInput {
        version: u32,
        debug_event_callback: usize,
        suppress_background_thread: i32,
        suppress_external_codecs: i32,
    }
    #[repr(C)]
    struct GpRect {
        x: i32,
        y: i32,
        width: i32,
        height: i32,
    }
    #[repr(C)]
    struct GpBitmapData {
        width: u32,
        height: u32,
        stride: i32,
        pixel_format: i32,
        scan0: *mut u8,
        reserved: usize,
    }

    const IMAGE_LOCK_MODE_READ: u32 = 1;
    const PIXEL_FORMAT_32BPP_PARGB: i32 = 0xE200B;

    type FnStartup = unsafe extern "system" fn(*mut usize, *const GdiplusStartupInput, *mut std::ffi::c_void) -> i32;
    type FnShutdown = unsafe extern "system" fn(usize);
    type FnCreateFromFile = unsafe extern "system" fn(*const u16, *mut *mut std::ffi::c_void) -> i32;
    type FnGetDim = unsafe extern "system" fn(*mut std::ffi::c_void, *mut u32) -> i32;
    type FnLockBits = unsafe extern "system" fn(*mut std::ffi::c_void, *const GpRect, u32, i32, *mut GpBitmapData) -> i32;
    type FnUnlockBits = unsafe extern "system" fn(*mut std::ffi::c_void, *mut GpBitmapData) -> i32;
    type FnDisposeImage = unsafe extern "system" fn(*mut std::ffi::c_void) -> i32;

    // Write to a tiny temp file so we don't need ole32/CreateStreamOnHGlobal imports
    let mut tmp = std::env::temp_dir();
    tmp.push(format!("th-cur-{}.png", std::process::id()));
    std::fs::write(&tmp, png_bytes).ok()?;

    let hmod = LoadLibraryW(to_wide("gdiplus.dll").as_ptr());
    if hmod == 0 {
        let _ = std::fs::remove_file(&tmp);
        return None;
    }

    let get_fn = |name: &[u8]| -> Option<*const std::ffi::c_void> {
        GetProcAddress(hmod, name.as_ptr()).map(|f| f as *const std::ffi::c_void)
    };

    let result = (|| -> Option<(i32, i32, Vec<u8>)> {
        let startup: FnStartup = std::mem::transmute(get_fn(b"GdiplusStartup\0")?);
        let shutdown: FnShutdown = std::mem::transmute(get_fn(b"GdiplusShutdown\0")?);
        let from_file: FnCreateFromFile = std::mem::transmute(get_fn(b"GdipCreateBitmapFromFile\0")?);
        let get_w: FnGetDim = std::mem::transmute(get_fn(b"GdipGetImageWidth\0")?);
        let get_h: FnGetDim = std::mem::transmute(get_fn(b"GdipGetImageHeight\0")?);
        let lock_bits: FnLockBits = std::mem::transmute(get_fn(b"GdipBitmapLockBits\0")?);
        let unlock_bits: FnUnlockBits = std::mem::transmute(get_fn(b"GdipBitmapUnlockBits\0")?);
        let dispose: FnDisposeImage = std::mem::transmute(get_fn(b"GdipDisposeImage\0")?);

        let mut token: usize = 0;
        let input = GdiplusStartupInput {
            version: 1,
            debug_event_callback: 0,
            suppress_background_thread: 0,
            suppress_external_codecs: 0,
        };
        if startup(&mut token, &input, std::ptr::null_mut()) != 0 {
            return None;
        }

        let wide_path = to_wide(&tmp.to_string_lossy());
        let mut gp_bmp: *mut std::ffi::c_void = std::ptr::null_mut();
        let mut out: Option<(i32, i32, Vec<u8>)> = None;
        if from_file(wide_path.as_ptr(), &mut gp_bmp) == 0 && !gp_bmp.is_null() {
            let mut w = 0u32;
            let mut h = 0u32;
            if get_w(gp_bmp, &mut w) == 0 && get_h(gp_bmp, &mut h) == 0 && w > 0 && h > 0 && w <= 256 && h <= 256 {
                let rect = GpRect {
                    x: 0,
                    y: 0,
                    width: w as i32,
                    height: h as i32,
                };
                let mut data: GpBitmapData = std::mem::zeroed();
                if lock_bits(gp_bmp, &rect, IMAGE_LOCK_MODE_READ, PIXEL_FORMAT_32BPP_PARGB, &mut data) == 0
                    && !data.scan0.is_null()
                {
                    let row_bytes = (w as usize) * 4;
                    let mut pixels = vec![0u8; row_bytes * (h as usize)];
                    let stride = data.stride;
                    for y in 0..(h as usize) {
                        let src_ptr = if stride >= 0 {
                            data.scan0.add(y * (stride as usize))
                        } else {
                            data.scan0.sub(y * ((-stride) as usize))
                        };
                        std::ptr::copy_nonoverlapping(src_ptr, pixels.as_mut_ptr().add(y * row_bytes), row_bytes);
                    }
                    unlock_bits(gp_bmp, &mut data);
                    out = Some((w as i32, h as i32, pixels));
                }
            }
            dispose(gp_bmp);
        }
        shutdown(token);
        out
    })();

    FreeLibrary(hmod);
    let _ = std::fs::remove_file(&tmp);
    result
}

unsafe fn update_share_cursor(cur_hwnd: HWND, p: &ShareCursorPayload) {
    let (sw, sh) = crate::watch::primary_screen_size();
    let mut need_blit: Option<(i32, i32, i32, i32, Vec<u8>)> = None;
    let pos: Option<(i32, i32)>;

    {
        let mut g = UI_STATE.lock().unwrap();
        let Some(ref mut st) = *g else { return };
        if !st.share_cursor_active || !p.visible {
            st.share_cursor_visible = false;
            drop(g);
            ShowWindow(cur_hwnd, SW_HIDE);
            return;
        }
        let Some(shape) = st.cursor_shapes.get(&p.shape) else {
            st.share_cursor_visible = false;
            drop(g);
            ShowWindow(cur_hwnd, SW_HIDE);
            return;
        };

        let tw = st.share_teacher_w.max(1) as f64;
        let th = st.share_teacher_h.max(1) as f64;
        let scale = (sw as f64 / tw).min(sh as f64 / th);
        if scale <= 0.0 {
            return;
        }
        let video_w = tw * scale;
        let video_h = th * scale;
        let left = (sw as f64 - video_w) / 2.0;
        let top = (sh as f64 - video_h) / 2.0;
        let size = scale.max(0.75);

        let draw_w = ((shape.width as f64 * size).round() as i32).clamp(1, 256);
        let draw_h = ((shape.height as f64 * size).round() as i32).clamp(1, 256);
        let px = (left + p.x.clamp(0.0, 1.0) * video_w - shape.hot_x as f64 * size).round() as i32;
        let py = (top + p.y.clamp(0.0, 1.0) * video_h - shape.hot_y as f64 * size).round() as i32;

        st.share_cursor_visible = true;
        pos = Some((px, py));

        if st.share_cur_last_shape != p.shape || st.share_cur_last_w != draw_w || st.share_cur_last_h != draw_h {
            st.share_cur_last_shape = p.shape.clone();
            st.share_cur_last_w = draw_w;
            st.share_cur_last_h = draw_h;
            need_blit = Some((shape.width, shape.height, draw_w, draw_h, shape.pargb.clone()));
        }
    }

    let Some((px, py)) = pos else { return };

    if let Some((src_w, src_h, dst_w, dst_h, pargb)) = need_blit {
        let bmi = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: dst_w,
                biHeight: -dst_h, // top-down
                biPlanes: 1,
                biBitCount: 32,
                biCompression: BI_RGB,
                ..std::mem::zeroed()
            },
            bmiColors: [std::mem::zeroed(); 1],
        };
        let mut bits: *mut std::ffi::c_void = std::ptr::null_mut();
        let mem_dc = CreateCompatibleDC(0);
        let hbmp = CreateDIBSection(mem_dc, &bmi, DIB_RGB_COLORS, &mut bits, 0, 0);
        if mem_dc != 0 && hbmp != 0 && !bits.is_null() {
            let dst = std::slice::from_raw_parts_mut(bits as *mut u8, (dst_w * dst_h * 4) as usize);
            if src_w == dst_w && src_h == dst_h && pargb.len() == dst.len() {
                dst.copy_from_slice(&pargb);
            } else {
                // Nearest-neighbor scale of premultiplied BGRA (crisp for pixel-art cursors)
                for y in 0..dst_h {
                    let sy = ((y as i64 * src_h as i64) / dst_h as i64).clamp(0, (src_h - 1) as i64) as usize;
                    for x in 0..dst_w {
                        let sx = ((x as i64 * src_w as i64) / dst_w as i64).clamp(0, (src_w - 1) as i64) as usize;
                        let si = (sy * (src_w as usize) + sx) * 4;
                        let di = ((y as usize) * (dst_w as usize) + (x as usize)) * 4;
                        if si + 4 <= pargb.len() && di + 4 <= dst.len() {
                            dst[di..di + 4].copy_from_slice(&pargb[si..si + 4]);
                        }
                    }
                }
            }
            let old = SelectObject(mem_dc, hbmp);
            let pt_dst = POINT { x: px, y: py };
            let sz = SIZE { cx: dst_w, cy: dst_h };
            let pt_src = POINT { x: 0, y: 0 };
            let blend = BLENDFUNCTION {
                BlendOp: AC_SRC_OVER as u8,
                BlendFlags: 0,
                SourceConstantAlpha: 255,
                AlphaFormat: AC_SRC_ALPHA as u8,
            };
            UpdateLayeredWindow(cur_hwnd, 0, &pt_dst, &sz, mem_dc, &pt_src, 0, &blend, ULW_ALPHA);
            SelectObject(mem_dc, old);
        }
        if hbmp != 0 {
            DeleteObject(hbmp);
        }
        if mem_dc != 0 {
            DeleteDC(mem_dc);
        }
    }

    SetWindowPos(
        cur_hwnd,
        HWND_TOPMOST,
        px,
        py,
        0,
        0,
        SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW,
    );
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
    let (status, help_raised, password_fix_visible) = {
        let g = UI_STATE.lock().unwrap();
        match g.as_ref() {
            Some(st) => (st.status_text.clone(), st.help_raised, st.password_fix_visible),
            None => (String::new(), false, false),
        }
    };
    let menu = CreatePopupMenu();
    AppendMenuW(menu, MF_STRING | MF_GRAYED, 0, to_wide(&status).as_ptr());
    AppendMenuW(menu, MF_SEPARATOR, 0, std::ptr::null());
    AppendMenuW(menu, MF_STRING, MENU_SEND_FILE, to_wide("إرسال ملف إلى الأستاذ...").as_ptr());
    let help_label = if help_raised {
        "إلغاء طلب المساعدة"
    } else {
        "طلب مساعدة من الأستاذ"
    };
    AppendMenuW(menu, MF_STRING, MENU_HELP, to_wide(help_label).as_ptr());
    if password_fix_visible {
        AppendMenuW(
            menu,
            MF_STRING,
            MENU_PASSWORD_FIX,
            to_wide("إدخال كلمة سر القسم الصحيحة...").as_ptr(),
        );
    }
    AppendMenuW(menu, MF_SEPARATOR, 0, std::ptr::null());
    AppendMenuW(menu, MF_STRING, MENU_EXIT, to_wide("خروج (للأستاذ فقط)...").as_ptr());

    let mut pt = POINT { x: 0, y: 0 };
    GetCursorPos(&mut pt);
    SetForegroundWindow(hwnd);
    TrackPopupMenu(menu, TPM_RIGHTALIGN | TPM_BOTTOMALIGN, pt.x, pt.y, 0, hwnd, std::ptr::null());
    DestroyMenu(menu);
}

unsafe fn pick_tray_icon(connected: bool, help_raised: bool) -> HICON {
    let h = if help_raised {
        ICON_HELP.load(Ordering::Relaxed)
    } else if connected {
        ICON_ONLINE.load(Ordering::Relaxed)
    } else {
        ICON_OFFLINE.load(Ordering::Relaxed)
    } as HICON;
    if h != 0 {
        h
    } else {
        LoadIconW(0, IDI_APPLICATION)
    }
}

/// Draws a crisp 32x32 monitor glyph with alpha transparency (matching C# TrayIcon.cs).
unsafe fn make_monitor_icon(r: u8, g: u8, b: u8) -> HICON {
    const W: i32 = 32;
    const H: i32 = 32;
    let bmi = BITMAPINFO {
        bmiHeader: BITMAPINFOHEADER {
            biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
            biWidth: W,
            biHeight: -H, // top-down
            biPlanes: 1,
            biBitCount: 32,
            biCompression: BI_RGB,
            ..std::mem::zeroed()
        },
        bmiColors: [std::mem::zeroed(); 1],
    };
    let mut bits: *mut std::ffi::c_void = std::ptr::null_mut();
    let color_bmp = CreateDIBSection(0, &bmi, DIB_RGB_COLORS, &mut bits, 0, 0);
    if color_bmp == 0 || bits.is_null() {
        return 0;
    }

    let pixels = std::slice::from_raw_parts_mut(bits as *mut u32, (W * H) as usize);
    pixels.fill(0); // fully transparent

    let fill_rect = |buf: &mut [u32], x0: i32, y0: i32, rw: i32, rh: i32, cr: u8, cg: u8, cb: u8| {
        let px = ((0xFFu32) << 24) | ((cr as u32) << 16) | ((cg as u32) << 8) | (cb as u32);
        for y in y0.max(0)..(y0 + rh).min(H) {
            for x in x0.max(0)..(x0 + rw).min(W) {
                buf[(y * W + x) as usize] = px;
            }
        }
    };

    // Monitor bezel, white screen, neck, and stand
    fill_rect(pixels, 2, 4, 28, 19, r, g, b);
    fill_rect(pixels, 5, 7, 22, 13, 255, 255, 255);
    fill_rect(pixels, 13, 23, 6, 4, r, g, b);
    fill_rect(pixels, 8, 27, 16, 3, r, g, b);

    let mask_bmp = CreateBitmap(W, H, 1, 1, std::ptr::null());
    let ii = ICONINFO {
        fIcon: 1,
        xHotspot: 0,
        yHotspot: 0,
        hbmMask: mask_bmp,
        hbmColor: color_bmp,
    };
    let hicon = CreateIconIndirect(&ii);
    DeleteObject(color_bmp);
    if mask_bmp != 0 {
        DeleteObject(mask_bmp);
    }
    hicon
}

unsafe fn tray_add(hwnd: HWND, status: &str) {
    let mut nid = make_nid(hwnd, status);
    nid.uFlags = NIF_ICON | NIF_MESSAGE | NIF_TIP;
    nid.uCallbackMessage = WM_TRAY;
    nid.hIcon = pick_tray_icon(false, false);
    Shell_NotifyIconW(NIM_ADD, &nid);
}

unsafe fn tray_update(hwnd: HWND, status: &str, connected: bool, help_raised: bool) {
    let mut nid = make_nid(hwnd, status);
    nid.uFlags = NIF_TIP | NIF_ICON;
    nid.hIcon = pick_tray_icon(connected, help_raised);
    Shell_NotifyIconW(NIM_MODIFY, &nid);
}

unsafe fn tray_remove(hwnd: HWND) {
    let nid = make_nid(hwnd, "");
    Shell_NotifyIconW(NIM_DELETE, &nid);
}

unsafe fn tray_balloon(hwnd: HWND, title: &str, body: &str) {
    if hwnd == 0 {
        return;
    }
    let mut nid: NOTIFYICONDATAW = std::mem::zeroed();
    nid.cbSize = std::mem::size_of::<NOTIFYICONDATAW>() as u32;
    nid.hWnd = hwnd;
    nid.uID = 1;
    nid.uFlags = NIF_INFO;
    nid.dwInfoFlags = NIIF_INFO;
    let tw: Vec<u16> = title.encode_utf16().take(63).collect();
    for (i, &c) in tw.iter().enumerate() {
        nid.szInfoTitle[i] = c;
    }
    let bw: Vec<u16> = body.encode_utf16().take(255).collect();
    for (i, &c) in bw.iter().enumerate() {
        nid.szInfo[i] = c;
    }
    Shell_NotifyIconW(NIM_MODIFY, &nid);
}

pub fn pick_files() -> Vec<String> {
    let mut buf = vec![0u16; 32 * 1024];
    let filter = to_wide("كل الملفات (*.*)\0*.*\0");
    let title = to_wide("إرسال ملفات إلى الأستاذ");
    let mut ofn: OPENFILENAMEW = unsafe { std::mem::zeroed() };
    ofn.lStructSize = std::mem::size_of::<OPENFILENAMEW>() as u32;
    ofn.hwndOwner = 0;
    ofn.lpstrFilter = filter.as_ptr();
    ofn.lpstrFile = buf.as_mut_ptr();
    ofn.nMaxFile = buf.len() as u32;
    ofn.lpstrTitle = title.as_ptr();
    ofn.Flags = OFN_EXPLORER | OFN_ALLOWMULTISELECT | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST;

    if unsafe { GetOpenFileNameW(&mut ofn) } == 0 {
        return Vec::new();
    }

    let mut parts: Vec<String> = Vec::new();
    let mut start = 0usize;
    while start < buf.len() {
        let end = buf[start..].iter().position(|&c| c == 0).unwrap_or(0);
        if end == 0 {
            break;
        }
        parts.push(String::from_utf16_lossy(&buf[start..start + end]));
        start += end + 1;
    }
    if parts.is_empty() {
        return Vec::new();
    }
    if parts.len() == 1 {
        return vec![parts[0].clone()];
    }
    let dir = std::path::PathBuf::from(&parts[0]);
    parts[1..]
        .iter()
        .map(|name| dir.join(name).to_string_lossy().to_string())
        .collect()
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

pub fn show_error_box(title: &str, msg: &str) {
    unsafe {
        MessageBoxW(
            0,
            to_wide(msg).as_ptr(),
            to_wide(title).as_ptr(),
            MB_OK | MB_ICONERROR | MB_TOPMOST | MB_RTLREADING | MB_RIGHT,
        );
    }
}

struct PwdDlgState {
    done: bool,
    accepted: bool,
    edit_hwnd: HWND,
    text: String,
}

static PWD_DLG_OPEN: AtomicBool = AtomicBool::new(false);
static PWD_DLG_STATE: Mutex<Option<PwdDlgState>> = Mutex::new(None);

/// Shows a small modal Win32 password dialog (RTL) on the UI thread.
/// Returns `Some(password)` if the user clicked OK / pressed Enter, or `None` if cancelled.
pub fn prompt_password(title: &str, label: &str) -> Option<String> {
    if PWD_DLG_OPEN.swap(true, Ordering::SeqCst) {
        return None;
    }
    let result = unsafe { run_password_dialog(title, label) };
    PWD_DLG_OPEN.store(false, Ordering::SeqCst);
    result
}

unsafe fn run_password_dialog(title: &str, label: &str) -> Option<String> {
    let hinst = GetModuleHandleW(std::ptr::null());
    let cls_name = to_wide("TeacherHelperRustPwdDlg");
    let wc = WNDCLASSW {
        lpfnWndProc: Some(pwd_wnd_proc),
        hInstance: hinst,
        hbrBackground: (COLOR_BTNFACE + 1) as HBRUSH,
        lpszClassName: cls_name.as_ptr(),
        ..std::mem::zeroed()
    };
    RegisterClassW(&wc);

    let dlg_w = 360;
    let dlg_h = 158;
    let sx = GetSystemMetrics(SM_CXSCREEN);
    let sy = GetSystemMetrics(SM_CYSCREEN);
    let x = ((sx - dlg_w) / 2).max(0);
    let y = ((sy - dlg_h) / 2).max(0);

    let dlg = CreateWindowExW(
        WS_EX_DLGMODALFRAME | WS_EX_TOPMOST | WS_EX_LAYOUTRTL,
        cls_name.as_ptr(),
        to_wide(title).as_ptr(),
        WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_VISIBLE,
        x, y, dlg_w, dlg_h,
        0, 0, hinst, std::ptr::null(),
    );
    if dlg == 0 {
        return None;
    }

    let font = CreateFontW(
        -15, 0, 0, 0, FW_NORMAL as i32, 0, 0, 0, 1, 0, 0, 0, 0,
        to_wide("Segoe UI").as_ptr(),
    );

    let lbl = CreateWindowExW(
        0,
        to_wide("STATIC").as_ptr(),
        to_wide(label).as_ptr(),
        WS_CHILD | WS_VISIBLE,
        16, 14, 312, 22,
        dlg, 0, hinst, std::ptr::null(),
    );
    let edit = CreateWindowExW(
        0,
        to_wide("EDIT").as_ptr(),
        to_wide("").as_ptr(),
        WS_CHILD | WS_VISIBLE | WS_BORDER | WS_TABSTOP | (ES_PASSWORD as u32) | (ES_AUTOHSCROLL as u32),
        16, 42, 312, 26,
        dlg, 100, hinst, std::ptr::null(),
    );
    let ok_btn = CreateWindowExW(
        0,
        to_wide("BUTTON").as_ptr(),
        to_wide("موافق").as_ptr(),
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | (BS_DEFPUSHBUTTON as u32),
        16, 82, 92, 28,
        dlg, IDOK as isize, hinst, std::ptr::null(),
    );
    let cancel_btn = CreateWindowExW(
        0,
        to_wide("BUTTON").as_ptr(),
        to_wide("إلغاء").as_ptr(),
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | (BS_PUSHBUTTON as u32),
        116, 82, 92, 28,
        dlg, IDCANCEL as isize, hinst, std::ptr::null(),
    );

    if font != 0 {
        for ctl in [lbl, edit, ok_btn, cancel_btn] {
            SendMessageW(ctl, WM_SETFONT, font as WPARAM, 1);
        }
    }

    *PWD_DLG_STATE.lock().unwrap() = Some(PwdDlgState {
        done: false,
        accepted: false,
        edit_hwnd: edit,
        text: String::new(),
    });

    ShowWindow(dlg, SW_SHOW);
    SetForegroundWindow(dlg);
    SetFocus(edit);

    let mut msg: MSG = std::mem::zeroed();
    loop {
        let is_done = PWD_DLG_STATE.lock().unwrap().as_ref().map(|s| s.done).unwrap_or(true);
        if is_done {
            break;
        }
        let r = GetMessageW(&mut msg, 0, 0, 0);
        if r <= 0 {
            if r == 0 {
                PostQuitMessage(msg.wParam as i32);
            }
            break;
        }
        if IsDialogMessageW(dlg, &msg) == 0 {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

    DestroyWindow(dlg);
    if font != 0 {
        DeleteObject(font);
    }

    let final_state = PWD_DLG_STATE.lock().unwrap().take();
    match final_state {
        Some(s) if s.accepted => Some(s.text),
        _ => None,
    }
}

unsafe extern "system" fn pwd_wnd_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    match msg {
        WM_COMMAND => {
            let id = (wparam & 0xFFFF) as i32;
            if id == IDOK {
                if let Some(ref mut st) = *PWD_DLG_STATE.lock().unwrap() {
                    let len = GetWindowTextLengthW(st.edit_hwnd);
                    if len > 0 {
                        let mut buf = vec![0u16; (len + 1) as usize];
                        let n = GetWindowTextW(st.edit_hwnd, buf.as_mut_ptr(), buf.len() as i32);
                        st.text = String::from_utf16_lossy(&buf[..n.max(0) as usize]);
                    }
                    st.accepted = true;
                    st.done = true;
                }
                return 0;
            } else if id == IDCANCEL {
                if let Some(ref mut st) = *PWD_DLG_STATE.lock().unwrap() {
                    st.accepted = false;
                    st.done = true;
                }
                return 0;
            }
            DefWindowProcW(hwnd, msg, wparam, lparam)
        }
        WM_CLOSE => {
            if let Some(ref mut st) = *PWD_DLG_STATE.lock().unwrap() {
                st.accepted = false;
                st.done = true;
            }
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn gdiplus_decodes_jpeg_to_hbitmap() {
        let mut path = std::env::temp_dir();
        path.push("teacher-helper-gdiplus-test.jpg");
        let rgb = vec![200u8; 64 * 48 * 3];
        let mut jpg = Vec::new();
        jpeg_encoder::Encoder::new(&mut jpg, 80)
            .encode(&rgb, 64, 48, jpeg_encoder::ColorType::Rgb)
            .expect("jpeg encode");
        std::fs::write(&path, &jpg).expect("write temp jpg");

        let res = unsafe { load_darkened_bitmap_gdiplus(&path) };
        let _ = std::fs::remove_file(&path);

        let (hbmp, w, h) = res.expect("GDI+ should decode JPEG to HBITMAP");
        assert_ne!(hbmp, 0);
        assert_eq!(w, 64);
        assert_eq!(h, 48);
        unsafe {
            DeleteObject(hbmp);
        }
    }
}
