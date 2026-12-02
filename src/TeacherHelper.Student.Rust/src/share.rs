use std::io::{Read, Write};
use std::net::{Ipv4Addr, SocketAddr, SocketAddrV4, TcpStream, UdpSocket};
use std::os::windows::process::CommandExt;
use std::path::PathBuf;
use std::process::{Child, ChildStdin, Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;

use crate::config::{exe_dir, log_error, log_info, StudentConfig};
use crate::protocol::{SharePayload, Transport};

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
    on_state_change: Arc<dyn Fn() + Send + Sync>,
}

impl ScreenShare {
    pub fn new<F: Fn() + Send + Sync + 'static>(config: StudentConfig, on_state_change: F) -> Self {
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
        {
            let mut g = self.inner.lock().unwrap();
            g.active = true;
            g.stop_flag = Some(stop.clone());
        }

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

        // Watchdog thread: restart ffplay if student killed it
        let me_wd = self.clone();
        let stop_wd = stop.clone();
        thread::Builder::new()
            .name("share-wd".into())
            .spawn(move || {
                while !stop_wd.load(Ordering::Relaxed) {
                    thread::sleep(Duration::from_secs(1));
                    if stop_wd.load(Ordering::Relaxed) {
                        break;
                    }
                    let exited = {
                        let mut g = me_wd.inner.lock().unwrap();
                        if !g.active {
                            break;
                        }
                        match g.ffplay.as_mut() {
                            Some(c) => matches!(c.try_wait(), Ok(Some(_))),
                            None => true,
                        }
                    };
                    if exited {
                        log_info("ffplay exited while sharing; relaunching");
                        me_wd.launch_ffplay(&exe);
                    }
                }
            })
            .ok();

        (self.on_state_change)();
        true
    }

    pub fn stop(&self) {
        let mut g = self.inner.lock().unwrap();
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
        drop(g);
        (self.on_state_change)();
    }

    fn launch_ffplay(&self, exe: &PathBuf) {
        let mut cmd = Command::new(exe);
        cmd.args([
            "-hide_banner", "-loglevel", "error",
            "-flags", "low_delay", "-framedrop", "-sync", "ext",
            "-probesize", "32", "-analyzeduration", "0",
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
                g.transport = next;
                true
            } else {
                false
            }
        };
        if changed {
            (self.on_state_change)();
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
        if sock.join_multicast_v4(&group, &Ipv4Addr::UNSPECIFIED).is_err() {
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
