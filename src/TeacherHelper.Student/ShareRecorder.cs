using System.Diagnostics;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Keeps the last share of the teacher's screen (the H.264 stream exactly as it arrived, nothing extra on the
/// network) so the student can watch it again after it ends (<see cref="ReplayPlayer"/>). When the teacher's pointer is
/// sent apart from the video, its positions are kept too, each stamped with the video time it was seen at (the PTS
/// of the last frame received), so the replay draws it where it was. Not used for RDP shares (no stream here).
/// </summary>
sealed class ShareRecorder
{
    const int PacketSize = 188;
    /// <summary>MPEG-TS times are 33-bit counts of 1/90000 s: they wrap every ~26.5 h.</summary>
    const double PtsWrap = 8589934592.0 / 90000;
    const long MaxBytes = 1536L * 1024 * 1024;
    /// <summary>Free space needed to start (a 10-minute share is about 100 MB); recording stops below half of it.</summary>
    const long MinFreeBytes = 300L * 1024 * 1024;
    /// <summary>Less than this has nothing to watch again (no picture yet). Kept short: a short share still replaces the last one.</summary>
    const double MinSeconds = 1;

    readonly object _gate = new();
    readonly byte[] _partial = new byte[PacketSize];
    readonly List<CursorEvent> _cursor = new();
    readonly Dictionary<string, CursorShapePayload> _shapes = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    int _partialLength;
    FileStream? _file;
    long _bytes, _nextSpaceCheck;
    double? _lastPts, _firstPts;
    double _lastPtsAt, _lastWriteAt, _seconds;

    public readonly struct CursorEvent
    {
        public CursorEvent(double time, ShareCursorPayload position)
        {
            Time = time;
            Position = position;
        }

        /// <summary>Video time in seconds, modulo <see cref="PtsWrap"/>.</summary>
        public double Time { get; }
        public ShareCursorPayload Position { get; }
    }

    public static string FilePath => Path.Combine(AppPaths.LocalDir, "replay.ts");

    public int TeacherWidth { get; private set; }
    public int TeacherHeight { get; private set; }
    public bool SeparateCursor { get; private set; }
    public bool IsRecording { get { lock (_gate) return _file is not null; } }

    /// <summary>Seconds of video received (pauses of the stream not counted).</summary>
    public double Seconds { get { lock (_gate) return _seconds; } }

    /// <summary>Video time (ffplay's clock) of the first frame recorded.</summary>
    public double StartTime { get { lock (_gate) return _firstPts ?? 0; } }

    /// <summary>
    /// Length of the video by its own clock; the time received when that clock jumped (the teacher's capture
    /// restarted during the share).
    /// </summary>
    public double Duration
    {
        get
        {
            lock (_gate)
            {
                if (_firstPts is not { } first || _lastPts is not { } last) return _seconds;
                double d = Wrap(last - first);
                return d < 1 || d > _seconds * 2 + 10 ? _seconds : d;
            }
        }
    }

    /// <summary>Position in the recording, 0..<see cref="Duration"/>, for a time of ffplay's clock.</summary>
    public double PositionOf(double videoTime)
    {
        double d = Duration;
        double p = Wrap(videoTime - StartTime);
        return p > d + 5 ? 0 : Math.Min(p, d);
    }

    /// <summary>A finished recording long enough to watch.</summary>
    public bool HasReplay
    {
        get
        {
            lock (_gate) return _file is null && _seconds >= MinSeconds && File.Exists(FilePath);
        }
    }

    /// <summary>A new share: the recording of the previous one goes.</summary>
    public void Begin(SharePayload share)
    {
        Clear();
        lock (_gate)
        {
            Note(share);
            try
            {
                Directory.CreateDirectory(AppPaths.LocalDir);
                long free = FreeSpace();
                if (free < MinFreeBytes)
                {
                    Log.Info($"Share not recorded: only {free / 1024 / 1024} MB free on {Path.GetPathRoot(AppPaths.LocalDir)}");
                    return;
                }
                _file = new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024);
                _nextSpaceCheck = 64L * 1024 * 1024;
                Log.Info("Recording the share for replay");
            }
            catch (Exception ex)
            {
                Log.Error("Share recording could not start", ex);
                _file = null;
            }
        }
    }

    /// <summary>The same share sent again (reconnection, pointer mode changed): the recording goes on.</summary>
    public void Continue(SharePayload share)
    {
        lock (_gate) Note(share);
    }

    void Note(SharePayload share)
    {
        if (share.ScreenWidth > 0 && share.ScreenHeight > 0)
        {
            TeacherWidth = share.ScreenWidth;
            TeacherHeight = share.ScreenHeight;
        }
        SeparateCursor |= share.SeparateCursor;
    }

    /// <summary>The share ended: the file is complete.</summary>
    public void End()
    {
        lock (_gate)
        {
            if (_file is null) return;
            try { _file.Dispose(); } catch (Exception ex) { Log.Error("Share recording not closed", ex); }
            _file = null;
            _partialLength = 0;
            Log.Info($"Share recorded: {_seconds:0} s, {_bytes / 1024 / 1024} MB, {_cursor.Count} pointer positions");
        }
    }

    /// <summary>Forgets the recording (new share, or removed by the teacher).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            try { _file?.Dispose(); } catch { }
            _file = null;
            _bytes = 0;
            _seconds = 0;
            _partialLength = 0;
            _lastPts = null;
            _firstPts = null;
            _cursor.Clear();
            _shapes.Clear();
            SeparateCursor = false;
        }
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch (Exception ex)
        {
            Log.Error("Old share recording not deleted", ex);
        }
    }

    /// <summary>The video as it arrives (receive thread). Never throws.</summary>
    public void Write(byte[] buffer, int offset, int count)
    {
        lock (_gate)
        {
            if (_file is null) return;
            try
            {
                double now = _clock.Elapsed.TotalSeconds;
                if (_bytes > 0 && now - _lastWriteAt < 2) _seconds += now - _lastWriteAt;
                _lastWriteAt = now;

                _file.Write(buffer, offset, count);
                _bytes += count;
                Parse(buffer, offset, count, now);

                if (_bytes > MaxBytes)
                {
                    Log.Info("Share recording stopped: size limit reached");
                    EndLocked();
                }
                else if (_bytes > _nextSpaceCheck)
                {
                    _nextSpaceCheck = _bytes + 64L * 1024 * 1024;
                    if (FreeSpace() < MinFreeBytes / 2)
                    {
                        Log.Info("Share recording stopped: disk almost full");
                        EndLocked();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Share recording failed", ex);
                EndLocked();
            }
        }
    }

    void EndLocked()
    {
        try { _file?.Dispose(); } catch { }
        _file = null;
    }

    public void AddShape(CursorShapePayload shape)
    {
        lock (_gate)
            if (_file is not null) _shapes[shape.Id] = shape;
    }

    /// <summary>A pointer position: stamped with the video time on the screen now.</summary>
    public void AddCursor(ShareCursorPayload position)
    {
        lock (_gate)
        {
            if (_file is null || _lastPts is not { } pts) return;
            double since = Math.Min(1, _clock.Elapsed.TotalSeconds - _lastPtsAt);
            _cursor.Add(new CursorEvent(Wrap(pts + since), position));
        }
    }

    public IReadOnlyCollection<CursorShapePayload> Shapes { get { lock (_gate) return _shapes.Values.ToList(); } }

    /// <summary>Where the pointer was at this video time (ffplay's clock), or null before the first position.</summary>
    public ShareCursorPayload? CursorAt(double videoTime)
    {
        double t = Wrap(videoTime);
        lock (_gate)
        {
            // The times only go up, except after the teacher's capture restarted (rare): a binary search is enough.
            int lo = 0, hi = _cursor.Count - 1, found = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (_cursor[mid].Time <= t)
                {
                    found = mid;
                    lo = mid + 1;
                }
                else hi = mid - 1;
            }
            return found < 0 ? null : _cursor[found].Position;
        }
    }

    static double Wrap(double seconds)
    {
        double w = seconds % PtsWrap;
        return w < 0 ? w + PtsWrap : w;
    }

    static long FreeSpace()
    {
        try { return new DriveInfo(Path.GetPathRoot(AppPaths.LocalDir)!).AvailableFreeSpace; }
        catch { return long.MaxValue; }
    }

    // ---------------------------------------------------------------- MPEG-TS: time of the frames received

    void Parse(byte[] b, int offset, int count, double now)
    {
        int i = offset, end = offset + count;
        if (_partialLength > 0)
        {
            int n = Math.Min(PacketSize - _partialLength, count);
            Buffer.BlockCopy(b, i, _partial, _partialLength, n);
            _partialLength += n;
            i += n;
            if (_partialLength < PacketSize) return;
            Packet(_partial, 0, now);
            _partialLength = 0;
        }
        while (i < end)
        {
            if (b[i] != 0x47)
            {
                i++; // lost the packet boundaries (a datagram dropped mid-packet): find the next sync byte
                continue;
            }
            if (end - i < PacketSize)
            {
                Buffer.BlockCopy(b, i, _partial, 0, end - i);
                _partialLength = end - i;
                return;
            }
            Packet(b, i, now);
            i += PacketSize;
        }
    }

    /// <summary>Takes the PTS of a video PES header that starts in this packet.</summary>
    void Packet(byte[] p, int o, double now)
    {
        if ((p[o + 1] & 0x40) == 0) return; // no payload start
        int adaptation = (p[o + 3] >> 4) & 3;
        if (adaptation is 0 or 2) return; // no payload
        int k = o + 4;
        if (adaptation == 3) k += 1 + p[o + 4];
        if (k + 14 > o + PacketSize) return;
        if (p[k] != 0 || p[k + 1] != 0 || p[k + 2] != 1) return;
        int stream = p[k + 3];
        if (stream < 0xE0 || stream > 0xEF) return; // not video
        if ((p[k + 7] & 0x80) == 0) return; // no PTS
        long pts = ((long)((p[k + 9] >> 1) & 7) << 30) | ((long)p[k + 10] << 22) | ((long)(p[k + 11] >> 1) << 15)
            | ((long)p[k + 12] << 7) | (long)(p[k + 13] >> 1);
        _lastPts = pts / 90000.0;
        _firstPts ??= _lastPts;
        _lastPtsAt = now;
    }
}
