using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

// Groups: names on the tiles, attendance, registration on the student PCs, and the room plan.
public sealed partial class TeacherController
{
    // ---------------------------------------------------------------- groups: names on the tiles, attendance

    SchoolClass? _currentClass;
    string? _manualClassId;
    DateTime _manualUntil;

    /// <summary>The group in the lab now: the one the teacher picked, or the one whose hours are now.</summary>
    public SchoolClass? CurrentClass { get => _currentClass; private set { if (Set(ref _currentClass, value)) Raise(nameof(ClassText)); } }

    public string ClassText => CurrentClass is null ? "" : L.T("الفوج: ") + CurrentClass.Name;

    /// <summary>Picked by the teacher: null = by the timetable, "" = no group. Kept until the lesson ends (2 h at most).</summary>
    public string? ClassChoice
    {
        get => DateTime.Now < _manualUntil ? _manualClassId : null;
        set
        {
            _manualClassId = value;
            var cls = Settings.Classes.FirstOrDefault(c => c.Id == value);
            var slot = cls?.Slots.FirstOrDefault(s => s.Contains(DateTime.Now));
            _manualUntil = value is null ? DateTime.MinValue
                : slot is not null && ClassSlot.TryParseTime(slot.To, out int to) ? DateTime.Today.AddMinutes(to)
                : DateTime.Now.AddHours(2);
            Raise(nameof(ClassChoice));
            UpdateCurrentClass();
        }
    }

    /// <summary>Raised when the groups were edited (names, hours, students), for the dashboard's list.</summary>
    public event Action? ClassesChanged;

    public void OnClassesChanged()
    {
        Settings.Save();
        ClassesChanged?.Invoke();
        UpdateCurrentClass(force: true);
    }

    void UpdateCurrentClass(bool force = false)
    {
        var now = DateTime.Now;
        var choice = ClassChoice;
        var cls = choice is not null
            ? Settings.Classes.FirstOrDefault(c => c.Id == choice)
            : Settings.Classes.FirstOrDefault(c => c.IsOnAt(now));
        if (cls == CurrentClass && !force) return;
        CurrentClass = cls;
        foreach (var item in Students) ApplyClassNames(item);
        Resort();
    }

    /// <summary>The students of the current group at this PC (absent ones left out once attendance was taken).</summary>
    void ApplyClassNames(StudentItem item)
    {
        var cls = CurrentClass;
        if (cls is null)
        {
            item.StudentNames = null;
            return;
        }
        var here = cls.At(item.SeatKey, cls.CurrentRecord(DateTime.Now));
        item.StudentNames = here.Count == 0 ? null : string.Join(StudentItem.NameSeparator, here.Select(s => s.Name));
    }

    /// <summary>Saves the attendance of the lesson and the PCs the students sat at; the group becomes the current one.</summary>
    public void SaveAttendance(SchoolClass cls, IEnumerable<ClassStudent> present)
    {
        var ids = new HashSet<string>(present.Select(s => s.Id));
        var record = cls.CurrentRecord(DateTime.Now);
        if (record is null)
        {
            record = new AttendanceRecord();
            cls.Attendance.Add(record);
        }
        record.Present = cls.Students.Where(s => ids.Contains(s.Id)).Select(s => s.Id).ToList();
        record.Absent = cls.Students.Where(s => !ids.Contains(s.Id)).Select(s => s.Id).ToList();
        if (CurrentClass != cls) ClassChoice = cls.Id;
        OnClassesChanged();
        Activity = L.T("الحضور: {0} حاضر، {1} غائب ({2})", record.Present.Count, record.Absent.Count, cls.Name);
    }

    // ---------------------------------------------------------------- groups: registration on the student PCs

    /// <summary>Registration going on (the "type your name" page is open on the PCs), or null.</summary>
    public string? RegisterId { get; private set; }
    public SchoolClass? RegisterClass { get; private set; }

    /// <summary>A PC sent names (the PC, the names) — already saved in <see cref="RegisterClass"/>.</summary>
    public event Action<StudentItem, List<string>>? RegisterNamesReceived;

    /// <summary>PCs asked to register; those that were off get the page when they connect.</summary>
    readonly HashSet<StudentItem> _registerTargets = new();

    public async Task<int> StartRegisterAsync(SchoolClass cls, IReadOnlyList<StudentItem> targets)
    {
        RegisterId = Crypto.NewNonce();
        RegisterClass = cls;
        _registrations[RegisterId] = cls;
        _registerTargets.Clear();
        foreach (var t in targets) _registerTargets.Add(t);
        var online = targets.Where(t => t.Online).ToList();
        Log.Info($"Registration for {cls.Name} started on {online.Count} of {targets.Count} PCs");
        await Task.WhenAll(online.Select(SendRegisterAsync));
        Activity = L.T("تسجيل التلاميذ ({0}) على {1} حاسوب", cls.Name, online.Count);
        return online.Count;
    }

    Task<bool> SendRegisterAsync(StudentItem item) =>
        RegisterId is not { } id || RegisterClass is not { } cls ? Task.FromResult(false)
        : Send(item, MsgType.RegisterStart, new RegisterStartPayload
        {
            Id = id,
            ClassName = cls.Name,
            MaxNames = 2,
            Names = cls.Students.Where(s => s.Seat == item.SeatKey).Select(s => s.Name).ToList(),
        });

    public async Task StopRegisterAsync()
    {
        var id = RegisterId;
        if (id is null) return;
        RegisterId = null;
        RegisterClass = null;
        _registerTargets.Clear();
        await Task.WhenAll(Students.Where(s => s.Online).Select(s => Send(s, MsgType.RegisterStop, new RegisterStopPayload { Id = id })));
    }

    /// <summary>
    /// Registrations of this session (id -> group): names that arrive after the teacher stopped (the "stop" or the
    /// names were held up by the Wi-Fi) still go to the right group.
    /// </summary>
    readonly Dictionary<string, SchoolClass> _registrations = new();

    void OnRegisterNames(StudentItem item, RegisterNamesPayload p)
    {
        // Always confirmed, even when not saved: the PC sends its names again until the teacher answers (1.3.18+).
        _ = Send(item, MsgType.RegisterAck, new RegisterStopPayload { Id = p.Id });
        if (!_registrations.TryGetValue(p.Id, out var cls) || !Settings.Classes.Contains(cls))
        {
            Log.Info($"{item.PcLabel}: names for an unknown registration ignored");
            return;
        }
        var names = (p.Names ?? new List<string>()).Select(n => n.Trim()).Where(n => n.Length > 0).Take(4).ToList();
        if (names.Count == 0) return;
        if (p.Id == RegisterId) _registerTargets.Remove(item); // answered: not asked again if it reconnects
        Log.Info($"{item.PcLabel}: registered {string.Join(" / ", names)} in {cls.Name}{(p.Id == RegisterId ? "" : " (after the registration ended)")}");
        // Students who left this PC for another one (or typed a name differently last time) stay in the group.
        cls.Register(item.SeatKey, names);
        if (CurrentClass != cls) ClassChoice = cls.Id;
        OnClassesChanged();
        RegisterNamesReceived?.Invoke(item, names);
        Activity = $"{item.PcLabel}: {string.Join(" / ", names)}";
    }

    /// <summary>"PC-5 (طاولة 3)" for a seat, for lists and exports.</summary>
    public string SeatName(string? seat)
    {
        if (seat is null) return "";
        var item = Students.FirstOrDefault(s => s.SeatKey == seat);
        return item?.PcLabel ?? (seat.StartsWith("pc:") ? seat.Substring(3) : seat);
    }

    // ---------------------------------------------------------------- room plan

    public void SaveRoomPositions()
    {
        foreach (var s in Students)
        {
            var known = Settings.Students.FirstOrDefault(k => Same(k, s));
            if (known is null) continue;
            known.RoomX = s.RoomX;
            known.RoomY = s.RoomY;
        }
        Settings.Save();
    }

    /// <summary>The teacher is dragging PCs to their places on the plan.</summary>
    public bool RoomEditing { get => _roomEditing; set => Set(ref _roomEditing, value); }
    bool _roomEditing;

    public bool DetailsView
    {
        get => Settings.DetailsView;
        set
        {
            if (value == Settings.DetailsView) return;
            Settings.DetailsView = value;
            if (value) Settings.RoomView = false;
            Settings.Save();
            ApplyThumbnails();
            Raise(nameof(DetailsView), nameof(RoomView));
        }
    }

    public bool RoomView
    {
        get => Settings.RoomView;
        set
        {
            if (value == Settings.RoomView) return;
            Settings.RoomView = value;
            if (value && Settings.DetailsView)
            {
                Settings.DetailsView = false;
                ApplyThumbnails();
            }
            Settings.Save();
            Raise(nameof(RoomView), nameof(DetailsView));
        }
    }
}
