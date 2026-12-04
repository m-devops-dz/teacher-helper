use serde::{Deserialize, Serialize};

pub struct Ports;
impl Ports {
    pub const DISCOVERY: u16 = 47700;
    pub const CONTROL: u16 = 47701;
    pub const RELAY: u16 = 47702;
    pub const FILES: u16 = 47703;
    pub const VIEW: u16 = 47704;
    pub const MULTICAST: u16 = 47710;
}

pub struct Defaults;
impl Defaults {
    pub const CLASS_PASSWORD: &'static str = "tp";
    pub const MULTICAST_GROUP: &'static str = "239.255.47.1";
}

pub struct MsgType;
impl MsgType {
    pub const CHALLENGE: &'static str = "challenge";
    pub const HELLO: &'static str = "hello";
    pub const PING: &'static str = "ping";
    pub const PONG: &'static str = "pong";
    pub const DENIED: &'static str = "denied";

    // Teacher -> student
    pub const LOCK: &'static str = "lock";
    pub const UNLOCK: &'static str = "unlock";
    pub const SHARE_START: &'static str = "shareStart";
    pub const SHARE_STOP: &'static str = "shareStop";
    pub const CLEAN: &'static str = "clean";
    pub const RUN: &'static str = "run";
    pub const POWER: &'static str = "power";
    pub const FILE_OFFER: &'static str = "fileOffer";
    pub const VIEW_START: &'static str = "viewStart";
    pub const VIEW_STOP: &'static str = "viewStop";
    pub const THUMB_START: &'static str = "thumbStart";
    pub const THUMB_STOP: &'static str = "thumbStop";
    pub const INPUT: &'static str = "input";
    pub const HELP_REQUEST: &'static str = "help";
    pub const STUDENT_FILE_ACK: &'static str = "studentFileAck";
    pub const STUDENT_FILE_DONE: &'static str = "studentFileDone";

    // Student -> teacher
    pub const STATUS: &'static str = "status";
    pub const RESULT: &'static str = "result";
    pub const FILE_PROGRESS: &'static str = "fileProgress";
    pub const STUDENT_FILE_SEND: &'static str = "studentFileSend";
    pub const THUMBNAIL: &'static str = "thumbnail";
    pub const ACTIVITY: &'static str = "activity";
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct Envelope {
    #[serde(default)]
    pub t: String,
    #[serde(default)]
    pub s: i64,
    #[serde(default = "default_empty_obj")]
    pub p: String,
    #[serde(default)]
    pub n: Option<String>,
    #[serde(default)]
    pub h: Option<String>,
}

fn default_empty_obj() -> String {
    "{}".to_string()
}

impl Envelope {
    pub fn data<T: for<'de> Deserialize<'de>>(&self) -> Result<T, serde_json::Error> {
        serde_json::from_str(&self.p)
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ChallengePayload {
    pub nonce: String,
    pub teacher_name: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct StudentState {
    #[serde(default)]
    pub locked: bool,
    #[serde(default)]
    pub viewing: bool,
    #[serde(default)]
    pub lock_image_hash: Option<String>,
    #[serde(default)]
    pub transport: Option<String>,
    #[serde(default)]
    pub help_raised: bool,
    #[serde(default)]
    pub screen_width: i32,
    #[serde(default)]
    pub screen_height: i32,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct HelloPayload {
    #[serde(default)]
    pub pc_name: String,
    #[serde(default)]
    pub user: String,
    #[serde(default)]
    pub ip: String,
    #[serde(default)]
    pub mac: String,
    #[serde(default)]
    pub version: String,
    #[serde(default)]
    pub state: StudentState,
    #[serde(default)]
    pub session: i32,
    #[serde(default)]
    pub pid: i32,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct LockPayload {
    pub text: String,
    pub font_size: f64,
    pub image_hash: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct SharePayload {
    pub host: String,
    pub relay_port: u16,
    pub multicast_group: String,
    pub multicast_port: u16,
    pub token: String,
    pub force_unicast: bool,
    pub separate_cursor: bool,
    pub screen_width: i32,
    pub screen_height: i32,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct CleanPayload {
    pub always_close: Vec<String>,
    pub protected: Vec<String>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ResultPayload {
    #[serde(default)]
    pub command: String,
    #[serde(default)]
    pub ok: bool,
    #[serde(default)]
    pub message: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct RunPayload {
    pub kind: String,
    pub target: String,
    pub arguments: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct PowerPayload {
    pub action: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct OfferedFile {
    pub name: String,
    pub size: i64,
    pub sha256: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct FileOfferPayload {
    pub id: String,
    pub token: String,
    pub host: String,
    pub port: u16,
    pub files: Vec<OfferedFile>,
    pub destination: String,
    pub overwrite: bool,
    pub close_users: bool,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct FileProgressPayload {
    #[serde(default)]
    pub id: String,
    #[serde(default)]
    pub percent: i32,
    #[serde(default)]
    pub done: bool,
    #[serde(default)]
    pub error: Option<String>,
    #[serde(default)]
    pub existed: i32,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct HelpPayload {
    pub raised: bool,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ActivityPayload {
    #[serde(default)]
    pub idle_seconds: i32,
    #[serde(default)]
    pub foreground_app: Option<String>,
    #[serde(default)]
    pub disconnected: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ViewStartPayload {
    pub host: String,
    pub port: u16,
    pub token: String,
    pub fps: i32,
    pub max_height: i32,
    pub bitrate_kbps: i32,
    pub show_notice: bool,
    pub allow_control: bool,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct InputPayload {
    pub kind: String,
    pub x: f64,
    pub y: f64,
    pub button: String,
    pub delta: i32,
    pub scan_code: i32,
    pub extended: bool,
    pub key_up: bool,
    pub on: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ThumbStartPayload {
    pub width: i32,
    pub interval_ms: i32,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ThumbnailPayload {
    #[serde(default)]
    pub data: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct StudentFileSendPayload {
    #[serde(default)]
    pub id: String,
    #[serde(default)]
    pub files: Vec<OfferedFile>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct StudentFileAckPayload {
    pub id: String,
    pub accepted: bool,
    pub token: String,
    pub port: u16,
    pub error: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct StudentFileDonePayload {
    pub id: String,
    pub ok: bool,
    pub error: Option<String>,
    pub saved_count: i32,
}
