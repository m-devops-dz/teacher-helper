use std::collections::HashMap;
use std::fs::{self, File};
use std::io::{self, BufRead, BufReader, Read, Seek, SeekFrom, Write};
use std::net::{Ipv4Addr, SocketAddrV4, TcpListener, TcpStream};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::{Duration, Instant};

use crate::config::{log_error, log_info};
use crate::crypto;
use crate::protocol::{OfferedFile, Ports};

struct ActiveOffer {
    token: String,
    paths: Vec<PathBuf>,
}

struct ActiveUpload {
    token: String,
    target_dir: PathBuf,
    files: Vec<OfferedFile>,
    started: Vec<bool>,
    done: Vec<bool>,
    received: Vec<i64>,
    saved: Vec<PathBuf>,
    total_bytes: i64,
    last_progress: Instant,
    finished: bool,
    on_progress: Arc<dyn Fn(i32) + Send + Sync>,
    on_done: Arc<dyn Fn(bool, Option<String>, Vec<PathBuf>) + Send + Sync>,
}

#[derive(Clone)]
pub struct FileServer {
    offers: Arc<Mutex<HashMap<String, ActiveOffer>>>,
    uploads: Arc<Mutex<HashMap<String, Arc<Mutex<ActiveUpload>>>>>,
}

impl FileServer {
    pub fn start() -> Self {
        let srv = Self {
            offers: Arc::new(Mutex::new(HashMap::new())),
            uploads: Arc::new(Mutex::new(HashMap::new())),
        };
        let offers = srv.offers.clone();
        let uploads = srv.uploads.clone();
        thread::Builder::new()
            .name("file-server".into())
            .spawn(move || {
                let addr = SocketAddrV4::new(Ipv4Addr::UNSPECIFIED, Ports::FILES);
                let Ok(listener) = TcpListener::bind(addr) else {
                    log_error(&format!("File server TCP bind {} failed", Ports::FILES));
                    return;
                };
                log_info(&format!("File server listening on TCP {}", Ports::FILES));
                for stream in listener.incoming().flatten() {
                    let off = offers.clone();
                    let up = uploads.clone();
                    thread::spawn(move || {
                        let _ = serve_client(stream, &off, &up);
                    });
                }
            })
            .ok();
        srv
    }

    pub fn create_offer(&self, paths: &[PathBuf]) -> io::Result<(String, String, Vec<OfferedFile>)> {
        let mut offered = Vec::with_capacity(paths.len());
        let mut stored = Vec::with_capacity(paths.len());
        for p in paths {
            let meta = std::fs::metadata(p)?;
            let name = p
                .file_name()
                .and_then(|s| s.to_str())
                .unwrap_or("file")
                .to_string();
            let sha = crypto::file_sha256(p)?;
            offered.push(OfferedFile {
                name,
                size: meta.len() as i64,
                sha256: Some(sha),
            });
            stored.push(p.clone());
        }
        let id = crypto::new_nonce();
        let token = crypto::new_nonce();
        self.offers.lock().unwrap().insert(
            id.clone(),
            ActiveOffer {
                token: token.clone(),
                paths: stored,
            },
        );
        Ok((id, token, offered))
    }

    pub fn accept_upload<P, D>(
        &self,
        id: String,
        target_dir: PathBuf,
        files: Vec<OfferedFile>,
        on_progress: P,
        on_done: D,
    ) -> String
    where
        P: Fn(i32) + Send + Sync + 'static,
        D: Fn(bool, Option<String>, Vec<PathBuf>) + Send + Sync + 'static,
    {
        let token = crypto::new_nonce();
        let n = files.len();
        let total_bytes: i64 = files.iter().map(|f| f.size.max(0)).sum::<i64>().max(1);
        let session = Arc::new(Mutex::new(ActiveUpload {
            token: token.clone(),
            target_dir,
            files,
            started: vec![false; n],
            done: vec![false; n],
            received: vec![0; n],
            saved: Vec::new(),
            total_bytes,
            last_progress: Instant::now() - Duration::from_secs(5),
            finished: false,
            on_progress: Arc::new(on_progress),
            on_done: Arc::new(on_done),
        }));
        self.uploads.lock().unwrap().insert(id, session);
        token
    }
}

fn read_header_line<R: BufRead>(reader: &mut R) -> io::Result<String> {
    let mut s = String::new();
    let n = reader.read_line(&mut s)?;
    if n == 0 || s.len() > 200 {
        return Err(io::Error::new(io::ErrorKind::InvalidData, "Incomplete or long request"));
    }
    Ok(s.trim().to_string())
}

fn serve_client(
    stream: TcpStream,
    offers: &Arc<Mutex<HashMap<String, ActiveOffer>>>,
    uploads: &Arc<Mutex<HashMap<String, Arc<Mutex<ActiveUpload>>>>>,
) -> io::Result<()> {
    let _ = stream.set_read_timeout(Some(Duration::from_secs(10)));
    let _ = stream.set_write_timeout(Some(Duration::from_secs(60)));
    let mut reader = BufReader::new(stream);

    let first = read_header_line(&mut reader)?;
    if first == "UPLOAD" {
        return serve_upload(reader, uploads);
    }

    let token = read_header_line(&mut reader)?;
    let idx_s = read_header_line(&mut reader)?;
    let off_s = read_header_line(&mut reader)?;

    let id = first.as_str();
    let index: usize = idx_s.parse().unwrap_or(usize::MAX);
    let offset: u64 = off_s.parse().unwrap_or(0);

    let mut stream = reader.into_inner();

    let path = {
        let g = offers.lock().unwrap();
        g.get(id).and_then(|o| {
            if crypto::same_text(Some(&token), Some(&o.token)) {
                o.paths.get(index).cloned()
            } else {
                None
            }
        })
    };

    let Some(path) = path else {
        let _ = stream.write_all(&(-1i64).to_le_bytes());
        return Ok(());
    };

    let mut file = match File::open(&path) {
        Ok(f) => f,
        Err(_) => {
            let _ = stream.write_all(&(-1i64).to_le_bytes());
            return Ok(());
        }
    };
    let size = file.metadata()?.len();
    if offset > size {
        let _ = stream.write_all(&(-1i64).to_le_bytes());
        return Ok(());
    }

    let remaining = (size - offset) as i64;
    stream.write_all(&remaining.to_le_bytes())?;
    file.seek(SeekFrom::Start(offset))?;

    let mut buf = [0u8; 64 * 1024];
    let mut left = remaining as u64;
    while left > 0 {
        let want = (buf.len() as u64).min(left) as usize;
        let n = file.read(&mut buf[..want])?;
        if n == 0 {
            break;
        }
        stream.write_all(&buf[..n])?;
        left -= n as u64;
    }
    Ok(())
}

fn serve_upload(
    mut reader: BufReader<TcpStream>,
    uploads: &Arc<Mutex<HashMap<String, Arc<Mutex<ActiveUpload>>>>>,
) -> io::Result<()> {
    let id = read_header_line(&mut reader)?;
    let token = read_header_line(&mut reader)?;
    let idx_s = read_header_line(&mut reader)?;
    let size_s = read_header_line(&mut reader)?;

    let index: usize = idx_s.parse().unwrap_or(usize::MAX);
    let size: i64 = size_s.parse().unwrap_or(-1);

    let session_opt = uploads.lock().unwrap().get(&id).cloned();
    let Some(session_arc) = session_opt else {
        let mut s = reader.into_inner();
        let _ = s.write_all(&(-1i64).to_le_bytes());
        return Ok(());
    };

    let expected = {
        let mut g = session_arc.lock().unwrap();
        let ok = crypto::same_text(Some(&token), Some(&g.token))
            && index < g.files.len()
            && size >= 0
            && size == g.files[index].size
            && !g.finished
            && !g.started[index]
            && !g.done[index];
        if !ok {
            None
        } else {
            g.started[index] = true;
            Some((g.target_dir.clone(), g.files[index].clone()))
        }
    };

    let Some((target_dir, expected)) = expected else {
        let mut s = reader.into_inner();
        let _ = s.write_all(&(-1i64).to_le_bytes());
        return Ok(());
    };

    let _ = reader
        .get_ref()
        .set_read_timeout(Some(Duration::from_secs(60)));

    let short_id: String = id.chars().take(8).collect();
    let safe = safe_name(&expected.name);
    let part_path = target_dir.join(format!(".{safe}.{short_id}.{index}.part"));

    let res: io::Result<PathBuf> = (|| {
        fs::create_dir_all(&target_dir)?;
        let mut out = File::create(&part_path)?;
        let mut remaining = size as u64;
        let mut buf = [0u8; 64 * 1024];
        while remaining > 0 {
            let want = (buf.len() as u64).min(remaining) as usize;
            let n = reader.read(&mut buf[..want])?;
            if n == 0 {
                return Err(io::Error::new(
                    io::ErrorKind::UnexpectedEof,
                    "انقطع الاتصال قبل اكتمال الملف",
                ));
            }
            out.write_all(&buf[..n])?;
            remaining -= n as u64;
            let recvd = size - remaining as i64;
            let progress_cb = {
                let mut g = session_arc.lock().unwrap();
                g.received[index] = recvd;
                if g.last_progress.elapsed() >= Duration::from_millis(500) {
                    g.last_progress = Instant::now();
                    let sum: i64 = g.received.iter().sum();
                    let pct = ((sum * 100) / g.total_bytes).min(100) as i32;
                    Some((g.on_progress.clone(), pct))
                } else {
                    None
                }
            };
            if let Some((cb, pct)) = progress_cb {
                cb(pct);
            }
        }
        out.flush()?;
        drop(out);

        if let Some(ref exp_sha) = expected.sha256 {
            if !exp_sha.is_empty() {
                let got = crypto::file_sha256(&part_path)?;
                if !crypto::same_text(Some(&got), Some(exp_sha)) {
                    return Err(io::Error::new(
                        io::ErrorKind::InvalidData,
                        format!("وصل «{safe}» تالفاً"),
                    ));
                }
            }
        }

        let final_path = {
            let mut g = session_arc.lock().unwrap();
            let dst = free_name(&target_dir, &safe);
            fs::rename(&part_path, &dst)?;
            g.done[index] = true;
            g.received[index] = size;
            g.saved.push(dst.clone());
            dst
        };
        Ok(final_path)
    })();

    let mut stream = reader.into_inner();
    match res {
        Ok(final_path) => {
            log_info(&format!(
                "Received student upload {} ({size} bytes)",
                final_path.display()
            ));
            let _ = stream.write_all(&0i64.to_le_bytes());
            let done_cb = {
                let mut g = session_arc.lock().unwrap();
                if g.done.iter().all(|&d| d) && !g.finished {
                    g.finished = true;
                    uploads.lock().unwrap().remove(&id);
                    Some((g.on_done.clone(), g.saved.clone()))
                } else {
                    None
                }
            };
            if let Some((cb, saved)) = done_cb {
                cb(true, None, saved);
            }
        }
        Err(e) => {
            let _ = fs::remove_file(&part_path);
            let _ = stream.write_all(&(-1i64).to_le_bytes());
            let done_cb = {
                let mut g = session_arc.lock().unwrap();
                if !g.finished {
                    g.finished = true;
                    uploads.lock().unwrap().remove(&id);
                    Some(g.on_done.clone())
                } else {
                    None
                }
            };
            if let Some(cb) = done_cb {
                cb(false, Some(e.to_string()), Vec::new());
            }
        }
    }
    Ok(())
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
    let direct = dir.join(name);
    if !direct.exists() {
        return direct;
    }
    let p = Path::new(name);
    let stem = p.file_stem().and_then(|s| s.to_str()).unwrap_or("file");
    let ext = p.extension().and_then(|s| s.to_str());
    for i in 2.. {
        let candidate = match ext {
            Some(e) if !e.is_empty() => dir.join(format!("{stem} ({i}).{e}")),
            _ => dir.join(format!("{stem} ({i})")),
        };
        if !candidate.exists() {
            return candidate;
        }
    }
    unreachable!()
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::mpsc;

    #[test]
    fn safe_name_strips_traversal_and_bad_chars() {
        assert_eq!(safe_name(r"..\..\evil:name?.txt"), "evil_name_.txt");
        assert_eq!(safe_name("..."), "file");
        assert_eq!(safe_name("homework.docx"), "homework.docx");
    }

    #[test]
    fn upload_roundtrip_saves_with_sha_and_collision_rename() {
        let tmp = std::env::temp_dir().join(format!("th-upload-test-{}", crypto::new_nonce()));
        fs::create_dir_all(&tmp).unwrap();
        let existing = tmp.join("report.txt");
        fs::write(&existing, b"old").unwrap();

        let payload = b"hello from student!";
        let sha = {
            let src = tmp.join("src.bin");
            fs::write(&src, payload).unwrap();
            crypto::file_sha256(&src).unwrap()
        };

        let uploads: Arc<Mutex<HashMap<String, Arc<Mutex<ActiveUpload>>>>> =
            Arc::new(Mutex::new(HashMap::new()));
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let addr = listener.local_addr().unwrap();

        let (tx_done, rx_done) = mpsc::channel();
        let id = "upload-1".to_string();
        let token = "tok-1".to_string();
        let session = Arc::new(Mutex::new(ActiveUpload {
            token: token.clone(),
            target_dir: tmp.clone(),
            files: vec![OfferedFile {
                name: "../report.txt".to_string(),
                size: payload.len() as i64,
                sha256: Some(sha),
            }],
            started: vec![false],
            done: vec![false],
            received: vec![0],
            saved: Vec::new(),
            total_bytes: payload.len() as i64,
            last_progress: Instant::now() - Duration::from_secs(5),
            finished: false,
            on_progress: Arc::new(|_| {}),
            on_done: Arc::new(move |ok, err, saved| {
                let _ = tx_done.send((ok, err, saved));
            }),
        }));
        uploads.lock().unwrap().insert(id.clone(), session);

        let uploads_srv = uploads.clone();
        let offers_srv: Arc<Mutex<HashMap<String, ActiveOffer>>> =
            Arc::new(Mutex::new(HashMap::new()));
        let srv_handle = thread::spawn(move || {
            let (stream, _) = listener.accept().unwrap();
            serve_client(stream, &offers_srv, &uploads_srv).unwrap();
        });

        let mut client = TcpStream::connect(addr).unwrap();
        let header = format!("UPLOAD\n{id}\n{token}\n0\n{}\n", payload.len());
        client.write_all(header.as_bytes()).unwrap();
        client.write_all(payload).unwrap();
        client.flush().unwrap();
        let mut status = [0u8; 8];
        client.read_exact(&mut status).unwrap();
        assert_eq!(i64::from_le_bytes(status), 0);
        srv_handle.join().unwrap();

        let (ok, err, saved) = rx_done.recv_timeout(Duration::from_secs(2)).unwrap();
        assert!(ok, "unexpected error: {err:?}");
        assert_eq!(saved.len(), 1);
        assert_eq!(saved[0].file_name().unwrap().to_str().unwrap(), "report (2).txt");
        assert_eq!(fs::read(&saved[0]).unwrap(), payload);
        assert_eq!(fs::read(&existing).unwrap(), b"old");

        let _ = fs::remove_dir_all(&tmp);
    }
}
