using System.Diagnostics;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

// Sending and receiving files, and updating the student program.
public sealed partial class TeacherController
{
    // ---------------------------------------------------------------- files

    /// <summary>Per file offer: the PCs it went to (their "received" tags stay until all of them are done).</summary>
    readonly Dictionary<string, List<StudentItem>> _fileSends = new();

    static string FilesReceivedText => L.T("✓ تم استلام الملفات");
    static string FilesExistedText => L.T("✓ الملفات موجودة مسبقاً");

    sealed class FileSend
    {
        public List<StudentItem> Targets = new();
        public List<string> Paths = new();
        public string Destination = "";
        public bool Overwrite, CloseUsers;
    }

    FileSend? _lastSend;

    static string FilesFailedPrefix => L.T("فشل إرسال الملفات");

    /// <summary>The PCs of the last sending that did not get the files.</summary>
    public List<StudentItem> FailedFileTargets() =>
        _lastSend?.Targets.Where(t => t.Note?.StartsWith(FilesFailedPrefix, StringComparison.Ordinal) == true).ToList() ?? new();

    /// <summary>Sends the last files again, only to the PCs that failed. Returns false when there is nothing to resend.</summary>
    public async Task<bool> ResendFailedFilesAsync()
    {
        var failed = FailedFileTargets();
        var last = _lastSend;
        if (last is null || failed.Count == 0) return false;
        await SendFilesAsync(failed, last.Paths, last.Destination, last.Overwrite, last.CloseUsers);
        return true;
    }

    public async Task SendFilesAsync(IReadOnlyList<StudentItem> targets, IReadOnlyList<string> paths, string destination, bool overwrite,
        bool closeUsers = false)
    {
        Activity = L.T("تجهيز الملفات...");
        _lastSend = new FileSend
        {
            Targets = targets.ToList(), Paths = paths.ToList(), Destination = destination, Overwrite = overwrite, CloseUsers = closeUsers,
        };
        // Reading a huge file twice (teacher and every PC) takes many minutes: TCP already guarantees the bytes and the
        // size is checked, so only files up to 1 GB are also verified by hash.
        var hashes = await Task.Run(() => paths.Select(p => new FileInfo(p).Length > 1L << 30 ? null : Crypto.FileSha256(p)).ToList());
        var offer = _files.Offer(paths, destination, overwrite, hashes);
        offer.CloseUsers = overwrite && closeUsers;
        _fileSends[offer.Id] = targets.ToList();
        foreach (var t in targets)
        {
            t.PendingFiles[offer.Id] = offer;
            t.Note = null;
            t.Progress = t.Online ? L.T("إرسال الملفات...") : L.T("الملفات في الانتظار (غير متصل)");
        }
        await Task.WhenAll(targets.Where(t => t.Online).Select(t => SendOfferAsync(t, offer)));
        long size = offer.Files.Sum(f => f.Size);
        Activity = L.T("إرسال {0} ملف ({1:0.#} م.ب) إلى {2} حاسوب", offer.Files.Count, size / 1048576.0, targets.Count);
    }

    Task<bool> SendOfferAsync(StudentItem item, FileOfferPayload offer)
    {
        if (item.Session is null) return Task.FromResult(false);
        return Send(item, MsgType.FileOffer, OfferFor(item.Session, offer));
    }

    static FileOfferPayload OfferFor(StudentSession session, FileOfferPayload offer) => new()
    {
        Id = offer.Id,
        Token = offer.Token,
        Host = session.LocalIp.ToString(), // the teacher address this PC can reach
        Port = offer.Port,
        Files = offer.Files,
        Destination = offer.Destination,
        Overwrite = offer.Overwrite,
        CloseUsers = offer.CloseUsers,
    };

    void OnFileProgress(StudentItem item, FileProgressPayload p)
    {
        if (OnResultsProgress(item, p)) return;
        if (item.PendingUpgrade?.Offer.Id == p.Id)
        {
            if (p.Error is not null) EndUpgrade(item, L.T("لم يُستلم التحديث: ") + p.Error);
            else item.Progress = p.Done ? L.T("تثبيت التحديث...") : L.T("تحميل التحديث {0}%", p.Percent);
            return;
        }
        if (!item.PendingFiles.TryGetValue(p.Id, out var offer)) return;
        if (p.Error is not null)
        {
            item.PendingFiles.Remove(p.Id);
            item.Progress = item.PendingFiles.Count > 0 ? item.Progress : null;
            item.Note = FilesFailedPrefix + ": " + p.Error;
            Log.Info($"{item.PcLabel}: files not received: {p.Error}");
        }
        else if (p.Done)
        {
            item.PendingFiles.Remove(p.Id);
            if (item.PendingFiles.Count == 0)
            {
                item.Progress = p.Existed >= offer.Files.Count ? FilesExistedText
                    : p.Existed > 0 ? L.T("{0} ({1} منها موجودة مسبقاً)", FilesReceivedText, p.Existed)
                    : FilesReceivedText;
            }
        }
        else
        {
            item.Progress = L.T("استلام الملفات {0}%", p.Percent);
            return;
        }
        EndFileSendIfDone(p.Id);
    }

    /// <summary>
    /// The "received" tags stay on the PCs until every PC of that sending has the files (or failed), so the teacher
    /// sees which ones are still missing; then they go away a little later. Failures stay as notes.
    /// </summary>
    void EndFileSendIfDone(string offerId)
    {
        if (!_fileSends.TryGetValue(offerId, out var pcs) || pcs.Any(t => t.PendingFiles.ContainsKey(offerId))) return;
        _fileSends.Remove(offerId);
        int failed = pcs.Count(t => t.Note?.StartsWith(FilesFailedPrefix, StringComparison.Ordinal) == true);
        Activity = L.T("انتهى إرسال الملفات: استلمها {0} من {1} حاسوب", pcs.Count - failed, pcs.Count) + (failed > 0 ? L.T("، فشل {0}", failed) : "");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            foreach (var t in pcs)
                if (t.PendingFiles.Count == 0 && t.Progress is { } shown && shown.StartsWith("✓", StringComparison.Ordinal)) t.Progress = null;
        };
        timer.Start();
    }

    async Task OnStudentFileSendAsync(StudentItem item, StudentFileSendPayload req)
    {
        if (string.IsNullOrWhiteSpace(req.Id) || req.Files is null || req.Files.Count == 0)
        {
            await Send(item, MsgType.StudentFileAck, new StudentFileAckPayload
            {
                Id = req.Id ?? "", Accepted = false, Error = L.T("لم تُحدَّد أي ملفات"),
            });
            return;
        }
        if (!Settings.AllowStudentFiles)
        {
            await Send(item, MsgType.StudentFileAck, new StudentFileAckPayload
            {
                Id = req.Id, Accepted = false, Error = L.T("الأستاذ أوقف استقبال الملفات حالياً"),
            });
            return;
        }
        if (req.Files.Any(f => f.Size < 0))
        {
            await Send(item, MsgType.StudentFileAck, new StudentFileAckPayload
            {
                Id = req.Id, Accepted = false, Error = L.T("بيانات الملف غير صالحة"),
            });
            return;
        }
        long total = req.Files.Sum(f => f.Size);
        if (Settings.StudentFilesMaxMb > 0 && total > (long)Settings.StudentFilesMaxMb * 1024L * 1024L)
        {
            await Send(item, MsgType.StudentFileAck, new StudentFileAckPayload
            {
                Id = req.Id, Accepted = false,
                Error = L.T("حجم الملفات ({0:0.#} م.ب) يتجاوز الحد المسموح ({1} م.ب)", total / 1048576.0, Settings.StudentFilesMaxMb),
            });
            return;
        }

        var studentDir = Path.Combine(Settings.EffectiveStudentFilesFolder, TodayFolderName, SafeFolderName(item.DisplayName));
        item.Note = null;
        item.Progress = L.T("يرسل ملفات للأستاذ...");
        Activity = L.T("استقبال {0} ملف من {1}...", req.Files.Count, item.DisplayName);

        var token = _files.AcceptUpload(req.Id, studentDir, req.Files,
            pct => _ui.BeginInvoke(new Action(() =>
            {
                if (item.Progress?.StartsWith("✓", StringComparison.Ordinal) != true)
                    item.Progress = L.T("يرسل للأستاذ {0}%", pct);
            })),
            (ok, error, saved) => _ui.BeginInvoke(new Action(() =>
                OnStudentUploadDone(item, req.Id, studentDir, ok, error, saved))));

        await Send(item, MsgType.StudentFileAck, new StudentFileAckPayload
        {
            Id = req.Id, Accepted = true, Token = token, Port = Ports.Files,
        });
    }

    void OnStudentUploadDone(StudentItem item, string id, string studentDir, bool ok, string? error, List<string> saved)
    {
        _ = Send(item, MsgType.StudentFileDone, new StudentFileDonePayload
        {
            Id = id, Ok = ok, Error = error, SavedCount = saved.Count,
        });
        if (ok)
        {
            item.RecordSentFiles(saved);
            foreach (var s in Students) s.SetShowPendingFiles(true);
            Raise(nameof(AnyStudentSentFiles), nameof(SentFilesSummary));
            item.Progress = L.T("✓ أرسل {0} ملف", saved.Count);
            Activity = L.T("استُلم {0} ملف من {1} في {2}", saved.Count, item.DisplayName, studentDir);
            StudentFilesReceived?.Invoke(item, studentDir, saved);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (item.Progress is { } shown && shown.StartsWith("✓", StringComparison.Ordinal))
                    item.Progress = null;
            };
            timer.Start();
        }
        else
        {
            item.Progress = null;
            item.Note = L.T("فشل استلام ملفات: ") + (error ?? L.T("خطأ غير معروف"));
            Activity = L.T("فشل استلام ملفات من {0}", item.DisplayName);
        }
    }

    static string SafeFolderName(string name)
    {
        var n = (name ?? "").Replace(StudentItem.NameSeparator, " - ").Trim();
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        n = n.Trim(' ', '.');
        return n.Length == 0 ? "Student" : n;
    }

    // ---------------------------------------------------------------- student program upgrade

    /// <summary>"1.2.1" from the setup's version information, null if it has none.</summary>
    public static string? SetupVersion(string setupPath) => ShortVersion(FileVersionInfo.GetVersionInfo(setupPath).FileVersion);

    /// <summary>MyClassRoom-Student-Setup.exe from 1.3.28 on, TeacherHelper-Student-Setup.exe before.</summary>
    public static bool IsStudentSetup(string setupPath) =>
        FileVersionInfo.GetVersionInfo(setupPath).OriginalFilename?.Trim() is { } name
        && (string.Equals(name, "MyClassRoom-Student-Setup.exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "TeacherHelper-Student-Setup.exe", StringComparison.OrdinalIgnoreCase));

    static string? ShortVersion(string? v) => System.Version.TryParse(v?.Trim(), out var parsed)
        ? new System.Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build)).ToString(3)
        : null;

    /// <summary>
    /// Sends the setup like a file; each PC installs it silently, restarts its program and comes back with the new
    /// version. PCs already on that version are skipped.
    /// </summary>
    public async Task<int> UpgradeAsync(IReadOnlyList<StudentItem> targets, string setupPath)
    {
        var version = SetupVersion(setupPath);
        var upgrade = new UpgradePayload
        {
            Offer = _files.Offer(new[] { setupPath }, FileDestination.Desktop, overwrite: true), // the PC picks its own folder
            Sha256 = await Task.Run(() => Crypto.FileSha256(setupPath)),
            Version = version,
        };
        var wanted = targets.Where(t => version is null || ShortVersion(t.Version) != version).ToList();
        foreach (var t in wanted)
        {
            t.PendingUpgrade = upgrade;
            t.UpgradeStarted = t.UpgradeSent = false;
            t.Note = null;
            t.Progress = t.Online ? L.T("إرسال التحديث...") : L.T("التحديث في الانتظار (غير متصل)");
        }
        var sends = new List<Task<bool>>();
        foreach (var t in wanted.Where(t => t.Online))
        {
            if (OtherSeatUpgrading(t)) t.Progress = OtherSeatText;
            else sends.Add(SendUpgradeAsync(t, upgrade)); // marks it sent at once, before the next seat is looked at
        }
        await Task.WhenAll(sends);
        Activity = L.T("تحديث برنامج التلميذ{0} على {1} حاسوب", (version is null ? "" : L.T(" إلى ") + version), wanted.Count);
        return wanted.Count;
    }

    static string OtherSeatText => L.T("التحديث عبر مقعد آخر من نفس الحاسوب...");

    /// <summary>How the SYSTEM task starts the setup (the student PC fills in %ProgramData%).</summary>
    const string SetupArguments = @"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=""%ProgramData%\TeacherHelper\upgrade-setup.log""";

    /// <summary>
    /// A multiseat PC has one installation for all its seats: the setup runs from one seat only (two at once would
    /// close each other's programs). The other seats are done when they come back with the new version.
    /// </summary>
    bool OtherSeatUpgrading(StudentItem item) =>
        item.Mac is not null && Students.Any(o => o != item && o.Mac == item.Mac && o.PendingUpgrade is not null && o.UpgradeSent);

    Task<bool> SendUpgradeAsync(StudentItem item, UpgradePayload upgrade)
    {
        if (item.Session is null) return Task.FromResult(false);
        item.UpgradeSent = true;
        // A standard account with the teacher key installs it through its SYSTEM task, which wants this signature.
        AdminRequest? request = null;
        if (item.Admin == AdminMode.Key)
        {
            request = SignFor(item, AdminKind.Setup, SetupArguments, upgrade.Sha256);
            Settings.Save();
        }
        return Send(item, MsgType.Upgrade, new UpgradePayload
        {
            Offer = OfferFor(item.Session, upgrade.Offer),
            Sha256 = upgrade.Sha256,
            Version = upgrade.Version,
            Request = request,
        });
    }

    void OnUpgradeResult(StudentItem item, ResultPayload r)
    {
        if (item.PendingUpgrade is null) return;
        if (!r.Ok)
        {
            var upgrade = item.PendingUpgrade;
            EndUpgrade(item, null); // the PC's message becomes the note
            // Multiseat PC: this seat could not (a standard user, say); another seat of the same PC may.
            var next = Students.FirstOrDefault(o => o != item && o.Mac is not null && o.Mac == item.Mac && o.Online
                                                    && o.PendingUpgrade == upgrade && !o.UpgradeSent);
            if (next is not null && !OtherSeatUpgrading(next))
            {
                next.Progress = L.T("إرسال التحديث...");
                _ = SendUpgradeAsync(next, upgrade!);
            }
            return;
        }
        item.UpgradeStarted = true;
        item.Progress = L.T("تثبيت التحديث...");
    }

    /// <summary>On every hello: the new version means done; the old one after the setup started means it failed.</summary>
    void CheckUpgrade(StudentItem item)
    {
        if (item.PendingUpgrade is not { } upgrade) return;
        if (upgrade.Version is not null && ShortVersion(item.Version) == upgrade.Version)
        {
            if (item.UpgradeSent && item.Mac is not null && Students.Any(o => o != item && o.Mac == item.Mac))
                CheckSeatsLater(item);
            EndUpgrade(item, L.T("تم التحديث إلى ") + upgrade.Version);
        }
        else if (item.UpgradeStarted)
            EndUpgrade(item, upgrade.Version is null ? L.T("انتهى التحديث")
                : L.T(@"لم يكتمل التحديث (السجل على الحاسوب: C:\ProgramData\TeacherHelper\upgrade-setup.log)"));
    }

    // ---- multiseat PCs after an update: the setup closed the agent in every seat, but only the seat that ran it
    // gets it back at once (the others at their next sign-in). Those seats are marked and the teacher is offered a
    // restart of these PCs.

    // MultiSeat's "Stop" only disconnects a seat, so stopping and starting it again is not a new sign-in.
    static string SeatRestartNote =>
        L.T("تم تحديث البرنامج على هذا الحاسوب. يعود إلى هذا المقعد بعد إعادة تشغيل الحاسوب أو تسجيل الخروج ثم الدخول (إيقاف المقعد وتشغيله لا يكفي).");
    readonly HashSet<StudentItem> _updatedMultiseat = new();
    DispatcherTimer? _seatCheckTimer;

    /// <summary>Multiseat PCs whose other seats stayed without the program after an update (one seat each).</summary>
    public event Action<IReadOnlyList<StudentItem>>? MultiseatRestartSuggested;

    /// <summary>The other seats get some time to come back (they may have been restarted by hand).</summary>
    void CheckSeatsLater(StudentItem updated)
    {
        _updatedMultiseat.Add(updated);
        if (_seatCheckTimer is null)
        {
            _seatCheckTimer = new DispatcherTimer(DispatcherPriority.Normal, _ui) { Interval = TimeSpan.FromSeconds(15) };
            _seatCheckTimer.Tick += (_, _) => { _seatCheckTimer.Stop(); CheckSeatsNow(); };
        }
        _seatCheckTimer.Stop();
        _seatCheckTimer.Start();
    }

    void CheckSeatsNow()
    {
        var restart = new List<StudentItem>();
        foreach (var pc in _updatedMultiseat)
        {
            // Seats connected lately that did not come back (not those nobody was signed in to).
            var waiting = Students.Where(o => o != pc && o.Mac == pc.Mac && !o.Online
                                              && o.LastSeen is { } seen && DateTime.Now - seen < TimeSpan.FromMinutes(10)).ToList();
            foreach (var seat in waiting)
            {
                if (seat.PendingUpgrade is not null) EndUpgrade(seat, null);
                seat.Progress = null;
                seat.Note = SeatRestartNote;
            }
            if (waiting.Count > 0 && pc.Online) restart.Add(pc);
        }
        _updatedMultiseat.Clear();
        if (restart.Count == 0) return;
        Activity = L.T("حواسيب متعددة المقاعد تحتاج إعادة تشغيل بعد التحديث: ") + string.Join(L.T("، "), restart.Select(p => p.PcName));
        MultiseatRestartSuggested?.Invoke(restart);
    }

    static void EndUpgrade(StudentItem item, string? note)
    {
        item.PendingUpgrade = null;
        item.UpgradeStarted = item.UpgradeSent = false;
        item.Progress = null;
        if (note is not null) item.Note = note;
    }
}
