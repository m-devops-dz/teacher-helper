use std::io::{Read, Write};
use std::net::{Ipv4Addr, SocketAddr, SocketAddrV4, TcpStream};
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

/// One share: its player and its threads only ever touch their own session, never the next one.
struct Session {
    token: String,
    separate_cursor: bool,
    stop: AtomicBool,
    player: Mutex<Option<Child>>,
    /// Apart from `player`: a write blocks while ffplay is stuck, and `stop` must still be able to kill it.
    video_in: Mutex<Option<ChildStdin>>,
}

impl Session {
    fn new(token: String, separate_cursor: bool) -> Self {
        Self {
            token,
            separate_cursor,
            stop: AtomicBool::new(false),
            player: Mutex::new(None),
            video_in: Mutex::new(None),
        }
    }

    fn stopped(&self) -> bool {
        self.stop.load(Ordering::SeqCst)
    }

    /// Starts the player, or replaces it; never once the session is stopped.
    fn launch(&self, mut cmd: Command) -> std::io::Result<()> {
        let mut player = self.player.lock().unwrap();
        // stop() sets the flag before it takes this lock: a player started here is always seen (and killed) by it.
        if self.stopped() {
            return Ok(());
        }
        if let Some(mut old) = player.take() {
            let _ = old.kill();
            let _ = old.wait();
        }
        let mut child = cmd.spawn()?;
        let stdin = child.stdin.take();
        *player = Some(child);
        drop(player);
        *self.video_in.lock().unwrap() = stdin;
        Ok(())
    }

    fn write_video(&self, data: &[u8]) {
        let mut video_in = self.video_in.lock().unwrap();
        if let Some(stdin) = video_in.as_mut() {
            if stdin.write_all(data).is_err() {
                *video_in = None;
            }
        }
    }

    fn stop(&self) {
        self.stop.store(true, Ordering::SeqCst);
        // Killing the player also ends a write that was waiting for it.
        if let Some(mut c) = self.player.lock().unwrap().take() {
            let _ = c.kill();
            let _ = c.wait();
        }
        *self.video_in.lock().unwrap() = None;
    }
}

struct Inner {
    session: Option<Arc<Session>>,
    transport: Option<String>,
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
                session: None,
                transport: None,
            })),
            on_state_change: Arc::new(on_state_change),
        }
    }

    pub fn is_viewing(&self) -> bool {
        self.inner.lock().map(|g| g.session.is_some()).unwrap_or(false)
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

    pub fn start(&self, share: SharePayload, teacher_ip: Ipv4Addr) -> Result<(), String> {
        // The teacher sends the share again after a Wi-Fi drop: the same one goes on, its player stays.
        let current = self.inner.lock().unwrap().session.clone();
        if current.map_or(false, |s| {
            !share.token.is_empty() && s.token == share.token && s.separate_cursor == share.separate_cursor
        }) {
            return Ok(());
        }

        self.stop();
        let Some(exe) = self.ffplay_path() else {
            log_error("ffplay.exe not found next to TeacherHelper.Student.exe");
            return Err("ffplay.exe غير موجود".to_string());
        };

        kill_by_name("ffplay");
        let session = Arc::new(Session::new(share.token.clone(), share.separate_cursor));
        self.inner.lock().unwrap().session = Some(session.clone());
        self.launch_ffplay(&session, &exe);

        let me = self.clone();
        let rx = session.clone();
        thread::Builder::new()
            .name("share-rx".into())
            .spawn(move || me.receive(&rx, &share, teacher_ip))
            .ok();

        // Watchdog thread: keep ffplay topmost & restart if student killed it
        let me = self.clone();
        thread::Builder::new()
            .name("share-wd".into())
            .spawn(move || {
                while !session.stopped() {
                    thread::sleep(Duration::from_millis(500));
                    let running = session
                        .player
                        .lock()
                        .unwrap()
                        .as_mut()
                        .and_then(|c| matches!(c.try_wait(), Ok(None)).then(|| c.id()));
                    if session.stopped() {
                        break;
                    }
                    if let Some(pid) = running {
                        keep_pid_topmost(pid);
                        if session.separate_cursor {
                            post_ui(UiCommand::RaiseShareCursor);
                        }
                    } else {
                        log_info("ffplay exited while sharing; relaunching");
                        me.launch_ffplay(&session, &exe);
                    }
                }
            })
            .ok();

        (self.on_state_change)(true, self.transport());
        Ok(())
    }

    pub fn stop(&self) {
        let session = {
            let mut g = self.inner.lock().unwrap();
            g.transport = None;
            g.session.take()
        };
        if let Some(s) = session {
            s.stop();
            (self.on_state_change)(false, None);
        }
    }

    fn launch_ffplay(&self, session: &Session, exe: &PathBuf) {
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

        match session.launch(cmd) {
            Ok(()) => log_info("ffplay started"),
            Err(e) => log_error(&format!("Failed to start ffplay: {e}")),
        }
    }

    /// The video of this session has started to arrive.
    fn set_receiving(&self, session: &Arc<Session>) {
        let next = Some(Transport::UNICAST.to_string());
        {
            let mut g = self.inner.lock().unwrap();
            let is_current = g.session.as_ref().map_or(false, |s| Arc::ptr_eq(s, session));
            if !is_current || g.transport == next {
                return;
            }
            g.transport = next.clone();
        }
        (self.on_state_change)(true, next);
    }

    /// The video comes over TCP from the teacher's relay; connects again for as long as the share lasts.
    fn receive(&self, session: &Arc<Session>, share: &SharePayload, teacher_ip: Ipv4Addr) {
        let mut buf = [0u8; 64 * 1024];
        while !session.stopped() {
            let addr = SocketAddr::V4(SocketAddrV4::new(teacher_ip, share.relay_port));
            if let Ok(mut tcp) = TcpStream::connect_timeout(&addr, Duration::from_secs(5)) {
                let _ = tcp.set_nodelay(true);
                let _ = tcp.set_read_timeout(Some(Duration::from_secs(10)));
                let hello = format!("{}\n", share.token);
                if tcp.write_all(hello.as_bytes()).is_ok() {
                    log_info("Receiving teacher screen by TCP");
                    while !session.stopped() {
                        match tcp.read(&mut buf) {
                            Ok(0) | Err(_) => break,
                            Ok(n) => {
                                self.set_receiving(session);
                                session.write_video(&buf[..n]);
                            }
                        }
                    }
                }
            }
            if !session.stopped() {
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

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;

    /// A "player" that runs for a while and never reads its input, like a stuck ffplay.
    fn stuck_player() -> Command {
        let mut cmd = Command::new("ping.exe");
        cmd.args(["-n", "30", "127.0.0.1"])
            .stdin(Stdio::piped())
            .stdout(Stdio::null())
            .creation_flags(CREATE_NO_WINDOW);
        cmd
    }

    #[test]
    fn stop_works_while_the_player_is_stuck() {
        let session = Arc::new(Session::new("t".into(), false));
        session.launch(stuck_player()).unwrap();
        let writer = session.clone();
        let t = thread::spawn(move || writer.write_video(&vec![0u8; 8 * 1024 * 1024]));
        thread::sleep(Duration::from_millis(500));
        assert!(!t.is_finished(), "the write was expected to block");

        let started = Instant::now();
        session.stop();
        assert!(started.elapsed() < Duration::from_secs(2));
        t.join().unwrap();
    }

    #[test]
    fn no_player_starts_after_stop() {
        let session = Session::new("t".into(), false);
        session.stop();
        session.launch(stuck_player()).unwrap();
        assert!(session.player.lock().unwrap().is_none());
    }
}
