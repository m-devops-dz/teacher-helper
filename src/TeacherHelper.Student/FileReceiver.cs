using System.Net;
using System.Net.Sockets;
using System.Text;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Downloads the files the teacher sends, straight from the teacher's file server. A dropped Wi-Fi connection
/// resumes where it stopped (the partial file is kept, hidden, next to the destination).
/// </summary>
sealed class FileReceiver
{
    const int MaxAttempts = 20;
    static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    readonly Action<FileProgressPayload> _report;
    readonly HashSet<string> _running = new();
    readonly HashSet<string> _done = new();

    public FileReceiver(Action<FileProgressPayload> report) => _report = report;

    /// <summary>
    /// Starts the download in the background; an offer already running or finished is not repeated.
    /// <paramref name="received"/> gets the saved files (on a background thread) before the final progress report.
    /// </summary>
    public void Receive(FileOfferPayload offer, IPAddress? teacher, Action<List<string>>? received = null)
    {
        lock (_running)
        {
            if (_done.Contains(offer.Id))
            {
                _report(new FileProgressPayload { Id = offer.Id, Percent = 100, Done = true });
                return;
            }
            if (!_running.Add(offer.Id)) return;
        }

        var host = IPAddress.TryParse(offer.Host, out var h) ? h : teacher;
        _ = Task.Run(() =>
        {
            string? error = null;
            try
            {
                if (host is null) throw new InvalidOperationException("عنوان الأستاذ غير معروف");
                var saved = Download(offer, host);
                received?.Invoke(saved);
            }
            catch (Exception ex)
            {
                Log.Error($"File transfer {offer.Id} failed", ex);
                error = ex.Message;
            }
            lock (_running)
            {
                _running.Remove(offer.Id);
                if (error is null) _done.Add(offer.Id);
            }
            _report(new FileProgressPayload { Id = offer.Id, Percent = error is null ? 100 : 0, Done = error is null, Error = error });
        });
    }

    List<string> Download(FileOfferPayload offer, IPAddress host)
    {
        var saved = new List<string>();
        var dir = offer.Destination == FileDestination.Desktop
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : Environment.ExpandEnvironmentVariables(offer.Destination);
        Directory.CreateDirectory(dir);

        long total = Math.Max(1, offer.Files.Sum(f => f.Size)), before = 0;
        var lastReport = DateTime.MinValue;
        for (int i = 0; i < offer.Files.Count; i++)
        {
            var file = offer.Files[i];
            var name = SafeName(file.Name);
            var part = Path.Combine(dir, $".{name}.{offer.Id.Substring(0, Math.Min(8, offer.Id.Length))}.part");
            long doneBefore = before;
            DownloadOne(offer, i, file.Size, host, part, received =>
            {
                if (DateTime.Now - lastReport < TimeSpan.FromSeconds(1)) return;
                lastReport = DateTime.Now;
                _report(new FileProgressPayload { Id = offer.Id, Percent = (int)((doneBefore + received) * 100 / total) });
            });
            File.SetAttributes(part, FileAttributes.Normal);
            var target = Path.Combine(dir, name);
            if (File.Exists(target))
            {
                if (offer.Overwrite) File.Delete(target);
                else target = FreeName(dir, name);
            }
            File.Move(part, target);
            Log.Info($"Received {target} ({file.Size} bytes)");
            saved.Add(target);
            before += file.Size;
        }
        return saved;
    }

    static void DownloadOne(FileOfferPayload offer, int index, long size, IPAddress host, string part, Action<long> progress)
    {
        for (int attempt = 1; ; attempt++)
        {
            long offset = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (offset > size) { File.Delete(part); offset = 0; }
            if (offset == size && size > 0) return;
            try
            {
                using var tcp = new TcpClient(AddressFamily.InterNetwork);
                NetUtil.ConnectAsync(tcp, host, offer.Port, TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                // The teacher serves a few PCs at a time; the others wait for a free slot (possibly minutes).
                tcp.ReceiveTimeout = (int)TimeSpan.FromMinutes(30).TotalMilliseconds;
                var stream = tcp.GetStream();
                var header = Encoding.UTF8.GetBytes($"{offer.Id}\n{offer.Token}\n{index}\n{offset}\n");
                stream.Write(header, 0, header.Length);

                var lengthBytes = ReadExactly(stream, 8);
                long remaining = BitConverter.ToInt64(lengthBytes, 0);
                if (remaining < 0) throw new InvalidOperationException("رفض الأستاذ الطلب (انتهى الإرسال؟)");
                tcp.ReceiveTimeout = 60000;

                using (var fs = new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    if (offset == 0) File.SetAttributes(part, FileAttributes.Hidden);
                    var buffer = new byte[1 << 16];
                    while (remaining > 0)
                    {
                        int n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                        if (n == 0) throw new EndOfStreamException("انقطع الاتصال");
                        fs.Write(buffer, 0, n);
                        remaining -= n;
                        offset += n;
                        progress(offset);
                    }
                }
                return;
            }
            catch (Exception ex) when (attempt < MaxAttempts && ex is IOException or SocketException or TimeoutException or EndOfStreamException)
            {
                Log.Info($"File download interrupted ({ex.Message}); retrying from {offset}");
                Thread.Sleep(RetryDelay);
            }
        }
    }

    static byte[] ReadExactly(Stream stream, int count)
    {
        var buffer = new byte[count];
        for (int offset = 0; offset < count;)
        {
            int n = stream.Read(buffer, offset, count - offset);
            if (n == 0) throw new EndOfStreamException("انقطع الاتصال");
            offset += n;
        }
        return buffer;
    }

    /// <summary>Only the file name: a name such as "..\..\x" from the network must not escape the folder.</summary>
    static string SafeName(string name)
    {
        var n = Path.GetFileName(name ?? "");
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        return string.IsNullOrWhiteSpace(n) || n.Trim('.').Length == 0 ? "file" : n;
    }

    static string FreeName(string dir, string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}
