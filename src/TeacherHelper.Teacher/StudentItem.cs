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

    public DateTime? LastSeen { get => _lastSeen; set { if (Set(ref _lastSeen, value)) Raise(nameof(ToolTipText), nameof(LastSeenText)); } }

    /// <summary>Details list: "الآن" while connected, otherwise when it was last seen.</summary>
    public string? LastSeenText => Online ? L.T("الآن")
        : LastSeen?.ToString("yyyy/MM/dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    public string ToolTipText => string.Join(Environment.NewLine, new[]
    {
        PcName,
        string.IsNullOrEmpty(Ip) ? null : (Online ? "IP: " : L.T("آخر IP: ")) + Ip,
        string.IsNullOrEmpty(Mac) ? null : "MAC: " + Mac,
        Seat is null ? null : L.T("حاسوب متعدد المقاعد — مقعد المستخدم: ") + Seat +
            (string.IsNullOrWhiteSpace(User) || User!.Trim().Equals(Seat, StringComparison.OrdinalIgnoreCase) ? "" : L.T(" (المستخدم الحالي: ") + User + ")"),
        string.IsNullOrEmpty(Version) ? null : L.T("إصدار برنامج التلميذ: ") + Version,
        // Invariant: Arabic Windows may use the Hijri calendar (1448/05/20) for the current culture.
        LastSeen is { } seen ? L.T("آخر اتصال: ") + seen.ToString("yyyy/MM/dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) : null,
        Online && !string.IsNullOrEmpty(Ssid) ? L.T("الواي فاي: ") + Ssid : null,
        FreezText,
        Online && !string.IsNullOrEmpty(ForegroundApp) ? L.T("البرنامج المفتوح: ") + ForegroundApp : null,
        Online && IdleSeconds >= 60 ? L.T("دون استعمال منذ {0} دقيقة", IdleSeconds / 60) : null,
        Online ? L.T("نقرتان: مشاهدة الشاشة") : null,
    }.Where(s => s is not null));

    /// <summary>Student program version ("1.2.0") from the last hello.</summary>
    public string? Version { get => _version; set { if (Set(ref _version, value)) Raise(nameof(ToolTipText)); } }

    /// <summary>Older than the newest student program the teacher knows of (<see cref="NewestVersion"/>).</summary>
    public bool OldVersion { get => _oldVersion; set => Set(ref _oldVersion, value); }
    bool _oldVersion;

    public string? NewestVersion { get => _newestVersion; set { if (Set(ref _newestVersion, value)) Raise(nameof(VersionHint)); } }
    string? _newestVersion;

    public string? VersionHint => NewestVersion is null ? null : L.T("أقدم من الإصدار ") + NewestVersion;

    /// <summary>Most PCs (80 %) are on one program and this one is on another.</summary>
    public bool OddApp { get => _oddApp; set => Set(ref _oddApp, value); }
    bool _oddApp;

    /// <summary>The program most PCs are on, when <see cref="OddApp"/>.</summary>
    public string? CommonApp { get => _commonApp; set { if (Set(ref _commonApp, value)) Raise(nameof(OddAppHint)); } }
    string? _commonApp;

    public string? OddAppHint => CommonApp is null ? null : L.T("برنامج مختلف عن معظم الحواسيب ({0}):\n{1}", CommonApp, ForegroundApp);

    /// <summary>"winword" of "winword — Document1 - Word" (null when not known or offline).</summary>
    public string? AppName => !Online || string.IsNullOrEmpty(ForegroundApp) ? null
        : ForegroundApp!.IndexOf(" — ", StringComparison.Ordinal) is var i and > 0 ? ForegroundApp.Substring(0, i) : ForegroundApp;

    /// <summary>Wi-Fi network the PC is on.</summary>
    public string? Ssid { get => _ssid; set { if (Set(ref _ssid, value)) Raise(nameof(ToolTipText)); } }

    /// <summary>Program in front on the student PC ("winword — Document1 - Word").</summary>
    public string? ForegroundApp { get => _foregroundApp; set { if (Set(ref _foregroundApp, value)) Raise(nameof(ToolTipText), nameof(AppText), nameof(AppName), nameof(OddAppHint)); } }

    public string? AppText => Online ? ForegroundApp : null;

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

    public string IdleText => L.T("خامل {0} د", IdleSeconds / 60);

    /// <summary>Details list: minutes without input.</summary>
    public string? IdleMinutesText => Online && IdleSeconds >= 60 ? L.T("{0} د", IdleSeconds / 60) : null;

    internal bool InQuiz { get; set; }

    /// <summary>Tasks of the to-do list ticked on this PC, and how many there are (0: the PC does not have the list).</summary>
    public int TodoDone { get => _todoDone; private set => Set(ref _todoDone, value); }
    public int TodoTotal { get => _todoTotal; private set => Set(ref _todoTotal, value); }
    int _todoDone, _todoTotal;

    /// <summary>Not moving on with the list (nothing new ticked for a while, or well behind the class): stands out.</summary>
    public bool TodoBehind { get => _todoBehind; private set => Set(ref _todoBehind, value); }
    bool _todoBehind;

    public bool TodoFinished => TodoTotal > 0 && TodoDone == TodoTotal;

    /// <summary>Tile badge shown: the PC has the list and is connected.</summary>
    public bool ShowTodo => Online && TodoTotal > 0;

    /// <summary>Tile badge: "☐ 3 من 5", "⚠ 1 من 5", "✓ أنهى المهام"; null without a list.</summary>
    public string? TodoText => TodoTotal == 0 ? null
        : TodoFinished ? L.T("✓ أنهى المهام")
        : (TodoBehind ? "⚠ " : "☐ ") + TodoShort;

    /// <summary>Room plan and details list: "3 من 5" ("3 / 5" comes out reversed in right-to-left cells).</summary>
    public string? TodoShort => TodoTotal == 0 ? null : TodoDone + L.T(" من ") + TodoTotal;

    /// <summary>Why the PC stands out (tooltip).</summary>
    public string? TodoHint { get => _todoHint; private set => Set(ref _todoHint, value); }
    string? _todoHint;

    /// <summary>Details list: when the last task was ticked.</summary>
    public string? TodoLastText { get => _todoLastText; private set => Set(ref _todoLastText, value); }
    string? _todoLastText;

    internal void SetTodo(int done, int total, bool behind, string? hint, string? last)
    {
        bool changed = done != TodoDone || total != TodoTotal || behind != TodoBehind;
        TodoDone = done;
        TodoTotal = total;
        TodoBehind = behind;
        TodoHint = hint;
        TodoLastText = last;
        if (changed) Raise(nameof(TodoFinished), nameof(TodoText), nameof(TodoShort), nameof(ShowTodo));
    }

    int _sentFilesCount;
    readonly List<string> _sentFilesNames = new();
    DateTime? _sentFilesAt;
    bool _showPendingFiles;

    public int SentFilesCount => _sentFilesCount;
    public bool HasSentFiles => _sentFilesCount > 0;
    public bool ShowPendingFiles => _showPendingFiles && Online && !HasSentFiles;

    public string? SentFilesBadgeText => HasSentFiles ? L.T("✓ أرسل ({0})", _sentFilesCount) : ShowPendingFiles ? L.T("⏳ لم يرسل") : null;
    public string? SentFilesRoomText => HasSentFiles ? $"✓ {_sentFilesCount}" : ShowPendingFiles ? "⏳" : null;
    public string? SentFilesTableText => HasSentFiles ? L.T("✓ أرسل ({0})", _sentFilesCount) : Online ? L.T("لم يرسل") : null;

    public string? SentFilesHint
    {
        get
        {
            if (HasSentFiles)
            {
                var when = _sentFilesAt?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? "";
                var list = string.Join("\n• ", _sentFilesNames);
                return L.T("آخر إرسال: {0}\n• {1}", when, list);
            }
            return Online ? L.T("لم يرسل ملفات بعد") : null;
        }
    }

    internal void RecordSentFiles(IReadOnlyList<string> savedPaths)
    {
        _sentFilesCount += savedPaths.Count;
        _sentFilesAt = DateTime.Now;
        foreach (var p in savedPaths)
        {
            var name = Path.GetFileName(p);
            if (!string.IsNullOrEmpty(name)) _sentFilesNames.Add(name);
        }
        RaiseSentFiles();
    }

    internal void SetShowPendingFiles(bool show)
    {
        if (_showPendingFiles == show) return;
        _showPendingFiles = show;
        RaiseSentFiles();
    }

    internal void ClearSentFiles()
    {
        if (_sentFilesCount == 0 && _sentFilesNames.Count == 0 && !_showPendingFiles) return;
        _sentFilesCount = 0;
        _sentFilesNames.Clear();
        _sentFilesAt = null;
        _showPendingFiles = false;
        RaiseSentFiles();
    }

    void RaiseSentFiles() => Raise(nameof(SentFilesCount), nameof(HasSentFiles), nameof(ShowPendingFiles),
        nameof(SentFilesBadgeText), nameof(SentFilesRoomText), nameof(SentFilesTableText), nameof(SentFilesHint));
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
    public string? Progress { get => _progress; set { if (Set(ref _progress, value)) Raise(nameof(NoteText)); } }

    /// <summary>Details list: the running task, otherwise the last note.</summary>
    public string? NoteText => Progress ?? Note;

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
    public string? Note { get => _note; set { if (Set(ref _note, value)) Raise(nameof(NoteText)); } }

    public bool Online { get => _online; set { if (Set(ref _online, value)) RaiseState(); } }

    /// <summary>Last time the PC was turned away for signing with another class password (null = not lately).</summary>
    public DateTime? WrongPasswordAt { get => _wrongPasswordAt; set { if (Set(ref _wrongPasswordAt, value)) RaiseState(); } }
    DateTime? _wrongPasswordAt;
    public bool Locked { get => _locked; set { if (Set(ref _locked, value)) RaiseState(); } }

    string? _deepFreeze;

    /// <summary>"frozen", "thawed", or null (no Deep Freeze). Shown as a tile badge; only meaningful while online.</summary>
    public string? DeepFreeze { get => _deepFreeze; set { if (Set(ref _deepFreeze, value)) RefreshDeepFreeze(); } }

    /// <summary>The Deep Freeze add-on is on: its state is shown (badges, column).</summary>
    public static bool ShowDeepFreeze { get; set; }

    /// <summary><see cref="DeepFreeze"/> when the add-on is on, else null (what the tiles show).</summary>
    public string? DeepFreezeShown => ShowDeepFreeze ? DeepFreeze : null;

    public string? DeepFreezeText => !Online ? null : DeepFreezeShown switch { "frozen" => L.T("مجمّد"), "thawed" => L.T("غير مجمّد"), _ => null };

    public void RefreshDeepFreeze() => Raise(nameof(ToolTipText), nameof(DeepFreezeText), nameof(DeepFreezeShown), nameof(FreezText));

    // ---- "تجميد قاعتي" (Freez, 1.3.66+)

    string? _freez, _freezNext;

    /// <summary>
    /// Its state on this PC (<see cref="StudentState.Freez"/>), null when it is not installed. The tile badge comes from
    /// <see cref="DeepFreeze"/>, which the PC fills from it.
    /// </summary>
    public string? Freez { get => _freez; set { if (Set(ref _freez, value)) RefreshDeepFreeze(); } }

    public string? FreezNext { get => _freezNext; set { if (Set(ref _freezNext, value)) RefreshDeepFreeze(); } }

    /// <summary>For the tooltip.</summary>
    public string? FreezText => !Online || Freez is null ? null : L.T("تجميد قاعتي: ") + (Freez switch
    {
        "frozen" => L.T("مجمّد"),
        "thawed" => L.T("غير مجمّد"),
        "safe-mode" => L.T("الوضع الآمن (غير مجمّد)"),
        "not-running" => L.T("مثبّت، يعمل بعد إعادة التشغيل"),
        "not-attached" => L.T("غير مرتبط بالقرص (أعد التشغيل)"),
        _ => L.T("غير مكتمل التثبيت"),
    }) + (FreezNext switch
    {
        "frozen" when Freez != "frozen" => L.T("، مجمّد بعد إعادة التشغيل"),
        "thawed" when Freez != "thawed" => L.T("، غير مجمّد بعد إعادة التشغيل"),
        "thaw-once" => L.T("، بدون تجميد في إعادة التشغيل القادمة ثم يعود"),
        _ => "",
    });

    /// <summary>FreezSetup.exe was sent (Sent) and started (Started, UTC); the PC's setup steps show as progress.</summary>
    internal bool FreezInstallSent { get; set; }
    internal DateTime? FreezInstallStarted { get; set; }

    /// <summary>Setup step the PC reported when the install was sent (an old failure must not end the new install).</summary>
    internal string? FreezInstallBaseline { get; set; }

    /// <summary>A request was sent: its answer (<see cref="StudentState.FreezNote"/>) becomes the note.</summary>
    internal bool FreezRequested { get; set; }
    internal string? FreezNoteSeen { get; set; }

    string? _admin, _adminKeyId;

    /// <summary>How the PC runs administrator actions (<see cref="AdminMode"/>); null: an agent before 1.3.37.</summary>
    public string? Admin { get => _admin; set { if (Set(ref _admin, value)) Raise(nameof(AdminText)); } }

    /// <summary>The teacher key the PC holds (compared with <see cref="TeacherKey.Id"/>).</summary>
    public string? AdminKeyId { get => _adminKeyId; set { if (Set(ref _adminKeyId, value)) Raise(nameof(AdminText)); } }

    /// <summary>Details list: can this PC be updated and take administrator commands from here?</summary>
    public string? AdminText => !Online ? null : Admin switch
    {
        AdminMode.Elevated => L.T("مسؤول"),
        AdminMode.Key => AdminKeyId == TeacherKey.Id ? L.T("محدود + مفتاح") : L.T("محدود، مفتاح آخر"),
        AdminMode.None => L.T("محدود"),
        _ => null,
    };
    public bool Viewing { get => _viewing; set { if (Set(ref _viewing, value)) RaiseState(); } }
    /// <summary>The student closed the shared screen (the teacher allowed it).</summary>
    public bool ShareClosed { get => _shareClosed; set { if (Set(ref _shareClosed, value)) RaiseState(); } }
    bool _shareClosed;
    /// <summary>Multicast / unicast while viewing.</summary>
    public string? Transport { get => _transport; set { if (Set(ref _transport, value)) RaiseState(); } }

    public StudentStateKind State =>
        !Online ? (WrongPasswordAt is null ? StudentStateKind.Offline : StudentStateKind.WrongPassword)
        : Viewing ? StudentStateKind.Viewing
        : Locked ? StudentStateKind.Locked
        : StudentStateKind.Online;

    public string StateText => State switch
    {
        StudentStateKind.Offline => L.T("غير متصل"),
        StudentStateKind.WrongPassword => L.T("كلمة السر خاطئة"),
        StudentStateKind.Viewing => Transport == Shared.Transport.Multicast ? L.T("يشاهد (جماعي)")
            : Transport == Shared.Transport.Unicast ? L.T("يشاهد (فردي)") : L.T("يشاهد شاشتك"),
        StudentStateKind.Locked => L.T("مقفل"),
        _ => SeatStopped ? L.T("المقعد متوقف") : ShareClosed ? L.T("أغلق العرض") : L.T("متصل"),
    };

    // Teacher-side bookkeeping (not shown).
    internal StudentSession? Session { get; set; }
    internal string? LockImageHash { get; set; }

    /// <summary>What the teacher asked for; re-applied when the PC reconnects (reboot, Wi-Fi drop).</summary>
    internal bool DesiredLocked { get; set; }

    /// <summary>The text chosen for this lock (null: the one in the settings).</summary>
    internal string? LockText { get; set; }
    internal bool DesiredViewing { get; set; }

    /// <summary>Keyboards of the student account (empty: not told by an older agent).</summary>
    internal List<string> Keyboards { get; private set; } = new();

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

    /// <summary>What the PC last said about itself, and when (to check the quiz it shows against the teacher's).</summary>
    internal StudentState? Reported { get; private set; }
    internal DateTime ReportedAt { get; private set; }

    internal void ApplyState(StudentState s)
    {
        Locked = s.Locked;
        Viewing = s.Viewing;
        ShareClosed = s.ShareClosed;
        Transport = s.Transport;
        LockImageHash = s.LockImageHash;
        Ssid = s.Ssid;
        Keyboards = s.Keyboards ?? new List<string>();
        HelpRaised = s.HelpRaised;
        DeepFreeze = s.DeepFreeze;
        Freez = s.Freez;
        FreezNext = s.FreezNext;
        InQuiz = s.QuizId is not null;
        Reported = s;
        ReportedAt = DateTime.UtcNow;
        if (s.ScreenWidth > 0) ScreenWidth = s.ScreenWidth;
        if (s.ScreenHeight > 0) ScreenHeight = s.ScreenHeight;
    }

    internal void RaiseState() => Raise(nameof(State), nameof(StateText), nameof(ShowThumbnail), nameof(IsIdle), nameof(IdleText), nameof(ToolTipText),
        nameof(IdleMinutesText), nameof(AppText), nameof(AppName), nameof(DeepFreezeText), nameof(AdminText), nameof(LastSeenText), nameof(ShowTodo),
        nameof(ShowPendingFiles), nameof(SentFilesBadgeText), nameof(SentFilesRoomText), nameof(SentFilesTableText), nameof(SentFilesHint));
}

/// <summary>Tile order chosen by the teacher.</summary>
public static class StudentSort
{
    public const string Name = "name";
    public const string Ip = "ip";
    public const string User = "user";
    public const string Pc = "pc";
    public const string Version = "version";
    public const string App = "app";
    public const string State = "state";
    public const string Freeze = "freeze";
    public const string Admin = "admin";
    public const string Idle = "idle";
    public const string Seen = "seen";
    public const string Mac = "mac";
    public const string Todo = "todo";
    public const string Files = "files";

    /// <summary>Descending reverses the key only: PCs without the value stay at the end.</summary>
    public static IComparer<StudentItem> For(string sortBy, bool descending = false)
    {
        int d = descending ? -1 : 1;
        return sortBy switch
        {
            Ip => Comparer<StudentItem>.Create((a, b) => Then(Last(a.Ip, b.Ip, d * CompareIp(a.Ip, b.Ip)), a, b)),
            User => By(a => a.User, d),
            Pc => Comparer<StudentItem>.Create((a, b) => Then(d * NaturalComparer.Instance.Compare(a.PcLabel, b.PcLabel), a, b)),
            Version => Comparer<StudentItem>.Create((a, b) => Then(Last(a.Version, b.Version, d * CompareVersion(a.Version, b.Version)), a, b)),
            App => By(a => a.AppName, d),
            Mac => By(a => a.Mac, d),
            Freeze => By(a => a.DeepFreezeText, d),
            Admin => By(a => a.AdminText, d),
            // Not moving on first, then the fewest tasks done; PCs without the list last.
            Todo => Comparer<StudentItem>.Create((a, b) => Then(TodoKey(a) == TodoKey(b) ? 0 : TodoKey(a) < 0 ? 1 : TodoKey(b) < 0 ? -1 : d * TodoKey(a).CompareTo(TodoKey(b)), a, b)),
            Files => Comparer<StudentItem>.Create((a, b) => Then(d * FileRank(a).CompareTo(FileRank(b)), a, b)),
            State => Comparer<StudentItem>.Create((a, b) => Then(d * StateRank(a).CompareTo(StateRank(b)), a, b)),
            Idle => Comparer<StudentItem>.Create((a, b) => Then(d * (a.Online ? a.IdleSeconds : -1).CompareTo(b.Online ? b.IdleSeconds : -1), a, b)),
            Seen => Comparer<StudentItem>.Create((a, b) => Then(d * SeenKey(a).CompareTo(SeenKey(b)), a, b)),
            _ => Comparer<StudentItem>.Create((a, b) => d * NaturalComparer.Instance.Compare(a.DisplayName, b.DisplayName)),
        };
    }

    static IComparer<StudentItem> By(Func<StudentItem, string?> key, int d) =>
        Comparer<StudentItem>.Create((a, b) => Then(Last(key(a), key(b), d * NaturalComparer.Instance.Compare(key(a), key(b))), a, b));

    static double TodoKey(StudentItem s) => s.TodoTotal == 0 ? -1 : (s.TodoBehind ? 0 : 1) + (double)s.TodoDone / s.TodoTotal;

    static int FileRank(StudentItem s) => s.HasSentFiles ? 0 : s.Online ? 1 : 2;

    static DateTime SeenKey(StudentItem s) => s.Online ? DateTime.MaxValue : s.LastSeen ?? DateTime.MinValue;

    /// <summary>Help first, then the PCs in use, offline last.</summary>
    static int StateRank(StudentItem s) => s.HelpRaised && s.Online ? 0 : s.State switch
    {
        StudentStateKind.Online => s.IsIdle ? 2 : 1,
        StudentStateKind.Locked => 3,
        StudentStateKind.Viewing => 4,
        StudentStateKind.WrongPassword => 5,
        _ => 6,
    };

    /// <summary>1.3.9 before 1.3.10.</summary>
    static int CompareVersion(string? a, string? b) =>
        System.Version.TryParse(a ?? "", out var va) && System.Version.TryParse(b ?? "", out var vb)
            ? va.CompareTo(vb) : NaturalComparer.Instance.Compare(a, b);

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
