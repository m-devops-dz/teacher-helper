using TeacherHelper.Shared;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace TeacherHelper.Teacher;

/// <summary>
/// "Tasks" window: pick a saved to-do list (or write one, one task per line), change it, send it, and follow each
/// PC's progress. Stays open next to the dashboard; the list can be edited and sent again while the students work.
/// </summary>
sealed class TodoListWindow : Window
{
    static TodoListWindow? _open;

    readonly TeacherController _ctl;
    readonly Func<IReadOnlyList<StudentItem>> _targets;
    readonly Func<string> _targetText;
    readonly ListBox _saved = new() { Height = 150, Margin = new Thickness(0, 4, 0, 4), DisplayMemberPath = nameof(SavedTodo.Label) };
    readonly TextBox _title = new() { FontSize = 14, Margin = new Thickness(0, 4, 0, 8), MaxLength = 80 };
    readonly TextBox _tasks = new()
    {
        FontSize = 14, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 190, Margin = new Thickness(0, 4, 0, 4),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    readonly ComboBox _stall = new() { Width = 90, Margin = new Thickness(6, 0, 6, 0) };
    readonly TextBlock _sendTo = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
    readonly Button _send = new() { Padding = new Thickness(14, 5, 14, 5), FontWeight = FontWeights.SemiBold };
    readonly Button _update = new() { Content = L.T("تحديث القائمة عند التلاميذ"), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 0, 0) };
    readonly Button _stop = new() { Content = L.T("إنهاء القائمة"), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 0, 0) };
    readonly ListView _progress = new() { MinHeight = 160 };
    readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(2) };
    bool _busy;

    public static void Open(Window owner, TeacherController ctl, Func<IReadOnlyList<StudentItem>> targets, Func<string> targetText)
    {
        if (_open is null || !_open.IsLoaded)
        {
            _open = new TodoListWindow(owner, ctl, targets, targetText);
            _open.Show();
        }
        if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
        _open.Activate();
    }

    TodoListWindow(Window owner, TeacherController ctl, Func<IReadOnlyList<StudentItem>> targets, Func<string> targetText)
    {
        _ctl = ctl;
        _targets = targets;
        _targetText = targetText;
        Title = L.T("قائمة المهام (To-do)");
        Owner = owner;
        Width = Math.Min(980, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(660, SystemParameters.WorkArea.Height - 20);
        MinWidth = 640;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = L.Flow;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        // ---- saved lists: a click puts the list in the editor
        var save = new Button { Content = L.T("حفظ في القائمة..."), Padding = new Thickness(10, 2, 10, 2) };
        var delete = new Button { Content = L.T("حذف"), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0) };
        var up = new Button { Content = "▲", Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(6, 0, 0, 0), ToolTip = L.T("إلى الأعلى") };
        var clear = new Button { Content = L.T("قائمة جديدة"), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(6, 0, 0, 0) };
        save.Click += (_, _) => SaveCurrent();
        delete.Click += (_, _) =>
        {
            if (_saved.SelectedItem is not SavedTodo t || !Dialogs.Confirm(L.T("حذف القائمة «{0}» من القوائم المحفوظة؟", t.Name))) return;
            _ctl.Settings.SavedTodos.Remove(t);
            _ctl.Settings.Save();
            RefreshSaved();
        };
        up.Click += (_, _) =>
        {
            if (_saved.SelectedItem is not SavedTodo t) return;
            var list = _ctl.Settings.SavedTodos;
            int i = list.IndexOf(t);
            if (i <= 0) return;
            list.RemoveAt(i);
            list.Insert(i - 1, t);
            _ctl.Settings.Save();
            RefreshSaved(t);
        };
        clear.Click += (_, _) =>
        {
            _saved.SelectedItem = null;
            _title.Text = "";
            _tasks.Text = "";
            _title.Focus();
        };
        _saved.SelectionChanged += (_, _) =>
        {
            if (_saved.SelectedItem is not SavedTodo t) return;
            _title.Text = t.Title;
            _tasks.Text = string.Join(Environment.NewLine, t.Tasks);
        };
        RefreshSaved();

        foreach (var m in TeacherSettings.TodoStallChoices) _stall.Items.Add(m);
        _stall.SelectedItem = TeacherSettings.TodoStallChoices.Contains(_ctl.Settings.TodoStallMinutes) ? _ctl.Settings.TodoStallMinutes : 5;
        _stall.SelectionChanged += (_, _) =>
        {
            if (_stall.SelectedItem is not int m) return;
            _ctl.Settings.TodoStallMinutes = m;
            _ctl.Settings.Save();
            _ctl.RefreshTodo();
        };

        var editor = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = L.T("القوائم المحفوظة (نقرة: وضعها في المحرر لتعديلها):") },
                _saved,
                new WrapPanel { Children = { save, delete, up, clear } }, // wraps when the captions are long (French, Russian)
                new TextBlock { Text = L.T("عنوان القائمة:"), Margin = new Thickness(0, 12, 0, 0) },
                _title,
                new TextBlock { Text = L.T("المهام (مهمة في كل سطر):") },
                _tasks,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0),
                    Children =
                    {
                        new TextBlock { Text = L.T("تمييز من لم يتقدم منذ"), VerticalAlignment = VerticalAlignment.Center },
                        _stall,
                        new TextBlock { Text = L.T("دقائق"), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                new TextBlock
                {
                    Text = L.T("يُميَّز أيضاً من تأخر بمهمتين أو أكثر عن أغلب القسم."), Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0),
                },
            },
        };

        // ---- progress of each PC
        var grid = new GridView();
        grid.Columns.Add(Column(L.T("الحاسوب / التلاميذ"), nameof(StudentItem.DisplayName), 150));
        grid.Columns.Add(Column(L.T("المنجز"), nameof(StudentItem.TodoShort), 55));
        grid.Columns.Add(Column(L.T("آخر تقدم"), nameof(StudentItem.TodoLastText), 100));
        grid.Columns.Add(Column(L.T("الحالة"), nameof(StudentItem.StateText), 72));
        grid.Columns.Add(Column(L.T("ملاحظة"), nameof(StudentItem.TodoHint), 190));
        _progress.View = grid;
        var rowStyle = new Style(typeof(ListViewItem));
        var behind = new DataTrigger { Binding = new Binding(nameof(StudentItem.TodoBehind)), Value = true };
        behind.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(0xF8, 0xD7, 0xDA))));
        behind.Setters.Add(new Setter(FontWeightProperty, FontWeights.SemiBold));
        var finished = new DataTrigger { Binding = new Binding(nameof(StudentItem.TodoFinished)), Value = true };
        finished.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(0xE3, 0xF4, 0xEA))));
        rowStyle.Triggers.Add(behind);
        rowStyle.Triggers.Add(finished);
        _progress.ItemContainerStyle = rowStyle;

        var progressPanel = new DockPanel { Margin = new Thickness(16, 0, 0, 0) };
        var progressTop = new StackPanel { Children = { new TextBlock { Text = L.T("تقدم التلاميذ"), FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) }, _state } };
        DockPanel.SetDock(progressTop, Dock.Top);
        progressPanel.Children.Add(progressTop);
        progressPanel.Children.Add(_progress);

        // ---- buttons
        var close = new Button { Content = L.T("إغلاق"), IsCancel = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();
        _send.Click += async (_, _) => await SendAsync();
        _update.Click += async (_, _) => await UpdateAsync();
        _stop.Click += async (_, _) =>
        {
            if (!Dialogs.Confirm(L.T("إغلاق قائمة المهام على حواسيب التلاميذ؟"))) return;
            await Run(() => _ctl.StopTodoAsync());
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _send, _update, _stop, close } };
        var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(_sendTo);
        _sendTo.VerticalAlignment = VerticalAlignment.Center;

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(370) });
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        var editorScroll = new ScrollViewer { Content = editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(progressPanel, 1);
        columns.Children.Add(editorScroll);
        columns.Children.Add(progressPanel);

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(columns);
        Content = root;

        // The list on the students' screens now: in the editor, to change it.
        if (_ctl.Todo is { } todo)
        {
            _title.Text = todo.Title;
            _tasks.Text = string.Join(Environment.NewLine, todo.Tasks.Select(t => t.Text));
        }
        _ctl.TodoChanged += Refresh;
        _refresh.Tick += (_, _) => RefreshTargets();
        Activated += (_, _) => RefreshTargets();
        Closed += (_, _) =>
        {
            _ctl.TodoChanged -= Refresh;
            _refresh.Stop();
        };
        Refresh();
        _refresh.Start();
        Loaded += (_, _) => (_ctl.Todo is null && _title.Text.Length == 0 ? _title : (Control)_tasks).Focus();
    }

    static GridViewColumn Column(string header, string path, double width) =>
        new() { Header = header, DisplayMemberBinding = new Binding(path), Width = width };

    void RefreshSaved(SavedTodo? select = null)
    {
        _saved.ItemsSource = null;
        _saved.ItemsSource = _ctl.Settings.SavedTodos;
        if (select is not null) _saved.SelectedItem = select;
    }

    void Refresh()
    {
        var todo = _ctl.Todo;
        _update.Visibility = _stop.Visibility = todo is null ? Visibility.Collapsed : Visibility.Visible;
        _send.Content = todo is null ? L.T("إرسال") : L.T("إرسال كقائمة جديدة");
        if (todo is null)
        {
            _progress.ItemsSource = null;
            _state.Text = L.T("لا توجد قائمة عند التلاميذ الآن. اختر قائمة أو اكتبها ثم «إرسال».");
        }
        else
        {
            var rows = todo.Targets.OrderBy(t => t, StudentSort.For(StudentSort.Name)).ToList();
            if (_progress.ItemsSource is not List<StudentItem> shown || !shown.SequenceEqual(rows)) _progress.ItemsSource = rows;
            int finished = rows.Count(r => r.TodoFinished), behind = rows.Count(r => r.TodoBehind), offline = rows.Count(r => !r.Online);
            // The title on its own line: a Latin word at its end would jump around the Arabic text after it.
            _state.Text = L.T("القائمة: ") + todo.Title + "\n" +
                          L.T("{0} مهام، أُرسلت الساعة {1}\n", todo.Tasks.Count, todo.StartedAt.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)) +
                          L.T("أنهى: {0}   •   متأخر: {1}   •   غير متصل: {2}   (من {3})", finished, behind, offline, rows.Count);
        }
        RefreshTargets();
    }

    void RefreshTargets() =>
        _sendTo.Text = (_ctl.Todo is null ? L.T("سيُرسل إلى: ") : L.T("«إرسال كقائمة جديدة» تُرسل إلى: ")) + _targetText();

    bool Read(out string title, out List<string> lines)
    {
        title = _title.Text.Trim();
        lines = TodoSession.Lines(_tasks.Text);
        if (lines.Count > 0) return true;
        Dialogs.Info(L.T("اكتب مهمة واحدة على الأقل (مهمة في كل سطر)."));
        _tasks.Focus();
        return false;
    }

    async Task SendAsync()
    {
        if (!Read(out var title, out var lines)) return;
        if (_ctl.Todo is not null && !Dialogs.Confirm(L.T("القائمة الحالية ستُغلق عند التلاميذ وتُرسل هذه بدلها (تبدأ علامات الإنجاز من جديد).\n\nللتعديل مع إبقاء العلامات استعمل «تحديث القائمة عند التلاميذ».\n\nهل تريد المتابعة؟")))
            return;
        var targets = _targets();
        await Run(() => _ctl.StartTodoAsync(title, lines, targets));
    }

    /// <summary>Same list, edited: the tasks kept stay ticked. PCs selected that do not have it yet get it too.</summary>
    async Task UpdateAsync()
    {
        if (!Read(out var title, out var lines)) return;
        var todo = _ctl.Todo;
        if (todo is null) return;
        var targets = _targets();
        // "All PCs" (nothing selected) only means the ones already given the list.
        bool selection = targets.Count < _ctl.Students.Count;
        var extra = selection ? targets.Where(t => !todo.Targets.Contains(t)).ToList() : new List<StudentItem>();
        if (extra.Count > 0 && !Dialogs.Confirm(L.T("ستُضاف القائمة أيضاً إلى {0} حاسوب محدد لم يستلمها بعد. هل تريد المتابعة؟", extra.Count))) return;
        await Run(() => _ctl.UpdateTodoAsync(title, lines, extra));
    }

    async Task Run(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        IsEnabled = false;
        try { await action(); }
        catch (Exception ex) { Dialogs.Warn(L.T("تعذر الإرسال: ") + ex.Message); }
        finally
        {
            _busy = false;
            IsEnabled = true;
            Refresh();
        }
    }

    void SaveCurrent()
    {
        var lines = TodoSession.Lines(_tasks.Text);
        if (lines.Count == 0)
        {
            Dialogs.Info(L.T("اكتب المهام أولاً (مهمة في كل سطر)، ثم احفظها."));
            _tasks.Focus();
            return;
        }
        var title = _title.Text.Trim();
        var selected = _saved.SelectedItem as SavedTodo;
        var name = Dialogs.Ask(this, L.T("حفظ القائمة"), L.T("اسم يظهر في القوائم المحفوظة:"), selected?.Name ?? (title.Length > 0 ? title : ""));
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name!.Trim();
        var existing = _ctl.Settings.SavedTodos.FirstOrDefault(t => t.Name == name);
        if (existing is null)
        {
            existing = new SavedTodo { Name = name };
            _ctl.Settings.SavedTodos.Add(existing);
        }
        existing.Title = title;
        existing.Tasks = lines;
        _ctl.Settings.Save();
        RefreshSaved(existing);
    }
}
