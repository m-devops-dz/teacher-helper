using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Allowed Wi-Fi networks for the student PCs. "Scan" asks every connected PC (and this PC, if it has Wi-Fi) which
/// networks it sees, so the teacher only ticks boxes. Saving sends the rules to the class at once.
/// </summary>
sealed class WifiDialog : Window
{
    sealed class Row
    {
        public string Ssid = "";
        public CheckBox Box = null!;
        public TextBlock Info = null!;
        public readonly HashSet<StudentItem> SeenBy = new();
        public readonly HashSet<StudentItem> ConnectedFrom = new();
        public int BestSignal;
    }

    readonly TeacherController _ctl;
    readonly TeacherSettings _s;
    readonly Dictionary<string, Row> _rows = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<StudentItem> _answered = new();
    readonly StackPanel _list = new();
    readonly TextBox _manual = new() { FlowDirection = FlowDirection.LeftToRight, Width = 220, Margin = new Thickness(0, 0, 8, 0) };
    readonly TextBox _warning = new() { TextWrapping = TextWrapping.Wrap, AcceptsReturn = false, Height = 50, Margin = new Thickness(0, 4, 0, 8) };
    readonly ComboBox _delay = new() { Width = 70, Margin = new Thickness(8, 0, 8, 0) };
    // Long texts wrap (in Russian and French they ran past the window)
    readonly CheckBox _blockAirplane = new() { Content = new TextBlock { Text = L.T("منع وضع الطائرة (Windows 8–11): زر وضع الطائرة لا يعمل ما دامت الشبكات محددة، وإن كان مفعّلاً يُلغى"), TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 8, 0, 0) };
    readonly CheckBox _hideIcon = new() { Content = new TextBlock { Text = L.T("إخفاء رمز الشبكة من شريط المهام (Windows 7–10؛ على Windows 11 يبقى الرمز، لكن الحاسوب يعود وحده إلى الشبكة المسموحة)"), TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 8, 0, 0) };
    readonly TextBlock _scanStatus = new() { Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
    bool _firstScan = true;

    WifiDialog(Window owner, TeacherController ctl)
    {
        _ctl = ctl;
        _s = ctl.Settings;
        Title = L.T("شبكات الواي فاي المسموحة");
        Owner = owner;
        Width = 560;
        Height = Math.Min(620, SystemParameters.WorkArea.Height - 40);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = L.Flow;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        foreach (var ssid in _s.AllowedSsids) AddRow(ssid, isChecked: true);
        foreach (var s in ctl.Students.Where(x => x.Online && !string.IsNullOrEmpty(x.Ssid)))
            Seen(s, new WifiNetwork { Ssid = s.Ssid!, Connected = true });

        var scan = new Button { Content = L.T("بحث عن الشبكات"), Padding = new Thickness(12, 3, 12, 3) };
        scan.Click += (_, _) => Scan();
        var add = new Button { Content = L.T("إضافة"), Padding = new Thickness(12, 3, 12, 3) };
        add.Click += (_, _) =>
        {
            var name = _manual.Text.Trim();
            if (name.Length == 0) return;
            if (_rows.TryGetValue(name, out var existing)) existing.Box.IsChecked = true;
            else AddRow(name, isChecked: true);
            _manual.Text = "";
        };

        _warning.Text = string.IsNullOrWhiteSpace(_s.WifiWarning) ? TeacherSettings.DefaultWifiWarning : _s.WifiWarning;
        L.FollowText(_warning);
        _delay.ItemsSource = TeacherSettings.WifiReturnChoices;
        _delay.SelectedItem = TeacherSettings.WifiReturnChoices.Contains(_s.WifiReturnSeconds) ? _s.WifiReturnSeconds : 3;
        _hideIcon.IsChecked = _s.HideNetworkIcon;
        _blockAirplane.IsChecked = _s.BlockAirplaneMode;

        var save = new Button { Content = L.T("حفظ وتطبيق"), IsDefault = true, MinWidth = 110, Padding = new Thickness(12, 5, 12, 5) };
        var cancel = new Button { Content = L.T("إلغاء"), IsCancel = true, Width = 100, Margin = new Thickness(8, 0, 0, 0) };
        save.Click += (_, _) => Save();

        var top = new StackPanel
        {
            Children =
            {
                Hint(L.T("حدد الشبكات التي يُسمح لحواسيب التلاميذ باستعمالها. إذا اتصل التلميذ بشبكة أخرى تظهر له رسالة صغيرة ويُعاد تلقائياً إلى إحدى هذه الشبكات (عدد محاولات محدود حتى لا يُرهَق كرت الواي فاي). لا شيء محدد = بدون مراقبة.")),
                Docked(scan, _scanStatus),
            },
        };
        var bottom = new StackPanel
        {
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8),
                    Children = { new TextBlock { Text = L.T("شبكة أخرى:"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, _manual, add } },
                new TextBlock { Text = L.T("الرسالة التي تظهر للتلميذ:") },
                _warning,
                new StackPanel { Orientation = Orientation.Horizontal, Children =
                {
                    new TextBlock { Text = L.T("إرجاعه إلى شبكة القسم بعد"), VerticalAlignment = VerticalAlignment.Center },
                    _delay,
                    new TextBlock { Text = L.T("ثوانٍ"), VerticalAlignment = VerticalAlignment.Center },
                } },
                _blockAirplane,
                _hideIcon,
                Hint(L.T("يحتاج كل حاسوب أن يكون قد اتصل بشبكة القسم مرة واحدة على الأقل (كلمة سر الشبكة محفوظة في ويندوز).")),
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0),
                    Children = { save, cancel } },
            },
        };
        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(new Border
        {
            BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8, 4, 8, 4) },
        });
        Content = root;

        _ctl.WifiNetworksReceived += OnNetworks;
        Closed += (_, _) => _ctl.WifiNetworksReceived -= OnNetworks;
        Loaded += (_, _) => Scan();
    }

    public static void Open(Window owner, TeacherController ctl) => new WifiDialog(owner, ctl).ShowDialog();

    /// <summary>A button, then a text that wraps beside it.</summary>
    static DockPanel Docked(Button button, TextBlock text)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6), LastChildFill = true };
        DockPanel.SetDock(button, Dock.Left);
        button.VerticalAlignment = VerticalAlignment.Top;
        row.Children.Add(button);
        row.Children.Add(text);
        return row;
    }

    static TextBlock Hint(string text) => new() { Text = text, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };

    void Scan()
    {
        _answered.Clear();
        int asked = _ctl.ScanWifi();
        _scanStatus.Text = asked == 0 ? L.T("لا يوجد حاسوب تلميذ متصل") : L.T("جارٍ البحث في {0} حاسوب...", asked);
        // This PC too (the teacher is usually wired, but a laptop may have Wi-Fi).
        Task.Run(() =>
        {
            var status = Wlan.Status();
            return status is null ? new List<WlanNetwork>() : Wlan.Networks(status.Interface);
        }).ContinueWith(t =>
        {
            foreach (var n in t.Result) Seen(null, new WifiNetwork { Ssid = n.Ssid, Signal = n.Signal, Connected = n.Connected });
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void OnNetworks(StudentItem item, List<WifiNetwork> networks)
    {
        foreach (var n in networks) Seen(item, n);
        _answered.Add(item);
        _scanStatus.Text = _rows.Count == 0
            ? L.T("أجاب {0} حاسوب — لم تُعثر على أي شبكة (حواسيب بدون واي فاي؟)", _answered.Count)
            : L.T("أجاب {0} حاسوب", _answered.Count);
    }

    void Seen(StudentItem? item, WifiNetwork n)
    {
        if (string.IsNullOrWhiteSpace(n.Ssid)) return;
        if (!_rows.TryGetValue(n.Ssid, out var row))
        {
            // The first time (nothing chosen yet), the network the students are on now is ticked for the teacher.
            row = AddRow(n.Ssid, isChecked: _firstScan && _s.AllowedSsids.Count == 0 && n.Connected && item is not null);
        }
        else if (_firstScan && _s.AllowedSsids.Count == 0 && n.Connected && item is not null)
        {
            row.Box.IsChecked = true;
        }
        if (item is not null)
        {
            row.SeenBy.Add(item);
            if (n.Connected) row.ConnectedFrom.Add(item);
        }
        row.BestSignal = Math.Max(row.BestSignal, n.Signal);
        UpdateInfo(row);
        Sort();
    }

    Row AddRow(string ssid, bool isChecked)
    {
        var row = new Row { Ssid = ssid };
        row.Box = new CheckBox { Content = ssid, IsChecked = isChecked, FontWeight = FontWeights.SemiBold, FlowDirection = FlowDirection.LeftToRight };
        row.Info = new TextBlock { Foreground = Brushes.Gray, FontSize = 12, Margin = new Thickness(22, 0, 0, 0) };
        _rows[ssid] = row;
        _list.Children.Add(new StackPanel { Margin = new Thickness(0, 4, 0, 4), Tag = row, Children = { row.Box, row.Info } });
        UpdateInfo(row);
        return row;
    }

    static void UpdateInfo(Row row)
    {
        var parts = new List<string>();
        if (row.SeenBy.Count > 0) parts.Add(L.T("يراها {0} حاسوب", row.SeenBy.Count));
        if (row.ConnectedFrom.Count > 0) parts.Add(L.T("متصل بها الآن: {0}", row.ConnectedFrom.Count));
        if (row.BestSignal > 0) parts.Add(L.T("قوة الإشارة حتى {0}%", row.BestSignal));
        row.Info.Text = parts.Count == 0 ? L.T("لم تُشاهَد في آخر بحث") : string.Join("  •  ", parts);
    }

    void Sort()
    {
        var ordered = _list.Children.Cast<FrameworkElement>()
            .OrderByDescending(e => ((Row)e.Tag).ConnectedFrom.Count)
            .ThenByDescending(e => ((Row)e.Tag).SeenBy.Count)
            .ThenByDescending(e => ((Row)e.Tag).BestSignal)
            .ToList();
        _list.Children.Clear();
        foreach (var e in ordered) _list.Children.Add(e);
    }

    void Save()
    {
        var allowed = _rows.Values.Where(r => r.Box.IsChecked == true).Select(r => r.Ssid).ToList();
        bool offAllowed = allowed.Count > 0 && _ctl.Students.Any(s => s.Online && !string.IsNullOrEmpty(s.Ssid) && !allowed.Contains(s.Ssid!, StringComparer.OrdinalIgnoreCase));
        if (offAllowed && !Dialogs.Confirm(L.T("بعض الحواسيب متصلة الآن بشبكة غير محددة، وستُنقل إلى شبكة محددة.\n\nهل تريد المتابعة؟")))
            return;
        _firstScan = false;
        _s.AllowedSsids = allowed;
        _s.WifiWarning = string.IsNullOrWhiteSpace(_warning.Text) ? TeacherSettings.DefaultWifiWarning : _warning.Text.Trim();
        _s.WifiReturnSeconds = _delay.SelectedItem as int? ?? 3;
        _s.HideNetworkIcon = _hideIcon.IsChecked == true;
        _s.BlockAirplaneMode = _blockAirplane.IsChecked == true;
        _s.Save();
        _ctl.ApplyRestrictions();
        _ctl.Activity = allowed.Count == 0 ? L.T("تم إلغاء مراقبة الواي فاي") : L.T("الشبكات المسموحة: ") + string.Join(L.T("، "), allowed);
        DialogResult = true;
    }
}
