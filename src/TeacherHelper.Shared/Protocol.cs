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

    /// <summary>UDP multicast: one copy of the screen stream for the whole class.</summary>
    public const int Multicast = 47710;
}

public static class Defaults
{
    public const string ClassPassword = "teacher-helper";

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

    // Teacher -> student
    public const string Lock = "lock";
    public const string Unlock = "unlock";
    public const string LockImage = "lockImage";
    public const string ShareStart = "shareStart";
    public const string ShareStop = "shareStop";
    public const string Clean = "clean";
    public const string Run = "run";
    public const string Power = "power";
    public const string FileOffer = "fileOffer";
    public const string ThumbStart = "thumbStart";
    public const string ThumbStop = "thumbStop";
    public const string QuizStart = "quizStart";
    public const string QuizStop = "quizStop";
    public const string QuizScore = "quizScore";

    // Student -> teacher
    public const string Status = "status";
    public const string Result = "result";
    public const string FileProgress = "fileProgress";
    public const string Thumbnail = "thumbnail";
    public const string QuizName = "quizName";
    public const string QuizAnswer = "quizAnswer";
    public const string QuizSubmit = "quizSubmit";

    // Reserved for the next version (help requests, text messages)
    public const string HelpRequest = "help";
    public const string TextMessage = "message";
}

public static class Transport
{
    public const string Multicast = "multicast";
    public const string Unicast = "unicast";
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
}

public sealed class HelloPayload
{
    public string PcName { get; set; } = "";
    public string User { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
    public string Version { get; set; } = "";
    public StudentState State { get; set; } = new();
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

/// <summary>Where received files go on the student PC.</summary>
public static class FileDestination
{
    public const string Desktop = "desktop";
}

public sealed class OfferedFile
{
    public string Name { get; set; } = "";
    public long Size { get; set; }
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
}

public sealed class FileProgressPayload
{
    public string Id { get; set; } = "";
    public int Percent { get; set; }
    public bool Done { get; set; }
    public string? Error { get; set; }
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
}

public sealed class QuizStartPayload
{
    /// <summary>New for each time the teacher starts a quiz; messages about older quizzes are ignored.</summary>
    public string QuizId { get; set; } = "";
    public string Title { get; set; } = "";
    public bool ShuffleAnswers { get; set; } = true;
    public List<QuizQuestionPayload> Questions { get; set; } = new();

    /// <summary>When resent (PC rebooted, wrong name): what the student had already entered.</summary>
    public string? Name { get; set; }
    public Dictionary<string, string> Answers { get; set; } = new();
}

public sealed class QuizNamePayload
{
    public string QuizId { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class QuizAnswerPayload
{
    public string QuizId { get; set; } = "";
    public string QuestionId { get; set; } = "";
    public string AnswerId { get; set; } = "";
}

public sealed class QuizSubmitPayload
{
    public string QuizId { get; set; } = "";
}

public sealed class QuizScorePayload
{
    public string QuizId { get; set; } = "";
    public int Score { get; set; }
    public int Total { get; set; }
}
