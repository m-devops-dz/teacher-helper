using System.Text;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Persists the active <see cref="QuizSession"/> to two alternating snapshot files so a power loss during a save
/// (corrupting the newer file) still falls back to the previous valid snapshot.
/// </summary>
sealed class QuizSessionStore
{
    public static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);

    readonly string _folder;
    readonly object _ioLock = new();
    int _nextSlot;
    long _generation;

    public QuizSessionStore(string? folder = null)
    {
        _folder = folder ?? AppPaths.RoamingDir;
    }

    string SlotPath(int slot) => Path.Combine(_folder, $"active-quiz-{slot + 1}.json");

    /// <summary>Takes a thread-safe snapshot on the UI thread so JSON serialization and disk I/O can run off-thread.</summary>
    public static SavedQuizSession Snapshot(QuizSession session)
    {
        var setup = new QuizSetup
        {
            Kind = session.Setup.Kind,
            ClassName = session.Setup.ClassName,
            Group = session.Setup.Group,
            FontPercent = session.Setup.FontPercent,
            WaitForStart = session.Setup.WaitForStart,
            UseRoster = session.Setup.UseRoster,
            RosterFile = session.Setup.RosterFile,
            RosterSheet = session.Setup.RosterSheet,
            RosterPickOnly = session.Setup.RosterPickOnly,
            RosterOthers = session.Setup.RosterOthers,
        };
        return new SavedQuizSession
        {
            Id = session.Id,
            SavedAtUtcTicks = DateTime.UtcNow.Ticks,
            StartedAtUtcTicks = session.StartedAt.ToUniversalTime().Ticks,
            Waiting = session.Waiting,
            EndsAtUtcTicks = session.EndsAt?.Ticks,
            Quiz = session.Quiz,
            Setup = setup,
            Roster = new List<string>(session.Setup.Roster),
            Rows = session.Rows.Select(r => new SavedQuizRow
            {
                SeatKey = r.Pc.SeatKey,
                PcName = r.Pc.PcName,
                Mac = r.Pc.Mac,
                Seat = r.Pc.Seat,
                Name = r.Name,
                Submitted = r.Submitted,
                TimedOut = r.TimedOut,
                SubmittedAtUtcTicks = r.SubmittedAt?.ToUniversalTime().Ticks,
                Answers = r.Answers.ToDictionary(a => a.Key, a => new List<string>(a.Value)),
            }).ToList(),
        };
    }

    /// <summary>Current generation token (incremented by <see cref="Clear"/> to cancel stale background writes).</summary>
    public long Generation
    {
        get { lock (_ioLock) return _generation; }
    }

    /// <summary>
    /// Writes <paramref name="snapshot"/> into the older rotating slot, flushing to disk before replacing the file.
    /// Leaves the other slot untouched as a power-loss backup.
    /// </summary>
    public void Save(SavedQuizSession snapshot, long expectedGeneration)
    {
        string json;
        try
        {
            json = Json.Serialize(snapshot);
        }
        catch (Exception ex)
        {
            Log.Error("Serializing active quiz snapshot failed", ex);
            return;
        }

        lock (_ioLock)
        {
            if (_generation != expectedGeneration) return;
            var slot = _nextSlot;
            var path = SlotPath(slot);
            var tmp = path + ".tmp";
            try
            {
                Directory.CreateDirectory(_folder);
                var bytes = Encoding.UTF8.GetBytes(json);
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
                _nextSlot = 1 - slot;
            }
            catch (Exception ex)
            {
                Log.Error($"Saving active quiz snapshot ({Path.GetFileName(path)}) failed", ex);
                TryDelete(tmp);
            }
        }
    }

    /// <summary>
    /// Loads the newest valid snapshot from the two slots. If the newer slot is corrupted (e.g., power loss while
    /// writing), falls back automatically to the older valid slot.
    /// </summary>
    public SavedQuizSession? Load(out bool fellBackToBackup)
    {
        fellBackToBackup = false;
        lock (_ioLock)
        {
            SavedQuizSession? best = null;
            int bestSlot = -1;
            int invalidCount = 0;

            for (int slot = 0; slot < 2; slot++)
            {
                var path = SlotPath(slot);
                if (!File.Exists(path)) continue;
                var candidate = TryRead(path);
                if (candidate is null)
                {
                    invalidCount++;
                    continue;
                }
                if (best is null || candidate.SavedAtUtcTicks > best.SavedAtUtcTicks)
                {
                    best = candidate;
                    bestSlot = slot;
                }
            }

            if (best is null) return null;

            var savedAt = new DateTime(best.SavedAtUtcTicks, DateTimeKind.Utc);
            if (DateTime.UtcNow - savedAt > MaxAge)
            {
                Log.Info("Ignoring old saved quiz snapshot (older than 12 hours)");
                ClearLocked();
                return null;
            }

            fellBackToBackup = invalidCount > 0;
            // Write next snapshot to the other slot so this valid backup stays intact until the next save succeeds.
            _nextSlot = 1 - bestSlot;
            return best;
        }
    }

    /// <summary>Removes both snapshot slots when the exam ends normally.</summary>
    public void Clear()
    {
        lock (_ioLock) ClearLocked();
    }

    void ClearLocked()
    {
        _generation++;
        for (int slot = 0; slot < 2; slot++)
        {
            var path = SlotPath(slot);
            TryDelete(path);
            TryDelete(path + ".tmp");
        }
    }

    static SavedQuizSession? TryRead(string path)
    {
        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text)) return null;
            var data = Json.Deserialize<SavedQuizSession>(text);
            if (!IsValid(data))
            {
                Log.Error($"Active quiz snapshot {Path.GetFileName(path)} is incomplete or invalid");
                return null;
            }
            return data;
        }
        catch (Exception ex)
        {
            Log.Error($"Active quiz snapshot {Path.GetFileName(path)} is corrupted", ex);
            return null;
        }
    }

    static bool IsValid(SavedQuizSession? s) =>
        s is not null
        && !string.IsNullOrEmpty(s.Id)
        && s.SavedAtUtcTicks > 0
        && s.StartedAtUtcTicks > 0
        && s.Quiz is not null
        && s.Quiz.Questions is { Count: > 0 }
        && s.Setup is not null
        && s.Rows is not null;

    static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not delete {path}", ex);
        }
    }
}

public sealed class SavedQuizSession
{
    public string Id { get; set; } = "";
    public long SavedAtUtcTicks { get; set; }
    public long StartedAtUtcTicks { get; set; }
    public bool Waiting { get; set; }
    public long? EndsAtUtcTicks { get; set; }
    public Quiz Quiz { get; set; } = null!;
    public QuizSetup Setup { get; set; } = null!;
    public List<string> Roster { get; set; } = new();
    public List<SavedQuizRow> Rows { get; set; } = new();
}

public sealed class SavedQuizRow
{
    public string SeatKey { get; set; } = "";
    public string PcName { get; set; } = "";
    public string? Mac { get; set; }
    public string? Seat { get; set; }
    public string? Name { get; set; }
    public bool Submitted { get; set; }
    public bool TimedOut { get; set; }
    public long? SubmittedAtUtcTicks { get; set; }
    public Dictionary<string, List<string>> Answers { get; set; } = new();
}
