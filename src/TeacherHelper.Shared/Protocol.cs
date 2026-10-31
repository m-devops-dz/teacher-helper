namespace TeacherHelper.Shared;

public static class Ports
{
    /// <summary>UDP: the teacher broadcasts a signed beacon here so students can find it.</summary>
    public const int Discovery = 47700;

    /// <summary>TCP: students keep a persistent control connection to the teacher on this port.</summary>
    public const int Control = 47701;

    /// <summary>TCP: per-student copy of the screen stream, for PCs that do not receive the multicast.</summary>
    public const int Relay = 47702;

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

    // Student -> teacher
    public const string Status = "status";
    public const string Result = "result";

    // Reserved for the next version (student thumbnails, help requests, text messages)
    public const string Thumbnail = "thumbnail";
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
