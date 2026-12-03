use std::io::{BufRead, BufReader, Read, Write};
use std::net::{Ipv4Addr, SocketAddrV4, TcpListener, TcpStream};
use std::os::windows::process::CommandExt;
use std::process::{Command, Stdio};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;

use crate::config::{exe_dir, log_error, log_info};
use crate::crypto;
use crate::protocol::Ports;

const CREATE_NO_WINDOW: u32 = 0x08000000;

struct ActiveWatch {
    student_id: String,
    pc_name: String,
    token: String,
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

    pub fn prepare<F>(&self, student_id: String, pc_name: String, on_closed: F) -> Result<String, String>
    where
        F: Fn(String) + Send + Sync + 'static,
    {
        let ffplay = exe_dir().join("ffplay.exe");
        if !ffplay.exists() {
            return Err("ffplay.exe غير موجود بجانب برنامج الأستاذ".to_string());
        }
        let token = crypto::new_nonce();
        *self.active.lock().unwrap() = Some(ActiveWatch {
            student_id,
            pc_name,
            token: token.clone(),
            on_closed: Arc::new(on_closed),
        });
        Ok(token)
    }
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
            Some(a) if crypto::same_text(Some(tok), Some(&a.token)) => {
                Some((a.student_id.clone(), a.pc_name.clone(), a.on_closed.clone()))
            }
            _ => None,
        }
    };
    let Some((student_id, pc_name, on_closed)) = session else {
        return;
    };

    let ffplay = exe_dir().join("ffplay.exe");
    let mut cmd = Command::new(ffplay);
    cmd.args([
        "-hide_banner", "-loglevel", "error",
        "-flags", "low_delay", "-framedrop", "-sync", "ext",
        "-probesize", "32", "-analyzeduration", "0",
        "-an",
        "-window_title", &format!("{pc_name} — مراقبة"),
        "-f", "mpegts", "-i", "pipe:0",
    ]);
    cmd.stdin(Stdio::piped())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .creation_flags(CREATE_NO_WINDOW);

    let Ok(mut child) = cmd.spawn() else {
        on_closed(student_id);
        return;
    };
    let Some(mut stdin) = child.stdin.take() else {
        let _ = child.kill();
        on_closed(student_id);
        return;
    };

    let mut stream = reader.into_inner();
    let _ = stream.set_read_timeout(Some(Duration::from_secs(15)));
    let mut buf = [0u8; 64 * 1024];
    loop {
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
    let _ = child.kill();
    let _ = child.wait();
    on_closed(student_id);
}
