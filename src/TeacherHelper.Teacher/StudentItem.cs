using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name!);
        return true;
    }

    protected void Raise(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

public enum StudentStateKind { Offline, WrongPassword, Online, Locked, Viewing }

/// <summary>One student PC tile. A PC is recognised by its MAC address (names and IPs can change).</summary>
public sealed class StudentItem : ObservableObject
{
    string _pcName;
    string? _alias, _ip, _user, _note, _progress, _mac;
    bool _online, _locked, _viewing;
    string? _transport;
    DateTime? _lastSeen;
    ImageSource? _thumbnail;
    string? _ssid, _foregroundApp, _version;
    bool _helpRaised;
    int _idleSeconds;

    /// <summary>A PC idle this long (no keyboard or mouse) gets the "idle" badge; 0 = never. Set from the settings.</summary>
    public static int IdleThresholdSeconds { get; set; } = 180;

    public StudentItem(string pcName, string? mac)
    {
        _pcName = pcName;
        _mac = mac;
    }

    public string PcName
    {
        get => _pcName;
        set { if (Set(ref _pcName, value)) Raise(nameof(DisplayName), nameof(TileName), nameof(FirstName), nameof(PcLabel), nameof(ToolTipText), nameof(Details), nameof(SeatKey)); }
    }

    /// <summary>
    /// Multiseat PC (several screens and keyboards on one computer, one Windows user each): the user of this seat.
    /// null = the whole PC (the usual case). Set once two users of the same PC are connected at the same time.
    /// </summary>
    public string? Seat
    {
        get => _seat;
        set { if (Set(ref _seat, value)) Raise(nameof(DisplayName), nameof(TileName), nameof(FirstName), nameof(PcLabel), nameof(ToolTipText), nameof(Details), nameof(SeatKey)); }
    }
    string? _seat;

    /// <summary>What a group's students are seated at: the MAC address (and seat), or the name for PCs saved without one.</summary>
    public string SeatKey => (Mac ?? "pc:" + PcName.ToUpperInvariant()) + (Seat is null ? "" : "|" + Seat.ToUpperInvariant());

    /// <summary>The students of the group in the lab now sitting at this PC ("أحمد / محمد"); null = none.</summary>
    public string? StudentNames
    {
        get => _studentNames;
        set { if (Set(ref _studentNames, value)) Raise(nameof(DisplayName), nameof(TileName), nameof(TwoNames), nameof(FirstName), nameof(SecondName), nameof(Details), nameof(ToolTipText)); }
    }
    string? _studentNames;

    public const string NameSeparator = " / ";

    /// <summary>The name on the tile: two students at one PC each get a line.</summary>
    public string TileName => StudentNames?.Replace(NameSeparator, "\n") ?? PcLabel;

    public bool TwoNames => StudentNames?.Contains(NameSeparator) == true;

    /// <summary>Room plan: the first student's name stays in the tile, the second one shows under it.</summary>
    public string FirstName => TwoNames ? StudentNames!.Substring(0, StudentNames.IndexOf(NameSeparator, StringComparison.Ordinal)) : DisplayName;

    public string? SecondName => TwoNames ? StudentNames!.Substring(StudentNames.IndexOf(NameSeparator, StringComparison.Ordinal) + NameSeparator.Length) : null;

    /// <summary>Place on the room plan, in tiles (null: not placed yet).</summary>
    public double? RoomX { get => _roomX; set => Set(ref _roomX, value); }
    public double? RoomY { get => _roomY; set => Set(ref _roomY, value); }
    double? _roomX, _roomY;

    /// <summary>The PC's own name, or the one the teacher gave it.</summary>
    public string PcLabel => !string.IsNullOrWhiteSpace(Alias) ? Alias! : Seat is null ? PcName : PcName + " · " + Seat;

    /// <summary>"AA-BB-CC-DD-EE-FF" of the network card used to reach the teacher; null for PCs saved by v1.1.</summary>
    public string? Mac { get => _mac; set { if (Set(ref _mac, value)) Raise(nameof(ToolTipText), nameof(SeatKey)); } }

    public DateTime? LastSeen { get => _lastSeen; set { if (Set(ref _lastSeen, value)) Raise(nameof(ToolTipText)); } }

    public string ToolTipText => string.Join(Environment.NewLine, new[]
    {
        PcName,
        string.IsNullOrEmpty(Ip) ? null : (Online ? "IP: " : "آخر IP: ") + Ip,
        string.IsNullOrEmpty(Mac) ? null : "MAC: " + Mac,
        Seat is null ? null : "حاسوب متعدد المقاعد — مقعد المستخدم: " + Seat,
        string.IsNullOrEmpty(Version) ? null : "إصدار برنامج التلميذ: " + Version,
        // Invariant: Arabic Windows may use the Hijri calendar (1448/05/20) for the current culture.
        LastSeen is { } seen ? "آخر اتصال: " + seen.ToString("yyyy/MM/dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) : null,
        Online && !string.IsNullOrEmpty(Ssid) ? "الواي فاي: " + Ssid : null,
        Online && !string.IsNullOrEmpty(ForegroundApp) ? "البرنامج المفتوح: " + ForegroundApp : null,
        Online && IdleSeconds >= 60 ? $"دون استعمال منذ {IdleSeconds / 60} دقيقة" : null,
        Online ? "نقرتان: مشاهدة الشاشة" : null,
    }.Where(s => s is not null));

    /// <summary>Student program version ("1.2.0") from the last hello.</summary>
    public string? Version { get => _version; set { if (Set(ref _version, value)) Raise(nameof(ToolTipText)); } }

    /// <summary>Wi-Fi network the PC is on.</summary>
    public string? Ssid { get => _ssid; set { if (Set(ref _ssid, value)) Raise(nameof(ToolTipText)); } }

    /// <summary>Program in front on the student PC ("winword — Document1 - Word").</summary>
    public string? ForegroundApp { get => _foregroundApp; set { if (Set(ref _foregroundApp, value)) Raise(nameof(ToolTipText)); } }

    /// <summary>The student asked for help.</summary>
    public bool HelpRaised { get => _helpRaised; set { if (Set(ref _helpRaised, value)) RaiseState(); } }

    /// <summary>Seconds without keyboard or mouse input (as of the last report).</summary>
    public int IdleSeconds
    {
        get => _idleSeconds;
        set { if (Set(ref _idleSeconds, value)) { Raise(nameof(ToolTipText)); RaiseState(); } }
    }

    /// <summary>Idle badge: only for a PC the student is free to use (not locked, watching or in a quiz).</summary>
    public bool IsIdle => State == StudentStateKind.Online && !InQuiz && !SeatStopped && IdleThresholdSeconds > 0 && IdleSeconds >= IdleThresholdSeconds;

    public string IdleText => $"خامل {IdleSeconds / 60} د";

    internal bool InQuiz { get; set; }
    internal int ScreenWidth { get; set; }
    internal int ScreenHeight { get; set; }

    /// <summary>Last screen picture sent by the PC (null = none yet / thumbnails off).</summary>
    public ImageSource? Thumbnail { get => _thumbnail; set { if (Set(ref _thumbnail, value)) RaiseState(); } }

    public bool ShowThumbnail => Thumbnail is not null && Online && !Viewing && !SeatStopped;

    /// <summary>
    /// A multiseat seat that was stopped: MultiSeat only disconnects it, so the program still runs and answers, but
    /// nobody sits at that screen (and no picture can be taken of it).
    /// </summary>
    public bool SeatStopped { get => _seatStopped; set { if (Set(ref _seatStopped, value)) RaiseState(); } }
    bool _seatStopped;

    /// <summary>Running task shown on the tile (file transfer progress...).</summary>
    public string? Progress { get => _progress; set => Set(ref _progress, value); }

    public string? Alias
    {
        get => _alias;
        set { if (Set(ref _alias, value)) Raise(nameof(DisplayName), nameof(TileName), nameof(FirstName), nameof(PcLabel), nameof(Details)); }
    }

    /// <summary>The students sitting here when a group is in the lab, otherwise the PC.</summary>
    public string DisplayName => StudentNames ?? PcLabel;

    public string? Ip { get => _ip; set { if (Set(ref _ip, value)) Raise(nameof(Details), nameof(ToolTipText)); } }
    public string? User { get => _user; set { if (Set(ref _user, value)) Raise(nameof(Details)); } }

    public string Details => string.Join("  •  ", new[] { StudentNames is null ? null : PcLabel, Ip, StudentNames is null ? User : null }.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>Last warning/error reported by the PC (shown on the tile).</summary>
    public string? Note { get => _note; set => Set(ref _note, value); }

    public bool Online { get => _online; set { if (Set(ref _online, value)) RaiseState(); } }

    /// <summary>Last time the PC was turned away for signing with another class password (null = not lately).</summary>
    public DateTime? WrongPasswordAt { get => _wrongPasswordAt; set { if (Set(ref _wrongPasswordAt, value)) RaiseState(); } }
    DateTime? _wrongPasswordAt;
    public bool Locked { get => _locked; set { if (Set(ref _locked, value)) RaiseState(); } }
    public bool Viewing { get => _viewing; set { if (Set(ref _viewing, value)) RaiseState(); } }
    /// <summary>Multicast / unicast while viewing.</summary>
    public string? Transport { get => _transport; set { if (Set(ref _transport, value)) RaiseState(); } }

    public StudentStateKind State =>
        !Online ? (WrongPasswordAt is null ? StudentStateKind.Offline : StudentStateKind.WrongPassword)
        : Viewing ? StudentStateKind.Viewing
        : Locked ? StudentStateKind.Locked
        : StudentStateKind.Online;

    public string StateText => State switch
    {
        StudentStateKind.Offline => "غير متصل",
        StudentStateKind.WrongPassword => "كلمة السر خاطئة",
        StudentStateKind.Viewing => Transport == Shared.Transport.Multicast ? "يشاهد (جماعي)"
            : Transport == Shared.Transport.Unicast ? "يشاهد (فردي)" : "يشاهد شاشتك",
        StudentStateKind.Locked => "مقفل",
        _ => SeatStopped ? "المقعد متوقف" : "متصل",
    };

    // Teacher-side bookkeeping (not shown).
    internal StudentSession? Session { get; set; }
    internal string? LockImageHash { get; set; }

    /// <summary>What the teacher asked for; re-applied when the PC reconnects (reboot, Wi-Fi drop).</summary>
    internal bool DesiredLocked { get; set; }
    internal bool DesiredViewing { get; set; }

    /// <summary>File offers not finished yet; offered again when the PC comes back.</summary>
    internal Dictionary<string, FileOfferPayload> PendingFiles { get; } = new();

    /// <summary>Upgrade not installed yet; sent again when the PC comes back with an older version.</summary>
    internal UpgradePayload? PendingUpgrade { get; set; }

    /// <summary>Last time another seat with the same Windows account was turned away (its note is on this tile).</summary>
    internal DateTime? DuplicateAt { get; set; }

    /// <summary><see cref="PendingUpgrade"/> was sent to this seat (one seat per multiseat PC runs the setup).</summary>
    internal bool UpgradeSent { get; set; }

    /// <summary>The PC accepted <see cref="PendingUpgrade"/> and started the setup.</summary>
    internal bool UpgradeStarted { get; set; }

    internal void ApplyState(StudentState s)
    {
        Locked = s.Locked;
        Viewing = s.Viewing;
        Transport = s.Transport;
        LockImageHash = s.LockImageHash;
        Ssid = s.Ssid;
        HelpRaised = s.HelpRaised;
        InQuiz = s.QuizId is not null;
        if (s.ScreenWidth > 0) ScreenWidth = s.ScreenWidth;
        if (s.ScreenHeight > 0) ScreenHeight = s.ScreenHeight;
    }

    internal void RaiseState() => Raise(nameof(State), nameof(StateText), nameof(ShowThumbnail), nameof(IsIdle), nameof(IdleText), nameof(ToolTipText));
}

/// <summary>Tile order chosen by the teacher.</summary>
public static class StudentSort
{
    public const string Name = "name";
    public const string Ip = "ip";
    public const string User = "user";

    public static IComparer<StudentItem> For(string sortBy) => sortBy switch
    {
        Ip => Comparer<StudentItem>.Create((a, b) => Then(CompareIp(a.Ip, b.Ip), a, b)),
        User => Comparer<StudentItem>.Create((a, b) => Then(Last(a.User, b.User, NaturalComparer.Instance.Compare(a.User, b.User)), a, b)),
        _ => Comparer<StudentItem>.Create((a, b) => NaturalComparer.Instance.Compare(a.DisplayName, b.DisplayName)),
    };

    static int Then(int first, StudentItem a, StudentItem b) =>
        first != 0 ? first : NaturalComparer.Instance.Compare(a.DisplayName, b.DisplayName);

    /// <summary>PCs without the value (never connected) go to the end.</summary>
    static int Last(string? a, string? b, int otherwise) =>
        string.IsNullOrEmpty(a) == string.IsNullOrEmpty(b) ? otherwise : string.IsNullOrEmpty(a) ? 1 : -1;

    /// <summary>192.168.1.9 before 192.168.1.10.</summary>
    static int CompareIp(string? a, string? b)
    {
        bool okA = System.Net.IPAddress.TryParse(a ?? "", out var ipA), okB = System.Net.IPAddress.TryParse(b ?? "", out var ipB);
        if (!okA || !okB) return okA == okB ? 0 : okA ? -1 : 1;
        var x = ipA!.GetAddressBytes();
        var y = ipB!.GetAddressBytes();
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
            if (x[i] != y[i]) return x[i].CompareTo(y[i]);
        return x.Length.CompareTo(y.Length);
    }
}

/// <summary>Sorts "PC-2" before "PC-10".</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? a, string? b)
    {
        a ??= ""; b ??= "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a.Substring(si, i - si).TrimStart('0');
                var nb = b.Substring(sj, j - sj).TrimStart('0');
                int c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
