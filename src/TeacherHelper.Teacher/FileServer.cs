using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Serves the files sent to students. Each PC downloads straight from the teacher over TCP: on Wi-Fi a unicast
/// copy travels at the student's full link speed, while multicast is sent at the slowest basic rate and needs its
/// own repair protocol, so for 15 PCs plain TCP is as fast and much more robust (resume after a drop).
/// Only a few PCs are served at a time: they finish one after another instead of all at the very end,
/// and the teacher's disk and the access point are not overloaded.
/// </summary>
sealed class FileServer
{
    const int Slots = 4;

    readonly ConcurrentDictionary<string, Transfer> _transfers = new();
    readonly SemaphoreSlim _slots = new(Slots, Slots);
    TcpListener? _listener;

    sealed class Transfer
    {
        public string Token = "";
        public List<string> Paths = new();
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
                var stream = tcp.GetStream();
                var lines = await ReadLinesAsync(stream, 4).ConfigureAwait(false);
                if (!_transfers.TryGetValue(lines[0], out var transfer) || !Crypto.SameText(lines[1], transfer.Token)
                    || !int.TryParse(lines[2], out int index) || index < 0 || index >= transfer.Paths.Count
                    || !long.TryParse(lines[3], out long offset) || offset < 0)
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
                Log.Info($"File download by {tcp.Client?.RemoteEndPoint} ended: {ex.Message}");
            }
        }
    }

    static async Task<string[]> ReadLinesAsync(Stream stream, int count)
    {
        var lines = new string[count];
        var line = new StringBuilder();
        var one = new byte[1];
        for (int i = 0; i < count;)
        {
            var read = stream.ReadAsync(one, 0, 1);
            if (await Task.WhenAny(read, Task.Delay(10000)).ConfigureAwait(false) != read || await read == 0)
                throw new IOException("Incomplete request");
            if (one[0] == (byte)'\n')
            {
                lines[i++] = line.ToString();
                line.Clear();
            }
            else if (line.Length < 200) line.Append((char)one[0]);
            else throw new IOException("Request too long");
        }
        return lines;
    }
}
