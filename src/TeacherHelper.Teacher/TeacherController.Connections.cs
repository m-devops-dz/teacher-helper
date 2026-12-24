using System.Diagnostics;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

// Students connecting and leaving, and the seats of multiseat PCs.
public sealed partial class TeacherController
{
    // ---------------------------------------------------------------- connections

    void OnSessionOpened(StudentSession s)
    {
        var hello = s.Hello;
        var mac = NormalizeMac(hello.Mac);
        var candidates = new List<StudentItem>();
        var item = FindSeat(mac, hello.PcName, hello.User, out var seat, candidates);
        if (item?.Session is { Closed: false } live && live != s && OtherSession(live.Hello, hello))
        {
            // Two seats of a multiseat PC signed in with the same Windows account: both would claim this tile and
            // push each other off every 2 s. The one already here stays; the other is told to wait (30 s retries).
            Log.Info($"{item.PcLabel}: session {hello.Session} uses the same account ({hello.User}) as session {live.Hello.Session}; turned away");
            item.Note = DuplicateNotePrefix + $" ({hello.User}): " +
                        L.T("اجعل لكل مقعد حساباً خاصاً به، وإلا يظهر مقعد واحد فقط.");
            item.DuplicateAt = DateTime.Now;
            _ = TurnAwayAsync(s);
            return;
        }
        if (item is null)
        {
            item = new StudentItem(hello.PcName, mac) { Seat = seat };
            Insert(item);
        }
        else
        {
            item.PcName = hello.PcName; // renamed PC: same MAC, new name
            item.Mac ??= mac;
        }
        ApplyClassNames(item);

        if (item.Session is { } old && old != s)
        {
            Log.Info($"{item.PcLabel}: new connection from {hello.User} replaces the one from {old.Hello.User}");
            old.Close();
        }
        if (candidates.Count > 0 && !string.IsNullOrWhiteSpace(hello.User))
            SeatQuestionAsked?.Invoke(new SeatQuestion(s, item, hello.User.Trim(), item.User, item.LastSeen, candidates));
        item.Session = s;
        item.Ip = s.RemoteIp.ToString();
        item.User = hello.User;
        item.Version = hello.Version;
        item.Admin = hello.Admin;
        item.AdminKeyId = hello.AdminKeyId;
        item.Note = null;
        item.WrongPasswordAt = null;
        item.SeatStopped = false; // the agent reports it within 10 s (activity)
        CheckUpgrade(item);
        item.LastSeen = DateTime.Now;
        item.ApplyState(hello.State);
        item.Online = true;
        CheckFreez(item, hello.State);
        Remember(item);
        Reposition(item);
        RefreshStatus();
        Quiz?.RowFor(item)?.Refresh();

        _ = ReapplyAsync(item, hello.State);
    }

    void OnWrongPassword(HelloPayload? hello, System.Net.IPAddress ip)
    {
        var mac = NormalizeMac(hello?.Mac);
        var name = string.IsNullOrWhiteSpace(hello?.PcName) ? ip.ToString() : hello!.PcName;
        var item = (mac is null ? null : Students.FirstOrDefault(x => x.Mac == mac && SameUser(x.Seat, hello?.User))) ?? Find(mac, name);
        if (item is null)
        {
            item = new StudentItem(name, mac);
            Insert(item);
        }
        if (item.Online) return; // another connection of the same PC is fine (should not happen)
        item.Ip = ip.ToString();
        if (!string.IsNullOrEmpty(hello?.Version)) item.Version = hello!.Version;
        if (!string.IsNullOrEmpty(hello?.User)) item.User = hello!.User;
        item.LastSeen = DateTime.Now;
        item.WrongPasswordAt = DateTime.Now;
        item.Note = WrongPasswordNote;
        RefreshStatus();
    }

    void ExpireWrongPasswords()
    {
        foreach (var item in Students.Where(s => s.WrongPasswordAt is { } at && DateTime.Now - at > WrongPasswordExpiry))
        {
            item.WrongPasswordAt = null;
            if (item.Note == WrongPasswordNote) item.Note = null;
        }
        // The seat with the same account retries every 30 s: no try for a while means it is gone.
        foreach (var item in Students.Where(s => s.DuplicateAt is { } at && DateTime.Now - at > WrongPasswordExpiry))
        {
            item.DuplicateAt = null;
            if (item.Note?.StartsWith(DuplicateNotePrefix) == true) item.Note = null;
        }
    }

    /// <summary>
    /// The MAC address identifies a PC; the name is only used for PCs saved before MACs were recorded
    /// (two cloned PCs with the same name stay two tiles).
    /// </summary>
    StudentItem? Find(string? mac, string pcName) =>
        (mac is null ? null : Students.FirstOrDefault(x => x.Mac == mac))
        ?? Students.FirstOrDefault(x => (x.Mac is null || mac is null) && x.PcName.Equals(pcName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Like <see cref="Find"/>, but a multiseat PC (one computer, several screens and keyboards, one Windows user per
    /// seat, all with the same MAC) gets one tile per seat. A PC becomes multiseat when a second user connects while
    /// the first one is still connected; from then on each user of that MAC is a seat of its own.
    /// A seat tile stands for a screen, not for a user: another user signing in on a seat takes a seat tile of that PC
    /// that is offline (its user signed out) and keeps its name, group students and place on the room plan. Only when
    /// every seat tile is in use does a new one appear, so a PC has as many tiles as seats used at the same time.
    /// Returns null when a new tile is needed, with <paramref name="seat"/> the seat to give it.
    /// </summary>
    StudentItem? FindSeat(string? mac, string pcName, string? user, out string? seat, List<StudentItem> candidates)
    {
        seat = null;
        user = string.IsNullOrWhiteSpace(user) ? null : user!.Trim();
        var same = mac is null || user is null ? new List<StudentItem>() : Students.Where(x => x.Mac == mac).ToList();
        if (same.Count == 0) return Find(mac, pcName);

        // A seat tile now used by someone else is not this user's any more (they sit at another screen now).
        var free = same.Where(x => !x.Online || SameUser(x.User, user)).ToList();
        var mine = free.FirstOrDefault(x => SameUser(x.Seat, user))
                   ?? free.FirstOrDefault(x => x.Seat is not null && SameUser(x.User, user));
        if (mine is not null) return mine;

        // The teacher said which screen this user is on (the connection was moved there).
        if (_seatPins.TryGetValue(PinKey(mac!, user!), out var pin))
        {
            _seatPins.Remove(PinKey(mac!, user!));
            if (pin is null)
            {
                seat = NewSeatName(same, user!);
                return null;
            }
            if (Students.Contains(pin) && !pin.Online)
            {
                if (pin.Seat is null) MakeSeat(pin, string.IsNullOrWhiteSpace(pin.User) ? user! : pin.User!.Trim());
                return pin;
            }
        }

        var whole = same.FirstOrDefault(x => x.Seat is null);
        if (whole is not null)
        {
            if (whole.Online && !string.IsNullOrWhiteSpace(whole.User) && !SameUser(whole.User, user))
            {
                // Another user is already connected from this PC: multiseat. The tile it had becomes that user's seat.
                MakeSeat(whole, whole.User!.Trim());
            }
            else
            {
                if (same.Any(x => x.Seat is not null))
                {
                    // Multiseat PC: a guess, the teacher is asked. The tile is named after the user last seen on it.
                    candidates.Add(whole);
                    candidates.AddRange(Spares(same));
                    MakeSeat(whole, string.IsNullOrWhiteSpace(whole.User) ? user! : whole.User!.Trim());
                }
                return whole;
            }
        }

        // Another user on a seat whose user signed out: that seat's tile (the one seen last, usually the screen just
        // signed out of). It may be another screen, though: the teacher is asked.
        var spares = Spares(same);
        if (spares.Count > 0)
        {
            Log.Info($"{spares[0].PcLabel}: {user} signed in on a free seat (last user {spares[0].User}), asking the teacher");
            candidates.AddRange(spares);
            return spares[0];
        }

        // Every seat is in use: certainly another screen.
        seat = NewSeatName(same, user!);
        return null;
    }

    /// <summary>Offline seat tiles of a PC, last seen first. Not one in the running quiz: its answers belong to the student who sat there.</summary>
    List<StudentItem> Spares(List<StudentItem> same) =>
        same.Where(x => x.Seat is not null && !x.Online && x.DuplicateAt is null && Quiz?.RowFor(x) is null)
            .OrderByDescending(x => x.LastSeen ?? DateTime.MinValue).ToList();

    /// <summary>A seat name that differs from the others (this user's old seat may be in use by someone else now).</summary>
    static string NewSeatName(List<StudentItem> same, string user)
    {
        var name = user;
        for (int n = 2; same.Any(x => SameUser(x.Seat, name)); n++) name = user + " (" + n + ")";
        return name;
    }

    // ---- multiseat: which screen is a new user on? The guess is used at once, the teacher's answer moves it.

    /// <summary>The teacher's answer for the next connection of a user ("MAC|user"); null = a new screen.</summary>
    readonly Dictionary<string, StudentItem?> _seatPins = new();

    static string PinKey(string mac, string user) => mac + "|" + user.Trim().ToUpperInvariant();

    /// <summary>A student sent files to the teacher (student, folder saved into, saved file paths).</summary>
    public event Action<StudentItem, string, List<string>>? StudentFilesReceived;

    public bool AnyStudentSentFiles => Students.Any(s => s.HasSentFiles);

    public string SentFilesSummary
    {
        get
        {
            int sent = Students.Count(s => s.HasSentFiles);
            if (sent == 0) return "";
            int total = Students.Count(s => s.Online || s.HasSentFiles);
            return L.T("أرسل الملفات: {0} من {1}", sent, total);
        }
    }

    public bool AllowStudentFiles
    {
        get => Settings.AllowStudentFiles;
        set
        {
            if (Settings.AllowStudentFiles == value) return;
            Settings.AllowStudentFiles = value;
            Settings.Save();
            Raise(nameof(AllowStudentFiles));
            Activity = value ? L.T("استقبال ملفات التلاميذ: مفعّل") : L.T("استقبال ملفات التلاميذ: متوقف");
        }
    }

    static string TodayFolderName => DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public void OpenStudentFilesFolder(StudentItem? student = null)
    {
        var baseDir = Settings.EffectiveStudentFilesFolder;
        var todayDir = Path.Combine(baseDir, TodayFolderName);
        var target = baseDir;
        if (student is not null)
        {
            var safe = SafeFolderName(student.DisplayName);
            var subToday = Path.Combine(todayDir, safe);
            var subBase = Path.Combine(baseDir, safe);
            if (Directory.Exists(subToday)) target = subToday;
            else if (Directory.Exists(subBase)) target = subBase;
            else if (Directory.Exists(todayDir)) target = todayDir;
        }
        else if (Directory.Exists(todayDir))
        {
            target = todayDir;
        }
        Directory.CreateDirectory(target);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
    }

    public void ClearAllSentFiles()
    {
        foreach (var s in Students) s.ClearSentFiles();
        Raise(nameof(AnyStudentSentFiles), nameof(SentFilesSummary));
        Activity = L.T("تم مسح علامات إرسال الملفات");
    }

    /// <summary>A new user on a multiseat PC was put on a guessed seat: ask the teacher which screen it is.</summary>
    internal event Action<SeatQuestion>? SeatQuestionAsked;

    /// <summary>
    /// The teacher's answer (<paramref name="chosen"/> null = another screen, a new seat). A different seat than the
    /// guess: the guessed tile gets back its user, and the connection is closed so the agent comes back (in a second
    /// or two) with its real state onto the right tile.
    /// </summary>
    internal void AnswerSeat(SeatQuestion q, StudentItem? chosen)
    {
        if (q.Session.Closed || q.Provisional.Session != q.Session || chosen == q.Provisional) return;
        Log.Info($"{q.Provisional.PcLabel}: the teacher put {q.User} on {(chosen is null ? "a new seat" : chosen.PcLabel)}");
        _seatPins[PinKey(q.Provisional.Mac!, q.User)] = chosen;
        Detach(q.Provisional);
        q.Provisional.User = q.PreviousUser;
        q.Provisional.LastSeen = q.PreviousSeen;
        Remember(q.Provisional);
        q.Session.Close();
    }

    static string DuplicateNotePrefix => L.T("مقعدان على هذا الحاسوب يستعملان نفس حساب ويندوز");

    /// <summary>Another Windows session than the connection already open (0 = an agent before 1.3.8: unknown).</summary>
    static bool OtherSession(HelloPayload a, HelloPayload b) => a.Session != 0 && b.Session != 0 && a.Session != b.Session;

    static async Task TurnAwayAsync(StudentSession s)
    {
        try { await s.SendAsync(MsgType.Duplicate); }
        finally { s.Close(); }
    }

    static bool SameUser(string? a, string? b) =>
        a is not null && b is not null && a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The whole-PC tile becomes one seat; the group students sitting at that PC follow it.</summary>
    void MakeSeat(StudentItem item, string seat)
    {
        var oldKey = item.SeatKey;
        var known = Settings.Students.FirstOrDefault(k => Same(k, item));
        item.Seat = seat;
        if (known is not null) known.Seat = seat;
        foreach (var student in Settings.Classes.SelectMany(c => c.Students).Where(s => s.Seat == oldKey))
            student.Seat = item.SeatKey;
        Log.Info($"{item.PcName} ({item.Mac}) is a multiseat PC: seat {seat}");
        Settings.Save();
        ApplyClassNames(item);
    }

    static string? NormalizeMac(string? mac)
    {
        var m = (mac ?? "").Trim().ToUpperInvariant().Replace(':', '-');
        return m.Replace("-", "").Trim('0').Length == 0 ? null : m;
    }

    static bool Same(KnownStudent k, StudentItem item) =>
        k.Mac is not null && item.Mac is not null
            ? k.Mac == item.Mac && string.Equals(k.Seat, item.Seat, StringComparison.OrdinalIgnoreCase)
            : k.PcName.Equals(item.PcName, StringComparison.OrdinalIgnoreCase);

    /// <summary>A PC that rebooted or lost Wi-Fi gets back the lock / screen share it should have.</summary>
    async Task ReapplyAsync(StudentItem item, StudentState state)
    {
        if (IsSharing && item.DesiredViewing)
            await SendShareAsync(item);
        else if (state.Viewing || state.ShareClosed)
            await Send(item, MsgType.ShareStop);

        if (item.DesiredLocked && !state.Locked)
            await SendLockAsync(item);
        else if (!item.DesiredLocked && state.Locked)
            await Send(item, MsgType.Unlock);

        await SendRestrictionsAsync(item);
        if (Settings.Thumbnails) await SendThumbStartAsync(item);
        if (AnyStudentSentFiles) item.SetShowPendingFiles(true);

        foreach (var offer in item.PendingFiles.Values.ToList())
            await SendOfferAsync(item, offer);
        if (item.PendingUpgrade is { } upgrade)
        {
            if (OtherSeatUpgrading(item)) item.Progress = OtherSeatText;
            else await SendUpgradeAsync(item, upgrade);
        }
        if (RegisterId is not null && _registerTargets.Contains(item)) await SendRegisterAsync(item);
        if (Results is { } results && results.Targets.Contains(item) && CanTakeResults(item))
            await Send(item, MsgType.ResultsStart, results.Payload);
        _ = PreloadLockImageAsync(item);

        // The to-do list: given back after a reboot with what was ticked; an ended or replaced one closes.
        if (Todo is { } todo && todo.Targets.Contains(item))
        {
            if (state.TodoId != todo.Id) await Send(item, MsgType.TodoStart, todo.PayloadFor(item));
        }
        else if (state.TodoId is { } oldTodo)
            await Send(item, MsgType.TodoStop, new TodoStopPayload { Id = oldTodo });

        // A seat of a multiseat PC that is taking the quiz, seen for the first time (or split from the PC's tile
        // during the quiz): the teacher sent the quiz to that PC, so this seat gets it too.
        if (Quiz is { } q && QuizRowFor(q, item) is { } seatRow) TakeReportedName(q, seatRow, state);

        // Off the Wi-Fi when the quiz ended: its answers come in first (the PC sends them again on connecting and keeps
        // them until confirmed), then the quiz closes there too.
        if (state.QuizId is { } shown && shown != Quiz?.Id && _endedQuizzes.Any(e => e.Id == shown))
            await Send(item, MsgType.QuizStop, new QuizSubmitPayload { QuizId = shown });

        // Taken out of the quiz while it was off: the quiz still shown there closes.
        if (Quiz is { } current && state.QuizId == current.Id && current.RowFor(item) is null)
            await Send(item, MsgType.QuizStop, new QuizSubmitPayload { QuizId = current.Id });

        // Rebooted during the quiz: give it back with the answers already given.
        if (Quiz is { } quiz && quiz.RowFor(item) is { Submitted: false } row)
        {
            if (state.QuizId != quiz.Id) await SendQuizStart(quiz, row);
            // Started by the teacher while this PC was off the Wi-Fi.
            else if (!quiz.Waiting && state.QuizWaiting) await SendQuizBegin(quiz, item);
            // Only the Wi-Fi dropped: time may have been added meanwhile.
            else if (quiz.EndsAt is not null) await Send(item, MsgType.QuizTime, new QuizTimePayload { QuizId = quiz.Id, SecondsLeft = quiz.SecondsLeft });
        }
    }

    void OnSessionClosed(StudentSession s)
    {
        var item = Students.FirstOrDefault(x => x.Session == s);
        if (item is null) return;
        Detach(item);
        item.LastSeen = DateTime.Now;
        Remember(item);
    }

    void Detach(StudentItem item)
    {
        item.Session = null;
        item.Online = false;
        if (_viewWindow?.Item == item)
        {
            _viewer.Stop();
            if (_exhibit == item) _ = StopShareAsync();
        }
        Quiz?.RowFor(item)?.Refresh();
        RefreshStatus();
    }

    void OnMessage(StudentSession s, Envelope env)
    {
        var item = Students.FirstOrDefault(x => x.Session == s);
        if (item is null) return;
        try
        {
            switch (env.T)
            {
                case MsgType.Status:
                    var reported = env.Data<StudentState>();
                    item.ApplyState(reported);
                    CheckFreez(item, reported);
                    if (Quiz is { } syncQuiz && QuizRowFor(syncQuiz, item) is { } syncRow)
                    {
                        TakeReportedName(syncQuiz, syncRow, reported);
                        CheckQuizSync(syncQuiz, syncRow);
                    }
                    RefreshStatus();
                    if (Settings.SortBy == StudentSort.State) Reposition(item);
                    break;
                case MsgType.HelpRequest:
                    OnHelp(item, env.Data<HelpPayload>().Raised);
                    break;
                case MsgType.Activity:
                    var activity = env.Data<ActivityPayload>();
                    item.IdleSeconds = activity.IdleSeconds;
                    var app = item.AppName;
                    item.ForegroundApp = activity.ForegroundApp;
                    item.SeatStopped = activity.Disconnected;
                    if (app != item.AppName)
                    {
                        RefreshHighlights();
                        if (Settings.SortBy == StudentSort.App) Reposition(item);
                    }
                    break;
                case MsgType.WifiNetworks:
                    WifiNetworksReceived?.Invoke(item, env.Data<WifiNetworksPayload>().Networks ?? new List<WifiNetwork>());
                    break;
                case MsgType.WifiEvent:
                    OnWifiEvent(item, env.Data<WifiEventPayload>());
                    break;
                case MsgType.Result:
                    var r = env.Data<ResultPayload>();
                    if (r.Command == MsgType.Input)
                    {
                        if (_viewWindow?.Item == item) _viewWindow.OnControlAnswer(r.Ok, r.Message);
                        break;
                    }
                    if (!r.Ok && r.Command == MsgType.ViewStart && _viewWindow?.Item == item)
                    {
                        _viewer.Stop();
                        _viewWindow.OnEnded(r.Message ?? L.T("تعذر عرض شاشة التلميذ"));
                    }
                    if (r.Command == MsgType.Upgrade) OnUpgradeResult(item, r);
                    if (r.Command == MsgType.FreezInstall) OnFreezInstallResult(item, r);
                    if (!r.Ok) item.Note = r.Message;
                    else if (r.Command is MsgType.ShareStart or MsgType.AdminRun or MsgType.Resolution) item.Note = r.Message;
                    break;
                case MsgType.NetTestResult:
                    NetTestResultReceived?.Invoke(item, env.Data<NetTestResultPayload>());
                    break;
                case MsgType.Thumbnail:
                    if (Settings.Thumbnails) item.Thumbnail = QuizImages.Decode(env.Data<ThumbnailPayload>().Data);
                    break;
                case MsgType.FileProgress:
                    OnFileProgress(item, env.Data<FileProgressPayload>());
                    break;
                case MsgType.StudentFileSend:
                    _ = OnStudentFileSendAsync(item, env.Data<StudentFileSendPayload>());
                    break;
                case MsgType.RegisterNames:
                    OnRegisterNames(item, env.Data<RegisterNamesPayload>());
                    break;
                case MsgType.TodoProgress:
                    OnTodoProgress(item, env.Data<TodoProgressPayload>());
                    break;
                case MsgType.ResultsRequest:
                    _ = OnResultsRequestAsync(item, env.Data<ResultsRequestPayload>());
                    break;
                case MsgType.QuizName:
                    var name = env.Data<QuizNamePayload>();
                    AckQuiz(item, name.QuizId, name.Seq);
                    if (QuizFor(name.QuizId, item, "name") is { } q1 && QuizRowFor(q1, item) is { } nameRow)
                    {
                        nameRow.Name = name.Name.Trim();
                        q1.Report.Changed(nameRow);
                        if (q1 == Quiz) _quizDirty = true;
                        OnQuizName(q1, nameRow);
                    }
                    else Log.Info($"{item.PcLabel}: quiz name '{name.Name}' for no quiz row of this PC (quiz {name.QuizId})");
                    break;
                case MsgType.QuizAt:
                    var at = env.Data<QuizAtPayload>();
                    if (QuizFor(at.QuizId, item, "position") is { } qAt && QuizRowFor(qAt, item) is { Submitted: false } atRow)
                        atRow.SetCurrent(at.QuestionId);
                    break;
                case MsgType.QuizAnswer:
                    var answer = env.Data<QuizAnswerPayload>();
                    AckQuiz(item, answer.QuizId, answer.Seq);
                    if (QuizFor(answer.QuizId, item, "answer") is { } q2 && QuizRowFor(q2, item) is { } answerRow && answerRow.IsNewest(answer.QuestionId, answer.Seq))
                    {
                        q2.Answer(answerRow, answer.QuestionId,
                            answer.AnswerIds ?? (answer.AnswerId.Length > 0 ? new List<string> { answer.AnswerId } : new List<string>()));
                        q2.Report.Changed(answerRow);
                        if (q2 == Quiz) _quizDirty = true;
                    }
                    break;
                case MsgType.QuizSubmit:
                    var submit = env.Data<QuizSubmitPayload>();
                    AckQuiz(item, submit.QuizId, submit.Seq);
                    if (QuizFor(submit.QuizId, item, "hand-in") is { } q3 && QuizRowFor(q3, item) is { } doneRow)
                    {
                        doneRow.TimedOut = submit.TimeUp;
                        if (!doneRow.Submitted) doneRow.SubmittedAt = DateTime.Now; // not again when resent after a Wi-Fi drop
                        doneRow.Submitted = true;
                        q3.Report.Changed(doneRow);
                        if (q3 == Quiz) _quizDirty = true;
                        if (q3.Quiz.ShowScore && q3 == Quiz)
                            _ = Send(item, MsgType.QuizScore, new QuizScorePayload
                            {
                                QuizId = q3.Id, Score = (int)doneRow.Score, Total = (int)doneRow.OutOf, Points = doneRow.Score, OutOf = doneRow.OutOf,
                            });
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Bad message {env.T} from {item.PcName}", ex);
        }
    }

    static Task<bool> Send(StudentItem item, string type, object? payload = null) =>
        item.Session?.SendAsync(type, payload) ?? Task.FromResult(false);

    void Insert(StudentItem item)
    {
        var order = StudentSort.For(Settings.SortBy, Settings.SortDescending);
        int i = 0;
        while (i < Students.Count && order.Compare(Students[i], item) < 0) i++;
        Students.Insert(i, item);
        Raise(nameof(CountText));
    }

    /// <summary>Moves (rather than remove + insert) so the tile keeps its selection.</summary>
    void Reposition(StudentItem item)
    {
        var order = StudentSort.For(Settings.SortBy, Settings.SortDescending);
        int from = Students.IndexOf(item), to = 0;
        for (int i = 0; i < Students.Count; i++)
            if (i != from && order.Compare(Students[i], item) < 0) to++;
        if (from >= 0 && from != to) Students.Move(from, to);
    }

    void Resort()
    {
        var sorted = Students.OrderBy(x => x, StudentSort.For(Settings.SortBy, Settings.SortDescending)).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            int from = Students.IndexOf(sorted[i]);
            if (from != i) Students.Move(from, i);
        }
    }

    void Remember(StudentItem item)
    {
        var known = Settings.Students.FirstOrDefault(k => Same(k, item));
        if (known is null)
        {
            known = new KnownStudent();
            Settings.Students.Add(known);
        }
        known.PcName = item.PcName;
        known.Mac = item.Mac;
        known.Seat = item.Seat;
        known.Alias = item.Alias;
        known.LastIp = item.Ip;
        known.LastUser = item.User;
        known.LastSeen = item.LastSeen;
        known.RoomX = item.RoomX;
        known.RoomY = item.RoomY;
        Settings.Save();
    }
}

/// <summary>A new user on a multiseat PC, put on a guessed seat (<see cref="Provisional"/>) until the teacher answers.</summary>
sealed class SeatQuestion
{
    public SeatQuestion(StudentSession session, StudentItem provisional, string user, string? previousUser,
                        DateTime? previousSeen, IReadOnlyList<StudentItem> candidates)
    {
        Session = session;
        Provisional = provisional;
        User = user;
        PreviousUser = previousUser;
        PreviousSeen = previousSeen;
        Candidates = candidates;
    }

    public StudentSession Session { get; }
    public StudentItem Provisional { get; }
    public string User { get; }

    /// <summary>The guessed tile's user and last-seen time before, given back when the teacher picks another seat.</summary>
    public string? PreviousUser { get; }
    public DateTime? PreviousSeen { get; }

    /// <summary>The offline seats of that PC this user may be on (the guess first).</summary>
    public IReadOnlyList<StudentItem> Candidates { get; }
}
