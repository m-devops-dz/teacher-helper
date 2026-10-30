namespace TeacherHelper.Shared;

public static class Ports
{
    /// <summary>UDP: the teacher broadcasts a signed beacon here so students can find it.</summary>
    public const int Discovery = 47700;

    /// <summary>TCP: students keep a persistent control connection to the teacher on this port.</summary>
    public const int Control = 47701;
}

public static class Defaults
{
    public const string ClassPassword = "teacher-helper";
    public const string StreamApp = "Desktop";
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
    public const string Pair = "pair";

    // Student -> teacher
    public const string Status = "status";
    public const string Result = "result";

    // Reserved for the next version (student thumbnails, help requests, text messages)
    public const string Thumbnail = "thumbnail";
    public const string HelpRequest = "help";
    public const string TextMessage = "message";
}

public sealed record ChallengePayload(string Nonce, string TeacherName);

public sealed record StudentState(bool Locked, bool Viewing, bool Paired, bool MoonlightFound, string? LockImageHash);

public sealed record HelloPayload(string PcName, string User, string Ip, string Mac, string Version, StudentState State);

public sealed record LockPayload(string Text, double FontSize, string? ImageHash);

public sealed record LockImagePayload(string Hash, string Data);

public sealed record SharePayload(string Host, string App, int Width, int Height, int Fps, int BitrateKbps);

public sealed record CleanPayload(string[] AlwaysClose, string[] Protected);

public sealed record PairPayload(string Host, string Pin);

public sealed record ResultPayload(string Command, bool Ok, string? Message);
