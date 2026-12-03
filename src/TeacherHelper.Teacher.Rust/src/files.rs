use std::collections::HashMap;
use std::fs::File;
use std::io::{self, BufRead, BufReader, Read, Seek, SeekFrom, Write};
use std::net::{Ipv4Addr, SocketAddrV4, TcpListener, TcpStream};
use std::path::PathBuf;
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;

use crate::config::{log_error, log_info};
use crate::crypto;
use crate::protocol::{OfferedFile, Ports};

struct ActiveOffer {
    token: String,
    paths: Vec<PathBuf>,
}

#[derive(Clone)]
pub struct FileServer {
    offers: Arc<Mutex<HashMap<String, ActiveOffer>>>,
}

impl FileServer {
    pub fn start() -> Self {
        let srv = Self {
            offers: Arc::new(Mutex::new(HashMap::new())),
        };
        let offers = srv.offers.clone();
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
                    thread::spawn(move || {
                        let _ = serve_client(stream, &off);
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
}

fn serve_client(
    stream: TcpStream,
    offers: &Arc<Mutex<HashMap<String, ActiveOffer>>>,
) -> io::Result<()> {
    let _ = stream.set_read_timeout(Some(Duration::from_secs(10)));
    let _ = stream.set_write_timeout(Some(Duration::from_secs(60)));
    let mut reader = BufReader::new(stream);

    let mut id = String::new();
    let mut token = String::new();
    let mut idx_s = String::new();
    let mut off_s = String::new();
    reader.read_line(&mut id)?;
    reader.read_line(&mut token)?;
    reader.read_line(&mut idx_s)?;
    reader.read_line(&mut off_s)?;

    let id = id.trim();
    let token = token.trim();
    let index: usize = idx_s.trim().parse().unwrap_or(usize::MAX);
    let offset: u64 = off_s.trim().parse().unwrap_or(0);

    let mut stream = reader.into_inner();

    let path = {
        let g = offers.lock().unwrap();
        g.get(id).and_then(|o| {
            if crypto::same_text(Some(token), Some(&o.token)) {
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
