use std::collections::{HashMap, HashSet};
use std::os::windows::process::CommandExt;
use std::path::Path;
use std::process::Command;
use std::thread;
use std::time::Duration;

use crate::config::log_info;
use crate::files::expand_env_vars;
use crate::protocol::{ActivityPayload, CleanPayload, PowerPayload, RunPayload};

const CREATE_NO_WINDOW: u32 = 0x08000000;

/// Executes Run (website, folder, program, command) using native Win32 ShellExecuteW / cmd.exe.
pub fn run_action(run: &RunPayload) -> Result<(), String> {
    let mut target = expand_env_vars(&run.target).trim().to_string();
    if run.kind == "program" || run.kind == "folder" {
        target = target.trim_matches('"').trim().to_string();
    }
    if target.is_empty() {
        return Err("لا يوجد ما يُشغَّل".to_string());
    }

    match run.kind.as_str() {
        "website" => {
            if !target.contains("://") {
                target = format!("http://{target}");
            }
            shell_open(&target, None, None)
        }
        "folder" => {
            if !Path::new(&target).exists() {
                return Err(format!("المجلد غير موجود: {target}"));
            }
            shell_open(&target, None, None)
        }
        "program" => {
            let args = run.arguments.as_deref().map(expand_env_vars);
            let dir = Path::new(&target)
                .parent()
                .filter(|p| !p.as_os_str().is_empty())
                .map(|p| p.to_string_lossy().to_string());
            shell_open(&target, args.as_deref(), dir.as_deref())
        }
        "command" => {
            log_info(&format!("Run command: cmd.exe /c {target}"));
            let mut cmd = Command::new("cmd.exe");
            cmd.args(["/c", &target]).creation_flags(CREATE_NO_WINDOW);
            if let Some(home) = std::env::var_os("USERPROFILE") {
                cmd.current_dir(home);
            }
            cmd.spawn().map(|_| ()).map_err(|e| e.to_string())
        }
        other => Err(format!("نوع غير معروف: {other}")),
    }
}

fn shell_open(target: &str, args: Option<&str>, dir: Option<&str>) -> Result<(), String> {
    use windows_sys::Win32::UI::Shell::ShellExecuteW;
    use windows_sys::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;

    let op = to_wide("open");
    let file = to_wide(target);
    let params = args.map(to_wide);
    let workdir = dir.map(to_wide);

    log_info(&format!("ShellExecuteW: {target}"));
    let res = unsafe {
        ShellExecuteW(
            0,
            op.as_ptr(),
            file.as_ptr(),
            params.as_ref().map_or(std::ptr::null(), |v| v.as_ptr()),
            workdir.as_ref().map_or(std::ptr::null(), |v| v.as_ptr()),
            SW_SHOWNORMAL,
        )
    };
    if (res as isize) <= 32 {
        Err(format!("تعذر فتح {target} (كود {})", res as isize))
    } else {
        Ok(())
    }
}

pub fn power_action(power: &PowerPayload) -> Result<(), String> {
    let args: &[&str] = match power.action.as_str() {
        "shutdown" => &["/s", "/f", "/t", "0"],
        "restart" => &["/r", "/f", "/t", "0"],
        "logoff" => &["/l", "/f"],
        other => return Err(format!("أمر غير معروف: {other}")),
    };
    log_info(&format!("Power: shutdown.exe {:?}", args));
    let status = Command::new("shutdown.exe")
        .args(args)
        .creation_flags(CREATE_NO_WINDOW)
        .status()
        .map_err(|e| e.to_string())?;
    if !status.success() {
        return Err(format!("shutdown.exe فشل ({})", status));
    }
    Ok(())
}

const ALWAYS_PROTECTED: &[&str] = &[
    "explorer", "teacherhelper.student", "teacherhelper.teacher", "ffplay", "ffmpeg",
    "shellexperiencehost", "startmenuexperiencehost", "searchapp", "searchhost", "searchui",
    "textinputhost", "lockapp", "dwm", "csrss", "winlogon", "sihost", "ctfmon", "securityhealthsystray",
];

/// Politely closes visible app windows (and Explorer folder windows), then kills stragglers.
pub fn clean_desktop(req: &CleanPayload) -> i32 {
    use windows_sys::Win32::Foundation::{BOOL, HWND, LPARAM};
    use windows_sys::Win32::UI::WindowsAndMessaging::{
        EnumWindows, GetClassNameW, GetWindowThreadProcessId, IsWindowVisible, PostMessageW,
        WM_CLOSE,
    };

    let mut protected: HashSet<String> = ALWAYS_PROTECTED.iter().map(|s| s.to_string()).collect();
    for p in &req.protected {
        protected.insert(trim_exe(p));
    }

    let me = std::process::id();
    let pid_names = snapshot_process_names();

    struct Ctx {
        me: u32,
        pid_names: HashMap<u32, String>,
        protected: HashSet<String>,
        to_kill: HashSet<u32>,
        closed: i32,
    }

    unsafe extern "system" fn enum_cb(hwnd: HWND, lparam: LPARAM) -> BOOL {
        let ctx = &mut *(lparam as *mut Ctx);
        if IsWindowVisible(hwnd) == 0 {
            return 1;
        }
        let mut pid: u32 = 0;
        GetWindowThreadProcessId(hwnd, &mut pid);
        if pid == 0 || pid == ctx.me {
            return 1;
        }
        let Some(name) = ctx.pid_names.get(&pid) else {
            return 1;
        };
        if name == "explorer" {
            let mut cls = [0u16; 64];
            let n = GetClassNameW(hwnd, cls.as_mut_ptr(), cls.len() as i32);
            if n > 0 && String::from_utf16_lossy(&cls[..n as usize]) == "CabinetWClass" {
                PostMessageW(hwnd, WM_CLOSE, 0, 0);
                ctx.closed += 1;
            }
            return 1;
        }
        if ctx.protected.contains(name) {
            return 1;
        }
        PostMessageW(hwnd, WM_CLOSE, 0, 0);
        ctx.to_kill.insert(pid);
        ctx.closed += 1;
        1
    }

    let mut ctx = Ctx {
        me,
        pid_names,
        protected,
        to_kill: HashSet::new(),
        closed: 0,
    };
    unsafe {
        EnumWindows(Some(enum_cb), &mut ctx as *mut Ctx as LPARAM);
    }

    if !ctx.to_kill.is_empty() {
        thread::sleep(Duration::from_secs(3));
        for pid in ctx.to_kill {
            kill_pid(pid);
        }
    }

    // Close always_close background processes
    if !req.always_close.is_empty() {
        let targets: HashSet<String> = req
            .always_close
            .iter()
            .map(|s| trim_exe(s))
            .filter(|s| !s.is_empty() && !ctx.protected.contains(s))
            .collect();
        for (pid, name) in snapshot_process_names() {
            if pid != me && targets.contains(&name) {
                kill_pid(pid);
                ctx.closed += 1;
            }
        }
    }

    log_info(&format!("Desktop cleaned, {} windows/programs closed", ctx.closed));
    ctx.closed
}

pub fn read_activity() -> ActivityPayload {
    use windows_sys::Win32::System::SystemInformation::GetTickCount;
    use windows_sys::Win32::UI::Input::KeyboardAndMouse::{GetLastInputInfo, LASTINPUTINFO};
    use windows_sys::Win32::UI::WindowsAndMessaging::{
        GetForegroundWindow, GetWindowTextW, GetWindowThreadProcessId,
    };

    let idle_seconds = unsafe {
        let mut info = LASTINPUTINFO {
            cbSize: std::mem::size_of::<LASTINPUTINFO>() as u32,
            dwTime: 0,
        };
        if GetLastInputInfo(&mut info) != 0 {
            GetTickCount().wrapping_sub(info.dwTime) / 1000
        } else {
            0
        }
    } as i32;

    let foreground_app = unsafe {
        let hwnd = GetForegroundWindow();
        if hwnd == 0 {
            None
        } else {
            let mut pid: u32 = 0;
            GetWindowThreadProcessId(hwnd, &mut pid);
            if pid == 0 || pid == std::process::id() {
                None
            } else {
                let names = snapshot_process_names();
                let name = names.get(&pid).cloned().unwrap_or_default();
                let mut title_buf = [0u16; 256];
                let n = GetWindowTextW(hwnd, title_buf.as_mut_ptr(), title_buf.len() as i32);
                let title = if n > 0 {
                    String::from_utf16_lossy(&title_buf[..n as usize]).trim().to_string()
                } else {
                    String::new()
                };
                if name.is_empty() && title.is_empty() {
                    None
                } else {
                    let full = if title.is_empty() {
                        name
                    } else {
                        format!("{name} — {title}")
                    };
                    Some(full.chars().take(80).collect())
                }
            }
        }
    };

    ActivityPayload {
        idle_seconds,
        foreground_app,
        disconnected: false,
    }
}

pub fn snapshot_process_names() -> HashMap<u32, String> {
    use windows_sys::Win32::Foundation::{CloseHandle, INVALID_HANDLE_VALUE};
    use windows_sys::Win32::System::Diagnostics::ToolHelp::{
        CreateToolhelp32Snapshot, Process32FirstW, Process32NextW, PROCESSENTRY32W,
        TH32CS_SNAPPROCESS,
    };

    let mut map = HashMap::new();
    unsafe {
        let snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if snap == INVALID_HANDLE_VALUE || snap == 0 {
            return map;
        }
        let mut entry: PROCESSENTRY32W = std::mem::zeroed();
        entry.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;
        if Process32FirstW(snap, &mut entry) != 0 {
            loop {
                let len = entry.szExeFile.iter().position(|&c| c == 0).unwrap_or(entry.szExeFile.len());
                let name = trim_exe(&String::from_utf16_lossy(&entry.szExeFile[..len]));
                map.insert(entry.th32ProcessID, name);
                if Process32NextW(snap, &mut entry) == 0 {
                    break;
                }
            }
        }
        CloseHandle(snap);
    }
    map
}

pub fn kill_pid(pid: u32) {
    use windows_sys::Win32::Foundation::CloseHandle;
    use windows_sys::Win32::System::Threading::{OpenProcess, TerminateProcess, PROCESS_TERMINATE};
    unsafe {
        let h = OpenProcess(PROCESS_TERMINATE, 0, pid);
        if h != 0 {
            TerminateProcess(h, 1);
            CloseHandle(h);
        }
    }
}

pub fn kill_by_name(target: &str) {
    let want = trim_exe(target);
    let me = std::process::id();
    for (pid, name) in snapshot_process_names() {
        if pid != me && name == want {
            kill_pid(pid);
        }
    }
}

fn trim_exe(name: &str) -> String {
    let lower = name.trim().to_ascii_lowercase();
    lower.strip_suffix(".exe").unwrap_or(&lower).to_string()
}

pub fn to_wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}
