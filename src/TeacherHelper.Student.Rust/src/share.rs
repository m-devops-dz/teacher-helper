use std::io::{Read, Write};
use std::net::{Ipv4Addr, SocketAddr, SocketAddrV4, TcpStream, UdpSocket};
use std::os::windows::process::CommandExt;
use std::path::PathBuf;
use std::process::{Child, ChildStdin, Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;

use crate::actions::kill_by_name;
use crate::config::{exe_dir, log_error, log_info, StudentConfig};
use crate::protocol::{SharePayload, Transport};
use crate::ui::{post_ui, UiCommand};

const CREATE_NO_WINDOW: u32 = 0x08000000;

struct Inner {
    active: bool,
    transport: Option<String>,
    stop_flag: Option<Arc<AtomicBool>>,
    ffplay: Option<Child>,
    ffplay_in: Option<ChildStdin>,
}

#[derive(Clone)]
pub struct ScreenShare {
    config: StudentConfig,
    inner: Arc<Mutex<Inner>>,
    on_state_change: Arc<dyn Fn(bool, Option<String>) + Send + Sync>,
}

impl ScreenShare {
    pub fn new<F: Fn(bool, Option<String>) + Send + Sync + 'static>(
        config: StudentConfig,
        on_state_change: F,
    ) -> Self {
        Self {
            config,
            inner: Arc::new(Mutex::new(Inner {
                active: false,
                transport: None,
                stop_flag: None,
                ffplay: None,
                ffplay_in: None,
            })),
            on_state_change: Arc::new(on_state_change),
        }
    }

    pub fn is_viewing(&self) -> bool {
        self.inner.lock().map(|g| g.active).unwrap_or(false)
    }

    pub fn transport(&self) -> Option<String> {
        self.inner.lock().ok().and_then(|g| g.transport.clone())
    }

    fn ffplay_path(&self) -> Option<PathBuf> {
        if let Some(ref p) = self.config.ffplay_path {
            let pb = PathBuf::from(p);
            if pb.exists() {
                return Some(pb);
            }
        }
        let local = exe_dir().join("ffplay.exe");
        if local.exists() { Some(local) } else { None }
    }

    pub fn start(&self, share: SharePayload, teacher_ip: Ipv4Addr) -> bool {
        self.stop();
        let Some(exe) = self.ffplay_path() else {
            log_error("ffplay.exe not found next to TeacherHelper.Student.exe");
            return false;
        };

        let stop = Arc::new(AtomicBool::new(false));
        let separate_cursor = share.separate_cursor;
        {
            let mut g = self.inner.lock().unwrap();
            g.active = true;
            g.stop_flag = Some(stop.clone());
        }

        kill_by_name("ffplay");
        self.launch_ffplay(&exe);

        // Receiver thread (multicast first, fallback to TCP relay)
        let me = self.clone();
        let stop_rx = stop.clone();
        let exe_rx = exe.clone();
        thread::Builder::new()
            .name("share-rx".into())
            .spawn(move || {
                if !share.force_unicast {
                    if me.receive_multicast(&share, &stop_rx) {
                        return;
                    }
                }
                if !stop_rx.load(Ordering::Relaxed) {
                    me.receive_relay(&share, teacher_ip, &stop_rx, &exe_rx);
                }
            })
            .ok();

        // Watchdog thread: keep ffplay topmost & restart if student killed it
        let me_wd = self.clone();
        let stop_wd = stop.clone();
        thread::Builder::new()
            .name("share-wd".into())
            .spawn(move || {
                while !stop_wd.load(Ordering::Relaxed) {
                    thread::sleep(Duration::from_millis(500));
                    if stop_wd.load(Ordering::Relaxed) {
                        break;
                    }
                    let (exited, pid) = {
                        let mut g = me_wd.inner.lock().unwrap();
                        if !g.active {
                            break;
                        }
                        match g.ffplay.as_mut() {
                            Some(c) => {
                                let pid = c.id();
                                (matches!(c.try_wait(), Ok(Some(_))), Some(pid))
                            }
                            None => (true, None),
                        }
                    };
                    if exited {
                        log_info("ffplay exited while sharing; relaunching");
                        me_wd.launch_ffplay(&exe);
                    } else if let Some(pid) = pid {
                        keep_pid_topmost(pid);
                        if separate_cursor {
                            post_ui(UiCommand::RaiseShareCursor);
                        }
                    }
                }
            })
            .ok();

        let (active, transport) = {
            let g = self.inner.lock().unwrap();
            (g.active, g.transport.clone())
        };
        (self.on_state_change)(active, transport);
        true
    }

    pub fn stop(&self) {
        let was_active = {
            let mut g = self.inner.lock().unwrap();
            let prev = g.active || g.transport.is_some();
            if let Some(flag) = g.stop_flag.take() {
                flag.store(true, Ordering::Relaxed);
            }
            g.active = false;
            g.transport = None;
            g.ffplay_in = None;
            if let Some(mut c) = g.ffplay.take() {
                let _ = c.kill();
                let _ = c.wait();
            }
            prev
        };
        if was_active {
            (self.on_state_change)(false, None);
        }
    }

    fn launch_ffplay(&self, exe: &PathBuf) {
        let mut cmd = Command::new(exe);
        cmd.args([
            "-hide_banner", "-loglevel", "error",
            "-flags", "low_delay", "-framedrop", "-sync", "ext",
            "-probesize", "32", "-analyzeduration", "0",
        ]);
        // Show frames as soon as decoded (see ViewerController.cs). Only ffplay builds from 1.3.58 have setpts;
        // an older one would refuse to start with it.
        if supports_setpts(exe) {
            cmd.args(["-vf", "setpts=0"]);
        }
        cmd.args([
            "-an", "-fs", "-noborder", "-alwaysontop", "-window_title", "TeacherScreen",
            "-f", "mpegts", "-i", "pipe:0",
        ]);
        for a in &self.config.ffplay_extra_args {
            cmd.arg(a);
        }
        cmd.stdin(Stdio::piped())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .creation_flags(CREATE_NO_WINDOW);

        match cmd.spawn() {
            Ok(mut child) => {
                let stdin = child.stdin.take();
                let mut g = self.inner.lock().unwrap();
                if let Some(mut old) = g.ffplay.take() {
                    let _ = old.kill();
                }
                g.ffplay = Some(child);
                g.ffplay_in = stdin;
                log_info("ffplay started");
            }
            Err(e) => {
                log_error(&format!("Failed to start ffplay: {e}"));
            }
        }
    }

    fn write_video(&self, data: &[u8]) {
        if let Ok(mut g) = self.inner.lock() {
            if let Some(ref mut stdin) = g.ffplay_in {
                if stdin.write_all(data).is_err() {
                    g.ffplay_in = None;
                }
            }
        }
    }

    fn set_transport(&self, t: Option<&str>) {
        let changed = {
            let mut g = self.inner.lock().unwrap();
            let next = t.map(|s| s.to_string());
            if g.transport != next {
                g.transport = next.clone();
                Some((g.active, next))
            } else {
                None
            }
        };
        if let Some((active, transport)) = changed {
            (self.on_state_change)(active, transport);
        }
    }

    /// Returns true if stopped intentionally, false if multicast failed/stalled (caller should fall back to unicast).
    fn receive_multicast(&self, share: &SharePayload, stop: &AtomicBool) -> bool {
        let Ok(group) = share.multicast_group.parse::<Ipv4Addr>() else {
            return false;
        };
        let Ok(sock) = UdpSocket::bind(SocketAddrV4::new(Ipv4Addr::UNSPECIFIED, share.multicast_port)) else {
            return false;
        };
        set_udp_recv_buf(&sock, 256 * 1024);

        // Join multicast on every active IPv4 adapter (matching C# StreamReceiver.cs),
        // so PCs with multiple NICs (VirtualBox, Wi-Fi + Ethernet) receive the LAN stream.
        let mut joined = 0usize;
        for local_ip in local_ipv4_addresses() {
            match sock.join_multicast_v4(&group, &local_ip) {
                Ok(()) => joined += 1,
                Err(e) => log_info(&format!("Multicast join on {local_ip} failed: {e}")),
            }
        }
        if joined == 0 && sock.join_multicast_v4(&group, &Ipv4Addr::UNSPECIFIED).is_err() {
            return false;
        }
        let _ = sock.set_read_timeout(Some(Duration::from_secs(3)));

        let mut buf = [0u8; 65536];
        let mut receiving = false;
        while !stop.load(Ordering::Relaxed) {
            match sock.recv(&mut buf) {
                Ok(n) if n > 0 => {
                    if !receiving {
                        receiving = true;
                        let _ = sock.set_read_timeout(Some(Duration::from_secs(5)));
                        log_info("Receiving teacher screen by multicast");
                        self.set_transport(Some(Transport::MULTICAST));
                    }
                    self.write_video(&buf[..n]);
                }
                Ok(_) => {}
                Err(_) => {
                    if stop.load(Ordering::Relaxed) {
                        return true;
                    }
                    log_info(if receiving {
                        "Multicast stalled; switching to unicast"
                    } else {
                        "No multicast data; switching to unicast"
                    });
                    return false;
                }
            }
        }
        true
    }

    fn receive_relay(&self, share: &SharePayload, teacher_ip: Ipv4Addr, stop: &AtomicBool, _exe: &PathBuf) {
        let mut buf = [0u8; 64 * 1024];
        while !stop.load(Ordering::Relaxed) {
            let addr = SocketAddr::V4(SocketAddrV4::new(teacher_ip, share.relay_port));
            if let Ok(mut tcp) = TcpStream::connect_timeout(&addr, Duration::from_secs(5)) {
                let _ = tcp.set_nodelay(true);
                let _ = tcp.set_read_timeout(Some(Duration::from_secs(10)));
                let hello = format!("{}\n", share.token);
                if tcp.write_all(hello.as_bytes()).is_ok() {
                    log_info("Receiving teacher screen by unicast relay");
                    self.set_transport(Some(Transport::UNICAST));
                    while !stop.load(Ordering::Relaxed) {
                        match tcp.read(&mut buf) {
                            Ok(0) => break,
                            Ok(n) => self.write_video(&buf[..n]),
                            Err(_) => break,
                        }
                    }
                }
            }
            if !stop.load(Ordering::Relaxed) {
                thread::sleep(Duration::from_secs(2));
            }
        }
    }
}

/// Asks the ffplay once (per path) whether it has the setpts filter.
fn supports_setpts(exe: &PathBuf) -> bool {
    static CACHE: Mutex<Option<(PathBuf, bool)>> = Mutex::new(None);
    let mut cache = CACHE.lock().unwrap();
    if let Some((path, found)) = cache.as_ref() {
        if path == exe {
            return *found;
        }
    }
    let found = Command::new(exe)
        .args(["-hide_banner", "-filters"])
        .stdin(Stdio::null())
        .stderr(Stdio::null())
        .creation_flags(CREATE_NO_WINDOW)
        .output()
        .map(|o| String::from_utf8_lossy(&o.stdout).lines().any(|l| l.contains(" setpts ")))
        .unwrap_or(false);
    log_info(&format!("ffplay setpts filter: {}", if found { "yes" } else { "no" }));
    *cache = Some((exe.clone(), found));
    found
}

fn set_udp_recv_buf(sock: &UdpSocket, size: i32) {
    use std::os::windows::io::AsRawSocket;
    use windows_sys::Win32::Networking::WinSock::{setsockopt, SOCKET, SOL_SOCKET, SO_RCVBUF};
    let raw = sock.as_raw_socket() as SOCKET;
    unsafe {
        setsockopt(
            raw,
            SOL_SOCKET as i32,
            SO_RCVBUF as i32,
            &size as *const i32 as *const u8,
            std::mem::size_of::<i32>() as i32,
        );
    }
}

/// Enumerates all active non-loopback IPv4 adapter addresses via `GetAdaptersInfo` (Win2000 / Win7 SP0+).
fn local_ipv4_addresses() -> Vec<Ipv4Addr> {
    use windows_sys::Win32::NetworkManagement::IpHelper::{
        GetAdaptersInfo, IP_ADAPTER_INFO, IP_ADDR_STRING,
    };
    let mut out = Vec::new();
    unsafe {
        let mut size: u32 = 0;
        GetAdaptersInfo(std::ptr::null_mut(), &mut size);
        if size == 0 {
            return out;
        }
        let mut buf = vec![0u8; size as usize];
        let ptr = buf.as_mut_ptr() as *mut IP_ADAPTER_INFO;
        if GetAdaptersInfo(ptr, &mut size) != 0 {
            return out;
        }
        let mut cur = ptr;
        while !cur.is_null() {
            let info = &*cur;
            let mut addr_ptr: *const IP_ADDR_STRING = &info.IpAddressList;
            while !addr_ptr.is_null() {
                let addr = &*addr_ptr;
                let bytes = &addr.IpAddress.String;
                let len = bytes.iter().position(|&b| b == 0).unwrap_or(bytes.len());
                if let Ok(s) = std::str::from_utf8(&bytes[..len]) {
                    if let Ok(ip) = s.trim().parse::<Ipv4Addr>() {
                        if !ip.is_unspecified() && !ip.is_loopback() && !out.contains(&ip) {
                            out.push(ip);
                        }
                    }
                }
                addr_ptr = addr.Next;
            }
            cur = info.Next;
        }
    }
    out
}

/// Keeps all visible top-level windows of `target_pid` (ffplay) topmost and in the foreground.
fn keep_pid_topmost(target_pid: u32) {
    use windows_sys::Win32::Foundation::{BOOL, HWND, LPARAM};
    use windows_sys::Win32::UI::WindowsAndMessaging::{
        BringWindowToTop, EnumWindows, GetForegroundWindow, GetWindowThreadProcessId,
        IsWindowVisible, SetForegroundWindow, SetWindowPos, HWND_TOPMOST, SWP_NOACTIVATE,
        SWP_NOMOVE, SWP_NOSIZE, SWP_SHOWWINDOW,
    };

    struct Ctx {
        pid: u32,
        main: HWND,
    }

    unsafe extern "system" fn enum_cb(hwnd: HWND, lparam: LPARAM) -> BOOL {
        if IsWindowVisible(hwnd) == 0 {
            return 1;
        }
        let ctx = &mut *(lparam as *mut Ctx);
        let mut wpid: u32 = 0;
        GetWindowThreadProcessId(hwnd, &mut wpid);
        if wpid == ctx.pid {
            SetWindowPos(
                hwnd,
                HWND_TOPMOST,
                0,
                0,
                0,
                0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW,
            );
            if ctx.main == 0 {
                ctx.main = hwnd;
            }
        }
        1
    }

    let mut ctx = Ctx {
        pid: target_pid,
        main: 0,
    };
    unsafe {
        EnumWindows(Some(enum_cb), &mut ctx as *mut Ctx as LPARAM);
        if ctx.main != 0 && GetForegroundWindow() != ctx.main {
            BringWindowToTop(ctx.main);
            SetForegroundWindow(ctx.main);
        }
    }
}
