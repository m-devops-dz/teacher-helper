using System.Windows;
using System.Windows.Controls;

namespace TeacherHelper.Teacher;

static class Dialogs
{
    const string Caption = "مساعد الأستاذ";
    const MessageBoxOptions Rtl = MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign;

    public static void Info(string text) =>
        MessageBox.Show(text, Caption, MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, Rtl);

    public static void Warn(string text) =>
        MessageBox.Show(text, Caption, MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, Rtl);

    public static bool Confirm(string text) =>
        MessageBox.Show(text, Caption, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, Rtl)
            == MessageBoxResult.Yes;

    public static MessageBoxResult YesNoCancel(string text) =>
        MessageBox.Show(text, Caption, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel, Rtl);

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
}
