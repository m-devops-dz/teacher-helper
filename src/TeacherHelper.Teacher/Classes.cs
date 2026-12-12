using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>A student of a group, and the PC they sit at (<see cref="StudentItem.SeatKey"/>; two may share one).</summary>
public sealed class ClassStudent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string? Seat { get; set; }
}

/// <summary>When the group is in the lab every week: day and hours ("09:00" to "10:00").</summary>
public sealed class ClassSlot
{
    public int Day { get; set; } = (int)DayOfWeek.Sunday;
    public string From { get; set; } = "08:00";
    public string To { get; set; } = "09:00";

    /// <summary>Saturday first, as on Algerian timetables.</summary>
    public static readonly DayOfWeek[] Week =
        { DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };

    public static string DayName(int day) => day switch
    {
        0 => L.T("الأحد"),
        1 => L.T("الاثنين"),
        2 => L.T("الثلاثاء"),
        3 => L.T("الأربعاء"),
        4 => L.T("الخميس"),
        5 => L.T("الجمعة"),
        _ => L.T("السبت"),
    };

    [ScriptIgnore] public string Label => $"{DayName(Day)} ‎{From} - {To}‎";

    /// <summary>"9", "9:5", "09h30", "9.30" → minutes since midnight.</summary>
    public static bool TryParseTime(string? text, out int minutes)
    {
        minutes = 0;
        var parts = (text ?? "").Trim().Replace('h', ':').Replace('H', ':').Replace('.', ':').Split(':');
        if (parts.Length is < 1 or > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int h)) return false;
        int m = 0;
        if (parts.Length == 2 && parts[1].Length > 0 && !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out m)) return false;
        if (h > 23 || m > 59) return false;
        minutes = h * 60 + m;
        return true;
    }

    public static string FormatTime(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    /// <summary>The lesson is on now; the teacher usually opens the lab a few minutes early.</summary>
    public bool Contains(DateTime now, int earlyMinutes = 10)
    {
        if ((int)now.DayOfWeek != Day || !TryParseTime(From, out int from) || !TryParseTime(To, out int to)) return false;
        int t = now.Hour * 60 + now.Minute;
        return t >= from - earlyMinutes && t < to;
    }
}

/// <summary>Who was there at one lesson.</summary>
public sealed class AttendanceRecord
{
    public DateTime At { get; set; } = DateTime.Now;
    public List<string> Present { get; set; } = new();
    public List<string> Absent { get; set; } = new();
}

/// <summary>A group ("1ع5 فوج2"): its students, their PCs, its weekly hours and its attendance.</summary>
public sealed class SchoolClass
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<ClassSlot> Slots { get; set; } = new();
    public List<ClassStudent> Students { get; set; } = new();
    public List<AttendanceRecord> Attendance { get; set; } = new();

    [ScriptIgnore] public string Label => Slots.Count == 0 ? Name : L.Iso(Name) + "   (" + string.Join(L.T("، "), Slots.Select(s => s.Label)) + ")";

    public override string ToString() => Name;

    public bool IsOnAt(DateTime now) => Slots.Any(s => s.Contains(now));

    /// <summary>Attendance taken for the lesson going on now (or in the last two hours when the group has no hours).</summary>
    public AttendanceRecord? CurrentRecord(DateTime now)
    {
        var last = Attendance.LastOrDefault();
        if (last is null || last.At.Date != now.Date) return null;
        var slot = Slots.FirstOrDefault(s => s.Contains(now));
        if (slot is not null && ClassSlot.TryParseTime(slot.From, out int from))
            return last.At.Hour * 60 + last.At.Minute >= from - 30 ? last : null;
        return now - last.At < TimeSpan.FromHours(2) ? last : null;
    }

    /// <summary>The students at this PC (only those present when attendance was taken for this lesson).</summary>
    public List<ClassStudent> At(string seat, AttendanceRecord? record) =>
        Students.Where(s => s.Seat == seat && (record is null || !record.Absent.Contains(s.Id))).ToList();

    static string Normalize(string name) =>
        string.Join(" ", name.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)).ToLower(CultureInfo.CurrentCulture)
            .Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ة', 'ه').Replace('ى', 'ي');

    public ClassStudent? Find(string name)
    {
        var n = Normalize(name);
        return Students.FirstOrDefault(s => Normalize(s.Name) == n);
    }

    /// <summary>Names typed at a PC: known students move to this PC, new ones are added. Returns the new ones.</summary>
    public int Register(string seat, IEnumerable<string> names)
    {
        int added = 0;
        foreach (var raw in names)
        {
            var name = raw.Trim();
            if (name.Length == 0) continue;
            var s = Find(name);
            if (s is null)
            {
                s = new ClassStudent { Name = name };
                Students.Add(s);
                added++;
            }
            s.Seat = seat;
        }
        return added;
    }

    /// <summary>
    /// One row per student, one column per lesson (ح = present, غ = absent), then the number of absences: a UTF-16
    /// tab-separated .csv that Excel opens correctly in every language version (like the quiz results).
    /// </summary>
    public void ExportAttendance(string path, Func<string?, string> seatName)
    {
        var sb = new StringBuilder();
        sb.Append(Clean(Name)).Append("\r\n");
        sb.Append(L.T("الاسم\tالحاسوب"));
        foreach (var r in Attendance) sb.Append('\t').Append(r.At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        sb.Append(L.T("\tالغيابات\r\n"));
        foreach (var s in Students.OrderBy(s => s.Name, StringComparer.CurrentCulture))
        {
            sb.Append(Clean(s.Name)).Append('\t').Append(Clean(seatName(s.Seat)));
            int absences = 0;
            foreach (var r in Attendance)
            {
                // Arabic: the usual one-letter marks; other languages: the words (one letter would clash with other texts).
                bool present = r.Present.Contains(s.Id), absent = !present && r.Absent.Contains(s.Id);
                var mark = present ? (L.Rtl ? "ح" : L.T("حاضر")) : absent ? (L.Rtl ? "غ" : L.T("غائب")) : ""; // no-l10n
                if (absent) absences++;
                sb.Append('\t').Append(mark);
            }
            sb.Append('\t').Append(absences).Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), Encoding.Unicode);
    }

    static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    public static string AttendanceFolder => Path.Combine(AppInfo.DocumentsDir, "الحضور"); // no-l10n

    public static string SafeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
        return name.Trim().Length == 0 ? L.T("فوج") : name.Trim();
    }
}
