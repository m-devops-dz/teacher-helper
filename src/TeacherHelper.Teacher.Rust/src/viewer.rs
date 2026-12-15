use std::collections::HashMap;
use std::io::{BufRead, BufReader, Read, Write};
use std::net::{Ipv4Addr, SocketAddrV4, TcpListener, TcpStream};
use std::os::windows::process::CommandExt;
use std::path::Path;
use std::process::{Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, OnceLock};
use std::thread;
use std::time::{Duration, Instant};

use windows_sys::Win32::Foundation::{COLORREF, HWND, LPARAM, LRESULT, RECT, WPARAM};
use windows_sys::Win32::Graphics::Gdi::{
    BeginPaint, BitBlt, CreateCompatibleBitmap, CreateCompatibleDC, CreateFontW, CreatePen,
    CreateSolidBrush, DeleteDC, DeleteObject, DrawTextW, EndPaint, FillRect, InvalidateRect,
    RoundRect, SelectObject, SetBkMode, SetStretchBltMode, SetTextColor, StretchDIBits,
    BITMAPINFO, BITMAPINFOHEADER, CLEARTYPE_QUALITY, DIB_RGB_COLORS, DT_CENTER, DT_RIGHT, DT_RTLREADING,
    DT_SINGLELINE, DT_VCENTER, FW_BOLD, FW_SEMIBOLD, HALFTONE, PAINTSTRUCT, PS_SOLID, SRCCOPY,
    TRANSPARENT,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, GetClientRect, GetMessageW,
    GetSystemMetrics, LoadCursorW, LoadIconW, PostMessageW, PostQuitMessage, RegisterClassW,
    SetForegroundWindow, ShowWindow, TranslateMessage, CS_HREDRAW, CS_VREDRAW, IDC_ARROW,
    IDI_APPLICATION, MSG, SM_CXSCREEN, SM_CYSCREEN, SW_SHOW, WM_APP, WM_CLOSE, WM_DESTROY,
    WM_ERASEBKGND, WM_KEYDOWN, WM_KEYUP, WM_LBUTTONDOWN, WM_LBUTTONUP, WM_MBUTTONDOWN,
    WM_MBUTTONUP, WM_MOUSEMOVE, WM_MOUSEWHEEL, WM_PAINT, WM_RBUTTONDOWN, WM_RBUTTONUP,
    WM_SYSKEYDOWN, WM_SYSKEYUP, WNDCLASSW, WS_OVERLAPPEDWINDOW, WS_VISIBLE,
};

use crate::config::{exe_dir, log_error, log_info, to_wide};
use crate::crypto;
use crate::protocol::{InputPayload, Ports};

const CREATE_NO_WINDOW: u32 = 0x08000000;
const WM_FRAME_READY: u32 = WM_APP + 10;
const WM_STREAM_ENDED: u32 = WM_APP + 11;
const BAR_H: i32 = 42;

#[inline]
const fn rgb(r: u8, g: u8, b: u8) -> COLORREF {
    (r as u32) | ((g as u32) << 8) | ((b as u32) << 16)
}

struct ActiveWatch {
    student_id: String,
    pc_name: String,
    token: String,
    control_enabled: bool,
    size: (i32, i32),
    on_input: Arc<dyn Fn(InputPayload) + Send + Sync>,
    on_closed: Arc<dyn Fn(String) + Send + Sync>,
}

#[derive(Clone)]
pub struct StudentViewer {
    active: Arc<Mutex<Option<ActiveWatch>>>,
}

impl StudentViewer {
    pub fn start() -> Self {
        let viewer = Self {
            active: Arc::new(Mutex::new(None)),
        };
        let active = viewer.active.clone();
        thread::Builder::new()
            .name("view-server".into())
            .spawn(move || {
                let addr = SocketAddrV4::new(Ipv4Addr::UNSPECIFIED, Ports::VIEW);
                let Ok(listener) = TcpListener::bind(addr) else {
                    log_error(&format!("StudentViewer TCP bind {} failed", Ports::VIEW));
                    return;
                };
                log_info(&format!("StudentViewer listening on TCP {}", Ports::VIEW));
                for stream in listener.incoming().flatten() {
                    let act = active.clone();
                    thread::spawn(move || handle_view_stream(stream, &act));
                }
            })
            .ok();
        viewer
    }

    pub fn prepare<FI, FC>(
        &self,
        student_id: String,
        pc_name: String,
        control_enabled: bool,
        size: (i32, i32),
        on_input: FI,
        on_closed: FC,
    ) -> Result<String, String>
    where
        FI: Fn(InputPayload) + Send + Sync + 'static,
        FC: Fn(String) + Send + Sync + 'static,
    {
        let ffmpeg = exe_dir().join("ffmpeg.exe");
        if !ffmpeg.exists() {
            return Err("ffmpeg.exe غير موجود بجانب برنامج الأستاذ".to_string());
        }
        let token = crypto::new_nonce();
        *self.active.lock().unwrap() = Some(ActiveWatch {
            student_id,
            pc_name,
            token: token.clone(),
            control_enabled,
            size,
            on_input: Arc::new(on_input),
            on_closed: Arc::new(on_closed),
        });
        Ok(token)
    }
}

/// One picture: BGRA rows, top to bottom.
struct Frame {
    data: Vec<u8>,
    width: i32,
    height: i32,
}

/// Size of the decoded picture for a student's screen: at most `max_height` high, both sides even.
pub fn frame_size(screen_w: i32, screen_h: i32, max_height: i32) -> (i32, i32) {
    if !(64..=8192).contains(&screen_w) || !(64..=8192).contains(&screen_h) {
        return (1280, 720); // not reported
    }
    let h = screen_h.min(max_height);
    let w = (screen_w as f64 * h as f64 / screen_h as f64).round() as i32;
    (w / 2 * 2, h / 2 * 2)
}

/// MPEG-TS on stdin, raw BGRA frames of that size on stdout. Our reduced ffmpeg has no picture formats (BMP...).
fn decoder_command(ffmpeg: &Path, width: i32, height: i32) -> Command {
    let mut cmd = Command::new(ffmpeg);
    cmd.args([
        "-hide_banner", "-loglevel", "error",
        "-flags", "low_delay",
        "-probesize", "32",
        "-analyzeduration", "0",
        "-f", "mpegts", "-i", "pipe:0",
        "-an",
        "-vf", &format!("scale={width}:{height}:flags=bicubic,format=bgra"),
        "-fps_mode", "passthrough",
        "-f", "rawvideo",
        "pipe:1",
    ]);
    cmd.stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .creation_flags(CREATE_NO_WINDOW);
    cmd
}

struct WatchWinState {
    pc_name: String,
    control_enabled: bool,
    frame: Arc<Mutex<Option<Frame>>>,
    video_rect: RECT,
    toggle_rect: RECT,
    on_input: Arc<dyn Fn(InputPayload) + Send + Sync>,
    stop_flag: Arc<AtomicBool>,
    last_move: Instant,
    font_title: isize,
    font_btn: isize,
}

fn watch_windows() -> &'static Mutex<HashMap<isize, WatchWinState>> {
    static MAP: OnceLock<Mutex<HashMap<isize, WatchWinState>>> = OnceLock::new();
    MAP.get_or_init(|| Mutex::new(HashMap::new()))
}

unsafe fn register_watch_class(hinst: isize) {
    static REG: AtomicBool = AtomicBool::new(false);
    if REG.swap(true, Ordering::SeqCst) {
        return;
    }
    let icon = LoadIconW(hinst, 1 as *const u16);
    let icon = if icon != 0 { icon } else { LoadIconW(0, IDI_APPLICATION) };
    let cls = to_wide("TeacherHelperWatchWnd");
    let wc = WNDCLASSW {
        style: CS_HREDRAW | CS_VREDRAW,
        lpfnWndProc: Some(watch_wnd_proc),
        hInstance: hinst,
        hIcon: icon,
        hCursor: LoadCursorW(0, IDC_ARROW),
        lpszClassName: cls.as_ptr(),
        ..std::mem::zeroed()
    };
    RegisterClassW(&wc);
}

fn handle_view_stream(stream: TcpStream, active: &Arc<Mutex<Option<ActiveWatch>>>) {
    let _ = stream.set_nodelay(true);
    let _ = stream.set_read_timeout(Some(Duration::from_secs(10)));
    let mut reader = BufReader::new(stream);
    let mut line = String::new();
    if reader.read_line(&mut line).is_err() {
        return;
    }
    let tok = line.trim();

    let session = {
        let g = active.lock().unwrap();
        match g.as_ref() {
            Some(a) if crypto::same_text(Some(tok), Some(&a.token)) => Some((
                a.student_id.clone(),
                a.pc_name.clone(),
                a.control_enabled,
                a.size,
                a.on_input.clone(),
                a.on_closed.clone(),
            )),
            _ => None,
        }
    };
    let Some((student_id, pc_name, control_enabled, (width, height), on_input, on_closed)) = session else {
        return;
    };

    let ffmpeg = exe_dir().join("ffmpeg.exe");
    let mut cmd = decoder_command(&ffmpeg, width, height);

    let Ok(mut child) = cmd.spawn() else {
        on_closed(student_id);
        return;
    };
    let (Some(mut stdin), Some(mut stdout)) = (child.stdin.take(), child.stdout.take()) else {
        let _ = child.kill();
        on_closed(student_id);
        return;
    };

    let latest_frame: Arc<Mutex<Option<Frame>>> = Arc::new(Mutex::new(None));
    let stop_flag = Arc::new(AtomicBool::new(false));
    let hwnd_slot = Arc::new(Mutex::new(0isize));

    // Spawn native Watch UI window on its own thread
    let ui_frame = latest_frame.clone();
    let ui_stop = stop_flag.clone();
    let ui_hwnd = hwnd_slot.clone();
    let ui_name = pc_name.clone();
    let ui_thread = thread::Builder::new()
        .name("watch-ui".into())
        .spawn(move || {
            run_watch_window(ui_name, control_enabled, ui_frame, on_input, ui_stop, ui_hwnd);
        })
        .ok();

    // Thread pumping TCP mpegts -> ffmpeg stdin
    let mut stream = reader.into_inner();
    let socket = stream.try_clone().ok();
    let _ = stream.set_read_timeout(Some(Duration::from_secs(15)));
    let pump_stop = stop_flag.clone();
    let pump_thread = thread::Builder::new()
        .name("watch-pump".into())
        .spawn(move || {
            let mut buf = [0u8; 64 * 1024];
            while !pump_stop.load(Ordering::Relaxed) {
                match stream.read(&mut buf) {
                    Ok(0) => break,
                    Ok(n) => {
                        if stdin.write_all(&buf[..n]).is_err() {
                            break;
                        }
                    }
                    Err(_) => break,
                }
            }
            drop(stdin);
        })
        .ok();

    // Current thread reads decoded BMP frames from ffmpeg stdout
    while !stop_flag.load(Ordering::Relaxed) {
        let mut data = vec![0u8; (width * height * 4) as usize];
        if stdout.read_exact(&mut data).is_err() {
            break;
        }
        *latest_frame.lock().unwrap() = Some(Frame { data, width, height });
        let hwnd = *hwnd_slot.lock().unwrap();
        if hwnd != 0 {
            unsafe {
                PostMessageW(hwnd as HWND, WM_FRAME_READY, 0, 0);
            }
        }
    }

    stop_flag.store(true, Ordering::Relaxed);
    let _ = child.kill();
    let _ = child.wait();
    if let Some(s) = socket {
        let _ = s.shutdown(std::net::Shutdown::Both); // the pump must not wait for a student that hangs
    }
    let hwnd = *hwnd_slot.lock().unwrap();
    if hwnd != 0 {
        unsafe {
            PostMessageW(hwnd as HWND, WM_STREAM_ENDED, 0, 0);
        }
    }
    if let Some(t) = pump_thread {
        let _ = t.join();
    }
    if let Some(t) = ui_thread {
        let _ = t.join();
    }
    on_closed(student_id);
}

fn run_watch_window(
    pc_name: String,
    control_enabled: bool,
    frame: Arc<Mutex<Option<Frame>>>,
    on_input: Arc<dyn Fn(InputPayload) + Send + Sync>,
    stop_flag: Arc<AtomicBool>,
    hwnd_slot: Arc<Mutex<isize>>,
) {
    unsafe {
        let hinst = GetModuleHandleW(std::ptr::null());
        register_watch_class(hinst);

        let w = 1040;
        let h = 640;
        let sx = GetSystemMetrics(SM_CXSCREEN);
        let sy = GetSystemMetrics(SM_CYSCREEN);
        let title = format!("{pc_name} — مراقبة وتحكم");
        let cls = to_wide("TeacherHelperWatchWnd");
        let hwnd = CreateWindowExW(
            0,
            cls.as_ptr(),
            to_wide(&title).as_ptr(),
            WS_OVERLAPPEDWINDOW | WS_VISIBLE,
            ((sx - w) / 2).max(0),
            ((sy - h) / 2).max(0),
            w,
            h,
            0,
            0,
            hinst,
            std::ptr::null(),
        );
        if hwnd == 0 {
            stop_flag.store(true, Ordering::Relaxed);
            return;
        }

        let font_title = CreateFontW(
            -16, 0, 0, 0, FW_BOLD as i32, 0, 0, 0, 1, 0, 0, CLEARTYPE_QUALITY as u32, 0,
            to_wide("Segoe UI").as_ptr(),
        );
        let font_btn = CreateFontW(
            -14, 0, 0, 0, FW_SEMIBOLD as i32, 0, 0, 0, 1, 0, 0, CLEARTYPE_QUALITY as u32, 0,
            to_wide("Segoe UI").as_ptr(),
        );

        watch_windows().lock().unwrap().insert(
            hwnd as isize,
            WatchWinState {
                pc_name,
                control_enabled,
                frame,
                video_rect: RECT { left: 0, top: BAR_H, right: w, bottom: h },
                toggle_rect: RECT { left: 12, top: 6, right: 190, bottom: BAR_H - 6 },
                on_input,
                stop_flag: stop_flag.clone(),
                last_move: Instant::now() - Duration::from_secs(1),
                font_title,
                font_btn,
            },
        );
        *hwnd_slot.lock().unwrap() = hwnd as isize;

        ShowWindow(hwnd, SW_SHOW);
        SetForegroundWindow(hwnd);

        let mut msg: MSG = std::mem::zeroed();
        while GetMessageW(&mut msg, 0, 0, 0) > 0 {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        *hwnd_slot.lock().unwrap() = 0;
        if font_title != 0 {
            DeleteObject(font_title);
        }
        if font_btn != 0 {
            DeleteObject(font_btn);
        }
        stop_flag.store(true, Ordering::Relaxed);
    }
}

fn map_to_norm(rc: RECT, px: i32, py: i32) -> Option<(f64, f64)> {
    let vw = rc.right - rc.left;
    let vh = rc.bottom - rc.top;
    if vw <= 0 || vh <= 0 {
        return None;
    }
    if px < rc.left || px > rc.right || py < rc.top || py > rc.bottom {
        return None;
    }
    let x = ((px - rc.left) as f64 / vw as f64).clamp(0.0, 1.0);
    let y = ((py - rc.top) as f64 / vh as f64).clamp(0.0, 1.0);
    Some((x, y))
}

fn send_mouse_btn(hwnd: HWND, lparam: LPARAM, kind: &str, button: &str) {
    let px = (lparam as i32) as i16 as i32;
    let py = ((lparam >> 16) as i32) as i16 as i32;

    // Check toggle button click on left-down
    if kind == "down" && button == "left" {
        let toggled = {
            let mut map = watch_windows().lock().unwrap();
            if let Some(st) = map.get_mut(&(hwnd as isize)) {
                let tr = st.toggle_rect;
                if px >= tr.left && px <= tr.right && py >= tr.top && py <= tr.bottom {
                    st.control_enabled = !st.control_enabled;
                    true
                } else {
                    false
                }
            } else {
                false
            }
        };
        if toggled {
            unsafe {
                InvalidateRect(hwnd, std::ptr::null(), 0);
            }
            return;
        }
    }

    let send_data = {
        let map = watch_windows().lock().unwrap();
        map.get(&(hwnd as isize)).and_then(|st| {
            if !st.control_enabled {
                return None;
            }
            let (x, y) = map_to_norm(st.video_rect, px, py)?;
            Some((st.on_input.clone(), x, y))
        })
    };
    if let Some((cb, x, y)) = send_data {
        cb(InputPayload {
            kind: kind.to_string(),
            x,
            y,
            button: button.to_string(),
            ..Default::default()
        });
    }
}

fn send_key_event(hwnd: HWND, lparam: LPARAM, key_up: bool) {
    let scan_code = ((lparam >> 16) & 0xFF) as i32;
    if scan_code == 0 {
        return;
    }
    let extended = ((lparam >> 24) & 1) != 0;
    let cb = {
        let map = watch_windows().lock().unwrap();
        map.get(&(hwnd as isize)).and_then(|st| {
            if st.control_enabled {
                Some(st.on_input.clone())
            } else {
                None
            }
        })
    };
    if let Some(cb) = cb {
        cb(InputPayload {
            kind: "key".to_string(),
            scan_code,
            extended,
            key_up,
            ..Default::default()
        });
    }
}

unsafe extern "system" fn watch_wnd_proc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    match msg {
        WM_ERASEBKGND => 1,
        WM_FRAME_READY => {
            InvalidateRect(hwnd, std::ptr::null(), 0);
            0
        }
        WM_STREAM_ENDED => {
            DestroyWindow(hwnd);
            0
        }
        WM_MOUSEMOVE => {
            let px = (lparam as i32) as i16 as i32;
            let py = ((lparam >> 16) as i32) as i16 as i32;
            let send_data = {
                let mut map = watch_windows().lock().unwrap();
                map.get_mut(&(hwnd as isize)).and_then(|st| {
                    if !st.control_enabled || st.last_move.elapsed() < Duration::from_millis(25) {
                        return None;
                    }
                    let (x, y) = map_to_norm(st.video_rect, px, py)?;
                    st.last_move = Instant::now();
                    Some((st.on_input.clone(), x, y))
                })
            };
            if let Some((cb, x, y)) = send_data {
                cb(InputPayload {
                    kind: "move".to_string(),
                    x,
                    y,
                    ..Default::default()
                });
            }
            0
        }
        WM_LBUTTONDOWN => {
            send_mouse_btn(hwnd, lparam, "down", "left");
            0
        }
        WM_LBUTTONUP => {
            send_mouse_btn(hwnd, lparam, "up", "left");
            0
        }
        WM_RBUTTONDOWN => {
            send_mouse_btn(hwnd, lparam, "down", "right");
            0
        }
        WM_RBUTTONUP => {
            send_mouse_btn(hwnd, lparam, "up", "right");
            0
        }
        WM_MBUTTONDOWN => {
            send_mouse_btn(hwnd, lparam, "down", "middle");
            0
        }
        WM_MBUTTONUP => {
            send_mouse_btn(hwnd, lparam, "up", "middle");
            0
        }
        WM_MOUSEWHEEL => {
            let delta = ((wparam >> 16) as u16) as i16 as i32;
            let cb = {
                let map = watch_windows().lock().unwrap();
                map.get(&(hwnd as isize)).and_then(|st| {
                    if st.control_enabled {
                        Some(st.on_input.clone())
                    } else {
                        None
                    }
                })
            };
            if let Some(cb) = cb {
                cb(InputPayload {
                    kind: "wheel".to_string(),
                    delta,
                    ..Default::default()
                });
            }
            0
        }
        WM_KEYDOWN | WM_SYSKEYDOWN => {
            send_key_event(hwnd, lparam, false);
            0
        }
        WM_KEYUP | WM_SYSKEYUP => {
            send_key_event(hwnd, lparam, true);
            0
        }
        WM_PAINT => {
            paint_watch_window(hwnd);
            0
        }
        WM_CLOSE => {
            if let Some(st) = watch_windows().lock().unwrap().get(&(hwnd as isize)) {
                st.stop_flag.store(true, Ordering::Relaxed);
            }
            DestroyWindow(hwnd);
            0
        }
        WM_DESTROY => {
            watch_windows().lock().unwrap().remove(&(hwnd as isize));
            PostQuitMessage(0);
            0
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

unsafe fn paint_watch_window(hwnd: HWND) {
    let mut ps: PAINTSTRUCT = std::mem::zeroed();
    let hdc = BeginPaint(hwnd, &mut ps);
    let mut rc: RECT = std::mem::zeroed();
    GetClientRect(hwnd, &mut rc);
    let cw = (rc.right - rc.left).max(1);
    let ch = (rc.bottom - rc.top).max(1);

    let mem_dc = CreateCompatibleDC(hdc);
    let mem_bmp = CreateCompatibleBitmap(hdc, cw, ch);
    let old_bmp = SelectObject(mem_dc, mem_bmp);

    // Dark canvas background
    let bg_br = CreateSolidBrush(rgb(15, 23, 42));
    FillRect(mem_dc, &rc, bg_br);
    DeleteObject(bg_br);

    // Top control bar
    let bar_rc = RECT { left: 0, top: 0, right: cw, bottom: BAR_H };
    let bar_br = CreateSolidBrush(rgb(24, 52, 86));
    FillRect(mem_dc, &bar_rc, bar_br);
    DeleteObject(bar_br);

    let info = {
        let map = watch_windows().lock().unwrap();
        map.get(&(hwnd as isize)).map(|s| {
            (
                s.pc_name.clone(),
                s.control_enabled,
                s.frame.clone(),
                s.font_title,
                s.font_btn,
            )
        })
    };

    if let Some((pc_name, control_enabled, frame_arc, font_title, font_btn)) = info {
        // Remote control toggle pill button (left side)
        let toggle_rc = RECT { left: 12, top: 6, right: 196, bottom: BAR_H - 6 };
        let btn_col = if control_enabled {
            rgb(22, 163, 74)
        } else {
            rgb(51, 65, 85)
        };
        let btn_br = CreateSolidBrush(btn_col);
        let btn_pen = CreatePen(PS_SOLID as i32, 1, btn_col);
        let ob = SelectObject(mem_dc, btn_br);
        let op = SelectObject(mem_dc, btn_pen);
        RoundRect(
            mem_dc,
            toggle_rc.left,
            toggle_rc.top,
            toggle_rc.right,
            toggle_rc.bottom,
            8,
            8,
        );
        SelectObject(mem_dc, ob);
        SelectObject(mem_dc, op);
        DeleteObject(btn_br);
        DeleteObject(btn_pen);

        SetBkMode(mem_dc, TRANSPARENT as i32);
        SetTextColor(mem_dc, rgb(255, 255, 255));
        let old_f = if font_btn != 0 { SelectObject(mem_dc, font_btn) } else { 0 };
        let btn_label = if control_enabled {
            "التحكم عن بُعد: مفعل"
        } else {
            "تفعيل التحكم عن بُعد"
        };
        let mut btn_w = to_wide(btn_label);
        let mut tr = toggle_rc;
        DrawTextW(
            mem_dc,
            btn_w.as_mut_ptr(),
            (btn_w.len().saturating_sub(1)) as i32,
            &mut tr,
            DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING,
        );

        // Student title on the right side
        if font_title != 0 {
            SelectObject(mem_dc, font_title);
        }
        let mut title_rc = RECT { left: 210, top: 0, right: cw - 14, bottom: BAR_H };
        let title_str = format!("مراقبة: {pc_name}");
        let mut title_w = to_wide(&title_str);
        DrawTextW(
            mem_dc,
            title_w.as_mut_ptr(),
            (title_w.len().saturating_sub(1)) as i32,
            &mut title_rc,
            DT_RIGHT | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING,
        );

        // Video area (letterboxed to preserve aspect ratio)
        let avail_w = cw.max(1);
        let avail_h = (ch - BAR_H).max(1);
        let mut v_rect = RECT { left: 0, top: BAR_H, right: cw, bottom: ch };

        let frame_guard = frame_arc.lock().unwrap();
        if let Some(ref f) = *frame_guard {
            let scale_w = avail_w as f64 / f.width as f64;
            let scale_h = avail_h as f64 / f.height as f64;
            let scale = scale_w.min(scale_h);
            let dst_w = ((f.width as f64 * scale).round() as i32).max(1);
            let dst_h = ((f.height as f64 * scale).round() as i32).max(1);
            let dst_x = (avail_w - dst_w) / 2;
            let dst_y = BAR_H + (avail_h - dst_h) / 2;
            v_rect = RECT {
                left: dst_x,
                top: dst_y,
                right: dst_x + dst_w,
                bottom: dst_y + dst_h,
            };

            SetStretchBltMode(mem_dc, HALFTONE as i32);
            let mut bmi: BITMAPINFO = std::mem::zeroed(); // biCompression 0 = BI_RGB
            bmi.bmiHeader.biSize = std::mem::size_of::<BITMAPINFOHEADER>() as u32;
            bmi.bmiHeader.biWidth = f.width;
            bmi.bmiHeader.biHeight = -f.height; // top-down
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            let bits = f.data.as_ptr() as *const std::ffi::c_void;
            StretchDIBits(
                mem_dc,
                dst_x,
                dst_y,
                dst_w,
                dst_h,
                0,
                0,
                f.width,
                f.height,
                bits,
                &bmi,
                DIB_RGB_COLORS,
                SRCCOPY,
            );
        } else {
            SetTextColor(mem_dc, rgb(148, 163, 184));
            let mut wait_rc = v_rect;
            let mut wait_w = to_wide("جاري الاتصال بشاشة التلميذ...");
            DrawTextW(
                mem_dc,
                wait_w.as_mut_ptr(),
                (wait_w.len().saturating_sub(1)) as i32,
                &mut wait_rc,
                DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_RTLREADING,
            );
        }
        drop(frame_guard);

        if old_f != 0 {
            SelectObject(mem_dc, old_f);
        }

        if let Some(st) = watch_windows().lock().unwrap().get_mut(&(hwnd as isize)) {
            st.video_rect = v_rect;
            st.toggle_rect = toggle_rc;
        }
    }

    BitBlt(hdc, 0, 0, cw, ch, mem_dc, 0, 0, SRCCOPY);
    SelectObject(mem_dc, old_bmp);
    DeleteObject(mem_bmp);
    DeleteDC(mem_dc);
    EndPaint(hwnd, &ps);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn frame_size_keeps_the_shape_and_is_even() {
        assert_eq!(frame_size(1920, 1080, 900), (1600, 900));
        assert_eq!(frame_size(1366, 768, 900), (1366, 768));
        assert_eq!(frame_size(1365, 767, 900), (1364, 766));
        assert_eq!(frame_size(0, 0, 900), (1280, 720));
    }
}
