use serde::Serialize;
use std::net::{Ipv4Addr, SocketAddrV4, UdpSocket};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;

use crate::config::log_info;
use crate::crypto;
use crate::protocol::Ports;

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct BeaconPacket {
    c: String,
    p: u16,
    n: String,
    h: String,
}

pub fn build_beacon(class_key: &[u8; 32], control_port: u16, teacher_name: &str) -> Vec<u8> {
    let c = crypto::class_tag(class_key);
    let h = crypto::hmac_base64(class_key, &format!("beacon|{c}|{control_port}|{teacher_name}"));
    let pkt = BeaconPacket {
        c,
        p: control_port,
        n: teacher_name.to_string(),
        h,
    };
    serde_json::to_vec(&pkt).unwrap_or_default()
}

/// Broadcasts signed UDP 47700 beacons every 2s on every active IPv4 subnet + 255.255.255.255.
pub fn start_beacon(class_key: Arc<Mutex<[u8; 32]>>, teacher_name: String) {
    thread::Builder::new()
        .name("beacon".into())
        .spawn(move || {
            log_info(&format!("Broadcasting teacher beacons on UDP {}", Ports::DISCOVERY));
            let Ok(sock) = UdpSocket::bind(SocketAddrV4::new(Ipv4Addr::UNSPECIFIED, 0)) else {
                return;
            };
            let _ = sock.set_broadcast(true);

            loop {
                let key = *class_key.lock().unwrap();
                let data = build_beacon(&key, Ports::CONTROL, &teacher_name);
                let _ = sock.send_to(&data, SocketAddrV4::new(Ipv4Addr::BROADCAST, Ports::DISCOVERY));
                for bcast in local_broadcast_addresses() {
                    let _ = sock.send_to(&data, SocketAddrV4::new(bcast, Ports::DISCOVERY));
                }
                thread::sleep(Duration::from_secs(2));
            }
        })
        .ok();
}

/// Enumerates `(local_ip, subnet_broadcast)` pairs via `GetAdaptersInfo` (Win2000 / Win7 SP0+).
pub fn local_ipv4_adapters() -> Vec<(Ipv4Addr, Ipv4Addr)> {
    use windows_sys::Win32::NetworkManagement::IpHelper::{
        GetAdaptersInfo, IP_ADAPTER_INFO, IP_ADDR_STRING,
    };
    let mut out = Vec::new();
    unsafe {
        let mut size: u32 = 0;
        GetAdaptersInfo(std::ptr::null_mut(), &mut size);
        if size == 0 {
            return out;
        }
        let mut buf = vec![0u8; size as usize];
        let ptr = buf.as_mut_ptr() as *mut IP_ADAPTER_INFO;
        if GetAdaptersInfo(ptr, &mut size) != 0 {
            return out;
        }
        let mut cur = ptr;
        while !cur.is_null() {
            let info = &*cur;
            let mut addr_ptr: *const IP_ADDR_STRING = &info.IpAddressList;
            while !addr_ptr.is_null() {
                let addr = &*addr_ptr;
                let ip_s = cstr_from_bytes(&addr.IpAddress.String);
                let mask_s = cstr_from_bytes(&addr.IpMask.String);
                if let (Ok(ip), Ok(mask)) = (ip_s.parse::<Ipv4Addr>(), mask_s.parse::<Ipv4Addr>()) {
                    if !ip.is_unspecified() && !ip.is_loopback() {
                        let bcast = Ipv4Addr::from(u32::from(ip) | !u32::from(mask));
                        if !out.iter().any(|(a, _)| a == &ip) {
                            out.push((ip, bcast));
                        }
                    }
                }
                addr_ptr = addr.Next;
            }
            cur = info.Next;
        }
    }
    out
}

pub fn local_broadcast_addresses() -> Vec<Ipv4Addr> {
    let mut out = Vec::new();
    for (_, bcast) in local_ipv4_adapters() {
        if bcast != Ipv4Addr::BROADCAST && !out.contains(&bcast) {
            out.push(bcast);
        }
    }
    out
}

fn cstr_from_bytes(bytes: &[u8]) -> &str {
    let len = bytes.iter().position(|&b| b == 0).unwrap_or(bytes.len());
    std::str::from_utf8(&bytes[..len]).unwrap_or("").trim()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn beacon_matches_csharp_wire_format() {
        let key = crypto::derive_class_key("abc");
        let bytes = build_beacon(&key, 47701, "RYZEN-PC");
        let text = String::from_utf8(bytes).unwrap();
        assert_eq!(
            text,
            r#"{"C":"7BA7003141E5","P":47701,"N":"RYZEN-PC","H":"h0MQ2JTfvWkYCpO1R12lniSQtk4Jn767Uh6GOWzIe4Q="}"#
        );
    }
}
