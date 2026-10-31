using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TeacherHelper.Shared;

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
            if (e.PropertyName == nameof(TeacherController.IsSharing)) UpdateButtons();
        };
        UpdateHints();
        UpdateButtons();

        // Files dropped on the window: send them to the selected PCs (or the class).
        AllowDrop = true;
        Drop += async (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            var targets = Targets();
            var request = SendFilesDialog.Ask(this, _ctl.Settings, TargetDescription(), files);
            if (request is not null) await _ctl.SendFilesAsync(targets, request.Paths, request.Destination, request.Overwrite);
        };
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
        var error = await _ctl.StartShareAsync(targets);
        if (error is not null)
        {
            Dialogs.Warn(error);
            return;
        }

        _stateBeforeShare = WindowState;
        WindowState = WindowState.Minimized;
        _shareBar = new ShareBar(targets.Count(t => t.Online));
        _shareBar.StopRequested += async () => await StopShareAsync();
        _shareBar.OpenRequested += RestoreWindow;
        _shareBar.Show();
    }

    /// <summary>Back to the size the window had before sharing (normally maximized).</summary>
    void RestoreWindow()
    {
        WindowState = _stateBeforeShare;
        Activate();
    }

    WindowState _stateBeforeShare = WindowState.Maximized;

    async void StopShare_Click(object sender, RoutedEventArgs e) => await StopShareAsync();

    async Task StopShareAsync()
    {
        _shareBar?.Close();
        _shareBar = null;
        await _ctl.StopShareAsync();
        RestoreWindow();
    }

    async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var text = $"سيتم إغلاق كل البرامج المفتوحة (Word، المتصفحات، نوافذ المستكشف...) على {TargetDescription()} دون حفظ.\n\nهل تريد المتابعة؟";
        if (!Dialogs.Confirm(text)) return;
        await _ctl.CleanAsync(Targets());
    }

    async void Run_Click(object sender, RoutedEventArgs e)
    {
        var targets = Targets();
        var run = RunDialog.Ask(this, _ctl.Settings.RecentRuns, TargetDescription());
        if (run is not null) await _ctl.RunAsync(targets, run);
    }

    async void SendFiles_Click(object sender, RoutedEventArgs e)
    {
        var targets = Targets();
        var request = SendFilesDialog.Ask(this, _ctl.Settings, TargetDescription());
        if (request is null) return;
        try
        {
            await _ctl.SendFilesAsync(targets, request.Paths, request.Destination, request.Overwrite);
        }
        catch (Exception ex)
        {
            Dialogs.Warn("تعذر إرسال الملفات: " + ex.Message);
        }
    }

    void Power_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft, PlacementTarget = (UIElement)sender };
        menu.Items.Add(PowerItem("إيقاف التشغيل", PowerAction.Shutdown));
        menu.Items.Add(PowerItem("إعادة التشغيل", PowerAction.Restart));
        menu.Items.Add(PowerItem("تسجيل الخروج", PowerAction.Logoff));
        menu.IsOpen = true;
    }

    MenuItem PowerItem(string header, string action)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) => await PowerAsync(header, action);
        return item;
    }

    async void Shutdown_Click(object sender, RoutedEventArgs e) => await PowerAsync("إيقاف التشغيل", PowerAction.Shutdown);

    async void Restart_Click(object sender, RoutedEventArgs e) => await PowerAsync("إعادة التشغيل", PowerAction.Restart);

    async Task PowerAsync(string verb, string action)
    {
        var targets = Targets();
        if (!Dialogs.Confirm($"{verb}: {TargetDescription()} ({targets.Count(t => t.Online)} متصل).\nالعمل غير المحفوظ عند التلاميذ سيضيع.\n\nهل تريد المتابعة؟"))
            return;
        await _ctl.PowerAsync(targets, action);
    }

    QuizResultsWindow? _quizWindow;

    async void Quiz_Click(object sender, RoutedEventArgs e)
    {
        // A quiz is running: show its results instead of starting another one.
        if (_ctl.Quiz is { } running)
        {
            ShowQuizResults(running);
            return;
        }
        var targets = Targets();
        var editor = new QuizEditorWindow(this, TargetDescription());
        if (editor.ShowDialog() != true || editor.Result is null) return;
        await _ctl.StartQuizAsync(editor.Result, targets);
        if (_ctl.Quiz is { } session) ShowQuizResults(session);
    }

    void ShowQuizResults(QuizSession session)
    {
        if (_quizWindow is null || !_quizWindow.IsLoaded)
        {
            _quizWindow = new QuizResultsWindow(_ctl, session) { Owner = this };
            _quizWindow.Show();
        }
        _quizWindow.Activate();
    }

    void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (StudentList.SelectedItem is not StudentItem item) return;
        var name = Dialogs.Ask(this, "إعادة تسمية", $"اسم يظهر بدل «{item.PcName}» (مثلاً: طاولة 3):", item.Alias);
        if (name is not null) _ctl.Rename(item, name);
    }

    void Forget_Click(object sender, RoutedEventArgs e) => ForgetSelected();

    /// <summary>Removes the selected PCs that are not connected (a connected PC would come straight back).</summary>
    void ForgetSelected()
    {
        var offline = StudentList.SelectedItems.Cast<StudentItem>().Where(i => !i.Online).ToList();
        if (offline.Count == 0)
        {
            Dialogs.Info("حدد حاسوباً غير متصل لحذفه من القائمة.");
            return;
        }
        if (!Dialogs.Confirm($"حذف {offline.Count} حاسوب غير متصل من القائمة؟\n(يعود تلقائياً إذا اتصل مرة أخرى)")) return;
        foreach (var item in offline) _ctl.Forget(item);
    }

    void StudentList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) ForgetSelected();
    }

    void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    void OpenSettings()
    {
        var win = new SettingsWindow(_ctl) { Owner = this };
        win.ShowDialog();
    }

    void About_Click(object sender, RoutedEventArgs e)
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3);
        Dialogs.Info($"مساعد الأستاذ {v}\n\nبرنامج مجاني لإدارة قاعة الإعلاميات (ويندوز 7 إلى 11).\nعرض الشاشة يعتمد على FFmpeg: تُضغط الشاشة مرة واحدة وتُرسل لكل التلاميذ.");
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
        if (!anyLocked && !_ctl.IsSharing && _ctl.Quiz is null)
        {
            _ctl.Settings.Save();
            return;
        }

        e.Cancel = true;
        var answer = Dialogs.YesNoCancel("بعض الحواسيب مقفلة أو تعرض شاشتك أو فيها اختبار.\n\nنعم: فتح كل الحواسيب (وإنهاء الاختبار) ثم الخروج\nلا: الخروج دون فتحها (تُفتح تلقائياً بعد بضع دقائق)");
        if (answer == MessageBoxResult.Cancel) return;

        _shareBar?.Close();
        if (answer == MessageBoxResult.Yes && _ctl.Quiz is not null) await _ctl.StopQuizAsync();
        if (_ctl.IsSharing) await _ctl.StopShareAsync();
        if (answer == MessageBoxResult.Yes) await _ctl.UnlockAsync(_ctl.Students.ToList());
        await Task.Delay(500); // let the last messages leave
        _ctl.Settings.Save();
        _closingConfirmed = true;
        Close();
    }

    bool _closingConfirmed;
}
