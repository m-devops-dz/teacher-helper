use std::collections::HashSet;
use std::fs::{self, OpenOptions};
use std::io::{self, Read, Write};
use std::net::{Ipv4Addr, SocketAddr, SocketAddrV4, TcpStream};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::{Duration, Instant};

use crate::config::{log_error, log_info};
use crate::crypto;
use crate::protocol::{FileOfferPayload, FileProgressPayload, OfferedFile};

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
