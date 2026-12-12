using TeacherHelper.Shared;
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
    double? _multicast, _received, _down, _up, _ping, _together;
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

    /// <summary>Test 3: Mbit/s this PC got while the teacher sent to every PC at once over TCP.</summary>
    public double? TogetherMbps { get => _together; set { if (Set(ref _together, value)) Rate(); } }

    public string? Note { get => _note; set { if (Set(ref _note, value)) Rate(); } }

    /// <summary>2 good, 1 medium, 0 bad, -1 not tested.</summary>
    public int Level { get => _level; private set { if (Set(ref _level, value)) Raise(nameof(LevelText), nameof(LevelBrush)); } }

    public string LevelText => Level switch { 2 => L.T("جيد"), 1 => L.T("متوسط"), 0 => L.T("ضعيف"), _ => "" };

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
    /// of multicast (or per PC over TCP: test 3), watching one PC up to 2.5 Mbit/s of upload, files and the relay use download.
    /// </summary>
    void Rate()
    {
        var levels = new List<int>();
        if (MulticastMbps is { } m) levels.Add(m >= 3 ? 2 : m >= 1.5 ? 1 : 0);
        if (TogetherMbps is { } t) levels.Add(t >= 3 ? 2 : t >= 1.5 ? 1 : 0);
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
    readonly Button _stop = new() { Content = L.T("إيقاف"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    readonly TextBlock _suggestion = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _apply = new() { Content = L.T("تطبيق الإعدادات المقترحة"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(12, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center };
    readonly Border _suggestionBox = new()
    {
        Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF5, 0xFF)), BorderBrush = new SolidColorBrush(Color.FromRgb(0xB8, 0xD4, 0xF5)),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8, 10, 8),
        Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed,
    };
    AutoShareSettings? _suggested;
    CancellationTokenSource? _cts;

    NetworkTestWindow(Window owner, TeacherController ctl)
    {
        _ctl = ctl;
        _tester = new NetworkTester(ctl);
        Title = L.T("اختبار الشبكة");
        Owner = owner;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(980, area.Width - 40);
        Height = Math.Min(720, area.Height - 40);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = L.Flow;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI, Tahoma");
        FontSize = 13;

        BuildColumns();
        _grid.ItemsSource = _rows;

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(RunButton(L.T("اختبار 1: البث المتعدد (كل الحواسيب معاً)"), multicast: true, tcp: false, together: false));
        buttons.Children.Add(RunButton(L.T("اختبار 2: كل حاسوب على حدة"), multicast: false, tcp: true, together: false));
        buttons.Children.Add(RunButton(L.T("اختبار 3: الإرسال إلى الكل معاً (فردي)"), multicast: false, tcp: false, together: true));
        buttons.Children.Add(RunButton(L.T("كل الاختبارات"), multicast: true, tcp: true, together: true));
        _stop.Click += (_, _) => _cts?.Cancel();
        buttons.Children.Add(_stop);
        var copy = new Button { Content = L.T("نسخ النتائج"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0),
            ToolTip = L.T("نسخ الجدول (للصقه في Excel)") };
        copy.Click += (_, _) => CopyResults();
        buttons.Children.Add(copy);

        var top = new StackPanel
        {
            Children =
            {
                Hint(L.T("اختبار 1: يرسل حاسوبك بثاً متعدداً (Multicast) واحداً بأقصى سرعة لمدة ") + NetworkTester.Seconds + L.T(" ثوانٍ، ويقيس كل حاسوب ما يصله منه. هذا ما يستطيع عرض شاشتك على القسم استعماله (يحتاج حتى 1.5 ميغابت/ث). أقصى ما يقيسه: ") + NetworkTester.MulticastKbps / 1000 + L.T(" ميغابت/ث.")),
                Hint(L.T("اختبار 2: حاسوب بعد حاسوب: زمن الاستجابة، ثم التنزيل (من حاسوبك إليه) والرفع (منه إلى حاسوبك، تحتاجه مشاهدة شاشته: حتى 2.5 ميغابت/ث)، ") +
                     NetworkTester.Seconds + L.T(" ثوانٍ لكل اتجاه.")),
                Hint(L.T("اختبار 3: يرسل حاسوبك إلى كل الحواسيب في نفس الوقت، نسخة لكل حاسوب (كما في عرض الشاشة الفردي أو إرسال ملف للقسم)، ويقيس ما يصل إلى كل حاسوب والمجموع. هو الذي يحدد جودة عرض الشاشة حين يكون البث المتعدد معطّلاً.")),
                Hint(L.T("الاختبار يشغل الشبكة: أوقف عرض الشاشة ومشاهدة التلاميذ وإرسال الملفات قبل البدء لنتائج أدق.")),
                buttons,
                _progress,
            },
        };
        var legend = Hint(L.T("الترتيب: من أفضل اتصال إلى أضعفه، وأضعف قياس هو الذي يحدد التقييم (Mbps = ميغابت/ث). جيد: بث متعدد 3 فأكثر، تنزيل 10 فأكثر، رفع 5 فأكثر، استجابة 20 ms فأقل. ضعيف: بث متعدد أقل من 1.5، تنزيل أقل من 3، رفع أقل من 2.5، استجابة أكثر من 100 ms. انقر عنوان عمود للترتيب حسبه."));
        var suggestionRow = new DockPanel();
        DockPanel.SetDock(_apply, Dock.Right);
        suggestionRow.Children.Add(_apply);
        suggestionRow.Children.Add(_suggestion);
        _suggestionBox.Child = suggestionRow;
        _apply.Click += (_, _) => ApplySuggestion();
        var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(legend);
        bottom.Children.Add(_suggestionBox);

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
        _status.Text = _rows.Count == 0 ? L.T("لا يوجد حاسوب تلميذ متصل.") : L.T("{0} حاسوب متصل. اختر اختباراً.", _rows.Count);
        Closed += (_, _) =>
        {
            _cts?.Cancel();
            _tester.Dispose();
        };
    }

    public static void Open(Window owner, TeacherController ctl) => new NetworkTestWindow(owner, ctl).ShowDialog();

    static TextBlock Hint(string text) => new() { Text = text, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };

    Button RunButton(string text, bool multicast, bool tcp, bool together)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 4) };
        b.Click += async (_, _) => await RunAsync(multicast, tcp, together);
        _runButtons.Add(b);
        return b;
    }

    void BuildColumns()
    {
        _grid.Columns.Add(Column(L.T("الترتيب"), nameof(NetTestRow.Rank), "#", 50));
        _grid.Columns.Add(Column(L.T("الحاسوب"), nameof(NetTestRow.Name), null, 130, text: true));
        var ip = Column(L.T("عنوان IP"), nameof(NetTestRow.Ip), null, 110, text: true);
        ip.SortMemberPath = nameof(NetTestRow.IpKey);
        _grid.Columns.Add(ip);
        _grid.Columns.Add(Column(L.T("بث متعدد Mbps"), nameof(NetTestRow.MulticastMbps), "0.0", 105));
        _grid.Columns.Add(Column(L.T("وصل منه"), nameof(NetTestRow.ReceivedPercent), "0'%'", 60));
        _grid.Columns.Add(Column(L.T("معاً Mbps"), nameof(NetTestRow.TogetherMbps), "0.0", 80));
        _grid.Columns.Add(Column(L.T("تنزيل Mbps"), nameof(NetTestRow.DownMbps), "0.0", 90));
        _grid.Columns.Add(Column(L.T("رفع Mbps"), nameof(NetTestRow.UpMbps), "0.0", 85));
        _grid.Columns.Add(Column(L.T("استجابة ms"), nameof(NetTestRow.PingMs), "0.#", 85));

        var levelStyle = new Style(typeof(TextBlock));
        levelStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, new Binding(nameof(NetTestRow.LevelBrush))));
        levelStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Bold));
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = L.T("التقييم"), Binding = new Binding(nameof(NetTestRow.LevelText)), SortMemberPath = nameof(NetTestRow.Level),
            ElementStyle = levelStyle, Width = DataGridLength.SizeToHeader, MinWidth = 60,
        });
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("ملاحظة"), Binding = new Binding(nameof(NetTestRow.Note)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 120 });
    }

    /// <param name="text">Names and addresses: on the left outside Arabic (Right is mirrored in Arabic, where they were
    /// already on the left); numbers stay on the right.</param>
    static DataGridTextColumn Column(string header, string path, string? format, double width, bool text = false)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.FlowDirectionProperty, FlowDirection.LeftToRight));
        style.Setters.Add(new Setter(TextBlock.HorizontalAlignmentProperty, text && !L.Rtl ? HorizontalAlignment.Left : HorizontalAlignment.Right));
        style.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(6, 0, 6, 0)));
        return new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(path) { StringFormat = format, ConverterCulture = CultureInfo.InvariantCulture },
            // At least the Arabic layout's width; wider when the header is longer (French, Russian).
            Width = DataGridLength.SizeToHeader, MinWidth = width,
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

    async Task RunAsync(bool multicast, bool tcp, bool together)
    {
        RefreshRows();
        var rows = _rows.Where(r => r.Item.Online && r.Item.Session is not null).ToList();
        if (rows.Count == 0)
        {
            _status.Text = L.T("لا يوجد حاسوب تلميذ متصل.");
            return;
        }
        if ((_ctl.IsSharing || _ctl.IsWatching) &&
            !Dialogs.Confirm(L.T("عرض الشاشة أو مشاهدة تلميذ يعمل الآن: سيشغل جزءاً من الشبكة والنتائج ستكون أقل من الحقيقة.\n\nهل تريد المتابعة؟")))
            return;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetRunning(true);
        _progress.Maximum = (multicast ? 1 : 0) + (tcp ? rows.Count : 0) + (together ? 1 : 0);
        string? totalText = null;
        _progress.Value = 0;
        try
        {
            if (multicast)
            {
                foreach (var r in rows) r.MulticastMbps = r.ReceivedPercent = null;
                _status.Text = L.T("اختبار 1: بث متعدد إلى {0} حاسوب...", rows.Count);
                var results = await _tester.MulticastAsync(rows.Select(r => r.Item).ToList(), ct);
                foreach (var r in rows)
                {
                    results.TryGetValue(r.Item, out var res);
                    r.Note = res is null ? L.T("لم يُجب (حدّث برنامج التلميذ؟)") : res.Ok ? null : res.Error;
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
                    _status.Text = L.T("اختبار 2: {0} ({1}) — {2} من {3}...", r.Name, r.Ip, i, rows.Count);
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

            if (together)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var r in rows) r.TogetherMbps = null;
                _status.Text = L.T("اختبار 3: إرسال إلى {0} حاسوب في نفس الوقت...", rows.Count);
                var results = await _tester.TcpAllAsync(rows.Select(r => r.Item).ToList(), ct);
                foreach (var r in rows)
                {
                    var res = results[r.Item];
                    r.TogetherMbps = res.DownMbps ?? (res.Error is null ? null : 0);
                    r.PingMs ??= res.PingMs;
                    if (res.Error is not null) r.Note = res.Error;
                    else if (!multicast && !tcp) r.Note = null;
                }
                var got = rows.Where(r => r.TogetherMbps > 0).Select(r => r.TogetherMbps!.Value).ToList();
                if (got.Count > 0)
                    totalText = L.T("اختبار 3: المجموع {0:0.0} ميغابت/ث إلى {1} حاسوب معاً ", got.Sum(), got.Count) +
                                L.T("(لكل حاسوب من {0:0.0} إلى {1:0.0}، المتوسط {2:0.0}).", got.Min(), got.Max(), got.Average());
                _progress.Value++;
                Rank();
            }

            var weak = _rows.Count(r => r.Level == 0);
            _status.Text = (weak == 0 ? L.T("انتهى الاختبار. لا يوجد اتصال ضعيف.") : L.T("انتهى الاختبار. {0} حاسوب باتصال ضعيف (في أسفل القائمة).", weak))
                           + (totalText is null ? "" : "\n" + totalText);
            ShowSuggestion();
            _ctl.Activity = L.T("انتهى اختبار الشبكة");
        }
        catch (OperationCanceledException)
        {
            _status.Text = L.T("أُوقف الاختبار.");
        }
        catch (Exception ex)
        {
            TeacherHelper.Shared.Log.Error("Network test failed", ex);
            _status.Text = L.T("فشل الاختبار: ") + ex.Message;
        }
        finally
        {
            SetRunning(false);
        }
    }

    /// <summary>Share settings that suit the measured network (tests 1 and 3), and what applying them would change.</summary>
    void ShowSuggestion()
    {
        _suggested = AutoShareSettings.From(_rows);
        if (_suggested is null)
        {
            _suggestionBox.Visibility = Visibility.Collapsed;
            return;
        }
        var changes = _suggested.Differences(_ctl.Settings);
        _suggestion.Text = L.T("الإعدادات المقترحة لعرض الشاشة: ") + _suggested.Reason +
                           (changes is null ? L.T("\nإعداداتك الحالية مطابقة لها.") : L.T("\nسيتغير: ") + changes + ".");
        _apply.IsEnabled = changes is not null;
        _suggestionBox.Visibility = Visibility.Visible;
    }

    void ApplySuggestion()
    {
        if (_suggested is null) return;
        _suggested.ApplyTo(_ctl.Settings);
        _ctl.Activity = L.T("طُبّقت إعدادات عرض الشاشة المقترحة من اختبار الشبكة");
        ShowSuggestion();
        if (_ctl.IsSharing) _suggestion.Text += L.T("\nتُطبَّق عند العرض التالي.");
    }

    void SetRunning(bool running)
    {
        foreach (var b in _runButtons) b.IsEnabled = !running;
        _stop.IsEnabled = running;
        if (running) _apply.IsEnabled = false;
        _progress.Visibility = running ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>Best first: rating, then download, multicast, upload; PCs not tested yet at the end, by IP.</summary>
    void Rank()
    {
        var ordered = _rows
            .OrderByDescending(r => r.Level)
            .ThenByDescending(r => r.TogetherMbps ?? -1)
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
        var lines = new List<string> { L.T("الترتيب\tالحاسوب\tIP\tالبث المتعدد (Mbps)\tوصل %\tالكل معاً (Mbps)\tالتنزيل (Mbps)\tالرفع (Mbps)\tالاستجابة (ms)\tالتقييم\tملاحظة") };
        lines.AddRange(_rows.Select(r => string.Join("\t", r.Rank > 0 ? r.Rank.ToString(CultureInfo.InvariantCulture) : "", r.Name, r.Ip,
            N(r.MulticastMbps, "0.0"), N(r.ReceivedPercent, "0"), N(r.TogetherMbps, "0.0"), N(r.DownMbps, "0.0"), N(r.UpMbps, "0.0"), N(r.PingMs, "0.#"), r.LevelText, r.Note ?? "")));
        try
        {
            ClipboardText.Set(string.Join("\r\n", lines));
            _status.Text = L.T("نُسخت النتائج: الصقها في Excel.");
        }
        catch (Exception ex)
        {
            _status.Text = L.T("تعذر النسخ: ") + ex.Message;
        }
    }
}
