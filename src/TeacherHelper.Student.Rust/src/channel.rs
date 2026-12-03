use serde::{Deserialize, Serialize};
use std::io::{self, Read, Write};
use std::net::TcpStream;
use std::sync::{Arc, Mutex};
use std::time::Duration;

use crate::crypto;
use crate::protocol::Envelope;

const MAX_FRAME: usize = 32 * 1024 * 1024;

struct SendState {
    stream: TcpStream,
    session_key: Option<[u8; 32]>,
    send_seq: i64,
}

/// Thread-safe sender half of a `SecureChannel` so any worker thread can send messages in order.
#[derive(Clone)]
pub struct ChannelSender {
    state: Arc<Mutex<SendState>>,
}

impl ChannelSender {
    pub fn send<T: Serialize>(&self, msg_type: &str, payload: Option<&T>, nonce: Option<String>) -> io::Result<()> {
        let p = match payload {
            Some(v) => serde_json::to_string(v).map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))?,
            None => "{}".to_string(),
        };
        let mut st = self.state.lock().map_err(|_| io::Error::new(io::ErrorKind::Other, "lock poisoned"))?;
        let mut env = Envelope {
            t: msg_type.to_string(),
            s: 0,
            p,
            n: nonce,
            h: None,
        };
        if let Some(key) = st.session_key {
            st.send_seq += 1;
            env.s = st.send_seq;
            env.h = Some(sign_envelope(&key, "S", &env));
        }
        let body = serde_json::to_vec(&env).map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))?;
        let len = (body.len() as u32).to_le_bytes();
        let mut frame = Vec::with_capacity(4 + body.len());
        frame.extend_from_slice(&len);
        frame.extend_from_slice(&body);
        st.stream.write_all(&frame)?;
        st.stream.flush()
    }

    pub fn establish_session(&self, class_key: &[u8; 32], teacher_nonce: &str, student_nonce: &str) -> [u8; 32] {
        let sk = crypto::hmac_sha256(class_key, &format!("session|{teacher_nonce}|{student_nonce}"));
        if let Ok(mut st) = self.state.lock() {
            st.session_key = Some(sk);
        }
        sk
    }
}

pub struct SecureChannel {
    reader: TcpStream,
    sender: ChannelSender,
    class_key: [u8; 32],
    session_key: Option<[u8; 32]>,
    recv_seq: i64,
}

impl SecureChannel {
    pub fn new(stream: TcpStream, class_key: [u8; 32]) -> io::Result<Self> {
        let writer = stream.try_clone()?;
        Ok(Self {
            reader: stream,
            sender: ChannelSender {
                state: Arc::new(Mutex::new(SendState {
                    stream: writer,
                    session_key: None,
                    send_seq: 0,
                })),
            },
            class_key,
            session_key: None,
            recv_seq: 0,
        })
    }

    pub fn sender(&self) -> ChannelSender {
        self.sender.clone()
    }

    pub fn establish_session(&mut self, teacher_nonce: &str, student_nonce: &str) {
        let sk = self.sender.establish_session(&self.class_key, teacher_nonce, student_nonce);
        self.session_key = Some(sk);
    }

    pub fn send<T: Serialize>(&self, msg_type: &str, payload: Option<&T>, nonce: Option<String>) -> io::Result<()> {
        self.sender.send(msg_type, payload, nonce)
    }

    pub fn receive_raw(&mut self, timeout: Duration) -> io::Result<Envelope> {
        self.reader.set_read_timeout(Some(timeout))?;
        let mut header = [0u8; 4];
        self.reader.read_exact(&mut header)?;
        let len = i32::from_le_bytes(header);
        if len <= 0 || (len as usize) > MAX_FRAME {
            return Err(io::Error::new(io::ErrorKind::InvalidData, format!("Bad frame length {len}")));
        }
        let mut body = vec![0u8; len as usize];
        self.reader.read_exact(&mut body)?;
        serde_json::from_slice(&body).map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))
    }

    pub fn receive(&mut self, timeout: Duration) -> io::Result<Envelope> {
        let env = self.receive_raw(timeout)?;
        self.verify(&env)?;
        Ok(env)
    }

    pub fn verify(&mut self, env: &Envelope) -> io::Result<()> {
        let Some(key) = self.session_key else {
            return Err(io::Error::new(io::ErrorKind::Other, "Session not established"));
        };
        if env.s <= self.recv_seq {
            return Err(io::Error::new(io::ErrorKind::InvalidData, "Replayed or out-of-order message"));
        }
        let expected = sign_envelope(&key, "T", env);
        if !crypto::same_text(env.h.as_deref(), Some(&expected)) {
            return Err(io::Error::new(io::ErrorKind::PermissionDenied, "Bad signature"));
        }
        self.recv_seq = env.s;
        Ok(())
    }
}

pub fn sign_envelope(session_key: &[u8; 32], dir: &str, env: &Envelope) -> String {
    let n = env.n.as_deref().unwrap_or("");
    let data = format!("{dir}|{}|{}|{n}|{}", env.s, env.t, env.p);
    crypto::hmac_base64(session_key, &data)
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct BeaconPacket {
    #[serde(default)]
    c: String,
    #[serde(default)]
    p: u16,
    #[serde(default)]
    n: String,
    #[serde(default)]
    h: String,
}

/// Verifies a UDP discovery beacon from the teacher. Returns `(port, teacher_name)` if authentic.
pub fn read_beacon(data: &[u8], class_key: &[u8; 32]) -> Option<(u16, String)> {
    let pkt: BeaconPacket = serde_json::from_slice(data).ok()?;
    if pkt.p == 0 || pkt.c != crypto::class_tag(class_key) {
        return None;
    }
    let expected = crypto::hmac_base64(class_key, &format!("beacon|{}|{}|{}", pkt.c, pkt.p, pkt.n));
    if !crypto::same_text(Some(&pkt.h), Some(&expected)) {
        return None;
    }
    Some((pkt.p, pkt.n))
}

/// Reads a well-formed teacher beacon without verifying its class password (matches C# `Beacon.TryReadUnverified`).
/// Used only when no matching teacher was heard, so a PC with a wrong class password still connects and appears
/// as "wrong password" on the teacher's dashboard.
pub fn read_beacon_unverified(data: &[u8]) -> Option<(u16, String)> {
    let pkt: BeaconPacket = serde_json::from_slice(data).ok()?;
    if pkt.p == 0 || pkt.c.is_empty() || pkt.h.is_empty() {
        return None;
    }
    Some((pkt.p, pkt.n))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn beacon_roundtrip_matches_csharp_format() {
        let key = crypto::derive_class_key("abc");
        let real_csharp_beacon = br#"{"C":"7BA7003141E5","P":47701,"N":"RYZEN-PC","H":"h0MQ2JTfvWkYCpO1R12lniSQtk4Jn767Uh6GOWzIe4Q="}"#;
        let res = read_beacon(real_csharp_beacon, &key);
        assert_eq!(res, Some((47701, "RYZEN-PC".to_string())));

        let wrong_key = crypto::derive_class_key("wrong");
        assert_eq!(read_beacon(real_csharp_beacon, &wrong_key), None);
        assert_eq!(
            read_beacon_unverified(real_csharp_beacon),
            Some((47701, "RYZEN-PC".to_string()))
        );
    }
}
