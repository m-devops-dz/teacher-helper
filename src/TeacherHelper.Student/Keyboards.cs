using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// The student's keyboard layouts (<see cref="RestrictionsPayload.KeyboardsFrArOnly"/>,
/// <see cref="RestrictionsPayload.KeyboardsAddFrAr"/>): only French and Arabic ones, and French (fr-FR, AZERTY) and
/// Arabic (101, under ar-DZ) added when missing. Per user, applied at once, and nothing is put back when the option is
/// turned off.
/// <para>
/// A layout is kept when both its input language and the keyboard itself are French or Arabic ("Arabic (Algeria) -
/// French" stays, "English - French" goes). The list is never left empty: with no layout left both are added.
/// Windows 8 and later: the user language list (Set-WinUserLanguageList). Windows 7: HKCU\Keyboard Layout\Preload,
/// changed through intl.cpl with an answer file.
/// </para>
/// </summary>
static class Keyboards
{
    const string FrenchLayout = "0000040C", ArabicLayout = "00000401";
    const string FrenchTip = "040C:" + FrenchLayout, ArabicTip = "1401:" + ArabicLayout;

    static readonly object Gate = new();

    public static void Apply(RestrictionsPayload r)
    {
        bool remove = r.KeyboardsFrArOnly, add = r.KeyboardsAddFrAr;
        if (!remove && !add) return;
        Task.Run(() =>
        {
            // One at a time: a teacher reconnecting sends the restrictions again.
            if (!Monitor.TryEnter(Gate)) return;
            try
            {
                if (Environment.OSVersion.Version >= new Version(6, 2)) ApplyLanguageList(remove, add);
                else ApplyPreload(remove, add);
            }
            catch (Exception ex)
            {
                Log.Error("Keyboard layouts could not be changed", ex);
            }
            finally
            {
                Monitor.Exit(Gate);
            }
        });
    }

    // ---------------------------------------------------------------- Windows 8+

    const string Script = @"
$ErrorActionPreference = 'Stop'
function Primary([string]$hex) { return [Convert]::ToInt32($hex, 16) -band 0x3FF }
function FrAr([int]$p) { return $p -eq 0x0C -or $p -eq 0x01 }
function Keep([string]$tip) {
    if ($tip -notmatch '^([0-9A-Fa-f]{4}):[0-9A-Fa-f]{4}([0-9A-Fa-f]{4})$') { return $false }
    return (FrAr (Primary $matches[1])) -and (FrAr (Primary $matches[2]))
}
$list = Get-WinUserLanguageList
$removed = @(); $added = @()
if ($remove) {
    foreach ($lang in @($list)) {
        $had = $lang.InputMethodTips.Count
        foreach ($tip in @($lang.InputMethodTips)) {
            if (-not (Keep $tip)) { [void]$lang.InputMethodTips.Remove($tip); $removed += $tip }
        }
        # A language without any keyboard to begin with is not one (spell checking, websites): it stays.
        if ($had -gt 0 -and $lang.InputMethodTips.Count -eq 0) { [void]$list.Remove($lang) }
    }
}
function AddLayout([int]$p, [string]$klid, [string]$tag, [string]$tip) {
    foreach ($lang in $list) { foreach ($t in $lang.InputMethodTips) {
        if ($t -match '^[0-9A-Fa-f]{4}:[0-9A-Fa-f]{4}([0-9A-Fa-f]{4})$' -and (Primary $matches[1]) -eq $p) { return }
    } }
    # A language of the same kind already there (Arabic (Saudi Arabia)...) gets the keyboard; otherwise a new one.
    foreach ($lang in $list) { foreach ($t in $lang.InputMethodTips) {
        if ($t -match '^([0-9A-Fa-f]{4}):' -and (Primary $matches[1]) -eq $p) {
            $new = $matches[1] + ':' + $klid
            $lang.InputMethodTips.Add($new); $script:added += $new; return
        }
    } }
    $lang = (New-WinUserLanguageList $tag)[0]
    $lang.InputMethodTips.Clear(); $lang.InputMethodTips.Add($tip)
    $list.Add($lang); $script:added += $tip
}
if ($add -or $list.Count -eq 0) {
    AddLayout 0x0C '" + FrenchLayout + @"' 'fr-FR' '" + FrenchTip + @"'
    AddLayout 0x01 '" + ArabicLayout + @"' 'ar-DZ' '" + ArabicTip + @"'
}
if ($removed.Count -eq 0 -and $added.Count -eq 0) { 'unchanged'; return }
Set-WinUserLanguageList $list -Force
'removed: ' + ($removed -join ', ') + '; added: ' + ($added -join ', ')
";

    static void ApplyLanguageList(bool remove, bool add)
    {
        var script = $"$remove = ${remove.ToString().ToLowerInvariant()}; $add = ${add.ToString().ToLowerInvariant()}\n" + Script;
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var errors = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd().Trim();
        if (!p.WaitForExit(60000))
        {
            try { p.Kill(); }
            catch { }
            Log.Info("Keyboards: PowerShell did not finish");
            return;
        }
        var error = errors.Result.Trim();
        if (p.ExitCode != 0 || error.Length > 0) Log.Info($"Keyboards: PowerShell failed ({p.ExitCode}): {error}");
        else if (output != "unchanged") Log.Info($"Keyboards: {output}");
    }

    // ---------------------------------------------------------------- Windows 7

    static int Primary(string hex) => int.Parse(hex, NumberStyles.HexNumber) & 0x3FF;

    static bool IsFrAr(int primary) => primary is 0x0C or 0x01; // French, Arabic

    /// <summary>"0409:00000409" = input language, then the keyboard.</summary>
    static bool Keep(string tip) => IsFrAr(Primary(tip.Substring(0, 4))) && IsFrAr(Primary(tip.Substring(9, 4)));

    static void ApplyPreload(bool remove, bool add)
    {
        var tips = new List<string>();
        using (var preload = Registry.CurrentUser.OpenSubKey(@"Keyboard Layout\Preload"))
        using (var substitutes = Registry.CurrentUser.OpenSubKey(@"Keyboard Layout\Substitutes"))
        {
            foreach (var name in (preload?.GetValueNames() ?? new string[0]).OrderBy(n => int.TryParse(n, out var i) ? i : int.MaxValue))
            {
                // "00000409", or "d0010409" with the real layout in Substitutes; the low word is the input language.
                if (preload!.GetValue(name) is not string id || id.Length != 8) continue;
                var layout = substitutes?.GetValue(id) as string ?? id;
                if (layout.Length != 8) continue;
                tips.Add($"{id.Substring(4)}:{layout}".ToUpperInvariant());
            }
        }

        var kept = remove ? tips.Where(Keep).ToList() : tips;
        var removed = tips.Except(kept).ToList();
        var added = new List<string>();
        if (add || kept.Count == 0)
        {
            foreach (var tip in new[] { FrenchTip, ArabicTip })
            {
                int primary = Primary(tip.Substring(9, 4));
                if (kept.Any(t => Primary(t.Substring(9, 4)) == primary)) continue;
                // A language of the same kind already there gets the keyboard; otherwise a new one.
                var language = kept.FirstOrDefault(t => Primary(t.Substring(0, 4)) == primary);
                added.Add(language is null ? tip : language.Substring(0, 5) + tip.Substring(5));
            }
        }
        if (removed.Count == 0 && added.Count == 0) return;

        // The first one is the default: when it goes, the first one left (or added) takes its place.
        string? newDefault = tips.Count > 0 && removed.Contains(tips[0]) || tips.Count == 0 ? kept.Concat(added).FirstOrDefault() : null;
        var xml = new StringBuilder();
        xml.AppendLine("<gs:GlobalizationServices xmlns:gs=\"urn:longhornGlobalizationUnattend\">");
        xml.AppendLine("<gs:UserList><gs:User UserID=\"Current\"/></gs:UserList>");
        xml.AppendLine("<gs:InputPreferences>");
        // Added first, so the list is never empty in between.
        foreach (var tip in added.Concat(newDefault is not null && !added.Contains(newDefault) ? new[] { newDefault } : new string[0]))
            xml.AppendLine($"<gs:InputLanguageID Action=\"add\" ID=\"{tip}\"{(tip == newDefault ? " Default=\"true\"" : "")}/>");
        foreach (var tip in removed)
            xml.AppendLine($"<gs:InputLanguageID Action=\"remove\" ID=\"{tip}\"/>");
        xml.AppendLine("</gs:InputPreferences>");
        xml.AppendLine("</gs:GlobalizationServices>");

        // Read by intl.cpl after control.exe has returned, so it stays (overwritten next time).
        var file = Path.Combine(AppPaths.LocalDir, "keyboards.xml");
        File.WriteAllText(file, xml.ToString(), Encoding.UTF8);
        using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "control.exe"), $"intl.cpl,, /f:\"{file}\"") { UseShellExecute = false }))
            p?.WaitForExit(30000);
        Log.Info($"Keyboards: removed: {string.Join(", ", removed)}; added: {string.Join(", ", added)}");
    }
}
