using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>Choice made in <see cref="RunDialog"/>; the administrator name and password are used once, kept nowhere.</summary>
sealed class RunRequest
{
    public RunPayload Run { get; set; } = new();
    public string? AdminUser { get; set; }
    public string? AdminPassword { get; set; }
}

/// <summary>"Run" dialog: website, program, folder or command line, with the saved and the recently used ones.</summary>
sealed class RunDialog : Window
{
    sealed class KindInfo
    {
        public KindInfo(string kind, string label, string hint)
        {
            Kind = kind;
            Label = label;
            Hint = hint;
        }

        public string Kind { get; }
        public string Label { get; }
        public string Hint { get; }
    }

    static readonly KindInfo[] Kinds =
    {
        new(RunKind.Website, L.T("موقع ويب"), L.T("مثال: www.google.com أو عنوان موقع على خادم المدرسة 192.168.1.10/tp")),
        new(RunKind.Program, L.T("برنامج"), L.T("مسار البرنامج على حاسوب التلميذ، مثال: C:\\Program Files\\Scratch 3\\Scratch 3.exe أو اسم مثل winword / notepad / calc")),
        new(RunKind.Folder, L.T("مجلد"), L.T("مسار المجلد على حاسوب التلميذ، مثال: D:\\TP أو %USERPROFILE%\\Desktop")),
        new(RunKind.Command, L.T("أمر"), L.T("يُنفَّذ بـ cmd /c، بصلاحيات التلميذ ما لم تختر «بصلاحيات المسؤول». مثال: start winword \"%USERPROFILE%\\Desktop\\tp.docx\"")),
    };

    readonly TeacherSettings _settings;
    readonly List<RunPayload> _recent;
    readonly List<RadioButton> _kinds = new();
    readonly ListBox _saved = new() { Height = 130, Margin = new Thickness(0, 4, 0, 4), DisplayMemberPath = nameof(SavedRun.Label) };
    bool _filling;
    readonly ComboBox _target = new() { IsEditable = true, FontSize = 14, Margin = new Thickness(0, 4, 0, 4), FlowDirection = FlowDirection.LeftToRight };
    readonly TextBox _args = new() { FontSize = 14, Margin = new Thickness(0, 4, 0, 4), FlowDirection = FlowDirection.LeftToRight };
    readonly StackPanel _argsPanel = new();
    readonly TextBlock _hint = new() { Foreground = System.Windows.Media.Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    readonly CheckBox _admin = new() { Content = L.T("بصلاحيات المسؤول (تثبيت برنامج أو حذفه بصمت...)"), Margin = new Thickness(0, 0, 0, 6) };
    readonly StackPanel _adminPanel = new() { Margin = new Thickness(20, 0, 0, 8) };
    readonly TextBox _adminUser = new() { Width = 170, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(6, 0, 14, 0) };
    readonly PasswordBox _adminPassword = new() { Width = 170, FlowDirection = FlowDirection.LeftToRight, Margin = new Thickness(6, 0, 0, 0) };

    /// <summary>Typed once per session, in memory only (like the Deep Freeze password).</summary>
    static string? s_adminUser, s_adminPassword;
    readonly Button _browse = new() { Content = L.T("استعراض..."), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 4, 8, 4) };

    RunDialog(Window owner, TeacherSettings settings, string targets)
    {
        _settings = settings;
        _recent = settings.RecentRuns;
        Title = L.T("تشغيل على حواسيب التلاميذ");
        Owner = owner;
        Width = 600;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = L.Flow;
        ShowInTaskbar = false;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        FontSize = 13;

        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 10) };
        foreach (var k in Kinds)
        {
            var rb = new RadioButton { Content = k.Label, Tag = k.Kind, GroupName = "kind", Margin = new Thickness(0, 0, 18, 0), FontSize = 14 };
            rb.Checked += (_, _) => KindChanged();
            _kinds.Add(rb);
            kinds.Children.Add(rb);
        }

        var targetRow = new DockPanel();
        DockPanel.SetDock(_browse, Dock.Right);
        targetRow.Children.Add(_browse);
        targetRow.Children.Add(_target);
        _browse.Click += (_, _) => Browse();

        _argsPanel.Children.Add(new TextBlock { Text = L.T("وسائط البرنامج (اختياري):") });
        _argsPanel.Children.Add(_args);

        var run = new Button { Content = L.T("تشغيل"), IsDefault = true, Width = 100, Padding = new Thickness(0, 5, 0, 5) };
        var cancel = new Button { Content = L.T("إلغاء"), IsCancel = true, Width = 100, Margin = new Thickness(8, 0, 0, 0) };
        run.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_target.Text)) { _target.Focus(); return; }
            DialogResult = true;
        };

        // Saved commands: a click fills the fields, a double click runs it at once.
        var save = new Button { Content = L.T("حفظ الأمر الحالي في القائمة..."), Padding = new Thickness(10, 2, 10, 2) };
        var delete = new Button { Content = L.T("حذف من القائمة"), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) };
        var up = new Button { Content = "▲", Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(8, 0, 0, 0), ToolTip = L.T("إلى الأعلى") };
        save.Click += (_, _) => SaveCurrent();
        delete.Click += (_, _) =>
        {
            if (_saved.SelectedItem is not SavedRun r) return;
            _settings.SavedRuns.Remove(r);
            _settings.Save();
            RefreshSaved();
        };
        up.Click += (_, _) =>
        {
            if (_saved.SelectedItem is not SavedRun r) return;
            int i = _settings.SavedRuns.IndexOf(r);
            if (i <= 0) return;
            _settings.SavedRuns.RemoveAt(i);
            _settings.SavedRuns.Insert(i - 1, r);
            _settings.Save();
            RefreshSaved(r);
        };
        _saved.SelectionChanged += (_, _) =>
        {
            if (_saved.SelectedItem is SavedRun r) Fill(r.Kind, r.Target, r.Arguments, r.Admin);
        };
        _saved.MouseDoubleClick += (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not SavedRun r) return;
            Fill(r.Kind, r.Target, r.Arguments, r.Admin);
            DialogResult = true;
        };
        RefreshSaved();

        // Administrator rights: nothing to type for administrator accounts and PCs holding the teacher key.
        _adminPanel.Children.Add(new TextBlock
        {
            Foreground = System.Windows.Media.Brushes.Gray,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
            Text = L.T("يُنفَّذ مباشرة على الحواسيب ذات حساب مسؤول، وعبر مفتاح الأستاذ على الحواسيب ذات الحساب المحدود (عمود «الحساب» في قائمة التفاصيل). للحواسيب المحدودة التي لا تملك المفتاح فقط (اختياري): اسم وكلمة سر حساب مسؤول على حاسوب التلميذ. ويندوز يعطي الصلاحيات الكاملة بهذه الطريقة للحساب المدمج Administrator فقط (أو عند تعطيل UAC). لا تُحفظ كلمة السر."),
        });
        _adminPanel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TextBlock { Text = L.T("الحساب:"), VerticalAlignment = VerticalAlignment.Center }, _adminUser,
                new TextBlock { Text = L.T("كلمة السر:"), VerticalAlignment = VerticalAlignment.Center }, _adminPassword,
            },
        });
        _adminUser.Text = s_adminUser ?? "";
        _adminPassword.Password = s_adminPassword ?? "";
        _admin.Checked += (_, _) => AdminChanged();
        _admin.Unchecked += (_, _) => AdminChanged();

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                new TextBlock { Text = L.T("سيُشغَّل على: ") + targets, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = L.T("الأوامر المحفوظة (نقرة: اختيار، نقرتان: تشغيل):"), Margin = new Thickness(0, 10, 0, 0) },
                _saved,
                new StackPanel { Orientation = Orientation.Horizontal, Children = { save, delete, up } },
                kinds,
                new TextBlock { Text = L.T("العنوان / المسار / الأمر:") },
                targetRow,
                _hint,
                _admin,
                _adminPanel,
                _argsPanel,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { run, cancel } },
            },
        };

        _kinds[0].IsChecked = true;
        if (_recent.Count > 0) (_kinds.FirstOrDefault(r => (string)r.Tag == _recent[0].Kind) ?? _kinds[0]).IsChecked = true;
        Loaded += (_, _) => _target.Focus();
    }

    string Kind => (string)_kinds.First(r => r.IsChecked == true).Tag;

    void KindChanged()
    {
        var kind = Kind;
        _hint.Text = Kinds.First(k => k.Kind == kind).Hint;
        _browse.Visibility = kind is RunKind.Program or RunKind.Folder ? Visibility.Visible : Visibility.Collapsed;
        _argsPanel.Visibility = kind == RunKind.Program ? Visibility.Visible : Visibility.Collapsed;
        _admin.Visibility = kind == RunKind.Command ? Visibility.Visible : Visibility.Collapsed;
        AdminChanged();
        _target.ItemsSource = _recent.Where(r => r.Kind == kind).Select(r => r.Target).Distinct().ToList();
        if (_filling) return;
        var last = _recent.FirstOrDefault(r => r.Kind == kind);
        _target.Text = last?.Target ?? "";
        _args.Text = last?.Arguments ?? "";
        _admin.IsChecked = last?.Admin == true;
    }

    bool Admin => Kind == RunKind.Command && _admin.IsChecked == true;

    void AdminChanged() => _adminPanel.Visibility = Admin ? Visibility.Visible : Visibility.Collapsed;

    void Fill(string kind, string target, string? arguments, bool admin)
    {
        _filling = true;
        (_kinds.FirstOrDefault(r => (string)r.Tag == kind) ?? _kinds[0]).IsChecked = true;
        _filling = false;
        _target.Text = target;
        _args.Text = arguments ?? "";
        _admin.IsChecked = admin;
    }

    void RefreshSaved(SavedRun? select = null)
    {
        _saved.ItemsSource = null;
        _saved.ItemsSource = _settings.SavedRuns;
        if (select is not null) _saved.SelectedItem = select;
    }

    void SaveCurrent()
    {
        var target = _target.Text.Trim();
        if (target.Length == 0)
        {
            Dialogs.Info(L.T("اكتب أولاً العنوان أو المسار أو الأمر، ثم احفظه."));
            _target.Focus();
            return;
        }
        var kind = Kind;
        var args = kind == RunKind.Program && _args.Text.Trim().Length > 0 ? _args.Text.Trim() : null;
        var existing = _settings.SavedRuns.FirstOrDefault(r => r.Kind == kind && r.Target == target && r.Arguments == args && r.Admin == Admin);
        var suggested = existing?.Name ?? (kind is RunKind.Program or RunKind.Folder ? System.IO.Path.GetFileNameWithoutExtension(target.TrimEnd('\\', '/')) : "");
        var name = Dialogs.Ask(this, L.T("حفظ الأمر"), L.T("اسم يظهر في القائمة (مثلاً: درس Word، موقع التمارين):"), suggested);
        if (string.IsNullOrWhiteSpace(name)) return;
        if (existing is null)
        {
            existing = new SavedRun { Kind = kind, Target = target, Arguments = args, Admin = Admin };
            _settings.SavedRuns.Add(existing);
        }
        existing.Name = name!.Trim();
        _settings.Save();
        RefreshSaved(existing);
    }

    /// <summary>Browses the teacher PC: fine when the students have the same path (same software image).</summary>
    void Browse()
    {
        if (Kind == RunKind.Program)
        {
            var dlg = new OpenFileDialog { Filter = L.T("برامج|*.exe;*.bat;*.cmd;*.lnk|كل الملفات|*.*") };
            if (dlg.ShowDialog(this) == true) _target.Text = dlg.FileName;
        }
        else
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog();
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) _target.Text = dlg.SelectedPath;
        }
    }

    public static RunRequest? Ask(Window owner, TeacherSettings settings, string targets)
    {
        var dlg = new RunDialog(owner, settings, targets);
        if (dlg.ShowDialog() != true) return null;
        var user = dlg._adminUser.Text.Trim();
        if (dlg.Admin)
        {
            s_adminUser = user.Length > 0 ? user : null;
            s_adminPassword = user.Length > 0 ? dlg._adminPassword.Password : null;
        }
        return new RunRequest
        {
            Run = new RunPayload
            {
                Kind = dlg.Kind,
                Target = dlg._target.Text.Trim(),
                Arguments = dlg.Kind == RunKind.Program && dlg._args.Text.Trim().Length > 0 ? dlg._args.Text.Trim() : null,
                Admin = dlg.Admin,
            },
            AdminUser = dlg.Admin && user.Length > 0 ? user : null,
            AdminPassword = dlg.Admin && user.Length > 0 ? dlg._adminPassword.Password : null,
        };
    }
}

/// <summary>Choice made in <see cref="SendFilesDialog"/>.</summary>
sealed class FileSendRequest
{
    public List<string> Paths { get; } = new();
    public string Destination { get; set; } = FileDestination.Desktop;
    public bool Overwrite { get; set; }
    public bool CloseUsers { get; set; }
}

/// <summary>Picks the files and where they go on the student PCs.</summary>
sealed class SendFilesDialog : Window
{
    readonly ListBox _files = new() { Height = 150, Margin = new Thickness(0, 4, 0, 4), FlowDirection = FlowDirection.LeftToRight };
    readonly TextBlock _total = new() { Foreground = System.Windows.Media.Brushes.Gray };
    readonly RadioButton _desktop = new() { Content = L.T("سطح المكتب"), GroupName = "dest", Margin = new Thickness(0, 4, 0, 4) };
    readonly RadioButton _folder = new() { Content = L.T("المجلد:"), GroupName = "dest", VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _folderPath = new() { Margin = new Thickness(8, 4, 0, 4), FlowDirection = FlowDirection.LeftToRight };
    readonly CheckBox _overwrite = new() { Content = L.T("استبدال الملفات الموجودة بنفس الاسم (وإلا تُحفظ باسم «ملف (2)»)"), Margin = new Thickness(0, 8, 0, 0) };
    readonly CheckBox _closeUsers = new()
    {
        Content = L.T("إغلاق البرنامج الذي يستعمل الملف القديم (Excel مثلاً) دون حفظ، ليُستبدل"),
        Margin = new Thickness(20, 6, 0, 0),
        ToolTip = L.T("بدونه: الملف المفتوح في برنامج عند التلميذ لا يُستبدل ويظهر «مفتوح في EXCEL.EXE»"),
    };

    SendFilesDialog(Window owner, TeacherSettings settings, string targets, IEnumerable<string> initial)
    {
        Title = L.T("إرسال ملفات إلى التلاميذ");
        Owner = owner;
        Width = 600;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = L.Flow;
        ShowInTaskbar = false;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        FontSize = 13;
        AllowDrop = true;
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] dropped) Add(dropped);
        };

        var add = new Button { Content = L.T("إضافة ملفات..."), Padding = new Thickness(10, 3, 10, 3) };
        var remove = new Button { Content = L.T("إزالة"), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0) };
        add.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Multiselect = true, Filter = L.T("كل الملفات|*.*") };
            if (dlg.ShowDialog(this) == true) Add(dlg.FileNames);
        };
        remove.Click += (_, _) =>
        {
            foreach (var f in _files.SelectedItems.Cast<string>().ToList()) _files.Items.Remove(f);
            UpdateTotal();
        };

        _folderPath.Text = settings.FileDestination == FileDestination.Desktop ? @"D:\TP" : settings.FileDestination;
        (settings.FileDestination == FileDestination.Desktop ? _desktop : _folder).IsChecked = true;
        _folderPath.GotFocus += (_, _) => _folder.IsChecked = true;
        _overwrite.IsChecked = settings.FileOverwrite;
        _closeUsers.IsChecked = settings.FileCloseUsers;
        _closeUsers.IsEnabled = settings.FileOverwrite;
        _overwrite.Checked += (_, _) => _closeUsers.IsEnabled = true;
        _overwrite.Unchecked += (_, _) => _closeUsers.IsEnabled = false;
        var folderRow = new DockPanel();
        DockPanel.SetDock(_folder, Dock.Left);
        folderRow.Children.Add(_folder);
        folderRow.Children.Add(_folderPath);

        var send = new Button { Content = L.T("إرسال"), IsDefault = true, Width = 100, Padding = new Thickness(0, 5, 0, 5) };
        var cancel = new Button { Content = L.T("إلغاء"), IsCancel = true, Width = 100, Margin = new Thickness(8, 0, 0, 0) };
        send.Click += (_, _) =>
        {
            if (_files.Items.Count == 0) return;
            if (_folder.IsChecked == true && !System.IO.Path.IsPathRooted(Environment.ExpandEnvironmentVariables(_folderPath.Text.Trim())))
            {
                Dialogs.Warn(L.T("اكتب مساراً كاملاً للمجلد، مثل D:\\TP"));
                return;
            }
            DialogResult = true;
        };

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                new TextBlock { Text = L.T("إلى: ") + targets, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) },
                new TextBlock { Text = L.T("الملفات (يمكنك سحبها وإفلاتها هنا):") },
                _files,
                new DockPanel { Children = { Docked(new StackPanel { Orientation = Orientation.Horizontal, Children = { add, remove } }, Dock.Right), _total } },
                new TextBlock { Text = L.T("مكان الحفظ عند التلميذ:"), Margin = new Thickness(0, 12, 0, 0) },
                _desktop,
                folderRow,
                new TextBlock
                {
                    Text = L.T("يُنشأ المجلد إن لم يكن موجوداً. الحواسيب غير المتصلة تستلم الملفات عند اتصالها، والإرسال المنقطع يُستأنف تلقائياً."),
                    Foreground = System.Windows.Media.Brushes.Gray, TextWrapping = TextWrapping.Wrap, FontSize = 12,
                },
                _overwrite,
                _closeUsers,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { send, cancel } },
            },
        };
        Add(initial);
    }

    static UIElement Docked(UIElement e, Dock dock)
    {
        DockPanel.SetDock(e, dock);
        return e;
    }

    void Add(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (File.Exists(p) && !_files.Items.Contains(p)) _files.Items.Add(p);
            else if (Directory.Exists(p)) Dialogs.Warn(L.T("«{0}» مجلد: اضغطه أولاً في ملف ZIP ثم أرسل الملف.", System.IO.Path.GetFileName(p)));
        }
        UpdateTotal();
    }

    void UpdateTotal()
    {
        long size = _files.Items.Cast<string>().Sum(f => new FileInfo(f).Length);
        _total.Text = L.T("{0} ملف — {1:0.##} م.ب", _files.Items.Count, size / 1048576.0);
    }

    public static FileSendRequest? Ask(Window owner, TeacherSettings settings, string targets, IEnumerable<string>? initial = null)
    {
        var dlg = new SendFilesDialog(owner, settings, targets, initial ?? Enumerable.Empty<string>());
        if (dlg.ShowDialog() != true) return null;
        var request = new FileSendRequest
        {
            Destination = dlg._desktop.IsChecked == true ? FileDestination.Desktop : dlg._folderPath.Text.Trim(),
            Overwrite = dlg._overwrite.IsChecked == true,
        };
        request.CloseUsers = request.Overwrite && dlg._closeUsers.IsChecked == true;
        request.Paths.AddRange(dlg._files.Items.Cast<string>());
        settings.FileDestination = request.Destination;
        settings.FileOverwrite = request.Overwrite;
        settings.FileCloseUsers = dlg._closeUsers.IsChecked == true;
        settings.Save();
        return request;
    }
}
