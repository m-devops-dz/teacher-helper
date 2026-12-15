use serde::Serialize;
use std::io::{self, Read, Write};
use std::net::{IpAddr, Ipv4Addr, SocketAddrV4, TcpListener, TcpStream};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;

use crate::config::{log_error, log_info};
use crate::crypto;
use crate::protocol::{
    ActivityPayload, ChallengePayload, Envelope, FileProgressPayload, HelloPayload, HelpPayload,
    MsgType, Ports, ResultPayload, StudentFileSendPayload, StudentState, ThumbnailPayload,
};

const MAX_FRAME: usize = 32 * 1024 * 1024;
const RECEIVE_TIMEOUT: Duration = Duration::from_secs(20);

struct SendState {
    stream: TcpStream,
    session_key: Option<[u8; 32]>,
    send_seq: i64,
}

#[derive(Clone)]
pub struct StudentSender {
    state: Arc<Mutex<SendState>>,
    /// Same socket, apart from `state`: closing never waits for a send that is stuck.
    socket: Arc<TcpStream>,
    pub local_ip: Ipv4Addr,
}

impl StudentSender {
    pub fn send<T: Serialize>(&self, msg_type: &str, payload: Option<&T>) -> io::Result<()> {
        let p = match payload {
            Some(v) => serde_json::to_string(v).map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))?,
            None => "{}".to_string(),
        };
        let mut st = self.state.lock().map_err(|_| io::Error::new(io::ErrorKind::Other, "lock poisoned"))?;
        let mut env = Envelope {
            t: msg_type.to_string(),
            s: 0,
            p,
            n: None,
            h: None,
        };
        if let Some(key) = st.session_key {
            st.send_seq += 1;
            env.s = st.send_seq;
            env.h = Some(sign_envelope(&key, "T", &env));
        }
        let body = serde_json::to_vec(&env).map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))?;
        let len = (body.len() as u32).to_le_bytes();
        let mut frame = Vec::with_capacity(4 + body.len());
        frame.extend_from_slice(&len);
        frame.extend_from_slice(&body);
        st.stream.write_all(&frame)?;
        st.stream.flush()
    }

    pub fn close(&self) {
        let _ = self.socket.shutdown(std::net::Shutdown::Both);
    }
}

pub enum ServerEvent {
    Connected {
        id: String,
        /// Number of this connection: a PC that reconnects has two for a while, until the dead one times out.
        conn: u64,
        hello: HelloPayload,
        sender: StudentSender,
    },
    Disconnected {
        id: String,
        conn: u64,
    },
    WrongPassword {
        id: String,
        pc_name: String,
        user: String,
        ip: String,
    },
    Status {
        id: String,
        state: StudentState,
    },
    Activity {
        id: String,
        activity: ActivityPayload,
    },
    Help {
        id: String,
        raised: bool,
    },
    Result {
        id: String,
        result: ResultPayload,
    },
    FileProgress {
        id: String,
        progress: FileProgressPayload,
    },
    Thumbnail {
        id: String,
        jpeg_b64: String,
    },
    StudentFileSend {
        id: String,
        req: StudentFileSendPayload,
    },
}

pub fn start_server<F>(class_key: Arc<Mutex<[u8; 32]>>, teacher_name: String, on_event: F)
where
    F: Fn(ServerEvent) + Send + Sync + 'static,
{
    let on_event = Arc::new(on_event);
    thread::Builder::new()
        .name("control-server".into())
        .spawn(move || {
            let addr = SocketAddrV4::new(Ipv4Addr::UNSPECIFIED, Ports::CONTROL);
            let listener = match TcpListener::bind(addr) {
                Ok(l) => l,
                Err(e) => {
                    log_error(&format!("TCP bind {} failed: {e}", Ports::CONTROL));
                    return;
                }
            };
            log_info(&format!("Listening for students on TCP {}", Ports::CONTROL));
            for stream in listener.incoming().flatten() {
                let key = *class_key.lock().unwrap();
                let tname = teacher_name.clone();
                let cb = on_event.clone();
                thread::Builder::new()
                    .name("student-conn".into())
                    .spawn(move || {
                        if let Err(e) = handle_client(stream, key, &tname, &*cb) {
                            log_info(&format!("Student connection ended: {e}"));
                        }
                    })
                    .ok();
            }
        })
        .ok();
}

fn handle_client<F>(
    mut reader: TcpStream,
    class_key: [u8; 32],
    teacher_name: &str,
    on_event: &F,
) -> io::Result<()>
where
    F: Fn(ServerEvent),
{
    let _ = reader.set_nodelay(true);
    let peer_ip = match reader.peer_addr()?.ip() {
        IpAddr::V4(v4) => v4.to_string(),
        IpAddr::V6(v6) => v6.to_string(),
    };
    let local_ip = match reader.local_addr()?.ip() {
        IpAddr::V4(v4) => v4,
        IpAddr::V6(_) => Ipv4Addr::LOCALHOST,
    };

    let writer = reader.try_clone()?;
    writer.set_write_timeout(Some(Duration::from_secs(10)))?;
    let sender = StudentSender {
        state: Arc::new(Mutex::new(SendState {
            stream: writer,
            session_key: None,
            send_seq: 0,
        })),
        socket: Arc::new(reader.try_clone()?),
        local_ip,
    };

    // 1) Send unsigned challenge
    let teacher_nonce = crypto::new_nonce();
    sender.send(
        MsgType::CHALLENGE,
        Some(&ChallengePayload {
            nonce: teacher_nonce.clone(),
            teacher_name: teacher_name.to_string(),
        }),
    )?;

    // 2) Receive HELLO
    let env = receive_raw(&mut reader, Duration::from_secs(10))?;
    if env.t != MsgType::HELLO {
        return Err(io::Error::new(io::ErrorKind::InvalidData, "Expected hello"));
    }
    let hello: HelloPayload = env
        .data()
        .map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))?;
    let student_id = make_student_id(&hello, &peer_ip);

    let student_nonce = env.n.as_deref().unwrap_or("");
    let session_key = crypto::hmac_sha256(&class_key, &format!("session|{teacher_nonce}|{student_nonce}"));
    let expected_sig = sign_envelope(&session_key, "S", &env);
    if env.s != 1 || !crypto::same_text(env.h.as_deref(), Some(&expected_sig)) {
        log_info(&format!("Denied {} ({peer_ip}): wrong class password", hello.pc_name));
        let _ = sender.send::<()>(MsgType::DENIED, None);
        on_event(ServerEvent::WrongPassword {
            id: student_id,
            pc_name: if hello.pc_name.is_empty() { peer_ip.clone() } else { hello.pc_name },
            user: hello.user,
            ip: if hello.ip.is_empty() { peer_ip } else { hello.ip },
        });
        return Ok(());
    }

    // 3) Establish session & send first signed PING
    sender.state.lock().unwrap().session_key = Some(session_key);
    sender.send::<()>(MsgType::PING, None)?;

    log_info(&format!("Student connected: {} ({}) [{}]", hello.pc_name, hello.user, peer_ip));
    static NEXT_CONN: AtomicU64 = AtomicU64::new(1);
    let conn = NEXT_CONN.fetch_add(1, Ordering::Relaxed);
    on_event(ServerEvent::Connected {
        id: student_id.clone(),
        conn,
        hello,
        sender: sender.clone(),
    });

    // 4) Background ping thread every 5s
    let alive = Arc::new(AtomicBool::new(true));
    let alive_p = alive.clone();
    let ping_tx = sender.clone();
    thread::Builder::new()
        .name("student-ping".into())
        .spawn(move || {
            while alive_p.load(Ordering::Relaxed) {
                thread::sleep(Duration::from_secs(5));
                if !alive_p.load(Ordering::Relaxed) {
                    break;
                }
                if ping_tx.send::<()>(MsgType::PING, None).is_err() {
                    break;
                }
            }
        })
        .ok();

    // 5) Receive loop
    let mut recv_seq = env.s;
    let res = loop {
        let msg = match receive_raw(&mut reader, RECEIVE_TIMEOUT) {
            Ok(m) => m,
            Err(e) => break Err(e),
        };
        if msg.s <= recv_seq {
            break Err(io::Error::new(io::ErrorKind::InvalidData, "Replayed message"));
        }
        let expected = sign_envelope(&session_key, "S", &msg);
        if !crypto::same_text(msg.h.as_deref(), Some(&expected)) {
            break Err(io::Error::new(io::ErrorKind::PermissionDenied, "Bad student signature"));
        }
        recv_seq = msg.s;

        match msg.t.as_str() {
            MsgType::PONG => {}
            MsgType::STATUS => {
                if let Ok(state) = msg.data::<StudentState>() {
                    on_event(ServerEvent::Status {
                        id: student_id.clone(),
                        state,
                    });
                }
            }
            MsgType::ACTIVITY => {
                if let Ok(activity) = msg.data::<ActivityPayload>() {
                    on_event(ServerEvent::Activity {
                        id: student_id.clone(),
                        activity,
                    });
                }
            }
            MsgType::HELP_REQUEST => {
                if let Ok(h) = msg.data::<HelpPayload>() {
                    on_event(ServerEvent::Help {
                        id: student_id.clone(),
                        raised: h.raised,
                    });
                }
            }
            MsgType::RESULT => {
                if let Ok(result) = msg.data::<ResultPayload>() {
                    on_event(ServerEvent::Result {
                        id: student_id.clone(),
                        result,
                    });
                }
            }
            MsgType::FILE_PROGRESS => {
                if let Ok(progress) = msg.data::<FileProgressPayload>() {
                    on_event(ServerEvent::FileProgress {
                        id: student_id.clone(),
                        progress,
                    });
                }
            }
            MsgType::STUDENT_FILE_SEND => {
                if let Ok(req) = msg.data::<StudentFileSendPayload>() {
                    on_event(ServerEvent::StudentFileSend {
                        id: student_id.clone(),
                        req,
                    });
                }
            }
            MsgType::THUMBNAIL => {
                if let Ok(thumb) = msg.data::<ThumbnailPayload>() {
                    if !thumb.data.is_empty() {
                        on_event(ServerEvent::Thumbnail {
                            id: student_id.clone(),
                            jpeg_b64: thumb.data,
                        });
                    }
                }
            }
            _ => {}
        }
    };

    alive.store(false, Ordering::Relaxed);
    on_event(ServerEvent::Disconnected { id: student_id, conn });
    res
}

fn make_student_id(hello: &HelloPayload, peer_ip: &str) -> String {
    if !hello.mac.is_empty() {
        format!("{}|{}", hello.mac.to_uppercase(), hello.user.to_lowercase())
    } else if !hello.pc_name.is_empty() {
        format!("{}|{}", hello.pc_name.to_uppercase(), hello.user.to_lowercase())
    } else {
        peer_ip.to_string()
    }
}

fn receive_raw(stream: &mut TcpStream, timeout: Duration) -> io::Result<Envelope> {
    stream.set_read_timeout(Some(timeout))?;
    let mut header = [0u8; 4];
    stream.read_exact(&mut header)?;
    let len = i32::from_le_bytes(header);
    if len <= 0 || (len as usize) > MAX_FRAME {
        return Err(io::Error::new(io::ErrorKind::InvalidData, format!("Bad frame length {len}")));
    }
    let mut body = vec![0u8; len as usize];
    stream.read_exact(&mut body)?;
    serde_json::from_slice(&body).map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))
}

pub fn sign_envelope(session_key: &[u8; 32], dir: &str, env: &Envelope) -> String {
    let n = env.n.as_deref().unwrap_or("");
    let data = format!("{dir}|{}|{}|{n}|{}", env.s, env.t, env.p);
    crypto::hmac_base64(session_key, &data)
}
