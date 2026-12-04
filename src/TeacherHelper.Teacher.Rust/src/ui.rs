use std::collections::{HashMap, HashSet};
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicIsize, Ordering};
use std::sync::{Arc, Mutex, OnceLock};

use crate::config::{to_wide, APP_NAME, APP_VERSION};
use crate::thumbs;

use windows_sys::Win32::Foundation::{COLORREF, HWND, LPARAM, LRESULT, POINT, RECT, WPARAM};
use windows_sys::Win32::Graphics::Gdi::{
    BeginPaint, BitBlt, CreateCompatibleBitmap, CreateCompatibleDC, CreateFontW, CreatePen,
    CreateSolidBrush, DeleteDC, DeleteObject, DrawTextW, EndPaint, FillRect, FrameRect,
    InvalidateRect, RoundRect, SelectObject, SetBkColor, SetBkMode, SetStretchBltMode,
    SetTextColor, StretchBlt, CLEARTYPE_QUALITY, DT_CENTER, DT_END_ELLIPSIS, DT_LEFT,
    DT_RTLREADING, DT_SINGLELINE, DT_VCENTER, FW_BOLD, FW_NORMAL, FW_SEMIBOLD, HALFTONE, HBRUSH,
    HDC, HFONT, PAINTSTRUCT, PS_SOLID, SRCCOPY, TRANSPARENT,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Controls::{
    ImageList_Create, ImageList_Destroy, InitCommonControlsEx, SetScrollInfo, CDDS_ITEMPREPAINT,
    CDDS_PREPAINT, CDDS_SUBITEM, CDRF_DODEFAULT, CDRF_NEWFONT, CDRF_NOTIFYITEMDRAW,
    CDRF_NOTIFYSUBITEMDRAW, ICC_LISTVIEW_CLASSES, ILC_COLOR32, INITCOMMONCONTROLSEX, LVCFMT_LEFT,
    LVCF_FMT, LVCF_SUBITEM, LVCF_TEXT, LVCF_WIDTH, LVCOLUMNW, LVIF_TEXT, LVITEMW, LVIS_SELECTED,
    LVM_DELETEALLITEMS, LVM_GETITEMCOUNT, LVM_GETITEMSTATE, LVM_GETNEXTITEM, LVM_INSERTCOLUMNW,
    LVM_INSERTITEMW, LVM_SETEXTENDEDLISTVIEWSTYLE, LVM_SETIMAGELIST, LVM_SETITEMSTATE,
    LVM_SETITEMTEXTW, LVNI_SELECTED, LVSIL_SMALL, LVS_EX_DOUBLEBUFFER, LVS_EX_FULLROWSELECT,
    LVS_REPORT, LVS_SHOWSELALWAYS, NMHDR, NMLVCUSTOMDRAW, NM_CUSTOMDRAW, NM_DBLCLK, NM_RCLICK,
};
use windows_sys::Win32::UI::Controls::Dialogs::{
    GetOpenFileNameW, OFN_ALLOWMULTISELECT, OFN_EXPLORER, OFN_FILEMUSTEXIST, OFN_PATHMUSTEXIST,
    OPENFILENAMEW,
};
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
    GetKeyState, ReleaseCapture, SetCapture, SetFocus, TrackMouseEvent, TME_LEAVE, TRACKMOUSEEVENT,
    VK_CONTROL,
};
use windows_sys::Win32::UI::Shell::{
    Shell_NotifyIconW, NIF_ICON, NIF_INFO, NIF_MESSAGE, NIF_TIP, NIIF_INFO, NIM_ADD, NIM_DELETE,
    NIM_MODIFY, NOTIFYICONDATAW,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    AppendMenuW, CreatePopupMenu, CreateWindowExW, DefWindowProcW, DestroyMenu, DestroyWindow,
    DispatchMessageW, GetClientRect, GetCursorPos, GetMessageW, GetParent, GetSystemMetrics,
    GetWindowTextLengthW, GetWindowTextW, IsDialogMessageW, LoadCursorW, LoadIconW, MessageBoxW,
    MoveWindow, PostMessageW, PostQuitMessage, RegisterClassW, SendMessageW, SetForegroundWindow,
    ShowWindow, TrackPopupMenu, TranslateMessage, BM_GETCHECK, BM_SETCHECK, BS_AUTOCHECKBOX,
    CBS_DROPDOWNLIST, CB_ADDSTRING, CB_GETCURSEL, CB_SETCURSEL, CS_DBLCLKS, CS_HREDRAW, CS_VREDRAW,
    ES_AUTOHSCROLL, IDCANCEL, IDC_ARROW, IDC_HAND, IDI_APPLICATION, IDOK, IDYES, MB_ICONERROR,
    MB_ICONWARNING, MB_OK, MB_RIGHT, MB_RTLREADING, MB_YESNO, MF_CHECKED, MF_SEPARATOR,
    MF_STRING, MF_UNCHECKED, MSG,
    SB_LINEDOWN, SB_LINEUP, SB_PAGEDOWN, SB_PAGEUP, SB_THUMBTRACK, SB_VERT, SCROLLINFO, SIF_PAGE,
    SIF_POS, SIF_RANGE, SM_CXSCREEN, SM_CYSCREEN, SW_HIDE, SW_RESTORE, SW_SHOW, TPM_LEFTALIGN,
    TPM_TOPALIGN, WM_APP, WM_CLOSE, WM_COMMAND, WM_CTLCOLORSTATIC, WM_DESTROY, WM_ERASEBKGND,
    WM_LBUTTONDBLCLK, WM_LBUTTONDOWN, WM_LBUTTONUP, WM_MOUSEMOVE, WM_MOUSEWHEEL, WM_NOTIFY,
    WM_PAINT, WM_RBUTTONUP, WM_SETFONT, WM_SIZE, WM_VSCROLL, WNDCLASSW, WS_BORDER, WS_CAPTION,
    WS_CHILD, WS_CLIPCHILDREN, WS_EX_DLGMODALFRAME, WS_EX_LAYOUTRTL, WS_EX_TOPMOST, WS_OVERLAPPED,
    WS_OVERLAPPEDWINDOW, WS_SYSMENU, WS_TABSTOP, WS_VISIBLE, WS_VSCROLL,
};

pub const MAIN_CLASS_NAME: &str = "TeacherHelperRustTeacherMain";
pub const WM_SHOW_MAIN: u32 = WM_APP + 3;

const WM_MOUSELEAVE: u32 = 0x02A3;
const WM_REFRESH_UI: u32 = WM_APP + 1;
const WM_TRAY: u32 = WM_APP + 2;
const WM_BALLOON: u32 = WM_APP + 4;
const WM_THUMB_UPDATED: u32 = WM_APP + 5;

pub const CMD_LOCK: usize = 2001;
pub const CMD_UNLOCK: usize = 2002;
pub const CMD_SHARE_TOGGLE: usize = 2003;
pub const CMD_WATCH: usize = 2004;
pub const CMD_SEND_FILE: usize = 2005;
pub const CMD_RUN: usize = 2006;
pub const CMD_CLEAN: usize = 2007;
pub const CMD_CLEAR_HELP: usize = 2008;
pub const CMD_SHUTDOWN: usize = 2009;
pub const CMD_RESTART: usize = 2010;
pub const CMD_PASSWORD: usize = 2011;
pub const CMD_LOCK_TEXT: usize = 2012;
pub const CMD_REMOVE_OFFLINE: usize = 2013;
pub const CMD_WATCH_CONTROL: usize = 2014;
pub const CMD_TOGGLE_VIEW: usize = 2015;
pub const CMD_SHARE_SETTINGS: usize = 2016;
pub const CMD_STUDENT_FILES_MENU: usize = 2017;
pub const CMD_TOGGLE_STUDENT_FILES: usize = 2018;
pub const CMD_OPEN_STUDENT_FILES: usize = 2019;
pub const CMD_STUDENT_FILES_MAX_MB: usize = 2020;
pub const CMD_CLEAR_SENT_FILES: usize = 2021;

const CMD_TRAY_SHOW: usize = 2901;
const CMD_TRAY_LOCK_ALL: usize = 2902;
const CMD_TRAY_UNLOCK_ALL: usize = 2903;
const CMD_TRAY_EXIT: usize = 2904;
const CMD_SELECT_ALL: usize = 2905;

const HEADER_H: i32 = 48;
const TOOLBAR_H: i32 = 52;
const FOOTER_H: i32 = 34;
const CARD_PAD: i32 = 14;

#[inline]
const fn rgb(r: u8, g: u8, b: u8) -> COLORREF {
    (r as u32) | ((g as u32) << 8) | ((b as u32) << 16)
}

// Modern Fluent/Slate palette inspired by MyClassRoom (#3AA0D8)
const COL_HEADER_BG: COLORREF = rgb(24, 52, 86);
const COL_HEADER_PILL: COLORREF = rgb(38, 76, 120);
const COL_HEADER_TEXT: COLORREF = rgb(255, 255, 255);
const COL_HEADER_MUTED: COLORREF = rgb(191, 219, 254);

const COL_TOOLBAR_BG: COLORREF = rgb(255, 255, 255);
const COL_APP_BG: COLORREF = rgb(241, 245, 249);
const COL_DIVIDER: COLORREF = rgb(226, 232, 240);
const COL_CARD_BORDER: COLORREF = rgb(203, 213, 225);

const COL_TEXT_PRIMARY: COLORREF = rgb(15, 23, 42);
const COL_TEXT_SECONDARY: COLORREF = rgb(71, 85, 105);
const COL_TEXT_MUTED: COLORREF = rgb(148, 163, 184);
const COL_ROW_ALT: COLORREF = rgb(248, 250, 252);
const COL_WHITE: COLORREF = rgb(255, 255, 255);

#[derive(Clone, Copy, PartialEq, Eq)]
enum BtnStyle {
    Primary,
    DangerSolid,
    WarningSoft,
    SuccessSoft,
    DangerSoft,
    Neutral,
}

impl BtnStyle {
    fn colors(self, hover: bool, pressed: bool) -> (COLORREF, COLORREF, COLORREF) {
        // Returns (fill, border, text)
        match self {
            BtnStyle::Primary => {
                let fill = if pressed {
                    rgb(22, 94, 141)
                } else if hover {
                    rgb(29, 115, 171)
                } else {
                    rgb(37, 137, 200)
                };
                (fill, fill, COL_WHITE)
            }
            BtnStyle::DangerSolid => {
                let fill = if pressed {
                    rgb(153, 27, 27)
                } else if hover {
                    rgb(185, 28, 28)
                } else {
                    rgb(220, 38, 38)
                };
                (fill, fill, COL_WHITE)
            }
            BtnStyle::WarningSoft => {
                let fill = if pressed {
                    rgb(252, 211, 77)
                } else if hover {
                    rgb(253, 230, 138)
                } else {
                    rgb(254, 243, 199)
                };
                (fill, rgb(245, 158, 11), rgb(146, 64, 14))
            }
            BtnStyle::SuccessSoft => {
                let fill = if pressed {
                    rgb(134, 239, 172)
                } else if hover {
                    rgb(187, 247, 208)
                } else {
                    rgb(220, 252, 231)
                };
                (fill, rgb(34, 197, 94), rgb(22, 101, 52))
            }
            BtnStyle::DangerSoft => {
                let fill = if pressed {
                    rgb(252, 165, 165)
                } else if hover {
                    rgb(254, 202, 202)
                } else {
                    rgb(254, 226, 226)
                };
                (fill, rgb(248, 113, 113), rgb(153, 27, 27))
            }
            BtnStyle::Neutral => {
                let (fill, border, text) = if pressed {
                    (rgb(186, 230, 253), rgb(56, 189, 248), rgb(3, 105, 161))
                } else if hover {
                    (rgb(224, 242, 254), rgb(125, 211, 252), rgb(3, 105, 161))
                } else {
                    (rgb(248, 250, 252), rgb(203, 213, 225), rgb(30, 41, 59))
                };
                (fill, border, text)
            }
        }
    }
}

struct FlatBtnState {
    cmd_id: usize,
    label: String,
    style: BtnStyle,
    parent_bg: COLORREF,
    hover: bool,
    pressed: bool,
    font: HFONT,
}

fn flat_btns() -> &'static Mutex<HashMap<isize, FlatBtnState>> {
    static MAP: OnceLock<Mutex<HashMap<isize, FlatBtnState>>> = OnceLock::new();
    MAP.get_or_init(|| Mutex::new(HashMap::new()))
}

unsafe fn register_flat_btn_class(hinst: isize) {
    static REGISTERED: AtomicBool = AtomicBool::new(false);
    if REGISTERED.swap(true, Ordering::SeqCst) {
        return;
    }
    let cls = to_wide("TeacherHelperFlatBtn");
    let wc = WNDCLASSW {
        style: CS_HREDRAW | CS_VREDRAW,
        lpfnWndProc: Some(flat_btn_wnd_proc),
        hInstance: hinst,
        hCursor: LoadCursorW(0, IDC_HAND),
        lpszClassName: cls.as_ptr(),
        ..std::mem::zeroed()
    };
    RegisterClassW(&wc);
}

#[allow(clippy::too_many_arguments)]
unsafe fn create_flat_btn(
    parent: HWND,
    hinst: isize,
    cmd_id: usize,
    label: &str,
    style: BtnStyle,
    parent_bg: COLORREF,
    font: HFONT,
    x: i32,
    y: i32,
    w: i32,
    h: i32,
) -> HWND {
    register_flat_btn_class(hinst);
    let cls = to_wide("TeacherHelperFlatBtn");
    let hwnd = CreateWindowExW(
        0,
        cls.as_ptr(),
        to_wide(label).as_ptr(),
        WS_CHILD | WS_VISIBLE | WS_TABSTOP,
        x,
        y,
        w,
        h,
        parent,
        cmd_id as isize,
        hinst,
        std::ptr::null(),
    );
    if hwnd != 0 {
        flat_btns().lock().unwrap().insert(
            hwnd as isize,
            FlatBtnState {
                cmd_id,
                label: label.to_string(),
                style,
                parent_bg,
                hover: false,
                pressed: false,
                font,
            },
        );
    }
    hwnd
}

unsafe fn update_flat_btn(hwnd: HWND, label: &str, style: BtnStyle) {
    if hwnd == 0 {
        return;
    }
    let changed = {
        let mut map = flat_btns().lock().unwrap();
        if let Some(st) = map.get_mut(&(hwnd as isize)) {
            if st.label != label || st.style != style {
                st.label = label.to_string();
                st.style = style;
                true
            } else {
                false
            }
        } else {
            false
        }
    };
    if changed {
        InvalidateRect(hwnd, std::ptr::null(), 0);
    }
}

unsafe extern "system" fn flat_btn_wnd_proc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    match msg {
        WM_ERASEBKGND => 1,
        WM_MOUSEMOVE => {
            let need_track = {
                let mut map = flat_btns().lock().unwrap();
                if let Some(st) = map.get_mut(&(hwnd as isize)) {
                    if !st.hover {
                        st.hover = true;
                        true
                    } else {
                        false
                    }
                } else {
                    false
                }
            };
            if need_track {
                let mut tme = TRACKMOUSEEVENT {
                    cbSize: std::mem::size_of::<TRACKMOUSEEVENT>() as u32,
                    dwFlags: TME_LEAVE,
                    hwndTrack: hwnd,
                    dwHoverTime: 0,
                };
                TrackMouseEvent(&mut tme);
                InvalidateRect(hwnd, std::ptr::null(), 0);
            }
            0
        }
        WM_MOUSELEAVE => {
            let mut map = flat_btns().lock().unwrap();
            if let Some(st) = map.get_mut(&(hwnd as isize)) {
                st.hover = false;
                st.pressed = false;
            }
            drop(map);
            InvalidateRect(hwnd, std::ptr::null(), 0);
            0
        }
        WM_LBUTTONDOWN => {
            SetCapture(hwnd);
            {
                let mut map = flat_btns().lock().unwrap();
                if let Some(st) = map.get_mut(&(hwnd as isize)) {
                    st.pressed = true;
                }
            }
            InvalidateRect(hwnd, std::ptr::null(), 0);
            0
        }
        WM_LBUTTONUP => {
            ReleaseCapture();
            let mut fire_cmd: Option<usize> = None;
            let mut rc: RECT = std::mem::zeroed();
            GetClientRect(hwnd, &mut rc);
            let px = (lparam as i32) as i16 as i32;
            let py = ((lparam >> 16) as i32) as i16 as i32;
            let inside = px >= rc.left && px < rc.right && py >= rc.top && py < rc.bottom;
            {
                let mut map = flat_btns().lock().unwrap();
                if let Some(st) = map.get_mut(&(hwnd as isize)) {
                    if st.pressed && inside {
                        fire_cmd = Some(st.cmd_id);
                    }
                    st.pressed = false;
                    st.hover = inside;
                }
            }
            InvalidateRect(hwnd, std::ptr::null(), 0);
            if let Some(cmd_id) = fire_cmd {
                let parent = GetParent(hwnd);
                if parent != 0 {
                    SendMessageW(parent, WM_COMMAND, cmd_id, hwnd as LPARAM);
                }
            }
            0
        }
        WM_PAINT => {
            let mut ps: PAINTSTRUCT = std::mem::zeroed();
            let hdc = BeginPaint(hwnd, &mut ps);
            let mut rc: RECT = std::mem::zeroed();
            GetClientRect(hwnd, &mut rc);
            let w = (rc.right - rc.left).max(1);
            let h = (rc.bottom - rc.top).max(1);

            let mem_dc = CreateCompatibleDC(hdc);
            let mem_bmp = CreateCompatibleBitmap(hdc, w, h);
            let old_bmp = SelectObject(mem_dc, mem_bmp);

            let state = {
                let map = flat_btns().lock().unwrap();
                map.get(&(hwnd as isize))
                    .map(|s| (s.label.clone(), s.style, s.parent_bg, s.hover, s.pressed, s.font))
            };

            if let Some((label, style, parent_bg, hover, pressed, font)) = state {
                let bg_brush = CreateSolidBrush(parent_bg);
                FillRect(mem_dc, &rc, bg_brush);
                DeleteObject(bg_brush);

                let (fill_col, border_col, text_col) = style.colors(hover, pressed);
                let fill_brush = CreateSolidBrush(fill_col);
                let border_pen = CreatePen(PS_SOLID as i32, 1, border_col);
                let old_br = SelectObject(mem_dc, fill_brush);
                let old_pen = SelectObject(mem_dc, border_pen);
                RoundRect(mem_dc, 0, 0, w, h, 8, 8);
                SelectObject(mem_dc, old_br);
                SelectObject(mem_dc, old_pen);
                DeleteObject(fill_brush);
                DeleteObject(border_pen);

                SetBkMode(mem_dc, TRANSPARENT as i32);
                SetTextColor(mem_dc, text_col);
                let old_font = if font != 0 {
                    SelectObject(mem_dc, font)
                } else {
                    0
                };
                let mut text_rc = rc;
                if pressed {
                    text_rc.top += 1;
                }
                let mut wide = to_wide(&label);
                DrawTextW(
                    mem_dc,
                    wide.as_mut_ptr(),
                    (wide.len().saturating_sub(1)) as i32,
                    &mut text_rc,
                    DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING,
                );
                if old_font != 0 {
                    SelectObject(mem_dc, old_font);
                }
            }

            BitBlt(hdc, 0, 0, w, h, mem_dc, 0, 0, SRCCOPY);
            SelectObject(mem_dc, old_bmp);
            DeleteObject(mem_bmp);
            DeleteDC(mem_dc);
            EndPaint(hwnd, &ps);
            0
        }
        WM_DESTROY => {
            flat_btns().lock().unwrap().remove(&(hwnd as isize));
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

#[derive(Clone)]
pub struct RowSnapshot {
    pub id: String,
    pub pc_name: String,
    pub user: String,
    pub ip: String,
    pub status: String,
    pub activity: String,
    pub note: String,
}

#[derive(Clone, Default)]
pub struct UiSnapshot {
    pub rows: Vec<RowSnapshot>,
    pub sharing: bool,
    pub status_bar: String,
}

static MAIN_HWND: AtomicIsize = AtomicIsize::new(0);
static LIST_HWND: AtomicIsize = AtomicIsize::new(0);
static GRID_HWND: AtomicIsize = AtomicIsize::new(0);
static SHARE_BTN_HWND: AtomicIsize = AtomicIsize::new(0);
static VIEW_BTN_HWND: AtomicIsize = AtomicIsize::new(0);
static GRID_MODE: AtomicBool = AtomicBool::new(false);
static TRAY_ICON_H: AtomicIsize = AtomicIsize::new(0);
static TRAY_HINT_SHOWN: AtomicBool = AtomicBool::new(false);
static FONT_NORMAL_H: AtomicIsize = AtomicIsize::new(0);
static FONT_BOLD_H: AtomicIsize = AtomicIsize::new(0);
static FONT_TITLE_H: AtomicIsize = AtomicIsize::new(0);
static FONT_SMALL_H: AtomicIsize = AtomicIsize::new(0);

static PENDING_BALLOON: Mutex<Option<(String, String)>> = Mutex::new(None);

struct ThumbBmp {
    hbm: isize,
    w: i32,
    h: i32,
}

fn thumb_cache() -> &'static Mutex<HashMap<String, ThumbBmp>> {
    static MAP: OnceLock<Mutex<HashMap<String, ThumbBmp>>> = OnceLock::new();
    MAP.get_or_init(|| Mutex::new(HashMap::new()))
}

struct GridState {
    selected: HashSet<String>,
    scroll_y: i32,
    content_h: i32,
}

fn grid_state() -> &'static Mutex<GridState> {
    static ST: OnceLock<Mutex<GridState>> = OnceLock::new();
    ST.get_or_init(|| {
        Mutex::new(GridState {
            selected: HashSet::new(),
            scroll_y: 0,
            content_h: 0,
        })
    })
}

pub fn update_thumbnail(student_id: &str, jpeg_b64: &str) {
    let Some((hbm, w, h)) = thumbs::decode_jpeg_b64_to_hbitmap(jpeg_b64) else {
        return;
    };
    let old = thumb_cache()
        .lock()
        .unwrap()
        .insert(student_id.to_string(), ThumbBmp { hbm, w, h });
    if let Some(prev) = old {
        if prev.hbm != 0 {
            unsafe {
                DeleteObject(prev.hbm);
            }
        }
    }
    let hwnd = MAIN_HWND.load(Ordering::Relaxed);
    if hwnd != 0 && GRID_MODE.load(Ordering::Relaxed) {
        unsafe {
            PostMessageW(hwnd as HWND, WM_THUMB_UPDATED, 0, 0);
        }
    }
}

static ALLOW_STUDENT_FILES: AtomicBool = AtomicBool::new(true);

pub fn set_allow_student_files(allow: bool) {
    ALLOW_STUDENT_FILES.store(allow, Ordering::Relaxed);
}

pub fn play_notify_sound() {
    #[link(name = "user32")]
    extern "system" {
        fn MessageBeep(u_type: u32) -> i32;
    }
    unsafe {
        MessageBeep(0x00000040); // MB_ICONASTERISK
    }
}

pub fn is_grid_mode() -> bool {
    GRID_MODE.load(Ordering::Relaxed)
}

pub fn set_grid_mode(enabled: bool) {
    GRID_MODE.store(enabled, Ordering::Relaxed);
    unsafe {
        let list = LIST_HWND.load(Ordering::Relaxed) as HWND;
        let grid = GRID_HWND.load(Ordering::Relaxed) as HWND;
        let btn = VIEW_BTN_HWND.load(Ordering::Relaxed) as HWND;
        if enabled {
            if list != 0 {
                ShowWindow(list, SW_HIDE);
            }
            if grid != 0 {
                ShowWindow(grid, SW_SHOW);
                InvalidateRect(grid, std::ptr::null(), 0);
            }
            update_flat_btn(btn, "عرض الجدول", BtnStyle::Primary);
        } else {
            if grid != 0 {
                ShowWindow(grid, SW_HIDE);
            }
            if list != 0 {
                ShowWindow(list, SW_SHOW);
            }
            update_flat_btn(btn, "عرض الشبكة", BtnStyle::Neutral);
        }
    }
}

pub fn show_tray_balloon(title: &str, body: &str) {
    *PENDING_BALLOON.lock().unwrap() = Some((title.to_string(), body.to_string()));
    let hwnd = MAIN_HWND.load(Ordering::Relaxed);
    if hwnd != 0 {
        unsafe {
            PostMessageW(hwnd as HWND, WM_BALLOON, 0, 0);
        }
    }
}

fn make_fixed_wide<const N: usize>(s: &str) -> [u16; N] {
    let mut dst = [0u16; N];
    let max = N.saturating_sub(1);
    for (i, u) in s.encode_utf16().take(max).enumerate() {
        dst[i] = u;
    }
    dst
}

fn make_nid(hwnd: HWND, tip: &str) -> NOTIFYICONDATAW {
    let mut nid: NOTIFYICONDATAW = unsafe { std::mem::zeroed() };
    nid.cbSize = std::mem::size_of::<NOTIFYICONDATAW>() as u32;
    nid.hWnd = hwnd;
    nid.uID = 1;
    nid.szTip = make_fixed_wide(tip);
    nid
}

unsafe fn tray_add(hwnd: HWND, icon: isize, tip: &str) {
    let mut nid = make_nid(hwnd, tip);
    nid.uFlags = NIF_ICON | NIF_MESSAGE | NIF_TIP;
    nid.uCallbackMessage = WM_TRAY;
    nid.hIcon = icon;
    Shell_NotifyIconW(NIM_ADD, &nid);
}

unsafe fn tray_update_tip(hwnd: HWND, tip: &str) {
    let mut nid = make_nid(hwnd, tip);
    nid.uFlags = NIF_TIP;
    Shell_NotifyIconW(NIM_MODIFY, &nid);
}

unsafe fn tray_balloon_now(hwnd: HWND, title: &str, body: &str) {
    let mut nid = make_nid(hwnd, APP_NAME);
    nid.uFlags = NIF_INFO;
    nid.dwInfoFlags = NIIF_INFO;
    nid.szInfoTitle = make_fixed_wide(title);
    nid.szInfo = make_fixed_wide(body);
    Shell_NotifyIconW(NIM_MODIFY, &nid);
}

unsafe fn tray_remove(hwnd: HWND) {
    let nid = make_nid(hwnd, "");
    Shell_NotifyIconW(NIM_DELETE, &nid);
}

unsafe fn restore_main_window(hwnd: HWND) {
    ShowWindow(hwnd, SW_SHOW);
    ShowWindow(hwnd, SW_RESTORE);
    SetForegroundWindow(hwnd);
}

struct UiGlobals {
    snapshot: UiSnapshot,
    row_ids: Vec<String>,
    on_action: Option<Arc<dyn Fn(usize, Vec<String>) + Send + Sync>>,
    on_close: Option<Arc<dyn Fn() + Send + Sync>>,
}

static GLOBALS: Mutex<Option<UiGlobals>> = Mutex::new(None);

pub fn post_refresh(snapshot: UiSnapshot) {
    if let Ok(mut g) = GLOBALS.lock() {
        if let Some(ref mut st) = *g {
            st.snapshot = snapshot;
        }
    }
    let hwnd = MAIN_HWND.load(Ordering::Relaxed);
    if hwnd != 0 {
        unsafe {
            PostMessageW(hwnd as HWND, WM_REFRESH_UI, 0, 0);
        }
    }
}

unsafe fn make_font(height: i32, weight: i32) -> HFONT {
    CreateFontW(
        height,
        0,
        0,
        0,
        weight,
        0,
        0,
        0,
        1,
        0,
        0,
        CLEARTYPE_QUALITY as u32,
        0,
        to_wide("Segoe UI").as_ptr(),
    )
}

pub fn run_teacher_ui<A, C>(initial: UiSnapshot, on_action: A, on_close: C)
where
    A: Fn(usize, Vec<String>) + Send + Sync + 'static,
    C: Fn() + Send + Sync + 'static,
{
    *GLOBALS.lock().unwrap() = Some(UiGlobals {
        snapshot: initial,
        row_ids: Vec::new(),
        on_action: Some(Arc::new(on_action)),
        on_close: Some(Arc::new(on_close)),
    });

    unsafe {
        let icc = INITCOMMONCONTROLSEX {
            dwSize: std::mem::size_of::<INITCOMMONCONTROLSEX>() as u32,
            dwICC: ICC_LISTVIEW_CLASSES,
        };
        InitCommonControlsEx(&icc);

        let hinst = GetModuleHandleW(std::ptr::null());
        let cls_name = to_wide(MAIN_CLASS_NAME);
        let icon = LoadIconW(hinst, 1 as *const u16);
        let tray_icon = if icon != 0 {
            icon
        } else {
            LoadIconW(0, IDI_APPLICATION)
        };
        TRAY_ICON_H.store(tray_icon, Ordering::Relaxed);
        let bg_brush = CreateSolidBrush(COL_APP_BG);
        let wc = WNDCLASSW {
            style: CS_HREDRAW | CS_VREDRAW,
            lpfnWndProc: Some(main_wnd_proc),
            hInstance: hinst,
            hIcon: tray_icon,
            hCursor: LoadCursorW(0, IDC_ARROW),
            hbrBackground: bg_brush,
            lpszClassName: cls_name.as_ptr(),
            ..std::mem::zeroed()
        };
        RegisterClassW(&wc);

        let w = 1280;
        let h = 680;
        let sx = GetSystemMetrics(SM_CXSCREEN);
        let sy = GetSystemMetrics(SM_CYSCREEN);
        let x = ((sx - w) / 2).max(0);
        let y = ((sy - h) / 2).max(0);

        let title = format!("{APP_NAME} (v{APP_VERSION}-rust)");
        let hwnd = CreateWindowExW(
            WS_EX_LAYOUTRTL,
            cls_name.as_ptr(),
            to_wide(&title).as_ptr(),
            WS_OVERLAPPEDWINDOW | WS_VISIBLE | WS_CLIPCHILDREN,
            x,
            y,
            w,
            h,
            0,
            0,
            hinst,
            std::ptr::null(),
        );
        MAIN_HWND.store(hwnd as isize, Ordering::Relaxed);

        let font_normal = make_font(-14, FW_NORMAL as i32);
        let font_bold = make_font(-14, FW_SEMIBOLD as i32);
        let font_title = make_font(-18, FW_BOLD as i32);
        let font_small = make_font(-13, FW_NORMAL as i32);
        FONT_NORMAL_H.store(font_normal as isize, Ordering::Relaxed);
        FONT_BOLD_H.store(font_bold as isize, Ordering::Relaxed);
        FONT_TITLE_H.store(font_title as isize, Ordering::Relaxed);
        FONT_SMALL_H.store(font_small as isize, Ordering::Relaxed);

        // Modern flat rounded toolbar buttons
        let buttons: &[(usize, &str, i32, BtnStyle)] = &[
            (CMD_SHARE_TOGGLE, "مشاركة الشاشة", 118, BtnStyle::Primary),
            (CMD_SHARE_SETTINGS, "إعدادات البث", 86, BtnStyle::Neutral),
            (CMD_TOGGLE_VIEW, "عرض الشبكة", 86, BtnStyle::Neutral),
            (CMD_LOCK, "قفل", 54, BtnStyle::WarningSoft),
            (CMD_UNLOCK, "فتح", 54, BtnStyle::SuccessSoft),
            (CMD_LOCK_TEXT, "نص القفل", 70, BtnStyle::Neutral),
            (CMD_WATCH, "مراقبة", 64, BtnStyle::Neutral),
            (CMD_SEND_FILE, "إرسال ملف", 78, BtnStyle::Neutral),
            (CMD_STUDENT_FILES_MENU, "ملفات التلاميذ", 98, BtnStyle::Neutral),
            (CMD_RUN, "تشغيل", 62, BtnStyle::Neutral),
            (CMD_CLEAN, "تنظيف", 62, BtnStyle::Neutral),
            (CMD_CLEAR_HELP, "إنزال اليد", 74, BtnStyle::Neutral),
            (CMD_PASSWORD, "كلمة السر", 74, BtnStyle::Neutral),
            (CMD_RESTART, "إعادة تشغيل", 86, BtnStyle::DangerSoft),
            (CMD_SHUTDOWN, "إيقاف", 58, BtnStyle::DangerSoft),
        ];
        let mut bx = CARD_PAD;
        let by = HEADER_H + (TOOLBAR_H - 34) / 2;
        for &(id, label, bw, style) in buttons {
            let btn_font = if matches!(style, BtnStyle::Primary | BtnStyle::DangerSolid) {
                font_bold
            } else {
                font_normal
            };
            let btn = create_flat_btn(
                hwnd,
                hinst,
                id,
                label,
                style,
                COL_TOOLBAR_BG,
                btn_font,
                bx,
                by,
                bw,
                34,
            );
            if id == CMD_SHARE_TOGGLE {
                SHARE_BTN_HWND.store(btn as isize, Ordering::Relaxed);
            } else if id == CMD_TOGGLE_VIEW {
                VIEW_BTN_HWND.store(btn as isize, Ordering::Relaxed);
            }
            bx += bw + 6;
        }

        // Register & create Thumbnails Grid view (initially hidden)
        register_grid_class(hinst);
        let grid_cls = to_wide("TeacherHelperThumbGrid");
        let grid = CreateWindowExW(
            0,
            grid_cls.as_ptr(),
            to_wide("").as_ptr(),
            WS_CHILD | WS_VSCROLL,
            CARD_PAD + 1,
            HEADER_H + TOOLBAR_H + CARD_PAD + 1,
            w - (CARD_PAD + 1) * 2,
            h - HEADER_H - TOOLBAR_H - FOOTER_H - CARD_PAD * 2 - 2,
            hwnd,
            3002,
            hinst,
            std::ptr::null(),
        );
        GRID_HWND.store(grid as isize, Ordering::Relaxed);

        // Student ListView (Report mode, borderless inside painted card)
        let list = CreateWindowExW(
            0,
            to_wide("SysListView32").as_ptr(),
            to_wide("").as_ptr(),
            WS_CHILD | WS_VISIBLE | LVS_REPORT | LVS_SHOWSELALWAYS,
            CARD_PAD + 1,
            HEADER_H + TOOLBAR_H + CARD_PAD + 1,
            w - (CARD_PAD + 1) * 2,
            h - HEADER_H - TOOLBAR_H - FOOTER_H - CARD_PAD * 2 - 2,
            hwnd,
            3001,
            hinst,
            std::ptr::null(),
        );
        apply_font(list, font_normal);
        SendMessageW(
            list,
            LVM_SETEXTENDEDLISTVIEWSTYLE,
            0,
            (LVS_EX_FULLROWSELECT | LVS_EX_DOUBLEBUFFER) as LPARAM,
        );

        // Set airy 32px row height via a 1x32 dummy ImageList (works cleanly on Win7 SP0)
        let row_img_list = ImageList_Create(1, 32, ILC_COLOR32, 1, 1);
        if row_img_list != 0 {
            SendMessageW(list, LVM_SETIMAGELIST, LVSIL_SMALL as WPARAM, row_img_list as LPARAM);
        }
        LIST_HWND.store(list as isize, Ordering::Relaxed);

        let cols: &[(&str, i32)] = &[
            ("الحاسوب", 160),
            ("المستخدم", 130),
            ("IP", 125),
            ("الحالة", 195),
            ("النشاط", 200),
            ("ملاحظات", 220),
        ];
        for (i, &(name, cw)) in cols.iter().enumerate() {
            let mut wide = to_wide(name);
            let col = LVCOLUMNW {
                mask: LVCF_TEXT | LVCF_WIDTH | LVCF_FMT | LVCF_SUBITEM,
                fmt: LVCFMT_LEFT,
                cx: cw,
                pszText: wide.as_mut_ptr(),
                cchTextMax: wide.len() as i32,
                iSubItem: i as i32,
                ..std::mem::zeroed()
            };
            SendMessageW(list, LVM_INSERTCOLUMNW, i, &col as *const LVCOLUMNW as LPARAM);
        }

        layout_children(hwnd);
        tray_add(hwnd, tray_icon, APP_NAME);
        refresh_list();
        ShowWindow(hwnd, SW_SHOW);

        let mut msg: MSG = std::mem::zeroed();
        while GetMessageW(&mut msg, 0, 0, 0) > 0 {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        tray_remove(hwnd);
        for (_, tb) in thumb_cache().lock().unwrap().drain() {
            if tb.hbm != 0 {
                DeleteObject(tb.hbm);
            }
        }
        if row_img_list != 0 {
            ImageList_Destroy(row_img_list);
        }
        for f in [font_normal, font_bold, font_title, font_small] {
            if f != 0 {
                DeleteObject(f);
            }
        }
        if bg_brush != 0 {
            DeleteObject(bg_brush);
        }
    }
}

unsafe fn apply_font(hwnd: HWND, font: HFONT) {
    if hwnd != 0 && font != 0 {
        SendMessageW(hwnd, WM_SETFONT, font as WPARAM, 1);
    }
}

unsafe fn layout_children(hwnd: HWND) {
    let mut rc: RECT = std::mem::zeroed();
    GetClientRect(hwnd, &mut rc);
    let cw = (rc.right - rc.left).max(260);
    let ch = (rc.bottom - rc.top).max(220);
    let list = LIST_HWND.load(Ordering::Relaxed) as HWND;
    let grid = GRID_HWND.load(Ordering::Relaxed) as HWND;
    let card_top = HEADER_H + TOOLBAR_H + CARD_PAD;
    let card_bottom = (ch - FOOTER_H - CARD_PAD).max(card_top + 80);
    let w = (cw - CARD_PAD * 2 - 2).max(100);
    let h = (card_bottom - card_top - 2).max(60);
    if list != 0 {
        MoveWindow(list, CARD_PAD + 1, card_top + 1, w, h, 1);
    }
    if grid != 0 {
        MoveWindow(grid, CARD_PAD + 1, card_top + 1, w, h, 1);
        update_grid_scrollbar(grid);
    }
}

unsafe fn paint_main_window(hwnd: HWND) {
    let mut ps: PAINTSTRUCT = std::mem::zeroed();
    let hdc = BeginPaint(hwnd, &mut ps);
    let mut rc: RECT = std::mem::zeroed();
    GetClientRect(hwnd, &mut rc);
    let cw = (rc.right - rc.left).max(1);
    let ch = (rc.bottom - rc.top).max(1);

    let mem_dc = CreateCompatibleDC(hdc);
    let mem_bmp = CreateCompatibleBitmap(hdc, cw, ch);
    let old_bmp = SelectObject(mem_dc, mem_bmp);

    // 1. Canvas background
    fill_solid(mem_dc, 0, 0, cw, ch, COL_APP_BG);

    // 2. Top dark-navy brand header
    fill_solid(mem_dc, 0, 0, cw, HEADER_H, COL_HEADER_BG);

    let (status_bar, total_count, online_count, sharing) = {
        let g = GLOBALS.lock().unwrap();
        if let Some(ref st) = *g {
            let total = st.snapshot.rows.len();
            let online = st
                .snapshot
                .rows
                .iter()
                .filter(|r| r.status != "غير متصل" && !r.status.contains("خاطئة"))
                .count();
            (st.snapshot.status_bar.clone(), total, online, st.snapshot.sharing)
        } else {
            (String::new(), 0, 0, false)
        }
    };

    SetBkMode(mem_dc, TRANSPARENT as i32);

    // Header title
    let title_font = FONT_TITLE_H.load(Ordering::Relaxed) as HFONT;
    let small_font = FONT_SMALL_H.load(Ordering::Relaxed) as HFONT;
    let bold_font = FONT_BOLD_H.load(Ordering::Relaxed) as HFONT;

    let old_f = if title_font != 0 {
        SelectObject(mem_dc, title_font)
    } else {
        0
    };
    SetTextColor(mem_dc, COL_HEADER_TEXT);
    let mut title_rc = RECT {
        left: CARD_PAD,
        top: 0,
        right: cw - 220,
        bottom: HEADER_H,
    };
    let mut title_w = to_wide(&format!("{APP_NAME}  —  لوحة الأستاذ"));
    DrawTextW(
        mem_dc,
        title_w.as_mut_ptr(),
        (title_w.len().saturating_sub(1)) as i32,
        &mut title_rc,
        DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING | DT_END_ELLIPSIS,
    );

    // Header right-side pill (online summary + version)
    let pill_w = 210;
    let pill_h = 26;
    let pill_x = (cw - CARD_PAD - pill_w).max(CARD_PAD);
    let pill_y = (HEADER_H - pill_h) / 2;
    let pill_bg = if sharing { rgb(185, 28, 28) } else { COL_HEADER_PILL };
    let pill_br = CreateSolidBrush(pill_bg);
    let pill_pen = CreatePen(PS_SOLID as i32, 1, pill_bg);
    let ob = SelectObject(mem_dc, pill_br);
    let op = SelectObject(mem_dc, pill_pen);
    RoundRect(mem_dc, pill_x, pill_y, pill_x + pill_w, pill_y + pill_h, 12, 12);
    SelectObject(mem_dc, ob);
    SelectObject(mem_dc, op);
    DeleteObject(pill_br);
    DeleteObject(pill_pen);

    if bold_font != 0 {
        SelectObject(mem_dc, bold_font);
    }
    SetTextColor(mem_dc, if sharing { COL_WHITE } else { COL_HEADER_MUTED });
    let mut pill_rc = RECT {
        left: pill_x + 8,
        top: pill_y,
        right: pill_x + pill_w - 8,
        bottom: pill_y + pill_h,
    };
    let pill_text = if sharing {
        format!("بث مباشر نشط  •  v{APP_VERSION}")
    } else {
        format!("المتصلون: {online_count}/{total_count}  •  v{APP_VERSION}")
    };
    let mut pill_w_str = to_wide(&pill_text);
    DrawTextW(
        mem_dc,
        pill_w_str.as_mut_ptr(),
        (pill_w_str.len().saturating_sub(1)) as i32,
        &mut pill_rc,
        DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING,
    );

    // 3. White toolbar surface + 1px bottom divider
    fill_solid(mem_dc, 0, HEADER_H, cw, HEADER_H + TOOLBAR_H, COL_TOOLBAR_BG);
    fill_solid(
        mem_dc,
        0,
        HEADER_H + TOOLBAR_H - 1,
        cw,
        HEADER_H + TOOLBAR_H,
        COL_DIVIDER,
    );

    // 4. Card border around student ListView
    let card_top = HEADER_H + TOOLBAR_H + CARD_PAD;
    let card_bottom = (ch - FOOTER_H - CARD_PAD).max(card_top + 80);
    let card_rc = RECT {
        left: CARD_PAD,
        top: card_top,
        right: (cw - CARD_PAD).max(CARD_PAD + 102),
        bottom: card_bottom,
    };
    let card_br = CreateSolidBrush(COL_CARD_BORDER);
    FrameRect(mem_dc, &card_rc, card_br);
    DeleteObject(card_br);

    // 5. Clean white footer status bar + 1px top divider
    let footer_top = (ch - FOOTER_H).max(card_bottom);
    fill_solid(mem_dc, 0, footer_top, cw, ch, COL_TOOLBAR_BG);
    fill_solid(mem_dc, 0, footer_top, cw, footer_top + 1, COL_DIVIDER);

    if small_font != 0 {
        SelectObject(mem_dc, small_font);
    }
    SetTextColor(mem_dc, COL_TEXT_SECONDARY);
    let mut foot_rc = RECT {
        left: CARD_PAD,
        top: footer_top + 1,
        right: cw - CARD_PAD,
        bottom: ch,
    };
    let mut foot_w = to_wide(&status_bar);
    DrawTextW(
        mem_dc,
        foot_w.as_mut_ptr(),
        (foot_w.len().saturating_sub(1)) as i32,
        &mut foot_rc,
        DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING | DT_END_ELLIPSIS,
    );

    if old_f != 0 {
        SelectObject(mem_dc, old_f);
    }

    BitBlt(hdc, 0, 0, cw, ch, mem_dc, 0, 0, SRCCOPY);
    SelectObject(mem_dc, old_bmp);
    DeleteObject(mem_bmp);
    DeleteDC(mem_dc);
    EndPaint(hwnd, &ps);
}

unsafe fn fill_solid(hdc: HDC, l: i32, t: i32, r: i32, b: i32, color: COLORREF) {
    let rc = RECT {
        left: l,
        top: t,
        right: r,
        bottom: b,
    };
    let br = CreateSolidBrush(color);
    FillRect(hdc, &rc, br);
    DeleteObject(br);
}

unsafe fn selected_ids() -> Vec<String> {
    if GRID_MODE.load(Ordering::Relaxed) {
        let gs = grid_state().lock().unwrap();
        let row_ids = GLOBALS
            .lock()
            .unwrap()
            .as_ref()
            .map(|g| g.row_ids.clone())
            .unwrap_or_default();
        return row_ids
            .into_iter()
            .filter(|id| gs.selected.contains(id))
            .collect();
    }
    let list = LIST_HWND.load(Ordering::Relaxed) as HWND;
    if list == 0 {
        return Vec::new();
    }
    let row_ids = GLOBALS
        .lock()
        .unwrap()
        .as_ref()
        .map(|g| g.row_ids.clone())
        .unwrap_or_default();

    let mut out = Vec::new();
    let mut idx: isize = -1;
    loop {
        idx = SendMessageW(list, LVM_GETNEXTITEM, idx as WPARAM, LVNI_SELECTED as LPARAM);
        if idx < 0 {
            break;
        }
        if let Some(id) = row_ids.get(idx as usize) {
            out.push(id.clone());
        }
    }
    out
}

unsafe fn refresh_list() {
    let list = LIST_HWND.load(Ordering::Relaxed) as HWND;
    let share_btn = SHARE_BTN_HWND.load(Ordering::Relaxed) as HWND;
    let main_hwnd = MAIN_HWND.load(Ordering::Relaxed) as HWND;
    if list == 0 {
        return;
    }

    let prev_selected = selected_ids();
    let snap = {
        let mut g = GLOBALS.lock().unwrap();
        let Some(ref mut st) = *g else { return };
        st.row_ids = st.snapshot.rows.iter().map(|r| r.id.clone()).collect();
        st.snapshot.clone()
    };

    if share_btn != 0 {
        if snap.sharing {
            update_flat_btn(share_btn, "إيقاف المشاركة", BtnStyle::DangerSolid);
        } else {
            update_flat_btn(share_btn, "مشاركة الشاشة", BtnStyle::Primary);
        }
    }

    let existing = SendMessageW(list, LVM_GETITEMCOUNT, 0, 0) as usize;
    if existing != snap.rows.len() {
        SendMessageW(list, LVM_DELETEALLITEMS, 0, 0);
        for (i, r) in snap.rows.iter().enumerate() {
            let mut w0 = to_wide(&r.pc_name);
            let item = LVITEMW {
                mask: LVIF_TEXT,
                iItem: i as i32,
                iSubItem: 0,
                pszText: w0.as_mut_ptr(),
                ..std::mem::zeroed()
            };
            SendMessageW(list, LVM_INSERTITEMW, 0, &item as *const LVITEMW as LPARAM);
            set_subitems(list, i as i32, r);
            if prev_selected.contains(&r.id) {
                let sel = LVITEMW {
                    stateMask: LVIS_SELECTED,
                    state: LVIS_SELECTED,
                    ..std::mem::zeroed()
                };
                SendMessageW(list, LVM_SETITEMSTATE, i, &sel as *const LVITEMW as LPARAM);
            }
        }
    } else {
        for (i, r) in snap.rows.iter().enumerate() {
            let mut w0 = to_wide(&r.pc_name);
            let item = LVITEMW {
                iSubItem: 0,
                pszText: w0.as_mut_ptr(),
                ..std::mem::zeroed()
            };
            SendMessageW(list, LVM_SETITEMTEXTW, i, &item as *const LVITEMW as LPARAM);
            set_subitems(list, i as i32, r);
            let was_sel = SendMessageW(list, LVM_GETITEMSTATE, i, LVIS_SELECTED as LPARAM) != 0;
            let should_sel = prev_selected.contains(&r.id);
            if was_sel != should_sel {
                let sel = LVITEMW {
                    stateMask: LVIS_SELECTED,
                    state: if should_sel { LVIS_SELECTED } else { 0 },
                    ..std::mem::zeroed()
                };
                SendMessageW(list, LVM_SETITEMSTATE, i, &sel as *const LVITEMW as LPARAM);
            }
        }
    }

    // Repaint header pill & footer status bar + update tray tooltip
    if main_hwnd != 0 {
        let online = snap
            .rows
            .iter()
            .filter(|r| r.status != "غير متصل" && !r.status.contains("خاطئة"))
            .count();
        let tip = if snap.sharing {
            format!("{APP_NAME} — متصلون: {online} (بث مباشر)")
        } else {
            format!("{APP_NAME} — متصلون: {online}")
        };
        tray_update_tip(main_hwnd, &tip);
        InvalidateRect(main_hwnd, std::ptr::null(), 0);
    }
    let grid = GRID_HWND.load(Ordering::Relaxed) as HWND;
    if grid != 0 && GRID_MODE.load(Ordering::Relaxed) {
        update_grid_scrollbar(grid);
        InvalidateRect(grid, std::ptr::null(), 0);
    }
}

unsafe fn set_subitems(list: HWND, row: i32, r: &RowSnapshot) {
    let cols = [&r.user, &r.ip, &r.status, &r.activity, &r.note];
    for (k, val) in cols.iter().enumerate() {
        let mut w = to_wide(val);
        let item = LVITEMW {
            iSubItem: (k + 1) as i32,
            pszText: w.as_mut_ptr(),
            ..std::mem::zeroed()
        };
        SendMessageW(list, LVM_SETITEMTEXTW, row as WPARAM, &item as *const LVITEMW as LPARAM);
    }
}

fn status_colors(status: &str, alt_row: bool) -> (COLORREF, COLORREF) {
    if status.contains("المساعدة") {
        (rgb(190, 18, 60), rgb(255, 228, 230))
    } else if status.contains("خاطئة") {
        (rgb(185, 28, 28), rgb(254, 226, 226))
    } else if status.contains("مقفل") {
        (rgb(180, 83, 9), rgb(254, 243, 199))
    } else if status.contains("مشاركة") {
        (rgb(3, 105, 161), rgb(224, 242, 254))
    } else if status.contains("غير متصل") {
        (COL_TEXT_MUTED, if alt_row { COL_ROW_ALT } else { COL_WHITE })
    } else {
        (rgb(21, 128, 61), rgb(220, 252, 231))
    }
}

unsafe fn handle_listview_customdraw(lparam: LPARAM) -> LRESULT {
    let cd = &mut *(lparam as *mut NMLVCUSTOMDRAW);
    let stage = cd.nmcd.dwDrawStage;
    if stage == CDDS_PREPAINT {
        return CDRF_NOTIFYITEMDRAW as LRESULT;
    }
    if stage == CDDS_ITEMPREPAINT {
        return CDRF_NOTIFYSUBITEMDRAW as LRESULT;
    }
    if stage == (CDDS_ITEMPREPAINT | CDDS_SUBITEM) {
        let row = cd.nmcd.dwItemSpec;
        let sub = cd.iSubItem;
        let alt = (row % 2) == 1;
        let base_bg = if alt { COL_ROW_ALT } else { COL_WHITE };

        let row_snap = GLOBALS
            .lock()
            .unwrap()
            .as_ref()
            .and_then(|g| g.snapshot.rows.get(row))
            .map(|r| (r.status.clone(), r.note.clone()))
            .unwrap_or_default();
        let (row_status, row_note) = row_snap;

        let is_offline = row_status == "غير متصل";
        let bold_font = FONT_BOLD_H.load(Ordering::Relaxed) as HFONT;
        let normal_font = FONT_NORMAL_H.load(Ordering::Relaxed) as HFONT;

        if sub == 3 {
            let (fg, bg) = status_colors(&row_status, alt);
            cd.clrText = fg;
            cd.clrTextBk = bg;
            if bold_font != 0 && !is_offline {
                SelectObject(cd.nmcd.hdc, bold_font);
            } else if normal_font != 0 {
                SelectObject(cd.nmcd.hdc, normal_font);
            }
        } else if sub == 5 && row_note.starts_with('✓') {
            cd.clrText = rgb(21, 128, 61);
            cd.clrTextBk = rgb(220, 252, 231);
            if bold_font != 0 {
                SelectObject(cd.nmcd.hdc, bold_font);
            }
        } else if sub == 5 && row_note.starts_with('⏳') {
            cd.clrText = rgb(180, 83, 9);
            cd.clrTextBk = rgb(254, 243, 199);
            if bold_font != 0 {
                SelectObject(cd.nmcd.hdc, bold_font);
            }
        } else if sub == 0 {
            cd.clrText = if is_offline { COL_TEXT_MUTED } else { COL_TEXT_PRIMARY };
            cd.clrTextBk = base_bg;
            if bold_font != 0 && !is_offline {
                SelectObject(cd.nmcd.hdc, bold_font);
            } else if normal_font != 0 {
                SelectObject(cd.nmcd.hdc, normal_font);
            }
        } else {
            cd.clrText = if is_offline { COL_TEXT_MUTED } else { COL_TEXT_SECONDARY };
            cd.clrTextBk = base_bg;
            if normal_font != 0 {
                SelectObject(cd.nmcd.hdc, normal_font);
            }
        }
        return CDRF_NEWFONT as LRESULT;
    }
    CDRF_DODEFAULT as LRESULT
}

unsafe fn select_all_rows() {
    if GRID_MODE.load(Ordering::Relaxed) {
        let row_ids = GLOBALS
            .lock()
            .unwrap()
            .as_ref()
            .map(|g| g.row_ids.clone())
            .unwrap_or_default();
        {
            let mut gs = grid_state().lock().unwrap();
            gs.selected = row_ids.into_iter().collect();
        }
        let grid = GRID_HWND.load(Ordering::Relaxed) as HWND;
        if grid != 0 {
            InvalidateRect(grid, std::ptr::null(), 0);
        }
        return;
    }
    let list = LIST_HWND.load(Ordering::Relaxed) as HWND;
    if list == 0 {
        return;
    }
    let count = SendMessageW(list, LVM_GETITEMCOUNT, 0, 0) as usize;
    let sel = LVITEMW {
        stateMask: LVIS_SELECTED,
        state: LVIS_SELECTED,
        ..std::mem::zeroed()
    };
    for i in 0..count {
        SendMessageW(list, LVM_SETITEMSTATE, i, &sel as *const LVITEMW as LPARAM);
    }
}

unsafe fn show_context_menu(hwnd: HWND) {
    let menu = CreatePopupMenu();
    AppendMenuW(menu, MF_STRING, CMD_LOCK, to_wide("قفل الشاشة").as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_UNLOCK, to_wide("فتح الشاشة").as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_LOCK_TEXT, to_wide("تغيير نص القفل...").as_ptr());
    AppendMenuW(menu, MF_SEPARATOR, 0, std::ptr::null());
    AppendMenuW(menu, MF_STRING, CMD_WATCH, to_wide("مراقبة الشاشة").as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_WATCH_CONTROL, to_wide("مراقبة مع تحكم عن بُعد").as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_SEND_FILE, to_wide("إرسال ملف...").as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_OPEN_STUDENT_FILES, to_wide("فتح مجلد ملفات التلاميذ").as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_RUN, to_wide("تشغيل رابط / برنامج...").as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_CLEAN, to_wide("تنظيف سطح المكتب").as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_CLEAR_HELP, to_wide("إنزال يد المساعدة").as_ptr());
    AppendMenuW(menu, MF_SEPARATOR, 0, std::ptr::null());
    AppendMenuW(menu, MF_STRING, CMD_SELECT_ALL, to_wide("تحديد الكل").as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_REMOVE_OFFLINE, to_wide("إزالة غير المتصلين").as_ptr());
    AppendMenuW(menu, MF_SEPARATOR, 0, std::ptr::null());
    AppendMenuW(menu, MF_STRING, CMD_RESTART, to_wide("إعادة التشغيل").as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_SHUTDOWN, to_wide("إيقاف التشغيل").as_ptr());

    let mut pt = POINT { x: 0, y: 0 };
    GetCursorPos(&mut pt);
    SetForegroundWindow(hwnd);
    TrackPopupMenu(menu, TPM_LEFTALIGN | TPM_TOPALIGN, pt.x, pt.y, 0, hwnd, std::ptr::null());
    DestroyMenu(menu);
}

unsafe fn show_student_files_menu(hwnd: HWND) {
    let allowed = ALLOW_STUDENT_FILES.load(Ordering::Relaxed);
    let menu = CreatePopupMenu();
    AppendMenuW(
        menu,
        MF_STRING | if allowed { MF_CHECKED } else { MF_UNCHECKED },
        CMD_TOGGLE_STUDENT_FILES,
        to_wide("السماح للتلاميذ بإرسال الملفات").as_ptr(),
    );
    AppendMenuW(menu, MF_SEPARATOR, 0, std::ptr::null());
    AppendMenuW(
        menu,
        MF_STRING,
        CMD_OPEN_STUDENT_FILES,
        to_wide("فتح مجلد ملفات التلاميذ").as_ptr(),
    );
    AppendMenuW(
        menu,
        MF_STRING,
        CMD_STUDENT_FILES_MAX_MB,
        to_wide("الحد الأقصى لحجم الإرسال...").as_ptr(),
    );
    AppendMenuW(menu, MF_SEPARATOR, 0, std::ptr::null());
    AppendMenuW(
        menu,
        MF_STRING,
        CMD_CLEAR_SENT_FILES,
        to_wide("مسح علامات الإرسال (حصة جديدة)").as_ptr(),
    );
    let mut pt = POINT { x: 0, y: 0 };
    GetCursorPos(&mut pt);
    SetForegroundWindow(hwnd);
    TrackPopupMenu(menu, TPM_LEFTALIGN | TPM_TOPALIGN, pt.x, pt.y, 0, hwnd, std::ptr::null());
    DestroyMenu(menu);
}

unsafe fn show_tray_menu(hwnd: HWND) {
    let sharing = GLOBALS
        .lock()
        .unwrap()
        .as_ref()
        .map(|g| g.snapshot.sharing)
        .unwrap_or(false);
    let share_label = if sharing {
        "إيقاف مشاركة الشاشة"
    } else {
        "مشاركة الشاشة"
    };
    let menu = CreatePopupMenu();
    AppendMenuW(menu, MF_STRING, CMD_TRAY_SHOW, to_wide("فتح لوحة الأستاذ").as_ptr());
    AppendMenuW(menu, MF_SEPARATOR, 0, std::ptr::null());
    AppendMenuW(menu, MF_STRING, CMD_SHARE_TOGGLE, to_wide(share_label).as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_TRAY_LOCK_ALL, to_wide("قفل جميع الشاشات").as_ptr());
    AppendMenuW(menu, MF_STRING, CMD_TRAY_UNLOCK_ALL, to_wide("فتح جميع الشاشات").as_ptr());
    AppendMenuW(menu, MF_SEPARATOR, 0, std::ptr::null());
    AppendMenuW(menu, MF_STRING, CMD_TRAY_EXIT, to_wide("إغلاق البرنامج نهائياً").as_ptr());

    let mut pt = POINT { x: 0, y: 0 };
    GetCursorPos(&mut pt);
    SetForegroundWindow(hwnd);
    TrackPopupMenu(menu, TPM_LEFTALIGN | TPM_TOPALIGN, pt.x, pt.y, 0, hwnd, std::ptr::null());
    DestroyMenu(menu);
}

unsafe extern "system" fn main_wnd_proc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    match msg {
        WM_ERASEBKGND => 1,
        WM_PAINT => {
            paint_main_window(hwnd);
            0
        }
        WM_REFRESH_UI => {
            refresh_list();
            0
        }
        WM_SHOW_MAIN => {
            restore_main_window(hwnd);
            0
        }
        WM_BALLOON => {
            if let Some((title, body)) = PENDING_BALLOON.lock().unwrap().take() {
                tray_balloon_now(hwnd, &title, &body);
            }
            0
        }
        WM_THUMB_UPDATED => {
            let grid = GRID_HWND.load(Ordering::Relaxed) as HWND;
            if grid != 0 && GRID_MODE.load(Ordering::Relaxed) {
                InvalidateRect(grid, std::ptr::null(), 0);
            }
            0
        }
        WM_TRAY => {
            let ev = (lparam & 0xFFFF) as u32;
            if ev == WM_LBUTTONUP || ev == WM_LBUTTONDBLCLK {
                restore_main_window(hwnd);
            } else if ev == WM_RBUTTONUP {
                show_tray_menu(hwnd);
            }
            0
        }
        WM_SIZE => {
            layout_children(hwnd);
            InvalidateRect(hwnd, std::ptr::null(), 0);
            0
        }
        WM_COMMAND => {
            let id = wparam & 0xFFFF;
            match id {
                CMD_TRAY_SHOW => {
                    restore_main_window(hwnd);
                    return 0;
                }
                CMD_TRAY_LOCK_ALL => {
                    let cb = GLOBALS.lock().unwrap().as_ref().and_then(|g| g.on_action.clone());
                    if let Some(cb) = cb {
                        cb(CMD_LOCK, Vec::new());
                    }
                    return 0;
                }
                CMD_TRAY_UNLOCK_ALL => {
                    let cb = GLOBALS.lock().unwrap().as_ref().and_then(|g| g.on_action.clone());
                    if let Some(cb) = cb {
                        cb(CMD_UNLOCK, Vec::new());
                    }
                    return 0;
                }
                CMD_TRAY_EXIT => {
                    let cb = GLOBALS.lock().unwrap().as_ref().and_then(|g| g.on_close.clone());
                    if let Some(cb) = cb {
                        cb();
                    }
                    tray_remove(hwnd);
                    DestroyWindow(hwnd);
                    return 0;
                }
                CMD_SELECT_ALL => {
                    select_all_rows();
                    return 0;
                }
                CMD_STUDENT_FILES_MENU => {
                    show_student_files_menu(hwnd);
                    return 0;
                }
                _ if (CMD_LOCK..=CMD_CLEAR_SENT_FILES).contains(&id) => {
                    let sel = selected_ids();
                    let cb = GLOBALS.lock().unwrap().as_ref().and_then(|g| g.on_action.clone());
                    if let Some(cb) = cb {
                        cb(id, sel);
                    }
                    return 0;
                }
                _ => {}
            }
            DefWindowProcW(hwnd, msg, wparam, lparam)
        }
        WM_NOTIFY => {
            if lparam != 0 {
                let hdr = &*(lparam as *const NMHDR);
                if hdr.code == NM_CUSTOMDRAW {
                    let list = LIST_HWND.load(Ordering::Relaxed) as HWND;
                    if hdr.hwndFrom == list {
                        return handle_listview_customdraw(lparam);
                    }
                } else if hdr.code == NM_DBLCLK {
                    let sel = selected_ids();
                    if !sel.is_empty() {
                        let cb = GLOBALS.lock().unwrap().as_ref().and_then(|g| g.on_action.clone());
                        if let Some(cb) = cb {
                            cb(CMD_WATCH, sel);
                        }
                    }
                    return 0;
                } else if hdr.code == NM_RCLICK {
                    show_context_menu(hwnd);
                    return 0;
                }
            }
            DefWindowProcW(hwnd, msg, wparam, lparam)
        }
        WM_CLOSE => {
            // Minimize to system tray instead of exiting
            ShowWindow(hwnd, SW_HIDE);
            if !TRAY_HINT_SHOWN.swap(true, Ordering::SeqCst) {
                tray_balloon_now(
                    hwnd,
                    APP_NAME,
                    "البرنامج لا يزال يعمل في شريط المهام. انقر على الأيقونة لإعادة فتحه.",
                );
            }
            0
        }
        WM_DESTROY => {
            tray_remove(hwnd);
            PostQuitMessage(0);
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

pub fn show_error(msg: &str) {
    unsafe {
        MessageBoxW(
            MAIN_HWND.load(Ordering::Relaxed) as HWND,
            to_wide(msg).as_ptr(),
            to_wide(APP_NAME).as_ptr(),
            MB_OK | MB_ICONERROR | MB_RTLREADING | MB_RIGHT,
        );
    }
}

pub fn confirm_box(msg: &str) -> bool {
    unsafe {
        MessageBoxW(
            MAIN_HWND.load(Ordering::Relaxed) as HWND,
            to_wide(msg).as_ptr(),
            to_wide(APP_NAME).as_ptr(),
            MB_YESNO | MB_ICONWARNING | MB_RTLREADING | MB_RIGHT,
        ) == IDYES
    }
}

/// Native Win32 multi-file picker (`GetOpenFileNameW`).
pub fn pick_files() -> Vec<PathBuf> {
    let mut buf = vec![0u16; 32 * 1024];
    let filter = to_wide("كل الملفات (*.*)\0*.*\0");
    let title = to_wide("اختر الملفات لإرسالها إلى التلاميذ");
    let mut ofn: OPENFILENAMEW = unsafe { std::mem::zeroed() };
    ofn.lStructSize = std::mem::size_of::<OPENFILENAMEW>() as u32;
    ofn.hwndOwner = MAIN_HWND.load(Ordering::Relaxed) as HWND;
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
        return vec![PathBuf::from(&parts[0])];
    }
    let dir = PathBuf::from(&parts[0]);
    parts[1..].iter().map(|name| dir.join(name)).collect()
}

struct PromptState {
    done: bool,
    accepted: bool,
    edit_hwnd: HWND,
    text: String,
    bg_brush: HBRUSH,
}

static PROMPT_OPEN: AtomicBool = AtomicBool::new(false);
static PROMPT_STATE: Mutex<Option<PromptState>> = Mutex::new(None);

/// Small modal Win32 RTL text input dialog (for Run target / Class Password).
pub fn prompt_text(title: &str, label: &str, initial: &str) -> Option<String> {
    if PROMPT_OPEN.swap(true, Ordering::SeqCst) {
        return None;
    }
    let res = unsafe { run_prompt_dialog(title, label, initial) };
    PROMPT_OPEN.store(false, Ordering::SeqCst);
    res
}

unsafe fn run_prompt_dialog(title: &str, label: &str, initial: &str) -> Option<String> {
    let hinst = GetModuleHandleW(std::ptr::null());
    let bg_brush = CreateSolidBrush(COL_WHITE);
    let cls = to_wide("TeacherHelperRustPromptDlg");
    let wc = WNDCLASSW {
        lpfnWndProc: Some(prompt_wnd_proc),
        hInstance: hinst,
        hCursor: LoadCursorW(0, IDC_ARROW),
        hbrBackground: bg_brush,
        lpszClassName: cls.as_ptr(),
        ..std::mem::zeroed()
    };
    RegisterClassW(&wc);

    let dw = 440;
    let dh = 180;
    let sx = GetSystemMetrics(SM_CXSCREEN);
    let sy = GetSystemMetrics(SM_CYSCREEN);
    let dlg = CreateWindowExW(
        WS_EX_DLGMODALFRAME | WS_EX_TOPMOST | WS_EX_LAYOUTRTL,
        cls.as_ptr(),
        to_wide(title).as_ptr(),
        WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_VISIBLE,
        ((sx - dw) / 2).max(0),
        ((sy - dh) / 2).max(0),
        dw,
        dh,
        MAIN_HWND.load(Ordering::Relaxed) as HWND,
        0,
        hinst,
        std::ptr::null(),
    );
    if dlg == 0 {
        DeleteObject(bg_brush);
        return None;
    }

    let font = make_font(-15, FW_NORMAL as i32);
    let font_bold = make_font(-14, FW_SEMIBOLD as i32);

    let lbl = CreateWindowExW(
        0,
        to_wide("STATIC").as_ptr(),
        to_wide(label).as_ptr(),
        WS_CHILD | WS_VISIBLE,
        20,
        18,
        384,
        24,
        dlg,
        0,
        hinst,
        std::ptr::null(),
    );
    let edit = CreateWindowExW(
        0,
        to_wide("EDIT").as_ptr(),
        to_wide(initial).as_ptr(),
        WS_CHILD | WS_VISIBLE | WS_BORDER | WS_TABSTOP | (ES_AUTOHSCROLL as u32),
        20,
        48,
        384,
        28,
        dlg,
        100,
        hinst,
        std::ptr::null(),
    );
    apply_font(lbl, font);
    apply_font(edit, font);

    create_flat_btn(
        dlg,
        hinst,
        IDOK as usize,
        "موافق",
        BtnStyle::Primary,
        COL_WHITE,
        font_bold,
        20,
        92,
        100,
        34,
    );
    create_flat_btn(
        dlg,
        hinst,
        IDCANCEL as usize,
        "إلغاء",
        BtnStyle::Neutral,
        COL_WHITE,
        font,
        130,
        92,
        100,
        34,
    );

    *PROMPT_STATE.lock().unwrap() = Some(PromptState {
        done: false,
        accepted: false,
        edit_hwnd: edit,
        text: String::new(),
        bg_brush,
    });

    ShowWindow(dlg, SW_SHOW);
    SetForegroundWindow(dlg);
    SetFocus(edit);

    let mut msg: MSG = std::mem::zeroed();
    loop {
        if PROMPT_STATE.lock().unwrap().as_ref().map(|s| s.done).unwrap_or(true) {
            break;
        }
        let r = GetMessageW(&mut msg, 0, 0, 0);
        if r <= 0 {
            if r == 0 {
                PostQuitMessage(msg.wParam as i32);
            }
            break;
        }
        // Handle Enter/Escape keys cleanly in the modal dialog
        if msg.message == 0x0100 /* WM_KEYDOWN */ {
            if msg.wParam == 0x0D /* VK_RETURN */ {
                SendMessageW(dlg, WM_COMMAND, IDOK as WPARAM, 0);
                continue;
            } else if msg.wParam == 0x1B /* VK_ESCAPE */ {
                SendMessageW(dlg, WM_COMMAND, IDCANCEL as WPARAM, 0);
                continue;
            }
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
    if font_bold != 0 {
        DeleteObject(font_bold);
    }

    let out = match PROMPT_STATE.lock().unwrap().take() {
        Some(s) => {
            if s.bg_brush != 0 {
                DeleteObject(s.bg_brush);
            }
            if s.accepted {
                Some(s.text)
            } else {
                None
            }
        }
        None => {
            DeleteObject(bg_brush);
            None
        }
    };
    out
}

unsafe extern "system" fn prompt_wnd_proc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    match msg {
        WM_CTLCOLORSTATIC => {
            let hdc = wparam as HDC;
            SetTextColor(hdc, COL_TEXT_PRIMARY);
            SetBkColor(hdc, COL_WHITE);
            let br = PROMPT_STATE
                .lock()
                .unwrap()
                .as_ref()
                .map(|s| s.bg_brush)
                .unwrap_or(0);
            br as LRESULT
        }
        WM_COMMAND => {
            let id = (wparam & 0xFFFF) as i32;
            if id == IDOK {
                if let Some(ref mut st) = *PROMPT_STATE.lock().unwrap() {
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
                if let Some(ref mut st) = *PROMPT_STATE.lock().unwrap() {
                    st.accepted = false;
                    st.done = true;
                }
                return 0;
            }
            DefWindowProcW(hwnd, msg, wparam, lparam)
        }
        WM_CLOSE => {
            if let Some(ref mut st) = *PROMPT_STATE.lock().unwrap() {
                st.accepted = false;
                st.done = true;
            }
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// Live Student Thumbnails Grid View (TeacherHelperThumbGrid)
// ─────────────────────────────────────────────────────────────────────────────

const GRID_CARD_W: i32 = 246;
const GRID_CARD_H: i32 = 196;
const GRID_GAP: i32 = 14;
const GRID_PAD: i32 = 14;

unsafe fn register_grid_class(hinst: isize) {
    static REG: AtomicBool = AtomicBool::new(false);
    if REG.swap(true, Ordering::SeqCst) {
        return;
    }
    let cls = to_wide("TeacherHelperThumbGrid");
    let wc = WNDCLASSW {
        style: CS_HREDRAW | CS_VREDRAW | CS_DBLCLKS,
        lpfnWndProc: Some(grid_wnd_proc),
        hInstance: hinst,
        hCursor: LoadCursorW(0, IDC_ARROW),
        lpszClassName: cls.as_ptr(),
        ..std::mem::zeroed()
    };
    RegisterClassW(&wc);
}

fn grid_cols(view_w: i32) -> i32 {
    let usable = (view_w - GRID_PAD * 2 + GRID_GAP).max(GRID_CARD_W + GRID_GAP);
    (usable / (GRID_CARD_W + GRID_GAP)).max(1)
}

unsafe fn update_grid_scrollbar(hwnd: HWND) {
    let mut rc: RECT = std::mem::zeroed();
    GetClientRect(hwnd, &mut rc);
    let cw = (rc.right - rc.left).max(1);
    let ch = (rc.bottom - rc.top).max(1);
    let count = GLOBALS
        .lock()
        .unwrap()
        .as_ref()
        .map(|g| g.snapshot.rows.len() as i32)
        .unwrap_or(0);
    let cols = grid_cols(cw);
    let rows = (count + cols - 1) / cols;
    let content_h = if rows > 0 {
        GRID_PAD * 2 + rows * GRID_CARD_H + (rows - 1) * GRID_GAP
    } else {
        ch
    };
    let max_scroll = (content_h - ch).max(0);
    let scroll_y = {
        let mut gs = grid_state().lock().unwrap();
        gs.content_h = content_h;
        gs.scroll_y = gs.scroll_y.clamp(0, max_scroll);
        gs.scroll_y
    };
    let si = SCROLLINFO {
        cbSize: std::mem::size_of::<SCROLLINFO>() as u32,
        fMask: SIF_RANGE | SIF_PAGE | SIF_POS,
        nMin: 0,
        nMax: (content_h - 1).max(0),
        nPage: ch as u32,
        nPos: scroll_y,
        nTrackPos: 0,
    };
    SetScrollInfo(hwnd, SB_VERT as i32, &si, 1);
}

fn hit_test_grid(view_w: i32, px: i32, py: i32, scroll_y: i32, count: usize) -> Option<usize> {
    let cols = grid_cols(view_w);
    let step_x = GRID_CARD_W + GRID_GAP;
    let step_y = GRID_CARD_H + GRID_GAP;
    let y = py + scroll_y - GRID_PAD;
    let x = px - GRID_PAD;
    if x < 0 || y < 0 {
        return None;
    }
    let col = x / step_x;
    let row = y / step_y;
    if col >= cols {
        return None;
    }
    let in_x = x % step_x;
    let in_y = y % step_y;
    if in_x > GRID_CARD_W || in_y > GRID_CARD_H {
        return None;
    }
    let idx = (row * cols + col) as usize;
    if idx < count {
        Some(idx)
    } else {
        None
    }
}

unsafe extern "system" fn grid_wnd_proc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    match msg {
        WM_ERASEBKGND => 1,
        WM_SIZE => {
            update_grid_scrollbar(hwnd);
            InvalidateRect(hwnd, std::ptr::null(), 0);
            0
        }
        WM_VSCROLL => {
            let mut rc: RECT = std::mem::zeroed();
            GetClientRect(hwnd, &mut rc);
            let ch = (rc.bottom - rc.top).max(1);
            let code = (wparam & 0xFFFF) as u32;
            let pos = ((wparam >> 16) & 0xFFFF) as i32;
            {
                let mut gs = grid_state().lock().unwrap();
                let max_s = (gs.content_h - ch).max(0);
                let next = match code {
                    c if c == SB_LINEUP as u32 => gs.scroll_y - 36,
                    c if c == SB_LINEDOWN as u32 => gs.scroll_y + 36,
                    c if c == SB_PAGEUP as u32 => gs.scroll_y - ch,
                    c if c == SB_PAGEDOWN as u32 => gs.scroll_y + ch,
                    c if c == SB_THUMBTRACK as u32 => pos,
                    _ => gs.scroll_y,
                };
                gs.scroll_y = next.clamp(0, max_s);
            }
            update_grid_scrollbar(hwnd);
            InvalidateRect(hwnd, std::ptr::null(), 0);
            0
        }
        WM_MOUSEWHEEL => {
            let delta = ((wparam >> 16) as u16) as i16 as i32;
            let mut rc: RECT = std::mem::zeroed();
            GetClientRect(hwnd, &mut rc);
            let ch = (rc.bottom - rc.top).max(1);
            {
                let mut gs = grid_state().lock().unwrap();
                let max_s = (gs.content_h - ch).max(0);
                gs.scroll_y = (gs.scroll_y - (delta / 2)).clamp(0, max_s);
            }
            update_grid_scrollbar(hwnd);
            InvalidateRect(hwnd, std::ptr::null(), 0);
            0
        }
        WM_LBUTTONDOWN => {
            let px = (lparam as i32) as i16 as i32;
            let py = ((lparam >> 16) as i32) as i16 as i32;
            let mut rc: RECT = std::mem::zeroed();
            GetClientRect(hwnd, &mut rc);
            let cw = (rc.right - rc.left).max(1);
            let row_ids = GLOBALS
                .lock()
                .unwrap()
                .as_ref()
                .map(|g| g.row_ids.clone())
                .unwrap_or_default();
            let ctrl = (GetKeyState(VK_CONTROL as i32) as u16 & 0x8000) != 0;
            {
                let mut gs = grid_state().lock().unwrap();
                if let Some(idx) = hit_test_grid(cw, px, py, gs.scroll_y, row_ids.len()) {
                    let id = row_ids[idx].clone();
                    if ctrl {
                        if !gs.selected.remove(&id) {
                            gs.selected.insert(id);
                        }
                    } else {
                        gs.selected.clear();
                        gs.selected.insert(id);
                    }
                } else if !ctrl {
                    gs.selected.clear();
                }
            }
            InvalidateRect(hwnd, std::ptr::null(), 0);
            0
        }
        WM_LBUTTONDBLCLK => {
            let px = (lparam as i32) as i16 as i32;
            let py = ((lparam >> 16) as i32) as i16 as i32;
            let mut rc: RECT = std::mem::zeroed();
            GetClientRect(hwnd, &mut rc);
            let cw = (rc.right - rc.left).max(1);
            let row_ids = GLOBALS
                .lock()
                .unwrap()
                .as_ref()
                .map(|g| g.row_ids.clone())
                .unwrap_or_default();
            let hit = {
                let gs = grid_state().lock().unwrap();
                hit_test_grid(cw, px, py, gs.scroll_y, row_ids.len()).map(|i| row_ids[i].clone())
            };
            if let Some(id) = hit {
                let cb = GLOBALS.lock().unwrap().as_ref().and_then(|g| g.on_action.clone());
                if let Some(cb) = cb {
                    cb(CMD_WATCH, vec![id]);
                }
            }
            0
        }
        WM_RBUTTONUP => {
            let px = (lparam as i32) as i16 as i32;
            let py = ((lparam >> 16) as i32) as i16 as i32;
            let mut rc: RECT = std::mem::zeroed();
            GetClientRect(hwnd, &mut rc);
            let cw = (rc.right - rc.left).max(1);
            let row_ids = GLOBALS
                .lock()
                .unwrap()
                .as_ref()
                .map(|g| g.row_ids.clone())
                .unwrap_or_default();
            {
                let mut gs = grid_state().lock().unwrap();
                if let Some(idx) = hit_test_grid(cw, px, py, gs.scroll_y, row_ids.len()) {
                    let id = row_ids[idx].clone();
                    if !gs.selected.contains(&id) {
                        gs.selected.clear();
                        gs.selected.insert(id);
                    }
                }
            }
            InvalidateRect(hwnd, std::ptr::null(), 0);
            let parent = GetParent(hwnd);
            if parent != 0 {
                show_context_menu(parent);
            }
            0
        }
        WM_PAINT => {
            paint_grid_window(hwnd);
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

unsafe fn paint_grid_window(hwnd: HWND) {
    let mut ps: PAINTSTRUCT = std::mem::zeroed();
    let hdc = BeginPaint(hwnd, &mut ps);
    let mut rc: RECT = std::mem::zeroed();
    GetClientRect(hwnd, &mut rc);
    let cw = (rc.right - rc.left).max(1);
    let ch = (rc.bottom - rc.top).max(1);

    let mem_dc = CreateCompatibleDC(hdc);
    let mem_bmp = CreateCompatibleBitmap(hdc, cw, ch);
    let old_bmp = SelectObject(mem_dc, mem_bmp);

    fill_solid(mem_dc, 0, 0, cw, ch, COL_APP_BG);

    let rows = GLOBALS
        .lock()
        .unwrap()
        .as_ref()
        .map(|g| g.snapshot.rows.clone())
        .unwrap_or_default();
    let (selected, scroll_y) = {
        let gs = grid_state().lock().unwrap();
        (gs.selected.clone(), gs.scroll_y)
    };

    let font_bold = FONT_BOLD_H.load(Ordering::Relaxed) as HFONT;
    let font_small = FONT_SMALL_H.load(Ordering::Relaxed) as HFONT;
    let old_f = if font_bold != 0 { SelectObject(mem_dc, font_bold) } else { 0 };
    SetBkMode(mem_dc, TRANSPARENT as i32);

    if rows.is_empty() {
        SetTextColor(mem_dc, COL_TEXT_MUTED);
        let mut empty_rc = rc;
        let mut txt = to_wide("لا يوجد تلاميذ متصلون حالياً — بانتظار الاتصال...");
        DrawTextW(
            mem_dc,
            txt.as_mut_ptr(),
            (txt.len().saturating_sub(1)) as i32,
            &mut empty_rc,
            DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING,
        );
    } else {
        let cols = grid_cols(cw);
        let step_x = GRID_CARD_W + GRID_GAP;
        let step_y = GRID_CARD_H + GRID_GAP;
        let thumbs = thumb_cache().lock().unwrap();
        let src_dc = CreateCompatibleDC(mem_dc);
        SetStretchBltMode(mem_dc, HALFTONE as i32);

        for (i, r) in rows.iter().enumerate() {
            let col = (i as i32) % cols;
            let row = (i as i32) / cols;
            let cx = GRID_PAD + col * step_x;
            let cy = GRID_PAD + row * step_y - scroll_y;
            if cy + GRID_CARD_H < 0 || cy > ch {
                continue;
            }

            let is_sel = selected.contains(&r.id);
            let is_help = r.status.contains("المساعدة");
            let is_offline = r.status == "غير متصل";

            let border_col = if is_help {
                rgb(190, 18, 60)
            } else if is_sel {
                rgb(37, 137, 200)
            } else {
                COL_CARD_BORDER
            };
            let border_w = if is_sel || is_help { 2 } else { 1 };
            let card_bg = if is_sel { rgb(240, 249, 255) } else { COL_WHITE };

            let br = CreateSolidBrush(card_bg);
            let pen = CreatePen(PS_SOLID as i32, border_w, border_col);
            let ob = SelectObject(mem_dc, br);
            let op = SelectObject(mem_dc, pen);
            RoundRect(mem_dc, cx, cy, cx + GRID_CARD_W, cy + GRID_CARD_H, 10, 10);
            SelectObject(mem_dc, ob);
            SelectObject(mem_dc, op);
            DeleteObject(br);
            DeleteObject(pen);

            // Thumbnail area (230 x 130)
            let tx = cx + 8;
            let ty = cy + 8;
            let tw = GRID_CARD_W - 16;
            let th = 130;
            fill_solid(mem_dc, tx, ty, tx + tw, ty + th, rgb(15, 23, 42));

            if let Some(tb) = thumbs.get(&r.id) {
                if tb.hbm != 0 && !is_offline {
                    let old_src = SelectObject(src_dc, tb.hbm);
                    StretchBlt(mem_dc, tx, ty, tw, th, src_dc, 0, 0, tb.w, tb.h, SRCCOPY);
                    SelectObject(src_dc, old_src);
                } else {
                    if font_small != 0 {
                        SelectObject(mem_dc, font_small);
                    }
                    SetTextColor(mem_dc, COL_TEXT_MUTED);
                    let mut p_rc = RECT { left: tx, top: ty, right: tx + tw, bottom: ty + th };
                    let mut p_txt = to_wide("غير متصل");
                    DrawTextW(
                        mem_dc,
                        p_txt.as_mut_ptr(),
                        (p_txt.len().saturating_sub(1)) as i32,
                        &mut p_rc,
                        DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING,
                    );
                }
            } else {
                if font_small != 0 {
                    SelectObject(mem_dc, font_small);
                }
                SetTextColor(mem_dc, COL_TEXT_MUTED);
                let mut p_rc = RECT { left: tx, top: ty, right: tx + tw, bottom: ty + th };
                let label = if is_offline { "غير متصل" } else { "بانتظار الصورة..." };
                let mut p_txt = to_wide(label);
                DrawTextW(
                    mem_dc,
                    p_txt.as_mut_ptr(),
                    (p_txt.len().saturating_sub(1)) as i32,
                    &mut p_rc,
                    DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING,
                );
            }

            // Card footer: PC Name + User
            if font_bold != 0 {
                SelectObject(mem_dc, font_bold);
            }
            SetTextColor(mem_dc, if is_offline { COL_TEXT_MUTED } else { COL_TEXT_PRIMARY });
            let mut name_rc = RECT {
                left: cx + 10,
                top: ty + th + 6,
                right: cx + GRID_CARD_W - 10,
                bottom: ty + th + 26,
            };
            let title_str = if r.user.is_empty() {
                r.pc_name.clone()
            } else {
                format!("{}  ({})", r.pc_name, r.user)
            };
            let mut name_w = to_wide(&title_str);
            DrawTextW(
                mem_dc,
                name_w.as_mut_ptr(),
                (name_w.len().saturating_sub(1)) as i32,
                &mut name_rc,
                DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING | DT_END_ELLIPSIS,
            );

            // Status pill
            let (s_fg, s_bg) = status_colors(&r.status, false);
            let pill_rc = RECT {
                left: cx + 10,
                top: ty + th + 30,
                right: cx + GRID_CARD_W - 10,
                bottom: cy + GRID_CARD_H - 8,
            };
            let pbr = CreateSolidBrush(s_bg);
            let ppen = CreatePen(PS_SOLID as i32, 1, s_bg);
            let ob2 = SelectObject(mem_dc, pbr);
            let op2 = SelectObject(mem_dc, ppen);
            RoundRect(mem_dc, pill_rc.left, pill_rc.top, pill_rc.right, pill_rc.bottom, 6, 6);
            SelectObject(mem_dc, ob2);
            SelectObject(mem_dc, op2);
            DeleteObject(pbr);
            DeleteObject(ppen);

            if font_small != 0 {
                SelectObject(mem_dc, font_small);
            }
            SetTextColor(mem_dc, s_fg);
            let mut st_rc = pill_rc;
            let mut st_w = to_wide(&r.status);
            DrawTextW(
                mem_dc,
                st_w.as_mut_ptr(),
                (st_w.len().saturating_sub(1)) as i32,
                &mut st_rc,
                DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING | DT_END_ELLIPSIS,
            );
        }

        DeleteDC(src_dc);
    }

    if old_f != 0 {
        SelectObject(mem_dc, old_f);
    }

    BitBlt(hdc, 0, 0, cw, ch, mem_dc, 0, 0, SRCCOPY);
    SelectObject(mem_dc, old_bmp);
    DeleteObject(mem_bmp);
    DeleteDC(mem_dc);
    EndPaint(hwnd, &ps);
}

// ─────────────────────────────────────────────────────────────────────────────
// Share Quality Settings Modal Dialog
// ─────────────────────────────────────────────────────────────────────────────

#[derive(Clone, Copy)]
pub struct ShareQualitySettings {
    pub fps: i32,
    pub max_height: i32,
    pub bitrate_kbps: i32,
    pub force_unicast: bool,
}

struct ShareDlgState {
    done: bool,
    accepted: bool,
    cb_res: HWND,
    cb_fps: HWND,
    cb_br: HWND,
    chk_uni: HWND,
    bg_brush: HBRUSH,
    result: ShareQualitySettings,
}

static SHARE_DLG_OPEN: AtomicBool = AtomicBool::new(false);
static SHARE_DLG_STATE: Mutex<Option<ShareDlgState>> = Mutex::new(None);

const RES_VALS: &[i32] = &[720, 900, 1080];
const RES_LABELS: &[&str] = &["720p (خفيف)", "900p (متوسط)", "1080p (دقة كاملة)"];
const FPS_VALS: &[i32] = &[10, 15, 24, 30];
const FPS_LABELS: &[&str] = &["10 إطار/ثا", "15 إطار/ثا (موصى به)", "24 إطار/ثا", "30 إطار/ثا"];
const BR_VALS: &[i32] = &[1200, 2500, 4000, 6000];
const BR_LABELS: &[&str] = &[
    "1200 kbps (شبكة ضعيفة)",
    "2500 kbps (متوازن)",
    "4000 kbps (عالي)",
    "6000 kbps (فائق)",
];

pub fn prompt_share_settings(cur: ShareQualitySettings) -> Option<ShareQualitySettings> {
    if SHARE_DLG_OPEN.swap(true, Ordering::SeqCst) {
        return None;
    }
    let res = unsafe { run_share_settings_dialog(cur) };
    SHARE_DLG_OPEN.store(false, Ordering::SeqCst);
    res
}

unsafe fn populate_combo(cb: HWND, labels: &[&str], vals: &[i32], current: i32) {
    for &lbl in labels {
        let w = to_wide(lbl);
        SendMessageW(cb, CB_ADDSTRING, 0, w.as_ptr() as LPARAM);
    }
    let idx = vals
        .iter()
        .enumerate()
        .min_by_key(|(_, &v)| (v - current).abs())
        .map(|(i, _)| i)
        .unwrap_or(0);
    SendMessageW(cb, CB_SETCURSEL, idx, 0);
}

unsafe fn run_share_settings_dialog(cur: ShareQualitySettings) -> Option<ShareQualitySettings> {
    let hinst = GetModuleHandleW(std::ptr::null());
    let bg_brush = CreateSolidBrush(COL_WHITE);
    let cls = to_wide("TeacherHelperShareSettingsDlg");
    let wc = WNDCLASSW {
        lpfnWndProc: Some(share_dlg_proc),
        hInstance: hinst,
        hCursor: LoadCursorW(0, IDC_ARROW),
        hbrBackground: bg_brush,
        lpszClassName: cls.as_ptr(),
        ..std::mem::zeroed()
    };
    RegisterClassW(&wc);

    let dw = 420;
    let dh = 310;
    let sx = GetSystemMetrics(SM_CXSCREEN);
    let sy = GetSystemMetrics(SM_CYSCREEN);
    let dlg = CreateWindowExW(
        WS_EX_DLGMODALFRAME | WS_EX_TOPMOST | WS_EX_LAYOUTRTL,
        cls.as_ptr(),
        to_wide("إعدادات جودة مشاركة الشاشة").as_ptr(),
        WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_VISIBLE,
        ((sx - dw) / 2).max(0),
        ((sy - dh) / 2).max(0),
        dw,
        dh,
        MAIN_HWND.load(Ordering::Relaxed) as HWND,
        0,
        hinst,
        std::ptr::null(),
    );
    if dlg == 0 {
        DeleteObject(bg_brush);
        return None;
    }

    let font = make_font(-14, FW_NORMAL as i32);
    let font_bold = make_font(-14, FW_SEMIBOLD as i32);

    let make_lbl = |text: &str, y: i32| {
        let h = CreateWindowExW(
            0,
            to_wide("STATIC").as_ptr(),
            to_wide(text).as_ptr(),
            WS_CHILD | WS_VISIBLE,
            20,
            y,
            135,
            26,
            dlg,
            0,
            hinst,
            std::ptr::null(),
        );
        apply_font(h, font);
    };
    let make_cb = |y: i32, id: isize| {
        let h = CreateWindowExW(
            0,
            to_wide("COMBOBOX").as_ptr(),
            to_wide("").as_ptr(),
            WS_CHILD | WS_VISIBLE | WS_TABSTOP | (CBS_DROPDOWNLIST as u32),
            162,
            y - 2,
            220,
            160,
            dlg,
            id,
            hinst,
            std::ptr::null(),
        );
        apply_font(h, font);
        h
    };

    make_lbl("الدقة القصوى:", 24);
    let cb_res = make_cb(24, 101);
    populate_combo(cb_res, RES_LABELS, RES_VALS, cur.max_height);

    make_lbl("معدل الإطارات:", 68);
    let cb_fps = make_cb(68, 102);
    populate_combo(cb_fps, FPS_LABELS, FPS_VALS, cur.fps);

    make_lbl("معدل البت:", 112);
    let cb_br = make_cb(112, 103);
    populate_combo(cb_br, BR_LABELS, BR_VALS, cur.bitrate_kbps);

    let chk_uni = CreateWindowExW(
        0,
        to_wide("BUTTON").as_ptr(),
        to_wide("إجبار البث الأحادي (Unicast TCP) بدل الجماعي").as_ptr(),
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | (BS_AUTOCHECKBOX as u32),
        20,
        160,
        362,
        26,
        dlg,
        104,
        hinst,
        std::ptr::null(),
    );
    apply_font(chk_uni, font);
    SendMessageW(chk_uni, BM_SETCHECK, if cur.force_unicast { 1 } else { 0 }, 0);

    create_flat_btn(
        dlg,
        hinst,
        IDOK as usize,
        "حفظ",
        BtnStyle::Primary,
        COL_WHITE,
        font_bold,
        20,
        214,
        104,
        34,
    );
    create_flat_btn(
        dlg,
        hinst,
        IDCANCEL as usize,
        "إلغاء",
        BtnStyle::Neutral,
        COL_WHITE,
        font,
        134,
        214,
        104,
        34,
    );

    *SHARE_DLG_STATE.lock().unwrap() = Some(ShareDlgState {
        done: false,
        accepted: false,
        cb_res,
        cb_fps,
        cb_br,
        chk_uni,
        bg_brush,
        result: cur,
    });

    ShowWindow(dlg, SW_SHOW);
    SetForegroundWindow(dlg);

    let mut msg: MSG = std::mem::zeroed();
    loop {
        if SHARE_DLG_STATE.lock().unwrap().as_ref().map(|s| s.done).unwrap_or(true) {
            break;
        }
        let r = GetMessageW(&mut msg, 0, 0, 0);
        if r <= 0 {
            if r == 0 {
                PostQuitMessage(msg.wParam as i32);
            }
            break;
        }
        if msg.message == 0x0100 && msg.wParam == 0x1B {
            SendMessageW(dlg, WM_COMMAND, IDCANCEL as WPARAM, 0);
            continue;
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
    if font_bold != 0 {
        DeleteObject(font_bold);
    }

    match SHARE_DLG_STATE.lock().unwrap().take() {
        Some(s) => {
            if s.bg_brush != 0 {
                DeleteObject(s.bg_brush);
            }
            if s.accepted {
                Some(s.result)
            } else {
                None
            }
        }
        None => {
            DeleteObject(bg_brush);
            None
        }
    }
}

unsafe extern "system" fn share_dlg_proc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    match msg {
        WM_CTLCOLORSTATIC => {
            let hdc = wparam as HDC;
            SetTextColor(hdc, COL_TEXT_PRIMARY);
            SetBkColor(hdc, COL_WHITE);
            let br = SHARE_DLG_STATE
                .lock()
                .unwrap()
                .as_ref()
                .map(|s| s.bg_brush)
                .unwrap_or(0);
            br as LRESULT
        }
        WM_COMMAND => {
            let id = (wparam & 0xFFFF) as i32;
            if id == IDOK {
                if let Some(ref mut st) = *SHARE_DLG_STATE.lock().unwrap() {
                    let i_res = SendMessageW(st.cb_res, CB_GETCURSEL, 0, 0) as usize;
                    let i_fps = SendMessageW(st.cb_fps, CB_GETCURSEL, 0, 0) as usize;
                    let i_br = SendMessageW(st.cb_br, CB_GETCURSEL, 0, 0) as usize;
                    let uni = SendMessageW(st.chk_uni, BM_GETCHECK, 0, 0) != 0;
                    st.result = ShareQualitySettings {
                        max_height: *RES_VALS.get(i_res).unwrap_or(&1080),
                        fps: *FPS_VALS.get(i_fps).unwrap_or(&15),
                        bitrate_kbps: *BR_VALS.get(i_br).unwrap_or(&2500),
                        force_unicast: uni,
                    };
                    st.accepted = true;
                    st.done = true;
                }
                return 0;
            } else if id == IDCANCEL {
                if let Some(ref mut st) = *SHARE_DLG_STATE.lock().unwrap() {
                    st.accepted = false;
                    st.done = true;
                }
                return 0;
            }
            DefWindowProcW(hwnd, msg, wparam, lparam)
        }
        WM_CLOSE => {
            if let Some(ref mut st) = *SHARE_DLG_STATE.lock().unwrap() {
                st.accepted = false;
                st.done = true;
            }
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}
