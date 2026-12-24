using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Allowed keyboards on the student PCs (add-on). The list starts with the keyboards found on the PCs connected and on
/// this one, so the teacher only ticks boxes; any other keyboard of Windows can be added. Saving applies it at once.
/// </summary>
sealed class KeyboardsDialog : Window
{
    readonly TeacherController _ctl;
    readonly TeacherSettings _s;
    readonly StackPanel _list = new();
    readonly Dictionary<string, CheckBox> _boxes = new();
    readonly ComboBox _more = new() { MinWidth = 300, MaxDropDownHeight = 320, Margin = new Thickness(0, 0, 8, 0), DisplayMemberPath = nameof(Choice.Name), IsTextSearchEnabled = true };
    readonly CheckBox _remove = Option(L.T("حذف كل لوحة مفاتيح غير محددة من حساب التلميذ (إن أضافها من جديد تُحذف عند الاتصال)"));
    readonly CheckBox _add = Option(L.T("إضافة اللوحات المحددة إن لم تكن موجودة (واحدة لكل لغة، الأولى في القائمة)"));

    sealed class Choice
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
    }

    KeyboardsDialog(Window owner, TeacherController ctl)
    {
        _ctl = ctl;
        _s = ctl.Settings;
        Title = L.T("لوحات المفاتيح المسموحة");
        Owner = owner;
        Width = 580;
        Height = Math.Min(560, SystemParameters.WorkArea.Height - 40);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = L.Flow;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        var allowed = _s.KeyboardsAllowed ?? new List<string>();
        var online = ctl.Students.Where(s => s.Online && s.Keyboards.Count > 0).ToList();
        var mine = KeyboardLayouts.Installed();
        // Never chosen yet: this PC's own keyboards are the likely ones.
        foreach (var id in allowed) AddRow(id, true, online);
        foreach (var id in mine) AddRow(id, allowed.Count == 0, online);
        foreach (var id in online.SelectMany(s => s.Keyboards).GroupBy(k => k).OrderByDescending(g => g.Count()).Select(g => g.Key)) AddRow(id, false, online);
        _remove.IsChecked = allowed.Count == 0 || _s.KeyboardsRemoveOthers;
        _add.IsChecked = _s.KeyboardsAddMissing;

        _more.ItemsSource = KeyboardLayouts.All().Select(id => new Choice { Id = id, Name = KeyboardLayouts.Name(id) })
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var more = new Button { Content = L.T("إضافة"), Padding = new Thickness(12, 3, 12, 3) };
        more.Click += (_, _) =>
        {
            if (_more.SelectedItem is not Choice choice) return;
            AddRow(choice.Id, true, online);
            _boxes[choice.Id].IsChecked = true;
            _boxes[choice.Id].BringIntoView();
        };

        var save = new Button { Content = L.T("حفظ وتطبيق"), IsDefault = true, MinWidth = 110, Padding = new Thickness(12, 5, 12, 5) };
        var cancel = new Button { Content = L.T("إلغاء"), IsCancel = true, Width = 100, Margin = new Thickness(8, 0, 0, 0) };
        save.Click += (_, _) => Save();

        var top = Hint(L.T("حدد لوحات المفاتيح التي يستعملها التلاميذ. تظهر هنا لوحات هذا الحاسوب ولوحات حواسيب التلاميذ المتصلة."));
        var bottom = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = L.T("لوحة أخرى (اكتب أول حروف اللغة للبحث):"), Margin = new Thickness(0, 8, 0, 4) },
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4), Children = { _more, more } },
                _remove,
                _add,
                Hint(L.T("اللوحات المحذوفة لا تُرجَع عند إلغاء الخيار. الحواسيب ببرنامج تلميذ أقدم من 1.3.80 لا تطبّق إلا «الفرنسية والعربية فقط».")),
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0), Children = { save, cancel } },
            },
        };
        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(new Border
        {
            BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Background = Brushes.White,
            Child = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8, 4, 8, 4) },
        });
        Content = root;
    }

    /// <returns>Saved.</returns>
    public static bool Open(Window owner, TeacherController ctl) => new KeyboardsDialog(owner, ctl).ShowDialog() == true;

    /// <summary>For the buttons that open this window.</summary>
    public static string ButtonText(TeacherSettings s) =>
        s.AddonKeyboards && s.KeyboardsAllowed is { Count: > 0 } && (s.KeyboardsRemoveOthers || s.KeyboardsAddMissing)
            ? L.T("لوحات المفاتيح المسموحة ({0})...", s.KeyboardsAllowed.Count)
            : L.T("لوحات المفاتيح المسموحة (غير مفعّل)...");

    static CheckBox Option(string text) => new() { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 6, 0, 0) };

    static TextBlock Hint(string text) => new() { Text = text, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };

    void AddRow(string id, bool isChecked, List<StudentItem> online)
    {
        id = id.ToUpperInvariant();
        if (!KeyboardLayouts.IsValid(id) || _boxes.ContainsKey(id)) return;
        int on = online.Count(s => s.Keyboards.Contains(id));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        // Names come from Windows, in any language: their own direction.
        var name = KeyboardLayouts.Name(id);
        row.Children.Add(new TextBlock { Text = name, FlowDirection = L.FlowOf(name) });
        if (on > 0) row.Children.Add(new TextBlock { Text = L.T("على {0} من {1} حاسوب", on, online.Count), Foreground = Brushes.Gray, Margin = new Thickness(12, 0, 0, 0) });
        var box = new CheckBox { Content = row, IsChecked = isChecked, Margin = new Thickness(0, 4, 0, 4) };
        _boxes[id] = box;
        _list.Children.Add(box);
    }

    void Save()
    {
        var allowed = _boxes.Where(b => b.Value.IsChecked == true).Select(b => b.Key).ToList();
        if (allowed.Count == 0 && (_remove.IsChecked == true || _add.IsChecked == true))
        {
            Dialogs.Warn(L.T("حدد لوحة مفاتيح واحدة على الأقل، أو ألغِ خياري الحذف والإضافة."));
            return;
        }
        _s.KeyboardsAllowed = allowed;
        _s.KeyboardsRemoveOthers = _remove.IsChecked == true;
        _s.KeyboardsAddMissing = _add.IsChecked == true;
        _s.Save();
        _ctl.ApplyRestrictions();
        _ctl.Activity = ButtonText(_s).TrimEnd('.');
        DialogResult = true;
    }
}
