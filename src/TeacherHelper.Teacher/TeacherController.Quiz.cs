using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

// Running a quiz, and handing out the quiz reports later.
public sealed partial class TeacherController
{
    // ---------------------------------------------------------------- quiz

    public async Task StartQuizAsync(Quiz quiz, QuizSetup setup, IReadOnlyList<StudentItem> targets)
    {
        if (Quiz is not null) await StopQuizAsync();
        var session = new QuizSession(quiz, setup);
        session.Report.Pictures = Settings.QuizReportPictures;
        _quizSyncs.Clear();
        _askedMoves.Clear();
        foreach (var t in targets) session.AddRow(t);
        Quiz = session;
        Raise(nameof(Quiz));
        _quizSaveTimer.Start();
        SaveQuizAsync();
        var online = targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(t => SendQuizStart(session, session.RowFor(t)!)));
        Activity = L.T("تم إرسال الاختبار إلى {0} حاسوب", online.Count) + (session.Waiting ? L.T(" (ينتظر كتابة الأسماء ثم البدء)") : "");
    }

    /// <summary>The teacher starts a quiz that waited for the names: the questions show and the clock starts everywhere.</summary>
    public async Task BeginQuizAsync()
    {
        if (Quiz is not { } quiz || !quiz.Waiting) return;
        quiz.Begin();
        SaveQuizAsync();
        _quizSyncs.Clear();
        var rows = quiz.Rows.Where(r => r.Pc.Online && !r.Submitted).ToList();
        Log.Info($"Quiz '{quiz.Quiz.Title}' started by the teacher: {quiz.Rows.Count(r => r.Name is not null)} of {quiz.Rows.Count} names typed");
        await Task.WhenAll(rows.Select(r => SendQuizBegin(quiz, r.Pc)));
        Activity = L.T("بدأ الاختبار عند {0} حاسوب", rows.Count);
    }

    Task<bool> SendQuizBegin(QuizSession quiz, StudentItem item) =>
        Send(item, MsgType.QuizBegin, new QuizTimePayload { QuizId = quiz.Id, SecondsLeft = quiz.SecondsLeft });

    /// <summary>
    /// The quiz to one PC. That PC's state sent before it got the quiz may still be on the way (slow Wi-Fi): it must
    /// not look like a missed quiz, sent once more, which would bring the student back to the name page.
    /// </summary>
    Task<bool> SendQuizStart(QuizSession quiz, QuizRow row, bool reset = false)
    {
        _quizSyncs[row.Pc] = new QuizSync { At = DateTime.Now + QuizStartGrace };
        return Send(row.Pc, MsgType.QuizStart, quiz.PayloadFor(row, reset));
    }

    static readonly TimeSpan QuizStartGrace = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The row of a PC in that quiz. A seat of a multiseat PC taking the quiz that has none yet (its tile was split
    /// from the PC's during the quiz) gets one: the teacher sent the quiz to that PC. Its messages can arrive before
    /// the connection is set up (<see cref="ReapplyAsync"/>), and were lost: an empty name with the answers there.
    /// </summary>
    QuizRow? QuizRowFor(QuizSession quiz, StudentItem item)
    {
        if (quiz.RowFor(item) is { } row) return row;
        if (quiz != Quiz || item.Mac is null || !quiz.Rows.Any(r => r.Pc.Mac == item.Mac)) return null;
        Log.Info($"{item.PcLabel}: new seat of a PC taking the quiz; quiz sent to it too");
        row = quiz.AddRow(item);
        quiz.Report.Changed(row);
        _quizDirty = true;
        return row;
    }

    /// <summary>The name the PC shows in its state: a name message lost on the way still reaches the results.</summary>
    void TakeReportedName(QuizSession quiz, QuizRow row, StudentState state)
    {
        if (row.Name is not null || state.QuizId != quiz.Id || string.IsNullOrWhiteSpace(state.QuizName)) return;
        if (DateTime.Now - row.ResetAt < QuizStartGrace) return; // the old name, from before "start over"
        row.Name = state.QuizName!.Trim();
        quiz.Report.Changed(row);
        if (quiz == Quiz) _quizDirty = true;
        Log.Info($"{row.Pc.PcLabel}: quiz name taken from the PC's state (the name message did not arrive)");
        OnQuizName(quiz, row);
    }

    /// <summary>Pairs (left PC, new PC) already asked about: the teacher is asked once.</summary>
    readonly HashSet<Tuple<QuizRow, QuizRow>> _askedMoves = new();

    /// <summary>
    /// A name came in. The same name on another PC that has not handed in: most likely that PC stopped working and the
    /// student sat at an empty one. The teacher confirms (a student may also have picked a classmate's name by mistake),
    /// then the answers go to the new PC, the student goes on there with the time left, and the old PC leaves the quiz.
    /// Otherwise both rows show "اسم مكرر".
    /// </summary>
    void OnQuizName(QuizSession quiz, QuizRow row)
    {
        quiz.MarkDuplicates();
        if (!row.Duplicate || quiz != Quiz) return;
        if (quiz.MovedFrom(row) is not { } from)
        {
            Activity = L.T("تنبيه: الاسم «{0}» مكرر في الاختبار ({1})", row.Name, row.Pc.PcLabel);
            return;
        }
        if (!_askedMoves.Add(Tuple.Create(from, row))) return;
        Log.Info($"{row.Pc.PcLabel}: quiz name already on {from.Pc.PcLabel} ({from.Answers.Count} answers, {(from.Pc.Online ? "online" : "offline")}): asking the teacher");
        _ui.BeginInvoke(new Action(async () =>
        {
            var state = from.Pc.Online ? L.T("متصل") : L.T("غير متصل");
            bool move = Dialogs.Confirm(
                L.T("«{0}» اختار اسمه على {1}، وهذا الاسم موجود أيضاً على {2} ({3}، أجاب عن {4} سؤال).\n\n", row.Name, row.Pc.PcLabel, from.Pc.PcLabel, state, from.Answers.Count) +
                L.T("هل انتقل التلميذ من {0} إلى {1} (توقف الحاسوب)؟\n\n", from.Pc.PcLabel, row.Pc.PcLabel) +
                L.T("نعم: تنتقل إجاباته إلى {0} ويكمل الاختبار هناك بالوقت المتبقي، ويُغلق الاختبار على {1}.\n", row.Pc.PcLabel, from.Pc.PcLabel) +
                L.T("لا: يبقى الحاسوبان في النتائج، مع تنبيه «اسم مكرر» (يمكنك «من البداية» لتصحيح الاسم)."));
            // Things may have changed while the question was shown.
            if (!move || Quiz != quiz || !quiz.Rows.Contains(from) || !quiz.Rows.Contains(row) || from.Submitted || row.Submitted
                || from.Name is null || row.Name is null || !QuizNames.Same(from.Name, row.Name)) return;
            quiz.Move(from, row);
            quiz.Report.Changed(row);
            SaveQuizAsync();
            _quizSyncs.Remove(from.Pc);
            Log.Info($"Quiz moved from {from.Pc.PcLabel} to {row.Pc.PcLabel} ({row.Answers.Count} answers) by the teacher");
            Activity = L.T("انتقل «{0}» من {1} إلى {2} مع إجاباته", row.Name, from.Pc.PcLabel, row.Pc.PcLabel);
            if (from.Pc.Online) await Send(from.Pc, MsgType.QuizStop, new QuizSubmitPayload { QuizId = quiz.Id });
            await SendQuizStart(quiz, row);
        }));
    }

    /// <summary>Sends the quiz again to one PC: keeps the answers (the name can be corrected), or starts over.</summary>
    public Task<bool> ResendQuizAsync(QuizRow row, bool reset)
    {
        if (Quiz is null) return Task.FromResult(false);
        if (reset) Quiz.Reset(row);
        else
        {
            row.Submitted = false;
            row.TimedOut = false;
        }
        Quiz.Report.Changed(row);
        SaveQuizAsync();
        return SendQuizStart(Quiz, row, reset);
    }

    /// <summary>
    /// Takes PCs that are not connected out of the quiz (absent, broken, not in this lesson): they leave the results
    /// and the report, and if one comes back its quiz closes.
    /// </summary>
    public int RemoveOfflineFromQuiz(IEnumerable<QuizRow> rows)
    {
        if (Quiz is not { } quiz) return 0;
        int removed = 0;
        foreach (var row in rows.Where(r => !r.Pc.Online).ToList())
        {
            quiz.RemoveRow(row);
            Log.Info($"{row.Pc.PcLabel}: taken out of the quiz (not connected)");
            removed++;
        }
        if (removed > 0)
        {
            SaveQuizAsync();
            Activity = L.T("تم حذف {0} حاسوب غير متصل من الاختبار", removed);
        }
        return removed;
    }

    /// <summary>Text size on the student PCs, changed during the quiz (also for those that join later).</summary>
    public async Task SetQuizFontAsync(int percent)
    {
        if (Quiz is not { } quiz) return;
        quiz.Setup.FontPercent = percent;
        Settings.LastQuizSetup.FontPercent = percent;
        Settings.Save();
        SaveQuizAsync();
        var font = new QuizFontPayload { QuizId = quiz.Id, FontPercent = percent };
        await Task.WhenAll(quiz.Rows.Where(r => r.Pc.Online && !r.Submitted).Select(r => Send(r.Pc, MsgType.QuizFont, font)));
        Activity = L.T("حجم الخط عند التلاميذ: {0}%", percent);
    }

    /// <summary>
    /// More time for the whole class. PCs that were stopped by the end of the time get the quiz back, with their
    /// answers; PCs that are off get the new time when they reconnect.
    /// </summary>
    public async Task AddQuizTimeAsync(int minutes)
    {
        if (Quiz is not { } quiz || quiz.Waiting) return; // the clock has not started yet
        quiz.AddTime(minutes);
        SaveQuizAsync();
        _quizSyncs.Clear();
        var time = new QuizTimePayload { QuizId = quiz.Id, SecondsLeft = quiz.SecondsLeft };
        var sends = new List<Task<bool>>();
        foreach (var row in quiz.Rows.Where(r => r.Pc.Online))
        {
            if (row.Submitted && row.TimedOut)
            {
                row.Submitted = false;
                row.TimedOut = false;
                sends.Add(SendQuizStart(quiz, row));
            }
            else if (!row.Submitted) sends.Add(Send(row.Pc, MsgType.QuizTime, time));
        }
        await Task.WhenAll(sends);
        Activity = L.T("تمت إضافة {0} دقيقة للاختبار", minutes);
    }

    // Quiz messages from the teacher (start, time) are not confirmed one by one: instead each PC reports the quiz it
    // shows and its time left (StudentState), and what differs from the teacher's quiz is sent again until it matches.
    sealed class QuizSync { public DateTime At; public int Tries; }
    readonly Dictionary<StudentItem, QuizSync> _quizSyncs = new();
    const int QuizSyncMaxTries = 6;
    static readonly TimeSpan QuizSyncEvery = TimeSpan.FromSeconds(5);
    const double QuizClockToleranceSeconds = 8;

    void CheckQuizSync()
    {
        if (Quiz is not { } quiz)
        {
            _quizSyncs.Clear();
            return;
        }
        foreach (var row in quiz.Rows.ToList())
            CheckQuizSync(quiz, row);
    }

    void CheckQuizSync(QuizSession quiz, QuizRow row)
    {
        var item = row.Pc;
        if (!item.Online || row.Submitted || item.Reported is not { } rep) return;

        bool start = false, time = false, begin = false;
        if (rep.QuizId != quiz.Id) start = true;
        else if (!quiz.Waiting && rep.QuizWaiting) begin = true;
        else if (quiz.SecondsLeft is { } expected && rep.QuizSecondsLeft is { } reported)
        {
            if (rep.QuizTimedOut && expected > 5) start = true; // stopped by a time that was then extended: the window is closed to time
            else if (expected > 0)
            {
                double actual = reported < 0 ? double.PositiveInfinity : reported - (DateTime.UtcNow - item.ReportedAt).TotalSeconds;
                time = Math.Abs(actual - expected) > QuizClockToleranceSeconds;
            }
        }
        if (!start && !time && !begin)
        {
            _quizSyncs.Remove(item);
            return;
        }

        if (!_quizSyncs.TryGetValue(item, out var last)) _quizSyncs[item] = last = new QuizSync();
        if (last.Tries >= QuizSyncMaxTries || DateTime.Now - last.At < QuizSyncEvery) return;
        last.At = DateTime.Now;
        last.Tries++;
        Log.Info($"{item.PcLabel}: quiz {(start ? "missing or out of date" : begin ? "still waiting for the start" : "clock differs")} there, sent again (try {last.Tries})");
        _ = start ? Send(item, MsgType.QuizStart, quiz.PayloadFor(row))
            : begin ? SendQuizBegin(quiz, item)
            : Send(item, MsgType.QuizTime, new QuizTimePayload { QuizId = quiz.Id, SecondsLeft = quiz.SecondsLeft });
    }

    /// <summary>
    /// Quizzes ended in the last 2 hours: a PC that was off the Wi-Fi at the end still hands in what the student did
    /// meanwhile (added to the results and the saved report).
    /// </summary>
    readonly List<QuizSession> _endedQuizzes = new();
    static readonly TimeSpan LateQuizAnswers = TimeSpan.FromHours(2);

    QuizSession? QuizFor(string quizId, StudentItem item, string what)
    {
        if (Quiz is { } q && q.Id == quizId) return q;
        var ended = _endedQuizzes.FirstOrDefault(e => e.Id == quizId && DateTime.Now - e.EndedAt < LateQuizAnswers);
        if (ended is not null) Log.Info($"{item.PcLabel}: late quiz {what} added to '{ended.Quiz.Title}'");
        return ended;
    }

    /// <summary>The PC stops sending it again (agents from 1.3.18 number their quiz messages; 0 = older agent).</summary>
    static void AckQuiz(StudentItem item, string quizId, long seq)
    {
        if (seq > 0) _ = Send(item, MsgType.QuizAck, new QuizAckPayload { QuizId = quizId, Seq = seq });
    }

    // ---------------------------------------------------------------- handing out the quiz reports (later lesson)

    /// <summary>The reports being handed out now (null: none). Started for one group, ended before the next.</summary>
    public ResultsRun? Results { get; private set; }

    /// <summary>A student took a report, or asked for a name that has none (UI thread).</summary>
    public event Action? ResultsChanged;

    public static bool CanTakeResults(StudentItem item) =>
        Version.TryParse(item.Version ?? "", out var v) && v >= ResultsStartPayload.Since;

    static string DownloadingResult => L.T("تحميل النتيجة");

    public static string NoResultsSupport => L.T("لا يدعم توزيع النتائج: حدّث برنامج التلميذ");

    /// <summary>Shows the "pick your class and name" page on the PCs; returns on how many it opened.</summary>
    public async Task<int> StartResultsAsync(ResultsQuiz quiz, IReadOnlyList<StudentItem> targets)
    {
        if (Results is not null) await StopResultsAsync();
        var run = new ResultsRun(quiz, targets);
        Results = run;
        var online = targets.Where(t => t.Online).ToList();
        foreach (var t in online.Where(t => !CanTakeResults(t))) t.Note = NoResultsSupport;
        var ready = online.Where(CanTakeResults).ToList();
        foreach (var t in ready)
        {
            t.Note = null;
            t.Progress = ResultsRun.WaitingText;
        }
        var sent = await Task.WhenAll(ready.Select(t => Send(t, MsgType.ResultsStart, run.Payload)));
        int count = sent.Count(ok => ok);
        Activity = L.T("توزيع نتائج «{0}» على {1} حاسوب", quiz.Title, count);
        Log.Info($"Results of '{quiz.Title}' handed out: {quiz.Entries.Count} reports, page shown on {count} PCs");
        ResultsChanged?.Invoke();
        return count;
    }

    public async Task StopResultsAsync()
    {
        var run = Results;
        if (run is null) return;
        Results = null;
        foreach (var t in run.Targets)
        {
            if (t.Progress is { } p && (p == ResultsRun.WaitingText || p.StartsWith(ResultsRun.ReceivedPrefix, StringComparison.Ordinal) || p.StartsWith(DownloadingResult, StringComparison.Ordinal))) t.Progress = null;
            if (t.Note == NoResultsSupport || t.Note?.StartsWith(ResultsRun.MissingPrefix, StringComparison.Ordinal) == true) t.Note = null;
        }
        await Task.WhenAll(run.Targets.Where(t => t.Online && CanTakeResults(t))
            .Select(t => Send(t, MsgType.ResultsStop, new ResultsStopPayload { Id = run.Id })));
        Activity = L.T("انتهى توزيع النتائج: استلم {0} تلميذ", run.Received.Count);
        Log.Info($"Results hand-out ended: {run.Received.Count} reports taken");
        ResultsChanged?.Invoke();
    }

    async Task OnResultsRequestAsync(StudentItem item, ResultsRequestPayload request)
    {
        var reply = new ResultsFilePayload { Id = request.Id, ClassName = request.ClassName, Name = request.Name };
        var run = Results;
        var entry = run is not null && run.Id == request.Id ? run.Quiz.Find(request.ClassName, request.Name) : null;
        if (run is null || run.Id != request.Id)
            reply.Error = L.T("انتهى توزيع النتائج.");
        else if (entry is null || item.Session is null)
        {
            reply.Error = L.T("لا يوجد تقرير بهذا الاسم. راجع الأستاذ.");
            item.Note = ResultsRun.MissingPrefix + request.Name;
            run.Missing.Add(new ResultsRun.Taken(item, request.ClassName, request.Name));
        }
        else
        {
            try
            {
                var hash = await Task.Run(() => Crypto.FileSha256(entry.Pdf));
                var offer = _files.Offer(new[] { entry.Pdf }, FileDestination.Desktop, overwrite: true, new[] { hash });
                offer.Files[0].Name = QuizStore.SafeName($"{run.Quiz.Title} - {entry.Name}", "report") + ".pdf";
                reply.Offer = OfferFor(item.Session, offer);
                run.Offers[offer.Id] = new ResultsRun.Taken(item, entry.ClassName, entry.Name);
                item.Progress = DownloadingResult + "...";
            }
            catch (Exception ex)
            {
                Log.Error($"Could not offer {entry.Pdf}", ex);
                reply.Error = L.T("تعذّرت قراءة التقرير عند الأستاذ. راجع الأستاذ.");
                item.Note = ResultsRun.MissingPrefix + request.Name;
            }
        }
        await Send(item, MsgType.ResultsFile, reply);
        ResultsChanged?.Invoke();
    }

    /// <summary>The download of a report: progress, then received (or failed).</summary>
    bool OnResultsProgress(StudentItem item, FileProgressPayload p)
    {
        if (Results is not { } run || !run.Offers.TryGetValue(p.Id, out var taken)) return false;
        if (p.Error is not null)
        {
            run.Offers.Remove(p.Id);
            item.Progress = null;
            item.Note = L.T("لم تصل نتيجة {0}: {1}", taken.Name, p.Error);
            Log.Info($"{item.PcLabel}: report of {taken.Name} not received: {p.Error}");
        }
        else if (p.Done)
        {
            run.Offers.Remove(p.Id);
            run.Received.Add(new ResultsRun.Taken(item, taken.ClassName, taken.Name));
            var here = run.Received.Where(t => t.Pc == item).Select(t => t.Name).Distinct();
            item.Progress = ResultsRun.ReceivedPrefix + string.Join(L.T("، "), here);
            if (item.Note?.StartsWith(ResultsRun.MissingPrefix, StringComparison.Ordinal) == true) item.Note = null;
            Log.Info($"{item.PcLabel}: report of {taken.Name} ({taken.ClassName}) received");
        }
        else
        {
            item.Progress = DownloadingResult + $" {p.Percent}%";
            return true;
        }
        ResultsChanged?.Invoke();
        return true;
    }

    /// <summary>Minutes a correction stays open on the students' screens unless closed before.</summary>
    public const int CorrectionMinutes = 10;

    /// <summary>The correction closed on every PC of the quiz (before the next group comes in).</summary>
    public async Task<int> CloseCorrectionAsync(QuizSession quiz)
    {
        var online = quiz.Rows.Where(r => r.Pc.Online).ToList();
        var results = await Task.WhenAll(online.Select(r => Send(r.Pc, MsgType.QuizReviewClose, new QuizSubmitPayload { QuizId = quiz.Id })));
        int closed = results.Count(ok => ok);
        Activity = L.T("أُغلق التصحيح على {0} حاسوب", closed);
        return closed;
    }

    /// <param name="discard">
    /// true: the report goes to the recycle bin; null: only when the quiz ended early (<see cref="QuizSession.EndedEarly"/>)
    /// and nobody handed in, i.e. started by mistake. Returns whether it went.
    /// </param>
    public async Task<bool> StopQuizAsync(bool? discard = null)
    {
        var session = Quiz;
        if (session is null) return false;
        bool drop = discard ?? (session.EndedEarly && !session.AnyHandedIn);
        _quizSaveTimer.Stop();
        _quizDirty = false;
        _quizStore.Clear();
        Quiz = null;
        Raise(nameof(Quiz));
        session.EndedAt = DateTime.Now;
        _endedQuizzes.RemoveAll(e => DateTime.Now - e.EndedAt > LateQuizAnswers);
        _endedQuizzes.Add(session);
        // The students' screens close first; the report (drawing 20+ pictures) is saved in the background after.
        await Task.WhenAll(session.Rows.Where(r => r.Pc.Online)
            .Select(r => Send(r.Pc, MsgType.QuizStop, new QuizSubmitPayload { QuizId = session.Id })));
        if (drop)
        {
            // Still in _endedQuizzes: a PC off the Wi-Fi gets its quiz closed when it is back; its late answers are dropped.
            await session.Report.DiscardAsync();
            Activity = L.T("حُذفت جلسة الاختبار القصيرة (في سلة المهملات)");
            Log.Info($"Quiz '{session.Quiz.Title}' ended early, " + (discard is null ? "nobody handed in" : "the teacher said it was started by mistake") + ": report discarded");
            return true;
        }
        Activity = L.T("انتهى الاختبار");
        _ = session.Report.SaveNow();
        return false;
    }

    /// <summary>Takes a snapshot on the UI thread and writes it to the older backup slot on a background thread.</summary>
    void SaveQuizAsync()
    {
        if (Quiz is not { } quiz) return;
        _quizDirty = false;
        var snapshot = QuizSessionStore.Snapshot(quiz);
        var gen = _quizStore.Generation;
        _ = Task.Run(() => _quizStore.Save(snapshot, gen));
    }

    /// <summary>Flushes the active exam snapshot synchronously (called when exiting without ending the exam).</summary>
    public void SaveQuizNow()
    {
        if (Quiz is not { } quiz) return;
        _quizDirty = false;
        var snapshot = QuizSessionStore.Snapshot(quiz);
        _quizStore.Save(snapshot, _quizStore.Generation);
    }

    /// <summary>
    /// Resumes an active exam after a power loss or unexpected restart from the newest valid snapshot (falling back
    /// to the older slot if the newer file was corrupted mid-write).
    /// </summary>
    void LoadQuiz()
    {
        if (_quizStore.Load(out bool fellBack) is not { } saved) return;
        saved.Setup.Roster = saved.Roster ?? new List<string>();
        var startedAt = new DateTime(saved.StartedAtUtcTicks, DateTimeKind.Utc).ToLocalTime();
        DateTime? endsAt = saved.EndsAtUtcTicks is { } t ? new DateTime(t, DateTimeKind.Utc) : null;
        var session = new QuizSession(saved.Quiz, saved.Setup, saved.Id, startedAt, saved.Waiting, endsAt);
        session.Report.Pictures = Settings.QuizReportPictures;

        foreach (var sr in saved.Rows)
        {
            var item = Students.FirstOrDefault(s => s.SeatKey == sr.SeatKey)
                ?? (sr.Mac is not null
                    ? Students.FirstOrDefault(s => s.Mac == sr.Mac && string.Equals(s.Seat, sr.Seat, StringComparison.OrdinalIgnoreCase))
                    : Students.FirstOrDefault(s => s.PcName.Equals(sr.PcName, StringComparison.OrdinalIgnoreCase) && string.Equals(s.Seat, sr.Seat, StringComparison.OrdinalIgnoreCase)));
            if (item is null)
            {
                item = new StudentItem(sr.PcName, sr.Mac) { Seat = sr.Seat };
                Insert(item);
            }
            var row = session.AddRow(item);
            row.Name = sr.Name;
            if (sr.Answers is not null)
            {
                foreach (var a in sr.Answers)
                    session.Answer(row, a.Key, a.Value);
            }
            row.TimedOut = sr.TimedOut;
            row.SubmittedAt = sr.SubmittedAtUtcTicks is { } st ? new DateTime(st, DateTimeKind.Utc).ToLocalTime() : null;
            row.Submitted = sr.Submitted;
            row.Refresh();
        }

        session.MarkDuplicates();
        Quiz = session;
        _quizSaveTimer.Start();
        Activity = fellBack
            ? L.T("تم استعادة الاختبار «{0}» من النسخة الاحتياطية", session.Quiz.Title)
            : L.T("تم استعادة الاختبار «{0}»", session.Quiz.Title);
        Log.Info($"Resumed active quiz '{session.Quiz.Title}' ({session.Rows.Count} PCs, {session.Rows.Sum(r => r.Answers.Count)} answers)" +
                 (fellBack ? " from backup slot" : ""));
    }
}
