use serde::{Deserialize, Serialize};
use std::fs::{self, OpenOptions};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::Mutex;

use crate::protocol::Defaults;

pub const APP_NAME: &str = "قاعتي — الأستاذ";
pub const APP_VERSION: &str = env!("CARGO_PKG_VERSION");

pub fn machine_dir() -> PathBuf {
    let base = std::env::var_os("ProgramData")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from(r"C:\ProgramData"));
    base.join("TeacherHelper")
}

pub fn local_dir() -> PathBuf {
    let base = std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|| std::env::temp_dir());
    base.join("TeacherHelper")
}

pub fn exe_dir() -> PathBuf {
    std::env::current_exe()
        .ok()
        .and_then(|p| p.parent().map(|d| d.to_path_buf()))
        .unwrap_or_else(|| PathBuf::from("."))
}

pub fn class_file_path() -> PathBuf {
    machine_dir().join("class.json")
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ClassFile {
    #[serde(default = "default_class_password")]
    pub class_password: String,
    #[serde(default)]
    pub teacher_host: Option<String>,
    #[serde(default = "default_lock_text")]
    pub lock_text: String,
}

fn default_class_password() -> String {
    Defaults::CLASS_PASSWORD.to_string()
}

fn default_lock_text() -> String {
    "تابع مع الأستاذ".to_string()
}

impl Default for ClassFile {
    fn default() -> Self {
        Self {
            class_password: default_class_password(),
            teacher_host: None,
            lock_text: default_lock_text(),
        }
    }
}

impl ClassFile {
    pub fn load() -> Self {
        let local = local_dir().join("class.json");
        let machine = class_file_path();
        if let Some(c) = load_json(&local) {
            return c;
        }
        load_json(&machine).unwrap_or_default()
    }

    pub fn save(&self) -> std::io::Result<()> {
        let json = serde_json::to_string_pretty(self)
            .map_err(|e| std::io::Error::new(std::io::ErrorKind::InvalidData, e))?;
        let local = local_dir().join("class.json");
        if let Some(parent) = local.parent() {
            let _ = fs::create_dir_all(parent);
        }
        fs::write(&local, &json)?;
        // Also try writing ProgramData\TeacherHelper\class.json if writable
        let machine = class_file_path();
        if let Some(parent) = machine.parent() {
            let _ = fs::create_dir_all(parent);
        }
        let _ = fs::write(&machine, &json);
        Ok(())
    }
}

fn load_json<T: for<'de> Deserialize<'de>>(path: &Path) -> Option<T> {
    let raw = fs::read_to_string(path).ok()?;
    let trimmed = raw.trim_start_matches('\u{feff}');
    serde_json::from_str(trimmed).ok()
}

pub fn to_wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

static LOG_LOCK: Mutex<()> = Mutex::new(());

pub fn log_info(msg: &str) {
    write_log("INFO", msg);
}

pub fn log_error(msg: &str) {
    write_log("ERROR", msg);
}

fn write_log(level: &str, msg: &str) {
    let _g = LOG_LOCK.lock().ok();
    let dir = local_dir();
    let _ = fs::create_dir_all(&dir);
    let path = dir.join("teacher-rust.log");
    if let Ok(meta) = fs::metadata(&path) {
        if meta.len() > 512 * 1024 {
            let _ = fs::remove_file(&path);
        }
    }
    if let Ok(mut f) = OpenOptions::new().create(true).append(true).open(&path) {
        let secs = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_secs())
            .unwrap_or(0);
        let _ = writeln!(f, "[{secs}] [{level}] {msg}");
    }
}
