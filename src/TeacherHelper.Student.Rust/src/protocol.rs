use serde::{Deserialize, Serialize};

pub struct Ports;
impl Ports {
    pub const DISCOVERY: u16 = 47700;
    pub const CONTROL: u16 = 47701;
    pub const RELAY: u16 = 47702;
    pub const FILES: u16 = 47703;
    pub const VIEW: u16 = 47704;
}

pub struct Defaults;
impl Defaults {
    pub const CLASS_PASSWORD: &'static str = "tp";
}

pub struct MsgType;
impl MsgType {
    pub const CHALLENGE: &'static str = "challenge";
    pub const HELLO: &'static str = "hello";
    pub const PING: &'static str = "ping";
    pub const PONG: &'static str = "pong";
    pub const DENIED: &'static str = "denied";
    pub const DUPLICATE: &'static str = "duplicate";

    // Teacher -> student
    pub const LOCK: &'static str = "lock";
    pub const UNLOCK: &'static str = "unlock";
    pub const LOCK_IMAGE: &'static str = "lockImage";
    pub const SHARE_START: &'static str = "shareStart";
    pub const SHARE_STOP: &'static str = "shareStop";
    pub const SHARE_CURSOR: &'static str = "shareCursor";
    pub const SHARE_CURSOR_SHAPE: &'static str = "shareCursorShape";
    pub const CLEAN: &'static str = "clean";
    pub const RUN: &'static str = "run";
    pub const POWER: &'static str = "power";
    pub const FILE_OFFER: &'static str = "fileOffer";
    pub const THUMB_START: &'static str = "thumbStart";
    pub const THUMB_STOP: &'static str = "thumbStop";
    pub const VIEW_START: &'static str = "viewStart";
    pub const VIEW_STOP: &'static str = "viewStop";
    pub const POINTER: &'static str = "pointer";
    pub const INPUT: &'static str = "input";
    pub const HELP_REQUEST: &'static str = "help";
    pub const STUDENT_FILE_ACK: &'static str = "studentFileAck";
    pub const STUDENT_FILE_DONE: &'static str = "studentFileDone";

    // Teacher -> student, features of the full student program only (refused, see `is_full_version_only`)
    pub const UPGRADE: &'static str = "upgrade";
    pub const ADMIN_RUN: &'static str = "adminRun";
    pub const QUIZ_START: &'static str = "quizStart";
    pub const REGISTER_START: &'static str = "registerStart";
    pub const TODO_START: &'static str = "todoStart";
    pub const RESULTS_START: &'static str = "resultsStart";

    // Student -> teacher
    pub const STATUS: &'static str = "status";
    pub const RESULT: &'static str = "result";
    pub const FILE_PROGRESS: &'static str = "fileProgress";
    pub const STUDENT_FILE_SEND: &'static str = "studentFileSend";
    pub const THUMBNAIL: &'static str = "thumbnail";
    pub const ACTIVITY: &'static str = "activity";
}

impl MsgType {
    /// Asked for by the teacher and impossible here: worth an answer, unlike the settings sent at every connection.
    pub fn is_full_version_only(t: &str) -> bool {
        matches!(
            t,
            Self::UPGRADE
                | Self::ADMIN_RUN
                | Self::QUIZ_START
                | Self::REGISTER_START
                | Self::TODO_START
                | Self::RESULTS_START
        )
    }
}

pub struct Transport;
impl Transport {
    pub const UNICAST: &'static str = "unicast";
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
    #[serde(default)]
    pub nonce: String,
    #[serde(default)]
    pub teacher_name: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct StudentState {
    pub locked: bool,
    pub viewing: bool,
    pub lock_image_hash: Option<String>,
    pub transport: Option<String>,
    pub quiz_id: Option<String>,
    pub quiz_seconds_left: Option<i32>,
    pub quiz_timed_out: bool,
    pub quiz_waiting: bool,
    pub quiz_name: Option<String>,
    pub ssid: Option<String>,
    pub help_raised: bool,
    pub deep_freeze: Option<String>,
    pub screen_width: i32,
    pub screen_height: i32,
    pub todo_id: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct HelloPayload {
    pub pc_name: String,
    pub user: String,
    pub ip: String,
    pub mac: String,
    pub version: String,
    pub state: StudentState,
    pub session: i32,
    pub pid: i32,
    pub admin: Option<String>,
    pub admin_key_id: Option<String>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct LockPayload {
    #[serde(default)]
    pub text: String,
    #[serde(default)]
    pub font_size: f64,
    #[serde(default)]
    pub image_hash: Option<String>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct LockImagePayload {
    #[serde(default)]
    pub hash: String,
    #[serde(default)]
    pub data: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct SharePayload {
    #[serde(default)]
    pub host: String,
    #[serde(default = "default_relay_port")]
    pub relay_port: u16,
    #[serde(default)]
    pub token: String,
    #[serde(default)]
    pub separate_cursor: bool,
    #[serde(default)]
    pub screen_width: i32,
    #[serde(default)]
    pub screen_height: i32,
    /// Set when the full teacher program shares through RDP, which this agent cannot show.
    #[serde(default)]
    pub rdp_invitation: Option<String>,
}

fn default_relay_port() -> u16 {
    Ports::RELAY
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ShareCursorPayload {
    #[serde(default)]
    pub x: f64,
    #[serde(default)]
    pub y: f64,
    #[serde(default = "default_true")]
    pub visible: bool,
    #[serde(default)]
    pub shape: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct CursorShapePayload {
    #[serde(default)]
    pub id: String,
    #[serde(default)]
    pub png: String,
    #[serde(default)]
    pub hot_x: i32,
    #[serde(default)]
    pub hot_y: i32,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct CleanPayload {
    #[serde(default)]
    pub always_close: Vec<String>,
    #[serde(default)]
    pub protected: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ResultPayload {
    pub command: String,
    pub ok: bool,
    pub message: Option<String>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct RunPayload {
    #[serde(default)]
    pub kind: String,
    #[serde(default)]
    pub target: String,
    #[serde(default)]
    pub arguments: Option<String>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct PowerPayload {
    #[serde(default)]
    pub action: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct OfferedFile {
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub size: i64,
    #[serde(default)]
    pub sha256: Option<String>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct FileOfferPayload {
    #[serde(default)]
    pub id: String,
    #[serde(default)]
    pub token: String,
    #[serde(default)]
    pub host: String,
    #[serde(default = "default_files_port")]
    pub port: u16,
    #[serde(default)]
    pub files: Vec<OfferedFile>,
    #[serde(default = "default_file_dest")]
    pub destination: String,
    #[serde(default)]
    pub overwrite: bool,
    #[serde(default)]
    pub close_users: bool,
}

fn default_files_port() -> u16 {
    Ports::FILES
}
fn default_file_dest() -> String {
    "desktop".to_string()
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct FileProgressPayload {
    pub id: String,
    pub percent: i32,
    pub done: bool,
    pub error: Option<String>,
    pub existed: i32,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct StudentFileSendPayload {
    pub id: String,
    pub files: Vec<OfferedFile>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct StudentFileAckPayload {
    #[serde(default)]
    pub id: String,
    #[serde(default)]
    pub accepted: bool,
    #[serde(default)]
    pub token: String,
    #[serde(default = "default_files_port")]
    pub port: u16,
    #[serde(default)]
    pub error: Option<String>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct StudentFileDonePayload {
    #[serde(default)]
    pub id: String,
    #[serde(default)]
    pub ok: bool,
    #[serde(default)]
    pub error: Option<String>,
    #[serde(default)]
    pub saved_count: i32,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct HelpPayload {
    pub raised: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ActivityPayload {
    pub idle_seconds: i32,
    pub foreground_app: Option<String>,
    pub disconnected: bool,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ViewStartPayload {
    #[serde(default)]
    pub host: String,
    #[serde(default = "default_view_port")]
    pub port: u16,
    #[serde(default)]
    pub token: String,
    #[serde(default = "default_fps")]
    pub fps: i32,
    #[serde(default = "default_max_height")]
    pub max_height: i32,
    #[serde(default = "default_bitrate")]
    pub bitrate_kbps: i32,
    #[serde(default = "default_true")]
    pub show_notice: bool,
    #[serde(default)]
    pub allow_control: bool,
}

fn default_view_port() -> u16 {
    Ports::VIEW
}
fn default_fps() -> i32 {
    10
}
fn default_max_height() -> i32 {
    1080
}
fn default_bitrate() -> i32 {
    1000
}
fn default_true() -> bool {
    true
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct PointerPayload {
    #[serde(default)]
    pub x: f64,
    #[serde(default)]
    pub y: f64,
    #[serde(default)]
    pub button: String,
    #[serde(default = "default_true")]
    pub visible: bool,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct InputPayload {
    #[serde(default)]
    pub kind: String,
    #[serde(default)]
    pub x: f64,
    #[serde(default)]
    pub y: f64,
    #[serde(default)]
    pub button: String,
    #[serde(default)]
    pub delta: i32,
    #[serde(default)]
    pub scan_code: i32,
    #[serde(default)]
    pub extended: bool,
    #[serde(default)]
    pub key_up: bool,
    #[serde(default)]
    pub on: bool,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ThumbStartPayload {
    #[serde(default = "default_thumb_width")]
    pub width: i32,
    #[serde(default = "default_thumb_interval")]
    pub interval_ms: i32,
}

fn default_thumb_width() -> i32 {
    320
}
fn default_thumb_interval() -> i32 {
    3000
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct ThumbnailPayload {
    pub data: String,
}
