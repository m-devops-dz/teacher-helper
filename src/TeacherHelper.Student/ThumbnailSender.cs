using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using TeacherHelper.Shared;
using Screen = System.Windows.Forms.Screen;

namespace TeacherHelper.Student;

/// <summary>
/// Sends a small JPEG of the screen to the teacher every few seconds, only when the picture changed
/// (an idle PC costs nothing on the Wi-Fi). Paused while the teacher's screen is shown.
/// </summary>
sealed class ThumbnailSender
{
    readonly Action<ThumbnailPayload> _send;
    readonly Func<bool> _paused;
    CancellationTokenSource? _cts;

    public ThumbnailSender(Action<ThumbnailPayload> send, Func<bool> paused)
    {
        _send = send;
        _paused = paused;
    }

    public void Start(ThumbStartPayload request)
    {
        Stop();
        var cts = new CancellationTokenSource();
        _cts = cts;
        int width = Math.Max(120, Math.Min(640, request.Width));
        var interval = TimeSpan.FromMilliseconds(Math.Max(1000, request.IntervalMs));
        _ = Task.Run(() => LoopAsync(width, interval, cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
    }

    async Task LoopAsync(int width, TimeSpan interval, CancellationToken ct)
    {
        string? lastHash = null;
        bool failing = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // A stopped multiseat seat is only disconnected: no screen to capture until it starts again.
                if (!_paused() && !ShellLauncher.SessionDisconnected)
                {
                    var jpeg = Capture(width);
                    failing = false;
                    var hash = Crypto.Sha256Hex(jpeg);
                    if (hash != lastHash && !ct.IsCancellationRequested)
                    {
                        lastHash = hash;
                        _send(new ThumbnailPayload { Data = Convert.ToBase64String(jpeg) });
                    }
                }
            }
            catch (Exception ex)
            {
                // Secure desktop (UAC, Ctrl+Alt+Del) or locked session: nothing to capture right now. Logged once.
                if (!failing) Log.Info($"Thumbnail skipped: {ex.Message}");
                failing = true;
            }
            try { await Task.Delay(interval, ct).ConfigureAwait(false); }
            catch (TaskCanceledException) { return; }
        }
    }

    static byte[] Capture(int width)
    {
        var bounds = Screen.PrimaryScreen.Bounds;
        int height = Math.Max(1, (int)Math.Round(bounds.Height * (double)width / bounds.Width));
        using var full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(full))
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);

        using var small = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(full, 0, 0, width, height);
        }

        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, 60L);
        using var ms = new MemoryStream();
        small.Save(ms, codec, parameters);
        return ms.ToArray();
    }
}
