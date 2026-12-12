using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// The teacher hands out the quiz reports: the student picks their class, types the first letters of their name and
/// picks it; the report (PDF) is saved on the desktop and opens in the browser. The page stays for the next student
/// at this PC and closes when the teacher ends the hand-out. Not kept on top: the browser must come in front of it.
/// </summary>
sealed class ResultsWindow : Window
{
    static readonly Brush Accent = Frozen(Color.FromRgb(0x1E, 0x5A, 0xA8));
    static readonly Brush AccentLight = Frozen(Color.FromRgb(0xEA, 0xF1, 0xFB));
    static readonly Brush Ink = Frozen(Color.FromRgb(0x1F, 0x29, 0x37));
    static readonly Brush Muted = Frozen(Color.FromRgb(0x6B, 0x72, 0x80));
    static readonly Brush Line = Frozen(Color.FromRgb(0xD5, 0xDB, 0xE5));
    static readonly Brush Red = Frozen(Color.FromRgb(0xC0, 0x39, 0x2B));
    static readonly Brush Green = Frozen(Color.FromRgb(0x2E, 0x9E, 0x62));

    readonly ResultsStartPayload _request;
    readonly WrapPanel _classes = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBox _name = new()
    {
        FontSize = 22, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(6, 4, 6, 4), MaxLength = 60,
    };
    readonly Border _nameFrame;
    readonly TextBlock _hint = new() { FontSize = 15, Foreground = Muted, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    readonly ListBox _list;
    readonly Button _take;
    readonly TextBlock _status = new() { FontSize = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0), TextAlignment = TextAlignment.Center };
    string? _class;
    bool _filling, _waiting;
    string? _downloading, _downloadName;

    public ResultsWindow(ResultsStartPayload request)
    {
        _request = request;
        Title = L.T("النتائج");
        ResizeMode = ResizeMode.CanMinimize;
        ShowInTaskbar = true;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI, Tahoma");
        Foreground = Ink;
        Background = new LinearGradientBrush(Color.FromRgb(0xF0, 0xF4, 0xFA), Color.FromRgb(0xE1, 0xE8, 0xF2), 90);
        var area = SystemParameters.WorkArea;
        Width = Math.Min(720, area.Width - 20);
        Height = Math.Min(700, area.Height - 20);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _nameFrame = new Border
        {
            BorderBrush = Line, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), Padding = new Thickness(4),
            Background = Brushes.White, Child = _name,
        };
        _name.GotKeyboardFocus += (_, _) => _nameFrame.BorderBrush = Accent;
        _name.LostKeyboardFocus += (_, _) => _nameFrame.BorderBrush = Line;
        _name.TextChanged += (_, _) => Filter();
        _name.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _list!.IsVisible && _list.Items.Count > 0)
            {
                _list.SelectedIndex = Math.Max(0, _list.SelectedIndex);
                ((ListBoxItem?)_list.ItemContainerGenerator.ContainerFromIndex(_list.SelectedIndex))?.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                Take();
                e.Handled = true;
            }
        };

        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 7, 12, 7)));
        itemStyle.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
        _list = new ListBox
        {
            FontSize = 20, BorderBrush = Line, BorderThickness = new Thickness(2), Background = Brushes.White, Foreground = Ink,
            ItemContainerStyle = itemStyle, MaxHeight = 20 * 2.05 * 5, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.MouseLeftButtonUp += (_, _) => { if (_list.SelectedItem is string n) Pick(n); };
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter && _list.SelectedItem is string n) { Pick(n); Take(); } };

        _take = new Button
        {
            Content = new TextBlock { Text = L.T("استلام نتيجتي"), FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
            Background = Accent, BorderBrush = Accent, Padding = new Thickness(30, 9, 30, 10), Margin = new Thickness(0, 20, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand,
        };
        _take.Click += (_, _) => Take();

        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = L.T("نتيجة الاختبار"), FontSize = 28, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
        body.Children.Add(new TextBlock
        {
            Text = request.Title, FontSize = 19, Foreground = Accent, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 18),
        });
        body.Children.Add(new TextBlock { Text = L.T("1. اختر قسمك:"), FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(_classes);
        body.Children.Add(new TextBlock { Text = L.T("2. اكتب أول حروف اسمك أو لقبك، ثم اختر اسمك:"), FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 18, 0, 6) });
        body.Children.Add(_nameFrame);
        body.Children.Add(_hint);
        body.Children.Add(_list);
        body.Children.Add(_take);
        body.Children.Add(_status);

        foreach (var c in request.Classes)
        {
            var button = new ClassButton(c.Name);
            button.Click += (_, _) => SelectClass(c.Name);
            _classes.Children.Add(button.Element);
        }
        if (request.Classes.Count == 1) SelectClass(request.Classes[0].Name);

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border
            {
                MaxWidth = 620, Margin = new Thickness(16), Background = Brushes.White, CornerRadius = new CornerRadius(16),
                BorderBrush = Frozen(Color.FromRgb(0xE3, 0xE8, 0xF0)), BorderThickness = new Thickness(1), Padding = new Thickness(30, 24, 30, 24),
                Child = body,
            },
        };
        Loaded += (_, _) => _name.Focus();
    }

    public string RequestId => _request.Id;
    public bool AllowClose { get; set; }

    /// <summary>The student asks for the report of this name (a label of the class's list) in this class.</summary>
    public event Action<string, string>? Requested;

    ResultsClass? CurrentClass => _request.Classes.FirstOrDefault(c => c.Name == _class);

    void SelectClass(string name)
    {
        _class = name;
        foreach (var child in _classes.Children.OfType<Border>())
        {
            bool on = (child.Tag as string) == name;
            child.Background = on ? Accent : AccentLight;
            ((TextBlock)child.Child).Foreground = on ? Brushes.White : Accent;
        }
        _status.Text = "";
        Filter();
        _name.Focus();
    }

    string? Exact(string text) => CurrentClass?.Names.FirstOrDefault(n => QuizNames.Same(n, text));

    void Filter()
    {
        if (_filling) return;
        _list.Items.Clear();
        _list.Visibility = Visibility.Collapsed;
        _hint.Visibility = Visibility.Collapsed;
        var text = _name.Text.Trim();
        var cls = CurrentClass;
        if (text.Length == 0 || cls is null) return;
        if (Exact(text) is not null) return;
        var found = cls.Names.Where(n => QuizNames.Matches(n, text)).ToList();
        if (found.Count == 0)
        {
            // Spelled differently, or typed wrong in the quiz: the closest names.
            found = QuizNames.Close(cls.Names, text);
            _hint.Text = found.Count > 0 ? L.T("لا يوجد اسم بهذه الحروف بالضبط. هل تقصد:") : L.T("لا يوجد اسم بهذه الحروف في هذا القسم. تأكد من القسم ومن الكتابة.");
            _hint.Foreground = found.Count > 0 ? Muted : Red;
            _hint.Visibility = Visibility.Visible;
        }
        foreach (var n in found) _list.Items.Add(n);
        _list.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (found.Count == 1) _list.SelectedIndex = 0;
    }

    void Pick(string name)
    {
        _filling = true;
        _name.Text = name;
        _name.CaretIndex = name.Length;
        _filling = false;
        _list.Items.Clear();
        _list.Visibility = Visibility.Collapsed;
        _hint.Visibility = Visibility.Collapsed;
        _name.Focus();
    }

    void Take()
    {
        if (_waiting) return;
        if (_class is null)
        {
            Say(L.T("اختر قسمك أولاً."), Red);
            return;
        }
        var name = Exact(_name.Text.Trim());
        if (name is null && _list.IsVisible && _list.SelectedItem is string selected) name = selected;
        if (name is null)
        {
            Say(_list.IsVisible ? L.T("اضغط على اسمك في القائمة.") : L.T("اكتب اسمك ثم اختره من القائمة."), Red);
            _name.Focus();
            return;
        }
        Pick(name);
        _waiting = true;
        _take.IsEnabled = false;
        Say(L.T("جارٍ استلام النتيجة..."), Muted);
        Requested?.Invoke(_class, name);

        // No answer (Wi-Fi drop): the student may try again.
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        timeout.Tick += (_, _) =>
        {
            timeout.Stop();
            if (!_waiting || _downloading is not null) return; // a download has its own end
            Done();
            Say(L.T("لم يردّ الأستاذ. اضغط «استلام نتيجتي» مرة أخرى."), Red);
        };
        timeout.Start();
    }

    void Done()
    {
        _waiting = false;
        _take.IsEnabled = true;
    }

    /// <summary>The teacher's answer: the report is coming (downloaded to the desktop), or why there is none.</summary>
    public void OnFile(ResultsFilePayload file)
    {
        if (!_waiting) return;
        if (file.Error is not null || file.Offer is null)
        {
            Done();
            Say(file.Error ?? L.T("لا يوجد تقرير."), Red);
            return;
        }
        _downloading = file.Offer.Id;
        _downloadName = file.Name;
        Say(L.T("جارٍ تحميل النتيجة..."), Muted);
    }

    /// <summary>The report of <see cref="OnFile"/> is on the desktop: it opens.</summary>
    public void OnSaved(string offerId, string path)
    {
        if (offerId != _downloading) return;
        _downloading = null;
        Done();
        bool opened = ReportSaver.Open(path);
        Say(L.T("✓ {0}\nحُفظت النتيجة على سطح المكتب: {1}", _downloadName, Path.GetFileName(path)) +
            (opened ? "" : L.T("\n(افتح الملف من سطح المكتب)")) + L.T("\n\nالتلميذ التالي: اختر قسمك واكتب اسمك."), Green);
        _filling = true;
        _name.Text = "";
        _filling = false;
    }

    public void OnFailed(string offerId, string error)
    {
        if (offerId != _downloading) return;
        _downloading = null;
        Done();
        Say(L.T("لم يصل الملف: ") + error + L.T("\nاضغط «استلام نتيجتي» مرة أخرى."), Red);
    }

    public void OnProgress(string offerId, int percent)
    {
        if (offerId == _downloading) Say(L.T("جارٍ تحميل النتيجة... {0}%", percent), Muted);
    }

    void Say(string text, Brush color)
    {
        _status.Text = text;
        _status.Foreground = color;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            WindowState = WindowState.Minimized;
        }
        base.OnClosing(e);
    }

    static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>A big class button (a Border, so it looks the same on Windows 7 and 11).</summary>
    sealed class ClassButton
    {
        public ClassButton(string name)
        {
            Element = new Border
            {
                Tag = name, Background = AccentLight, CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 8, 16, 9),
                Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = name, FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Accent },
            };
            Element.MouseLeftButtonUp += (_, _) => Click?.Invoke(this, EventArgs.Empty);
        }

        public Border Element { get; }
        public event EventHandler? Click;
    }
}

/// <summary>Opens a report in a browser (Chrome, Edge, Firefox): no PDF program needed.</summary>
static class ReportSaver
{
    /// <summary>In the first browser found; else with whatever opens PDF files. False: nothing could open it.</summary>
    public static bool Open(string path)
    {
        var arg = "\"" + path + "\"";
        foreach (var browser in Browsers())
        {
            try
            {
                ShellLauncher.Open(browser, arg);
                return true;
            }
            catch (Exception ex)
            {
                Log.Info($"{browser} did not open the report ({ex.Message})");
            }
        }
        try
        {
            ShellLauncher.Open(path);
            return true;
        }
        catch (Exception ex)
        {
            Log.Info($"No program opened the report ({ex.Message}); showing it in Explorer");
            try
            {
                ShellLauncher.Open("explorer.exe", "/select," + arg);
            }
            catch (Exception ex2)
            {
                Log.Error("Explorer did not open either", ex2);
            }
            return false;
        }
    }

    static IEnumerable<string> Browsers()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var exe in new[] { "chrome.exe", "msedge.exe", "firefox.exe" })
        {
            foreach (var path in Candidates(exe))
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                if (seen.Add(path!)) yield return path!;
                break; // one copy of each browser
            }
        }
    }

    static IEnumerable<string?> Candidates(string exe)
    {
        const string appPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\";
        yield return AppPath(Registry.CurrentUser, appPaths + exe);
        yield return AppPath(Registry.LocalMachine, appPaths + exe);
        var folder = exe switch
        {
            "chrome.exe" => @"Google\Chrome\Application",
            "msedge.exe" => @"Microsoft\Edge\Application",
            _ => "Mozilla Firefox",
        };
        foreach (var root in new[]
                 {
                     Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                     Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                 })
        {
            if (!string.IsNullOrEmpty(root)) yield return Path.Combine(root, folder, exe);
        }
    }

    static string? AppPath(RegistryKey hive, string key)
    {
        try
        {
            // The 64-bit view too: a 32-bit agent would only see the WOW6432Node copy.
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(hive == Registry.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, view);
                using var k = root.OpenSubKey(key);
                if (k?.GetValue(null) is string value && value.Trim('"').Length > 0) return Environment.ExpandEnvironmentVariables(value.Trim('"'));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        return null;
    }
}
