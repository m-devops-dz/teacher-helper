use std::io::{Read, Write};
use std::net::{Ipv4Addr, SocketAddr, SocketAddrV4, TcpStream};
use std::os::windows::process::CommandExt;
use std::process::{Child, Command, Stdio};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;

use crate::config::{exe_dir, log_error, log_info};
use crate::protocol::ViewStartPayload;

const CREATE_NO_WINDOW: u32 = 0x08000000;

struct Inner {
    ffmpeg: Option<Child>,
    tcp: Option<TcpStream>,
}

#[derive(Clone)]
pub struct ScreenSender {
    inner: Arc<Mutex<Inner>>,
}

impl ScreenSender {
    pub fn new() -> Self {
        Self {
            inner: Arc::new(Mutex::new(Inner {
                ffmpeg: None,
                tcp: None,
            })),
        }
    }

    pub fn is_sending(&self) -> bool {
        self.inner.lock().map(|g| g.ffmpeg.is_some()).unwrap_or(false)
    }

    pub fn start(&self, view: ViewStartPayload, teacher_ip: Ipv4Addr) -> Result<(), String> {
        self.stop();
        let exe = exe_dir().join("ffmpeg.exe");
        if !exe.exists() {
            return Err("ffmpeg.exe غير موجود".to_string());
        }

        let host = view.host.parse::<Ipv4Addr>().unwrap_or(teacher_ip);
        let addr = SocketAddr::V4(SocketAddrV4::new(host, view.port));
        let mut tcp = TcpStream::connect_timeout(&addr, Duration::from_secs(5))
            .map_err(|e| format!("TCP connect failed: {e}"))?;
        let _ = tcp.set_nodelay(true);
        let hello = format!("{}\n", view.token);
        tcp.write_all(hello.as_bytes())
            .map_err(|e| format!("Token write failed: {e}"))?;

        let (sw, sh) = primary_screen_size();
        let fps = view.fps.clamp(2, 30);
        let kbps = view.bitrate_kbps.clamp(200, 6000);
        let max_h = view.max_height.max(360);
        let vf = if sh <= max_h {
            "crop=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p".to_string()
        } else {
            format!("scale=-2:{}:flags=bicubic,format=yuv420p", (max_h / 2) * 2)
        };

        let mut cmd = Command::new(&exe);
        cmd.args([
            "-hide_banner", "-loglevel", "error",
            "-f", "gdigrab",
            "-framerate", &fps.to_string(),
            "-draw_mouse", "1",
            "-offset_x", "0", "-offset_y", "0",
            "-video_size", &format!("{sw}x{sh}"),
            "-i", "desktop",
            "-vf", &vf,
            "-c:v", "libx264",
            "-preset", "superfast",
            "-tune", "zerolatency",
            "-sc_threshold", "0",
            "-g", &(fps * 5).to_string(),
            "-intra-refresh", "1",
            "-force_key_frames", "expr:lt(t,2)*gte(t,n_forced)",
            "-crf", "21",
            "-maxrate", &format!("{kbps}k"),
            "-bufsize", &format!("{}k", kbps * 2),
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

        let mut child = cmd.spawn().map_err(|e| format!("ffmpeg spawn failed: {e}"))?;
        let mut stdout = child.stdout.take().ok_or("ffmpeg stdout missing")?;
        let tcp_clone = tcp.try_clone().map_err(|e| format!("tcp clone failed: {e}"))?;
        let child_id = child.id();

        {
            let mut g = self.inner.lock().unwrap();
            g.ffmpeg = Some(child);
            g.tcp = Some(tcp_clone);
        }

        log_info(&format!("Sending student screen to teacher ({sw}x{sh} @{fps}fps)"));
        let me = self.clone();
        thread::Builder::new()
            .name("screen-sender".into())
            .spawn(move || {
                let mut buf = [0u8; 64 * 1024];
                loop {
                    match stdout.read(&mut buf) {
                        Ok(0) => break,
                        Ok(n) => {
                            if tcp.write_all(&buf[..n]).is_err() {
                                break;
                            }
                        }
                        Err(e) => {
                            log_error(&format!("ScreenSender read ended: {e}"));
                            break;
                        }
                    }
                }
                // Only stop if this is still the active ffmpeg instance
                let is_mine = me
                    .inner
                    .lock()
                    .map(|g| g.ffmpeg.as_ref().map(|c| c.id()) == Some(child_id))
                    .unwrap_or(false);
                if is_mine {
                    me.stop();
                }
            })
            .ok();

        Ok(())
    }

    pub fn stop(&self) {
        let (ffmpeg, tcp) = {
            let mut g = self.inner.lock().unwrap();
            (g.ffmpeg.take(), g.tcp.take())
        };
        if let Some(mut c) = ffmpeg {
            let _ = c.kill();
            let _ = c.wait();
            log_info("ScreenSender stopped");
        }
        if let Some(s) = tcp {
            let _ = s.shutdown(std::net::Shutdown::Both);
        }
    }
}

pub fn primary_screen_size() -> (i32, i32) {
    use windows_sys::Win32::UI::WindowsAndMessaging::{GetSystemMetrics, SM_CXSCREEN, SM_CYSCREEN};
    unsafe { (GetSystemMetrics(SM_CXSCREEN), GetSystemMetrics(SM_CYSCREEN)) }
}
