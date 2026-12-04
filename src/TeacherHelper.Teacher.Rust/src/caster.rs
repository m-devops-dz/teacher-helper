use std::io::{BufRead, BufReader, Read, Write};
use std::net::{Ipv4Addr, SocketAddrV4, TcpListener, TcpStream, UdpSocket};
use std::os::windows::process::CommandExt;
use std::process::{Child, Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;

use crate::beacon::local_ipv4_adapters;
use crate::config::{exe_dir, log_error, log_info};
use crate::crypto;
use crate::protocol::{Defaults, Ports};

const CREATE_NO_WINDOW: u32 = 0x08000000;
const CHUNK_SIZE: usize = 7 * 188;

struct Inner {
    running: bool,
    token: String,
    ffmpeg: Option<Child>,
    clients: Vec<TcpStream>,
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

    pub fn start(
        &self,
        fps: i32,
        max_height: i32,
        bitrate_kbps: i32,
    ) -> Result<(String, i32, i32), String> {
        self.stop();
        let ffmpeg_exe = exe_dir().join("ffmpeg.exe");
        if !ffmpeg_exe.exists() {
            return Err("ffmpeg.exe غير موجود بجانب برنامج الأستاذ".to_string());
        }

        self.ensure_relay_listener();

        let fps = fps.clamp(5, 30);
        let max_height = max_height.clamp(480, 1080);
        let bitrate_kbps = bitrate_kbps.clamp(500, 8000);
        let gop = (fps * 2).to_string();
        let fps_s = fps.to_string();
        let maxrate = format!("{bitrate_kbps}k");
        let bufsize = format!("{}k", bitrate_kbps * 2);

        let (sw, sh) = primary_screen_size();
        let token = crypto::new_nonce();
        let stop = Arc::new(AtomicBool::new(false));

        let vf = if sh <= max_height {
            "crop=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p".to_string()
        } else {
            format!("scale=-2:{max_height}:flags=bicubic,format=yuv420p")
        };

        let mut cmd = Command::new(&ffmpeg_exe);
        cmd.args([
            "-hide_banner", "-loglevel", "error",
            "-f", "gdigrab",
            "-framerate", &fps_s,
            "-draw_mouse", "1",
            "-offset_x", "0", "-offset_y", "0",
            "-video_size", &format!("{sw}x{sh}"),
            "-i", "desktop",
            "-vf", &vf,
            "-c:v", "libx264",
            "-preset", "ultrafast",
            "-tune", "zerolatency",
            "-sc_threshold", "0",
            "-g", &gop,
            "-crf", "23",
            "-maxrate", &maxrate,
            "-bufsize", &bufsize,
            "-an",
            "-f", "mpegts",
            "-muxdelay", "0",
            "-muxpreload", "0",
            "-flush_packets", "1",
            "pipe:1",
        ]);
        cmd.stdout(Stdio::piped())
            .stderr(Stdio::null())
            .creation_flags(CREATE_NO_WINDOW);

        let mut child = cmd.spawn().map_err(|e| format!("فشل تشغيل ffmpeg: {e}"))?;
        let mut stdout = child.stdout.take().ok_or("ffmpeg stdout missing")?;

        {
            let mut g = self.inner.lock().unwrap();
            g.running = true;
            g.token = token.clone();
            g.ffmpeg = Some(child);
            g.stop_flag = Some(stop.clone());
        }

        log_info(&format!(
            "ScreenCaster started ({sw}x{sh} @{fps}fps maxH={max_height} {bitrate_kbps}kbps)"
        ));

        // Open one multicast sender UDP socket per active IPv4 adapter
        let group: Ipv4Addr = Defaults::MULTICAST_GROUP.parse().unwrap();
        let group_addr = SocketAddrV4::new(group, Ports::MULTICAST);
        let mut mcast_sockets: Vec<UdpSocket> = Vec::new();
        for (ip, _) in local_ipv4_adapters() {
            if let Ok(sock) = UdpSocket::bind(SocketAddrV4::new(ip, 0)) {
                let _ = sock.set_multicast_ttl_v4(2);
                mcast_sockets.push(sock);
            }
        }
        if mcast_sockets.is_empty() {
            if let Ok(sock) = UdpSocket::bind(SocketAddrV4::new(Ipv4Addr::UNSPECIFIED, 0)) {
                let _ = sock.set_multicast_ttl_v4(2);
                mcast_sockets.push(sock);
            }
        }

        let me = self.clone();
        thread::Builder::new()
            .name("screen-caster".into())
            .spawn(move || {
                let mut buf = [0u8; CHUNK_SIZE];
                let mut filled = 0usize;
                while !stop.load(Ordering::Relaxed) {
                    match stdout.read(&mut buf[filled..]) {
                        Ok(0) => break,
                        Ok(n) => {
                            filled += n;
                            if filled == CHUNK_SIZE {
                                for s in &mcast_sockets {
                                    let _ = s.send_to(&buf, group_addr);
                                }
                                me.broadcast_relay(&buf);
                                filled = 0;
                            }
                        }
                        Err(_) => break,
                    }
                }
                log_info("ScreenCaster pump stopped");
            })
            .ok();

        Ok((token, sw, sh))
    }

    pub fn stop(&self) {
        let mut g = self.inner.lock().unwrap();
        g.running = false;
        g.token.clear();
        if let Some(flag) = g.stop_flag.take() {
            flag.store(true, Ordering::Relaxed);
        }
        if let Some(mut child) = g.ffmpeg.take() {
            let _ = child.kill();
            let _ = child.wait();
        }
        for c in g.clients.drain(..) {
            let _ = c.shutdown(std::net::Shutdown::Both);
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
                    return;
                };
                for stream in listener.incoming().flatten() {
                    let me_c = me.clone();
                    thread::spawn(move || {
                        let _ = stream.set_nodelay(true);
                        let _ = stream.set_read_timeout(Some(Duration::from_secs(5)));
                        let _ = stream.set_write_timeout(Some(Duration::from_secs(3)));
                        let mut br = BufReader::new(stream);
                        let mut line = String::new();
                        if br.read_line(&mut line).is_ok() {
                            let tok = line.trim();
                            let stream = br.into_inner();
                            let mut g = me_c.inner.lock().unwrap();
                            if g.running && !g.token.is_empty() && crypto::same_text(Some(tok), Some(&g.token)) {
                                g.clients.push(stream);
                            }
                        }
                    });
                }
            })
            .ok();
    }

    fn broadcast_relay(&self, data: &[u8]) {
        let mut g = self.inner.lock().unwrap();
        g.clients.retain_mut(|c| c.write_all(data).is_ok());
    }
}

pub fn primary_screen_size() -> (i32, i32) {
    use windows_sys::Win32::UI::WindowsAndMessaging::{GetSystemMetrics, SM_CXSCREEN, SM_CYSCREEN};
    unsafe {
        let w = GetSystemMetrics(SM_CXSCREEN).max(640);
        let h = GetSystemMetrics(SM_CYSCREEN).max(480);
        (w, h)
    }
}
