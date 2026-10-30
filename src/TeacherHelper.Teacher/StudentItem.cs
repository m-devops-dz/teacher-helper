using System.ComponentModel;
using System.Runtime.CompilerServices;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name!);
        return true;
    }

    protected void Raise(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

public enum StudentStateKind { Offline, Online, Locked, Viewing }

/// <summary>One student PC tile.</summary>
public sealed class StudentItem : ObservableObject
{
    string? _alias, _ip, _user, _note;
    bool _online, _locked, _viewing, _paired, _moonlightFound = true;

    public StudentItem(string pcName) => PcName = pcName;

    public string PcName { get; }

    public string? Alias
    {
        get => _alias;
        set { if (Set(ref _alias, value)) Raise(nameof(DisplayName)); }
    }

    public string DisplayName => string.IsNullOrWhiteSpace(Alias) ? PcName : Alias!;

    public string? Ip { get => _ip; set { if (Set(ref _ip, value)) Raise(nameof(Details)); } }
    public string? User { get => _user; set { if (Set(ref _user, value)) Raise(nameof(Details)); } }

    public string Details => string.Join("  •  ", new[] { Ip, User }.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>Last warning/error reported by the PC (shown on the tile).</summary>
    public string? Note { get => _note; set => Set(ref _note, value); }

    public bool Online { get => _online; set { if (Set(ref _online, value)) RaiseState(); } }
    public bool Locked { get => _locked; set { if (Set(ref _locked, value)) RaiseState(); } }
    public bool Viewing { get => _viewing; set { if (Set(ref _viewing, value)) RaiseState(); } }
    public bool Paired { get => _paired; set { if (Set(ref _paired, value)) RaiseState(); } }
    public bool MoonlightFound { get => _moonlightFound; set { if (Set(ref _moonlightFound, value)) RaiseState(); } }

    public StudentStateKind State =>
        !Online ? StudentStateKind.Offline
        : Viewing ? StudentStateKind.Viewing
        : Locked ? StudentStateKind.Locked
        : StudentStateKind.Online;

    public string StateText => State switch
    {
        StudentStateKind.Offline => "غير متصل",
        StudentStateKind.Viewing => "يشاهد شاشتك",
        StudentStateKind.Locked => "مقفل",
        _ => !MoonlightFound ? "Moonlight غير مثبت" : !Paired ? "متصل — غير مقترن" : "متصل",
    };

    // Teacher-side bookkeeping (not shown).
    internal StudentSession? Session { get; set; }
    internal string? LockImageHash { get; set; }

    /// <summary>What the teacher asked for; re-applied when the PC reconnects (reboot, Wi-Fi drop).</summary>
    internal bool DesiredLocked { get; set; }
    internal bool DesiredViewing { get; set; }

    internal TaskCompletionSource<ResultPayload>? PendingPair { get; set; }

    internal void ApplyState(StudentState s)
    {
        Locked = s.Locked;
        Viewing = s.Viewing;
        Paired = s.Paired;
        MoonlightFound = s.MoonlightFound;
        LockImageHash = s.LockImageHash;
    }

    void RaiseState() => Raise(nameof(State), nameof(StateText));
}

/// <summary>Sorts "PC-2" before "PC-10".</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? a, string? b)
    {
        a ??= ""; b ??= "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                int c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
