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
        0 => "الأحد",
        1 => "الاثنين",
        2 => "الثلاثاء",
        3 => "الأربعاء",
        4 => "الخميس",
        5 => "الجمعة",
        _ => "السبت",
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

    [ScriptIgnore] public string Label => Slots.Count == 0 ? Name : Name + "   (" + string.Join("، ", Slots.Select(s => s.Label)) + ")";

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
        sb.Append("الاسم\tالحاسوب");
        foreach (var r in Attendance) sb.Append('\t').Append(r.At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        sb.Append("\tالغيابات\r\n");
        foreach (var s in Students.OrderBy(s => s.Name, StringComparer.CurrentCulture))
        {
            sb.Append(Clean(s.Name)).Append('\t').Append(Clean(seatName(s.Seat)));
            int absences = 0;
            foreach (var r in Attendance)
            {
                var mark = r.Present.Contains(s.Id) ? "ح" : r.Absent.Contains(s.Id) ? "غ" : "";
                if (mark == "غ") absences++;
                sb.Append('\t').Append(mark);
            }
            sb.Append('\t').Append(absences).Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), Encoding.Unicode);
    }

    static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    public static string AttendanceFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "مساعد الأستاذ", "الحضور");

    public static string SafeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
        return name.Trim().Length == 0 ? "فوج" : name.Trim();
    }
}

/// <summary>A place for a PC on the room plan, in tiles (0.5 steps).</summary>
public sealed class RoomPlace
{
    public double X { get; set; }
    public double Y { get; set; }
}

/// <summary>How the PCs stand in the lab, chosen by the teacher; each PC's own place is in <see cref="KnownStudent"/>.</summary>
public sealed class RoomLayout
{
    public string Shape { get; set; } = RoomShape.U;
    public int Count { get; set; }
    /// <summary>The lengths the teacher typed for the shape (<see cref="RoomShape.SideLabels"/>); empty for a free shape.</summary>
    public List<int> Sides { get; set; } = new();
    /// <summary>The places in the order PCs fill them (the teacher's numbering).</summary>
    public List<RoomPlace> Places { get; set; } = new();
}

public static class RoomShape
{
    public const string U = "u";
    public const string L = "l";
    public const string Rows = "rows";
    public const string Walls = "walls";
    /// <summary>Places drawn one by one by the teacher.</summary>
    public const string Free = "free";

    public static string Label(string shape) => shape switch
    {
        L => "حرف L (جداران)",
        Rows => "صفوف متوازية",
        Walls => "على الجدران الأربعة",
        Free => "شكل حر (ارسم الأماكن بنفسك)",
        _ => "حرف U (ثلاثة جدران، الأستاذ في الفتحة)",
    };

    /// <summary>What each length of a shape is; the side walls count their corner.</summary>
    public static string[] SideLabels(string shape) => shape switch
    {
        U => new[] { "الجدار الأيسر", "الجدار الخلفي (بين الزاويتين)", "الجدار الأيمن" },
        L => new[] { "الجدار الأيسر", "الجدار الخلفي (بعد الزاوية)" },
        Walls => new[] { "الجدار الخلفي", "الجدار الأيمن", "الجدار الأمامي", "الجدار الأيسر" },
        Rows => new[] { "عدد الصفوف", "حواسيب في كل صف" },
        _ => new string[0],
    };

    /// <summary>Lengths that give about <paramref name="count"/> places.</summary>
    public static List<int> DefaultSides(string shape, int count)
    {
        count = Math.Max(1, Math.Min(80, count));
        switch (shape)
        {
            case U:
            {
                if (count < 4) return new List<int> { 0, count, 0 };
                int side = (count + 1) / 4 + 1;
                return new List<int> { side, count - 2 * side, side };
            }
            case L:
            {
                if (count < 3) return new List<int> { 0, count };
                int side = (int)Math.Round(count / 3.0) + 1;
                return new List<int> { side, count - side };
            }
            case Walls:
            {
                int back = Math.Max(2, (int)Math.Round(count * 0.3));
                int front = Math.Max(0, Math.Min(back - 1, (int)Math.Round(count * 0.2)));
                int rest = Math.Max(0, count - back - front);
                return new List<int> { back, (rest + 1) / 2, front, rest / 2 };
            }
            case Rows:
            {
                int cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(count * 1.8)));
                return new List<int> { (count + cols - 1) / cols, cols };
            }
            default:
                return new List<int>();
        }
    }

    /// <summary>
    /// Places for the lengths <paramref name="sides"/>, in the order a teacher walks along them (PCs sorted by name
    /// fill them in that order). The board / teacher side is the bottom of the plan, the left wall is on the left.
    /// </summary>
    public static List<RoomPlace> Generate(string shape, IList<int> sides)
    {
        var places = new List<RoomPlace>();
        void Add(double x, double y) => places.Add(new RoomPlace { X = x, Y = y });
        int Side(int i) => i < sides.Count ? Math.Max(0, Math.Min(40, sides[i])) : 0;

        switch (shape)
        {
            case U:
            {
                // Up the left wall from the front, along the back, down the right wall; each side wall has its corner.
                int left = Side(0), back = Side(1), right = Side(2);
                int x0 = left > 0 ? 1 : 0;
                for (int y = left - 1; y >= 0; y--) Add(0, y);
                for (int x = 0; x < back; x++) Add(x0 + x, 0);
                for (int y = 0; y < right; y++) Add(x0 + back, y);
                break;
            }
            case L:
            {
                int left = Side(0), back = Side(1);
                int x0 = left > 0 ? 1 : 0;
                for (int y = left - 1; y >= 0; y--) Add(0, y);
                for (int x = 0; x < back; x++) Add(x0 + x, 0);
                break;
            }
            case Walls:
            {
                // Back wall (with both corners), right wall, front wall (half each side of the teacher's gap), left wall.
                int back = Math.Max(2, Side(0)), right = Side(1), front = Side(2), left = Side(3);
                int width = Math.Max(back, front + 1);
                int bottom = Math.Max(right, left) + 1;
                for (int x = 0; x < back; x++) Add(x, 0);
                for (int y = 1; y <= right; y++) Add(width - 1, y);
                int frontRight = (front + 1) / 2;
                for (int i = 0; i < frontRight; i++) Add(width - 1 - i, bottom);
                for (int i = front - frontRight - 1; i >= 0; i--) Add(i, bottom);
                for (int y = left; y >= 1; y--) Add(0, y);
                break;
            }
            case Rows:
            {
                int rows = Side(0), cols = Side(1);
                for (int y = 0; y < rows; y++)
                    for (int x = 0; x < cols; x++) Add(x, y);
                break;
            }
        }
        return places.Take(80).ToList();
    }

    /// <summary>The same places moved so the plan starts at the top-left corner.</summary>
    public static List<RoomPlace> Normalize(IEnumerable<RoomPlace> places)
    {
        var list = places.ToList();
        if (list.Count == 0) return list;
        double minX = Math.Floor(list.Min(p => p.X)), minY = Math.Floor(list.Min(p => p.Y));
        return list.Select(p => new RoomPlace { X = p.X - minX, Y = p.Y - minY }).ToList();
    }
}
