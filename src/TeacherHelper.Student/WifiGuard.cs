using System.Collections.Concurrent;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Keeps the PC on the Wi-Fi networks the teacher allows. On another network (or disconnected while an allowed one
/// is in range) a small warning appears and, after a few seconds, the PC is reconnected with its existing profile.
/// <para>
/// Some Wi-Fi cards stop working when they are pushed too hard, so the adapter is touched as little as possible:
/// at most <see cref="MaxAttempts"/> connection requests per incident, spaced out, never two within 10 s, none while
/// Windows is itself connecting, at most <see cref="HourlyCap"/> an hour; never a disconnect, radio switch or scan.
/// The state is only read (a local query) every few seconds.
/// </para>
/// </summary>
sealed class WifiGuard
{
    const int MaxAttempts = 5, HourlyCap = 20;
    static readonly TimeSpan[] Backoff = { TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120) };
    static readonly TimeSpan MinSpacing = TimeSpan.FromSeconds(10);
    static readonly TimeSpan DisconnectGrace = TimeSpan.FromSeconds(10);
    static readonly TimeSpan IdlePoll = TimeSpan.FromSeconds(5), ActivePoll = TimeSpan.FromSeconds(1);
    static readonly TimeSpan MinScanSpacing = TimeSpan.FromSeconds(30);

    public static string DefaultWarning => L.T("لا يُسمح بتغيير شبكة الواي فاي أثناء الحصة. سيتم إرجاعك إلى شبكة القسم.");

    sealed class Rules
    {
        public HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase);
        public string Warning = "";
        public TimeSpan Delay = TimeSpan.FromSeconds(3);
    }

    /// <summary>One time the PC left the allowed networks.</summary>
    sealed class Incident
    {
        public string? From;
        public DateTime Since;
        public DateTime NextAttempt;
        public int Attempts;
        public bool GaveUp;
    }

    readonly Dispatcher _ui;
    readonly Func<bool> _linkUp;
    readonly ConcurrentQueue<WifiEventPayload> _events = new();
    readonly Queue<DateTime> _recentAttempts = new();
    volatile Rules _rules = new();
    volatile Incident? _incident;
    DateTime _disconnectedSince = DateTime.MaxValue, _lastConnect = DateTime.MinValue, _lastScan = DateTime.MinValue;
    bool _paused;
    WifiWarningWindow? _window;
    volatile string? _ssid;

    public WifiGuard(Dispatcher ui, Func<bool> linkUp)
    {
        _ui = ui;
        _linkUp = linkUp;
    }

    /// <summary>Wi-Fi network the PC is on now.</summary>
    public string? Ssid => _ssid;

    /// <summary>The network changed (raised on the UI thread).</summary>
    public event Action? SsidChanged;

    /// <summary>An incident to report was queued (raised on the UI thread).</summary>
    public event Action? EventQueued;

    /// <summary>On a thread of its own, which keeps the <see cref="OwnsAdapter"/> mutex for the agent's whole life.</summary>
    public void Start() => new Thread(Loop) { IsBackground = true, Name = "Wi-Fi guard" }.Start();

    /// <summary>New rules from the teacher (or the saved ones at startup). Also lifts the hourly pause.</summary>
    public void Update(RestrictionsPayload r)
    {
        var rules = new Rules
        {
            Allowed = new HashSet<string>((r.AllowedSsids ?? new List<string>()).Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase),
            Warning = string.IsNullOrWhiteSpace(r.WifiWarning) ? DefaultWarning : r.WifiWarning.Trim(),
            Delay = TimeSpan.FromSeconds(Math.Max(1, Math.Min(120, r.WifiReturnSeconds))),
        };
        _rules = rules;
        lock (_recentAttempts) _paused = false;
    }

    public bool TryDequeueEvent(out WifiEventPayload e) => _events.TryDequeue(out e!);

    /// <summary>For the teacher's checklist: networks this PC sees. A fresh scan at most every 30 s.</summary>
    public async Task<List<WifiNetwork>> ScanAsync()
    {
        return await Task.Run(async () =>
        {
            var status = Wlan.Status();
            if (status is null) return new List<WifiNetwork>();
            // Only the guarding agent asks the card for a scan; another seat reads the list Windows already has.
            if (_owner && DateTime.Now - _lastScan >= MinScanSpacing && !status.Busy)
            {
                _lastScan = DateTime.Now;
                Wlan.Scan(status.Interface);
                await Task.Delay(4000).ConfigureAwait(false);
            }
            return Wlan.Networks(status.Interface)
                .Select(n => new WifiNetwork { Ssid = n.Ssid, Signal = n.Signal, Connected = n.Connected })
                .ToList();
        }).ConfigureAwait(true);
    }

    void Loop()
    {
        while (true)
        {
            bool active = false;
            try { active = Check(); }
            catch (Exception ex) { Log.Error("Wi-Fi check failed", ex); }
            Thread.Sleep(active ? ActivePoll : IdlePoll);
        }
    }

    /// <summary>
    /// Multiseat PCs run one agent per seat but have one Wi-Fi card: only the agent holding this machine-wide mutex
    /// guards it, so the card never gets two agents' connection requests. When that agent ends, Windows releases the
    /// mutex and another seat's agent takes over. (The mutex is owned by whichever thread took it, hence the flag.)
    /// </summary>
    bool OwnsAdapter()
    {
        if (_owner) return true;
        try
        {
            _ownerMutex ??= new Mutex(false, @"Global\TeacherHelper.WifiGuard");
            _owner = _ownerMutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            _owner = true; // the previous guard ended without releasing it
        }
        catch (UnauthorizedAccessException)
        {
            // Created by an administrator agent of another seat: that one guards the card.
        }
        if (_owner) Log.Info("This agent guards the Wi-Fi card");
        return _owner;
    }

    Mutex? _ownerMutex;
    bool _owner;

    /// <summary>One look at the adapter; true while an incident is open (checked more often).</summary>
    bool Check()
    {
        var status = Wlan.Status();
        var ssid = status?.State == WlanState.Connected ? status.Ssid : null;
        if (ssid != _ssid)
        {
            _ssid = ssid;
            Log.Info($"Wi-Fi: {(ssid is null ? "not connected" : "connected to " + ssid)}");
            _ui.InvokeAsync(() => SsidChanged?.Invoke());
        }

        var rules = _rules;
        if (status is null || rules.Allowed.Count == 0 || !OwnsAdapter())
        {
            Close(returned: true, silent: true);
            return false;
        }

        if (ssid is not null && rules.Allowed.Contains(ssid))
        {
            _disconnectedSince = DateTime.MaxValue;
            Close(returned: true);
            return false;
        }

        if (status.Busy) return _incident is not null; // Windows is connecting: wait and see where it lands

        var now = DateTime.Now;
        if (ssid is null)
        {
            // Not connected: Windows usually reconnects on its own within a few seconds. Only step in if an
            // allowed network is in range and the teacher cannot be reached any other way (Ethernet).
            if (_linkUp())
            {
                _disconnectedSince = DateTime.MaxValue;
                Close(returned: true, silent: true);
                return false;
            }
            if (_disconnectedSince == DateTime.MaxValue) _disconnectedSince = now;
            if (_incident is null && now - _disconnectedSince < DisconnectGrace) return false;
            if (_incident is null && Target(status, rules) is null) return false;
        }

        // The student moved to yet another network: a new incident (the hourly cap still applies).
        if (_incident is null || (ssid is not null && ssid != _incident.From))
            Open(ssid, rules, now);

        Step(status, rules, now);
        return true;
    }

    void Open(string? from, Rules rules, DateTime now)
    {
        _incident = new Incident { From = from, Since = now, NextAttempt = now + rules.Delay };
        Log.Info($"Wi-Fi: left the allowed networks ({from ?? "disconnected"})");
        int seconds = (int)Math.Round(rules.Delay.TotalSeconds);
        Show(rules.Warning, L.T("سيتم إرجاعك إلى شبكة القسم خلال {0} ث", seconds));
    }

    void Step(WlanStatus status, Rules rules, DateTime now)
    {
        var inc = _incident!;
        if (inc.GaveUp || now < inc.NextAttempt || now - _lastConnect < MinSpacing) return;

        var target = Target(status, rules);
        if (target is null)
        {
            // Nothing to connect to: no profile, or out of range. The adapter is not touched; look again later.
            inc.NextAttempt = now + Backoff[0];
            Show(rules.Warning, L.T("شبكة القسم غير متوفرة على هذا الحاسوب — اتصل بها يدوياً"));
            return;
        }

        lock (_recentAttempts)
        {
            while (_recentAttempts.Count > 0 && now - _recentAttempts.Peek() > TimeSpan.FromHours(1)) _recentAttempts.Dequeue();
            if (_paused)
            {
                inc.GaveUp = true;
                Show(rules.Warning, L.T("أعد الاتصال بشبكة القسم يدوياً"));
                return;
            }
            if (_recentAttempts.Count >= HourlyCap)
            {
                _paused = true;
                Log.Info("Wi-Fi: too many reconnections this hour, pausing until the teacher sends the rules again");
                GiveUp(rules);
                return;
            }
            _recentAttempts.Enqueue(now);
        }

        inc.Attempts++;
        _lastConnect = now;
        int err = Wlan.Connect(status.Interface, target.ProfileName!);
        Log.Info($"Wi-Fi: attempt {inc.Attempts}/{MaxAttempts} to connect to {target.Ssid}: {(err == 0 ? "requested" : "error " + err)}");
        Show(rules.Warning, L.T("جارٍ الاتصال بشبكة «{0}»...", target.Ssid));

        if (inc.Attempts >= MaxAttempts)
        {
            // Give the last request time to complete before giving up.
            inc.NextAttempt = now + Backoff[Backoff.Length - 1];
            inc.GaveUp = true;
            _ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ =>
            {
                if (_incident == inc && inc.GaveUp) GiveUp(rules);
            });
            return;
        }
        inc.NextAttempt = now + Backoff[Math.Min(inc.Attempts - 1, Backoff.Length - 1)];
    }

    void GiveUp(Rules rules)
    {
        var inc = _incident;
        if (inc is null) return;
        inc.GaveUp = true;
        Log.Info("Wi-Fi: giving up, the student has to reconnect by hand");
        Queue(new WifiEventPayload { FromSsid = inc.From, At = inc.Since, Returned = false });
        Show(rules.Warning, L.T("أعد الاتصال بشبكة القسم يدوياً"));
    }

    /// <summary>Strongest allowed network in range that Windows has a profile for (from the cached list).</summary>
    static WlanNetwork? Target(WlanStatus status, Rules rules) =>
        Wlan.Networks(status.Interface).FirstOrDefault(n => n.ProfileName is not null && rules.Allowed.Contains(n.Ssid));

    void Close(bool returned, bool silent = false)
    {
        var inc = _incident;
        if (inc is null) return;
        _incident = null;
        if (!silent)
        {
            Log.Info($"Wi-Fi: back on an allowed network after {(int)(DateTime.Now - inc.Since).TotalSeconds} s");
            Queue(new WifiEventPayload { FromSsid = inc.From, At = inc.Since, Returned = returned });
        }
        _ui.InvokeAsync(() =>
        {
            _window?.Close();
            _window = null;
        });
    }

    void Queue(WifiEventPayload e)
    {
        _events.Enqueue(e);
        _ui.InvokeAsync(() => EventQueued?.Invoke());
    }

    void Show(string warning, string status) => _ui.InvokeAsync(() =>
    {
        if (_window is null)
        {
            _window = new WifiWarningWindow();
            _window.Show();
        }
        _window.SetText(warning, status);
    });
}
