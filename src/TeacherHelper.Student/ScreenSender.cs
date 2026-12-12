using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TeacherHelper.Shared;
using Screen = System.Windows.Forms.Screen;

namespace TeacherHelper.Student;

/// <summary>
/// While the teacher watches this PC: FFmpeg captures the screen (GDI, works on Windows 7), compresses it with
/// x264 and the bytes go over one TCP connection to the teacher (the FFmpeg build has no network code of its own).
/// Runs below normal priority while the teacher only watches (the student's own work stays smooth), at normal
/// priority while the teacher controls the PC (a busy program must not freeze the picture the teacher steers by).
/// </summary>
sealed class ScreenSender
{
    readonly object _gate = new();
    Process? _ffmpeg;
    TcpClient? _tcp;

    /// <summary>The stream stopped by itself (teacher closed the viewer, network lost, FFmpeg failed).</summary>
    public event Action? Ended;

    public bool IsSending
    {
        get { lock (_gate) return _ffmpeg is not null; }
    }

    public static string? FfmpegPath
    {
        get
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            return File.Exists(path) ? path : null;
        }
    }

    public async Task StartAsync(ViewStartPayload view, IPAddress teacher)
    {
        Stop();
        var exe = FfmpegPath ?? throw new FileNotFoundException(L.T("ffmpeg.exe غير موجود — أعد تثبيت برنامج التلميذ"));

        // A small send buffer keeps the picture current on slow Wi-Fi: when the network cannot keep up, FFmpeg waits
        // (and captures a fresh screen afterwards) instead of seconds of old pictures queuing up in the socket.
        var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true, SendBufferSize = 64 * 1024 };
        await NetUtil.ConnectAsync(tcp, teacher, view.Port, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        var stream = tcp.GetStream();
        var hello = Encoding.ASCII.GetBytes(view.Token + "\n");
        await stream.WriteAsync(hello, 0, hello.Length).ConfigureAwait(false);

        var args = BuildArguments(view);
        Log.Info($"Sending the screen to the teacher: ffmpeg {args}");
        var proc = Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        })!;
        try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) Log.Info("ffmpeg: " + e.Data);
        };
        proc.BeginErrorReadLine();

        lock (_gate)
        {
            _ffmpeg = proc;
            _tcp = tcp;
        }
        new Thread(() => Pump(proc, tcp)) { IsBackground = true, Name = "ScreenSender" }.Start();
    }

    /// <summary>Normal priority while the teacher controls this PC, below normal otherwise.</summary>
    public void SetControlled(bool controlled)
    {
        lock (_gate)
        {
            try
            {
                if (_ffmpeg is { HasExited: false } p)
                    p.PriorityClass = controlled ? ProcessPriorityClass.Normal : ProcessPriorityClass.BelowNormal;
            }
            catch { }
        }
    }

    public void Stop()
    {
        Process? proc;
        TcpClient? tcp;
        lock (_gate)
        {
            proc = _ffmpeg;
            tcp = _tcp;
            _ffmpeg = null;
            _tcp = null;
        }
        if (proc is not null)
        {
            try { if (!proc.HasExited) proc.Kill(); } catch { }
            proc.Dispose();
            Log.Info("Screen no longer sent to the teacher");
        }
        try { tcp?.Close(); } catch { }
    }

    void Pump(Process proc, TcpClient tcp)
    {
        try
        {
            var output = proc.StandardOutput.BaseStream;
            var stream = tcp.GetStream();
            var buffer = new byte[64 * 1024];
            int n;
            while ((n = output.Read(buffer, 0, buffer.Length)) > 0)
                stream.Write(buffer, 0, n);
        }
        catch (Exception ex)
        {
            Log.Info($"Screen stream ended: {ex.Message}");
        }

        bool mine;
        lock (_gate) mine = ReferenceEquals(proc, _ffmpeg);
        if (!mine) return;
        Stop();
        Ended?.Invoke();
    }

    static string BuildArguments(ViewStartPayload v)
    {
        var screen = Screen.PrimaryScreen.Bounds;
        int fps = Math.Max(2, Math.Min(30, v.Fps));
        int kbps = Math.Max(200, Math.Min(6000, v.BitrateKbps));
        int maxHeight = Math.Max(360, v.MaxHeight);
        var filter = screen.Height <= maxHeight
            ? "-vf crop=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p"
            : $"-vf scale=-2:{maxHeight / 2 * 2}:flags=bicubic,format=yuv420p";

        // Same recipe as the teacher's screen sharing (ScreenCaster): constant quality capped at the bitrate, so a
        // still screen costs almost nothing on the Wi-Fi; intra refresh instead of big key frames. CRF 21 and a
        // buffer of two seconds' worth: the first (key) frame of a 1080p screen fits, so text is sharp at once
        // instead of starting blurred. One more key frame at 1 s in case the decoder missed the first one.
        return $"-hide_banner -loglevel error -f gdigrab -framerate {fps} -draw_mouse 1 " +
               $"-offset_x {screen.X} -offset_y {screen.Y} -video_size {screen.Width}x{screen.Height} -i desktop " +
               $"{filter} -c:v libx264 -preset superfast -tune zerolatency -sc_threshold 0 -g {fps * 5} -intra-refresh 1 " +
               "-force_key_frames expr:lt(t,2)*gte(t,n_forced) " +
               $"-crf 21 -maxrate {kbps}k -bufsize {kbps * 2}k -an " +
               "-f mpegts -muxdelay 0 -muxpreload 0 -flush_packets 1 pipe:1";
    }
}
