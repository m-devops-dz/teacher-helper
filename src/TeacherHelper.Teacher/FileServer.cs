using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Serves the files sent to students and receives files uploaded by students over TCP (<see cref="Ports.Files"/>).
/// </summary>
sealed class FileServer
{
    const int Slots = 4;

    readonly ConcurrentDictionary<string, Transfer> _transfers = new();
    readonly ConcurrentDictionary<string, UploadSession> _uploads = new();
    readonly SemaphoreSlim _slots = new(Slots, Slots);
    TcpListener? _listener;

    sealed class Transfer
    {
        public string Token = "";
        public List<string> Paths = new();
    }

    sealed class UploadSession
    {
        public string Id = "";
        public string Token = "";
        public string TargetDir = "";
        public List<OfferedFile> Files = new();
        public bool[] Started = new bool[0];
        public bool[] Done = new bool[0];
        public long[] ReceivedPerFile = new long[0];
        public List<string> Saved = new();
        public long TotalBytes;
        public DateTime LastProgress = DateTime.MinValue;
        public bool Finished;
        public Action<int>? OnProgress;
        public Action<bool, string?, List<string>>? OnDone;
        public readonly object Gate = new();
    }

    /// <summary>
    /// Registers the files and returns the offer (without the per-student host address). <paramref name="hashes"/>
    /// (SHA-256 of each file, same order) let the PCs check what arrived and skip a file they already have.
    /// </summary>
    public FileOfferPayload Offer(IReadOnlyList<string> paths, string destination, bool overwrite, IReadOnlyList<string?>? hashes = null)
    {
        EnsureListening();
        var id = Crypto.NewNonce();
        var transfer = new Transfer { Token = Crypto.NewNonce(), Paths = paths.ToList() };
        _transfers[id] = transfer;
        return new FileOfferPayload
        {
            Id = id,
            Token = transfer.Token,
            Destination = destination,
            Overwrite = overwrite,
            Files = paths.Select((p, i) => new OfferedFile
            {
                Name = Path.GetFileName(p), Size = new FileInfo(p).Length, Sha256 = hashes?[i],
            }).ToList(),
        };
    }

    /// <summary>Registers an expected upload from a student and returns its per-transfer token.</summary>
    public string AcceptUpload(string id, string targetDir, List<OfferedFile> files,
        Action<int>? onProgress, Action<bool, string?, List<string>>? onDone)
    {
        EnsureListening();
        var token = Crypto.NewNonce();
        var session = new UploadSession
        {
            Id = id,
            Token = token,
            TargetDir = targetDir,
            Files = files,
            Started = new bool[files.Count],
            Done = new bool[files.Count],
            ReceivedPerFile = new long[files.Count],
            TotalBytes = Math.Max(1, files.Sum(f => Math.Max(0, f.Size))),
            OnProgress = onProgress,
            OnDone = onDone,
        };
        _uploads[id] = session;
        return token;
    }

    void EnsureListening()
    {
        if (_listener is not null) return;
        _listener = NetUtil.Listen(Ports.Files);
        _ = Task.Run(AcceptLoopAsync);
    }

    async Task AcceptLoopAsync()
    {
        while (true)
        {
            try
            {
                var tcp = await _listener!.AcceptTcpClientAsync().ConfigureAwait(false);
                _ = Task.Run(() => ServeAsync(tcp));
            }
            catch (Exception ex)
            {
                Log.Error("File server accept failed", ex);
                await Task.Delay(1000).ConfigureAwait(false);
            }
        }
    }

    async Task ServeAsync(TcpClient tcp)
    {
        using (tcp)
        {
            try
            {
                tcp.SendBufferSize = 256 * 1024;
                tcp.ReceiveBufferSize = 256 * 1024;
                var stream = tcp.GetStream();
                var first = await ReadLineAsync(stream).ConfigureAwait(false);
                if (first == "UPLOAD")
                {
                    await ReceiveUploadAsync(stream).ConfigureAwait(false);
                    return;
                }

                var rest = await ReadLinesAsync(stream, 3).ConfigureAwait(false);
                var id = first;
                if (!_transfers.TryGetValue(id, out var transfer) || !Crypto.SameText(rest[0], transfer.Token)
                    || !int.TryParse(rest[1], out int index) || index < 0 || index >= transfer.Paths.Count
                    || !long.TryParse(rest[2], out long offset) || offset < 0)
                {
                    await stream.WriteAsync(BitConverter.GetBytes(-1L), 0, 8).ConfigureAwait(false);
                    return;
                }

                await _slots.WaitAsync().ConfigureAwait(false);
                try
                {
                    using var file = new FileStream(transfer.Paths[index], FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                        1 << 16, FileOptions.SequentialScan);
                    offset = Math.Min(offset, file.Length);
                    file.Position = offset;
                    await stream.WriteAsync(BitConverter.GetBytes(file.Length - offset), 0, 8).ConfigureAwait(false);
                    await file.CopyToAsync(stream, 1 << 16).ConfigureAwait(false);
                }
                finally
                {
                    _slots.Release();
                }
            }
            catch (Exception ex)
            {
                Log.Info($"File transfer with {tcp.Client?.RemoteEndPoint} ended: {ex.Message}");
            }
        }
    }

    async Task ReceiveUploadAsync(NetworkStream stream)
    {
        var lines = await ReadLinesAsync(stream, 4).ConfigureAwait(false);
        var id = lines[0];
        var token = lines[1];
        if (!_uploads.TryGetValue(id, out var session) || !Crypto.SameText(token, session.Token)
            || !int.TryParse(lines[2], out int index) || index < 0 || index >= session.Files.Count
            || !long.TryParse(lines[3], out long size) || size < 0 || size != session.Files[index].Size)
        {
            await stream.WriteAsync(BitConverter.GetBytes(-1L), 0, 8).ConfigureAwait(false);
            return;
        }

        var expected = session.Files[index];
        bool alreadyBusy;
        lock (session.Gate)
        {
            alreadyBusy = session.Finished || session.Started[index] || session.Done[index];
            if (!alreadyBusy) session.Started[index] = true;
        }
        if (alreadyBusy)
        {
            await stream.WriteAsync(BitConverter.GetBytes(-1L), 0, 8).ConfigureAwait(false);
            return;
        }

        string? partPath = null;
        try
        {
            Directory.CreateDirectory(session.TargetDir);
            var safeName = SafeName(expected.Name);
            CheckFreeSpace(session.TargetDir, size, safeName);
            var shortId = id.Substring(0, Math.Min(8, id.Length));
            partPath = Path.Combine(session.TargetDir, $".{safeName}.{shortId}.{index}.part");

            var buffer = new byte[1 << 16];
            long remaining = size;
            using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                File.SetAttributes(partPath, FileAttributes.Hidden);
                while (remaining > 0)
                {
                    var readTask = stream.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (await Task.WhenAny(readTask, Task.Delay(60000)).ConfigureAwait(false) != readTask)
                        throw new IOException(L.T("انتهت مهلة استقبال الملف"));
                    int n = await readTask.ConfigureAwait(false);
                    if (n == 0) throw new EndOfStreamException(L.T("انقطع الاتصال قبل اكتمال الملف"));
                    await fs.WriteAsync(buffer, 0, n).ConfigureAwait(false);
                    remaining -= n;
                    ReportUploadProgress(session, index, size - remaining);
                }
            }

            if (!string.IsNullOrEmpty(expected.Sha256) && !Crypto.SameText(Crypto.FileSha256(partPath), expected.Sha256))
                throw new InvalidDataException(L.T("وصل «{0}» تالفاً", safeName));

            File.SetAttributes(partPath, FileAttributes.Normal);
            string finalPath;
            bool allDone;
            List<string>? savedSnapshot = null;
            lock (session.Gate)
            {
                finalPath = FreeName(session.TargetDir, safeName);
                File.Move(partPath, finalPath);
                partPath = null;
                session.Done[index] = true;
                session.ReceivedPerFile[index] = size;
                session.Saved.Add(finalPath);
                allDone = session.Done.All(d => d);
                if (allDone && !session.Finished)
                {
                    session.Finished = true;
                    savedSnapshot = session.Saved.ToList();
                    _uploads.TryRemove(id, out _);
                }
            }
            Log.Info($"Received student upload {finalPath} ({size} bytes)");
            await stream.WriteAsync(BitConverter.GetBytes(0L), 0, 8).ConfigureAwait(false);
            if (allDone && savedSnapshot is not null)
                session.OnDone?.Invoke(true, null, savedSnapshot);
        }
        catch (Exception ex)
        {
            if (partPath is not null) { try { File.Delete(partPath); } catch { } }
            bool notify = false;
            lock (session.Gate)
            {
                if (!session.Finished)
                {
                    session.Finished = true;
                    notify = true;
                    _uploads.TryRemove(id, out _);
                }
            }
            try { await stream.WriteAsync(BitConverter.GetBytes(-1L), 0, 8).ConfigureAwait(false); } catch { }
            if (notify) session.OnDone?.Invoke(false, ex.Message, new List<string>());
        }
    }

    static void ReportUploadProgress(UploadSession session, int index, long received)
    {
        int? pct = null;
        lock (session.Gate)
        {
            session.ReceivedPerFile[index] = received;
            var now = DateTime.UtcNow;
            if (now - session.LastProgress >= TimeSpan.FromMilliseconds(500))
            {
                session.LastProgress = now;
                long sum = session.ReceivedPerFile.Sum();
                pct = (int)Math.Min(100, sum * 100 / session.TotalBytes);
            }
        }
        if (pct.HasValue) session.OnProgress?.Invoke(pct.Value);
    }

    static void CheckFreeSpace(string dir, long size, string name)
    {
        if (size <= 0) return;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir)));
            if (drive.AvailableFreeSpace < size)
                throw new IOException(L.T("لا توجد مساحة كافية على القرص {0} لحفظ «{1}»", drive.Name, name));
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    static string SafeName(string name)
    {
        var n = Path.GetFileName(name ?? "");
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        return string.IsNullOrWhiteSpace(n) || n.Trim('.').Length == 0 ? "file" : n;
    }

    static string FreeName(string dir, string name)
    {
        var candidate = Path.Combine(dir, name);
        if (!File.Exists(candidate)) return candidate;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 2; ; i++)
        {
            candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    static async Task<string> ReadLineAsync(Stream stream)
    {
        var line = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            var read = stream.ReadAsync(one, 0, 1);
            if (await Task.WhenAny(read, Task.Delay(10000)).ConfigureAwait(false) != read || await read == 0)
                throw new IOException("Incomplete request");
            if (one[0] == (byte)'\n') return line.ToString();
            if (line.Length < 200) line.Append((char)one[0]);
            else throw new IOException("Request too long");
        }
    }

    static async Task<string[]> ReadLinesAsync(Stream stream, int count)
    {
        var lines = new string[count];
        for (int i = 0; i < count; i++) lines[i] = await ReadLineAsync(stream).ConfigureAwait(false);
        return lines;
    }
}
