using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TeacherHelper.Teacher;

public partial class MainWindow : Window
{
    readonly TeacherController _ctl;
    ShareBar? _shareBar;

    public MainWindow(TeacherController controller)
    {
        InitializeComponent();
        _ctl = controller;
        DataContext = _ctl;
        _ctl.Students.CollectionChanged += (_, _) => UpdateHints();
        _ctl.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TeacherController.IsSharing) or nameof(TeacherController.Busy)) UpdateButtons();
        };
        UpdateHints();
        UpdateButtons();
    }

    /// <summary>Like NetSupport: actions apply to the selected PCs, or to the whole class when nothing is selected.</summary>
    IReadOnlyList<StudentItem> Targets()
    {
        var selected = StudentList.SelectedItems.Cast<StudentItem>().ToList();
        return selected.Count > 0 ? selected : _ctl.Students.ToList();
    }

    string TargetDescription()
    {
        int n = StudentList.SelectedItems.Count;
        return n > 0 ? $"{n} حاسوب محدد" : "جميع الحواسيب";
    }

    void UpdateHints()
    {
        EmptyHint.Visibility = _ctl.Students.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelectionText();
    }

    void UpdateSelectionText() =>
        SelectionText.Text = $"الأوامر ستُطبَّق على: {TargetDescription()}";

    void UpdateButtons()
    {
        ShareButton.IsEnabled = !_ctl.IsSharing;
        StopShareButton.IsEnabled = _ctl.IsSharing;
        PairButton.IsEnabled = !_ctl.Busy;
    }

    // ---------------------------------------------------------------- actions

    async void Lock_Click(object sender, RoutedEventArgs e) => await _ctl.LockAsync(Targets());

    async void Unlock_Click(object sender, RoutedEventArgs e) => await _ctl.UnlockAsync(Targets());

    async void Share_Click(object sender, RoutedEventArgs e)
    {
        if (_ctl.IsSharing) return;
        var targets = Targets();
        if (!targets.Any(t => t.Online))
        {
            Dialogs.Warn("لا يوجد أي حاسوب متصل.");
            return;
        }
        if (!Sunshine.IsRunning() &&
            !Dialogs.Confirm("برنامج Sunshine لا يعمل على هذا الحاسوب، لذلك لن تظهر شاشتك عند التلاميذ.\nهل تريد المتابعة رغم ذلك؟"))
            return;

        var unpaired = targets.Count(t => t.Online && !t.Paired);
        if (unpaired > 0)
            _ctl.Activity = $"تنبيه: {unpaired} حاسوب غير مقترن — استعمل زر «إقران الحواسيب» إن لم تظهر الشاشة عندهم";

        WindowState = WindowState.Minimized;
        _shareBar = new ShareBar(targets.Count(t => t.Online));
        _shareBar.StopRequested += async () => await StopShareAsync();
        _shareBar.OpenRequested += () =>
        {
            WindowState = WindowState.Normal;
            Activate();
        };
        _shareBar.Show();
        await _ctl.StartShareAsync(targets);
    }

    async void StopShare_Click(object sender, RoutedEventArgs e) => await StopShareAsync();

    async Task StopShareAsync()
    {
        _shareBar?.Close();
        _shareBar = null;
        await _ctl.StopShareAsync();
        WindowState = WindowState.Normal;
        Activate();
    }

    async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var text = $"سيتم إغلاق كل البرامج المفتوحة (Word، المتصفحات، نوافذ المستكشف...) على {TargetDescription()} دون حفظ.\n\nهل تريد المتابعة؟";
        if (!Dialogs.Confirm(text)) return;
        await _ctl.CleanAsync(Targets());
    }

    async void Pair_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_ctl.Settings.SunshinePassword))
        {
            Dialogs.Warn("أدخل اسم المستخدم وكلمة سر Sunshine في الإعدادات أولاً.");
            OpenSettings();
            return;
        }
        if (!Sunshine.IsRunning())
        {
            Dialogs.Warn("برنامج Sunshine لا يعمل على هذا الحاسوب. شغّله ثم أعد المحاولة.");
            return;
        }

        // When nothing is selected, only pair the PCs that need it.
        var targets = StudentList.SelectedItems.Count > 0
            ? Targets()
            : _ctl.Students.Where(s => s.Online && !s.Paired).ToList();
        if (targets.Count == 0)
        {
            Dialogs.Info("كل الحواسيب المتصلة مقترنة. لإعادة إقران حاسوب، حدده ثم اضغط «إقران الحواسيب».");
            return;
        }
        await _ctl.PairAsync(targets);
    }

    void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (StudentList.SelectedItem is not StudentItem item) return;
        var name = Dialogs.Ask(this, "إعادة تسمية", $"اسم يظهر بدل «{item.PcName}» (مثلاً: طاولة 3):", item.Alias);
        if (name is not null) _ctl.Rename(item, name);
    }

    void Forget_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in StudentList.SelectedItems.Cast<StudentItem>().Where(i => !i.Online).ToList())
            _ctl.Forget(item);
    }

    void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    void OpenSettings()
    {
        var win = new SettingsWindow(_ctl) { Owner = this };
        win.ShowDialog();
    }

    void SunshineUi_Click(object sender, RoutedEventArgs e) => Sunshine.OpenWebUi(_ctl.Settings);

    void About_Click(object sender, RoutedEventArgs e)
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3);
        Dialogs.Info($"مساعد الأستاذ {v}\n\nبرنامج مجاني لإدارة قاعة الإعلاميات.\nعرض الشاشة يعتمد على Sunshine (عند الأستاذ) و Moonlight (عند التلاميذ).");
    }

    // ---------------------------------------------------------------- selection & zoom

    void SelectAll_Click(object sender, RoutedEventArgs e) => StudentList.SelectAll();

    void SelectNone_Click(object sender, RoutedEventArgs e) => StudentList.UnselectAll();

    void StudentList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionText();

    /// <summary>Clicking the empty area clears the selection (back to "whole class").</summary>
    void StudentList_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer || e.OriginalSource is WrapPanel) StudentList.UnselectAll();
    }

    void ZoomIn_Click(object sender, RoutedEventArgs e) => _ctl.TileWidth += 30;

    void ZoomOut_Click(object sender, RoutedEventArgs e) => _ctl.TileWidth -= 30;

    /// <summary>Pick the largest tile size that shows every PC without scrolling.</summary>
    void ZoomFit_Click(object sender, RoutedEventArgs e)
    {
        int n = Math.Max(1, _ctl.Students.Count);
        double w = StudentList.ActualWidth - 40, h = StudentList.ActualHeight - 10;
        for (double tile = 420; tile >= 140; tile -= 10)
        {
            double cellW = tile + 16, cellH = Math.Round(tile * 0.6) + 4 + 44 + 16;
            int perRow = Math.Max(1, (int)(w / cellW));
            int rows = (int)Math.Ceiling(n / (double)perRow);
            if (rows * cellH <= h)
            {
                _ctl.TileWidth = tile;
                return;
            }
        }
        _ctl.TileWidth = 140;
    }

    // ---------------------------------------------------------------- closing

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _closingConfirmed) return;

        bool anyLocked = _ctl.Students.Any(s => s.Online && (s.Locked || s.Viewing));
        if (!anyLocked && !_ctl.IsSharing)
        {
            _ctl.Settings.Save();
            return;
        }

        e.Cancel = true;
        var answer = Dialogs.YesNoCancel("بعض الحواسيب مقفلة أو تعرض شاشتك.\n\nنعم: فتح كل الحواسيب ثم الخروج\nلا: الخروج دون فتحها (تُفتح تلقائياً بعد بضع دقائق)");
        if (answer == MessageBoxResult.Cancel) return;

        _shareBar?.Close();
        if (_ctl.IsSharing) await _ctl.StopShareAsync();
        if (answer == MessageBoxResult.Yes) await _ctl.UnlockAsync(_ctl.Students.ToList());
        await Task.Delay(500); // let the last messages leave
        _ctl.Settings.Save();
        _closingConfirmed = true;
        Close();
    }

    bool _closingConfirmed;
}
