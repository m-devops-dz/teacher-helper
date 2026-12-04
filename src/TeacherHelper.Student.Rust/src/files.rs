use std::collections::{HashMap, HashSet};
use std::fs::{self, File, OpenOptions};
use std::io::{self, Read, Write};
use std::net::{Ipv4Addr, SocketAddr, SocketAddrV4, TcpStream};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::{Duration, Instant};

use crate::channel::ChannelSender;
use crate::config::{log_error, log_info, APP_NAME};
use crate::crypto;
use crate::protocol::{
    FileOfferPayload, FileProgressPayload, MsgType, OfferedFile, Ports, StudentFileAckPayload,
    StudentFileDonePayload, StudentFileSendPayload,
};
use crate::ui::{post_ui, show_error_box, UiCommand};

const MAX_ATTEMPTS: usize = 20;

#[derive(Clone)]
pub struct FileReceiver {
    running: Arc<Mutex<HashSet<String>>>,
    done: Arc<Mutex<HashSet<String>>>,
}

impl FileReceiver {
    pub fn new() -> Self {
        Self {
            running: Arc::new(Mutex::new(HashSet::new())),
            done: Arc::new(Mutex::new(HashSet::new())),
        }
    }

    pub fn receive<F>(&self, offer: FileOfferPayload, teacher_ip: Ipv4Addr, report: F)
    where
        F: Fn(FileProgressPayload) + Send + 'static,
    {
        {
            if self.done.lock().unwrap().contains(&offer.id) {
                report(FileProgressPayload {
                    id: offer.id,
                    percent: 100,
                    done: true,
                    error: None,
                    existed: 0,
                });
                return;
            }
            let mut run = self.running.lock().unwrap();
            if !run.insert(offer.id.clone()) {
                return;
            }
        }

        let host = offer.host.parse::<Ipv4Addr>().unwrap_or(teacher_ip);
        let running = self.running.clone();
        let done = self.done.clone();

        thread::Builder::new()
            .name("file-rx".into())
            .spawn(move || {
                let mut existed = 0i32;
                let res = download_offer(&offer, host, &mut existed, &report);
                let err = res.err().map(|e| {
                    log_error(&format!("File transfer {} failed: {e}", offer.id));
                    e.to_string()
                });
                running.lock().unwrap().remove(&offer.id);
                if err.is_none() {
                    done.lock().unwrap().insert(offer.id.clone());
                }
                report(FileProgressPayload {
                    id: offer.id,
                    percent: if err.is_none() { 100 } else { 0 },
                    done: err.is_none(),
                    error: err,
                    existed,
                });
            })
            .ok();
    }
}

fn download_offer<F>(
    offer: &FileOfferPayload,
    host: Ipv4Addr,
    existed: &mut i32,
    report: &F,
) -> io::Result<()>
where
    F: Fn(FileProgressPayload),
{
    let dir = resolve_destination(&offer.destination);
    fs::create_dir_all(&dir)?;

    let total: i64 = offer.files.iter().map(|f| f.size).sum::<i64>().max(1);
    let mut before: i64 = 0;
    let mut last_report = Instant::now() - Duration::from_secs(5);
    let user = safe_name(&std::env::var("USERNAME").unwrap_or_else(|_| "user".into()));
    let short_id: String = offer.id.chars().take(8).collect();

    for (i, file) in offer.files.iter().enumerate() {
        let name = safe_name(&file.name);
        let mut target = dir.join(&name);

        if let Some(ref expected) = file.sha256 {
            if same_content(&target, file, expected) {
                log_info(&format!("{} already exists with matching SHA-256", target.display()));
                *existed += 1;
                before += file.size;
                continue;
            }
        }

        let part = dir.join(format!(".{name}.{short_id}.{user}.part"));
        let done_before = before;
        for pass in 1..=2 {
            download_one(offer, i, file.size, host, &part, |received| {
                if last_report.elapsed() >= Duration::from_secs(1) {
                    last_report = Instant::now();
                    let pct = (((done_before + received) * 100) / total).min(100) as i32;
                    report(FileProgressPayload {
                        id: offer.id.clone(),
                        percent: pct,
                        done: false,
                        error: None,
                        existed: 0,
                    });
                }
            })?;

            if let Some(ref expected) = file.sha256 {
                let got = crypto::file_sha256(&part)?;
                if crypto::same_text(Some(&got), Some(expected)) {
                    break;
                }
                let _ = fs::remove_file(&part);
                if pass == 2 {
                    return Err(io::Error::new(
                        io::ErrorKind::InvalidData,
                        format!("وصل «{name}» تالفاً مرتين"),
                    ));
                }
                log_info(&format!("{name} arrived damaged; retrying"));
            } else {
                break;
            }
        }

        if target.exists() {
            if offer.overwrite {
                fs::remove_file(&target)?;
            } else {
                target = free_name(&dir, &name);
            }
        }
        fs::rename(&part, &target)?;
        log_info(&format!("Received {} ({} bytes)", target.display(), file.size));
        before += file.size;
    }
    Ok(())
}

fn download_one<F>(
    offer: &FileOfferPayload,
    index: usize,
    size: i64,
    host: Ipv4Addr,
    part: &Path,
    mut progress: F,
) -> io::Result<()>
where
    F: FnMut(i64),
{
    for attempt in 1..=MAX_ATTEMPTS {
        let mut offset = fs::metadata(part).map(|m| m.len() as i64).unwrap_or(0);
        if offset > size {
            let _ = fs::remove_file(part);
            offset = 0;
        }
        if offset == size && size > 0 {
            return Ok(());
        }

        let addr = SocketAddr::V4(SocketAddrV4::new(host, offer.port));
        let res: io::Result<()> = (|| {
            let mut tcp = TcpStream::connect_timeout(&addr, Duration::from_secs(10))?;
            let _ = tcp.set_read_timeout(Some(Duration::from_secs(30 * 60)));
            let header = format!("{}\n{}\n{index}\n{offset}\n", offer.id, offer.token);
            tcp.write_all(header.as_bytes())?;

            let mut len_buf = [0u8; 8];
            tcp.read_exact(&mut len_buf)?;
            let mut remaining = i64::from_le_bytes(len_buf);
            if remaining < 0 {
                return Err(io::Error::new(
                    io::ErrorKind::PermissionDenied,
                    "رفض الأستاذ الطلب (انتهى الإرسال؟)",
                ));
            }
            let _ = tcp.set_read_timeout(Some(Duration::from_secs(60)));

            let mut fs_out = OpenOptions::new().create(true).append(true).open(part)?;
            let mut buf = [0u8; 64 * 1024];
            while remaining > 0 {
                let want = (buf.len() as i64).min(remaining) as usize;
                let n = tcp.read(&mut buf[..want])?;
                if n == 0 {
                    return Err(io::Error::new(io::ErrorKind::UnexpectedEof, "انقطع الاتصال"));
                }
                fs_out.write_all(&buf[..n])?;
                remaining -= n as i64;
                offset += n as i64;
                progress(offset);
            }
            Ok(())
        })();

        match res {
            Ok(()) => return Ok(()),
            Err(e) if attempt < MAX_ATTEMPTS && e.kind() != io::ErrorKind::PermissionDenied => {
                log_info(&format!("File download interrupted ({e}); retrying from {offset}"));
                thread::sleep(Duration::from_secs(3));
            }
            Err(e) => return Err(e),
        }
    }
    unreachable!()
}

struct PendingUpload {
    id: String,
    paths: Vec<PathBuf>,
    sizes: Vec<i64>,
    teacher_ip: Ipv4Addr,
    ack_received: AtomicBool,
    cancelled: AtomicBool,
    done_received: AtomicBool,
}

#[derive(Clone)]
pub struct FileSender {
    pending: Arc<Mutex<HashMap<String, Arc<PendingUpload>>>>,
}

impl FileSender {
    pub fn new() -> Self {
        Self {
            pending: Arc::new(Mutex::new(HashMap::new())),
        }
    }

    pub fn start_send(
        &self,
        raw_paths: &[String],
        teacher_ip: Option<Ipv4Addr>,
        tx: Option<ChannelSender>,
    ) -> Option<String> {
        let mut paths: Vec<PathBuf> = Vec::new();
        for raw in raw_paths {
            let trimmed = raw.trim();
            if trimmed.is_empty() {
                continue;
            }
            let p = PathBuf::from(trimmed);
            if p.is_dir() {
                let name = p
                    .file_name()
                    .and_then(|s| s.to_str())
                    .unwrap_or(trimmed);
                return Some(format!(
                    "«{name}» مجلد: اضغطه أولاً في ملف ZIP ثم أرسل الملف."
                ));
            }
            if p.is_file() && !paths.iter().any(|x| x == &p) {
                paths.push(p);
            }
        }
        if paths.is_empty() {
            return Some("لم يُعثر على ملفات صالحة للإرسال.".to_string());
        }
        let (Some(tip), Some(sender)) = (teacher_ip, tx) else {
            return Some("غير متصل بالأستاذ حالياً — تأكد من الاتصال ثم أعد المحاولة.".to_string());
        };

        let id = crypto::new_nonce();
        let entry = Arc::new(PendingUpload {
            id: id.clone(),
            paths: paths.clone(),
            sizes: vec![0; paths.len()],
            teacher_ip: tip,
            ack_received: AtomicBool::new(false),
            cancelled: AtomicBool::new(false),
            done_received: AtomicBool::new(false),
        });
        let sizes_holder = Arc::new(Mutex::new(Vec::<i64>::new()));
        self.pending.lock().unwrap().insert(id.clone(), entry.clone());

        let pending_map = self.pending.clone();
        let sizes_bg = sizes_holder.clone();
        thread::Builder::new()
            .name("file-tx-prep".into())
            .spawn(move || {
                let mut meta = Vec::with_capacity(paths.len());
                let mut sizes = Vec::with_capacity(paths.len());
                for p in &paths {
                    let Ok(m) = fs::metadata(p) else {
                        fail_upload(&pending_map, &entry, &format!("تعذر قراءة الملف: {}", p.display()));
                        return;
                    };
                    let len = m.len() as i64;
                    let sha = if len <= (1i64 << 30) {
                        crypto::file_sha256(p).ok()
                    } else {
                        None
                    };
                    let name = p
                        .file_name()
                        .and_then(|s| s.to_str())
                        .unwrap_or("file")
                        .to_string();
                    meta.push(OfferedFile {
                        name,
                        size: len,
                        sha256: sha,
                    });
                    sizes.push(len);
                }
                *sizes_bg.lock().unwrap() = sizes.clone();
                // Replace pending entry with sizes populated
                {
                    let mut g = pending_map.lock().unwrap();
                    if let Some(old) = g.get(&id) {
                        if !old.cancelled.load(Ordering::Relaxed) {
                            let updated = Arc::new(PendingUpload {
                                id: id.clone(),
                                paths,
                                sizes,
                                teacher_ip: tip,
                                ack_received: AtomicBool::new(old.ack_received.load(Ordering::Relaxed)),
                                cancelled: AtomicBool::new(false),
                                done_received: AtomicBool::new(false),
                            });
                            g.insert(id.clone(), updated);
                        }
                    }
                }

                let req = StudentFileSendPayload {
                    id: id.clone(),
                    files: meta,
                };
                if sender.send(MsgType::STUDENT_FILE_SEND, Some(&req), None).is_err() {
                    if let Some(e) = pending_map.lock().unwrap().remove(&id) {
                        e.cancelled.store(true, Ordering::Relaxed);
                    }
                    show_err_async("انقطع الاتصال بالأستاذ.");
                    return;
                }

                thread::sleep(Duration::from_secs(8));
                let timed_out = {
                    let mut g = pending_map.lock().unwrap();
                    if let Some(e) = g.get(&id) {
                        if !e.ack_received.load(Ordering::Relaxed) {
                            e.cancelled.store(true, Ordering::Relaxed);
                            g.remove(&id);
                            true
                        } else {
                            false
                        }
                    } else {
                        false
                    }
                };
                if timed_out {
                    show_err_async("لم يستجب برنامج الأستاذ لطلب الإرسال (تأكد من تحديث برنامج الأستاذ).");
                }
            })
            .ok();

        None
    }

    pub fn on_ack(&self, ack: StudentFileAckPayload) {
        let entry = {
            let mut g = self.pending.lock().unwrap();
            let Some(e) = g.get(&ack.id).cloned() else {
                return;
            };
            e.ack_received.store(true, Ordering::Relaxed);
            if !ack.accepted {
                e.cancelled.store(true, Ordering::Relaxed);
                g.remove(&ack.id);
            }
            e
        };

        if !ack.accepted {
            show_err_async(&ack.error.unwrap_or_else(|| "رفض الأستاذ استقبال الملفات.".to_string()));
            return;
        }

        let count = entry.paths.len();
        post_ui(UiCommand::ShowBalloon {
            title: APP_NAME.to_string(),
            body: format!("جارٍ إرسال {count} ملف إلى الأستاذ..."),
        });

        let pending_map = self.pending.clone();
        thread::Builder::new()
            .name("file-tx".into())
            .spawn(move || {
                let port = if ack.port > 0 { ack.port } else { Ports::FILES };
                let addr = SocketAddr::V4(SocketAddrV4::new(entry.teacher_ip, port));
                for (i, path) in entry.paths.iter().enumerate() {
                    if entry.cancelled.load(Ordering::Relaxed) {
                        return;
                    }
                    let size = entry.sizes[i];
                    if let Err(e) = upload_one(&addr, &entry.id, &ack.token, i, size, path) {
                        log_error(&format!("Student upload {} failed: {e}", entry.id));
                        fail_upload(&pending_map, &entry, &format!("فشل إرسال الملفات: {e}"));
                        return;
                    }
                }
                // Wait briefly for StudentFileDone (teacher already confirmed each file via 8-byte 0)
                for _ in 0..50 {
                    if entry.done_received.load(Ordering::Relaxed)
                        || entry.cancelled.load(Ordering::Relaxed)
                    {
                        return;
                    }
                    thread::sleep(Duration::from_millis(100));
                }
                if pending_map.lock().unwrap().remove(&entry.id).is_some() {
                    post_ui(UiCommand::ShowBalloon {
                        title: APP_NAME.to_string(),
                        body: format!("✓ تم إرسال {count} ملف إلى الأستاذ"),
                    });
                }
            })
            .ok();
    }

    pub fn on_done(&self, done: StudentFileDonePayload) {
        let mut g = self.pending.lock().unwrap();
        let Some(entry) = g.get(&done.id).cloned() else {
            return;
        };
        entry.done_received.store(true, Ordering::Relaxed);
        g.remove(&done.id);
        drop(g);

        if done.ok {
            post_ui(UiCommand::ShowBalloon {
                title: APP_NAME.to_string(),
                body: format!("✓ تم إرسال {} ملف إلى الأستاذ", done.saved_count),
            });
        } else {
            entry.cancelled.store(true, Ordering::Relaxed);
            show_err_async(&done.error.unwrap_or_else(|| "فشل إرسال الملفات إلى الأستاذ.".to_string()));
        }
    }
}

fn upload_one(
    addr: &SocketAddr,
    id: &str,
    token: &str,
    index: usize,
    size: i64,
    path: &Path,
) -> io::Result<()> {
    let mut tcp = TcpStream::connect_timeout(addr, Duration::from_secs(10))?;
    let _ = tcp.set_write_timeout(Some(Duration::from_secs(60)));
    let _ = tcp.set_read_timeout(Some(Duration::from_secs(60)));
    let header = format!("UPLOAD\n{id}\n{token}\n{index}\n{size}\n");
    tcp.write_all(header.as_bytes())?;

    let mut f = File::open(path)?;
    let mut buf = [0u8; 64 * 1024];
    loop {
        let n = f.read(&mut buf)?;
        if n == 0 {
            break;
        }
        tcp.write_all(&buf[..n])?;
    }
    tcp.flush()?;

    let mut status = [0u8; 8];
    tcp.read_exact(&mut status)?;
    if i64::from_le_bytes(status) != 0 {
        return Err(io::Error::new(
            io::ErrorKind::PermissionDenied,
            "رفض الأستاذ حفظ الملف",
        ));
    }
    Ok(())
}

fn fail_upload(
    pending: &Arc<Mutex<HashMap<String, Arc<PendingUpload>>>>,
    entry: &Arc<PendingUpload>,
    msg: &str,
) {
    entry.cancelled.store(true, Ordering::Relaxed);
    pending.lock().unwrap().remove(&entry.id);
    show_err_async(msg);
}

fn show_err_async(msg: &str) {
    let text = msg.to_string();
    thread::spawn(move || show_error_box(APP_NAME, &text));
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn start_send_rejects_directories_and_offline() {
        let sender = FileSender::new();
        let tmp = std::env::temp_dir().join(format!("th-send-test-{}", crypto::new_nonce()));
        fs::create_dir_all(&tmp).unwrap();
        let dir_err = sender.start_send(&[tmp.to_string_lossy().to_string()], None, None);
        assert!(dir_err.is_some());
        assert!(dir_err.unwrap().contains("ZIP"));

        let f = tmp.join("work.txt");
        fs::write(&f, b"abc").unwrap();
        let off_err = sender.start_send(&[f.to_string_lossy().to_string()], None, None);
        assert!(off_err.is_some());
        assert!(off_err.unwrap().contains("غير متصل"));

        let _ = fs::remove_dir_all(&tmp);
    }
}

fn resolve_destination(dest: &str) -> PathBuf {
    if dest.eq_ignore_ascii_case("desktop") || dest.trim().is_empty() {
        let profile = std::env::var_os("USERPROFILE")
            .map(PathBuf::from)
            .unwrap_or_else(|| PathBuf::from(r"C:\Users\Public"));
        return profile.join("Desktop");
    }
    PathBuf::from(expand_env_vars(dest))
}

pub fn expand_env_vars(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let chars: Vec<char> = s.chars().collect();
    let mut i = 0;
    while i < chars.len() {
        if chars[i] == '%' {
            if let Some(end) = chars[i + 1..].iter().position(|&c| c == '%') {
                let var: String = chars[i + 1..i + 1 + end].iter().collect();
                if let Ok(val) = std::env::var(&var) {
                    out.push_str(&val);
                    i += end + 2;
                    continue;
                }
            }
        }
        out.push(chars[i]);
        i += 1;
    }
    out
}

fn same_content(path: &Path, file: &OfferedFile, expected_sha: &str) -> bool {
    let Ok(meta) = fs::metadata(path) else { return false };
    if meta.len() as i64 != file.size {
        return false;
    }
    crypto::file_sha256(path)
        .map(|h| crypto::same_text(Some(&h), Some(expected_sha)))
        .unwrap_or(false)
}

fn safe_name(name: &str) -> String {
    let base = Path::new(name)
        .file_name()
        .and_then(|s| s.to_str())
        .unwrap_or("file");
    let cleaned: String = base
        .chars()
        .map(|c| match c {
            '<' | '>' | ':' | '"' | '/' | '\\' | '|' | '?' | '*' => '_',
            c if c.is_control() => '_',
            c => c,
        })
        .collect();
    if cleaned.trim().trim_matches('.').is_empty() {
        "file".to_string()
    } else {
        cleaned
    }
}

fn free_name(dir: &Path, name: &str) -> PathBuf {
    let p = Path::new(name);
    let stem = p.file_stem().and_then(|s| s.to_str()).unwrap_or("file");
    let ext = p.extension().and_then(|s| s.to_str());
    for i in 2..10000 {
        let candidate = match ext {
            Some(e) => dir.join(format!("{stem} ({i}).{e}")),
            None => dir.join(format!("{stem} ({i})")),
        };
        if !candidate.exists() {
            return candidate;
        }
    }
    dir.join(name)
}
