using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>A to-do list the teacher keeps under a name, picked again in a click.</summary>
public sealed class SavedTodo
{
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public List<string> Tasks { get; set; } = new();

    [System.Web.Script.Serialization.ScriptIgnore]
    public string Label => L.Iso(Name) + "   (" + Tasks.Count + ")";
}

/// <summary>The list on the students' screens, as saved in the settings (a teacher restart keeps it and its ticks).</summary>
public sealed class ActiveTodo
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public List<TodoTask> Tasks { get; set; } = new();
    public DateTime StartedAt { get; set; }

    /// <summary>Seat keys (<see cref="StudentItem.SeatKey"/>) the list was sent to.</summary>
    public List<string> Targets { get; set; } = new();

    /// <summary>Seat key → ids of the tasks ticked there.</summary>
    public Dictionary<string, List<string>> Done { get; set; } = new();
}

/// <summary>The list in progress: who has it, what each PC ticked and when it last moved on.</summary>
public sealed class TodoSession
{
    public TodoSession(string id, string title, List<TodoTask> tasks, DateTime startedAt)
    {
        Id = id;
        Title = title;
        Tasks = tasks;
        StartedAt = startedAt;
    }

    public string Id { get; }
    public string Title { get; set; }
    public List<TodoTask> Tasks { get; set; }
    public DateTime StartedAt { get; }

    public HashSet<StudentItem> Targets { get; } = new();
    public Dictionary<StudentItem, HashSet<string>> Done { get; } = new();

    /// <summary>Last time the PC ticked one more task (the list's start until then).</summary>
    public Dictionary<StudentItem, DateTime> LastProgress { get; } = new();

    public int DoneCount(StudentItem item) =>
        Done.TryGetValue(item, out var done) ? Tasks.Count(t => done.Contains(t.Id)) : 0;

    public TodoStartPayload PayloadFor(StudentItem item) => new()
    {
        Id = Id, Title = Title, Tasks = Tasks.Select(t => new TodoTask { Id = t.Id, Text = t.Text }).ToList(),
        Done = Done.TryGetValue(item, out var done) ? done.ToList() : new List<string>(),
    };

    /// <summary>
    /// The teacher's edited lines as tasks: a line kept as it was keeps its id (and its ticks); a line changed in
    /// place takes the id of the line that was there, so fixing a typo does not untick it.
    /// </summary>
    public static List<TodoTask> Match(IReadOnlyList<TodoTask> old, IReadOnlyList<string> lines)
    {
        var free = old.ToList();
        var result = new TodoTask?[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            var same = free.FirstOrDefault(t => t.Text == lines[i]);
            if (same is null) continue;
            free.Remove(same);
            result[i] = new TodoTask { Id = same.Id, Text = lines[i] };
        }
        for (int i = 0; i < lines.Count; i++)
        {
            if (result[i] is not null) continue;
            var there = i < old.Count && free.Contains(old[i]) ? old[i] : null;
            if (there is not null) free.Remove(there);
            result[i] = new TodoTask { Id = there?.Id ?? Crypto.NewNonce(), Text = lines[i] };
        }
        return result.Select(t => t!).ToList();
    }

    /// <summary>Lines of a text box: trimmed, empty ones dropped.</summary>
    public static List<string> Lines(string text) =>
        (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
}
