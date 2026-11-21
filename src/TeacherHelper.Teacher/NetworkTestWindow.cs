using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace TeacherHelper.Teacher;

/// <summary>One line of the network test: a student PC and what was measured.</summary>
sealed class NetTestRow : ObservableObject
{
    int _rank, _level = -1;
    double? _multicast, _received, _down, _up, _ping;
    string? _note;

    public NetTestRow(StudentItem item) => Item = item;

    public StudentItem Item { get; }
    public string Name => Item.DisplayName;
    public string Ip => Item.Ip ?? "";

    /// <summary>Sorts 192.168.1.9 before 192.168.1.10.</summary>
    public long IpKey => System.Net.IPAddress.TryParse(Ip, out var a) && a.GetAddressBytes() is { Length: 4 } b
        ? ((long)b[0] << 24) | ((long)b[1] << 16) | ((long)b[2] << 8) | b[3] : long.MaxValue;

    public int Rank { get => _rank; set => Set(ref _rank, value); }

    /// <summary>Test 1: Mbit/s of the multicast stream that reached the PC, and its share of what was sent.</summary>
    public double? MulticastMbps { get => _multicast; set { if (Set(ref _multicast, value)) Rate(); } }
    public double? ReceivedPercent { get => _received; set => Set(ref _received, value); }

    /// <summary>Test 2.</summary>
    public double? DownMbps { get => _down; set { if (Set(ref _down, value)) Rate(); } }
    public double? UpMbps { get => _up; set { if (Set(ref _up, value)) Rate(); } }
    public double? PingMs { get => _ping; set { if (Set(ref _ping, value)) Rate(); } }

    public string? Note { get => _note; set { if (Set(ref _note, value)) Rate(); } }

    /// <summary>2 good, 1 medium, 0 bad, -1 not tested.</summary>
    public int Level { get => _level; private set { if (Set(ref _level, value)) Raise(nameof(LevelText), nameof(LevelBrush)); } }

    public string LevelText => Level switch { 2 => "جيد", 1 => "متوسط", 0 => "ضعيف", _ => "" };

    public Brush LevelBrush => Level switch { 2 => Good, 1 => Medium, _ => Bad };

    static readonly Brush Good = Frozen(0x2E, 0x9E, 0x5B), Medium = Frozen(0xE6, 0x8A, 0x00), Bad = Frozen(0xD9, 0x34, 0x34);

    static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// The weakest measure decides. Thresholds from what the program needs: the class-wide share uses up to 1.5 Mbit/s
    /// of multicast, watching one PC up to 2.5 Mbit/s of upload, files and the relay use download.
    /// </summary>
    void Rate()
    {
        var levels = new List<int>();
        if (MulticastMbps is { } m) levels.Add(m >= 3 ? 2 : m >= 1.5 ? 1 : 0);
        if (DownMbps is { } d) levels.Add(d >= 10 ? 2 : d >= 3 ? 1 : 0);
        if (UpMbps is { } u) levels.Add(u >= 5 ? 2 : u >= 2.5 ? 1 : 0);
        if (PingMs is { } p) levels.Add(p <= 20 ? 2 : p <= 100 ? 1 : 0);
        if (Note is not null) levels.Add(0);
        Level = levels.Count == 0 ? -1 : levels.Min();
    }
}

/// <summary>
/// "Network test" page: test 1 (multicast, the whole class at once), test 2 (each PC alone over TCP), and the PCs
/// ranked from the best connection to the worst.
/// </summary>
sealed class NetworkTestWindow : Window
{
    readonly TeacherController _ctl;
    readonly NetworkTester _tester;
    readonly ObservableCollection<NetTestRow> _rows = new();
    readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = Brushes.Gainsboro,
        SelectionMode = DataGridSelectionMode.Extended, RowHeight = 26, Background = Brushes.White,
    };
    readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
    readonly ProgressBar _progress = new() { Height = 6, Margin = new Thickness(0, 8, 0, 8), Visibility = Visibility.Hidden };
    readonly List<Button> _runButtons = new();
    readonly Button _stop = new() { Content = "إيقاف", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    CancellationTokenSource? _cts;

    NetworkTestWindow(Window owner, TeacherController ctl)
    {
        _ctl = ctl;
        _tester = new NetworkTester(ctl);
        Title = "اختبار الشبكة";
        Owner = owner;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(980, area.Width - 40);
        Height = Math.Min(640, area.Height - 40);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI, Tahoma");
        FontSize = 13;

        BuildColumns();
        _grid.ItemsSource = _rows;

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(RunButton("اختبار 1: البث المتعدد (كل الحواسيب معاً)", multicast: true, tcp: false));
        buttons.Children.Add(RunButton("اختبار 2: كل حاسوب على حدة", multicast: false, tcp: true));
        buttons.Children.Add(RunButton("الاختباران", multicast: true, tcp: true));
        _stop.Click += (_, _) => _cts?.Cancel();
        buttons.Children.Add(_stop);
        var copy = new Button { Content = "نسخ النتائج", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "نسخ الجدول (للصقه في Excel)" };
        copy.Click += (_, _) => CopyResults();
        buttons.Children.Add(copy);

        var top = new StackPanel
        {
            Children =
            {
                Hint("اختبار 1: يرسل حاسوبك بثاً متعدداً (Multicast) واحداً بأقصى سرعة لمدة " + NetworkTester.Seconds + " ثوانٍ، ويقيس كل حاسوب ما يصله منه. " +
                     "هذا ما يستطيع عرض شاشتك على القسم استعماله (يحتاج حتى 1.5 ميغابت/ث). أقصى ما يقيسه: " + NetworkTester.MulticastKbps / 1000 + " ميغابت/ث."),
                Hint("اختبار 2: حاسوب بعد حاسوب: زمن الاستجابة، ثم التنزيل (من حاسوبك إليه) والرفع (منه إلى حاسوبك، تحتاجه مشاهدة شاشته: حتى 2.5 ميغابت/ث)، " +
                     NetworkTester.Seconds + " ثوانٍ لكل اتجاه."),
                Hint("الاختبار يشغل الشبكة: أوقف عرض الشاشة ومشاهدة التلاميذ وإرسال الملفات قبل البدء لنتائج أدق."),
                buttons,
                _progress,
            },
        };
        var legend = Hint("الترتيب: من أفضل اتصال إلى أضعفه، وأضعف قياس هو الذي يحدد التقييم (Mbps = ميغابت/ث). " +
                          "جيد: بث متعدد 3 فأكثر، تنزيل 10 فأكثر، رفع 5 فأكثر، استجابة 20 ms فأقل. " +
                          "ضعيف: بث متعدد أقل من 1.5، تنزيل أقل من 3، رفع أقل من 2.5، استجابة أكثر من 100 ms. انقر عنوان عمود للترتيب حسبه.");
        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(legend);

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        var statusBar = new Border { Padding = new Thickness(0, 0, 0, 8), Child = _status };
        DockPanel.SetDock(statusBar, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(statusBar);
        root.Children.Add(bottom);
        root.Children.Add(_grid);
        Content = root;

        RefreshRows();
        _status.Text = _rows.Count == 0 ? "لا يوجد حاسوب تلميذ متصل." : $"{_rows.Count} حاسوب متصل. اختر اختباراً.";
        Closed += (_, _) =>
        {
            _cts?.Cancel();
            _tester.Dispose();
        };
    }

    public static void Open(Window owner, TeacherController ctl) => new NetworkTestWindow(owner, ctl).ShowDialog();

    static TextBlock Hint(string text) => new() { Text = text, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };

    Button RunButton(string text, bool multicast, bool tcp)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
        b.Click += async (_, _) => await RunAsync(multicast, tcp);
        _runButtons.Add(b);
        return b;
    }

    void BuildColumns()
    {
        _grid.Columns.Add(Column("الترتيب", nameof(NetTestRow.Rank), "#", 50));
        _grid.Columns.Add(Column("الحاسوب", nameof(NetTestRow.Name), null, 130));
        var ip = Column("عنوان IP", nameof(NetTestRow.Ip), null, 110);
        ip.SortMemberPath = nameof(NetTestRow.IpKey);
        _grid.Columns.Add(ip);
        _grid.Columns.Add(Column("بث متعدد Mbps", nameof(NetTestRow.MulticastMbps), "0.0", 105));
        _grid.Columns.Add(Column("وصل منه", nameof(NetTestRow.ReceivedPercent), "0'%'", 60));
        _grid.Columns.Add(Column("تنزيل Mbps", nameof(NetTestRow.DownMbps), "0.0", 90));
        _grid.Columns.Add(Column("رفع Mbps", nameof(NetTestRow.UpMbps), "0.0", 85));
        _grid.Columns.Add(Column("استجابة ms", nameof(NetTestRow.PingMs), "0.#", 85));

        var levelStyle = new Style(typeof(TextBlock));
        levelStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, new Binding(nameof(NetTestRow.LevelBrush))));
        levelStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Bold));
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "التقييم", Binding = new Binding(nameof(NetTestRow.LevelText)), SortMemberPath = nameof(NetTestRow.Level),
            ElementStyle = levelStyle, Width = 60,
        });
        _grid.Columns.Add(new DataGridTextColumn { Header = "ملاحظة", Binding = new Binding(nameof(NetTestRow.Note)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 120 });
    }

    static DataGridTextColumn Column(string header, string path, string? format, double width)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.FlowDirectionProperty, FlowDirection.LeftToRight));
        style.Setters.Add(new Setter(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Right));
        style.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(6, 0, 6, 0)));
        return new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(path) { StringFormat = format, ConverterCulture = CultureInfo.InvariantCulture },
            Width = width,
            ElementStyle = style,
        };
    }

    /// <summary>The PCs online now; those already tested keep their results.</summary>
    void RefreshRows()
    {
        foreach (var s in _ctl.Students.Where(s => s.Online))
            if (_rows.All(r => r.Item != s)) _rows.Add(new NetTestRow(s));
        Rank();
    }

    async Task RunAsync(bool multicast, bool tcp)
    {
        RefreshRows();
        var rows = _rows.Where(r => r.Item.Online && r.Item.Session is not null).ToList();
        if (rows.Count == 0)
        {
            _status.Text = "لا يوجد حاسوب تلميذ متصل.";
            return;
        }
        if ((_ctl.IsSharing || _ctl.IsWatching) &&
            !Dialogs.Confirm("عرض الشاشة أو مشاهدة تلميذ يعمل الآن: سيشغل جزءاً من الشبكة والنتائج ستكون أقل من الحقيقة.\n\nهل تريد المتابعة؟"))
            return;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetRunning(true);
        _progress.Maximum = (multicast ? 1 : 0) + (tcp ? rows.Count : 0);
        _progress.Value = 0;
        try
        {
            if (multicast)
            {
                foreach (var r in rows) r.MulticastMbps = r.ReceivedPercent = null;
                _status.Text = $"اختبار 1: بث متعدد إلى {rows.Count} حاسوب...";
                var results = await _tester.MulticastAsync(rows.Select(r => r.Item).ToList(), ct);
                foreach (var r in rows)
                {
                    results.TryGetValue(r.Item, out var res);
                    r.Note = res is null ? "لم يُجب (حدّث برنامج التلميذ؟)" : res.Ok ? null : res.Error;
                    if (res is { Ok: true })
                    {
                        r.MulticastMbps = res.Bytes * 8.0 / Math.Max(res.Millis, NetworkTester.Seconds * 100) / 1000;
                        if (_tester.MulticastSent > 0) r.ReceivedPercent = Math.Min(100, 100.0 * res.Packets / _tester.MulticastSent);
                    }
                    else if (res is not null)
                    {
                        r.MulticastMbps = 0;
                        r.ReceivedPercent = 0;
                    }
                }
                _progress.Value++;
                Rank();
            }

            if (tcp)
            {
                int i = 0;
                foreach (var r in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    i++;
                    _status.Text = $"اختبار 2: {r.Name} ({r.Ip}) — {i} من {rows.Count}...";
                    _grid.ScrollIntoView(r);
                    r.DownMbps = r.UpMbps = r.PingMs = null;
                    var res = await _tester.TcpAsync(r.Item, ct);
                    r.PingMs = res.PingMs;
                    r.DownMbps = res.DownMbps;
                    r.UpMbps = res.UpMbps;
                    if (res.Error is not null) r.Note = res.Error;
                    else if (!multicast) r.Note = null;
                    _progress.Value++;
                    Rank();
                }
            }

            var weak = _rows.Count(r => r.Level == 0);
            _status.Text = weak == 0 ? "انتهى الاختبار. لا يوجد اتصال ضعيف." : $"انتهى الاختبار. {weak} حاسوب باتصال ضعيف (في أسفل القائمة).";
            _ctl.Activity = "انتهى اختبار الشبكة";
        }
        catch (OperationCanceledException)
        {
            _status.Text = "أُوقف الاختبار.";
        }
        catch (Exception ex)
        {
            TeacherHelper.Shared.Log.Error("Network test failed", ex);
            _status.Text = "فشل الاختبار: " + ex.Message;
        }
        finally
        {
            SetRunning(false);
        }
    }

    void SetRunning(bool running)
    {
        foreach (var b in _runButtons) b.IsEnabled = !running;
        _stop.IsEnabled = running;
        _progress.Visibility = running ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>Best first: rating, then download, multicast, upload; PCs not tested yet at the end, by IP.</summary>
    void Rank()
    {
        var ordered = _rows
            .OrderByDescending(r => r.Level)
            .ThenByDescending(r => r.DownMbps ?? -1)
            .ThenByDescending(r => r.MulticastMbps ?? -1)
            .ThenByDescending(r => r.UpMbps ?? -1)
            .ThenBy(r => r.IpKey)
            .ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i].Rank = ordered[i].Level < 0 ? 0 : i + 1;
            int at = _rows.IndexOf(ordered[i]);
            if (at != i) _rows.Move(at, i);
        }
    }

    void CopyResults()
    {
        static string N(double? v, string f) => v?.ToString(f, CultureInfo.InvariantCulture) ?? "";
        var lines = new List<string> { "الترتيب\tالحاسوب\tIP\tالبث المتعدد (Mbps)\tوصل %\tالتنزيل (Mbps)\tالرفع (Mbps)\tالاستجابة (ms)\tالتقييم\tملاحظة" };
        lines.AddRange(_rows.Select(r => string.Join("\t", r.Rank > 0 ? r.Rank.ToString(CultureInfo.InvariantCulture) : "", r.Name, r.Ip,
            N(r.MulticastMbps, "0.0"), N(r.ReceivedPercent, "0"), N(r.DownMbps, "0.0"), N(r.UpMbps, "0.0"), N(r.PingMs, "0.#"), r.LevelText, r.Note ?? "")));
        try
        {
            ClipboardText.Set(string.Join("\r\n", lines));
            _status.Text = "نُسخت النتائج: الصقها في Excel.";
        }
        catch (Exception ex)
        {
            _status.Text = "تعذر النسخ: " + ex.Message;
        }
    }
}
