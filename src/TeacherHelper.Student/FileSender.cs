using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Sends files selected by the student (via Windows Explorer "Send to" or the tray menu) to the teacher.
/// </summary>
sealed class FileSender
{
    readonly TeacherLink _link;
    readonly TrayIcon _tray;
    readonly Dispatcher _ui;
    readonly ConcurrentDictionary<string, PendingUpload> _pending = new();

    sealed class PendingUpload
    {
        public string Id = "";
        public List<string> Paths = new();
        public List<OfferedFile> Meta = new();
        public IPAddress TeacherIp = IPAddress.None;
        public CancellationTokenSource AckTimeout = new();
        public TaskCompletionSource<bool>? DoneSignal;
        public volatile bool RejectedOrClosed;
    }

    public FileSender(TeacherLink link, TrayIcon tray, Dispatcher ui)
    {
        _link = link;
        _tray = tray;
        _ui = ui;
    }

    /// <summary>
    /// Validates paths and starts the upload handshake. Returns an immediate Arabic error string if invalid/offline,
    /// or <c>null</c> once the request has been queued.
    /// </summary>
    public string? StartSend(IReadOnlyList<string> rawPaths)
    {
        var paths = new List<string>();
        foreach (var raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (Directory.Exists(raw))
                return L.T("«{0}» مجلد: اضغطه أولاً في ملف ZIP ثم أرسل الملف.", Path.GetFileName(raw.TrimEnd('\\', '/')));
            if (File.Exists(raw) && !paths.Contains(raw, StringComparer.OrdinalIgnoreCase))
                paths.Add(raw);
        }
        if (paths.Count == 0)
            return L.T("لم يُعثر على ملفات صالحة للإرسال.");

        var teacher = _link.TeacherAddress;
        if (!_link.IsConnected || teacher is null)
            return L.T("غير متصل بالأستاذ حالياً — تأكد من الاتصال ثم أعد المحاولة.");

        var id = Crypto.NewNonce();
        var item = new PendingUpload
        {
            Id = id,
            Paths = paths,
            TeacherIp = teacher,
        };
        _pending[id] = item;

        _ = Task.Run(async () =>
        {
            try
            {
                var meta = new List<OfferedFile>(paths.Count);
                foreach (var p in paths)
                {
                    var info = new FileInfo(p);
                    string? sha = info.Length <= 1L << 30 ? Crypto.FileSha256(p) : null;
                    meta.Add(new OfferedFile { Name = info.Name, Size = info.Length, Sha256 = sha });
                }
                item.Meta = meta;
                if (!_link.IsConnected)
                {
                    Fail(item, L.T("انقطع الاتصال بالأستاذ."));
                    return;
                }
                _link.Send(MsgType.StudentFileSend, new StudentFileSendPayload { Id = id, Files = meta });

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(8), item.AckTimeout.Token).ConfigureAwait(false);
                    // Timed out waiting for Teacher's ack
                    if (_pending.TryRemove(id, out _))
                        ShowError(L.T("لم يستجب برنامج الأستاذ لطلب الإرسال (تأكد من تحديث برنامج الأستاذ)."));
                }
                catch (OperationCanceledException)
                {
                    // Ack arrived
                }
            }
            catch (Exception ex)
            {
                Log.Error("Preparing student file send failed", ex);
                Fail(item, L.T("تعذر تجهيز الملفات: ") + ex.Message);
            }
        });

        return null;
    }

    public void OnAck(StudentFileAckPayload ack)
    {
        if (!_pending.TryGetValue(ack.Id, out var item)) return;
        item.AckTimeout.Cancel();
        if (!ack.Accepted)
        {
            _pending.TryRemove(ack.Id, out _);
            item.RejectedOrClosed = true;
            ShowError(ack.Error ?? L.T("رفض الأستاذ استقبال الملفات."));
            return;
        }

        item.DoneSignal = new TaskCompletionSource<bool>();
        _tray.ShowBalloon(L.T("جارٍ إرسال {0} ملف إلى الأستاذ...", item.Paths.Count));
        _ = Task.Run(() => UploadAllAsync(item, ack));
    }

    public void OnDone(StudentFileDonePayload done)
    {
        if (!_pending.TryGetValue(done.Id, out var item)) return;
        item.DoneSignal?.TrySetResult(done.Ok);
        if (!done.Ok)
        {
            _pending.TryRemove(done.Id, out _);
            item.RejectedOrClosed = true;
            ShowError(done.Error ?? L.T("فشل إرسال الملفات إلى الأستاذ."));
        }
        else if (_pending.TryRemove(done.Id, out _))
        {
            _tray.ShowBalloon(L.T("✓ تم إرسال {0} ملف إلى الأستاذ", done.SavedCount));
        }
    }

    async Task UploadAllAsync(PendingUpload item, StudentFileAckPayload ack)
    {
        try
        {
            for (int i = 0; i < item.Paths.Count; i++)
            {
                if (item.RejectedOrClosed) return;
                await UploadOneAsync(item, ack, i).ConfigureAwait(false);
            }

            // Wait briefly for Teacher's StudentFileDone confirmation (already acked per-file via 8-byte 0L)
            if (item.DoneSignal is not null)
            {
                var completed = await Task.WhenAny(item.DoneSignal.Task, Task.Delay(5000)).ConfigureAwait(false);
                if (completed != item.DoneSignal.Task && _pending.TryRemove(item.Id, out _))
                    _tray.ShowBalloon(L.T("✓ تم إرسال {0} ملف إلى الأستاذ", item.Paths.Count));
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Uploading student files {item.Id} failed", ex);
            Fail(item, L.T("فشل إرسال الملفات: ") + ex.Message);
        }
    }

    static async Task UploadOneAsync(PendingUpload item, StudentFileAckPayload ack, int index)
    {
        var path = item.Paths[index];
        var size = item.Meta[index].Size;
        int port = ack.Port > 0 ? ack.Port : Ports.Files;

        using var tcp = new TcpClient(AddressFamily.InterNetwork);
        await NetUtil.ConnectAsync(tcp, item.TeacherIp, port, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        tcp.SendBufferSize = 256 * 1024;
        tcp.SendTimeout = 60000;
        tcp.ReceiveTimeout = 60000;
        var stream = tcp.GetStream();

        var header = Encoding.UTF8.GetBytes($"UPLOAD\n{item.Id}\n{ack.Token}\n{index}\n{size}\n");
        await stream.WriteAsync(header, 0, header.Length).ConfigureAwait(false);

        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan))
        {
            await fs.CopyToAsync(stream, 1 << 16).ConfigureAwait(false);
        }
        await stream.FlushAsync().ConfigureAwait(false);

        var status = new byte[8];
        int read = 0;
        while (read < 8)
        {
            int n = await stream.ReadAsync(status, read, 8 - read).ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException(L.T("انقطع الاتصال بالأستاذ"));
            read += n;
        }
        if (BitConverter.ToInt64(status, 0) != 0)
            throw new IOException(L.T("رفض الأستاذ حفظ الملف"));
    }

    void Fail(PendingUpload item, string message)
    {
        _pending.TryRemove(item.Id, out _);
        item.RejectedOrClosed = true;
        item.AckTimeout.Cancel();
        ShowError(message);
    }

    void ShowError(string message) =>
        _ui.BeginInvoke(new Action(() => SendToIntegration.ShowError(message)));
}
