using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

// Administrator actions (teacher key) and "تجميد قاعتي".
public sealed partial class TeacherController
{
    // ---------------------------------------------------------------- administrator actions (teacher key)

    /// <summary>Signed for that PC alone; the number only grows, so a PC refuses one it has seen.</summary>
    AdminRequest SignFor(StudentItem item, string kind, string command, string sha256 = "")
    {
        long seq = Math.Max(DateTime.UtcNow.Ticks, Settings.AdminSeq + 1); // a clock set back must not block requests
        Settings.AdminSeq = seq;
        var request = new AdminRequest { Kind = kind, Pc = item.PcName, Seq = seq, Command = command, Sha256 = sha256 };
        TeacherKey.Sign(request);
        return request;
    }

    /// <summary>Once per PC: on a multiseat PC through one seat, an administrator's if there is one.</summary>
    async Task AdminRunAsync(List<StudentItem> online, string command, string? user, string? password)
    {
        var sends = new List<Task<bool>>();
        int pcs = 0;
        foreach (var pc in online.GroupBy(t => t.Mac ?? t.PcName + "|" + t.Ip))
        {
            var seat = pc.OrderBy(t => t.Admin == AdminMode.Elevated ? 0 : t.Admin == AdminMode.Key ? 1 : 2).First();
            if (seat.Admin is null)
            {
                seat.Note = L.T("برنامج التلميذ على هذا الحاسوب قديم: حدّثه أولاً لتشغيل أوامر المسؤول");
                continue;
            }
            pcs++;
            sends.Add(Send(seat, MsgType.AdminRun, new AdminRunPayload
            {
                Command = command,
                Request = SignFor(seat, AdminKind.Command, command),
                User = seat.Admin == AdminMode.Elevated || string.IsNullOrWhiteSpace(user) ? null : user!.Trim(),
                Password = seat.Admin == AdminMode.Elevated || string.IsNullOrWhiteSpace(user) ? null : password,
            }));
        }
        Settings.Save();
        await Task.WhenAll(sends);
        Activity = L.T("أُرسل أمر المسؤول إلى {0} حاسوب", pcs);
    }

    public async Task PowerAsync(IReadOnlyList<StudentItem> targets, string action)
    {
        var online = targets.Where(t => t.Online).ToList();
        foreach (var t in online)
        {
            t.DesiredLocked = false; // nothing to re-apply when the PC comes back
            t.DesiredViewing = false;
        }
        await Task.WhenAll(online.Select(t => Send(t, MsgType.Power, new PowerPayload { Action = action })));
        var verb = action switch
        {
            PowerAction.Restart => L.T("إعادة تشغيل"),
            PowerAction.Logoff => L.T("تسجيل خروج"),
            _ => L.T("إيقاف تشغيل"),
        };
        Activity = L.T("{0} {1} حاسوب", verb, online.Count);
    }

    /// <summary>Screen resolution of the online PCs (0×0: native); each answers with the mode it took.</summary>
    public async Task SetResolutionAsync(IReadOnlyList<StudentItem> targets, int width, int height, bool keep)
    {
        var online = targets.Where(t => t.Online).ToList();
        var payload = new ResolutionPayload { Width = width, Height = height, Keep = keep };
        await Task.WhenAll(online.Select(t => Send(t, MsgType.Resolution, payload)));
        Activity = L.T("دقة الشاشة {0}{1}: {2} حاسوب", (width > 0 ? $"{width}×{height}" : L.T("الأصلية")), (keep ? L.T(" (مثبّتة)") : ""), online.Count);
    }

    /// <summary>Thaw (frozen=false) or re-freeze (frozen=true) Deep Freeze on the online PCs, then they restart.</summary>
    public async Task DeepFreezeAsync(IReadOnlyList<StudentItem> targets, bool frozen, string password)
    {
        var online = targets.Where(t => t.Online).ToList();
        foreach (var t in online)
        {
            t.DesiredLocked = false; // nothing to re-apply when the PC comes back
            t.DesiredViewing = false;
        }
        await Task.WhenAll(online.Select(t => Send(t, MsgType.DeepFreeze, new DeepFreezePayload { Frozen = frozen, Password = password })));
        Activity = L.T("{0} {1} حاسوب", (frozen ? L.T("إعادة التشغيل مع التجميد") : L.T("إعادة التشغيل بدون تجميد")), online.Count);
    }

    // ---------------------------------------------------------------- "تجميد قاعتي" (Freez, 1.3.66+)

    /// <summary>FreezSetup.exe, put next to this program by the teacher installer.</summary>
    public static string FreezSetupPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FreezSetup.exe");

    /// <summary>How the PC starts FreezSetup.exe (the SYSTEM task fills in %ProgramData%).</summary>
    const string FreezSetupArguments = @"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=""%ProgramData%\TeacherHelper\freez-setup.log""";

    /// <summary>First student agent that knows the "تجميد قاعتي" messages.</summary>
    const string FreezMinVersion = "1.3.66";

    /// <summary>PCs to uninstall from once they come back thawed (they were frozen when asked).</summary>
    readonly HashSet<string> _freezUninstall = new(StringComparer.OrdinalIgnoreCase);

    static bool AgentAtLeast(StudentItem item, string version) =>
        System.Version.TryParse(ShortVersion(item.Version), out var v) && v >= System.Version.Parse(version);

    sealed class FreezPc
    {
        public StudentItem Seat = null!;
        public List<StudentItem> All = null!;
    }

    /// <summary>One seat per PC: an administrator's first, then one holding this teacher's key.</summary>
    static IEnumerable<FreezPc> FreezSeats(IEnumerable<StudentItem> targets) =>
        targets.Where(t => t.Online).GroupBy(t => t.Mac ?? t.PcName + "|" + t.Ip).Select(pc =>
        {
            var all = pc.ToList();
            var seat = all.OrderBy(t => t.Admin == AdminMode.Elevated ? 0 : t.AdminKeyId == TeacherKey.Id ? 1 : 2).First();
            return new FreezPc { Seat = seat, All = all };
        });

    static string? SetupKey(StudentState? s) => s is null ? null : s.FreezSetup + "|" + s.FreezSetupMessage;

    /// <summary>
    /// Sends FreezSetup.exe to the online PCs and starts it, like a program update. Each PC then installs, reserves space
    /// on C:, freezes it and restarts by itself (twice on 64-bit Windows); its steps show on the tile until C: is frozen.
    /// </summary>
    public async Task<int> FreezInstallAsync(IReadOnlyList<StudentItem> targets, string setupPath)
    {
        var offer = _files.Offer(new[] { setupPath }, FileDestination.Desktop, overwrite: true); // the PC picks its own folder
        var sha = await Task.Run(() => Crypto.FileSha256(setupPath));
        var sends = new List<Task<bool>>();
        int pcs = 0;
        foreach (var pc in FreezSeats(targets))
        {
            var seat = pc.Seat;
            if (!AgentAtLeast(seat, FreezMinVersion))
            {
                seat.Note = L.T("برنامج التلميذ على هذا الحاسوب قديم: حدّثه أولاً ({0} أو أحدث)", FreezMinVersion);
                continue;
            }
            if (seat.Freez == "frozen")
            {
                seat.Note = L.T("✓ تجميد قاعتي مثبّت والحاسوب مجمّد");
                continue;
            }
            if (seat.Freez is null && seat.DeepFreeze is not null)
            {
                seat.Note = L.T("Deep Freeze مثبّت على هذا الحاسوب، فلا يُثبَّت عليه تجميد قاعتي");
                continue;
            }
            if (seat.Admin != AdminMode.Elevated && seat.AdminKeyId != TeacherKey.Id)
            {
                seat.Note = L.T("لا يمكن التثبيت عن بعد: حساب التلميذ ليس حساب مسؤول، وهذا الحاسوب لا يملك مفتاح الأستاذ");
                continue;
            }
            pcs++;
            seat.Note = null;
            seat.FreezInstallSent = true;
            seat.FreezInstallStarted = null;
            seat.FreezInstallBaseline = SetupKey(seat.Reported);
            seat.Progress = L.T("إرسال تجميد قاعتي...");
            var request = seat.Admin == AdminMode.Elevated ? null : SignFor(seat, AdminKind.Setup, FreezSetupArguments, sha);
            sends.Add(Send(seat, MsgType.FreezInstall, new UpgradePayload
            {
                Offer = OfferFor(seat.Session!, offer),
                Sha256 = sha,
                Request = request,
            }));
        }
        Settings.Save();
        await Task.WhenAll(sends);
        Activity = L.T("تثبيت تجميد قاعتي على {0} حاسوب", pcs);
        return pcs;
    }

    void OnFreezInstallResult(StudentItem item, ResultPayload r)
    {
        if (!item.FreezInstallSent) return;
        if (!r.Ok)
        {
            EndFreezInstall(item, r.Message ?? L.T("تعذّر تثبيت تجميد قاعتي"));
            return;
        }
        item.FreezInstallStarted = DateTime.UtcNow;
        item.Progress = L.T("تثبيت تجميد قاعتي...");
    }

    static void EndFreezInstall(StudentItem item, string? note)
    {
        item.FreezInstallSent = false;
        item.FreezInstallStarted = null;
        item.FreezInstallBaseline = null;
        item.Progress = null;
        if (note is not null) item.Note = note;
    }

    /// <summary>
    /// Freeze / thaw / thaw once (each followed by a restart), the panel password, or uninstall. A PC that is frozen is
    /// first restarted thawed and uninstalled when it comes back (<see cref="_freezUninstall"/>).
    /// </summary>
    public async Task FreezAsync(IReadOnlyList<StudentItem> targets, string action, int boots = 0, bool restart = false, string password = "")
    {
        var classKey = Crypto.DeriveClassKey(Settings.ClassPassword ?? Defaults.ClassPassword);
        var sends = new List<Task<bool>>();
        int pcs = 0;
        foreach (var pc in FreezSeats(targets))
        {
            var seat = pc.Seat;
            var all = pc.All;
            if (seat.Freez is null)
            {
                seat.Note = seat.DeepFreeze is not null ? L.T("هذا الحاسوب يستعمل Deep Freeze") : L.T("تجميد قاعتي غير مثبّت على هذا الحاسوب");
                continue;
            }
            if (!AgentAtLeast(seat, FreezMinVersion))
            {
                seat.Note = L.T("برنامج التلميذ على هذا الحاسوب قديم: حدّثه أولاً ({0} أو أحدث)", FreezMinVersion);
                continue;
            }
            string a = action;
            bool r = restart;
            if (action == FreezAction.Uninstall)
            {
                r = true;
                if (seat.Freez == "frozen")
                {
                    _freezUninstall.Add(seat.PcName);
                    a = FreezAction.Thaw;
                }
                else _freezUninstall.Remove(seat.PcName);
            }
            if (r)
            {
                foreach (var t in all)
                {
                    t.DesiredLocked = false; // nothing to re-apply when the PC comes back
                    t.DesiredViewing = false;
                }
            }
            pcs++;
            sends.Add(SendFreez(seat, a, boots, r, password, classKey));
        }
        Settings.Save();
        await Task.WhenAll(sends);
        Activity = action switch
        {
            FreezAction.Freeze => L.T("إعادة التشغيل مع التجميد"),
            FreezAction.Thaw => L.T("إعادة التشغيل بدون تجميد"),
            FreezAction.ThawOnce => L.T("إعادة تشغيل واحدة بدون تجميد"),
            FreezAction.Password => L.T("كلمة سر لوحة التجميد"),
            _ => L.T("إزالة تجميد قاعتي"),
        } + L.T(" (تجميد قاعتي): {0} حاسوب", pcs);
    }

    Task<bool> SendFreez(StudentItem seat, string action, int boots, bool restart, string password, byte[] classKey)
    {
        var tag = FreezPayload.PasswordTag(classKey, action, password);
        seat.FreezRequested = true;
        seat.Note = null;
        return Send(seat, MsgType.Freez, new FreezPayload
        {
            Action = action,
            Boots = boots,
            Restart = restart,
            Password = password,
            Request = SignFor(seat, AdminKind.Freez, FreezPayload.SignedCommand(action, boots, restart, tag)),
        });
    }

    /// <summary>On every hello and state: answers to requests, install progress, pending uninstalls.</summary>
    void CheckFreez(StudentItem item, StudentState? s)
    {
        if (s is null) return;

        if (s.FreezNote != item.FreezNoteSeen)
        {
            item.FreezNoteSeen = s.FreezNote;
            if (item.FreezRequested && s.FreezNote is { } answer)
            {
                item.FreezRequested = false;
                var parts = answer.Split(new[] { '|' }, 3);
                if (parts.Length == 3) item.Note = (parts[1] == "1" ? "✓ " : "") + L.T("تجميد قاعتي: ") + parts[2];
            }
        }

        if (s.Freez == "thawed" && item.Online && _freezUninstall.Remove(item.PcName))
        {
            _ = SendFreez(item, FreezAction.Uninstall, 0, true, "", Crypto.DeriveClassKey(Settings.ClassPassword ?? Defaults.ClassPassword));
            Settings.Save();
        }

        if (!item.FreezInstallSent) return;
        bool changed = SetupKey(s) != item.FreezInstallBaseline;
        bool waitedLong = item.FreezInstallStarted is { } started && DateTime.UtcNow - started > TimeSpan.FromMinutes(2);
        if (!changed && !waitedLong) return;
        switch (s.FreezSetup)
        {
            case "done" when s.Freez == "frozen":
                EndFreezInstall(item, L.T("✓ تجميد قاعتي مثبّت، والحاسوب مجمّد"));
                break;
            case "secure-boot":
                EndFreezInstall(item, L.T("تجميد قاعتي: عطّل Secure Boot في BIOS هذا الحاسوب ثم أعد التثبيت"));
                break;
            case "deep-freeze":
            case "error":
                EndFreezInstall(item, L.T("تجميد قاعتي: ") + (s.FreezSetupMessage ?? L.T("تعذّر التثبيت")));
                break;
            default:
                item.Progress = L.T("تجميد قاعتي: ") + (string.IsNullOrEmpty(s.FreezSetupMessage) ? L.T("جارٍ التثبيت...") : s.FreezSetupMessage);
                break;
        }
    }
}
