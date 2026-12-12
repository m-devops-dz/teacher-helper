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
            int existed = 0;
            try
            {
                if (host is null) throw new InvalidOperationException(L.T("عنوان الأستاذ غير معروف"));
                var saved = Download(offer, host, out existed);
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
            _report(new FileProgressPayload { Id = offer.Id, Percent = error is null ? 100 : 0, Done = error is null, Error = error, Existed = existed });
        });
    }

    List<string> Download(FileOfferPayload offer, IPAddress host, out int existed)
    {
        var dir = offer.Destination == FileDestination.Desktop
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : Environment.ExpandEnvironmentVariables(offer.Destination);
        Directory.CreateDirectory(dir);

        // The seats of a multiseat PC get the same offer and may share the folder (D:\TP): they used to write the
        // same partial file at once and leave a corrupted copy. Now one seat at a time per folder; the next one finds
        // the files already there (same content) and does not copy them again.
        using var folderLock = FolderLock.Take(offer.Id, dir);
        existed = 0;
        var saved = new List<string>();
        long total = Math.Max(1, offer.Files.Sum(f => f.Size)), before = 0;
        var lastReport = DateTime.MinValue;
        for (int i = 0; i < offer.Files.Count; i++)
        {
            var file = offer.Files[i];
            var name = SafeName(file.Name);
            var target = Path.Combine(dir, name);
            if (file.Size > 0) CheckFreeSpace(dir, file.Size, name);
            if (file.Sha256 is not null && SameContent(target, file))
            {
                Log.Info($"{target} is already there with the same content");
                existed++;
                saved.Add(target);
                before += file.Size;
                continue;
            }

            // Per user too: the seats never write the same partial file.
            var part = Path.Combine(dir, $".{name}.{offer.Id.Substring(0, Math.Min(8, offer.Id.Length))}.{SafeName(Environment.UserName)}.part");
            long doneBefore = before;
            for (int pass = 1; ; pass++)
            {
                DownloadOne(offer, i, file.Size, host, part, received =>
                {
                    if (DateTime.Now - lastReport < TimeSpan.FromSeconds(1)) return;
                    lastReport = DateTime.Now;
                    _report(new FileProgressPayload { Id = offer.Id, Percent = (int)Math.Min(100, (doneBefore + received) * 100 / total) });
                });
                if (file.Sha256 is null || Crypto.SameText(Crypto.FileSha256(part), file.Sha256)) break;
                File.Delete(part);
                if (pass == 2) throw new InvalidDataException(L.T("وصل «{0}» تالفاً مرتين", name));
                Log.Info($"{name} arrived damaged; downloading it again");
            }
            File.SetAttributes(part, FileAttributes.Normal);
            if (File.Exists(target))
            {
                if (offer.Overwrite) DeleteInUse(target, offer.CloseUsers);
                else target = FreeName(dir, name);
            }
            File.Move(part, target);
            Log.Info($"Received {target} ({file.Size} bytes)");
            saved.Add(target);
            before += file.Size;
        }
        return saved;
    }

    /// <summary>A clear message instead of a half-written file when the disk (or a FAT32 volume) cannot hold it.</summary>
    static void CheckFreeSpace(string dir, long size, string name)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir)));
            var part = Directory.GetFiles(dir, $".{name}.*.part").Sum(p => new FileInfo(p).Length);
            if (drive.AvailableFreeSpace + part < size)
                throw new IOException(L.T("لا توجد مساحة كافية على القرص {0} لحفظ «{1}» ({2:0.#} غ.ب)", drive.Name, name, size / 1073741824.0));
            if (size >= 4294967296L && string.Equals(drive.DriveFormat, "FAT32", StringComparison.OrdinalIgnoreCase))
                throw new IOException(L.T("القرص {0} بنظام FAT32 لا يقبل ملفاً أكبر من 4 غ.ب", drive.Name));
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            // drive information not available (network path...): try anyway
        }
    }

    static bool SameContent(string path, OfferedFile file)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length == file.Size && Crypto.SameText(Crypto.FileSha256(path), file.Sha256);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Deletes the old file; one open in a program (Excel locks its workbook) is closed first when allowed.</summary>
    static void DeleteInUse(string path, bool closeUsers)
    {
        try
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var users = FileUsers.Names(path);
            if (!closeUsers || users.Count == 0)
            {
                throw new IOException(users.Count > 0
                    ? L.T("«{0}» مفتوح في {1} (فعّل «إغلاق البرنامج الذي يستعمل الملف»)", Path.GetFileName(path), string.Join(L.T("، "), users))
                    : L.T("تعذر استبدال «{0}»: {1}", Path.GetFileName(path), ex.Message), ex);
            }
        }
        FileUsers.Close(path);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(500); // the killed program lets go of the file a moment later
            }
        }
    }

    /// <summary>One seat of the PC at a time writes an offer into a folder (a mutex for all sessions).</summary>
    sealed class FolderLock : IDisposable
    {
        Mutex? _mutex;

        public static FolderLock Take(string offerId, string dir)
        {
            var key = Crypto.Sha256Hex(Encoding.UTF8.GetBytes(offerId + "|" + Path.GetFullPath(dir).TrimEnd('\\').ToLowerInvariant()));
            var result = new FolderLock();
            try
            {
                var m = new Mutex(false, @"Global\TeacherHelper.Files." + key.Substring(0, 24));
                bool owned;
                try { owned = m.WaitOne(TimeSpan.FromMinutes(30)); }
                catch (AbandonedMutexException) { owned = true; }
                if (owned) result._mutex = m;
                else m.Dispose();
            }
            catch (Exception ex)
            {
                Log.Info($"File lock not available ({ex.Message}); receiving without it");
            }
            return result;
        }

        public void Dispose()
        {
            if (_mutex is null) return;
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
            _mutex.Dispose();
            _mutex = null;
        }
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
                if (remaining < 0) throw new InvalidOperationException(L.T("رفض الأستاذ الطلب (انتهى الإرسال؟)"));
                tcp.ReceiveTimeout = 60000;

                using (var fs = new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    if (offset == 0) File.SetAttributes(part, FileAttributes.Hidden);
                    var buffer = new byte[1 << 16];
                    while (remaining > 0)
                    {
                        int n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                        if (n == 0) throw new EndOfStreamException(L.T("انقطع الاتصال"));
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
            if (n == 0) throw new EndOfStreamException(L.T("انقطع الاتصال"));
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
