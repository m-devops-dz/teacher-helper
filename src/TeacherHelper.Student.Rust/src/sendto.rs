use std::ffi::c_void;
use std::fs;
use std::io::{BufRead, BufReader, Write};
use std::net::{Ipv4Addr, SocketAddrV4, TcpListener, TcpStream};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
use std::thread;
use std::time::Duration;

use crate::actions::to_wide;
use crate::config::{local_dir, log_error, APP_NAME};
use crate::crypto;
use crate::ui::show_error_box;

const SHORTCUT_FILE_NAME: &str = "إرسال إلى الأستاذ.lnk";
const OLD_SHORTCUT_FILE_NAME: &str = "الأستاذ (قاعتي).lnk";

#[repr(C)]
struct Guid {
    data1: u32,
    data2: u16,
    data3: u16,
    data4: [u8; 8],
}

const CLSID_SHELL_LINK: Guid = Guid {
    data1: 0x00021401,
    data2: 0x0000,
    data3: 0x0000,
    data4: [0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46],
};

const IID_ISHELL_LINK_W: Guid = Guid {
    data1: 0x000214F9,
    data2: 0x0000,
    data3: 0x0000,
    data4: [0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46],
};

const IID_IPERSIST_FILE: Guid = Guid {
    data1: 0x0000010B,
    data2: 0x0000,
    data3: 0x0000,
    data4: [0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46],
};

#[repr(C)]
struct ComObj {
    vtbl: *const *const c_void,
}

#[link(name = "ole32")]
extern "system" {
    fn CoInitializeEx(pv_reserved: *mut c_void, dw_co_init: u32) -> i32;
    fn CoCreateInstance(
        rclsid: *const Guid,
        p_unk_outer: *mut c_void,
        dw_cls_context: u32,
        riid: *const Guid,
        ppv: *mut *mut c_void,
    ) -> i32;
    fn CoUninitialize();
}

#[link(name = "shell32")]
extern "system" {
    fn SHGetFolderPathW(
        hwnd: isize,
        csidl: i32,
        h_token: isize,
        dw_flags: u32,
        psz_path: *mut u16,
    ) -> i32;
    fn SHChangeNotify(w_event_id: i32, u_flags: u32, dw_item1: *const u16, dw_item2: isize);
}

#[link(name = "kernel32")]
extern "system" {
    fn GetCurrentProcessId() -> u32;
    fn ProcessIdToSessionId(dw_process_id: u32, p_session_id: *mut u32) -> i32;
}

pub fn current_session_id() -> u32 {
    let mut sid: u32 = 0;
    unsafe {
        if ProcessIdToSessionId(GetCurrentProcessId(), &mut sid) != 0 {
            return sid;
        }
    }
    0
}

fn sendto_dir() -> Option<PathBuf> {
    const CSIDL_SENDTO: i32 = 0x0009;
    let mut buf = [0u16; 520];
    let hr = unsafe { SHGetFolderPathW(0, CSIDL_SENDTO, 0, 0, buf.as_mut_ptr()) };
    if hr >= 0 {
        let len = buf.iter().position(|&c| c == 0).unwrap_or(0);
        if len > 0 {
            return Some(PathBuf::from(String::from_utf16_lossy(&buf[..len])));
        }
    }
    std::env::var_os("APPDATA")
        .map(PathBuf::from)
        .map(|p| p.join("Microsoft").join("Windows").join("SendTo"))
}

pub fn shortcut_path() -> Option<PathBuf> {
    sendto_dir().map(|d| d.join(SHORTCUT_FILE_NAME))
}

fn ipc_file_path() -> PathBuf {
    local_dir().join(format!("sendto-ipc-{}.txt", current_session_id()))
}

pub fn ensure_shortcut(exe_path: &Path) {
    let Some(lnk_path) = shortcut_path() else {
        return;
    };
    if let Some(parent) = lnk_path.parent() {
        let _ = fs::create_dir_all(parent);
    let old_path = parent.join(OLD_SHORTCUT_FILE_NAME);
        if old_path.exists() {
            let _ = fs::remove_file(old_path);
        }
    }
    create_shortcut_at(&lnk_path, exe_path);
    if let Some(dir) = lnk_path.parent() {
        let dir_str = dir.to_string_lossy().to_string();
        unsafe {
            SHChangeNotify(0x00001000, 0x0005, to_wide(&dir_str).as_ptr(), 0);
        }
    }
}

fn create_shortcut_at(lnk_path: &Path, exe_path: &Path) {
    let target = exe_path.to_string_lossy().to_string();
    let work_dir = exe_path
        .parent()
        .map(|p| p.to_string_lossy().to_string())
        .unwrap_or_default();

    unsafe {
        let init_hr = CoInitializeEx(std::ptr::null_mut(), 2 /* COINIT_APARTMENTTHREADED */);
        let did_init = init_hr >= 0;

        let mut sl_ptr: *mut c_void = std::ptr::null_mut();
        let hr = CoCreateInstance(
            &CLSID_SHELL_LINK,
            std::ptr::null_mut(),
            1, /* CLSCTX_INPROC_SERVER */
            &IID_ISHELL_LINK_W,
            &mut sl_ptr,
        );
        if hr >= 0 && !sl_ptr.is_null() {
            let sl = sl_ptr as *mut ComObj;
            let vtbl = (*sl).vtbl;

            // IShellLinkW::SetPath (index 20)
            let set_path: unsafe extern "system" fn(*mut c_void, *const u16) -> i32 =
                std::mem::transmute(*vtbl.add(20));
            let _ = set_path(sl_ptr, to_wide(&target).as_ptr());

            // IShellLinkW::SetArguments (index 11)
            let set_args: unsafe extern "system" fn(*mut c_void, *const u16) -> i32 =
                std::mem::transmute(*vtbl.add(11));
            let _ = set_args(sl_ptr, to_wide("--send-to").as_ptr());

            // IShellLinkW::SetWorkingDirectory (index 9)
            let set_wd: unsafe extern "system" fn(*mut c_void, *const u16) -> i32 =
                std::mem::transmute(*vtbl.add(9));
            let _ = set_wd(sl_ptr, to_wide(&work_dir).as_ptr());

            // IShellLinkW::SetDescription (index 7)
            let set_desc: unsafe extern "system" fn(*mut c_void, *const u16) -> i32 =
                std::mem::transmute(*vtbl.add(7));
            let _ = set_desc(sl_ptr, to_wide("إرسال ملفات إلى الأستاذ (قاعتي)").as_ptr());

            // IShellLinkW::SetIconLocation (index 17)
            let set_icon: unsafe extern "system" fn(*mut c_void, *const u16, i32) -> i32 =
                std::mem::transmute(*vtbl.add(17));
            let _ = set_icon(sl_ptr, to_wide(&target).as_ptr(), 0);

            // IUnknown::QueryInterface (index 0) -> IPersistFile
            let qi: unsafe extern "system" fn(*mut c_void, *const Guid, *mut *mut c_void) -> i32 =
                std::mem::transmute(*vtbl.add(0));
            let mut pf_ptr: *mut c_void = std::ptr::null_mut();
            if qi(sl_ptr, &IID_IPERSIST_FILE, &mut pf_ptr) >= 0 && !pf_ptr.is_null() {
                let pf = pf_ptr as *mut ComObj;
                let pf_vtbl = (*pf).vtbl;
                // IPersistFile::Save (index 6)
                let save: unsafe extern "system" fn(*mut c_void, *const u16, i32) -> i32 =
                    std::mem::transmute(*pf_vtbl.add(6));
                let lnk_str = lnk_path.to_string_lossy().to_string();
                let save_hr = save(pf_ptr, to_wide(&lnk_str).as_ptr(), 1);
                if save_hr < 0 {
                    log_error(&format!("IPersistFile::Save failed: 0x{save_hr:08x}"));
                }
                let release_pf: unsafe extern "system" fn(*mut c_void) -> u32 =
                    std::mem::transmute(*pf_vtbl.add(2));
                release_pf(pf_ptr);
            }

            let release_sl: unsafe extern "system" fn(*mut c_void) -> u32 =
                std::mem::transmute(*vtbl.add(2));
            release_sl(sl_ptr);
        } else {
            log_error(&format!("CoCreateInstance(ShellLink) failed: 0x{hr:08x}"));
        }

        if did_init {
            CoUninitialize();
        }
    }
}

pub fn remove_shortcut() {
    if let Some(dir) = sendto_dir() {
        for name in [SHORTCUT_FILE_NAME, OLD_SHORTCUT_FILE_NAME] {
            let _ = fs::remove_file(dir.join(name));
        }
        let dir_str = dir.to_string_lossy().to_string();
        unsafe {
            SHChangeNotify(0x00001000, 0x0005, to_wide(&dir_str).as_ptr(), 0);
        }
    }
}

pub struct IpcGuard {
    stop: Arc<AtomicBool>,
    path: PathBuf,
}

impl Drop for IpcGuard {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Relaxed);
        let _ = fs::remove_file(&self.path);
    }
}

pub fn start_ipc_server<F>(on_paths: F) -> Option<IpcGuard>
where
    F: Fn(Vec<String>) -> Option<String> + Send + Sync + 'static,
{
    let addr = SocketAddrV4::new(Ipv4Addr::LOCALHOST, 0);
    let Ok(listener) = TcpListener::bind(addr) else {
        log_error("Failed to bind SendTo IPC server");
        return None;
    };
    let port = listener.local_addr().ok()?.port();
    let token = crypto::new_nonce();
    let path = ipc_file_path();
    if let Some(parent) = path.parent() {
        let _ = fs::create_dir_all(parent);
    }
    if let Err(e) = fs::write(&path, format!("{port}\n{token}\n")) {
        log_error(&format!("Writing SendTo IPC file failed: {e}"));
        return None;
    }

    let stop = Arc::new(AtomicBool::new(false));
    let stop_bg = stop.clone();
    let cb = Arc::new(on_paths);
    thread::Builder::new()
        .name("sendto-ipc".into())
        .spawn(move || {
            for stream in listener.incoming().flatten() {
                if stop_bg.load(Ordering::Relaxed) {
                    break;
                }
                let tok = token.clone();
                let handler = cb.clone();
                thread::spawn(move || handle_ipc_client(stream, &tok, &*handler));
            }
        })
        .ok();

    Some(IpcGuard { stop, path })
}

fn handle_ipc_client<F>(stream: TcpStream, expected_token: &str, on_paths: &F)
where
    F: Fn(Vec<String>) -> Option<String>,
{
    let _ = stream.set_read_timeout(Some(Duration::from_secs(5)));
    let _ = stream.set_write_timeout(Some(Duration::from_secs(5)));
    let Ok(writer_stream) = stream.try_clone() else {
        return;
    };
    let mut reader = BufReader::new(stream);
    let mut writer = writer_stream;

    let mut tok = String::new();
    if reader.read_line(&mut tok).unwrap_or(0) == 0 {
        return;
    }
    if !crypto::same_text(Some(tok.trim()), Some(expected_token)) {
        let _ = writer.write_all(b"ERR:\xD8\xBA\xD9\x8A\xD8\xB1 \xD9\x85\xD8\xB5\xD8\xB1\xD8\xAD\n");
        return;
    }

    let mut paths = Vec::new();
    loop {
        let mut line = String::new();
        match reader.read_line(&mut line) {
            Ok(0) | Err(_) => break,
            Ok(_) => {
                let trimmed = line.trim_end_matches(&['\r', '\n'][..]);
                if trimmed.is_empty() {
                    break;
                }
                paths.push(trimmed.to_string());
            }
        }
    }

    match on_paths(paths) {
        None => {
            let _ = writer.write_all(b"OK\n");
        }
        Some(err) => {
            let _ = writer.write_all(format!("ERR:{err}\n").as_bytes());
        }
    }
}

pub fn forward_to_running(paths: &[String]) {
    if paths.is_empty() {
        return;
    }
    let path = ipc_file_path();
    let Ok(raw) = fs::read_to_string(&path) else {
        show_error_box(
            APP_NAME,
            "برنامج التلميذ (قاعتي) غير شغّال حالياً.\nتأكد من تشغيل البرنامج واتصاله بالأستاذ ثم أعد المحاولة.",
        );
        return;
    };
    let mut lines = raw.lines();
    let port: u16 = lines
        .next()
        .and_then(|s| s.trim().parse().ok())
        .unwrap_or(0);
    let token = lines.next().unwrap_or("").trim();
    if port == 0 || token.is_empty() {
        show_error_box(APP_NAME, "تعذر التواصل مع برنامج التلميذ.");
        return;
    }

    let addr = SocketAddrV4::new(Ipv4Addr::LOCALHOST, port);
    let Ok(mut tcp) = TcpStream::connect_timeout(&addr.into(), Duration::from_secs(3)) else {
        show_error_box(APP_NAME, "برنامج التلميذ (قاعتي) غير شغّال حالياً.");
        return;
    };
    let _ = tcp.set_read_timeout(Some(Duration::from_secs(5)));
    let _ = tcp.set_write_timeout(Some(Duration::from_secs(5)));

    let mut payload = format!("{token}\n");
    for p in paths {
        payload.push_str(p);
        payload.push('\n');
    }
    payload.push('\n');

    if tcp.write_all(payload.as_bytes()).is_err() {
        show_error_box(APP_NAME, "تعذر إرسال الطلب إلى برنامج التلميذ.");
        return;
    }

    let mut reader = BufReader::new(tcp);
    let mut reply = String::new();
    if reader.read_line(&mut reply).is_ok() {
        let trimmed = reply.trim_end_matches(&['\r', '\n'][..]);
        if let Some(err) = trimmed.strip_prefix("ERR:") {
            show_error_box(APP_NAME, err);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn create_shortcut_writes_valid_lnk_file() {
        let tmp = std::env::temp_dir().join(format!("th-lnk-test-{}", crypto::new_nonce()));
        fs::create_dir_all(&tmp).unwrap();
        let lnk = tmp.join(SHORTCUT_FILE_NAME);
        let exe = std::env::current_exe().unwrap();
        create_shortcut_at(&lnk, &exe);
        let meta = fs::metadata(&lnk).expect("shortcut .lnk should exist");
        assert!(meta.len() > 64, "shortcut file unexpectedly small: {}", meta.len());
        let bytes = fs::read(&lnk).unwrap();
        assert_eq!(&bytes[0..4], &[0x4C, 0x00, 0x00, 0x00], "missing LNK magic header");
        let _ = fs::remove_dir_all(&tmp);
    }
}
