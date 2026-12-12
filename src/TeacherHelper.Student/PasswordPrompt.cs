using TeacherHelper.Shared;
using System.Windows;
using System.Windows.Controls;

namespace TeacherHelper.Student;

/// <summary>Asks for the class password before the agent may be closed.</summary>
static class PasswordPrompt
{
    public static string? Ask(string title, string label)
    {
        var box = new PasswordBox { Margin = new Thickness(0, 8, 0, 12), FontSize = 16, FlowDirection = FlowDirection.LeftToRight };
        var ok = new Button { Content = L.T("موافق"), IsDefault = true, Width = 90, Margin = new Thickness(0, 0, 0, 0) };
        var cancel = new Button { Content = L.T("إلغاء"), IsCancel = true, Width = 90, Margin = new Thickness(8, 0, 0, 0) };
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
            Content = panel,
            SizeToContent = SizeToContent.Height,
            Width = 360,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FlowDirection = L.Flow,
            Topmost = true,
        };
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => box.Focus();
        return win.ShowDialog() == true ? box.Password : null;
    }
}
