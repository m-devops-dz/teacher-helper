#![windows_subsystem = "windows"]

mod actions;
mod channel;
mod config;
mod crypto;
mod files;
mod input;
mod link;
mod protocol;
mod share;
mod thumbs;
mod ui;
mod watch;

use std::net::Ipv4Addr;
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;

use channel::ChannelSender;
use config::{log_error, log_info, ClassFile, LocalState, StudentConfig, APP_VERSION};
use files::FileReceiver;
use link::{LinkEvent, TeacherLink};
use protocol::{
    CleanPayload, Envelope, FileOfferPayload, HelpPayload, InputPayload, LockImagePayload,
    LockPayload, MsgType, PointerPayload, PowerPayload, ResultPayload, RunPayload, SharePayload,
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
    sender: Option<ChannelSender>,
    local_state: LocalState,
}

fn main() {
    // Single-instance check per user session
    if !acquire_single_instance() {
        return;
    }

    log_info(&format!("TeacherHelper.Student (Rust Win7 SP0) v{APP_VERSION} starting"));
    let class_file = ClassFile::load();
    let student_cfg = StudentConfig::load();
    let local_state = LocalState::load();

    let state = Arc::new(Mutex::new(AppState {
        locked: false,
        help_raised: false,
        allow_control: false,
        sender: None,
        local_state,
    }));

    let state_for_share = state.clone();
    let share = ScreenShare::new(student_cfg.clone(), move || {
        // Send updated viewing/transport state to teacher
        if let Some(tx) = state_for_share.lock().unwrap().sender.clone() {
            let _ = tx;
        }
    });

    let thumbs = ThumbnailSender::new();
    let watcher = ScreenSender::new();
    let file_rx = FileReceiver::new();

    // Build StudentState snapshot for Hello and Status updates
    let build_state = {
        let st = state.clone();
        let sh = share.clone();
        move || -> StudentState {
            let g = st.lock().unwrap();
            let (sw, sh_px) = primary_screen_size();
            StudentState {
                locked: g.locked,
                viewing: sh.is_viewing(),
                lock_image_hash: g.local_state.lock_image_hash.clone(),
                transport: sh.transport(),
                help_raised: g.help_raised,
                screen_width: sw,
                screen_height: sh_px,
                ..Default::default()
            }
        }
    };

    // Start ActivityMonitor background thread (every 10s, reports idle/foreground changes)
    {
        let st = state.clone();
        thread::Builder::new()
            .name("activity".into())
            .spawn(move || {
                const IDLE_STEPS: [i32; 5] = [60, 180, 300, 600, 1200];
                let mut last_step = -1i32;
                let mut last_app: Option<String> = None;
                loop {
                    thread::sleep(Duration::from_secs(10));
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
    {
        let st = state.clone();
        let sh = share.clone();
        let th = thumbs.clone();
        let wa = watcher.clone();
        let fr = file_rx.clone();
        let bs = build_state.clone();
        let bs_events = build_state.clone();

        TeacherLink::start(class_file, bs, move |event| match event {
            LinkEvent::Connected {
                teacher_ip: _,
                teacher_name,
                sender,
            } => {
                st.lock().unwrap().sender = Some(sender.clone());
                post_ui(UiCommand::SetStatus {
                    text: format!("متصل بـ {teacher_name}"),
                    connected: true,
                });
                let act = actions::read_activity();
                let _ = sender.send(MsgType::ACTIVITY, Some(&act), None);
            }
            LinkEvent::Disconnected => {
                st.lock().unwrap().sender = None;
                th.stop();
                wa.stop();
                post_ui(UiCommand::HidePointer);
                post_ui(UiCommand::SetStatus {
                    text: "غير متصل بالأستاذ".to_string(),
                    connected: false,
                });
            }
            LinkEvent::Rejected { teacher_name } => {
                post_ui(UiCommand::SetStatus {
                    text: format!("كلمة سر القسم غير مطابقة ({teacher_name})"),
                    connected: false,
                });
            }
            LinkEvent::Command {
                env,
                teacher_ip,
                sender,
            } => {
                handle_command(env, teacher_ip, sender, &st, &sh, &th, &wa, &fr, &bs_events);
            }
        });
    }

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

    let sh_exit = share.clone();
    let th_exit = thumbs.clone();
    let wa_exit = watcher.clone();
    let on_exit = move || {
        sh_exit.stop();
        th_exit.stop();
        wa_exit.stop();
        ui::request_quit();
    };

    ui::run_ui_loop(on_help, on_exit);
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
    build_state: &F,
) where
    F: Fn() -> StudentState,
{
    let mut send_status = false;

    match env.t.as_str() {
        MsgType::LOCK => {
            if let Ok(p) = env.data::<LockPayload>() {
                state.lock().unwrap().locked = true;
                post_ui(UiCommand::Lock(p));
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
                        let mut g = state.lock().unwrap();
                        g.local_state.lock_image_hash = Some(p.hash);
                        g.local_state.save();
                        send_status = true;
                    }
                }
            }
        }
        MsgType::SHARE_START => {
            if let Ok(p) = env.data::<SharePayload>() {
                if share.start(p, teacher_ip) {
                    post_ui(UiCommand::SetInputBlock { active: true });
                } else {
                    reply(&tx, MsgType::SHARE_START, false, Some("ffplay.exe غير موجود"));
                }
                send_status = true;
            }
        }
        MsgType::SHARE_STOP => {
            share.stop();
            let still_locked = state.lock().unwrap().locked;
            post_ui(UiCommand::SetInputBlock { active: still_locked });
            send_status = true;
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
