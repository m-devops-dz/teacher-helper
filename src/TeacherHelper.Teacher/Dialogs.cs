using System.Windows;
using System.Windows.Controls;

namespace TeacherHelper.Teacher;

static class Dialogs
{
    const string Caption = "مساعد الأستاذ";
    const MessageBoxOptions Rtl = MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign;

    public static void Info(string text) => Show(text, MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK);

    public static void Warn(string text) => Show(text, MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK);

    public static bool Confirm(string text) =>
        Show(text, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    public static MessageBoxResult YesNoCancel(string text) =>
        Show(text, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);

    /// <summary>
    /// Owned by the active window: an ownerless message box hands the activation to another program when it closes,
    /// and the window the teacher was using then went behind everything (it looked as if it had gone to the tray).
    /// </summary>
    static MessageBoxResult Show(string text, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult byDefault)
    {
        var app = Application.Current;
        var owner = app is not null && app.Dispatcher.CheckAccess()
            ? app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
            : null;
        return owner is null
            ? MessageBox.Show(text, Caption, buttons, image, byDefault, Rtl)
            : MessageBox.Show(owner, text, Caption, buttons, image, byDefault, Rtl);
    }

    public static string? Ask(Window owner, string title, string label, string? initial)
    {
        var box = new TextBox { Text = initial ?? "", Margin = new Thickness(0, 8, 0, 12), FontSize = 15, Padding = new Thickness(4) };
        var ok = new Button { Content = "موافق", IsDefault = true, Width = 90 };
        var cancel = new Button { Content = "إلغاء", IsCancel = true, Width = 90, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 14 });
        panel.Children.Add(box);
        panel.Children.Add(buttons);

        var win = new Window
        {
            Title = title,
            Owner = owner,
            Content = panel,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FlowDirection = FlowDirection.RightToLeft,
            ShowInTaskbar = false,
        };
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return win.ShowDialog() == true ? box.Text : null;
    }

    /// <summary>Like <see cref="Ask"/>, but the text is masked (for a password).</summary>
    public static string? AskPassword(Window owner, string title, string label)
    {
        var box = new PasswordBox { Margin = new Thickness(0, 8, 0, 12), FontSize = 15, Padding = new Thickness(4) };
        var ok = new Button { Content = "موافق", IsDefault = true, Width = 90 };
        var cancel = new Button { Content = "إلغاء", IsCancel = true, Width = 90, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 14 });
        panel.Children.Add(box);
        panel.Children.Add(buttons);

        var win = new Window
        {
            Title = title,
            Owner = owner,
            Content = panel,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FlowDirection = FlowDirection.RightToLeft,
            ShowInTaskbar = false,
        };
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => box.Focus();
        return win.ShowDialog() == true ? box.Password : null;
    }
}
