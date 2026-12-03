use std::net::{IpAddr, Ipv4Addr, SocketAddr, SocketAddrV4, TcpStream, ToSocketAddrs, UdpSocket};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::{Duration, Instant};

use crate::channel::{read_beacon, read_beacon_unverified, ChannelSender, SecureChannel};
use crate::config::{log_error, log_info, ClassFile, APP_VERSION};
use crate::crypto;
use crate::protocol::{ChallengePayload, Envelope, HelloPayload, MsgType, Ports, StudentState};

const RECEIVE_TIMEOUT: Duration = Duration::from_secs(20);

pub enum LinkEvent {
    Connected {
        teacher_ip: Ipv4Addr,
        teacher_name: String,
        sender: ChannelSender,
    },
    Disconnected,
    Rejected {
        teacher_name: String,
    },
    Command {
        env: Envelope,
        teacher_ip: Ipv4Addr,
        sender: ChannelSender,
    },
}

struct Discovered {
    ip: Ipv4Addr,
    port: u16,
    seen: Instant,
}

struct ForeignDiscovered {
    ip: Ipv4Addr,
    port: u16,
    beacon_bytes: Vec<u8>,
    seen: Instant,
}

#[derive(Default)]
struct DiscoveryState {
    matched: Option<Discovered>,
    last_matched: Option<Instant>,
    foreign: Option<ForeignDiscovered>,
}

/// Live control handle for `TeacherLink` (used by the tray password-fix flow).
#[derive(Clone)]
pub struct LinkControl {
    class_key: Arc<Mutex<[u8; 32]>>,
    discovered: Arc<Mutex<DiscoveryState>>,
    retry_now: Arc<AtomicBool>,
}

impl LinkControl {
    /// Checks a candidate class password against the last foreign teacher's signed beacon.
    /// Returns `Some(true)` if it matches, `Some(false)` if it doesn't, or `None` if no beacon was heard.
    pub fn matches_teacher(&self, password: &str) -> Option<bool> {
        let bytes = self
            .discovered
            .lock()
            .ok()
            .and_then(|d| d.foreign.as_ref().map(|f| f.beacon_bytes.clone()))?;
        let candidate_key = crypto::derive_class_key(password);
        Some(read_beacon(&bytes, &candidate_key).is_some())
    }

    /// Replaces the active class key and wakes up the connection loop immediately.
    pub fn set_key(&self, new_key: [u8; 32]) {
        if let Ok(mut k) = self.class_key.lock() {
            *k = new_key;
        }
        if let Ok(mut d) = self.discovered.lock() {
            // If we have a foreign teacher whose beacon matches the new key, promote it immediately!
            let promoted = d.foreign.as_ref().and_then(|f| {
                read_beacon(&f.beacon_bytes, &new_key).map(|(port, _)| Discovered {
                    ip: f.ip,
                    port,
                    seen: Instant::now(),
                })
            });
            d.matched = promoted;
            if d.matched.is_some() {
                d.last_matched = Some(Instant::now());
            }
            d.foreign = None;
        }
        self.retry_now.store(true, Ordering::SeqCst);
    }
}

pub struct TeacherLink;

impl TeacherLink {
    pub fn start<F, S>(cls: ClassFile, build_state: S, on_event: F) -> LinkControl
    where
        F: Fn(LinkEvent) + Send + Sync + 'static,
        S: Fn() -> StudentState + Send + Sync + 'static,
    {
        let class_key = Arc::new(Mutex::new(crypto::derive_class_key(&cls.class_password)));
        let fixed_host = cls.teacher_host.and_then(|s| {
            let t = s.trim().to_string();
            if t.is_empty() { None } else { Some(t) }
        });
        let discovered: Arc<Mutex<DiscoveryState>> = Arc::new(Mutex::new(DiscoveryState::default()));
        let retry_now = Arc::new(AtomicBool::new(false));

        // 1) UDP discovery listener (port 47700) — also runs with fixed_host so password-fix can verify beacons
        {
            let key_d = class_key.clone();
            let disc = discovered.clone();
            let has_fixed = fixed_host.is_some();
            thread::Builder::new()
                .name("discovery".into())
                .spawn(move || discovery_loop(key_d, disc, has_fixed))
                .ok();
        }

        // 2) TCP control connection loop (port 47701)
        let on_event = Arc::new(on_event);
        let build_state = Arc::new(build_state);
        {
            let key_c = class_key.clone();
            let disc_c = discovered.clone();
            let retry_c = retry_now.clone();
            thread::Builder::new()
                .name("control-link".into())
                .spawn(move || connect_loop(key_c, fixed_host, disc_c, retry_c, build_state, on_event))
                .ok();
        }

        LinkControl {
            class_key,
            discovered,
            retry_now,
        }
    }
}

fn discovery_loop(
    class_key: Arc<Mutex<[u8; 32]>>,
    discovered: Arc<Mutex<DiscoveryState>>,
    has_fixed_host: bool,
) {
    loop {
        match UdpSocket::bind(SocketAddrV4::new(Ipv4Addr::UNSPECIFIED, Ports::DISCOVERY)) {
            Ok(sock) => {
                log_info(&format!("Listening for teacher beacons on UDP {}", Ports::DISCOVERY));
                let mut buf = [0u8; 2048];
                loop {
                    match sock.recv_from(&mut buf) {
                        Ok((n, SocketAddr::V4(src))) => {
                            let key = *class_key.lock().unwrap();
                            if let Some((port, _name)) = read_beacon(&buf[..n], &key) {
                                let now = Instant::now();
                                if let Ok(mut d) = discovered.lock() {
                                    d.last_matched = Some(now);
                                    if !has_fixed_host {
                                        d.matched = Some(Discovered {
                                            ip: *src.ip(),
                                            port,
                                            seen: now,
                                        });
                                    }
                                }
                            } else if let Some((port, _name)) = read_beacon_unverified(&buf[..n]) {
                                if let Ok(mut d) = discovered.lock() {
                                    d.foreign = Some(ForeignDiscovered {
                                        ip: *src.ip(),
                                        port,
                                        beacon_bytes: buf[..n].to_vec(),
                                        seen: Instant::now(),
                                    });
                                }
                            }
                        }
                        Ok(_) => {}
                        Err(e) => {
                            log_error(&format!("UDP recv error: {e}"));
                            break;
                        }
                    }
                }
            }
            Err(e) => {
                log_error(&format!("UDP bind {} failed: {e}", Ports::DISCOVERY));
            }
        }
        thread::sleep(Duration::from_secs(3));
    }
}

fn connect_loop<F, S>(
    class_key: Arc<Mutex<[u8; 32]>>,
    fixed_host: Option<String>,
    discovered: Arc<Mutex<DiscoveryState>>,
    retry_now: Arc<AtomicBool>,
    build_state: Arc<S>,
    on_event: Arc<F>,
) where
    F: Fn(LinkEvent) + Send + Sync + 'static,
    S: Fn() -> StudentState + Send + Sync + 'static,
{
    loop {
        let target = resolve_teacher(&fixed_host, &discovered);
        let Some((ip, port)) = target else {
            thread::sleep(Duration::from_millis(500));
            continue;
        };

        let key = *class_key.lock().unwrap();
        let mut rejected = false;
        let mut was_connected = false;
        match run_session(ip, port, key, &*build_state, &*on_event, &mut was_connected) {
            Ok(accepted) => {
                rejected = !accepted;
            }
            Err(e) => {
                if was_connected {
                    log_info(&format!("Session with teacher {ip}:{port} ended: {e}"));
                }
            }
        }

        // Only emit Disconnected if we had actually established a session (never overwrite Rejected).
        if was_connected {
            on_event(LinkEvent::Disconnected);
        }

        // Wait for a fresh beacon if teacher IP changed.
        if fixed_host.is_none() {
            if let Ok(mut d) = discovered.lock() {
                d.matched = None;
            }
        }

        let wait_ms = if rejected { 30_000 } else { 2_000 };
        let mut waited = 0;
        while waited < wait_ms && !retry_now.load(Ordering::SeqCst) {
            thread::sleep(Duration::from_millis(500));
            waited += 500;
        }
        retry_now.store(false, Ordering::SeqCst);
    }
}

fn resolve_teacher(
    fixed_host: &Option<String>,
    discovered: &Arc<Mutex<DiscoveryState>>,
) -> Option<(Ipv4Addr, u16)> {
    if let Some(host) = fixed_host {
        if let Ok(ip) = host.parse::<Ipv4Addr>() {
            return Some((ip, Ports::CONTROL));
        }
        if let Ok(addrs) = (host.as_str(), Ports::CONTROL).to_socket_addrs() {
            for a in addrs {
                if let SocketAddr::V4(v4) = a {
                    return Some((*v4.ip(), Ports::CONTROL));
                }
            }
        }
        return None;
    }
    let guard = discovered.lock().ok()?;
    if let Some(ref d) = guard.matched {
        if d.seen.elapsed() <= Duration::from_secs(15) {
            return Some((d.ip, d.port));
        }
    }
    // Foreign teacher fallback (matching C# TeacherLink.ForeignTeacher):
    // only connect if no matching teacher was heard in the last 10s, so the teacher's dashboard
    // can show this PC as "wrong password".
    if let Some(ref f) = guard.foreign {
        let recent_match = guard
            .last_matched
            .map(|t| t.elapsed() <= Duration::from_secs(10))
            .unwrap_or(false);
        if !recent_match && f.seen.elapsed() <= Duration::from_secs(10) {
            return Some((f.ip, f.port));
        }
    }
    None
}

fn run_session<F, S>(
    host: Ipv4Addr,
    port: u16,
    class_key: [u8; 32],
    build_state: &S,
    on_event: &F,
    was_connected: &mut bool,
) -> std::io::Result<bool>
where
    F: Fn(LinkEvent),
    S: Fn() -> StudentState,
{
    let addr = SocketAddr::V4(SocketAddrV4::new(host, port));
    let tcp = TcpStream::connect_timeout(&addr, Duration::from_secs(5))?;
    let _ = tcp.set_nodelay(true);
    let local_ip = match tcp.local_addr()?.ip() {
        IpAddr::V4(v4) => v4.to_string(),
        IpAddr::V6(v6) => v6.to_string(),
    };

    let mut ch = SecureChannel::new(tcp, class_key)?;
    let challenge = ch.receive_raw(Duration::from_secs(10))?;
    if challenge.t != MsgType::CHALLENGE {
        return Err(std::io::Error::new(std::io::ErrorKind::InvalidData, "Expected challenge"));
    }
    let cp: ChallengePayload = challenge
        .data()
        .map_err(|e| std::io::Error::new(std::io::ErrorKind::InvalidData, e))?;

    let student_nonce = crypto::new_nonce();
    ch.establish_session(&cp.nonce, &student_nonce);

    let hello = HelloPayload {
        pc_name: std::env::var("COMPUTERNAME").unwrap_or_else(|_| "PC".to_string()),
        user: std::env::var("USERNAME").unwrap_or_else(|_| "Student".to_string()),
        ip: local_ip.clone(),
        mac: local_mac_for_ip(&local_ip),
        version: APP_VERSION.to_string(),
        state: build_state(),
        session: current_session_id(),
        pid: std::process::id() as i32,
        admin: Some("none".to_string()),
        admin_key_id: None,
    };
    ch.send(MsgType::HELLO, Some(&hello), Some(student_nonce))?;

    let first = ch.receive_raw(RECEIVE_TIMEOUT)?;
    if first.t == MsgType::DENIED {
        log_info(&format!("Teacher {} ({host}) refused our class password", cp.teacher_name));
        on_event(LinkEvent::Rejected {
            teacher_name: cp.teacher_name,
        });
        return Ok(false);
    }
    ch.verify(&first)?;

    let sender = ch.sender();
    *was_connected = true;
    log_info(&format!("Connected to teacher {} ({host})", cp.teacher_name));
    on_event(LinkEvent::Connected {
        teacher_ip: host,
        teacher_name: cp.teacher_name,
        sender: sender.clone(),
    });

    let mut next = first;
    loop {
        if next.t == MsgType::PING {
            ch.send::<()>(MsgType::PONG, None, None)?;
        } else if next.t == MsgType::DUPLICATE {
            log_info("Another seat of this PC is already connected; retrying later");
            return Ok(false);
        } else {
            on_event(LinkEvent::Command {
                env: next,
                teacher_ip: host,
                sender: sender.clone(),
            });
        }
        next = ch.receive(RECEIVE_TIMEOUT)?;
    }
}

fn current_session_id() -> i32 {
    #[link(name = "kernel32")]
    extern "system" {
        fn ProcessIdToSessionId(dwProcessId: u32, pSessionId: *mut u32) -> i32;
    }
    let mut sid: u32 = 0;
    unsafe {
        ProcessIdToSessionId(std::process::id(), &mut sid);
    }
    sid as i32
}

/// Best-effort MAC address lookup via GetAdaptersInfo (available since Windows 2000 / Win7 SP0).
fn local_mac_for_ip(local_ip: &str) -> String {
    use windows_sys::Win32::NetworkManagement::IpHelper::{GetAdaptersInfo, IP_ADAPTER_INFO};
    unsafe {
        let mut size: u32 = 0;
        GetAdaptersInfo(std::ptr::null_mut(), &mut size);
        if size == 0 {
            return String::new();
        }
        let mut buf = vec![0u8; size as usize];
        let ptr = buf.as_mut_ptr() as *mut IP_ADAPTER_INFO;
        if GetAdaptersInfo(ptr, &mut size) != 0 {
            return String::new();
        }
        let mut cur = ptr;
        while !cur.is_null() {
            let info = &*cur;
            let ip_bytes = &info.IpAddressList.IpAddress.String;
            let ip_len = ip_bytes.iter().position(|&b| b == 0).unwrap_or(ip_bytes.len());
            let ip_str = std::str::from_utf8(&ip_bytes[..ip_len]).unwrap_or("");
            if ip_str == local_ip && info.AddressLength >= 6 {
                let a = &info.Address[..6];
                return format!(
                    "{:02X}:{:02X}:{:02X}:{:02X}:{:02X}:{:02X}",
                    a[0], a[1], a[2], a[3], a[4], a[5]
                );
            }
            cur = info.Next;
        }
    }
    String::new()
}
