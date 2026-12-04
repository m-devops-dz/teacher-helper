#![windows_subsystem = "windows"]

mod beacon;
mod caster;
mod config;
mod crypto;
mod files;
mod protocol;
mod server;
mod thumbs;
mod ui;
mod viewer;

use std::collections::BTreeMap;
use std::sync::{Arc, Mutex};

use caster::ScreenCaster;
use config::{log_info, ClassFile, APP_VERSION};
use files::FileServer;
use protocol::{
    CleanPayload, Defaults, FileOfferPayload, HelpPayload, LockPayload, MsgType, Ports,
    PowerPayload, RunPayload, SharePayload, StudentFileAckPayload, StudentFileDonePayload,
    StudentState, ThumbStartPayload, ViewStartPayload,
};
use server::{ServerEvent, StudentSender};
use ui::{
    confirm_box, is_grid_mode, pick_files, play_notify_sound, post_refresh, prompt_share_settings,
    prompt_text, run_teacher_ui, set_allow_student_files, set_grid_mode, show_error,
    show_tray_balloon, update_thumbnail, RowSnapshot, ShareQualitySettings, UiSnapshot, CMD_CLEAN,
    CMD_CLEAR_HELP, CMD_CLEAR_SENT_FILES, CMD_LOCK, CMD_LOCK_TEXT, CMD_OPEN_STUDENT_FILES,
    CMD_PASSWORD, CMD_REMOVE_OFFLINE, CMD_RESTART, CMD_RUN, CMD_SEND_FILE, CMD_SHARE_SETTINGS,
    CMD_SHARE_TOGGLE, CMD_SHUTDOWN, CMD_STUDENT_FILES_MAX_MB, CMD_TOGGLE_STUDENT_FILES,
    CMD_TOGGLE_VIEW, CMD_UNLOCK, CMD_WATCH, CMD_WATCH_CONTROL, MAIN_CLASS_NAME, WM_SHOW_MAIN,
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
    files_sent_count: usize,
    files_sent_names: Vec<String>,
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
        let mut sent_pcs = 0usize;
        let any_sent = self.students.values().any(|s| s.files_sent_count > 0);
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
            if s.files_sent_count > 0 {
                sent_pcs += 1;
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

            let note = if s.files_sent_count > 0 && !s.note.starts_with("يرسل") {
                let preview: Vec<&str> = s.files_sent_names.iter().take(2).map(|x| x.as_str()).collect();
                if s.files_sent_names.len() > 2 {
                    format!("✓ أرسل ({}): {} (+{})", s.files_sent_count, preview.join("، "), s.files_sent_names.len() - 2)
                } else {
                    format!("✓ أرسل ({}): {}", s.files_sent_count, preview.join("، "))
                }
            } else if any_sent && s.online && s.files_sent_count == 0 && (s.note.is_empty() || s.note.starts_with('v')) {
                "⏳ لم يرسل بعد".to_string()
            } else {
                s.note.clone()
            };

            rows.push(RowSnapshot {
                id: s.id.clone(),
                pc_name: s.pc_name.clone(),
                user: s.user.clone(),
                ip: s.ip.clone(),
                status,
                activity: s.activity.clone(),
                note,
            });
        }

        let files_summary = if any_sent {
            let total_active = self.students.values().filter(|s| s.online || s.files_sent_count > 0).count();
            format!("  |  ملفات: {sent_pcs}/{total_active}")
        } else {
            String::new()
        };

        let status_bar = format!(
            "متصلون: {online}  |  مقفلون: {locked}  |  مشاركة: {viewing}{files_summary}  |  البث: {}p @{}fps {}k{}  |  كلمة السر: {}",
            self.class_file.share_max_height,
            self.class_file.share_fps,
            self.class_file.share_bitrate_kbps,
            if self.class_file.share_force_unicast { " (Unicast)" } else { "" },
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
    set_allow_student_files(class_file.allow_student_files);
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
        let fs_srv = file_server.clone();
        server::start_server(class_key.clone(), teacher_name, move |ev| {
            if let ServerEvent::Thumbnail { id, jpeg_b64 } = ev {
                update_thumbnail(&id, &jpeg_b64);
                return;
            }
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
                            files_sent_count: 0,
                            files_sent_names: Vec::new(),
                            sender: Some(sender.clone()),
                        });
                        entry.pc_name = hello.pc_name;
                        entry.user = hello.user;
                        entry.ip = hello.ip;
                        entry.online = true;
                        entry.wrong_password = false;
                        entry.state = hello.state;
                        entry.sender = Some(sender.clone());
                        entry.note = format!("v{}", hello.version);
                        if is_grid_mode() {
                            let tp = ThumbStartPayload {
                                width: 320,
                                interval_ms: 3000,
                            };
                            let _ = sender.send(MsgType::THUMB_START, Some(&tp));
                        }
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
                            files_sent_count: 0,
                            files_sent_names: Vec::new(),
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
                    ServerEvent::Thumbnail { .. } => {}
                    ServerEvent::StudentFileSend { id, req } => {
                        let allow_files = g.class_file.allow_student_files;
                        let max_mb = g.class_file.student_files_max_mb;
                        let base_dir = g.class_file.effective_student_files_folder();
                        if let Some(s) = g.students.get_mut(&id) {
                            let sender_opt = s.sender.clone();
                            let reject = |err: &str| {
                                if let Some(ref tx) = sender_opt {
                                    let ack = StudentFileAckPayload {
                                        id: req.id.clone(),
                                        accepted: false,
                                        token: String::new(),
                                        port: Ports::FILES,
                                        error: Some(err.to_string()),
                                    };
                                    let _ = tx.send(MsgType::STUDENT_FILE_ACK, Some(&ack));
                                }
                            };
                            if req.id.trim().is_empty() || req.files.is_empty() {
                                reject("لم تُحدَّد أي ملفات");
                            } else if !allow_files {
                                reject("الأستاذ أوقف استقبال الملفات حالياً");
                            } else if req.files.iter().any(|f| f.size < 0) {
                                reject("بيانات الملف غير صالحة");
                            } else {
                                let total: i64 = req.files.iter().map(|f| f.size).sum();
                                if max_mb > 0 && total > (max_mb as i64) * 1024 * 1024 {
                                    reject(&format!(
                                        "حجم الملفات ({:.1} م.ب) يتجاوز الحد المسموح ({max_mb} م.ب)",
                                        total as f64 / 1048576.0
                                    ));
                                } else if let Some(tx) = sender_opt {
                                    let folder_label = if s.user.is_empty() {
                                        s.pc_name.clone()
                                    } else {
                                        format!("{} - {}", s.pc_name, s.user)
                                    };
                                    let student_dir = base_dir
                                        .join(today_folder_name())
                                        .join(safe_folder_name(&folder_label));
                                    s.note = "يرسل ملفات للأستاذ...".to_string();

                                    let room_p = room_srv.clone();
                                    let sid_p = id.clone();
                                    let room_d = room_srv.clone();
                                    let sid_d = id.clone();
                                    let req_id_d = req.id.clone();
                                    let pc_label_d = folder_label.clone();

                                    let token = fs_srv.accept_upload(
                                        req.id.clone(),
                                        student_dir,
                                        req.files.clone(),
                                        move |pct| {
                                            let snap = {
                                                let mut rg = room_p.lock().unwrap();
                                                if let Some(st) = rg.students.get_mut(&sid_p) {
                                                    if !st.note.starts_with('✓') {
                                                        st.note = format!("يرسل للأستاذ {pct}%");
                                                    }
                                                }
                                                rg.snapshot()
                                            };
                                            post_refresh(snap);
                                        },
                                        move |ok, error, saved| {
                                            let snap = {
                                                let mut rg = room_d.lock().unwrap();
                                                if let Some(st) = rg.students.get_mut(&sid_d) {
                                                    if let Some(ref stx) = st.sender {
                                                        let done_msg = StudentFileDonePayload {
                                                            id: req_id_d.clone(),
                                                            ok,
                                                            error: error.clone(),
                                                            saved_count: saved.len() as i32,
                                                        };
                                                        let _ = stx.send(
                                                            MsgType::STUDENT_FILE_DONE,
                                                            Some(&done_msg),
                                                        );
                                                    }
                                                    if ok {
                                                        st.files_sent_count += saved.len();
                                                        for p in &saved {
                                                            if let Some(n) = p.file_name().and_then(|x| x.to_str()) {
                                                                st.files_sent_names.push(n.to_string());
                                                            }
                                                        }
                                                        st.note = format!("✓ أرسل {} ملف", saved.len());
                                                        let names: Vec<String> = saved
                                                            .iter()
                                                            .take(3)
                                                            .filter_map(|p| {
                                                                p.file_name()
                                                                    .and_then(|n| n.to_str())
                                                                    .map(|x| x.to_string())
                                                            })
                                                            .collect();
                                                        let mut body = format!(
                                                            "من {pc_label_d}:\n{}",
                                                            names.join("، ")
                                                        );
                                                        if saved.len() > 3 {
                                                            body.push_str(&format!(
                                                                " (+{})",
                                                                saved.len() - 3
                                                            ));
                                                        }
                                                        play_notify_sound();
                                                        show_tray_balloon("ملفات من تلميذ", &body);
                                                    } else {
                                                        st.note = format!(
                                                            "فشل استلام ملفات: {}",
                                                            error.as_deref().unwrap_or("خطأ غير معروف")
                                                        );
                                                    }
                                                }
                                                rg.snapshot()
                                            };
                                            post_refresh(snap);
                                        },
                                    );

                                    let ack = StudentFileAckPayload {
                                        id: req.id,
                                        accepted: true,
                                        token,
                                        port: Ports::FILES,
                                        error: None,
                                    };
                                    let _ = tx.send(MsgType::STUDENT_FILE_ACK, Some(&ack));
                                }
                            }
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
                    let (fps, max_h, br, force_uni) = {
                        let g = room_act.lock().unwrap();
                        (
                            g.class_file.share_fps,
                            g.class_file.share_max_height,
                            g.class_file.share_bitrate_kbps,
                            g.class_file.share_force_unicast,
                        )
                    };
                    match caster_act.start(fps, max_h, br) {
                        Ok((token, sw, sh)) => {
                            let targets = room_act.lock().unwrap().targets(&selected);
                            for (_, tx) in targets {
                                let payload = SharePayload {
                                    host: tx.local_ip.to_string(),
                                    relay_port: Ports::RELAY,
                                    multicast_group: Defaults::MULTICAST_GROUP.to_string(),
                                    multicast_port: Ports::MULTICAST,
                                    token: token.clone(),
                                    force_unicast: force_uni,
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
            CMD_WATCH | CMD_WATCH_CONTROL => {
                let start_control = cmd == CMD_WATCH_CONTROL;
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
                let tx_input = tx.clone();
                let room_stop = room_act.clone();
                match viewer_act.prepare(
                    sid.clone(),
                    pc_name,
                    start_control,
                    move |inp| {
                        let _ = tx_input.send(MsgType::INPUT, Some(&inp));
                    },
                    move |closed_id| {
                        let tx_opt = room_stop
                            .lock()
                            .unwrap()
                            .students
                            .get(&closed_id)
                            .and_then(|s| s.sender.clone());
                        if let Some(tx) = tx_opt {
                            let _ = tx.send::<()>(MsgType::VIEW_STOP, None);
                        }
                    },
                ) {
                    Ok(token) => {
                        let payload = ViewStartPayload {
                            host: tx.local_ip.to_string(),
                            port: Ports::VIEW,
                            token,
                            fps: 10,
                            max_height: 900,
                            bitrate_kbps: 1000,
                            show_notice: true,
                            allow_control: true,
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
            CMD_TOGGLE_VIEW => {
                let next = !is_grid_mode();
                set_grid_mode(next);
                let targets = room_act.lock().unwrap().targets(&[]);
                if next {
                    let tp = ThumbStartPayload {
                        width: 320,
                        interval_ms: 3000,
                    };
                    for (_, tx) in targets {
                        let _ = tx.send(MsgType::THUMB_START, Some(&tp));
                    }
                } else {
                    for (_, tx) in targets {
                        let _ = tx.send::<()>(MsgType::THUMB_STOP, None);
                    }
                }
            }
            CMD_SHARE_SETTINGS => {
                let cur = {
                    let g = room_act.lock().unwrap();
                    ShareQualitySettings {
                        fps: g.class_file.share_fps,
                        max_height: g.class_file.share_max_height,
                        bitrate_kbps: g.class_file.share_bitrate_kbps,
                        force_unicast: g.class_file.share_force_unicast,
                    }
                };
                let Some(next) = prompt_share_settings(cur) else {
                    return;
                };
                let snap = {
                    let mut g = room_act.lock().unwrap();
                    g.class_file.share_fps = next.fps;
                    g.class_file.share_max_height = next.max_height;
                    g.class_file.share_bitrate_kbps = next.bitrate_kbps;
                    g.class_file.share_force_unicast = next.force_unicast;
                    if let Err(e) = g.class_file.save() {
                        show_error(&format!("تعذر حفظ إعدادات البث: {e}"));
                    }
                    g.snapshot()
                };
                post_refresh(snap);
            }
            CMD_TOGGLE_STUDENT_FILES => {
                let mut g = room_act.lock().unwrap();
                let next = !g.class_file.allow_student_files;
                g.class_file.allow_student_files = next;
                set_allow_student_files(next);
                if let Err(e) = g.class_file.save() {
                    show_error(&format!("تعذر حفظ الإعدادات: {e}"));
                }
            }
            CMD_OPEN_STUDENT_FILES => {
                let dir = {
                    let g = room_act.lock().unwrap();
                    let base = g.class_file.effective_student_files_folder();
                    let today = base.join(today_folder_name());
                    if selected.len() == 1 {
                        if let Some(s) = g.students.get(&selected[0]) {
                            let label = if s.user.is_empty() {
                                s.pc_name.clone()
                            } else {
                                format!("{} - {}", s.pc_name, s.user)
                            };
                            let sub_today = today.join(safe_folder_name(&label));
                            let sub_base = base.join(safe_folder_name(&label));
                            if sub_today.exists() {
                                sub_today
                            } else if sub_base.exists() {
                                sub_base
                            } else if today.exists() {
                                today
                            } else {
                                base
                            }
                        } else if today.exists() {
                            today
                        } else {
                            base
                        }
                    } else if today.exists() {
                        today
                    } else {
                        base
                    }
                };
                let _ = std::fs::create_dir_all(&dir);
                let _ = std::process::Command::new("explorer.exe").arg(&dir).spawn();
            }
            CMD_CLEAR_SENT_FILES => {
                let snap = {
                    let mut g = room_act.lock().unwrap();
                    for s in g.students.values_mut() {
                        s.files_sent_count = 0;
                        s.files_sent_names.clear();
                        if s.note.starts_with('✓') || s.note.starts_with('⏳') {
                            s.note.clear();
                        }
                    }
                    g.snapshot()
                };
                post_refresh(snap);
            }
            CMD_STUDENT_FILES_MAX_MB => {
                let cur = room_act.lock().unwrap().class_file.student_files_max_mb;
                let Some(input) = prompt_text(
                    "الحد الأقصى لحجم الإرسال",
                    "أدخل الحد الأقصى بالميغابايت لكل إرسال من التلميذ (0 = بدون حد):",
                    &cur.to_string(),
                ) else {
                    return;
                };
                let Ok(val) = input.trim().parse::<i32>() else {
                    show_error("أدخل رقماً صحيحاً.");
                    return;
                };
                if val < 0 {
                    show_error("القيمة يجب أن تكون 0 أو أكبر.");
                    return;
                }
                let mut g = room_act.lock().unwrap();
                g.class_file.student_files_max_mb = val;
                if let Err(e) = g.class_file.save() {
                    show_error(&format!("تعذر حفظ الإعدادات: {e}"));
                }
            }
            _ => {}
        }
    };

    let room_close = room.clone();
    let caster_close = caster.clone();
    let on_close = move || {
        let targets = room_close.lock().unwrap().targets(&[]);
        if caster_close.is_running() {
            caster_close.stop();
            for (_, tx) in &targets {
                let _ = tx.send::<()>(MsgType::SHARE_STOP, None);
            }
        }
        if is_grid_mode() {
            for (_, tx) in &targets {
                let _ = tx.send::<()>(MsgType::THUMB_STOP, None);
            }
        }
    };

    run_teacher_ui(initial_snap, on_action, on_close);
}

fn today_folder_name() -> String {
    #[repr(C)]
    struct SystemTime {
        w_year: u16,
        w_month: u16,
        w_day_of_week: u16,
        w_day: u16,
        w_hour: u16,
        w_minute: u16,
        w_second: u16,
        w_milliseconds: u16,
    }
    #[link(name = "kernel32")]
    extern "system" {
        fn GetLocalTime(lp_system_time: *mut SystemTime);
    }
    let mut st: SystemTime = unsafe { std::mem::zeroed() };
    unsafe { GetLocalTime(&mut st) };
    format!("{:04}-{:02}-{:02}", st.w_year, st.w_month, st.w_day)
}

fn safe_folder_name(name: &str) -> String {
    let cleaned: String = name
        .trim()
        .chars()
        .map(|c| match c {
            '<' | '>' | ':' | '"' | '/' | '\\' | '|' | '?' | '*' => '_',
            c if c.is_control() => '_',
            c => c,
        })
        .collect();
    let trimmed = cleaned.trim().trim_matches('.');
    if trimmed.is_empty() {
        "Student".to_string()
    } else {
        trimmed.to_string()
    }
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
