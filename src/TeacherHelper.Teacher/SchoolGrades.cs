using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// The marks file the school's website hands out ("وثيقة حجز النقاط", .xlsx): one sheet per class group, a hidden
/// row of codes, a header row (رقم التعريف، اللقب، الاسم، تاريخ الميلاد، then the marks /20) and one row per
/// student. Middle school: معدل تقويم النشاطات، الفرض، الإختبار. Secondary: التقييم المستمر، أعمال تطبيقية أو تعبير
/// شفوي، معدل الفروض، الاختبار. Only the فرض and اختبار columns are filled here.
/// The website takes the file back only if nothing but the marks changed, so <see cref="Write"/> edits the cell
/// values inside the sheet's XML as text and leaves every other byte, sheet, style and the protection as they were.
/// </summary>
public sealed class GradeBook
{
    public string Path { get; private set; } = "";
    public List<GradeSheet> Sheets { get; } = new();

    public static GradeBook Load(string path)
    {
        var book = new GradeBook { Path = path };
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        XNamespace main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace pkg = "http://schemas.openxmlformats.org/package/2006/relationships";

        var strings = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } sst)
            foreach (var si in Xml(sst).Root!.Elements(main + "si"))
                strings.Add(string.Concat(si.Descendants(main + "t").Select(t => t.Value)));

        var targets = new Dictionary<string, string>();
        if (zip.GetEntry("xl/_rels/workbook.xml.rels") is { } rels)
            foreach (var r in Xml(rels).Root!.Elements(pkg + "Relationship"))
            {
                var target = (string?)r.Attribute("Target") ?? "";
                target = target.StartsWith("/") ? target.Substring(1) : "xl/" + target;
                targets[(string?)r.Attribute("Id") ?? ""] = target;
            }

        var workbook = zip.GetEntry("xl/workbook.xml") ?? throw new InvalidDataException(L.T("ليس ملف Excel (xlsx)."));
        foreach (var s in Xml(workbook).Root!.Element(main + "sheets")?.Elements(main + "sheet") ?? Enumerable.Empty<XElement>())
        {
            if (!targets.TryGetValue((string?)s.Attribute(rel + "id") ?? "", out var part)) continue;
            if (zip.GetEntry(part) is not { } entry) continue;
            var sheet = GradeSheet.Read((string?)s.Attribute("name") ?? "", part, Xml(entry), strings, main);
            if (sheet is not null) book.Sheets.Add(sheet);
        }
        return book;
    }

    static XDocument Xml(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    /// <summary>
    /// Puts the marks (sheet row → mark) in one column of one sheet. A copy of the file is kept first in
    /// Documents\قاعتي\نسخ ملفات النقاط. Throws IOException when Excel has the file open.
    /// </summary>
    public static string Write(string path, GradeSheet sheet, GradeColumn column, IDictionary<int, double> marks)
    {
        var backupDir = System.IO.Path.Combine(AppInfo.DocumentsDir, "نسخ ملفات النقاط"); // no-l10n
        Directory.CreateDirectory(backupDir);
        var backup = System.IO.Path.Combine(backupDir,
            System.IO.Path.GetFileNameWithoutExtension(path) + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + System.IO.Path.GetExtension(path));

        // FileShare.None: fails at once if Excel has it open (and nothing is changed then).
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using (var copy = File.Create(backup)) file.CopyTo(copy);
        file.Position = 0;

        using var zip = new ZipArchive(file, ZipArchiveMode.Update);
        var entry = zip.GetEntry(sheet.Part) ?? throw new InvalidDataException(L.T("الورقة غير موجودة في الملف."));
        string xml;
        Encoding encoding;
        using (var reader = new StreamReader(entry.Open(), new UTF8Encoding(false), true))
        {
            xml = reader.ReadToEnd();
            encoding = reader.CurrentEncoding;
        }
        var changed = SetValues(xml, column.Letter, marks);
        if (changed == xml) return backup;
        using (var stream = entry.Open())
        {
            stream.SetLength(0);
            // Same encoding, no byte-order mark (the original has none).
            var bytes = (encoding is UTF8Encoding ? new UTF8Encoding(false) : encoding).GetBytes(changed);
            stream.Write(bytes, 0, bytes.Length);
        }
        Log.Info($"Marks written: {marks.Count} in column {column.Letter} of sheet {sheet.Name} of {path} (copy: {backup})");
        return backup;
    }

    /// <summary>The sheet's XML with the value of each cell (column, row) set; only those cells change.</summary>
    internal static string SetValues(string xml, string column, IDictionary<int, double> marks)
    {
        foreach (var m in marks)
        {
            var value = Math.Round(m.Value, 2).ToString("0.##", CultureInfo.InvariantCulture);
            var reference = column + m.Key.ToString(CultureInfo.InvariantCulture);
            var row = new Regex("<row\\b[^>]*?\\br=\"" + m.Key + "\"[^>]*?>(?<cells>.*?)</row>", RegexOptions.Singleline).Match(xml);
            if (!row.Success) throw new InvalidDataException(L.T("السطر {0} غير موجود في الورقة.", m.Key));
            var cells = row.Groups["cells"];
            var cell = new Regex("<c\\b(?<attrs>[^>]*?\\br=\"" + reference + "\"[^>]*?)(?:/>|>(?<body>.*?)</c>)", RegexOptions.Singleline).Match(cells.Value);
            string updated;
            if (cell.Success)
            {
                // Keep the style (s=...) and the other attributes; a number has no type ("غ م" was a shared string).
                var attrs = Regex.Replace(cell.Groups["attrs"].Value, "\\s+t=\"[^\"]*\"", "");
                var replacement = "<c" + attrs + "><v>" + value + "</v></c>";
                updated = cells.Value.Substring(0, cell.Index) + replacement + cells.Value.Substring(cell.Index + cell.Length);
            }
            else
            {
                // No cell yet (an empty cell may be left out of the file): add one, in column order.
                int target = ColumnIndex(column), at = cells.Value.Length;
                foreach (Match c in Regex.Matches(cells.Value, "<c\\b[^>]*?\\br=\"(?<col>[A-Z]+)\\d+\""))
                    if (ColumnIndex(c.Groups["col"].Value) > target) { at = c.Index; break; }
                updated = cells.Value.Substring(0, at) + "<c r=\"" + reference + "\"><v>" + value + "</v></c>" + cells.Value.Substring(at);
            }
            xml = xml.Substring(0, cells.Index) + updated + xml.Substring(cells.Index + cells.Length);
        }
        return xml;
    }

    internal static int ColumnIndex(string letters)
    {
        int n = 0;
        foreach (var ch in letters) n = n * 26 + (ch - 'A' + 1);
        return n;
    }
}

public sealed class GradeSheet
{
    /// <summary>The tab's name (the group's code, e.g. 2200001).</summary>
    public string Name { get; private set; } = "";

    /// <summary>"ثانية متوسط 1", taken from the title line of the sheet; the tab's name when there is none.</summary>
    public string Title { get; private set; } = "";

    /// <summary>Path of the sheet inside the file (xl/worksheets/sheet3.xml).</summary>
    public string Part { get; private set; } = "";
    public List<GradeStudent> Students { get; } = new();

    /// <summary>The فرض and اختبار columns found in the header.</summary>
    public List<GradeColumn> Columns { get; } = new();

    public override string ToString() => L.T("{0} — {1} تلميذ", L.Iso(Title), Students.Count);

    /// <summary>"اللقب الاسم" of each student, as the students see them (with the birth date when two have the same name).</summary>
    public List<string> RosterNames() => Students.Select(s => s.Display).ToList();

    internal static GradeSheet? Read(string name, string part, XDocument doc, List<string> strings, XNamespace main)
    {
        var rows = new SortedDictionary<int, Dictionary<string, string>>();
        foreach (var row in doc.Descendants(main + "row"))
        {
            if (!int.TryParse((string?)row.Attribute("r"), out int r)) continue;
            var cells = new Dictionary<string, string>();
            foreach (var c in row.Elements(main + "c"))
            {
                var reference = (string?)c.Attribute("r") ?? "";
                var col = new string(reference.TakeWhile(char.IsLetter).ToArray());
                if (col.Length == 0) continue;
                var type = (string?)c.Attribute("t");
                string text = type switch
                {
                    "s" => int.TryParse((string?)c.Element(main + "v"), out int i) && i >= 0 && i < strings.Count ? strings[i] : "",
                    "inlineStr" => string.Concat(c.Descendants(main + "t").Select(t => t.Value)),
                    _ => (string?)c.Element(main + "v") ?? "",
                };
                cells[col] = text.Trim();
            }
            rows[r] = cells;
        }

        // Header: the row with "رقم التعريف" / "اللقب" (the hidden row of codes above it says matricule / nom).
        int header = rows.FirstOrDefault(r => r.Value.Values.Any(v => QuizNames.Normalize(v) == "اللقب")).Key; // no-l10n
        if (header == 0) return null;
        var head = rows[header];
        string? Col(Func<string, bool> test) => head.Where(h => test(QuizNames.Normalize(h.Value))).Select(h => h.Key).FirstOrDefault();
        var last = Col(v => v == "اللقب") ?? "B"; // no-l10n
        var first = Col(v => v == "الاسم") ?? "C"; // no-l10n
        var id = Col(v => v.Contains("رقم التعريف")) ?? "A"; // no-l10n
        var birth = Col(v => v.Contains("تاريخ الميلاد")); // no-l10n

        var sheet = new GradeSheet { Name = name, Part = part };
        foreach (var h in head.OrderBy(h => GradeBook.ColumnIndex(h.Key)))
        {
            var n = QuizNames.Normalize(h.Value);
            bool exam = n.Contains("اختبار") || n.Contains("امتحان"); // no-l10n
            bool test = !exam && (n.Contains("فرض") || n.Contains("فروض")); // no-l10n
            if (exam || test) sheet.Columns.Add(new GradeColumn { Letter = h.Key, Header = h.Value, IsExam = exam });
        }

        foreach (var r in rows.Where(r => r.Key > header))
        {
            r.Value.TryGetValue(last, out var l);
            r.Value.TryGetValue(first, out var f);
            if (string.IsNullOrWhiteSpace(l) && string.IsNullOrWhiteSpace(f)) continue;
            r.Value.TryGetValue(id, out var matricule);
            string? b = null;
            if (birth is not null) r.Value.TryGetValue(birth, out b);
            var student = new GradeStudent { Row = r.Key, Id = matricule ?? "", LastName = Clean(l), FirstName = Clean(f), Birth = b ?? "" };
            foreach (var c in sheet.Columns)
                if (r.Value.TryGetValue(c.Letter, out var v) && v.Length > 0) student.Marks[c.Letter] = v;
            sheet.Students.Add(student);
        }
        if (sheet.Students.Count == 0) return null;

        // Two students with the same name: the birth date tells them apart.
        foreach (var same in sheet.Students.GroupBy(s => QuizNames.Normalize(s.FullName)).Where(g => g.Count() > 1))
            foreach (var s in same) s.Display = s.FullName + (s.Birth.Length > 0 ? $" ({s.Birth})" : $" ({s.Row})");
        foreach (var s in sheet.Students.Where(s => s.Display.Length == 0)) s.Display = s.FullName;

        // "... الفوج التربوي : ثانية  متوسط    1 مادة : ..." → "ثانية متوسط 1"
        var titleLine = rows.Where(r => r.Key < header).SelectMany(r => r.Value.Values).FirstOrDefault(v => v.Contains("الفوج")); // no-l10n
        var m = titleLine is null ? Match.Empty : Regex.Match(titleLine, "الفوج التربوي\\s*:\\s*(?<g>.*?)\\s*(?:مادة\\s*:|$)"); // no-l10n
        sheet.Title = m.Success && m.Groups["g"].Value.Trim().Length > 0 ? Clean(m.Groups["g"].Value) : name;
        return sheet;
    }

    static string Clean(string? s) => Regex.Replace(s ?? "", "\\s+", " ").Trim();
}

public sealed class GradeColumn
{
    public string Letter { get; set; } = "";

    /// <summary>"الفرض /20", "معدل الفروض /20", "الإختبار /20"...</summary>
    public string Header { get; set; } = "";

    /// <summary>The exam (اختبار); otherwise the test (فرض / معدل الفروض).</summary>
    public bool IsExam { get; set; }

    public override string ToString() => Header;
}

public sealed class GradeStudent
{
    /// <summary>Row number in the sheet (1-based, as Excel shows it).</summary>
    public int Row { get; set; }
    public string Id { get; set; } = "";
    public string LastName { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string Birth { get; set; } = "";

    /// <summary>The name shown to the students and the teacher (unique within the sheet).</summary>
    public string Display { get; set; } = "";

    /// <summary>Column letter → what the file already holds ("14.5", "غ م").</summary>
    public Dictionary<string, string> Marks { get; } = new();

    public string FullName => (LastName + " " + FirstName).Trim();

    /// <summary>A name typed or picked in a quiz is this student ("اللقب الاسم" or "الاسم اللقب").</summary>
    public bool IsNamed(string name)
    {
        var n = QuizNames.Normalize(name);
        return n == QuizNames.Normalize(Display) || n == QuizNames.Normalize(FullName)
            || n == QuizNames.Normalize(FirstName + " " + LastName);
    }

    public override string ToString() => Display;
}
