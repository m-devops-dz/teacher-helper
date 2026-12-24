using System.Diagnostics;
using System.Text;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// The student's keyboards (<see cref="RestrictionsPayload.KeyboardsAllowed"/>): the others are removed, and an allowed
/// one is added for each allowed language that has none. Per user, applied at once, and nothing is put back when the
/// option is turned off.
/// <para>
/// A keyboard stays when it is in the list, or when both its layout and its input language are those of allowed ones
/// ("Arabic (Algeria) - French" with Arabic and French allowed; "English - French" goes). Input methods (Japanese,
/// Chinese...) go by their language. The list is never left empty.
/// Windows 8 and later: the user language list (Set-WinUserLanguageList). Windows 7: HKCU\Keyboard Layout\Preload,
/// changed through intl.cpl with an answer file.
/// </para>
/// </summary>
static class Keyboards
{
    static readonly object Gate = new();

    public static void Apply(RestrictionsPayload r)
    {
        bool remove = r.KeyboardsRemoveOthers, add = r.KeyboardsAddMissing;
        var allowed = (r.KeyboardsAllowed ?? new List<string>()).Where(KeyboardLayouts.IsValid).Select(k => k.ToUpperInvariant()).Distinct().ToList();
        if (allowed.Count == 0)
        {
            // A teacher older than 1.3.80: only French and Arabic.
            remove = r.KeyboardsFrArOnly;
            add = r.KeyboardsAddFrAr;
            allowed = KeyboardLayouts.FrenchArabic.ToList();
        }
        if (!remove && !add) return;
        Task.Run(() =>
        {
            // One at a time: a teacher reconnecting sends the restrictions again.
            if (!Monitor.TryEnter(Gate)) return;
            try
            {
                // Without any keyboard this Windows knows, removing the others would leave none.
                allowed = allowed.Where(KeyboardLayouts.Exists).ToList();
                if (allowed.Count == 0)
                {
                    Log.Info("Keyboards: none of the allowed ones exists on this Windows, nothing changed");
                    return;
                }
                if (Environment.OSVersion.Version >= new Version(6, 2)) ApplyLanguageList(allowed, remove, add);
                else ApplyPreload(allowed, remove, add);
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

    /// <summary>Same rules as <see cref="Plan"/>, on the user language list.</summary>
    const string Script = @"
$ErrorActionPreference = 'Stop'
function Primary([string]$tip) { return [Convert]::ToInt32($tip.Substring(0, 4), 16) -band 0x3FF }
$primaries = @($allowed | ForEach-Object { Primary $_ } | Select-Object -Unique)
$layouts = @($allowed | ForEach-Object { $_.Substring(5) })
function Keep([string]$tip) {
    if ($allowed -contains $tip) { return $true }
    if ($tip -notmatch '^[0-9A-Fa-f]{4}:') { return $false }
    if ($primaries -notcontains (Primary $tip)) { return $false }
    return ($tip.Substring(5) -like '{*') -or ($layouts -contains $tip.Substring(5))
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
function Tips { foreach ($lang in $list) { foreach ($t in $lang.InputMethodTips) { $t } } }
if ($add -or @(Tips).Count -eq 0) {
    foreach ($p in $primaries) {
        $wanted = @($allowed | Where-Object { (Primary $_) -eq $p })
        $wantedLayouts = @($wanted | ForEach-Object { $_.Substring(5) })
        $has = @(Tips | Where-Object { $_ -match '^[0-9A-Fa-f]{4}:' -and (($wantedLayouts -contains $_.Substring(5)) -or ((Primary $_) -eq $p -and $_.Substring(5) -like '{*')) })
        if ($has.Count -gt 0) { continue }
        # A language of the same kind already there (Arabic (Saudi Arabia)...) gets the keyboard; otherwise a new one.
        $home1 = $null
        foreach ($lang in $list) { foreach ($t in $lang.InputMethodTips) {
            if ($null -eq $home1 -and $t -match '^[0-9A-Fa-f]{4}:' -and (Primary $t) -eq $p) { $home1 = $lang; $new = $t.Substring(0, 5) + $wantedLayouts[0] }
        } }
        if ($null -eq $home1) {
            $new = $wanted[0]
            $home1 = (New-WinUserLanguageList ([Globalization.CultureInfo]::GetCultureInfo([Convert]::ToInt32($new.Substring(0, 4), 16)).Name))[0]
            $home1.InputMethodTips.Clear()
            $list.Add($home1)
        }
        $home1.InputMethodTips.Add($new); $added += $new
    }
}
if ($removed.Count -eq 0 -and $added.Count -eq 0) { 'unchanged'; return }
Set-WinUserLanguageList $list -Force
'removed: ' + ($removed -join ', ') + '; added: ' + ($added -join ', ')
";

    /// <param name="allowed">Checked by <see cref="KeyboardLayouts.IsValid"/>: safe inside the script.</param>
    static string BuildScript(List<string> allowed, bool remove, bool add) =>
        $"$allowed = @({string.Join(", ", allowed.Select(a => $"'{a}'"))})\n" +
        $"$remove = ${remove.ToString().ToLowerInvariant()}; $add = ${add.ToString().ToLowerInvariant()}\n" + Script;

    static void ApplyLanguageList(List<string> allowed, bool remove, bool add)
    {
        var script = BuildScript(allowed, remove, add);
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

    /// <summary>What to remove and add among the installed keyboards.</summary>
    static void Plan(List<string> installed, List<string> allowed, bool remove, bool add, out List<string> kept, out List<string> removed, out List<string> added)
    {
        bool Keep(string tip) => allowed.Contains(tip) ||
            allowed.Any(a => KeyboardLayouts.Primary(a) == KeyboardLayouts.Primary(tip)) && allowed.Any(a => KeyboardLayouts.Layout(a) == KeyboardLayouts.Layout(tip));

        var left = remove ? installed.Where(Keep).ToList() : installed.ToList();
        kept = left;
        removed = installed.Except(left).ToList();
        added = new List<string>();
        if (!add && left.Count > 0) return;
        foreach (var wanted in allowed.GroupBy(KeyboardLayouts.Primary))
        {
            if (left.Any(t => wanted.Any(w => KeyboardLayouts.Layout(w) == KeyboardLayouts.Layout(t)))) continue;
            // A language of the same kind already there gets the keyboard; otherwise a new one.
            var language = left.FirstOrDefault(t => KeyboardLayouts.Primary(t) == wanted.Key);
            added.Add(language is null ? wanted.First() : language.Substring(0, 5) + KeyboardLayouts.Layout(wanted.First()));
        }
    }

    static void ApplyPreload(List<string> allowed, bool remove, bool add)
    {
        var tips = KeyboardLayouts.Installed();
        Plan(tips, allowed, remove, add, out var kept, out var removed, out var added);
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
