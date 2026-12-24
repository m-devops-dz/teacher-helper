using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TeacherHelper.Shared;

/// <summary>
/// Windows keyboards, written as Windows does: "040C:0000040C" = input language, then the keyboard layout (its key in
/// HKLM\SYSTEM\CurrentControlSet\Control\Keyboard Layouts).
/// </summary>
public static class KeyboardLayouts
{
    const string LayoutsKey = @"SYSTEM\CurrentControlSet\Control\Keyboard Layouts";

    static readonly Regex Form = new("^[0-9A-Fa-f]{4}:[0-9A-Fa-f]{8}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// What "only French and Arabic" (1.3.19–1.3.79) allowed, first the ones it added: AZERTY, Arabic 101, then the
    /// other keyboards of both languages.
    /// </summary>
    public static readonly string[] FrenchArabic =
    {
        "040C:0000040C", "1401:00000401", "040C:0001040C", "040C:0002040C", "080C:0000080C", "080C:0001080C", "100C:0000100C",
        "0C0C:00000C0C", "0C0C:00001009", "0C0C:00011009", "1401:00010401", "1401:00020401",
    };

    public static bool IsValid(string? id) => id is not null && Form.IsMatch(id);

    /// <summary>The input language: 0x040C.</summary>
    public static int Language(string id) => int.Parse(id.Substring(0, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>The language whatever the country: French of France, Belgium... = 0x0C.</summary>
    public static int Primary(string id) => Language(id) & 0x3FF;

    /// <summary>The keyboard itself: "0000040C".</summary>
    public static string Layout(string id) => id.Substring(5).ToUpperInvariant();

    /// <summary>This Windows version has the keyboard.</summary>
    public static bool Exists(string id)
    {
        using var key = Registry.LocalMachine.OpenSubKey(LayoutsKey + "\\" + Layout(id));
        return key is not null;
    }

    /// <summary>The keyboards of the current account, the default one first.</summary>
    public static List<string> Installed()
    {
        var list = new List<string>();
        using var preload = Registry.CurrentUser.OpenSubKey(@"Keyboard Layout\Preload");
        using var substitutes = Registry.CurrentUser.OpenSubKey(@"Keyboard Layout\Substitutes");
        foreach (var name in (preload?.GetValueNames() ?? new string[0]).OrderBy(n => int.TryParse(n, out var i) ? i : int.MaxValue))
        {
            // "00000409", or "d0010409" with the real layout in Substitutes; the low word is the input language.
            if (preload!.GetValue(name) is not string id || id.Length != 8) continue;
            var tip = $"{id.Substring(4)}:{substitutes?.GetValue(id) as string ?? id}".ToUpperInvariant();
            if (IsValid(tip) && !list.Contains(tip)) list.Add(tip);
        }
        return list;
    }

    /// <summary>
    /// Every keyboard this Windows has, under its own language: the country of this PC when it speaks that language
    /// (Arabic (Algeria), not Arabic (Saudi Arabia)).
    /// </summary>
    public static List<string> All()
    {
        var list = new List<string>();
        using var layouts = Registry.LocalMachine.OpenSubKey(LayoutsKey);
        if (layouts is null) return list;
        foreach (var name in layouts.GetSubKeyNames())
        {
            if (name.Length != 8 || !IsValid("0000:" + name)) continue;
            var id = $"{LocalLanguage(name.Substring(4))}:{name}".ToUpperInvariant();
            if (CultureName(id) is not null) list.Add(id);
        }
        return list;
    }

    static string LocalLanguage(string language)
    {
        int primary = int.Parse(language, NumberStyles.HexNumber, CultureInfo.InvariantCulture) & 0x3FF;
        foreach (var culture in new[] { CultureInfo.CurrentCulture, CultureInfo.InstalledUICulture })
            // Neutral and custom cultures have no language id of their own.
            if (!culture.IsNeutralCulture && culture.LCID < 0xFFFF && (culture.LCID & 0x3FF) == primary)
                return culture.LCID.ToString("X4");
        return language;
    }

    static string? CultureName(string id)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(Language(id));
            return culture.Name.Length == 0 || culture.EnglishName.StartsWith("Unknown", StringComparison.Ordinal) ? null : culture.NativeName;
        }
        catch (ArgumentException) { return null; } // CultureNotFoundException, or an id reserved for custom languages
    }

    /// <summary>"français (France) — French", both parts as Windows names them.</summary>
    public static string Name(string id) => $"{CultureName(id) ?? id.Substring(0, 4)} — {LayoutName(id)}\u200E"; // the mark keeps "(101)" whole after Arabic

    static string LayoutName(string id)
    {
        using var key = Registry.LocalMachine.OpenSubKey(LayoutsKey + "\\" + Layout(id));
        // "@%SystemRoot%\system32\input.dll,-5000": the name in the language of Windows.
        if (key?.GetValue("Layout Display Name") is string indirect && indirect.StartsWith("@", StringComparison.Ordinal))
        {
            var text = new StringBuilder(260);
            if (SHLoadIndirectString(indirect, text, text.Capacity, IntPtr.Zero) == 0 && text.Length > 0) return text.ToString();
        }
        return key?.GetValue("Layout Text") as string ?? Layout(id) switch
        {
            // Recent Windows only, and this one may be older than the students'.
            "0001040C" => "French (Standard, AZERTY)",
            "0002040C" => "French (Standard, BÉPO)",
            var layout => layout,
        };
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int SHLoadIndirectString(string source, StringBuilder output, int size, IntPtr reserved);
}
