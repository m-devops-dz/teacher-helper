namespace TeacherHelper.Shared;

public static class Ports
{
    /// <summary>UDP: the teacher broadcasts a signed beacon here so students can find it.</summary>
    public const int Discovery = 47700;

    /// <summary>TCP: students keep a persistent control connection to the teacher on this port.</summary>
    public const int Control = 47701;

    /// <summary>TCP: per-student copy of the screen stream, for PCs that do not receive the multicast.</summary>
    public const int Relay = 47702;

    /// <summary>TCP: students download the files the teacher sends them.</summary>
    public const int Files = 47703;

    /// <summary>TCP: a student sends its own screen here while the teacher watches it.</summary>
    public const int View = 47704;

    /// <summary>TCP: network test, one student at a time (speed both ways, response time).</summary>
    public const int NetTest = 47705;

    /// <summary>
    /// TCP: experimental screen sharing through the Windows Desktop Sharing API (RDP), see RdpSharer: the teacher's
    /// pacing relay listens here; RDP itself listens on the next port (47707).
    /// </summary>
    public const int RdpShare = 47706;

    /// <summary>UDP multicast: one copy of the screen stream for the whole class.</summary>
    public const int Multicast = 47710;

    /// <summary>UDP multicast: network test for the whole class at once.</summary>
    public const int NetTestMulticast = 47711;
}

public static class Defaults
{
    public const string ClassPassword = "tp";

    /// <summary>Administratively scoped (local) multicast address.</summary>
    public const string MulticastGroup = "239.255.47.1";
}

public static class MsgType
{
    // Handshake / keep-alive
    public const string Challenge = "challenge";
    public const string Hello = "hello";
    public const string Ping = "ping";
    public const string Pong = "pong";

    /// <summary>Teacher -> student, instead of a session: the hello was not signed with the teacher's class password.</summary>
    public const string Denied = "denied";

    /// <summary>
    /// Teacher -> student, then the connection is closed: another seat of this PC signed in with the same Windows
    /// account is already connected (multiseat). The student tries again rarely.
    /// </summary>
    public const string Duplicate = "duplicate";

    // Teacher -> student
    public const string Lock = "lock";
    public const string Unlock = "unlock";
    public const string LockImage = "lockImage";
    public const string ShareStart = "shareStart";
    public const string ShareStop = "shareStop";

    /// <summary>The teacher's mouse while sharing (sent apart from the video, see <see cref="SharePayload.SeparateCursor"/>).</summary>
    public const string ShareCursor = "shareCursor";
    public const string ShareCursorShape = "shareCursorShape";

    /// <summary>
    /// During a share (1.3.61+): the teacher allows (or no longer allows) the students to close the shared screen
    /// (<see cref="ShareAllowClosePayload"/>). Taking the permission back reopens it on the PCs that closed it.
    /// </summary>
    public const string ShareAllowClose = "shareAllowClose";

    /// <summary>Removes the "watch the share again" button (and its recording) from the student's screen (1.3.61+).</summary>
    public const string ReplayClear = "replayClear";
    public const string Clean = "clean";
    public const string Run = "run";
    public const string Power = "power";

    /// <summary>Thaw / freeze Deep Freeze (the teacher knows its password) and restart. Driven as SYSTEM, see DeepFreeze.</summary>
    public const string DeepFreeze = "deepFreeze";

    /// <summary>
    /// "تجميد قاعتي" (Freez, our own freeze driver, 1.3.66+): freeze / thaw / thaw once / panel password / uninstall
    /// (<see cref="FreezPayload"/>). Run as SYSTEM by the "TeacherHelper DeepFreeze" task, see Student/Freez.cs.
    /// </summary>
    public const string Freez = "freez";

    /// <summary>Installs "تجميد قاعتي": FreezSetup.exe sent and run like a program update (<see cref="UpgradePayload"/>).</summary>
    public const string FreezInstall = "freezInstall";

    /// <summary>Screen resolution of the PC (<see cref="ResolutionPayload"/>, 1.3.64+, "screen resolution" add-on).</summary>
    public const string Resolution = "resolution";
    public const string FileOffer = "fileOffer";
    public const string ThumbStart = "thumbStart";
    public const string ThumbStop = "thumbStop";
    public const string QuizStart = "quizStart";
    public const string QuizStop = "quizStop";
    public const string QuizScore = "quizScore";
    public const string QuizTime = "quizTime";
    public const string QuizFont = "quizFont";

    /// <summary>
    /// The teacher starts a quiz sent with <see cref="QuizStartPayload.Waiting"/> (<see cref="QuizTimePayload"/>): the
    /// questions show and the clock starts. Not confirmed: <see cref="StudentState.QuizWaiting"/> tells it was missed.
    /// </summary>
    public const string QuizBegin = "quizBegin";

    /// <summary>The teacher got the name, answer or hand-in numbered <see cref="QuizAckPayload.Seq"/> (1.3.18+).</summary>
    public const string QuizAck = "quizAck";

    /// <summary>The student's corrected answers, as the A4 pages of the report (<see cref="QuizReviewPayload"/>, 1.3.51+).</summary>
    public const string QuizReview = "quizReview";

    /// <summary>The teacher closes the correction (<see cref="QuizSubmitPayload.QuizId"/>; "" = any), before the next group.</summary>
    public const string QuizReviewClose = "quizReviewClose";
    public const string Restrictions = "restrictions";
    public const string WifiScan = "wifiScan";
    public const string ViewStart = "viewStart";
    public const string ViewStop = "viewStop";
    public const string Pointer = "pointer";
    public const string Input = "input";
    public const string NetTest = "netTest";
    public const string Upgrade = "upgrade";

    /// <summary>A command with administrator rights, also on standard accounts (1.3.37+), see <see cref="AdminRunPayload"/>.</summary>
    public const string AdminRun = "adminRun";

    /// <summary>Ask the students at this PC to type their names (a class is being registered), and close that page.</summary>
    public const string RegisterStart = "registerStart";
    public const string RegisterStop = "registerStop";

    /// <summary>The teacher saved the names sent (<see cref="RegisterStopPayload"/>): the PC stops sending them again.</summary>
    public const string RegisterAck = "registerAck";

    /// <summary>
    /// A to-do list on the student's screen (1.3.27+); sent again with the same id when the teacher edits it (the
    /// ticks of the tasks kept stay). <see cref="TodoStop"/> closes it. Older agents ignore both.
    /// </summary>
    public const string TodoStart = "todoStart";
    public const string TodoStop = "todoStop";
    public const string StudentFileAck = "studentFileAck";
    public const string StudentFileDone = "studentFileDone";

    /// <summary>
    /// Handing out the quiz reports (PDF) in a later lesson (1.3.59+, <see cref="ResultsStartPayload"/>): the student
    /// picks their class and name (<see cref="ResultsRequest"/>), the teacher answers with the file
    /// (<see cref="ResultsFile"/>). <see cref="ResultsStop"/> closes the page. Older agents ignore all of them.
    /// </summary>
    public const string ResultsStart = "resultsStart";
    public const string ResultsStop = "resultsStop";
    public const string ResultsFile = "resultsFile";

    // Student -> teacher
    public const string Status = "status";
    public const string Result = "result";
    public const string FileProgress = "fileProgress";
    public const string StudentFileSend = "studentFileSend";
    public const string Thumbnail = "thumbnail";
    public const string QuizName = "quizName";
    public const string QuizAnswer = "quizAnswer";
    public const string QuizSubmit = "quizSubmit";

    /// <summary>The question the student is looking at now (not confirmed: the latest one is what counts).</summary>
    public const string QuizAt = "quizAt";
    public const string WifiNetworks = "wifiNetworks";
    public const string WifiEvent = "wifiEvent";
    public const string Activity = "activity";
    public const string NetTestResult = "netTestResult";

    /// <summary>The names typed at this PC (one or two students).</summary>
    public const string RegisterNames = "registerNames";

    /// <summary>The tasks ticked on the to-do list (all of them, each time one changes, and after reconnecting).</summary>
    public const string TodoProgress = "todoProgress";

    /// <summary>A student asks for their quiz report (<see cref="ResultsRequestPayload"/>).</summary>
    public const string ResultsRequest = "resultsRequest";

    // Both ways: the student raises / lowers its hand, the teacher lowers it ("helped").
    public const string HelpRequest = "help";

    // Reserved for the next version (text messages)
    public const string TextMessage = "message";
}

public static class Transport
{
    public const string Multicast = "multicast";
    public const string Unicast = "unicast";
    /// <summary>Experimental: the teacher's screen through the Windows Desktop Sharing API (RDP).</summary>
    public const string Rdp = "rdp";
}

// Payloads are plain classes (settable properties, parameterless constructor) for JavaScriptSerializer.

public sealed class ChallengePayload
{
    public string Nonce { get; set; } = "";
    public string TeacherName { get; set; } = "";
}

public sealed class StudentState
{
    public bool Locked { get; set; }
    public bool Viewing { get; set; }
    public string? LockImageHash { get; set; }

    /// <summary>How the teacher's screen reaches this PC while viewing (<see cref="Transport"/>).</summary>
    public string? Transport { get; set; }

    /// <summary>Quiz currently open on this PC (still there after a Wi-Fi drop, gone after a reboot).</summary>
    public string? QuizId { get; set; }

    /// <summary>
    /// Time left in that quiz when this was sent: -1 = no time limit, null = no quiz, or an agent older than this field
    /// (the teacher then cannot check the clock). The teacher compares it with its own and sends the time again.
    /// </summary>
    public int? QuizSecondsLeft { get; set; }

    /// <summary>The quiz on this PC was handed in by the end of the time.</summary>
    public bool QuizTimedOut { get; set; }

    /// <summary>The quiz on this PC waits for the teacher to start it (names typed, no questions yet).</summary>
    public bool QuizWaiting { get; set; }

    /// <summary>
    /// The name typed in that quiz (null: not yet). Sent with every state, so a name message lost or dropped on the
    /// way still reaches the teacher.
    /// </summary>
    public string? QuizName { get; set; }

    /// <summary>Wi-Fi network the PC is on (null: none, or no Wi-Fi adapter).</summary>
    public string? Ssid { get; set; }

    /// <summary>Keyboards of this Windows account, as "040C:0000040C" (1.3.80+).</summary>
    public List<string>? Keyboards { get; set; }

    /// <summary>The student asked for help and the teacher has not answered yet.</summary>
    public bool HelpRaised { get; set; }

    /// <summary>
    /// Freeze state of this PC: "frozen", "thawed", or null when neither Deep Freeze nor "تجميد قاعتي" is installed
    /// (for "تجميد قاعتي" only once its driver runs; see <see cref="Freez"/>).
    /// </summary>
    public string? DeepFreeze { get; set; }

    /// <summary>
    /// "تجميد قاعتي" on this PC (1.3.66+), null when not installed: frozen | thawed | safe-mode | not-attached |
    /// not-running | none (HKLM\SOFTWARE\Freez "Status").
    /// </summary>
    public string? Freez { get; set; }

    /// <summary>What the next restart does: frozen | thawed | thaw-once | unknown.</summary>
    public string? FreezNext { get; set; }

    /// <summary>Last step of its setup (copying, test-mode, installing, updates, done, secure-boot, deep-freeze, error).</summary>
    public string? FreezSetup { get; set; }

    /// <summary>Text of that step, for the teacher.</summary>
    public string? FreezSetupMessage { get; set; }

    /// <summary>Answer to the last <see cref="MsgType.Freez"/> request: "seq|ok|text" (ok = 1 or 0).</summary>
    public string? FreezNote { get; set; }

    /// <summary>Primary screen in pixels (the teacher's viewer sizes its picture with it).</summary>
    public int ScreenWidth { get; set; }
    public int ScreenHeight { get; set; }

    /// <summary>To-do list shown on this PC (null: none; agents older than 1.3.27 never have one).</summary>
    public string? TodoId { get; set; }

    /// <summary>The student closed the teacher's screen (allowed by the teacher, see <see cref="MsgType.ShareAllowClose"/>).</summary>
    public bool ShareClosed { get; set; }

    /// <summary>The last share is recorded on this PC and its "watch again" button is on the screen.</summary>
    public bool Replay { get; set; }
}

public sealed class HelloPayload
{
    public string PcName { get; set; } = "";
    public string User { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
    public string Version { get; set; } = "";
    public StudentState State { get; set; } = new();

    /// <summary>
    /// Windows session (one per seat) and process of the agent; 0 from agents before 1.3.8. Not an identity (both
    /// change at every sign-in): they tell a reconnecting agent from another seat that uses the same account.
    /// </summary>
    public int Session { get; set; }
    public int Pid { get; set; }

    /// <summary>
    /// How this PC runs administrator actions (<see cref="AdminMode"/>); null from agents before 1.3.37.
    /// </summary>
    public string? Admin { get; set; }

    /// <summary><see cref="Crypto.KeyId"/> of the teacher key installed on this PC (null: none).</summary>
    public string? AdminKeyId { get; set; }
}

public static class AdminMode
{
    /// <summary>The Windows account is an administrator: the agent itself has the rights.</summary>
    public const string Elevated = "elevated";

    /// <summary>Standard account, teacher key installed: requests signed by the teacher run through the SYSTEM task.</summary>
    public const string Key = "key";

    /// <summary>Standard account, no teacher key: only with an administrator's name and password.</summary>
    public const string None = "none";
}

public static class AdminKind
{
    public const string Command = "command";
    public const string Setup = "setup";

    /// <summary>A "تجميد قاعتي" request (<see cref="FreezPayload"/>), checked by the SYSTEM task that runs it.</summary>
    public const string Freez = "freez";
}

/// <summary>
/// What the teacher signs with its key for one PC. The student agent cannot make or change one (it only has the
/// public key), and an old one is refused (<see cref="Seq"/> only grows).
/// </summary>
public sealed class AdminRequest
{
    public string Kind { get; set; } = AdminKind.Command;

    /// <summary>Name of the PC it is meant for.</summary>
    public string Pc { get; set; } = "";
    public long Seq { get; set; }

    /// <summary>The command line (<see cref="AdminKind.Command"/>) or the setup's arguments (<see cref="AdminKind.Setup"/>).</summary>
    public string Command { get; set; } = "";

    /// <summary>SHA-256 of the setup file (<see cref="AdminKind.Setup"/>).</summary>
    public string Sha256 { get; set; } = "";
    public string Signature { get; set; } = "";

    public string SignedText() => $"admin|{Kind}|{(Pc ?? "").ToUpperInvariant()}|{Seq}|{(Sha256 ?? "").ToUpperInvariant()}|{Command}";
}

public sealed class AdminRunPayload
{
    public string Command { get; set; } = "";

    /// <summary>Signed by the teacher key, for PCs that hold it (null: the teacher has no key).</summary>
    public AdminRequest? Request { get; set; }

    /// <summary>For PCs without the key: an administrator account of that PC. Never stored on either side.</summary>
    public string? User { get; set; }
    public string? Password { get; set; }
}

public sealed class LockPayload
{
    public string Text { get; set; } = "";
    public double FontSize { get; set; }
    public string? ImageHash { get; set; }
}

public sealed class LockImagePayload
{
    public string Hash { get; set; } = "";
    public string Data { get; set; } = "";
}

public sealed class SharePayload
{
    /// <summary>Teacher address as seen by this student (for the TCP relay).</summary>
    public string Host { get; set; } = "";
    public int RelayPort { get; set; } = Ports.Relay;
    public string MulticastGroup { get; set; } = Defaults.MulticastGroup;
    public int MulticastPort { get; set; } = Ports.Multicast;

    /// <summary>Random per-share secret the student presents to the relay.</summary>
    public string Token { get; set; } = "";

    /// <summary>Skip multicast and use the relay directly.</summary>
    public bool ForceUnicast { get; set; }

    /// <summary>
    /// The video has no mouse pointer: it arrives as <see cref="MsgType.ShareCursor"/> messages, many times a second,
    /// and the student draws it above the video (smooth whatever the video's frame rate). Since 1.3.14.
    /// </summary>
    public bool SeparateCursor { get; set; }

    /// <summary>Size of the teacher's screen in pixels: the student scales the pointer like the picture.</summary>
    public int ScreenWidth { get; set; }
    public int ScreenHeight { get; set; }

    /// <summary>
    /// Experimental (exp/rdp-sharing): when set, the picture comes from the Windows Desktop Sharing API (RDP) instead
    /// of the H.264 stream: the student connects with this invitation and the per-share password, view only.
    /// </summary>
    public string? RdpInvitation { get; set; }
    public string? RdpPassword { get; set; }

    /// <summary>The students may close the shared screen (see <see cref="MsgType.ShareAllowClose"/>). Since 1.3.61.</summary>
    public bool AllowClose { get; set; }
}

public sealed class ShareAllowClosePayload
{
    public bool Allow { get; set; }
}

/// <summary>Position as a fraction of the teacher's screen (0..1); <see cref="Shape"/>: id of a <see cref="CursorShapePayload"/>.</summary>
public sealed class ShareCursorPayload
{
    public double X { get; set; }
    public double Y { get; set; }
    public bool Visible { get; set; } = true;
    public string Shape { get; set; } = "";

    /// <summary>
    /// The teacher is clicking (<see cref="PointerButton"/>): the student shows a mouse with that button in red, as in
    /// remote control. Since 1.3.62; older agents ignore it.
    /// </summary>
    public string Button { get; set; } = PointerButton.None;
}

/// <summary>A pointer picture (PNG, base64), sent once per share before the first position that uses it.</summary>
public sealed class CursorShapePayload
{
    public string Id { get; set; } = "";
    public string Png { get; set; } = "";
    public int HotX { get; set; }
    public int HotY { get; set; }
}

public sealed class CleanPayload
{
    public string[] AlwaysClose { get; set; } = new string[0];
    public string[] Protected { get; set; } = new string[0];
}

public sealed class ResultPayload
{
    public string Command { get; set; } = "";
    public bool Ok { get; set; }
    public string? Message { get; set; }
}

/// <summary>What <see cref="RunPayload"/> starts on the student PC.</summary>
public static class RunKind
{
    public const string Website = "website";
    public const string Program = "program";
    public const string Folder = "folder";
    public const string Command = "command";
}

public sealed class RunPayload
{
    public string Kind { get; set; } = RunKind.Website;

    /// <summary>Address, program path, folder path or command line (environment variables allowed).</summary>
    public string Target { get; set; } = "";

    /// <summary>Program arguments (<see cref="RunKind.Program"/> only).</summary>
    public string? Arguments { get; set; }

    /// <summary>
    /// <see cref="RunKind.Command"/> with administrator rights: kept with the teacher's recent commands only, such a
    /// command travels as <see cref="MsgType.AdminRun"/>.
    /// </summary>
    public bool Admin { get; set; }
}

public static class PowerAction
{
    public const string Shutdown = "shutdown";
    public const string Restart = "restart";
    public const string Logoff = "logoff";
}

public sealed class PowerPayload
{
    public string Action { get; set; } = PowerAction.Shutdown;
}

public sealed class ResolutionPayload
{
    /// <summary>Wanted size; 0×0 = the screen's native (largest) mode. The nearest supported mode is used.</summary>
    public int Width { get; set; }
    public int Height { get; set; }

    /// <summary>Put it back when the student changes it (kept by the PC while the add-on is on).</summary>
    public bool Keep { get; set; }
}

public static class FreezAction
{
    public const string Freeze = "freeze";
    public const string Thaw = "thaw";

    /// <summary>Thawed for <see cref="FreezPayload.Boots"/> restarts, then frozen again.</summary>
    public const string ThawOnce = "thaw-once";

    /// <summary>Sets the password of the control panel on the PC (<see cref="FreezPayload.Password"/>; empty removes it).</summary>
    public const string Password = "password";
    public const string Uninstall = "uninstall";
}

public sealed class FreezPayload
{
    public string Action { get; set; } = FreezAction.Freeze;
    public int Boots { get; set; }

    /// <summary>Restart the PC when it worked (freeze and thaw apply at the next start).</summary>
    public bool Restart { get; set; }

    /// <summary>The new panel password (<see cref="FreezAction.Password"/>). Over the encrypted channel only.</summary>
    public string Password { get; set; } = "";

    /// <summary>
    /// Signed by the teacher key (<see cref="AdminKind.Freez"/>, <see cref="AdminRequest.Command"/> =
    /// <see cref="SignedCommand"/>). A PC without that key takes the request only from an administrator account.
    /// </summary>
    public AdminRequest? Request { get; set; }

    /// <summary>What the signature covers; the password only as a tag made with the class key.</summary>
    public static string SignedCommand(string action, int boots, bool restart, string passwordTag) =>
        $"freez|{action}|{boots}|{(restart ? 1 : 0)}|{passwordTag}";

    public static string PasswordTag(byte[] classKey, string action, string password) =>
        action == FreezAction.Password ? Crypto.HmacBase64(classKey, "freez-password|" + password) : "";
}

public sealed class DeepFreezePayload
{
    /// <summary>true: restart Frozen (protected again). false: restart Thawed (changes kept until re-frozen).</summary>
    public bool Frozen { get; set; }

    /// <summary>The Deep Freeze password. Sent over the encrypted channel; never logged or written in the clear.</summary>
    public string Password { get; set; } = "";
}

/// <summary>Where received files go on the student PC.</summary>
public static class FileDestination
{
    public const string Desktop = "desktop";
}

public sealed class OfferedFile
{
    public string Name { get; set; } = "";
    public long Size { get; set; }

    /// <summary>
    /// Of the file (null from a teacher older than 1.3.25): a copy damaged on the way is downloaded again, and a file
    /// already there with the same content is not downloaded at all (a resend, the other seat of a multiseat PC).
    /// </summary>
    public string? Sha256 { get; set; }
}

/// <summary>
/// Files the student downloads from the teacher's file server (TCP <see cref="Ports.Files"/>): for each file it
/// connects, sends four lines (id, token, file index, offset) and receives an 8-byte length (-1 = refused)
/// followed by the bytes from that offset, so an interrupted download resumes.
/// </summary>
public sealed class FileOfferPayload
{
    public string Id { get; set; } = "";
    public string Token { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = Ports.Files;
    public List<OfferedFile> Files { get; set; } = new();

    /// <summary><see cref="FileDestination.Desktop"/> or a full folder path.</summary>
    public string Destination { get; set; } = FileDestination.Desktop;

    /// <summary>Replace a file with the same name; otherwise the new one is saved as "name (2).ext".</summary>
    public bool Overwrite { get; set; }

    /// <summary>
    /// With <see cref="Overwrite"/>: a program that has the old file open (Excel, Word...) is closed, without saving,
    /// so the file can be replaced. Otherwise such a file is reported as in use.
    /// </summary>
    public bool CloseUsers { get; set; }
}

/// <summary>
/// New student setup: downloaded like a sent file, then run silently by the agent (which runs as administrator). The
/// answer is a <see cref="MsgType.Result"/> for <see cref="MsgType.Upgrade"/>; the new version shows in the next
/// <see cref="HelloPayload"/>.
/// </summary>
public sealed class UpgradePayload
{
    public FileOfferPayload Offer { get; set; } = new();

    /// <summary>Of the setup: a download damaged on the way is not run.</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>Version of the setup ("1.2.1"), null if it has none.</summary>
    public string? Version { get; set; }

    /// <summary>Signed by the teacher key: lets a standard account install it through the SYSTEM task (1.3.37+).</summary>
    public AdminRequest? Request { get; set; }
}

public sealed class FileProgressPayload
{
    public string Id { get; set; } = "";
    public int Percent { get; set; }
    public bool Done { get; set; }
    public string? Error { get; set; }

    /// <summary>With <see cref="Done"/>: how many of the files were already there, with the same content (not copied again).</summary>
    public int Existed { get; set; }
}

/// <summary>Student -> teacher: asks permission to upload files (TCP <see cref="Ports.Files"/>).</summary>
public sealed class StudentFileSendPayload
{
    public string Id { get; set; } = "";
    public List<OfferedFile> Files { get; set; } = new();
}

/// <summary>Teacher -> student: accepts (with an upload token) or refuses a <see cref="StudentFileSendPayload"/>.</summary>
public sealed class StudentFileAckPayload
{
    public string Id { get; set; } = "";
    public bool Accepted { get; set; }
    public string Token { get; set; } = "";
    public int Port { get; set; } = Ports.Files;
    public string? Error { get; set; }
}

/// <summary>Teacher -> student: all files of the upload were saved (or failed).</summary>
public sealed class StudentFileDonePayload
{
    public string Id { get; set; } = "";
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public int SavedCount { get; set; }
}

/// <summary>Class-wide limits on the student accounts (Windows policies), kept by the student PC until changed.</summary>
public sealed class RestrictionsPayload
{
    /// <summary>The Ctrl+Alt+Del screen offers nothing: no lock, change password, sign out or shut down.</summary>
    public bool BlockCtrlAltDel { get; set; }

    /// <summary>Task Manager (and Ctrl+Shift+Esc) disabled at all times, not only while locked.</summary>
    public bool DisableTaskManager { get; set; }

    /// <summary>No network icon in the notification area (Windows 7–10; Windows 11 keeps it in Quick Settings).</summary>
    public bool HideNetworkIcon { get; set; }

    /// <summary>
    /// No sleep, screen saver or monitor off while the agent runs, and no power saving on the network adapters (Wi-Fi
    /// in power save misses the teacher's beacons). On when a teacher older than 1.3.18 does not send it.
    /// </summary>
    public bool KeepAwake { get; set; } = true;

    /// <summary>Every keyboard layout that is not French or Arabic is removed from the student's account (1.3.19+).</summary>
    public bool KeyboardsFrArOnly { get; set; }

    /// <summary>French (AZERTY) and Arabic keyboards are added to the student's account when missing (1.3.19+).</summary>
    public bool KeyboardsAddFrAr { get; set; }

    /// <summary>
    /// Keyboards the student may use (1.3.80+), as "040C:0000040C" (<see cref="KeyboardLayouts"/>); empty = no check, or
    /// an older teacher: then the two options above count. New teachers still send those for older students, when the
    /// list is French and Arabic.
    /// </summary>
    public List<string> KeyboardsAllowed { get; set; } = new();

    /// <summary>The keyboards that are not in <see cref="KeyboardsAllowed"/> are removed.</summary>
    public bool KeyboardsRemoveOthers { get; set; }

    /// <summary>One of <see cref="KeyboardsAllowed"/> is added for each of their languages that has none.</summary>
    public bool KeyboardsAddMissing { get; set; }

    /// <summary>Wi-Fi networks the PC may use; empty = no check. Another network: warning, then back to one of these.</summary>
    public List<string> AllowedSsids { get; set; } = new();
    public string WifiWarning { get; set; } = "";

    /// <summary>
    /// Airplane mode cannot be turned on while <see cref="AllowedSsids"/> is not empty (1.3.64+): a student in airplane
    /// mode had left the class network for good. Off when an older teacher does not send it.
    /// </summary>
    public bool BlockAirplaneMode { get; set; }

    /// <summary>The "screen resolution" add-on is on: a resolution the teacher asked to keep is put back (1.3.64+).</summary>
    public bool ResolutionAddon { get; set; }

    /// <summary>
    /// The teacher program's language ("ar", "fr", "en", "ru"; 1.3.69+): the student program shows the same one. Empty
    /// (older teacher): the student keeps its own. Older students ignore it and stay Arabic.
    /// </summary>
    public string Language { get; set; } = "";
    public int WifiReturnSeconds { get; set; } = 3;
}

public sealed class WifiNetwork
{
    public string Ssid { get; set; } = "";

    /// <summary>0–100.</summary>
    public int Signal { get; set; }

    /// <summary>This PC is connected to it.</summary>
    public bool Connected { get; set; }
}

public sealed class WifiNetworksPayload
{
    public List<WifiNetwork> Networks { get; set; } = new();
}

/// <summary>The student left the allowed networks (sent once the PC is back in touch with the teacher).</summary>
public sealed class WifiEventPayload
{
    public string? FromSsid { get; set; }
    public DateTime At { get; set; }

    /// <summary>The PC was put back on an allowed network; false = it gave up after the last attempt.</summary>
    public bool Returned { get; set; }
}

public sealed class HelpPayload
{
    public bool Raised { get; set; }
}

/// <summary>Sent every 30 s by the student, only when something changed.</summary>
public sealed class ActivityPayload
{
    /// <summary>Since the last keyboard or mouse input.</summary>
    public int IdleSeconds { get; set; }

    /// <summary>Process name and window title of the window in front.</summary>
    public string? ForegroundApp { get; set; }

    /// <summary>Nobody sees this session: a stopped multiseat seat (disconnected, its programs still run).</summary>
    public bool Disconnected { get; set; }
}

/// <summary>The teacher watches one student's screen: the student connects to <see cref="Host"/>:<see cref="Port"/>.</summary>
public sealed class ViewStartPayload
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = Ports.View;
    public string Token { get; set; } = "";
    public int Fps { get; set; } = 10;
    public int MaxHeight { get; set; } = 1080;
    public int BitrateKbps { get; set; } = 1000;

    /// <summary>Show the student a small "the teacher is watching" badge.</summary>
    public bool ShowNotice { get; set; } = true;

    /// <summary>The teacher may take over the mouse and keyboard (<see cref="MsgType.Input"/>).</summary>
    public bool AllowControl { get; set; }
}

public static class PointerButton
{
    public const string None = "";
    public const string Left = "left";
    public const string Right = "right";
}

/// <summary>The teacher's mouse over the viewer, shown as a big pointer on the student's screen. X, Y: 0–1.</summary>
public sealed class PointerPayload
{
    public double X { get; set; }
    public double Y { get; set; }
    public string Button { get; set; } = PointerButton.None;
    public bool Visible { get; set; } = true;
}

public static class InputKind
{
    public const string Move = "move";
    public const string Down = "down";
    public const string Up = "up";
    public const string Wheel = "wheel";
    public const string Key = "key";

    /// <summary>The teacher turned control on or off (the student's notice changes).</summary>
    public const string Control = "control";
}

/// <summary>Remote control: one mouse or keyboard event, X, Y: 0–1 of the student's primary screen.</summary>
public sealed class InputPayload
{
    public string Kind { get; set; } = InputKind.Move;
    public double X { get; set; }
    public double Y { get; set; }
    public string Button { get; set; } = PointerButton.Left;
    public int Delta { get; set; }
    public int ScanCode { get; set; }
    public bool Extended { get; set; }
    public bool KeyUp { get; set; }
    public bool On { get; set; }
}

public sealed class ThumbStartPayload
{
    public int Width { get; set; } = 320;
    public int IntervalMs { get; set; } = 3000;
}

public sealed class ThumbnailPayload
{
    /// <summary>JPEG, base64.</summary>
    public string Data { get; set; } = "";
}

// ---------------------------------------------------------------- quiz (the correct answers never leave the teacher)

public sealed class QuizAnswerChoice
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";

    /// <summary>JPEG, base64.</summary>
    public string? Image { get; set; }
}

public sealed class QuizQuestionPayload
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Image { get; set; }
    public List<QuizAnswerChoice> Answers { get; set; } = new();

    /// <summary>Several answers can be ticked (the student is told so, not how many are correct).</summary>
    public bool Multiple { get; set; }

    /// <summary>What the question is worth: 0.5, 1, 1.5 or 2.</summary>
    public double Points { get; set; } = 1;

    /// <summary>
    /// "" = multiple choice; <see cref="QuizKinds.Order"/> or <see cref="QuizKinds.Gaps"/> (1.3.39+; older agents show
    /// the items as ordinary answers).
    /// </summary>
    public string Kind { get; set; } = "";

    /// <summary>Gaps: the gaps are boxes on <see cref="Image"/> (else "[1]", "[2]"... in <see cref="Text"/>).</summary>
    public bool GapsOnImage { get; set; }

    /// <summary>
    /// Gaps on the picture: the boxes do not hide what is under them (the student sees the button and puts its name on
    /// it), the card shows as a label under the box. Older agents ignore it and cover the boxes.
    /// </summary>
    public bool GapsKeepPicture { get; set; }

    /// <summary>Gaps on the picture (<see cref="GapsOnImage"/>).</summary>
    public List<QuizGapPayload> Gaps { get; set; } = new();
}

/// <summary>A gap on the question's picture, in fractions of the picture's width and height (0..1).</summary>
public sealed class QuizGapPayload
{
    public int Number { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
}

/// <summary>
/// The question kinds besides multiple choice. Order: the answer is every item id, in the student's order (the items
/// arrive shuffled). Gaps: the student drags cards (words or pictures) into the gaps; the answer is one
/// "gap=card id" entry per gap filled (<see cref="GapAnswer"/>).
/// </summary>
public static class QuizKinds
{
    public const string Order = "order";
    public const string Gaps = "gaps";

    /// <summary>A gap in the question text: "[1]" to "[9]".</summary>
    public static readonly System.Text.RegularExpressions.Regex Marker = new(@"\[([1-9])\]");

    /// <summary>The gaps written in a text, in reading order, each once.</summary>
    public static List<int> TextGaps(string? text)
    {
        var list = new List<int>();
        foreach (System.Text.RegularExpressions.Match m in Marker.Matches(text ?? ""))
        {
            int n = m.Groups[1].Value[0] - '0';
            if (!list.Contains(n)) list.Add(n);
        }
        return list;
    }

    public static string GapAnswer(int gap, string cardId) => gap.ToString(System.Globalization.CultureInfo.InvariantCulture) + "=" + cardId;

    public static bool TryParseGap(string entry, out int gap, out string cardId)
    {
        gap = 0;
        cardId = "";
        int eq = entry.IndexOf('=');
        if (eq <= 0 || !int.TryParse(entry.Substring(0, eq), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out gap)) return false;
        cardId = entry.Substring(eq + 1);
        return cardId.Length > 0;
    }
}

public sealed class QuizStartPayload
{
    /// <summary>New for each time the teacher starts a quiz; messages about older quizzes are ignored.</summary>
    public string QuizId { get; set; } = "";
    public string Title { get; set; } = "";
    public bool ShuffleAnswers { get; set; } = true;

    /// <summary>False: the questions in the teacher's order. Teachers older than this field: always random.</summary>
    public bool ShuffleQuestions { get; set; } = true;
    public List<QuizQuestionPayload> Questions { get; set; } = new();

    /// <summary>فرض / امتحان / نشاط, the class (القسم) and the group (الفوج), as the teacher entered them before starting.</summary>
    public string Kind { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Group { get; set; } = "";

    /// <summary>The teacher confirms each name, answer and hand-in (<see cref="MsgType.QuizAck"/>), 1.3.18+.</summary>
    public bool Acks { get; set; }

    /// <summary>Text size in percent of the normal size: smaller makes it harder to read the neighbour's screen.</summary>
    public int FontPercent { get; set; } = 100;

    /// <summary>Time left when sent, in seconds (null = no time limit). Seconds, not a clock time: the PCs' clocks differ.</summary>
    public int? SecondsLeft { get; set; }

    /// <summary>When resent (PC rebooted, wrong name): what the student had already entered.</summary>
    public string? Name { get; set; }

    /// <summary>
    /// The students type their names, then wait until the teacher starts (<see cref="MsgType.QuizBegin"/>); the clock
    /// starts then. Agents older than this field start at once.
    /// </summary>
    public bool Waiting { get; set; }

    /// <summary>While <see cref="Waiting"/>: the time the quiz will last, in seconds (null = no limit), shown on the name page.</summary>
    public int? Duration { get; set; }

    /// <summary>
    /// Sent again by "start over": the name and answers shown on the PC are dropped. Otherwise a copy of a quiz
    /// already shown keeps what the student entered that the teacher had not received yet.
    /// </summary>
    public bool Reset { get; set; }

    /// <summary>Question id → the first answer ticked: for agents older than 1.3.0, which know one answer per question.</summary>
    public Dictionary<string, string> Answers { get; set; } = new();

    /// <summary>Question id → every answer ticked.</summary>
    public Dictionary<string, List<string>> Selections { get; set; } = new();

    /// <summary>
    /// The class list from the school's marks file (1.3.49+): the student picks their name instead of typing it.
    /// Null or empty = the name is typed freely (also by older agents, which ignore these fields).
    /// </summary>
    public List<string>? Roster { get; set; }

    /// <summary>The student chooses from the whole list (no typing); otherwise typing shows the names that match.</summary>
    public bool RosterPickOnly { get; set; }

    /// <summary>A name that is not in <see cref="Roster"/> may be typed (a new student, a name missing from the file).</summary>
    public bool RosterOthers { get; set; }
}

/// <summary>Comparing student names typed by hand with those of the school's list.</summary>
public static class QuizNames
{
    /// <summary>
    /// Without diacritics and tatweel, أ إ آ ٱ → ا, ة → ه, ى → ي, single spaces, lower case: "بن قدّور  آية" and
    /// "بن قدور اية" are the same name.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new System.Text.StringBuilder(text!.Length);
        bool space = false;
        foreach (var raw in text)
        {
            var c = raw;
            if ((c >= 'ً' && c <= 'ٟ') || c == 'ٰ' || c == 'ـ' || c == '‎' || c == '‏') continue;
            if (c == 'أ' || c == 'إ' || c == 'آ' || c == 'ٱ') c = 'ا';
            else if (c == 'ة') c = 'ه';
            else if (c == 'ى') c = 'ي';
            if (char.IsWhiteSpace(c) || c == '-' || c == '_')
            {
                space = sb.Length > 0;
                continue;
            }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Each word typed starts a different word of the name, in any order: "بن ق" and "اية" both find "بن قدور آية".
    /// </summary>
    public static bool Matches(string name, string typed)
    {
        var words = Normalize(name).Split(' ').ToList();
        var parts = Normalize(typed).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        // The whole typed text at the start of a word (it may span two words: "بن ق").
        var full = " " + Normalize(name);
        if (full.Contains(" " + Normalize(typed))) return true;
        foreach (var p in parts)
        {
            int i = words.FindIndex(w => w.StartsWith(p, StringComparison.Ordinal));
            if (i < 0) return false;
            words.RemoveAt(i);
        }
        return true;
    }

    public static bool Same(string a, string b) => Normalize(a) == Normalize(b);

    /// <summary>
    /// Names close to what was typed although spelled differently ("بن على احمد" for "بن علي أحمد" is already the
    /// same; "بلعلي احمد" for "بن علي أحمد" is close): letters changed, added or left out, counted on the normalized
    /// names, at most one in five letters. Best first.
    /// </summary>
    public static List<string> Close(IEnumerable<string> names, string typed, int max = 6)
    {
        var t = Normalize(typed);
        if (t.Length < 3) return new List<string>();
        int limit = Math.Max(2, t.Length / 5);
        return names
            .Select(n => new { Name = n, D = Distance(Normalize(n), t) })
            .Where(x => x.D <= limit)
            .OrderBy(x => x.D)
            .Take(max)
            .Select(x => x.Name)
            .ToList();
    }

    /// <summary>Letters to change, add or remove to turn one text into the other (Levenshtein).</summary>
    public static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            var swap = prev; // no ValueTuple on net45
            prev = cur;
            cur = swap;
        }
        return prev[b.Length];
    }
}

public sealed class QuizNamePayload
{
    public string QuizId { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Numbers the student's quiz messages for <see cref="MsgType.QuizAck"/>; 0 from agents older than 1.3.18.</summary>
    public long Seq { get; set; }
}

public sealed class QuizAnswerPayload
{
    public string QuizId { get; set; } = "";
    public string QuestionId { get; set; } = "";

    /// <summary>The first answer ticked ("" = none): what teachers older than 1.3.0 read.</summary>
    public string AnswerId { get; set; } = "";

    /// <summary>Every answer ticked now (empty: the student unticked them all); null from agents older than 1.3.0.</summary>
    public List<string>? AnswerIds { get; set; }

    public long Seq { get; set; }
}

public sealed class QuizAtPayload
{
    public string QuizId { get; set; } = "";

    /// <summary>"" = no question (typing the name, or handed in).</summary>
    public string QuestionId { get; set; } = "";
}

public sealed class QuizSubmitPayload
{
    public string QuizId { get; set; } = "";

    /// <summary>Sent by the PC itself when the time ran out (not by the student).</summary>
    public bool TimeUp { get; set; }

    public long Seq { get; set; }
}

/// <summary>Teacher -> student: that quiz message arrived (it is no longer sent again).</summary>
public sealed class QuizAckPayload
{
    public string QuizId { get; set; } = "";
    public long Seq { get; set; }
}

/// <summary>The teacher added time (or set a limit during the quiz).</summary>
public sealed class QuizTimePayload
{
    public string QuizId { get; set; } = "";
    public int? SecondsLeft { get; set; }
}

/// <summary>
/// The correction of one student, shown on their screen until they close it. Data, not pictures of pages: the
/// student's program draws the same cards as the teacher's report (<see cref="QuizCards"/>), so only the texts and
/// each picture once travel on the Wi-Fi (a few KB for a quiz without pictures, against about 0.5 MB as page images).
/// </summary>
public sealed class QuizReviewPayload
{
    /// <summary>First student program that shows it (older ones ignore the message).</summary>
    public static readonly Version Since = new(1, 3, 54);

    public string QuizId { get; set; } = "";
    public string Title { get; set; } = "";

    /// <summary>"فرض — 3 م 2 — الفوج 1    2026/11/23  10:15"</summary>
    public string Subtitle { get; set; } = "";
    public string? Name { get; set; }

    /// <summary>Points obtained, out of <see cref="OutOf"/>.</summary>
    public double Points { get; set; }
    public double OutOf { get; set; }

    /// <summary>The correction closes by itself after this time (0 = only by the student or the teacher): not left open for the next group.</summary>
    public int CloseAfterMinutes { get; set; } = 10;

    public List<QuizReviewQuestion> Questions { get; set; } = new();

    /// <summary>Picture key → JPEG in base64; a picture used twice is sent once.</summary>
    public Dictionary<string, string> Images { get; set; } = new();
}

/// <summary>One question of a correction, in the teacher's order and numbering.</summary>
public sealed class QuizReviewQuestion
{
    public int Number { get; set; }

    /// <summary>"" = multiple choice, <see cref="QuizKinds.Order"/>, <see cref="QuizKinds.Gaps"/>.</summary>
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";

    /// <summary>Key in <see cref="QuizReviewPayload.Images"/>.</summary>
    public string? Image { get; set; }
    public double Points { get; set; }
    public double Earned { get; set; }

    /// <summary>"correct", "partial", "wrong", or "" (not answered).</summary>
    public string Mark { get; set; } = "";
    public bool Multiple { get; set; }

    /// <summary>
    /// Choice: every answer (<see cref="QuizReviewAnswer.Correct"/>). Order: the items in the right order. Gaps: the
    /// cards, each with the gap it fills (0 = an extra card).
    /// </summary>
    public List<QuizReviewAnswer> Answers { get; set; } = new();

    /// <summary>What the student gave: the answers ticked, the items in their order, or "gap=card" entries.</summary>
    public List<string> Given { get; set; } = new();

    /// <summary>Gaps: their numbers in reading order; on the picture, the boxes.</summary>
    public List<int> GapNumbers { get; set; } = new();
    public bool GapsOnImage { get; set; }
    public bool GapsKeepPicture { get; set; }
    public List<QuizGapPayload> Gaps { get; set; } = new();

    /// <summary>Two cards with the same word and picture can take each other's place.</summary>
    public bool IsRightCard(int gap, string cardId)
    {
        var placed = Answers.FirstOrDefault(a => a.Id == cardId);
        var right = Answers.FirstOrDefault(a => a.Gap == gap);
        return placed is not null && right is not null && placed.Content == right.Content;
    }

    /// <summary>
    /// The links of the student's order and whether each is right: start → first item, each item → the next, last
    /// item → end (the way order questions are marked).
    /// </summary>
    public List<bool> OrderLinks()
    {
        var index = Given.Select(id => Answers.FindIndex(a => a.Id == id)).Where(i => i >= 0).ToList();
        var result = new List<bool>();
        if (index.Count == 0) return result;
        result.Add(index[0] == 0);
        for (int i = 0; i + 1 < index.Count; i++) result.Add(index[i + 1] == index[i] + 1);
        result.Add(index[index.Count - 1] == Answers.Count - 1);
        return result;
    }
}

public sealed class QuizReviewAnswer
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";

    /// <summary>Key in <see cref="QuizReviewPayload.Images"/>.</summary>
    public string? Image { get; set; }
    public bool Correct { get; set; }
    public int Gap { get; set; }

    internal string Content => (Text ?? "").Trim() + "|" + (Image ?? "");
}

public sealed class QuizScorePayload
{
    public string QuizId { get; set; } = "";

    /// <summary>Rounded down, for agents older than 1.3.0.</summary>
    public int Score { get; set; }
    public int Total { get; set; }

    /// <summary>Points obtained, out of <see cref="OutOf"/> (halves possible).</summary>
    public double Points { get; set; }
    public double OutOf { get; set; }
}

/// <summary>The teacher changed the text size during the quiz.</summary>
public sealed class QuizFontPayload
{
    public string QuizId { get; set; } = "";
    public int FontPercent { get; set; } = 100;
}

// ---------------------------------------------------------------- class registration

/// <summary>Teacher -> student: show the "type your name" page. Agents older than 1.3.1 ignore it.</summary>
public sealed class RegisterStartPayload
{
    public string Id { get; set; } = "";

    /// <summary>"1ع5 فوج2", shown on top of the page.</summary>
    public string ClassName { get; set; } = "";

    /// <summary>Students who may share this PC (1 or 2).</summary>
    public int MaxNames { get; set; } = 2;

    /// <summary>Names already registered at this PC for that class (to correct them).</summary>
    public List<string> Names { get; set; } = new();
}

public sealed class RegisterStopPayload
{
    public string Id { get; set; } = "";
}

/// <summary>Student -> teacher: who sits at this PC.</summary>
public sealed class RegisterNamesPayload
{
    public string Id { get; set; } = "";
    public List<string> Names { get; set; } = new();
}

// ---------------------------------------------------------------- handing out the quiz reports

/// <summary>
/// Teacher -> student: show the "pick your class, type your name" page for the reports of one quiz. The names are
/// those of the reports (a name the same twice in a class carries its date and PC, so each label is unique).
/// </summary>
public sealed class ResultsStartPayload
{
    /// <summary>First student program that shows the page.</summary>
    public static readonly Version Since = new(1, 3, 59);

    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public List<ResultsClass> Classes { get; set; } = new();
}

public sealed class ResultsClass
{
    public string Name { get; set; } = "";
    public List<string> Names { get; set; } = new();
}

/// <summary>Teacher -> student (<see cref="MsgType.ResultsStop"/>): close the page; "" = whatever page is shown.</summary>
public sealed class ResultsStopPayload
{
    public string Id { get; set; } = "";
}

/// <summary>Student -> teacher: the report of this name (a label of <see cref="ResultsClass.Names"/>).</summary>
public sealed class ResultsRequestPayload
{
    public string Id { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Name { get; set; } = "";
}

/// <summary>Teacher -> student: the report asked for, or why there is none.</summary>
public sealed class ResultsFilePayload
{
    public string Id { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>
    /// The PDF ("الفصل الثالث - بن علي أحمد.pdf", 1–3 MB with pictures), downloaded from the file server like sent
    /// files (resumes after a Wi-Fi drop, a few PCs at a time) to the desktop; null with <see cref="Error"/>.
    /// </summary>
    public FileOfferPayload? Offer { get; set; }
    public string? Error { get; set; }
}

// ---------------------------------------------------------------- to-do list

public sealed class TodoTask
{
    /// <summary>Stays the same when the teacher edits the list, so a tick is kept.</summary>
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>Teacher -> student: show (or update) the list on the edge of the screen.</summary>
public sealed class TodoStartPayload
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public List<TodoTask> Tasks { get; set; } = new();

    /// <summary>Ids of the tasks this PC had ticked (sent again after a reboot); the student's own ticks win otherwise.</summary>
    public List<string> Done { get; set; } = new();
}

/// <summary>Teacher -> student (<see cref="MsgType.TodoStop"/>): close the list; "" = whatever list is shown.</summary>
public sealed class TodoStopPayload
{
    public string Id { get; set; } = "";
}

/// <summary>Student -> teacher: the tasks ticked now.</summary>
public sealed class TodoProgressPayload
{
    public string Id { get; set; } = "";
    public List<string> Done { get; set; } = new();
}

public static class NetTestMode
{
    /// <summary>The teacher sends one multicast stream; every PC counts what reaches it.</summary>
    public const string Multicast = "multicast";

    /// <summary>One PC: response time, then the teacher sends as fast as it can, then the PC does.</summary>
    public const string Tcp = "tcp";
}

/// <summary>Teacher -> student: take part in a network test.</summary>
public sealed class NetTestPayload
{
    public string Id { get; set; } = "";
    public string Mode { get; set; } = NetTestMode.Multicast;

    /// <summary>TCP: where to connect, and the token to present.</summary>
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Token { get; set; } = "";

    /// <summary>Multicast: group to join (port <see cref="Port"/>).</summary>
    public string Group { get; set; } = Defaults.MulticastGroup;

    /// <summary>Length of each phase (multicast: the stream; TCP: download, then upload).</summary>
    public int Seconds { get; set; } = 3;
}

/// <summary>Student -> teacher: what the PC measured.</summary>
public sealed class NetTestResultPayload
{
    public string Id { get; set; } = "";
    public string Mode { get; set; } = "";
    public bool Ok { get; set; }
    public string? Error { get; set; }

    /// <summary>Bytes received and the time between the first and the last one.</summary>
    public long Bytes { get; set; }
    public long Millis { get; set; }

    /// <summary>Multicast: datagrams received (the teacher knows how many it sent).</summary>
    public long Packets { get; set; }
}

/// <summary>Multicast test datagrams: "THNT", test id hash (int), sequence (long; -1 = end of the test), filler.</summary>
public static class NetTestPacket
{
    public const int Size = 1400;
    public const int HeaderSize = 16;
    public static readonly byte[] Magic = { (byte)'T', (byte)'H', (byte)'N', (byte)'T' };

    /// <summary>Stable across .NET versions (string.GetHashCode is not).</summary>
    public static int IdHash(string id)
    {
        unchecked
        {
            int h = (int)2166136261;
            foreach (char c in id) h = (h ^ c) * 16777619;
            return h;
        }
    }
}
