using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TeacherHelper.Shared;

/// <summary>
/// Message boxes in the program's language. Windows' own box names its buttons in the language of Windows (an Arabic
/// Windows showed «موافق» under a French message), so outside Arabic the program draws its own small one. In Arabic
/// it keeps Windows' box, as before 1.3.72.
/// </summary>
public static class MsgBox
{
    public static MessageBoxResult Show(Window? owner, string text, string caption, MessageBoxButton buttons,
        MessageBoxImage image, MessageBoxResult byDefault)
    {
        if (L.Rtl)
            return owner is null
                ? MessageBox.Show(text, caption, buttons, image, byDefault, L.MsgRtl)
                : MessageBox.Show(owner, text, caption, buttons, image, byDefault, L.MsgRtl);

        var result = buttons is MessageBoxButton.OK or MessageBoxButton.OKCancel ? MessageBoxResult.OK : MessageBoxResult.No;
        if (buttons is MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel) result = MessageBoxResult.Cancel;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var win = new Window
        {
            Title = caption, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = owner is null, WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            FlowDirection = L.Flow, FontFamily = new FontFamily("Segoe UI"), FontSize = 13, Topmost = owner is null,
        };
        if (owner is not null) win.Owner = owner;

        void Add(string label, MessageBoxResult value)
        {
            var b = new Button
            {
                Content = label, MinWidth = 88, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0),
                IsDefault = value == byDefault || (byDefault == MessageBoxResult.None && row.Children.Count == 0),
                // Esc: Cancel, else No, else the single OK.
                IsCancel = value == MessageBoxResult.Cancel || (buttons == MessageBoxButton.YesNo && value == MessageBoxResult.No)
                           || buttons == MessageBoxButton.OK,
            };
            b.Click += (_, _) => { result = value; win.Close(); };
            row.Children.Add(b);
        }
        switch (buttons)
        {
            case MessageBoxButton.YesNo: Add(L.T("نعم"), MessageBoxResult.Yes); Add(L.T("لا"), MessageBoxResult.No); break;
            case MessageBoxButton.YesNoCancel:
                Add(L.T("نعم"), MessageBoxResult.Yes); Add(L.T("لا"), MessageBoxResult.No); Add(L.T("إلغاء"), MessageBoxResult.Cancel); break;
            case MessageBoxButton.OKCancel: Add(L.T("موافق"), MessageBoxResult.OK); Add(L.T("إلغاء"), MessageBoxResult.Cancel); break;
            default: Add(L.T("موافق"), MessageBoxResult.OK); break;
        }

        var body = new DockPanel { Margin = new Thickness(18, 18, 18, 14), LastChildFill = true };
        if (Icon(image) is { } icon)
        {
            var picture = new Image { Source = icon, Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 14, 0) };
            DockPanel.SetDock(picture, Dock.Left);
            body.Children.Add(picture);
        }
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, VerticalAlignment = VerticalAlignment.Center });
        var footer = new Border { Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)), Padding = new Thickness(12, 10, 12, 10), Child = row };
        var all = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        all.Children.Add(footer);
        all.Children.Add(body);
        win.Content = all;

        // Like Windows' box: the default button has the keyboard focus and the arrow keys move between the buttons
        // (Enter presses the focused one). Without this, Left then Enter still answered the default "No".
        KeyboardNavigation.SetDirectionalNavigation(row, KeyboardNavigationMode.Cycle);
        win.Loaded += (_, _) => row.Children.OfType<Button>().FirstOrDefault(b => b.IsDefault)?.Focus();

        Sound(image)?.Play();
        win.ShowDialog();
        return result;
    }

    static SystemSound? Sound(MessageBoxImage image) => image switch
    {
        MessageBoxImage.Error => SystemSounds.Hand,
        MessageBoxImage.Warning => SystemSounds.Exclamation,
        MessageBoxImage.Question => SystemSounds.Question,
        MessageBoxImage.Information => SystemSounds.Asterisk,
        _ => null,
    };

    static ImageSource? Icon(MessageBoxImage image)
    {
        var icon = image switch
        {
            MessageBoxImage.Error => System.Drawing.SystemIcons.Error,
            MessageBoxImage.Warning => System.Drawing.SystemIcons.Warning,
            MessageBoxImage.Question => System.Drawing.SystemIcons.Question,
            MessageBoxImage.Information => System.Drawing.SystemIcons.Information,
            _ => null,
        };
        return icon is null ? null : Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
    }
}
