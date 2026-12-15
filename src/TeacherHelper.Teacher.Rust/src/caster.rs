use std::collections::VecDeque;
use std::io::{BufRead, BufReader, Read, Write};
use std::net::{Ipv4Addr, SocketAddrV4, TcpListener, TcpStream};
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::{Child, ChildStdout, Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::thread;
use std::time::{Duration, Instant};

use crate::config::{exe_dir, log_error, log_info};
use crate::crypto;
use crate::protocol::Ports;

const CREATE_NO_WINDOW: u32 = 0x08000000;
const CHUNK_SIZE: usize = 7 * 188;
/// FFmpeg failures in a row (each within `STABLE_AFTER` of its start) before the share is given up.
const MAX_FAILURES: u32 = 5;
const STABLE_AFTER: Duration = Duration::from_secs(30);

/// One student fed over TCP, with its own queue and thread, so a slow PC never slows down the others.
/// The queue holds ~0.4 s of video; when a PC falls further behind it is emptied (the picture heals at the next key frame).
struct RelayClient {
    queue: Mutex<VecDeque<Arc<[u8]>>>,
    ready: Condvar,
    closed: AtomicBool,
    stream: TcpStream,
}

impl RelayClient {
    fn start(stream: TcpStream) -> std::io::Result<Arc<Self>> {
        // A PC stuck for this long is dropped; it connects again by itself.
        stream.set_write_timeout(Some(Duration::from_secs(10)))?;
        let mut out = stream.try_clone()?;
        let client = Arc::new(Self {
            queue: Mutex::new(VecDeque::new()),
            ready: Condvar::new(),
            closed: AtomicBool::new(false),
            stream,
        });
        let me = client.clone();
        thread::Builder::new().name("relay-client".into()).spawn(move || {
            while let Some(chunk) = me.next() {
                if out.write_all(&chunk).is_err() {
                    break;
                }
            }
            me.close();
        })?;
        Ok(client)
    }

    fn next(&self) -> Option<Arc<[u8]>> {
        let mut q = self.queue.lock().unwrap();
        loop {
            if self.closed.load(Ordering::SeqCst) {
                return None;
            }
            if let Some(chunk) = q.pop_front() {
                return Some(chunk);
            }
            q = self.ready.wait(q).unwrap();
        }
    }

    /// Never waits for the network.
    fn enqueue(&self, chunk: &Arc<[u8]>, max_queued: usize) {
        let mut q = self.queue.lock().unwrap();
        if q.len() >= max_queued {
            q.clear();
        }
        q.push_back(chunk.clone());
        drop(q);
        self.ready.notify_one();
    }

    fn close(&self) {
        {
            let _q = self.queue.lock().unwrap();
            self.closed.store(true, Ordering::SeqCst);
        }
        self.ready.notify_all();
        let _ = self.stream.shutdown(std::net::Shutdown::Both);
    }
}

fn queue_chunks_for(bitrate_kbps: i32) -> usize {
    ((bitrate_kbps as usize * 1000 / 8) * 2 / 5 / CHUNK_SIZE).max(24)
}

#[derive(Clone, Copy)]
struct Quality {
    fps: i32,
    max_height: i32,
    bitrate_kbps: i32,
}

struct Inner {
    running: bool,
    token: String,
    ffmpeg: Option<Child>,
    clients: Vec<Arc<RelayClient>>,
    stop_flag: Option<Arc<AtomicBool>>,
}

#[derive(Clone)]
pub struct ScreenCaster {
    inner: Arc<Mutex<Inner>>,
    listener_started: Arc<AtomicBool>,
}

impl ScreenCaster {
    pub fn new() -> Self {
        Self {
            inner: Arc::new(Mutex::new(Inner {
                running: false,
                token: String::new(),
                ffmpeg: None,
                clients: Vec::new(),
                stop_flag: None,
            })),
            listener_started: Arc::new(AtomicBool::new(false)),
        }
    }

    pub fn is_running(&self) -> bool {
        self.inner.lock().map(|g| g.running).unwrap_or(false)
    }

    /// Starts capturing. If FFmpeg dies it is restarted (the students stay connected and resume by themselves);
    /// `on_failed` is called once, with the share already stopped, when it keeps dying.
    pub fn start<F>(
        &self,
        fps: i32,
        max_height: i32,
        bitrate_kbps: i32,
        on_failed: F,
    ) -> Result<(String, i32, i32), String>
    where
        F: FnOnce() + Send + 'static,
    {
        self.stop();
        let exe = exe_dir().join("ffmpeg.exe");
        if !exe.exists() {
            return Err("ffmpeg.exe غير موجود بجانب برنامج الأستاذ".to_string());
        }
        self.ensure_relay_listener();

        let quality = Quality {
            fps: fps.clamp(5, 30),
            max_height: max_height.clamp(480, 1080),
            bitrate_kbps: bitrate_kbps.clamp(500, 8000),
        };
        let (sw, sh) = primary_screen_size();
        let token = crypto::new_nonce();
        let stop = Arc::new(AtomicBool::new(false));
        let (child, stdout) = spawn_ffmpeg(&exe, quality)?;
        {
            let mut g = self.inner.lock().unwrap();
            g.running = true;
            g.token = token.clone();
            g.ffmpeg = Some(child);
            g.stop_flag = Some(stop.clone());
        }

        let me = self.clone();
        let spawned = thread::Builder::new()
            .name("screen-caster".into())
            .spawn(move || {
                if !me.run(&exe, quality, stdout, &stop) {
                    on_failed();
                }
            });
        if let Err(e) = spawned {
            self.stop();
            return Err(format!("فشل تشغيل ffmpeg: {e}"));
        }
        Ok((token, sw, sh))
    }

    /// Pumps the video until the share is stopped (true) or FFmpeg cannot be kept alive (false).
    fn run(&self, exe: &PathBuf, quality: Quality, stdout: ChildStdout, stop: &Arc<AtomicBool>) -> bool {
        let max_queued = queue_chunks_for(quality.bitrate_kbps);
        let mut stdout = Some(stdout);
        let mut failures = 0u32;
        loop {
            let started = Instant::now();
            if let Some(out) = stdout.take() {
                self.pump(out, stop, max_queued);
            }
            if stop.load(Ordering::SeqCst) {
                return true;
            }
            if started.elapsed() >= STABLE_AFTER {
                failures = 0;
            }
            failures += 1;
            log_error(&format!("ffmpeg stopped while sharing (failure {failures}/{MAX_FAILURES})"));

            if failures < MAX_FAILURES {
                thread::sleep(Duration::from_secs(1));
            }
            let mut g = self.inner.lock().unwrap();
            // stop() sets the flag under this lock: nothing can be started after it.
            if stop.load(Ordering::SeqCst) {
                return true;
            }
            if let Some(mut old) = g.ffmpeg.take() {
                let _ = old.kill();
                let _ = old.wait();
            }
            if failures >= MAX_FAILURES {
                Self::stop_locked(&mut g);
                return false;
            }
            match spawn_ffmpeg(exe, quality) {
                Ok((child, out)) => {
                    g.ffmpeg = Some(child);
                    stdout = Some(out);
                }
                Err(e) => log_error(&e),
            }
        }
    }

    fn pump(&self, mut stdout: ChildStdout, stop: &AtomicBool, max_queued: usize) {
        let mut buf = [0u8; CHUNK_SIZE];
        while !stop.load(Ordering::SeqCst) {
            if stdout.read_exact(&mut buf).is_err() {
                break;
            }
            self.broadcast(&buf, max_queued);
        }
    }

    pub fn stop(&self) {
        Self::stop_locked(&mut self.inner.lock().unwrap());
    }

    fn stop_locked(g: &mut Inner) {
        g.running = false;
        g.token.clear();
        if let Some(flag) = g.stop_flag.take() {
            flag.store(true, Ordering::SeqCst);
        }
        if let Some(mut child) = g.ffmpeg.take() {
            let _ = child.kill();
            let _ = child.wait();
        }
        for c in g.clients.drain(..) {
            c.close();
        }
    }

    fn ensure_relay_listener(&self) {
        if self.listener_started.swap(true, Ordering::SeqCst) {
            return;
        }
        let me = self.clone();
        thread::Builder::new()
            .name("share-relay".into())
            .spawn(move || {
                let addr = SocketAddrV4::new(Ipv4Addr::UNSPECIFIED, Ports::RELAY);
                let Ok(listener) = TcpListener::bind(addr) else {
                    log_error(&format!("Relay TCP bind {} failed", Ports::RELAY));
                    me.listener_started.store(false, Ordering::SeqCst); // tried again at the next share
                    return;
                };
                for stream in listener.incoming().flatten() {
                    let me_c = me.clone();
                    thread::spawn(move || me_c.admit(stream));
                }
            })
            .ok();
    }

    fn admit(&self, stream: TcpStream) {
        let _ = stream.set_nodelay(true);
        let _ = stream.set_read_timeout(Some(Duration::from_secs(5)));
        let mut line = String::new();
        let mut reader = BufReader::new(stream).take(200);
        if reader.read_line(&mut line).is_err() {
            return;
        }
        let stream = reader.into_inner().into_inner();
        let mut g = self.inner.lock().unwrap();
        if g.running && !g.token.is_empty() && crypto::same_text(Some(line.trim()), Some(&g.token)) {
            if let Ok(client) = RelayClient::start(stream) {
                g.clients.push(client);
            }
        }
    }

    fn broadcast(&self, data: &[u8], max_queued: usize) {
        let chunk: Arc<[u8]> = Arc::from(data);
        let mut g = self.inner.lock().unwrap();
        g.clients.retain(|c| !c.closed.load(Ordering::SeqCst));
        for c in &g.clients {
            c.enqueue(&chunk, max_queued);
        }
    }
}

/// The screen size is read each time: a resolution change is one reason for FFmpeg to stop.
fn spawn_ffmpeg(exe: &Path, q: Quality) -> Result<(Child, ChildStdout), String> {
    let Quality { fps, max_height, bitrate_kbps } = q;
    let (sw, sh) = primary_screen_size();
    let vf = if sh <= max_height {
        "crop=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p".to_string()
    } else {
        format!("scale=-2:{max_height}:flags=bicubic,format=yuv420p")
    };
    let mut child = Command::new(exe)
        .args([
            "-hide_banner", "-loglevel", "error",
            "-f", "gdigrab",
            "-framerate", &fps.to_string(),
            "-draw_mouse", "1",
            "-offset_x", "0", "-offset_y", "0",
            "-video_size", &format!("{sw}x{sh}"),
            "-i", "desktop",
            "-vf", &vf,
            "-c:v", "libx264",
            "-preset", "ultrafast",
            "-tune", "zerolatency",
            "-sc_threshold", "0",
            "-g", &(fps * 2).to_string(),
            "-crf", "23",
            "-maxrate", &format!("{bitrate_kbps}k"),
            "-bufsize", &format!("{}k", bitrate_kbps * 2),
            "-an",
            "-f", "mpegts",
            "-muxdelay", "0",
            "-muxpreload", "0",
            "-flush_packets", "1",
            "pipe:1",
        ])
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .creation_flags(CREATE_NO_WINDOW)
        .spawn()
        .map_err(|e| format!("فشل تشغيل ffmpeg: {e}"))?;
    let stdout = child.stdout.take().ok_or("ffmpeg stdout missing")?;
    log_info(&format!(
        "ScreenCaster started ({sw}x{sh} @{fps}fps maxH={max_height} {bitrate_kbps}kbps)"
    ));
    Ok((child, stdout))
}

pub fn primary_screen_size() -> (i32, i32) {
    use windows_sys::Win32::UI::WindowsAndMessaging::{GetSystemMetrics, SM_CXSCREEN, SM_CYSCREEN};
    unsafe {
        let w = GetSystemMetrics(SM_CXSCREEN).max(640);
        let h = GetSystemMetrics(SM_CYSCREEN).max(480);
        (w, h)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn join(caster: &ScreenCaster, listener: &TcpListener) -> TcpStream {
        let mut student = TcpStream::connect(listener.local_addr().unwrap()).unwrap();
        student.write_all(b"tok\n").unwrap();
        caster.admit(listener.accept().unwrap().0);
        student
    }

    #[test]
    fn a_stuck_pc_does_not_delay_the_others() {
        let caster = ScreenCaster::new();
        {
            let mut g = caster.inner.lock().unwrap();
            g.running = true;
            g.token = "tok".into();
        }
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let _stuck = join(&caster, &listener); // never reads
        let mut good = join(&caster, &listener);
        assert_eq!(caster.inner.lock().unwrap().clients.len(), 2);

        let reader = thread::spawn(move || {
            let mut buf = vec![0u8; 64 * 1024];
            let mut total = 0usize;
            while let Ok(n) = good.read(&mut buf) {
                if n == 0 {
                    break;
                }
                total += n;
            }
            total
        });

        // Far more than the socket buffers of the stuck PC can take.
        let chunk = [0u8; CHUNK_SIZE];
        let count = 20_000usize;
        let mut slowest = Duration::ZERO;
        for i in 0..count {
            let t = Instant::now();
            caster.broadcast(&chunk, 4000);
            slowest = slowest.max(t.elapsed());
            if i % 100 == 0 {
                thread::sleep(Duration::from_millis(2));
            }
        }
        thread::sleep(Duration::from_millis(500));
        let t = Instant::now();
        caster.stop();
        assert!(t.elapsed() < Duration::from_secs(1), "stop waited for the stuck PC");
        assert!(slowest < Duration::from_secs(1), "a broadcast waited {slowest:?}");
        let total = reader.join().unwrap();
        assert!(total > count * CHUNK_SIZE / 2, "the good PC got only {total} bytes");
    }

    #[test]
    fn a_wrong_token_is_refused() {
        let caster = ScreenCaster::new();
        {
            let mut g = caster.inner.lock().unwrap();
            g.running = true;
            g.token = "other".into();
        }
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let _s = join(&caster, &listener);
        assert!(caster.inner.lock().unwrap().clients.is_empty());
    }
}
