using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

// The to-do list on the students' screens.
public sealed partial class TeacherController
{
    // ---------------------------------------------------------------- to-do list

    /// <summary>The list on the students' screens (null: none).</summary>
    public TodoSession? Todo { get => _todo; private set => Set(ref _todo, value); }
    TodoSession? _todo;

    /// <summary>A tick arrived or the list changed: what the to-do window shows is out of date.</summary>
    public event Action? TodoChanged;

    bool _todoDirty;

    /// <summary>A new list for <paramref name="targets"/> (the one shown before closes there).</summary>
    public async Task StartTodoAsync(string title, IReadOnlyList<string> lines, IReadOnlyList<StudentItem> targets)
    {
        if (Todo is not null) await StopTodoAsync();
        var todo = new TodoSession(Crypto.NewNonce(), title, TodoSession.Match(new List<TodoTask>(), lines), DateTime.Now);
        foreach (var t in targets) todo.Targets.Add(t);
        Todo = todo;
        SaveTodo();
        RefreshTodo();
        var sent = await Task.WhenAll(targets.Where(t => t.Online).Select(t => Send(t, MsgType.TodoStart, todo.PayloadFor(t))));
        int offline = targets.Count(t => !t.Online);
        Activity = L.T("أُرسلت قائمة المهام إلى {0} حاسوب", sent.Count(ok => ok)) + (offline > 0 ? L.T(" (و{0} غير متصل تصله عند الاتصال)", offline) : "");
        Log.Info($"To-do list '{title}' sent ({lines.Count} tasks) to {sent.Count(ok => ok)} PC(s), {offline} offline");
    }

    /// <summary>
    /// The teacher edited the list shown: same id, so each PC keeps the ticks of the tasks kept;
    /// <paramref name="add"/>: PCs that get it now too.
    /// </summary>
    public async Task UpdateTodoAsync(string title, IReadOnlyList<string> lines, IEnumerable<StudentItem> add)
    {
        if (Todo is not { } todo) return;
        todo.Title = title;
        todo.Tasks = TodoSession.Match(todo.Tasks, lines);
        var ids = new HashSet<string>(todo.Tasks.Select(t => t.Id));
        foreach (var done in todo.Done.Values) done.IntersectWith(ids);
        foreach (var t in add)
            if (todo.Targets.Add(t)) todo.LastProgress[t] = DateTime.Now;
        SaveTodo();
        RefreshTodo();
        var online = todo.Targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(t => Send(t, MsgType.TodoStart, todo.PayloadFor(t))));
        Activity = L.T("تم تحديث قائمة المهام على {0} حاسوب", online.Count);
        Log.Info($"To-do list '{title}' updated ({lines.Count} tasks)");
    }

    /// <summary>Closes the list on every PC (the ones offline close it when they reconnect).</summary>
    public async Task StopTodoAsync()
    {
        if (Todo is not { } todo) return;
        Todo = null;
        SaveTodo();
        foreach (var t in todo.Targets) t.SetTodo(0, 0, false, null, null);
        TodoChanged?.Invoke();
        await Task.WhenAll(todo.Targets.Where(t => t.Online).Select(t => Send(t, MsgType.TodoStop, new TodoStopPayload { Id = todo.Id })));
        Activity = L.T("تم إنهاء قائمة المهام");
    }

    void OnTodoProgress(StudentItem item, TodoProgressPayload p)
    {
        if (Todo is not { } todo || p.Id != todo.Id || !todo.Targets.Contains(item)) return;
        var ids = new HashSet<string>(todo.Tasks.Select(t => t.Id));
        int before = todo.DoneCount(item);
        todo.Done[item] = new HashSet<string>((p.Done ?? new List<string>()).Where(ids.Contains));
        if (todo.DoneCount(item) > before) todo.LastProgress[item] = DateTime.Now;
        _todoDirty = true;
        RefreshTodo();
    }

    /// <summary>
    /// Progress on each tile. A PC stands out when it is not finished and either ticked nothing new for
    /// <see cref="TeacherSettings.TodoStallMinutes"/>, or is 2 tasks or more behind most of the class (the median).
    /// </summary>
    public void RefreshTodo()
    {
        if (Todo is not { } todo)
        {
            TodoChanged?.Invoke();
            return;
        }
        if (_todoDirty) SaveTodo();
        int total = todo.Tasks.Count;
        var counts = todo.Targets.Where(t => t.Online).Select(todo.DoneCount).OrderBy(n => n).ToList();
        int median = counts.Count == 0 ? 0 : counts[counts.Count / 2];
        var stall = TimeSpan.FromMinutes(Math.Max(1, Settings.TodoStallMinutes));
        foreach (var t in todo.Targets)
        {
            int done = todo.DoneCount(t);
            bool moved = todo.LastProgress.TryGetValue(t, out var at);
            var idle = DateTime.Now - (moved ? at : todo.StartedAt);
            bool stalled = idle >= stall, late = median - done >= 2;
            bool behind = t.Online && total > 0 && done < total && (stalled || late);
            string? hint = !behind ? null : string.Join("\n", new[]
            {
                stalled ? (moved ? L.T("لم يتقدّم منذ ") : L.T("لم يُنجز أي مهمة منذ ")) + (int)idle.TotalMinutes + L.T(" دقيقة") : null,
                late ? L.T("متأخر عن القسم: أنجز {0} وأغلب التلاميذ {1}", done, median) : null,
            }.Where(x => x is not null));
            t.SetTodo(done, total, behind, hint, moved ? at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : null);
        }
        if (Settings.SortBy == StudentSort.Todo) Resort();
        TodoChanged?.Invoke();
    }

    void SaveTodo()
    {
        _todoDirty = false;
        Settings.ActiveTodo = Todo is not { } todo ? null : new ActiveTodo
        {
            Id = todo.Id, Title = todo.Title, Tasks = todo.Tasks, StartedAt = todo.StartedAt,
            Targets = todo.Targets.Select(t => t.SeatKey).ToList(),
            Done = todo.Done.ToDictionary(d => d.Key.SeatKey, d => d.Value.ToList()),
        };
        Settings.Save();
    }

    /// <summary>The teacher program restarted while a list was out: it carries on (the PCs still show it).</summary>
    void LoadTodo()
    {
        if (Settings.ActiveTodo is not { } saved || string.IsNullOrEmpty(saved.Id)) return;
        // An old lesson's list is not given back.
        if (DateTime.Now - saved.StartedAt > TimeSpan.FromHours(12))
        {
            Settings.ActiveTodo = null;
            return;
        }
        var todo = new TodoSession(saved.Id, saved.Title, saved.Tasks ?? new List<TodoTask>(), saved.StartedAt);
        foreach (var key in saved.Targets ?? new List<string>())
        {
            if (Students.FirstOrDefault(s => s.SeatKey == key) is not { } item) continue;
            todo.Targets.Add(item);
            if (saved.Done is not null && saved.Done.TryGetValue(key, out var done)) todo.Done[item] = new HashSet<string>(done);
            todo.LastProgress[item] = DateTime.Now; // the teacher's restart is not the student's delay
        }
        _todo = todo;
        RefreshTodo();
    }

    /// <summary>
    /// Each student's correction on their screen, as data (<see cref="QuizReviews"/>): nothing to draw here, and a few
    /// KB per PC for a quiz without pictures. Returns how many PCs received it.
    /// </summary>
    public async Task<int> SendCorrectionAsync(QuizSession quiz, IReadOnlyList<QuizRow> rows)
    {
        int sent = 0;
        foreach (var row in rows)
        {
            if (!row.Pc.Online) continue;
            try
            {
                var payload = QuizReviews.For(quiz, row);
                payload.CloseAfterMinutes = CorrectionMinutes;
                if (await Send(row.Pc, MsgType.QuizReview, payload)) sent++;
                Log.Info($"{row.Pc.PcLabel}: quiz correction sent ({payload.Questions.Count} questions, {payload.Images.Count} pictures, " +
                         $"{payload.Images.Values.Sum(p => p.Length) / 1024} KB of pictures)");
            }
            catch (Exception ex)
            {
                Log.Error($"{row.Pc.PcLabel}: quiz correction not sent", ex);
            }
        }
        Activity = L.T("تم إرسال التصحيح إلى {0} تلميذ", sent);
        return sent;
    }
}
