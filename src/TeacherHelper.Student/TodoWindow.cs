using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TeacherHelper.Shared;
using Path = System.Windows.Shapes.Path;

namespace TeacherHelper.Student;

/// <summary>
/// The teacher's to-do list: a small card on the left edge of the screen, above every program. The student ticks
/// what is done (the teacher sees the progress), drags it elsewhere by its title, or folds it to its title. Clicks
/// never take the keyboard from the program the student works in.
/// </summary>
sealed class TodoWindow : Window
{
    static readonly Brush Accent = Frozen(Color.FromRgb(0x1E, 0x5A, 0xA8));
    static readonly Brush Ink = Frozen(Color.FromRgb(0x1F, 0x29, 0x37));
    static readonly Brush Muted = Frozen(Color.FromRgb(0x8A, 0x93, 0xA0));
    static readonly Brush Line = Frozen(Color.FromRgb(0xC9, 0xD2, 0xDE));
    static readonly Brush Green = Frozen(Color.FromRgb(0x2E, 0x9E, 0x62));
    static readonly Brush GreenSoft = Frozen(Color.FromRgb(0xE6, 0xF5, 0xEC));
    static readonly Brush Track = Frozen(Color.FromRgb(0xE3, 0xE8, 0xF0));
    static readonly Geometry CheckMark = Geometry.Parse("M5,12.5 L10,17.5 L19,7");

    const double CardWidth = 300;

    /// <summary>Gap to the screen's left edge, and the least room left above the card.</summary>
    const double EdgeGap = 6, TopGap = 90;

    readonly DispatcherTimer _topmost = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly TextBlock _title = new() { Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _count = new() { Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
    readonly TextBlock _foldGlyph = new() { Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.Bold, Text = "–", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _bar = new() { Background = Green, HorizontalAlignment = HorizontalAlignment.Left, Height = 5 };
    readonly StackPanel _list = new() { Margin = new Thickness(8, 6, 8, 6) };
    readonly Border _congrats;
    readonly FrameworkElement _body;
    readonly HashSet<string> _done = new();
    List<TodoTask> _tasks = new();

    /// <summary>The student moved the card: it stays where it was put (inside the screen) when the list changes.</summary>
    bool _moved, _folded;

    public TodoWindow(TodoStartPayload list)
    {
        Title = L.T("قائمة المهام");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.Height;
        Width = CardWidth;
        FlowDirection = L.Flow;
        FontFamily = new FontFamily("Segoe UI, Tahoma");
        Foreground = Ink;
        Id = list.Id;

        // Title bar: drag to move, the button folds the card to this bar.
        var fold = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = Frozen(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            Child = _foldGlyph, Cursor = Cursors.Hand, ToolTip = L.T("طيّ القائمة / إظهارها"),
        };
        fold.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            SetFolded(!_folded);
        };
        var header = new DockPanel { Margin = new Thickness(10, 7, 8, 7) };
        DockPanel.SetDock(fold, Dock.Right);
        DockPanel.SetDock(_count, Dock.Right);
        header.Children.Add(fold);
        header.Children.Add(_count);
        header.Children.Add(new TextBlock { Text = "⋮⋮", Foreground = Frozen(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        header.Children.Add(_title);
        var headerBox = new Border { Background = Accent, CornerRadius = new CornerRadius(11, 11, 0, 0), Child = header, Cursor = Cursors.SizeAll, ToolTip = L.T("اسحب لتحريك القائمة") };
        headerBox.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                SetFolded(!_folded);
                return;
            }
            try { DragMove(); } catch (InvalidOperationException) { } // button already released
            _moved = true;
            KeepOnScreen();
        };

        _congrats = new Border
        {
            Background = GreenSoft, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(8, 0, 8, 8),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock { Text = L.T("أحسنت! أنجزت كل المهام"), Foreground = Green, FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
        };
        var body = new DockPanel();
        var track = new Border { Background = Track, Height = 5, Child = _bar };
        DockPanel.SetDock(track, Dock.Top);
        DockPanel.SetDock(_congrats, Dock.Bottom);
        body.Children.Add(track);
        body.Children.Add(_congrats);
        body.Children.Add(new ScrollViewer
        {
            Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height - 2 * TopGap - 60),
        });
        _body = body;

        var stack = new DockPanel();
        DockPanel.SetDock(headerBox, Dock.Top);
        stack.Children.Add(headerBox);
        stack.Children.Add(_body);
        Content = new Border
        {
            Background = Brushes.White, BorderBrush = Accent, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(12),
            Child = stack,
        };

        foreach (var id in list.Done) _done.Add(id);
        Update(list);

        SourceInitialized += (_, _) =>
        {
            // No Alt+Tab entry, and a click does not take the keyboard from the student's program.
            Native.AddExStyle(Handle, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            Native.MakeTopmost(Handle);
        };
        SizeChanged += (_, _) => Place();
        _topmost.Tick += (_, _) =>
        {
            if (IsVisible && Handle != IntPtr.Zero) Native.MakeTopmost(Handle);
        };
        Loaded += (_, _) => _topmost.Start();
    }

    public string Id { get; private set; }
    public bool AllowClose { get; set; }

    /// <summary>Ids of the tasks ticked, in list order.</summary>
    public List<string> Done => _tasks.Where(t => _done.Contains(t.Id)).Select(t => t.Id).ToList();

    /// <summary>The student ticked or unticked a task (argument: <see cref="Done"/>).</summary>
    public event Action<List<string>>? Changed;

    /// <summary>The teacher edited the list: the tasks still there keep their ticks.</summary>
    public void Update(TodoStartPayload list)
    {
        Id = list.Id;
        _tasks = list.Tasks ?? new List<TodoTask>();
        _done.IntersectWith(_tasks.Select(t => t.Id));
        _title.Text = string.IsNullOrWhiteSpace(list.Title) ? L.T("المهام المطلوبة") : list.Title;
        _title.ToolTip = _title.Text;
        _title.Text = L.Iso(_title.Text);
        Rebuild();
    }

    void Rebuild()
    {
        _list.Children.Clear();
        int n = 0;
        foreach (var task in _tasks) _list.Children.Add(Row(task, ++n));
        Refresh();
    }

    UIElement Row(TodoTask task, int number)
    {
        bool done = _done.Contains(task.Id);
        var mark = new Path { Data = CheckMark, Stroke = Brushes.White, StrokeThickness = 3, Stretch = Stretch.Uniform, Margin = new Thickness(4, 5, 4, 4), Visibility = done ? Visibility.Visible : Visibility.Hidden };
        var box = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2),
            BorderBrush = done ? Green : Line, Background = done ? Green : Brushes.White, Child = mark,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0),
        };
        var text = new TextBlock
        {
            Text = number + ". " + task.Text, FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 2, 0, 0),
            Foreground = done ? Muted : Ink, TextDecorations = done ? TextDecorations.Strikethrough : null,
            FlowDirection = L.FlowOf(task.Text), // the teacher's words keep their direction
        };
        var row = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 4, 0, 4) };
        DockPanel.SetDock(box, Dock.Left);
        row.Children.Add(box);
        row.Children.Add(text);
        row.MouseLeftButtonUp += (_, _) =>
        {
            if (!_done.Remove(task.Id)) _done.Add(task.Id);
            int i = _list.Children.IndexOf(row);
            _list.Children.RemoveAt(i);
            _list.Children.Insert(i, Row(task, number));
            Refresh();
            Changed?.Invoke(Done);
        };
        return row;
    }

    void Refresh()
    {
        int done = _tasks.Count(t => _done.Contains(t.Id)), total = _tasks.Count;
        _count.Text = done + L.T(" من ") + total;
        _bar.Width = total == 0 ? 0 : (CardWidth - 3) * done / total;
        _congrats.Visibility = total > 0 && done == total ? Visibility.Visible : Visibility.Collapsed;
    }

    void SetFolded(bool folded)
    {
        _folded = folded;
        _body.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        _foldGlyph.Text = folded ? "+" : "–";
    }

    /// <summary>Left edge, halfway down the screen, never too close to the top; where the student put it once moved.</summary>
    void Place()
    {
        if (_moved)
        {
            KeepOnScreen();
            return;
        }
        var area = SystemParameters.WorkArea;
        Left = area.Left + EdgeGap;
        Top = Math.Max(area.Top + TopGap, area.Top + (area.Height - ActualHeight) / 2);
        if (Top + ActualHeight > area.Bottom) Top = Math.Max(area.Top, area.Bottom - ActualHeight);
    }

    void KeepOnScreen()
    {
        var area = SystemParameters.WorkArea;
        Left = Math.Max(area.Left, Math.Min(Left, area.Right - ActualWidth));
        Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - Math.Min(ActualHeight, 60)));
    }

    IntPtr Handle => new WindowInteropHelper(this).Handle;

    static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose) e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _topmost.Stop();
        base.OnClosed(e);
    }
}
