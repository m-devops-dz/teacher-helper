using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>A PC students can be seated at, for the lists' "PC" column.</summary>
sealed class SeatChoice
{
    public SeatChoice(string key, string label)
    {
        Key = key;
        Label = label;
    }

    /// <summary><see cref="StudentItem.SeatKey"/>, "" = no PC.</summary>
    public string Key { get; }
    public string Label { get; }

    public static List<SeatChoice> For(TeacherController ctl, IEnumerable<string?> alsoUsed)
    {
        var list = new List<SeatChoice> { new("", "—") };
        foreach (var s in ctl.Students.OrderBy(s => s.PcLabel, NaturalComparer.Instance))
            list.Add(new SeatChoice(s.SeatKey, s.PcLabel));
        foreach (var key in alsoUsed.Where(k => !string.IsNullOrEmpty(k) && list.All(c => c.Key != k)).Distinct())
            list.Add(new SeatChoice(key!, ctl.SeatName(key)));
        return list;
    }
}

static class Ui
{
    public static Window Dialog(Window? owner, string title, double width, double height)
    {
        var area = SystemParameters.WorkArea;
        return new Window
        {
            Title = title,
            Owner = owner,
            Width = Math.Min(width, area.Width - 20),
            Height = Math.Min(height, area.Height - 20),
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            FlowDirection = FlowDirection.RightToLeft,
            ShowInTaskbar = false,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
            Background = new SolidColorBrush(Color.FromRgb(0xF7, 0xF7, 0xF7)),
        };
    }

    public static Button Button(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 6), MinWidth = 70 };
        if (primary) b.FontWeight = FontWeights.SemiBold;
        b.Click += (_, _) => click();
        return b;
    }

    public static TextBlock Label(string text, double top = 10) =>
        new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4) };

    public static TextBlock Hint(string text) =>
        new() { Text = text, Foreground = Brushes.Gray, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) };

    public static WrapPanel Row(params UIElement[] children)
    {
        var p = new WrapPanel();
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static T Docked<T>(T e, Dock dock) where T : UIElement
    {
        DockPanel.SetDock(e, dock);
        return e;
    }

    public static DataGrid Grid() => new()
    {
        AutoGenerateColumns = false,
        CanUserAddRows = false,
        CanUserDeleteRows = false,
        CanUserResizeRows = false,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        SelectionMode = DataGridSelectionMode.Extended,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
        HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE5, 0xE5)),
        RowHeight = 28,
        Background = Brushes.White,
    };

    public static DataGridComboBoxColumn SeatColumn(List<SeatChoice> seats, string path) => new()
    {
        Header = "الحاسوب",
        ItemsSource = seats,
        DisplayMemberPath = nameof(SeatChoice.Label),
        SelectedValuePath = nameof(SeatChoice.Key),
        SelectedValueBinding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged, TargetNullValue = "" },
        Width = new DataGridLength(170),
    };
}

/// <summary>
/// The teacher's groups: name ("1ع5 فوج2"), weekly hours, students and their PCs. Students can register
/// themselves: each PC shows a "type your name" page and the names come back with the PC they were typed on.
/// </summary>
sealed class ClassesWindow
{
    readonly TeacherController _ctl;
    readonly IReadOnlyList<StudentItem> _targets;
    readonly string _targetText;
    readonly Window _win;
    readonly ListBox _classes = new() { DisplayMemberPath = nameof(SchoolClass.Name), Background = Brushes.White };
    readonly TextBox _name = new() { FontSize = 15, Padding = new Thickness(4, 2, 4, 2) };
    readonly ListBox _slots = new() { Height = 74, DisplayMemberPath = nameof(ClassSlot.Label), Background = Brushes.White };
    readonly ComboBox _day = new() { Width = 100, Margin = new Thickness(0, 0, 6, 6) };
    readonly TextBox _from = new() { Width = 60, Text = "08:00", Margin = new Thickness(0, 0, 6, 6), FlowDirection = FlowDirection.LeftToRight };
    readonly TextBox _to = new() { Width = 60, Text = "09:00", Margin = new Thickness(0, 0, 6, 6), FlowDirection = FlowDirection.LeftToRight };
    readonly DataGrid _students = Ui.Grid();
    readonly TextBlock _count = new() { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) };
    readonly Button _register;
    readonly TextBlock _registerState = new() { Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x5A, 0xA8)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
    readonly DockPanel _details;
    readonly HashSet<StudentItem> _registered = new();

    ClassesWindow(Window owner, TeacherController ctl, IReadOnlyList<StudentItem> targets, string targetText)
    {
        _ctl = ctl;
        _targets = targets;
        _targetText = targetText;
        _win = Ui.Dialog(owner, "الأفواج والتلاميذ", 980, 720);

        foreach (var d in ClassSlot.Week) _day.Items.Add(new ComboBoxItem { Content = ClassSlot.DayName((int)d), Tag = (int)d });
        _day.SelectedIndex = Array.IndexOf(ClassSlot.Week, DateTime.Now.DayOfWeek);

        // --- the groups (start of the window)
        var left = new DockPanel { Width = 220, Margin = new Thickness(0, 0, 14, 0) };
        left.Children.Add(Ui.Docked(Ui.Label("الأفواج:", 0), Dock.Top));
        left.Children.Add(Ui.Docked(Ui.Row(Ui.Button("فوج جديد...", NewClass, primary: true), Ui.Button("حذف", DeleteClass)), Dock.Bottom));
        left.Children.Add(_classes);
        _classes.SelectionChanged += (_, _) => ShowClass();

        // --- the selected group
        _name.LostFocus += (_, _) => Rename();
        _name.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Rename(); };

        _students.Columns.Add(new DataGridTextColumn { Header = "الاسم واللقب", Binding = new Binding(nameof(ClassStudent.Name)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _students.CellEditEnding += (_, _) => _win.Dispatcher.BeginInvoke(new Action(Changed));

        _register = Ui.Button("تسجيل التلاميذ من حواسيبهم", () => _ = ToggleRegisterAsync(), primary: true);

        _details = new DockPanel();
        var top = new StackPanel();
        top.Children.Add(Ui.Label("اسم الفوج (مثلاً: 1ع5 فوج2):", 0));
        top.Children.Add(_name);
        top.Children.Add(Ui.Label("يدرس في القاعة كل أسبوع:"));
        top.Children.Add(_slots);
        top.Children.Add(Ui.Row(_day, new TextBlock { Text = "من", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) }, _from,
            new TextBlock { Text = "إلى", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) }, _to,
            Ui.Button("إضافة الحصة", AddSlot), Ui.Button("حذف الحصة", DeleteSlot)));
        top.Children.Add(Ui.Hint("في وقت الحصة تظهر أسماء تلاميذ هذا الفوج على حواسيبهم بدل أسماء الحواسيب."));
        top.Children.Add(_count);
        _details.Children.Add(Ui.Docked(top, Dock.Top));

        var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(Ui.Row(
            Ui.Button("إضافة تلميذ...", AddStudent),
            Ui.Button("لصق قائمة أسماء...", PasteStudents),
            Ui.Button("حذف المحدد", DeleteStudents)));
        bottom.Children.Add(Ui.Row(_register, Ui.Button("تسجيل الحضور الآن...", Attendance), Ui.Button("تصدير سجل الحضور (Excel)", Export)));
        bottom.Children.Add(_registerState);
        bottom.Children.Add(Ui.Hint("التسجيل: تظهر على حواسيب التلاميذ (" + targetText + ") صفحة يكتب فيها كل تلميذ اسمه ولقبه، " +
                                    "ويمكن لتلميذين على حاسوب واحد كتابة اسميهما. يُحفظ كل اسم مع الحاسوب الذي كُتب عليه."));
        _details.Children.Add(Ui.Docked(bottom, Dock.Bottom));
        _details.Children.Add(_students);

        var close = Ui.Button("إغلاق", () => _win.Close());
        close.IsCancel = true;
        var root = new DockPanel { Margin = new Thickness(14) };
        root.Children.Add(Ui.Docked(Ui.Row(close), Dock.Bottom));
        root.Children.Add(Ui.Docked(left, Dock.Left));
        root.Children.Add(_details);
        _win.Content = root;

        _ctl.RegisterNamesReceived += OnNames;
        _win.Closed += async (_, _) =>
        {
            _ctl.RegisterNamesReceived -= OnNames;
            Changed();
            await _ctl.StopRegisterAsync();
        };

        RefreshClasses(_ctl.CurrentClass ?? _ctl.Settings.Classes.FirstOrDefault());
    }

    public static void Open(Window owner, TeacherController ctl, IReadOnlyList<StudentItem> targets, string targetText) =>
        new ClassesWindow(owner, ctl, targets, targetText)._win.ShowDialog();

    SchoolClass? Selected => _classes.SelectedItem as SchoolClass;

    void RefreshClasses(SchoolClass? select)
    {
        _classes.ItemsSource = null;
        _classes.ItemsSource = _ctl.Settings.Classes;
        _classes.SelectedItem = select;
        ShowClass();
    }

    void ShowClass()
    {
        var cls = Selected;
        _details.IsEnabled = cls is not null;
        _name.Text = cls?.Name ?? "";
        _slots.ItemsSource = cls?.Slots;
        if (_students.Columns.Count > 1) _students.Columns.RemoveAt(1);
        if (cls is not null) _students.Columns.Add(Ui.SeatColumn(SeatChoice.For(_ctl, cls.Students.Select(s => s.Seat)), nameof(ClassStudent.Seat)));
        // Same list object after names arrived: WPF ignores re-setting it, so clear it first to show the new rows.
        _students.ItemsSource = null;
        _students.ItemsSource = cls?.Students;
        UpdateCount();
    }

    void UpdateCount()
    {
        var cls = Selected;
        _count.Text = cls is null ? "التلاميذ:" : $"التلاميذ ({cls.Students.Count}) — غيّر الحاسوب من القائمة لتغيير مكان التلميذ:";
    }

    void Changed()
    {
        foreach (var s in _ctl.Settings.Classes.SelectMany(c => c.Students))
            if (s.Seat == "") s.Seat = null;
        _ctl.OnClassesChanged();
        UpdateCount();
    }

    void NewClass()
    {
        var name = Dialogs.Ask(_win, "فوج جديد", "اسم الفوج (مثلاً: 1ع5 فوج2):", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        var cls = new SchoolClass { Name = name!.Trim() };
        // Usually created at the start of its lesson: this hour of the week.
        var now = DateTime.Now;
        cls.Slots.Add(new ClassSlot { Day = (int)now.DayOfWeek, From = ClassSlot.FormatTime(now.Hour * 60), To = ClassSlot.FormatTime(Math.Min(23 * 60 + 59, now.Hour * 60 + 60)) });
        _ctl.Settings.Classes.Add(cls);
        Changed();
        RefreshClasses(cls);
    }

    void DeleteClass()
    {
        if (Selected is not { } cls) return;
        if (!Dialogs.Confirm($"حذف الفوج «{cls.Name}» مع قائمة تلاميذه وسجل حضوره؟")) return;
        _ctl.Settings.Classes.Remove(cls);
        Changed();
        RefreshClasses(_ctl.Settings.Classes.FirstOrDefault());
    }

    void Rename()
    {
        if (Selected is not { } cls || string.IsNullOrWhiteSpace(_name.Text) || _name.Text.Trim() == cls.Name) return;
        cls.Name = _name.Text.Trim();
        Changed();
        _classes.Items.Refresh();
    }

    void AddSlot()
    {
        if (Selected is not { } cls) return;
        if (!ClassSlot.TryParseTime(_from.Text, out int from) || !ClassSlot.TryParseTime(_to.Text, out int to) || to <= from)
        {
            Dialogs.Warn("اكتب ساعة البداية والنهاية هكذا: 09:00 و 10:00");
            return;
        }
        cls.Slots.Add(new ClassSlot { Day = (int)((ComboBoxItem)_day.SelectedItem).Tag, From = ClassSlot.FormatTime(from), To = ClassSlot.FormatTime(to) });
        cls.Slots.Sort((a, b) => Array.IndexOf(ClassSlot.Week, (DayOfWeek)a.Day) != Array.IndexOf(ClassSlot.Week, (DayOfWeek)b.Day)
            ? Array.IndexOf(ClassSlot.Week, (DayOfWeek)a.Day).CompareTo(Array.IndexOf(ClassSlot.Week, (DayOfWeek)b.Day))
            : string.CompareOrdinal(a.From, b.From));
        _slots.Items.Refresh();
        Changed();
    }

    void DeleteSlot()
    {
        if (Selected is not { } cls || _slots.SelectedItem is not ClassSlot slot) return;
        cls.Slots.Remove(slot);
        _slots.Items.Refresh();
        Changed();
    }

    void AddStudent()
    {
        if (Selected is not { } cls) return;
        var name = Dialogs.Ask(_win, "تلميذ جديد", "الاسم واللقب:", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (cls.Find(name!) is null) cls.Students.Add(new ClassStudent { Name = name!.Trim() });
        _students.Items.Refresh();
        Changed();
    }

    /// <summary>A class list copied from Excel or a document: one name per line.</summary>
    void PasteStudents()
    {
        if (Selected is not { } cls) return;
        var box = new TextBox { AcceptsReturn = true, Height = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14, Margin = new Thickness(0, 6, 0, 10) };
        var win = Ui.Dialog(_win, "لصق قائمة أسماء", 420, 420);
        win.SizeToContent = SizeToContent.Height;
        var ok = Ui.Button("إضافة", () => win.DialogResult = true, primary: true);
        ok.IsDefault = false;
        var cancel = Ui.Button("إلغاء", () => win.DialogResult = false);
        cancel.IsCancel = true;
        win.Content = new StackPanel
        {
            Margin = new Thickness(14),
            Children = { Ui.Label("اسم ولقب كل تلميذ في سطر (يمكن اللصق من Excel):", 0), box, Ui.Row(ok, cancel) },
        };
        win.Loaded += (_, _) => box.Focus();
        if (win.ShowDialog() != true) return;
        int added = 0;
        foreach (var line in box.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            // Excel rows: "1<TAB>Name<TAB>Surname" — numbers dropped, the cells joined.
            var name = string.Join(" ", line.Split('\t').Select(c => c.Trim()).Where(c => c.Length > 0 && !c.All(char.IsDigit)));
            if (name.Length < 2 || cls.Find(name) is not null) continue;
            cls.Students.Add(new ClassStudent { Name = name });
            added++;
        }
        _students.Items.Refresh();
        Changed();
        _ctl.Activity = $"أُضيف {added} تلميذ إلى {cls.Name}";
    }

    void DeleteStudents()
    {
        if (Selected is not { } cls) return;
        var picked = _students.SelectedItems.OfType<ClassStudent>().ToList();
        if (picked.Count == 0) return;
        if (!Dialogs.Confirm($"حذف {picked.Count} تلميذ من «{cls.Name}»؟")) return;
        foreach (var s in picked) cls.Students.Remove(s);
        _students.Items.Refresh();
        Changed();
    }

    async Task ToggleRegisterAsync()
    {
        if (_ctl.RegisterId is not null)
        {
            await _ctl.StopRegisterAsync();
            _register.Content = "تسجيل التلاميذ من حواسيبهم";
            _registerState.Text = $"انتهى التسجيل: {_registered.Count} حاسوب أرسل الأسماء.";
            return;
        }
        if (Selected is not { } cls) return;
        Changed();
        _registered.Clear();
        int n = await _ctl.StartRegisterAsync(cls, _targets);
        if (n == 0)
        {
            Dialogs.Warn("لا يوجد أي حاسوب متصل.");
            await _ctl.StopRegisterAsync();
            return;
        }
        _register.Content = "إيقاف التسجيل";
        _registerState.Text = $"صفحة التسجيل مفتوحة على {n} حاسوب ({_targetText}). الأسماء تُضاف هنا عند وصولها...";
    }

    void OnNames(StudentItem pc, List<string> names)
    {
        _registered.Add(pc);
        _registerState.Text = $"وصلت الأسماء من {_registered.Count} حاسوب. آخرها {pc.PcLabel}: {string.Join(" / ", names)}";
        ShowClass();
    }

    void Attendance()
    {
        if (Selected is not { } cls) return;
        Changed();
        AttendanceWindow.Open(_win, _ctl, cls);
        ShowClass();
    }

    void Export()
    {
        if (Selected is not { } cls) return;
        if (cls.Attendance.Count == 0)
        {
            Dialogs.Info("لم يُسجَّل أي حضور لهذا الفوج بعد.");
            return;
        }
        try
        {
            Directory.CreateDirectory(SchoolClass.AttendanceFolder);
            var path = System.IO.Path.Combine(SchoolClass.AttendanceFolder, SchoolClass.SafeFileName(cls.Name) + " - الحضور.csv");
            cls.ExportAttendance(path, _ctl.SeatName);
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Attendance export failed", ex);
            Dialogs.Warn("تعذر حفظ الملف (ربما هو مفتوح في Excel): " + ex.Message);
        }
    }
}

/// <summary>Start of the lesson: who is here, and at which PC. Present is ticked for the students whose PC is on.</summary>
sealed class AttendanceWindow
{
    sealed class Row : ObservableObject
    {
        bool _present;
        string _seat;

        public Row(ClassStudent student, bool present)
        {
            Student = student;
            _present = present;
            _seat = student.Seat ?? "";
        }

        public ClassStudent Student { get; }
        public string Name => Student.Name;
        public bool Present { get => _present; set => Set(ref _present, value); }
        public string Seat { get => _seat; set => Set(ref _seat, value ?? ""); }
    }

    readonly TeacherController _ctl;
    readonly SchoolClass _cls;
    readonly Window _win;
    readonly List<Row> _rows;
    readonly DataGrid _grid = Ui.Grid();
    readonly TextBlock _summary = new() { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 6) };

    AttendanceWindow(Window owner, TeacherController ctl, SchoolClass cls)
    {
        _ctl = ctl;
        _cls = cls;
        _win = Ui.Dialog(owner, "الحضور — " + cls.Name, 640, 700);

        var record = cls.CurrentRecord(DateTime.Now);
        var online = new HashSet<string>(ctl.Students.Where(s => s.Online).Select(s => s.SeatKey));
        _rows = cls.Students.OrderBy(s => s.Name, StringComparer.CurrentCulture)
            .Select(s => new Row(s, record is not null ? record.Present.Contains(s.Id) : s.Seat is not null && online.Contains(s.Seat)))
            .ToList();
        foreach (var r in _rows) r.PropertyChanged += (_, _) => UpdateSummary();

        _grid.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = "حاضر", Width = new DataGridLength(60),
            Binding = new Binding(nameof(Row.Present)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
        });
        _grid.Columns.Add(new DataGridTextColumn { Header = "الاسم واللقب", Binding = new Binding(nameof(Row.Name)), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(Ui.SeatColumn(SeatChoice.For(ctl, cls.Students.Select(s => s.Seat)), nameof(Row.Seat)));
        _grid.ItemsSource = _rows;
        // One click ticks the box (not a first click to select the row).
        _grid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement fe && fe.DataContext is Row row && FindCell(fe)?.Column is DataGridCheckBoxColumn)
            {
                row.Present = !row.Present;
                e.Handled = true;
            }
        };

        var save = Ui.Button("حفظ الحضور", Save, primary: true);
        save.IsDefault = true;
        var cancel = Ui.Button("إلغاء", () => _win.Close());
        cancel.IsCancel = true;

        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = cls.Name, FontSize = 18, FontWeight = FontWeights.Bold });
        top.Children.Add(Ui.Hint(record is null
            ? "عُلِّم حاضراً كل تلميذ حاسوبه متصل الآن. صحّح ما يلزم، ويمكنك تغيير الحاسوب الذي يجلس عليه كل تلميذ."
            : "الحضور مسجَّل لهذه الحصة: يمكنك تصحيحه."));
        top.Children.Add(Ui.Row(
            Ui.Button("الكل حاضر", () => _rows.ForEach(r => r.Present = true)),
            Ui.Button("الكل غائب", () => _rows.ForEach(r => r.Present = false)),
            Ui.Button("حسب الحواسيب المتصلة", () =>
            {
                var on = new HashSet<string>(_ctl.Students.Where(s => s.Online).Select(s => s.SeatKey));
                _rows.ForEach(r => r.Present = r.Seat.Length > 0 && on.Contains(r.Seat));
            }),
            Ui.Button("تلميذ جديد...", AddStudent)));

        var root = new DockPanel { Margin = new Thickness(14) };
        root.Children.Add(Ui.Docked(top, Dock.Top));
        root.Children.Add(Ui.Docked(Ui.Row(save, cancel), Dock.Bottom));
        root.Children.Add(Ui.Docked(_summary, Dock.Bottom));
        root.Children.Add(_grid);
        _win.Content = root;
        UpdateSummary();
    }

    public static void Open(Window owner, TeacherController ctl, SchoolClass cls) => new AttendanceWindow(owner, ctl, cls)._win.ShowDialog();

    static DataGridCell? FindCell(DependencyObject d)
    {
        while (d is not null && d is not DataGridCell) d = VisualTreeHelper.GetParent(d);
        return d as DataGridCell;
    }

    void UpdateSummary()
    {
        int present = _rows.Count(r => r.Present);
        _summary.Text = $"الحاضرون: {present}     الغائبون: {_rows.Count - present}     المجموع: {_rows.Count}";
    }

    void AddStudent()
    {
        var name = Dialogs.Ask(_win, "تلميذ جديد", "الاسم واللقب:", "");
        if (string.IsNullOrWhiteSpace(name) || _cls.Find(name!) is not null) return;
        var s = new ClassStudent { Name = name!.Trim() };
        _cls.Students.Add(s);
        var row = new Row(s, true);
        row.PropertyChanged += (_, _) => UpdateSummary();
        _rows.Add(row);
        _grid.Items.Refresh();
        UpdateSummary();
    }

    void Save()
    {
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        foreach (var r in _rows) r.Student.Seat = r.Seat.Length == 0 ? null : r.Seat;
        _ctl.SaveAttendance(_cls, _rows.Where(r => r.Present).Select(r => r.Student));
        _win.Close();
    }
}

/// <summary>Tile menu: which students of the current group sit at this PC.</summary>
static class SeatDialog
{
    public static void Open(Window owner, TeacherController ctl, StudentItem pc)
    {
        var cls = ctl.CurrentClass;
        if (cls is null)
        {
            Dialogs.Info("اختر الفوج أولاً (القائمة «الفوج» فوق الحواسيب)، أو أنشئه من زر الأفواج في الشريط الجانبي.");
            return;
        }
        var win = Ui.Dialog(owner, "التلاميذ على " + pc.PcLabel, 420, 600);
        var list = new StackPanel();
        var boxes = new List<KeyValuePair<CheckBox, ClassStudent>>();
        foreach (var s in cls.Students.OrderBy(s => s.Seat == pc.SeatKey ? 0 : 1).ThenBy(s => s.Name, StringComparer.CurrentCulture))
        {
            var elsewhere = s.Seat is not null && s.Seat != pc.SeatKey ? "   (" + ctl.SeatName(s.Seat) + ")" : "";
            var box = new CheckBox { Content = s.Name + elsewhere, IsChecked = s.Seat == pc.SeatKey, Margin = new Thickness(0, 3, 0, 3), FontSize = 14 };
            boxes.Add(new KeyValuePair<CheckBox, ClassStudent>(box, s));
            list.Children.Add(box);
        }
        var ok = Ui.Button("حفظ", () => win.DialogResult = true, primary: true);
        ok.IsDefault = true;
        var cancel = Ui.Button("إلغاء", () => win.DialogResult = false);
        cancel.IsCancel = true;
        var root = new DockPanel { Margin = new Thickness(14) };
        root.Children.Add(Ui.Docked(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = cls.Name, FontSize = 16, FontWeight = FontWeights.Bold },
                Ui.Hint("علّم التلميذ أو التلميذين الجالسين على هذا الحاسوب. تلميذ في حاسوب آخر يُنقل إلى هذا."),
            },
        }, Dock.Top));
        root.Children.Add(Ui.Docked(Ui.Row(ok, cancel), Dock.Bottom));
        root.Children.Add(cls.Students.Count == 0
            ? Ui.Hint("لا يوجد تلاميذ في هذا الفوج بعد: سجّلهم من زر الأفواج.")
            : new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        win.Content = root;
        if (win.ShowDialog() != true) return;
        foreach (var pair in boxes)
        {
            if (pair.Key.IsChecked == true) pair.Value.Seat = pc.SeatKey;
            else if (pair.Value.Seat == pc.SeatKey) pair.Value.Seat = null;
        }
        ctl.OnClassesChanged();
    }
}

/// <summary>
/// How the PCs stand in the lab: a ready shape with the length of each wall, or any shape drawn on the grid
/// (click an empty cell: the next place; click a place: removed). The numbers are the order PCs fill the places.
/// </summary>
static class RoomShapeDialog
{
    public static bool Open(Window owner, TeacherController ctl)
    {
        var room = ctl.Settings.Room;
        var win = Ui.Dialog(owner, "شكل القاعة", 760, 780);
        win.SizeToContent = SizeToContent.Height;

        string shape = room?.Shape ?? RoomShape.U;
        var sides = room?.Sides.ToList() ?? new List<int>();
        if (shape != RoomShape.Free && sides.Count != RoomShape.SideLabels(shape).Length)
            sides = RoomShape.DefaultSides(shape, room?.Count ?? Math.Max(ctl.Students.Count, 1));
        var places = room?.Places.Select(p => new RoomPlace { X = p.X, Y = p.Y }).ToList() ?? RoomShape.Generate(shape, sides);

        var shapes = new StackPanel();
        var radios = new List<RadioButton>();
        var lengths = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var total = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 6) };
        var grid = new Canvas
        {
            Height = 330, Background = Brushes.White, Margin = new Thickness(0, 6, 0, 6),
            FlowDirection = FlowDirection.LeftToRight, ClipToBounds = true, Cursor = Cursors.Hand,
        };
        bool quiet = false;

        // The cells shown: the places and a free row / column around them to draw further. The grid stays where it
        // is while the teacher draws (a place stays under the mouse); it only grows when a place reaches its edge.
        double minX = 0, minY = 0, cell = 1, left = 0;
        int cols = 0, rows = 0;
        bool fit = true;

        void Draw()
        {
            total.Text = $"عدد الأماكن: {places.Count}";
            grid.Children.Clear();
            if (grid.ActualWidth <= 0) return;
            if (fit)
            {
                fit = false;
                minX = (places.Count == 0 ? 0 : Math.Floor(places.Min(p => p.X))) - 1;
                minY = (places.Count == 0 ? 0 : Math.Floor(places.Min(p => p.Y))) - 1;
                cols = rows = 0;
            }
            if (places.Count > 0)
            {
                double growX = Math.Max(0, minX - (Math.Floor(places.Min(p => p.X)) - 1));
                double growY = Math.Max(0, minY - (Math.Floor(places.Min(p => p.Y)) - 1));
                minX -= growX;
                minY -= growY;
                cols += (int)growX;
                rows += (int)growY;
            }
            cols = Math.Max(Math.Max(12, cols), (int)Math.Ceiling((places.Count == 0 ? 0 : places.Max(p => p.X)) - minX) + 2);
            rows = Math.Max(Math.Max(7, rows), (int)Math.Ceiling((places.Count == 0 ? 0 : places.Max(p => p.Y)) - minY) + 2);
            double height = grid.ActualHeight - 22; // the front label under the grid
            cell = Math.Min(grid.ActualWidth / cols, height / rows);
            left = (grid.ActualWidth - cols * cell) / 2;
            var line = new SolidColorBrush(Color.FromRgb(0xE2, 0xE6, 0xEC));
            for (int x = 0; x <= cols; x++)
                grid.Children.Add(new Line { X1 = left + x * cell, X2 = left + x * cell, Y1 = 0, Y2 = rows * cell, Stroke = line });
            for (int y = 0; y <= rows; y++)
                grid.Children.Add(new Line { X1 = left, X2 = left + cols * cell, Y1 = y * cell, Y2 = y * cell, Stroke = line });
            int i = 1;
            foreach (var p in places)
            {
                double px = left + (p.X - minX) * cell, py = (p.Y - minY) * cell;
                var r = new Rectangle { Width = cell * 0.84, Height = cell * 0.7, Fill = new SolidColorBrush(Color.FromRgb(0x3A, 0xA0, 0xD8)), RadiusX = 3, RadiusY = 3 };
                Canvas.SetLeft(r, px + cell * 0.08);
                Canvas.SetTop(r, py + cell * 0.15);
                grid.Children.Add(r);
                var t = new TextBlock
                {
                    Text = (i++).ToString(), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold,
                    FontSize = Math.Max(9, cell * 0.32), Width = cell, TextAlignment = TextAlignment.Center,
                };
                Canvas.SetLeft(t, px);
                Canvas.SetTop(t, py + cell * 0.5 - t.FontSize * 0.7);
                grid.Children.Add(t);
            }
            var front = new TextBlock
            {
                Text = "▼ مقدمة القاعة (الأستاذ والسبورة)", Foreground = Brushes.Gray, FontSize = 12,
                FlowDirection = FlowDirection.RightToLeft, Width = grid.ActualWidth, TextAlignment = TextAlignment.Center,
            };
            Canvas.SetTop(front, rows * cell + 3);
            grid.Children.Add(front);
        }

        void Regenerate()
        {
            places = RoomShape.Generate(shape, sides);
            fit = true;
            Draw();
        }

        void FillLengths()
        {
            lengths.Children.Clear();
            var labels = RoomShape.SideLabels(shape);
            for (int k = 0; k < labels.Length; k++)
            {
                int index = k;
                var box = new TextBox { Width = 46, FontSize = 14, FlowDirection = FlowDirection.LeftToRight, Text = sides[k].ToString(), Margin = new Thickness(0, 0, 18, 6) };
                box.TextChanged += (_, _) =>
                {
                    if (!int.TryParse(box.Text.Trim(), out int n) || n < 0 || n > 40) return;
                    sides[index] = n;
                    Regenerate();
                };
                lengths.Children.Add(new TextBlock { Text = labels[k] + ":", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) });
                lengths.Children.Add(box);
            }
            lengths.Visibility = labels.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        foreach (var s in new[] { RoomShape.U, RoomShape.L, RoomShape.Walls, RoomShape.Rows, RoomShape.Free })
        {
            var rb = new RadioButton { Content = RoomShape.Label(s), Tag = s, GroupName = "shape", Margin = new Thickness(0, 3, 0, 3), FontSize = 14, IsChecked = s == shape };
            rb.Checked += (_, _) =>
            {
                if (quiet) return;
                shape = s;
                // A ready shape starts from as many places as drawn so far; the free shape keeps the drawing.
                sides = RoomShape.DefaultSides(s, places.Count == 0 ? Math.Max(ctl.Students.Count, 1) : places.Count);
                FillLengths();
                if (s != RoomShape.Free) Regenerate();
            };
            radios.Add(rb);
            shapes.Children.Add(rb);
        }

        // Changed by hand on the grid: a free shape from now on.
        void ToFree()
        {
            if (shape == RoomShape.Free) return;
            shape = RoomShape.Free;
            sides = new List<int>();
            quiet = true;
            radios.First(r => (string)r.Tag == RoomShape.Free).IsChecked = true;
            quiet = false;
            FillLengths();
        }

        grid.MouseLeftButtonDown += (_, e) =>
        {
            var pos = e.GetPosition(grid);
            int cx = (int)Math.Floor((pos.X - left) / cell), cy = (int)Math.Floor(pos.Y / cell);
            if (cx < 0 || cy < 0 || cx >= cols || cy >= rows) return;
            double x = cx + minX, y = cy + minY;
            var hit = places.FirstOrDefault(p => Math.Floor(p.X) == x && Math.Floor(p.Y) == y);
            if (hit is not null) places.Remove(hit);
            else if (places.Count < 80) places.Add(new RoomPlace { X = x, Y = y });
            ToFree();
            Draw();
        };
        grid.SizeChanged += (_, _) => Draw();

        var undo = Ui.Button("حذف آخر مكان", () =>
        {
            if (places.Count == 0) return;
            places.RemoveAt(places.Count - 1);
            ToFree();
            Draw();
        });
        var clear = Ui.Button("مسح الكل", () =>
        {
            places.Clear();
            ToFree();
            Draw();
        });

        var replace = new CheckBox
        {
            Content = "وضع كل الحواسيب من جديد في الأماكن (حسب ترتيبها الحالي)", IsChecked = room is null, Margin = new Thickness(0, 4, 0, 0),
        };

        var ok = Ui.Button("تطبيق", () =>
        {
            if (places.Count == 0)
            {
                MessageBox.Show(win, "ارسم مكانا واحدا على الأقل.", "شكل القاعة", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            win.DialogResult = true;
        }, primary: true);
        ok.IsDefault = true;
        var cancel = Ui.Button("إلغاء", () => win.DialogResult = false);
        cancel.IsCancel = true;

        FillLengths();
        win.Content = new StackPanel
        {
            Margin = new Thickness(14),
            Children =
            {
                Ui.Label("شكل ترتيب الحواسيب:", 0),
                shapes,
                lengths,
                Ui.Hint("أو ارسم أي شكل: انقر على خانة فارغة لإضافة المكان التالي، وعلى مكان لحذفه. الأرقام هي ترتيب امتلاء الأماكن بالحواسيب."),
                grid,
                Ui.Row(total, undo, clear),
                replace,
                Ui.Hint("بعد ذلك اضغط «تحريك الحواسيب» واسحب كل حاسوب إلى مكانه الحقيقي (يُعرف كل حاسوب بعنوان MAC الخاص به، فيبقى في مكانه ولو تغيّر اسمه أو عنوان IP)."),
                Ui.Row(ok, cancel),
            },
        };
        if (win.ShowDialog() != true) return false;
        ctl.SetRoomLayout(shape, sides, places, replace.IsChecked == true);
        return true;
    }
}
