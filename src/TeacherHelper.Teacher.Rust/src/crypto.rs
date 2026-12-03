use base64::engine::general_purpose::STANDARD as B64;
use base64::Engine;
use hmac::{Hmac, Mac};
use sha2::{Digest, Sha256};
use std::fs::File;
use std::io::{self, Read};
use std::path::Path;

type HmacSha256 = Hmac<Sha256>;

const SALT: &[u8] = b"TeacherHelper.v1";
const PBKDF2_ITERATIONS: usize = 20_000;

/// Exact match to C# `Crypto.DeriveClassKey` (PBKDF2-HMAC-SHA256, 20,000 iterations, salt "TeacherHelper.v1").
pub fn derive_class_key(password: &str) -> [u8; 32] {
    let pw = password.as_bytes();
    let mut first = Vec::with_capacity(SALT.len() + 4);
    first.extend_from_slice(SALT);
    first.extend_from_slice(&[0, 0, 0, 1]);

    let mut u = hmac_sha256_bytes(pw, &first);
    let mut result = u;
    for _ in 1..PBKDF2_ITERATIONS {
        u = hmac_sha256_bytes(pw, &u);
        for j in 0..32 {
            result[j] ^= u[j];
        }
    }
    result
}

pub fn hmac_sha256_bytes(key: &[u8], data: &[u8]) -> [u8; 32] {
    let mut mac = HmacSha256::new_from_slice(key).expect("HMAC accepts any key size");
    mac.update(data);
    let bytes = mac.finalize().into_bytes();
    let mut out = [0u8; 32];
    out.copy_from_slice(&bytes);
    out
}

pub fn hmac_sha256(key: &[u8], data: &str) -> [u8; 32] {
    hmac_sha256_bytes(key, data.as_bytes())
}

pub fn hmac_base64(key: &[u8], data: &str) -> String {
    B64.encode(hmac_sha256(key, data))
}

pub fn new_nonce() -> String {
    let mut bytes = [0u8; 16];
    getrandom::getrandom(&mut bytes).expect("OS RNG failed");
    hex_upper(&bytes)
}

pub fn class_tag(key: &[u8]) -> String {
    let full = hex_upper(&hmac_sha256(key, "class-tag"));
    full[..12].to_string()
}

pub fn same_text(a: Option<&str>, b: Option<&str>) -> bool {
    let (Some(a), Some(b)) = (a, b) else {
        return false;
    };
    let x = a.as_bytes();
    let y = b.as_bytes();
    if x.len() != y.len() {
        return false;
    }
    let mut diff = 0u8;
    for i in 0..x.len() {
        diff |= x[i] ^ y[i];
    }
    diff == 0
}

pub fn file_sha256(path: &Path) -> io::Result<String> {
    let mut file = File::open(path)?;
    let mut hasher = Sha256::new();
    let mut buf = [0u8; 64 * 1024];
    loop {
        let n = file.read(&mut buf)?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n]);
    }
    Ok(hex_upper(&hasher.finalize()))
}

pub fn hex_upper(bytes: &[u8]) -> String {
    const HEX: &[u8; 16] = b"0123456789ABCDEF";
    let mut out = String::with_capacity(bytes.len() * 2);
    for &b in bytes {
        out.push(HEX[(b >> 4) as usize] as char);
        out.push(HEX[(b & 0x0f) as usize] as char);
    }
    out
}
