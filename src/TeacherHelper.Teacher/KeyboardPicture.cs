using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TeacherHelper.Teacher;

/// <summary>
/// A keyboard (whole with the number pad, or its left part) with the signs of the layout in use, the pressed keys in
/// yellow. With an Arabic, Russian... layout the keys also bear their Latin letter, as on real keyboards.
/// </summary>
sealed class KeyboardPicture : Viewbox
{
    const double Unit = 40, LeftPart = 7.25;
    static readonly Brush Board = KeyOverlay.Frozen(0x20, 0x29, 0x2E, 0xF2), KeyColor = KeyOverlay.Frozen(0x4A, 0x58, 0x60),
        KeyText = KeyOverlay.Frozen(0xF0, 0xF5, 0xF7), Yellow = KeyOverlay.Frozen(0xFF, 0xC9, 0x1F),
        Dark = KeyOverlay.Frozen(0x1C, 0x1A, 0x10), LightOn = KeyOverlay.Frozen(0x3D, 0xDC, 0x4C), LightOff = KeyOverlay.Frozen(0x20, 0x29, 0x2E);

    sealed class DrawnKey
    {
        public int Vk, ScanCode;
        public Border Box = null!;
        public readonly List<TextBlock> Texts = new();
    }

    readonly List<DrawnKey> _keys = new();
    readonly Canvas _canvas = new();
    readonly Ellipse _capsLight, _numLight;

    /// <summary>The layout itself, or the Latin one printed beside it.</summary>
    readonly IntPtr _latin;

    public readonly bool LeftOnly;
    public readonly IntPtr Layout;

    public KeyboardPicture(bool leftOnly, IntPtr layout)
    {
        LeftOnly = leftOnly;
        Layout = layout;
        _latin = KeyNames.PictureLayout(layout);
        Stretch = Stretch.Uniform;

        Key(0, 0, 1, "Esc", KeyWatcher.Esc);
        for (int i = 0; i < 12; i++)
            Key(0, 2 + i + i / 4 * 0.5, 1, "F" + (i + 1), KeyWatcher.F1 + i);

        // Character keys are placed by scan code: their signs follow the layout (AZERTY, QWERTY, Arabic...).
        bool extra = KeyNames.HasExtraKey(_latin);
        Characters(1, 0, 0x29, 1);
        Characters(1, 1, 0x02, 12);
        Key(1, 13, 2, "⌫", KeyWatcher.Back);
        Key(2, 0, 1.5, "Tab", KeyWatcher.Tab);
        Characters(2, 1.5, 0x10, 12);
        Key(3, 0, 1.75, "Caps", KeyWatcher.Caps);
        Characters(3, 1.75, 0x1E, 11);
        if (extra)
        {
            Key(2, 13.5, 1.5, "Enter", KeyWatcher.Enter);
            Characters(3, 12.75, 0x2B, 1);
            Key(3, 13.75, 1.25, "", KeyWatcher.Enter);
            Key(4, 0, 1.25, "Shift", KeyWatcher.LShift);
            Characters(4, 1.25, 0x56, 1);
        }
        else
        {
            Characters(2, 13.5, 0x2B, 1, 1.5);
            Key(3, 12.75, 2.25, "Enter", KeyWatcher.Enter);
            Key(4, 0, 2.25, "Shift", KeyWatcher.LShift);
        }
        Characters(4, 2.25, 0x2C, 10);
        Key(4, 12.25, 2.75, "Shift", KeyWatcher.RShift);
        Key(5, 0, 1.25, "Ctrl", KeyWatcher.LCtrl);
        Key(5, 1.25, 1.25, "Win", KeyWatcher.LWin);
        Key(5, 2.5, 1.25, "Alt", KeyWatcher.LAlt);
        Key(5, 3.75, leftOnly ? LeftPart - 3.75 : 6.25, "", KeyWatcher.Space);
        Key(5, 10, 1.25, extra ? "AltGr" : "Alt", KeyWatcher.RAlt);
        Key(5, 11.25, 1.25, "Win", KeyWatcher.RWin);
        Key(5, 12.5, 1.25, "Menu", KeyWatcher.Menu);
        Key(5, 13.75, 1.25, "Ctrl", KeyWatcher.RCtrl);

        const double side = 15.3, pad = 18.6;
        Key(0, side, 1, "PrtSc", KeyWatcher.PrintScreen);
        Key(1, side, 1, "Ins", KeyWatcher.Insert);
        Key(1, side + 1, 1, "Home", KeyWatcher.Home);
        Key(1, side + 2, 1, "PgUp", KeyWatcher.PageUp);
        Key(2, side, 1, "Del", KeyWatcher.Delete);
        Key(2, side + 1, 1, "End", KeyWatcher.End);
        Key(2, side + 2, 1, "PgDn", KeyWatcher.PageDown);
        Key(4, side + 1, 1, "↑", KeyWatcher.Up);
        Key(5, side, 1, "←", KeyWatcher.Left);
        Key(5, side + 1, 1, "↓", KeyWatcher.Down);
        Key(5, side + 2, 1, "→", KeyWatcher.Right);

        Key(1, pad, 1, "Num", KeyWatcher.NumLock);
        Key(1, pad + 1, 1, "/", 0x6F);
        Key(1, pad + 2, 1, "*", 0x6A);
        Key(1, pad + 3, 1, "-", 0x6D);
        for (int i = 1; i <= 9; i++)
            Key(4 - (i - 1) / 3, pad + (i - 1) % 3, 1, i.ToString(), 0x60 + i);
        Key(2, pad + 3, 1, "+", 0x6B, height: 2);
        Key(4, pad + 3, 1, "Enter", KeyWatcher.Enter, height: 2);
        Key(5, pad, 2, "0", 0x60);
        Key(5, pad + 2, 1, ".", 0x6E);

        _capsLight = Light(3, 1.75);
        _numLight = Light(1, pad + 1);
        if (leftOnly) _numLight.Visibility = Visibility.Collapsed;

        _canvas.Width = (leftOnly ? LeftPart : pad + 4) * Unit;
        _canvas.Height = 6 * Unit;
        Child = new Border { Background = Board, CornerRadius = new CornerRadius(8), Padding = new Thickness(6), Child = _canvas };
    }

    /// <summary>The light of Caps Lock or Num Lock, in the corner of the key that ends at <paramref name="right"/>.</summary>
    Ellipse Light(int row, double right)
    {
        var light = new Ellipse { Width = 8, Height = 8, Stroke = Dark, StrokeThickness = 1 };
        Canvas.SetLeft(light, right * Unit - 13);
        Canvas.SetTop(light, row * Unit + 4);
        _canvas.Children.Add(light);
        return light;
    }

    void Characters(int row, double x, int scanCode, int count, double width = 1)
    {
        for (int i = 0; i < count; i++)
        {
            int code = scanCode + i, vk = KeyNames.KeyAt(code, Layout), latinVk = KeyNames.KeyAt(code, _latin);
            var written = KeyNames.Typed(vk, Layout, false, false, false) ?? "";
            var shifted = KeyNames.Typed(vk, Layout, true, false, false) ?? "";
            string? above = null, corner = null;
            bool otherAlphabet = Layout != _latin && written.Any(c => c >= 0x250 && char.IsLetter(c)); // not é, ç...
            if (written.Length > 0 && char.IsLetter(written[0]) && written.ToUpperInvariant() == shifted)
                written = shifted;                                   // A
            else if (!otherAlphabet)
                above = shifted == written ? null : shifted;         // + above =
            if (otherAlphabet) corner = KeyNames.Of(latinVk, _latin); // ض with its A
            Key(row, x + i, width, written, 0, code, above: above, corner: corner);
        }
    }

    void Key(int row, double x, double width, string name, int vk, int scanCode = 0, int height = 1, string? above = null, string? corner = null)
    {
        if (LeftOnly && x + width > LeftPart) return;
        var key = new DrawnKey { Vk = vk, ScanCode = scanCode };
        var content = new Grid();
        void Write(string text, double size, HorizontalAlignment h, VerticalAlignment v, Thickness margin)
        {
            var block = new TextBlock
            {
                Text = text,
                FontSize = size,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = h,
                VerticalAlignment = v,
                Margin = margin,
            };
            content.Children.Add(block);
            key.Texts.Add(block);
        }
        if (!string.IsNullOrEmpty(above))
        {
            Write(above!, 14, HorizontalAlignment.Center, VerticalAlignment.Top, new Thickness(0, -1, 0, 0));
            Write(name, 14, HorizontalAlignment.Center, VerticalAlignment.Bottom, new Thickness(0, 0, 0, 1));
        }
        else if (corner is not null)
        {
            Write(corner, 11, HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(4, 0, 0, 0));
            Write(name, 18, HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, 5, 1));
        }
        else Write(name, name.Length > 1 ? 13 : 18, HorizontalAlignment.Center, VerticalAlignment.Center, new Thickness());

        key.Box = new Border { Width = width * Unit - 3, Height = height * Unit - 3, CornerRadius = new CornerRadius(4), Child = content };
        Canvas.SetLeft(key.Box, x * Unit + 1.5);
        Canvas.SetTop(key.Box, row * Unit + 1.5);
        _canvas.Children.Add(key.Box);
        _keys.Add(key);
    }

    /// <summary>False: a pressed key is not on this picture.</summary>
    public bool Highlight(KeyCombo combo)
    {
        var lit = new HashSet<DrawnKey>();
        foreach (var vk in combo.Modifiers.Concat(combo.Key != 0 ? new[] { combo.Key } : new int[0]))
        {
            // AltGr reaches the program as Ctrl + right Alt.
            if (vk == KeyWatcher.LCtrl && combo.Text is not null) continue;
            // The left part shows the left Ctrl, Shift... for the right ones too.
            int wanted = !LeftOnly ? vk : vk switch
            {
                KeyWatcher.RCtrl => KeyWatcher.LCtrl,
                KeyWatcher.RShift => KeyWatcher.LShift,
                KeyWatcher.RWin => KeyWatcher.LWin,
                KeyWatcher.RAlt when combo.Text is null => KeyWatcher.LAlt,
                _ => vk,
            };
            var found = _keys.Where(k => k.Vk == wanted).ToList();
            bool numberPad = vk is >= 0x60 and <= 0x6F;
            if (found.Count == 0 && !numberPad && KeyWatcher.IsCharacter(vk))
            {
                // In a shortcut, a letter lights the key bearing that letter: with an Arabic (QWERTY) layout active,
                // Ctrl + Z is typed on the key marked W of an AZERTY keyboard, which would read as Ctrl + W.
                bool byLetter = combo.Text is null && vk is >= 0x41 and <= 0x5A;
                int scanCode = KeyNames.ScanCode(vk, byLetter ? _latin : Layout);
                found = _keys.Where(k => k.ScanCode != 0 && k.ScanCode == scanCode).ToList();
            }
            if (found.Count == 0) return false;
            lit.UnionWith(found);
        }
        foreach (var key in _keys)
        {
            bool on = lit.Contains(key);
            key.Box.Background = on ? Yellow : KeyColor;
            foreach (var text in key.Texts) text.Foreground = on ? Dark : KeyText;
        }
        _capsLight.Fill = combo.Caps ? LightOn : LightOff;
        _numLight.Fill = combo.Num ? LightOn : LightOff;
        return true;
    }
}
