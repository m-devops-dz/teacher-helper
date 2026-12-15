#![windows_subsystem = "windows"]

mod actions;
mod channel;
mod config;
mod crypto;
mod files;
mod input;
mod link;
mod protocol;
mod sendto;
mod share;
mod thumbs;
mod ui;
mod watch;

use std::net::Ipv4Addr;
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::{Duration, Instant};

use channel::ChannelSender;
use config::{log_error, log_info, ClassFile, LocalState, StudentConfig, APP_NAME, APP_VERSION};
use files::{FileReceiver, FileSender};
use link::{LinkEvent, TeacherLink};
use protocol::{
    CleanPayload, CursorShapePayload, Envelope, FileOfferPayload, HelpPayload, InputPayload,
    LockImagePayload, LockPayload, MsgType, PointerPayload, PowerPayload, ResultPayload,
    RunPayload, ShareCursorPayload, SharePayload, StudentFileAckPayload, StudentFileDonePayload,
    StudentState, ThumbStartPayload, ViewStartPayload,
};
use share::ScreenShare;
use thumbs::ThumbnailSender;
use ui::{post_ui, UiCommand};
use watch::{primary_screen_size, ScreenSender};

struct AppState {
    locked: bool,
    help_raised: bool,
    allow_control: bool,
    password_rejected: bool,
    desired_lock_image_hash: Option<String>,
    sender: Option<ChannelSender>,
    teacher_ip: Option<Ipv4Addr>,
    local_state: LocalState,
    disconnected_since: Option<Instant>,
}

fn snapshot_state(g: &AppState, viewing: bool, transport: Option<String>) -> StudentState {
    let (sw, sh_px) = primary_screen_size();
    let lock_image_hash = if config::lock_image_path().exists() {
        g.local_state.lock_image_hash.clone()
    } else {
        None
    };
    StudentState {
        locked: g.locked,
        viewing,
        lock_image_hash,
        transport,
        help_raised: g.help_raised,
        screen_width: sw,
        screen_height: sh_px,
        ..Default::default()
    }
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    if args.get(1).map(|s| s.as_str()) == Some("--clear-sendto") {
        sendto::remove_shortcut();
        return;
    }
    if args.get(1).map(|s| s.as_str()) == Some("--send-to") {
        sendto::forward_to_running(&args[2..]);
        return;
    }

    // Single-instance check per user session
    if !acquire_single_instance() {
        return;
    }

    if let Ok(exe) = std::env::current_exe() {
        sendto::ensure_shortcut(&exe);
    }

    keep_awake();
    log_info(&format!("TeacherHelper.Student (Rust Win7 SP0) v{APP_VERSION} starting"));
    let class_file = ClassFile::load();
    let student_cfg = StudentConfig::load();
    let local_state = LocalState::load();
    let class_shared = Arc::new(Mutex::new(class_file.clone()));
    let auto_unlock_minutes = student_cfg.auto_unlock_minutes;

    let state = Arc::new(Mutex::new(AppState {
        locked: false,
        help_raised: false,
        allow_control: false,
        password_rejected: false,
        desired_lock_image_hash: None,
        sender: None,
        teacher_ip: None,
        local_state,
        disconnected_since: Some(Instant::now()),
    }));

    let state_for_share = state.clone();
    let share = ScreenShare::new(student_cfg.clone(), move |viewing, transport| {
        // Send updated viewing/transport state to teacher immediately (the video has started to arrive)
        let (tx, snap) = {
            let g = state_for_share.lock().unwrap();
            (g.sender.clone(), snapshot_state(&g, viewing, transport))
        };
        if let Some(tx) = tx {
            let _ = tx.send(MsgType::STATUS, Some(&snap), None);
        }
    });

    let thumbs = ThumbnailSender::new();
    let watcher = ScreenSender::new();
    let file_rx = FileReceiver::new();
    let file_tx = FileSender::new();

    let _ipc_guard = {
        let st_ipc = state.clone();
        let ftx_ipc = file_tx.clone();
        sendto::start_ipc_server(move |paths| {
            let (tip, tx) = {
                let g = st_ipc.lock().unwrap();
                (g.teacher_ip, g.sender.clone())
            };
            ftx_ipc.start_send(&paths, tip, tx)
        })
    };

    // Build StudentState snapshot for Hello and Status updates
    let build_state = {
        let st = state.clone();
        let sh = share.clone();
        move || -> StudentState {
            let g = st.lock().unwrap();
            snapshot_state(&g, sh.is_viewing(), sh.transport())
        }
    };

    // Start ActivityMonitor & Auto-Unlock background thread (ticks every 10s)
    {
        let st = state.clone();
        let sh = share.clone();
        thread::Builder::new()
            .name("activity".into())
            .spawn(move || {
                const IDLE_STEPS: [i32; 5] = [60, 180, 300, 600, 1200];
                let mut last_step = -1i32;
                let mut last_app: Option<String> = None;
                loop {
                    thread::sleep(Duration::from_secs(10));

                    // Auto-unlock safety timer if disconnected for too long
                    if auto_unlock_minutes > 0 {
                        let limit = Duration::from_secs((auto_unlock_minutes as u64) * 60);
                        let should_unlock = {
                            let mut g = st.lock().unwrap();
                            let timed_out = g
                                .disconnected_since
                                .map(|t| t.elapsed() >= limit)
                                .unwrap_or(false);
                            if timed_out && (g.locked || sh.is_viewing()) {
                                g.locked = false;
                                true
                            } else {
                                false
                            }
                        };
                        if should_unlock {
                            log_info(&format!(
                                "Auto-unlocking after {auto_unlock_minutes} min without teacher connection"
                            ));
                            sh.stop();
                            post_ui(UiCommand::SetViewing { viewing: false });
                            post_ui(UiCommand::ShareCursorEnd);
                            post_ui(UiCommand::Unlock);
                            post_ui(UiCommand::SetInputBlock { active: false });
                        }
                    }

                    let tx = st.lock().unwrap().sender.clone();
                    let Some(tx) = tx else { continue };
                    let act = actions::read_activity();
                    let step = IDLE_STEPS.iter().filter(|&&s| act.idle_seconds >= s).count() as i32;
                    if step != last_step || act.foreground_app != last_app {
                        last_step = step;
                        last_app = act.foreground_app.clone();
                        let _ = tx.send(MsgType::ACTIVITY, Some(&act), None);
                    }
                }
            })
            .ok();
    }

    // Start TeacherLink (UDP 47700 discovery + TCP 47701 control channel)
    let link_ctrl = {
        let st = state.clone();
        let sh = share.clone();
        let th = thumbs.clone();
        let wa = watcher.clone();
        let fr = file_rx.clone();
        let ftx = file_tx.clone();
        let bs = build_state.clone();
        let bs_events = build_state.clone();

        TeacherLink::start(class_file, bs, move |event| match event {
            LinkEvent::Connected {
                teacher_ip,
                teacher_name,
                sender,
            } => {
                {
                    let mut g = st.lock().unwrap();
                    g.sender = Some(sender.clone());
                    g.teacher_ip = Some(teacher_ip);
                    g.disconnected_since = None;
                    g.password_rejected = false;
                }
                post_ui(UiCommand::SetPasswordFix { visible: false });
                post_ui(UiCommand::SetStatus {
                    text: format!("متصل بـ {teacher_name}"),
                    connected: true,
                });
                let act = actions::read_activity();
                let _ = sender.send(MsgType::ACTIVITY, Some(&act), None);
            }
            LinkEvent::Disconnected => {
                {
                    let mut g = st.lock().unwrap();
                    g.sender = None;
                    g.teacher_ip = None;
                    if g.disconnected_since.is_none() {
                        g.disconnected_since = Some(Instant::now());
                    }
                }
                th.stop();
                wa.stop();
                post_ui(UiCommand::HidePointer);
                post_ui(UiCommand::SetStatus {
                    text: "غير متصل بالأستاذ".to_string(),
                    connected: false,
                });
            }
            LinkEvent::Rejected { teacher_name } => {
                st.lock().unwrap().password_rejected = true;
                post_ui(UiCommand::SetPasswordFix { visible: true });
                post_ui(UiCommand::SetStatus {
                    text: format!("كلمة سر القسم تختلف عن الأستاذ «{teacher_name}»"),
                    connected: false,
                });
            }
            LinkEvent::Command {
                env,
                teacher_ip,
                sender,
            } => {
                handle_command(env, teacher_ip, sender, &st, &sh, &th, &wa, &fr, &ftx, &bs_events);
            }
        })
    };

    // Run Win32 UI message loop on main thread
    let st_help = state.clone();
    let on_help = move || {
        let (raised, tx) = {
            let mut g = st_help.lock().unwrap();
            g.help_raised = !g.help_raised;
            (g.help_raised, g.sender.clone())
        };
        post_ui(UiCommand::SetHelp { raised });
        if let Some(tx) = tx {
            let _ = tx.send(MsgType::HELP_REQUEST, Some(&HelpPayload { raised }), None);
        }
    };

    let st_pwd = state.clone();
    let cls_pwd = class_shared.clone();
    let link_pwd = link_ctrl.clone();
    let on_password_fix = move || {
        if !st_pwd.lock().unwrap().password_rejected {
            return;
        }
        let Some(entered) = ui::prompt_password(
            "كلمة سر القسم",
            "اكتب كلمة سر القسم كما هي في برنامج الأستاذ:",
        ) else {
            return;
        };
        if entered.is_empty() {
            return;
        }
        if link_pwd.matches_teacher(&entered) == Some(false) {
            ui::show_error_box(APP_NAME, "هذه ليست كلمة سر الأستاذ.");
            return;
        }
        {
            let mut cls = cls_pwd.lock().unwrap();
            cls.class_password = entered.clone();
            if let Err(e) = cls.save() {
                log_error(&format!("Saving class password failed: {e}"));
                ui::show_error_box(APP_NAME, &format!("تعذر حفظ كلمة السر: {e}"));
                return;
            }
        }
        log_info("Class password updated from tray password-fix");
        st_pwd.lock().unwrap().password_rejected = false;
        post_ui(UiCommand::SetPasswordFix { visible: false });
        post_ui(UiCommand::SetStatus {
            text: "جارٍ الاتصال بالأستاذ...".to_string(),
            connected: false,
        });
        link_pwd.set_key(crypto::derive_class_key(&entered));
    };

    let cls_exit = class_shared.clone();
    let sh_exit = share.clone();
    let th_exit = thumbs.clone();
    let wa_exit = watcher.clone();
    let on_exit = move || {
        let Some(entered) = ui::prompt_password(
            &format!("{APP_NAME} — خروج"),
            "أدخل كلمة سر القسم لإيقاف البرنامج:",
        ) else {
            return;
        };
        let expected = cls_exit.lock().unwrap().class_password.clone();
        if !crypto::same_text(Some(entered.as_str()), Some(expected.as_str())) {
            ui::show_error_box(APP_NAME, "كلمة السر غير صحيحة.");
            return;
        }
        sh_exit.stop();
        th_exit.stop();
        wa_exit.stop();
        ui::request_quit();
    };

    let st_send = state.clone();
    let ftx_ui = file_tx.clone();
    let on_send_file = move || {
        let (tip, tx) = {
            let g = st_send.lock().unwrap();
            (g.teacher_ip, g.sender.clone())
        };
        if tip.is_none() || tx.is_none() {
            ui::show_error_box(APP_NAME, "غير متصل بالأستاذ حالياً — تأكد من الاتصال ثم أعد المحاولة.");
            return;
        }
        let paths = ui::pick_files();
        if paths.is_empty() {
            return;
        }
        if let Some(err) = ftx_ui.start_send(&paths, tip, tx) {
            ui::show_error_box(APP_NAME, &err);
        }
    };

    ui::run_ui_loop(on_help, on_send_file, on_password_fix, on_exit);
}

#[allow(clippy::too_many_arguments)]
fn handle_command<F>(
    env: Envelope,
    teacher_ip: Ipv4Addr,
    tx: ChannelSender,
    state: &Arc<Mutex<AppState>>,
    share: &ScreenShare,
    thumbs: &ThumbnailSender,
    watcher: &ScreenSender,
    file_rx: &FileReceiver,
    file_tx: &FileSender,
    build_state: &F,
) where
    F: Fn() -> StudentState,
{
    let mut send_status = false;

    match env.t.as_str() {
        MsgType::LOCK => {
            if let Ok(p) = env.data::<LockPayload>() {
                let use_image = {
                    let mut g = state.lock().unwrap();
                    g.locked = true;
                    g.desired_lock_image_hash = p.image_hash.clone();
                    p.image_hash.is_some()
                        && p.image_hash == g.local_state.lock_image_hash
                        && config::lock_image_path().exists()
                };
                post_ui(UiCommand::Lock {
                    payload: p,
                    use_image,
                });
                post_ui(UiCommand::SetInputBlock { active: true });
                send_status = true;
            }
        }
        MsgType::UNLOCK => {
            state.lock().unwrap().locked = false;
            post_ui(UiCommand::Unlock);
            let still_viewing = share.is_viewing();
            post_ui(UiCommand::SetInputBlock { active: still_viewing });
            send_status = true;
        }
        MsgType::LOCK_IMAGE => {
            if let Ok(p) = env.data::<LockImagePayload>() {
                use base64::engine::general_purpose::STANDARD as B64;
                use base64::Engine;
                if let Ok(bytes) = B64.decode(&p.data) {
                    let path = config::lock_image_path();
                    if let Some(parent) = path.parent() {
                        let _ = std::fs::create_dir_all(parent);
                    }
                    if std::fs::write(&path, bytes).is_ok() {
                        let enable_if_locked = {
                            let mut g = state.lock().unwrap();
                            g.local_state.lock_image_hash = Some(p.hash.clone());
                            g.local_state.save();
                            g.desired_lock_image_hash.as_deref() == Some(p.hash.as_str())
                        };
                        post_ui(UiCommand::ReloadLockImage { enable_if_locked });
                        send_status = true;
                    }
                }
            }
        }
        MsgType::SHARE_START => {
            if let Ok(p) = env.data::<SharePayload>() {
                let separate_cursor = p.separate_cursor;
                let tw = p.screen_width;
                let th = p.screen_height;
                let is_rdp = p.rdp_invitation.as_deref().map_or(false, |s| !s.is_empty());
                let started = if is_rdp {
                    share.stop(); // an earlier share, if any
                    Err("النسخة الخفيفة لا تدعم عرض الشاشة عبر RDP: اختر طريقة الفيديو".to_string())
                } else {
                    share.start(p, teacher_ip)
                };
                if let Err(e) = started {
                    // No picture: the student must not stay with a blocked mouse and keyboard.
                    post_ui(UiCommand::ShareCursorEnd);
                    post_ui(UiCommand::SetViewing { viewing: false });
                    let still_locked = state.lock().unwrap().locked;
                    post_ui(UiCommand::SetInputBlock { active: still_locked });
                    reply(&tx, MsgType::SHARE_START, false, Some(&e));
                } else {
                    post_ui(UiCommand::SetViewing { viewing: true });
                    post_ui(UiCommand::SetInputBlock { active: true });
                    if separate_cursor {
                        post_ui(UiCommand::ShareCursorBegin {
                            teacher_w: tw,
                            teacher_h: th,
                        });
                    } else {
                        post_ui(UiCommand::ShareCursorEnd);
                    }
                }
                send_status = true;
            }
        }
        MsgType::SHARE_STOP => {
            share.stop();
            post_ui(UiCommand::ShareCursorEnd);
            post_ui(UiCommand::SetViewing { viewing: false });
            let still_locked = state.lock().unwrap().locked;
            post_ui(UiCommand::SetInputBlock { active: still_locked });
            send_status = true;
        }
        MsgType::SHARE_CURSOR_SHAPE => {
            if let Ok(p) = env.data::<CursorShapePayload>() {
                post_ui(UiCommand::ShareCursorShape(p));
            }
        }
        MsgType::SHARE_CURSOR => {
            if share.is_viewing() {
                if let Ok(p) = env.data::<ShareCursorPayload>() {
                    post_ui(UiCommand::ShareCursor(p));
                }
            }
        }
        MsgType::THUMB_START => {
            if let Ok(p) = env.data::<ThumbStartPayload>() {
                let sh = share.clone();
                let tx_t = tx.clone();
                thumbs.start(
                    p,
                    move || sh.is_viewing(),
                    move |thumb| {
                        let _ = tx_t.send(MsgType::THUMBNAIL, Some(&thumb), None);
                    },
                );
            }
        }
        MsgType::THUMB_STOP => {
            thumbs.stop();
        }
        MsgType::VIEW_START => {
            if let Ok(p) = env.data::<ViewStartPayload>() {
                let allow = p.allow_control;
                state.lock().unwrap().allow_control = allow;
                post_ui(UiCommand::SetAllowInjected { allow });
                if let Err(e) = watcher.start(p, teacher_ip) {
                    log_error(&format!("ViewStart failed: {e}"));
                    reply(&tx, MsgType::VIEW_START, false, Some(&e));
                }
            }
        }
        MsgType::VIEW_STOP => {
            watcher.stop();
            state.lock().unwrap().allow_control = false;
            post_ui(UiCommand::SetAllowInjected { allow: false });
            post_ui(UiCommand::HidePointer);
        }
        MsgType::POINTER => {
            if watcher.is_sending() {
                if let Ok(p) = env.data::<PointerPayload>() {
                    post_ui(UiCommand::Pointer(p));
                }
            }
        }
        MsgType::INPUT => {
            if let Ok(p) = env.data::<InputPayload>() {
                if p.kind == "control" {
                    state.lock().unwrap().allow_control = p.on;
                    post_ui(UiCommand::SetAllowInjected { allow: p.on });
                } else if state.lock().unwrap().allow_control {
                    input::apply_input(&p);
                }
            }
        }
        MsgType::FILE_OFFER => {
            if let Ok(p) = env.data::<FileOfferPayload>() {
                let tx_f = tx.clone();
                file_rx.receive(p, teacher_ip, move |prog| {
                    let _ = tx_f.send(MsgType::FILE_PROGRESS, Some(&prog), None);
                });
            }
        }
        MsgType::STUDENT_FILE_ACK => {
            if let Ok(p) = env.data::<StudentFileAckPayload>() {
                file_tx.on_ack(p);
            }
        }
        MsgType::STUDENT_FILE_DONE => {
            if let Ok(p) = env.data::<StudentFileDonePayload>() {
                file_tx.on_done(p);
            }
        }
        MsgType::RUN => {
            if let Ok(p) = env.data::<RunPayload>() {
                match actions::run_action(&p) {
                    Ok(()) => reply(&tx, MsgType::RUN, true, None),
                    Err(e) => reply(&tx, MsgType::RUN, false, Some(&e)),
                }
            }
        }
        MsgType::POWER => {
            if let Ok(p) = env.data::<PowerPayload>() {
                reply(&tx, MsgType::POWER, true, None);
                thread::spawn(move || {
                    if let Err(e) = actions::power_action(&p) {
                        log_error(&format!("Power failed: {e}"));
                    }
                });
            }
        }
        MsgType::CLEAN => {
            if let Ok(p) = env.data::<CleanPayload>() {
                let tx_c = tx.clone();
                thread::spawn(move || {
                    let n = actions::clean_desktop(&p);
                    reply(&tx_c, MsgType::CLEAN, true, Some(&format!("أُغلق {n}")));
                });
            }
        }
        MsgType::HELP_REQUEST => {
            if let Ok(p) = env.data::<HelpPayload>() {
                state.lock().unwrap().help_raised = p.raised;
                post_ui(UiCommand::SetHelp { raised: p.raised });
                send_status = true;
            }
        }
        other if MsgType::is_full_version_only(other) => {
            log_info(&format!("Refused '{other}': full student program only"));
            reply(&tx, other, false, Some("النسخة الخفيفة من برنامج التلميذ لا تدعم هذه الميزة"));
        }
        other => {
            log_info(&format!("Ignoring unsupported command in minimal Rust agent: {other}"));
        }
    }

    if send_status {
        let st = build_state();
        let _ = tx.send(MsgType::STATUS, Some(&st), None);
    }
}

fn reply(tx: &ChannelSender, cmd: &str, ok: bool, msg: Option<&str>) {
    let _ = tx.send(
        MsgType::RESULT,
        Some(&ResultPayload {
            command: cmd.to_string(),
            ok,
            message: msg.map(|s| s.to_string()),
        }),
        None,
    );
}

fn acquire_single_instance() -> bool {
    use windows_sys::Win32::Foundation::{GetLastError, ERROR_ALREADY_EXISTS};
    use windows_sys::Win32::System::Threading::CreateMutexW;
    let name = actions::to_wide("Local\\TeacherHelper.Student");
    unsafe {
        let h = CreateMutexW(std::ptr::null(), 1, name.as_ptr());
        h != 0 && GetLastError() != ERROR_ALREADY_EXISTS
    }
}

/// Prevents the lab PC from sleeping or turning off the display during class.
fn keep_awake() {
    const ES_SYSTEM_REQUIRED: u32 = 0x00000001;
    const ES_DISPLAY_REQUIRED: u32 = 0x00000002;
    const ES_CONTINUOUS: u32 = 0x80000000;
    #[link(name = "kernel32")]
    extern "system" {
        fn SetThreadExecutionState(esFlags: u32) -> u32;
    }
    unsafe {
        SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
    }
}
