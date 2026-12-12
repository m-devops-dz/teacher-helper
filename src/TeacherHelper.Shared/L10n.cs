using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace TeacherHelper.Shared;

/// <summary>
/// The program's language (1.3.69+). The Arabic text written in the code is the key: lang\en.json, fr.json, ru.json
/// (embedded in each exe) map it to the translation. A text missing in French or Russian shows in English, one missing
/// in English stays Arabic. More languages later: one more file in lang\ and one more entry in <see cref="Languages"/>.
/// Where it comes from: teacher = TeacherSettings.Language, else the installer's pick (<see cref="MachineDefaultFile"/>);
/// student = what the teacher sends (RestrictionsPayload.Language, kept in state.json), else the installer's pick.
/// </summary>
public static class L
{
    /// <summary>Code and name of each language, in the order shown in Settings.</summary>
    public static readonly LanguageInfo[] Languages =
    {
        new("ar", "العربية"),
        new("fr", "Français"),
        new("en", "English"),
        new("ru", "Русский"),
    };

    /// <summary>Written by the setups (the language picked in the setup), read when no other choice was made.</summary>
    public static string MachineDefaultFile => Path.Combine(AppPaths.MachineDir, "language.txt");

    static Dictionary<string, string> _map = new();
    static Dictionary<string, string> _english = new();

    /// <summary>"ar", "fr", "en" or "ru".</summary>
    public static string Lang { get; private set; } = "ar";

    public static bool Rtl => Lang == "ar";

    public static FlowDirection Flow => Rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>WinForms (tray menus, message boxes).</summary>
    public static System.Windows.Forms.RightToLeft WinFormsRtl =>
        Rtl ? System.Windows.Forms.RightToLeft.Yes : System.Windows.Forms.RightToLeft.No;

    /// <summary>WPF MessageBox: right to left in Arabic only.</summary>
    public static MessageBoxOptions MsgRtl =>
        Rtl ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : MessageBoxOptions.None;

    public static System.Windows.Forms.MessageBoxOptions WinFormsMsgRtl =>
        Rtl ? System.Windows.Forms.MessageBoxOptions.RtlReading | System.Windows.Forms.MessageBoxOptions.RightAlign : 0;

    /// <summary>The app's name: قاعتي in Arabic, MyClassRoom in every other language.</summary>
    public static string AppName => Rtl ? AppInfo.Name : "MyClassRoom";

    public static string Normalize(string? code)
    {
        code = (code ?? "").Trim().ToLowerInvariant();
        return Languages.Any(l => l.Code == code) ? code : "";
    }

    /// <summary>The installer's pick, "" when none.</summary>
    public static string MachineDefault()
    {
        try { return File.Exists(MachineDefaultFile) ? Normalize(File.ReadAllText(MachineDefaultFile)) : ""; }
        catch { return ""; }
    }

    /// <summary>Switches the texts (windows opened after this use it). Unknown or empty code = Arabic.</summary>
    public static void Set(string? code)
    {
        code = Normalize(code);
        if (code == "") code = "ar";
        if (code == Lang && (code == "ar" || _map.Count > 0)) return;
        _english = code is "ar" ? new() : Load("en");
        _map = code switch { "ar" => new(), "en" => _english, _ => Load(code) };
        Lang = code;
        if (!Rtl) EuropeanDigits();
        Changed?.Invoke();
    }

    static bool _europeanDigits;

    /// <summary>
    /// Outside Arabic the digits stay 0–9 everywhere. With an Arabic regional format (Arabic-Indic digits) WPF shaped
    /// a number that follows Arabic text, such as a quiz title, as «٢» in a French sentence. Every window gets it when
    /// it loads (inherited by all it contains). Once per run: a later switch to Arabic keeps 0–9, the usual digits in
    /// Algeria anyway.
    /// </summary>
    static void EuropeanDigits()
    {
        if (_europeanDigits) return;
        _europeanDigits = true;
        try
        {
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
                NumberSubstitution.SetSubstitution((Window)sender, NumberSubstitutionMethod.European)));
        }
        catch (Exception ex) { Log.Error("European digits", ex); }
    }

    /// <summary>Raised after <see cref="Set"/> changed the language.</summary>
    public static event Action? Changed;

    static Dictionary<string, string> Load(string code)
    {
        try
        {
            using var s = typeof(L).Assembly.GetManifestResourceStream("lang." + code + ".json");
            if (s is null) return new();
            using var r = new StreamReader(s, System.Text.Encoding.UTF8);
            var map = Json.Deserialize<Dictionary<string, string>>(r.ReadToEnd()) ?? new();
            return map.Where(p => !string.IsNullOrEmpty(p.Value)).ToDictionary(p => p.Key, p => p.Value);
        }
        catch (Exception ex)
        {
            Log.Error("Loading language " + code + " failed", ex);
            return new();
        }
    }

    /// <summary>The text in the current language.</summary>
    public static string T(string arabic)
    {
        if (Lang == "ar" || string.IsNullOrEmpty(arabic)) return arabic;
        if (_map.TryGetValue(arabic, out var s)) return s;
        if (_english.TryGetValue(arabic, out s)) return s;
        return arabic;
    }

    /// <summary>
    /// The text is this Arabic default or its translation in any language: a default saved in the settings in another
    /// language (lock text, Wi-Fi warning), to be shown in the current one rather than kept as if the teacher typed it.
    /// </summary>
    public static bool IsDefault(string? text, string arabic)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text!.Trim();
        if (text == arabic) return true;
        foreach (var lang in Languages)
            if (lang.Code != "ar" && Load(lang.Code).TryGetValue(arabic, out var t) && t.Trim() == text) return true;
        return false;
    }

    /// <summary>The text in the current language with {0}, {1}... filled (string.Format).</summary>
    public static string T(string arabic, params object?[] args)
    {
        var text = T(arabic);
        try { return string.Format(CultureInfo.InvariantCulture, text, args); }
        catch (FormatException)
        {
            // A broken translation must not crash the program: fall back to the Arabic.
            Log.Info("Bad translation for: " + arabic);
            return string.Format(CultureInfo.InvariantCulture, arabic, args);
        }
    }

    /// <summary>
    /// A text the teacher wrote, put inside a sentence of the program: kept in its own direction (an Arabic quiz title
    /// in a French line, or the other way round, otherwise comes out with its words and numbers jumbled).
    /// </summary>
    public static string Iso(string? text)
    {
        if (string.IsNullOrEmpty(text) || FlowOf(text) == Flow) return text ?? "";
        // A mark of the program's direction on each side: the numbers and signs around stay with the sentence (WPF on
        // .NET 4.5 ignores the embedding characters U+202A/B).
        var mark = Rtl ? "\u200F" : "\u200E";
        return mark + text + mark;
    }

    /// <summary>A box where the teacher types content (quiz text): its direction follows what is typed in it.</summary>
    public static void FollowText(System.Windows.Controls.TextBox box)
    {
        void Apply() => box.FlowDirection = FlowOf(box.Text);
        Apply();
        box.TextChanged += (_, _) => Apply();
    }

    static readonly Regex StrongChar = new(@"[\p{L}]", RegexOptions.Compiled);

    /// <summary>
    /// Direction of a text the teacher wrote (quiz questions, answers, messages), whatever the program's language: from
    /// its first letter (Arabic/Hebrew → right to left, Latin/Cyrillic → left to right). No letter: the program's direction.
    /// </summary>
    public static FlowDirection FlowOf(string? text)
    {
        if (!string.IsNullOrEmpty(text))
            foreach (Match m in StrongChar.Matches(text!))
            {
                var c = m.Value[0];
                return c >= 0x0590 && c <= 0x08FF || c >= 0xFB1D && c <= 0xFEFC ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            }
        return Flow;
    }
}

public sealed class LanguageInfo
{
    public LanguageInfo(string code, string name)
    {
        Code = code;
        Name = name;
    }

    public string Code { get; }

    /// <summary>In the language itself.</summary>
    public string Name { get; }

    public override string ToString() => Name;
}

/// <summary>XAML: Text="{sh:T 'النص'}" (the text in the current language when the window is made).</summary>
[System.Windows.Markup.MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : System.Windows.Markup.MarkupExtension
{
    public TExtension() { }
    public TExtension(string text) => Text = text;
    public string Text { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
