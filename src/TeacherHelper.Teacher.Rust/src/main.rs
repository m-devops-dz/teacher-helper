#![windows_subsystem = "windows"]

mod beacon;
mod caster;
mod config;
mod crypto;
mod files;
mod protocol;
mod server;
mod ui;
mod viewer;

use std::collections::BTreeMap;
use std::sync::{Arc, Mutex};

use caster::ScreenCaster;
use config::{log_info, ClassFile, APP_VERSION};
use files::FileServer;
use protocol::{
    CleanPayload, Defaults, FileOfferPayload, HelpPayload, LockPayload, MsgType, Ports,
    PowerPayload, RunPayload, SharePayload, StudentState, ViewStartPayload,
};
use server::{ServerEvent, StudentSender};
use ui::{
    confirm_box, pick_files, post_refresh, prompt_text, run_teacher_ui, show_error,
    show_tray_balloon, RowSnapshot, UiSnapshot, CMD_CLEAN, CMD_CLEAR_HELP, CMD_LOCK, CMD_LOCK_TEXT,
    CMD_PASSWORD, CMD_REMOVE_OFFLINE, CMD_RESTART, CMD_RUN, CMD_SEND_FILE, CMD_SHARE_TOGGLE,
    CMD_SHUTDOWN, CMD_UNLOCK, CMD_WATCH, MAIN_CLASS_NAME, WM_SHOW_MAIN,
};
use viewer::StudentViewer;

struct StudentEntry {
    id: String,
    pc_name: String,
    user: String,
    ip: String,
    online: bool,
    wrong_password: bool,
    state: StudentState,
    activity: String,
    note: String,
    sender: Option<StudentSender>,
}

struct Classroom {
    students: BTreeMap<String, StudentEntry>,
    class_file: ClassFile,
    sharing: bool,
}

impl Classroom {
    fn snapshot(&self) -> UiSnapshot {
        let mut online = 0usize;
        let mut locked = 0usize;
        let mut viewing = 0usize;
        let mut rows = Vec::with_capacity(self.students.len());

        for s in self.students.values() {
            if s.online {
                online += 1;
                if s.state.locked {
                    locked += 1;
                }
                if s.state.viewing {
                    viewing += 1;
                }
            }
            let status = if s.wrong_password {
                "كلمة سر خاطئة!".to_string()
            } else if !s.online {
                "غير متصل".to_string()
            } else if s.state.help_raised {
                "يطلب المساعدة!".to_string()
            } else if s.state.viewing {
                match s.state.transport.as_deref() {
                    Some("multicast") => "مشاركة (بث جماعي)".to_string(),
                    Some("unicast") => "مشاركة (أحادي)".to_string(),
                    _ => "مشاركة الشاشة".to_string(),
                }
            } else if s.state.locked {
                "مقفل".to_string()
            } else {
                "متصل".to_string()
            };

            rows.push(RowSnapshot {
                id: s.id.clone(),
                pc_name: s.pc_name.clone(),
                user: s.user.clone(),
                ip: s.ip.clone(),
                status,
                activity: s.activity.clone(),
                note: s.note.clone(),
            });
        }

        let status_bar = format!(
            "متصلون: {online}  |  مقفلون: {locked}  |  مشاركة: {viewing}  |  كلمة سر القسم: {}  |  (عدم تحديد صف = تطبيق على الكل)",
            self.class_file.class_password
        );

        UiSnapshot {
            rows,
            sharing: self.sharing,
            status_bar,
        }
    }

    fn targets(&self, selected: &[String]) -> Vec<(String, StudentSender)> {
        self.students
            .values()
            .filter(|s| s.online && (selected.is_empty() || selected.contains(&s.id)))
            .filter_map(|s| s.sender.clone().map(|tx| (s.id.clone(), tx)))
            .collect()
    }
}

fn main() {
    if !acquire_single_instance() {
        return;
    }

    log_info(&format!("TeacherHelper.Teacher (Rust Win7 SP0) v{APP_VERSION} starting"));
    let class_file = ClassFile::load();
    let teacher_name = std::env::var("COMPUTERNAME").unwrap_or_else(|_| "Teacher".to_string());
    let class_key = Arc::new(Mutex::new(crypto::derive_class_key(&class_file.class_password)));

    let room = Arc::new(Mutex::new(Classroom {
        students: BTreeMap::new(),
        class_file,
        sharing: false,
    }));

    let caster = ScreenCaster::new();
    let file_server = FileServer::start();
    let viewer = StudentViewer::start();

    // Start UDP 47700 discovery beacon
    beacon::start_beacon(class_key.clone(), teacher_name.clone());

    // Start TCP 47701 control server
    {
        let room_srv = room.clone();
        server::start_server(class_key.clone(), teacher_name, move |ev| {
            let snap = {
                let mut g = room_srv.lock().unwrap();
                match ev {
                    ServerEvent::Connected { id, hello, sender } => {
                        let entry = g.students.entry(id.clone()).or_insert_with(|| StudentEntry {
                            id: id.clone(),
                            pc_name: hello.pc_name.clone(),
                            user: hello.user.clone(),
                            ip: hello.ip.clone(),
                            online: true,
                            wrong_password: false,
                            state: hello.state.clone(),
                            activity: String::new(),
                            note: String::new(),
                            sender: Some(sender.clone()),
                        });
                        entry.pc_name = hello.pc_name;
                        entry.user = hello.user;
                        entry.ip = hello.ip;
                        entry.online = true;
                        entry.wrong_password = false;
                        entry.state = hello.state;
                        entry.sender = Some(sender);
                        entry.note = format!("v{}", hello.version);
                    }
                    ServerEvent::Disconnected { id } => {
                        if let Some(s) = g.students.get_mut(&id) {
                            s.online = false;
                            s.sender = None;
                            s.state.viewing = false;
                        }
                    }
                    ServerEvent::WrongPassword { id, pc_name, user, ip } => {
                        let entry = g.students.entry(id.clone()).or_insert_with(|| StudentEntry {
                            id: id.clone(),
                            pc_name: pc_name.clone(),
                            user: user.clone(),
                            ip: ip.clone(),
                            online: false,
                            wrong_password: true,
                            state: StudentState::default(),
                            activity: String::new(),
                            note: String::new(),
                            sender: None,
                        });
                        entry.pc_name = pc_name;
                        entry.user = user;
                        entry.ip = ip;
                        entry.online = false;
                        entry.wrong_password = true;
                        entry.sender = None;
                        entry.note = "انقر يميناً على أيقونة التلميذ لإدخال كلمة السر".to_string();
                    }
                    ServerEvent::Status { id, state } => {
                        if let Some(s) = g.students.get_mut(&id) {
                            s.state = state;
                        }
                    }
                    ServerEvent::Activity { id, activity } => {
                        if let Some(s) = g.students.get_mut(&id) {
                            let app = activity.foreground_app.unwrap_or_default();
                            s.activity = if activity.idle_seconds >= 60 {
                                format!("خامل {} د ({app})", activity.idle_seconds / 60)
                            } else {
                                app
                            };
                        }
                    }
                    ServerEvent::Help { id, raised } => {
                        if let Some(s) = g.students.get_mut(&id) {
                            let was = s.state.help_raised;
                            s.state.help_raised = raised;
                            if raised && !was {
                                show_tray_balloon(
                                    "طلب مساعدة",
                                    &format!("التلميذ {} يطلب المساعدة", s.pc_name),
                                );
                            }
                        }
                    }
                    ServerEvent::Result { id, result } => {
                        if let Some(s) = g.students.get_mut(&id) {
                            s.note = match (result.ok, result.message) {
                                (true, Some(m)) => m,
                                (true, None) => format!("تم ({})", result.command),
                                (false, Some(m)) => format!("خطأ: {m}"),
                                (false, None) => format!("فشل ({})", result.command),
                            };
                        }
                    }
                    ServerEvent::FileProgress { id, progress } => {
                        if let Some(s) = g.students.get_mut(&id) {
                            s.note = if let Some(err) = progress.error {
                                format!("فشل الملف: {err}")
                            } else if progress.done {
                                "تم استلام الملف".to_string()
                            } else {
                                format!("إرسال ملف: {}%", progress.percent)
                            };
                        }
                    }
                }
                g.snapshot()
            };
            post_refresh(snap);
        });
    }

    let initial_snap = room.lock().unwrap().snapshot();

    let room_act = room.clone();
    let key_act = class_key.clone();
    let caster_act = caster.clone();
    let files_act = file_server.clone();
    let viewer_act = viewer.clone();

    let on_action = move |cmd: usize, selected: Vec<String>| {
        match cmd {
            CMD_LOCK => {
                let (targets, lock_text) = {
                    let g = room_act.lock().unwrap();
                    (g.targets(&selected), g.class_file.lock_text.clone())
                };
                let payload = LockPayload {
                    text: lock_text,
                    font_size: 64.0,
                    image_hash: None,
                };
                for (_, tx) in targets {
                    let _ = tx.send(MsgType::LOCK, Some(&payload));
                }
            }
            CMD_UNLOCK => {
                let targets = room_act.lock().unwrap().targets(&selected);
                for (_, tx) in targets {
                    let _ = tx.send::<()>(MsgType::UNLOCK, None);
                }
            }
            CMD_SHARE_TOGGLE => {
                if caster_act.is_running() {
                    caster_act.stop();
                    let targets = room_act.lock().unwrap().targets(&[]);
                    for (_, tx) in targets {
                        let _ = tx.send::<()>(MsgType::SHARE_STOP, None);
                    }
                    let snap = {
                        let mut g = room_act.lock().unwrap();
                        g.sharing = false;
                        g.snapshot()
                    };
                    post_refresh(snap);
                } else {
                    match caster_act.start() {
                        Ok((token, sw, sh)) => {
                            let targets = room_act.lock().unwrap().targets(&selected);
                            for (_, tx) in targets {
                                let payload = SharePayload {
                                    host: tx.local_ip.to_string(),
                                    relay_port: Ports::RELAY,
                                    multicast_group: Defaults::MULTICAST_GROUP.to_string(),
                                    multicast_port: Ports::MULTICAST,
                                    token: token.clone(),
                                    force_unicast: false,
                                    separate_cursor: false,
                                    screen_width: sw,
                                    screen_height: sh,
                                };
                                let _ = tx.send(MsgType::SHARE_START, Some(&payload));
                            }
                            let snap = {
                                let mut g = room_act.lock().unwrap();
                                g.sharing = true;
                                g.snapshot()
                            };
                            post_refresh(snap);
                        }
                        Err(e) => show_error(&e),
                    }
                }
            }
            CMD_WATCH => {
                let target = {
                    let g = room_act.lock().unwrap();
                    selected
                        .first()
                        .and_then(|id| g.students.get(id))
                        .filter(|s| s.online)
                        .and_then(|s| s.sender.clone().map(|tx| (s.id.clone(), s.pc_name.clone(), tx)))
                };
                let Some((sid, pc_name, tx)) = target else {
                    show_error("اختر تلميذاً متصلاً لمراقبة شاشته.");
                    return;
                };
                let room_stop = room_act.clone();
                match viewer_act.prepare(sid.clone(), pc_name, move |closed_id| {
                    let tx_opt = room_stop
                        .lock()
                        .unwrap()
                        .students
                        .get(&closed_id)
                        .and_then(|s| s.sender.clone());
                    if let Some(tx) = tx_opt {
                        let _ = tx.send::<()>(MsgType::VIEW_STOP, None);
                    }
                }) {
                    Ok(token) => {
                        let payload = ViewStartPayload {
                            host: tx.local_ip.to_string(),
                            port: Ports::VIEW,
                            token,
                            fps: 10,
                            max_height: 900,
                            bitrate_kbps: 1000,
                            show_notice: true,
                            allow_control: false,
                        };
                        let _ = tx.send(MsgType::VIEW_START, Some(&payload));
                    }
                    Err(e) => show_error(&e),
                }
            }
            CMD_SEND_FILE => {
                let paths = pick_files();
                if paths.is_empty() {
                    return;
                }
                match files_act.create_offer(&paths) {
                    Ok((id, token, files)) => {
                        let targets = room_act.lock().unwrap().targets(&selected);
                        for (_, tx) in targets {
                            let offer = FileOfferPayload {
                                id: id.clone(),
                                token: token.clone(),
                                host: tx.local_ip.to_string(),
                                port: Ports::FILES,
                                files: files.clone(),
                                destination: "desktop".to_string(),
                                overwrite: false,
                                close_users: false,
                            };
                            let _ = tx.send(MsgType::FILE_OFFER, Some(&offer));
                        }
                    }
                    Err(e) => show_error(&format!("تعذر تجهيز الملفات: {e}")),
                }
            }
            CMD_RUN => {
                let Some(input) = prompt_text(
                    "تشغيل رابط أو برنامج",
                    "أدخل رابطاً (https://...) أو اسم برنامج (مثل notepad.exe):",
                    "",
                ) else {
                    return;
                };
                let target = input.trim();
                if target.is_empty() {
                    return;
                }
                let kind = if target.starts_with("http://") || target.starts_with("https://") {
                    "url"
                } else {
                    "program"
                };
                let payload = RunPayload {
                    kind: kind.to_string(),
                    target: target.to_string(),
                    arguments: None,
                };
                let targets = room_act.lock().unwrap().targets(&selected);
                for (_, tx) in targets {
                    let _ = tx.send(MsgType::RUN, Some(&payload));
                }
            }
            CMD_CLEAN => {
                let targets = room_act.lock().unwrap().targets(&selected);
                let payload = CleanPayload::default();
                for (_, tx) in targets {
                    let _ = tx.send(MsgType::CLEAN, Some(&payload));
                }
            }
            CMD_CLEAR_HELP => {
                let targets = room_act.lock().unwrap().targets(&selected);
                let payload = HelpPayload { raised: false };
                for (_, tx) in targets {
                    let _ = tx.send(MsgType::HELP_REQUEST, Some(&payload));
                }
            }
            CMD_SHUTDOWN => {
                if !confirm_box("هل تريد إيقاف تشغيل الحواسيب المحددة (أو الكل)؟") {
                    return;
                }
                let targets = room_act.lock().unwrap().targets(&selected);
                let payload = PowerPayload {
                    action: "shutdown".to_string(),
                };
                for (_, tx) in targets {
                    let _ = tx.send(MsgType::POWER, Some(&payload));
                }
            }
            CMD_RESTART => {
                if !confirm_box("هل تريد إعادة تشغيل الحواسيب المحددة (أو الكل)؟") {
                    return;
                }
                let targets = room_act.lock().unwrap().targets(&selected);
                let payload = PowerPayload {
                    action: "restart".to_string(),
                };
                for (_, tx) in targets {
                    let _ = tx.send(MsgType::POWER, Some(&payload));
                }
            }
            CMD_PASSWORD => {
                let cur = room_act.lock().unwrap().class_file.class_password.clone();
                let Some(next) = prompt_text(
                    "كلمة سر القسم",
                    "أدخل كلمة سر القسم الجديدة:",
                    &cur,
                ) else {
                    return;
                };
                let next = next.trim().to_string();
                if next.is_empty() || next == cur {
                    return;
                }
                let new_key = crypto::derive_class_key(&next);
                *key_act.lock().unwrap() = new_key;
                let (snap, old_senders) = {
                    let mut g = room_act.lock().unwrap();
                    g.class_file.class_password = next;
                    if let Err(e) = g.class_file.save() {
                        show_error(&format!("تعذر حفظ كلمة السر: {e}"));
                    }
                    let txs: Vec<StudentSender> = g
                        .students
                        .values()
                        .filter_map(|s| s.sender.clone())
                        .collect();
                    (g.snapshot(), txs)
                };
                for tx in old_senders {
                    tx.close();
                }
                post_refresh(snap);
            }
            CMD_LOCK_TEXT => {
                let cur = room_act.lock().unwrap().class_file.lock_text.clone();
                let Some(next) = prompt_text(
                    "نص شاشة القفل",
                    "أدخل النص الذي يظهر عند قفل شاشات التلاميذ:",
                    &cur,
                ) else {
                    return;
                };
                let next = next.trim().to_string();
                if next.is_empty() || next == cur {
                    return;
                }
                let mut g = room_act.lock().unwrap();
                g.class_file.lock_text = next;
                if let Err(e) = g.class_file.save() {
                    show_error(&format!("تعذر حفظ نص القفل: {e}"));
                }
            }
            CMD_REMOVE_OFFLINE => {
                let snap = {
                    let mut g = room_act.lock().unwrap();
                    g.students.retain(|_, s| s.online);
                    g.snapshot()
                };
                post_refresh(snap);
            }
            _ => {}
        }
    };

    let room_close = room.clone();
    let caster_close = caster.clone();
    let on_close = move || {
        if caster_close.is_running() {
            caster_close.stop();
            let targets = room_close.lock().unwrap().targets(&[]);
            for (_, tx) in targets {
                let _ = tx.send::<()>(MsgType::SHARE_STOP, None);
            }
        }
    };

    run_teacher_ui(initial_snap, on_action, on_close);
}

fn acquire_single_instance() -> bool {
    use windows_sys::Win32::Foundation::{GetLastError, ERROR_ALREADY_EXISTS};
    use windows_sys::Win32::System::Threading::CreateMutexW;
    use windows_sys::Win32::UI::WindowsAndMessaging::{FindWindowW, PostMessageW};
    let name = config::to_wide("Local\\TeacherHelper.Teacher.Rust");
    unsafe {
        let h = CreateMutexW(std::ptr::null(), 1, name.as_ptr());
        if h != 0 && GetLastError() != ERROR_ALREADY_EXISTS {
            return true;
        }
        // Restore existing instance (even if minimized to system tray)
        let cls = config::to_wide(MAIN_CLASS_NAME);
        let existing = FindWindowW(cls.as_ptr(), std::ptr::null());
        if existing != 0 {
            PostMessageW(existing, WM_SHOW_MAIN, 0, 0);
        }
        false
    }
}
