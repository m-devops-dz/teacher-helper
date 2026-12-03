use serde::{Deserialize, Serialize};
use std::fs::{self, OpenOptions};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::Mutex;

use crate::protocol::Defaults;

pub const APP_NAME: &str = "قاعتي";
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

pub fn class_file_path() -> PathBuf {
    machine_dir().join("class.json")
}

pub fn student_config_path() -> PathBuf {
    machine_dir().join("student.json")
}

pub fn local_state_path() -> PathBuf {
    local_dir().join("state.json")
}

pub fn lock_image_path() -> PathBuf {
    local_dir().join("lock-image.jpg")
}

pub fn exe_dir() -> PathBuf {
    std::env::current_exe()
        .ok()
        .and_then(|p| p.parent().map(|d| d.to_path_buf()))
        .unwrap_or_else(|| PathBuf::from("."))
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ClassFile {
    #[serde(default = "default_class_password")]
    pub class_password: String,
    #[serde(default)]
    pub teacher_host: Option<String>,
}

fn default_class_password() -> String {
    Defaults::CLASS_PASSWORD.to_string()
}

impl Default for ClassFile {
    fn default() -> Self {
        Self {
            class_password: default_class_password(),
            teacher_host: None,
        }
    }
}

impl ClassFile {
    pub fn load() -> Self {
        let machine = class_file_path();
        let local = local_dir().join("class.json");
        let use_local = match (fs::metadata(&local).and_then(|m| m.modified()), fs::metadata(&machine).and_then(|m| m.modified())) {
            (Ok(lt), Ok(mt)) => lt >= mt,
            (Ok(_), Err(_)) => true,
            _ => false,
        };
        if use_local {
            if let Some(c) = load_json(&local) {
                return c;
            }
        }
        load_json(&machine).unwrap_or_default()
    }

    pub fn save(&self) -> std::io::Result<()> {
        let json = serde_json::to_string_pretty(self)
            .map_err(|e| std::io::Error::new(std::io::ErrorKind::InvalidData, e))?;
        let machine = class_file_path();
        if let Some(parent) = machine.parent() {
            let _ = fs::create_dir_all(parent);
        }
        match fs::write(&machine, &json) {
            Ok(()) => {
                // Remove stale local override if machine file succeeded
                let _ = fs::remove_file(local_dir().join("class.json"));
                Ok(())
            }
            Err(e) => {
                log_error(&format!("Could not write {}: {e}; falling back to local class.json", machine.display()));
                let local = local_dir().join("class.json");
                if let Some(parent) = local.parent() {
                    fs::create_dir_all(parent)?;
                }
                fs::write(&local, &json)
            }
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct StudentConfig {
    #[serde(default)]
    pub ffplay_path: Option<String>,
    #[serde(default)]
    pub ffplay_extra_args: Vec<String>,
    #[serde(default = "default_auto_unlock")]
    pub auto_unlock_minutes: i32,
}

fn default_auto_unlock() -> i32 {
    5
}

impl Default for StudentConfig {
    fn default() -> Self {
        Self {
            ffplay_path: None,
            ffplay_extra_args: Vec::new(),
            auto_unlock_minutes: 5,
        }
    }
}

impl StudentConfig {
    pub fn load() -> Self {
        load_json(&student_config_path()).unwrap_or_default()
    }
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct LocalState {
    #[serde(default)]
    pub lock_image_hash: Option<String>,
}

impl LocalState {
    pub fn load() -> Self {
        load_json(&local_state_path()).unwrap_or_default()
    }

    pub fn save(&self) {
        let path = local_state_path();
        if let Some(parent) = path.parent() {
            let _ = fs::create_dir_all(parent);
        }
        if let Ok(json) = serde_json::to_string_pretty(self) {
            let _ = fs::write(path, json);
        }
    }
}

fn load_json<T: for<'de> Deserialize<'de>>(path: &Path) -> Option<T> {
    let raw = fs::read_to_string(path).ok()?;
    let trimmed = raw.trim_start_matches('\u{feff}');
    serde_json::from_str(trimmed).ok()
}

// Simple thread-safe file logger in %LocalAppData%\TeacherHelper\student-rust.log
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
    let path = dir.join("student-rust.log");
    // Simple size cap (~512 KB) so log never grows unbounded on low-disk lab PCs.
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
