using System.Security.Cryptography;
using System.Text;

namespace TeacherHelper.Shared;

/// <summary>One framed message on the wire.</summary>
public sealed class Envelope
{
    /// <summary>Message type (see <see cref="MsgType"/>).</summary>
    public string T { get; set; } = "";

    /// <summary>Sequence number, strictly increasing per direction (replay protection).</summary>
    public long S { get; set; }

    /// <summary>Payload as a JSON string.</summary>
    public string P { get; set; } = "{}";

    /// <summary>Student nonce; only present on the first (hello) message.</summary>
    public string? N { get; set; }

    /// <summary>HMAC signature (base64).</summary>
    public string? H { get; set; }

    public TPayload Data<TPayload>() => Json.Deserialize<TPayload>(P)
        ?? throw new InvalidDataException($"Empty payload for '{T}'");
}

/// <summary>
/// Length-prefixed JSON messages over a stream, signed with a per-connection session key.
/// Handshake: teacher sends an unsigned challenge (teacher nonce), the student answers with a signed hello
/// carrying its own nonce. The session key mixes both nonces with the class key, so nobody without the
/// class password can send commands, and recorded traffic cannot be replayed into a new connection.
/// </summary>
public sealed class SecureChannel
{
    const int MaxFrame = 32 * 1024 * 1024;

    readonly Stream _stream;
    readonly byte[] _classKey;
    readonly string _myDir;
    readonly string _peerDir;
    readonly SemaphoreSlim _sendLock = new(1, 1);
    byte[]? _sessionKey;
    long _sendSeq;
    long _recvSeq;

    public SecureChannel(Stream stream, byte[] classKey, bool isTeacher)
    {
        _stream = stream;
        _classKey = classKey;
        _myDir = isTeacher ? "T" : "S";
        _peerDir = isTeacher ? "S" : "T";
    }

    public void EstablishSession(string teacherNonce, string studentNonce) =>
        _sessionKey = Crypto.Hmac(_classKey, $"session|{teacherNonce}|{studentNonce}");

    public async Task SendAsync(string type, object? payload = null, string? nonce = null)
    {
        var env = new Envelope
        {
            T = type,
            P = payload is null ? "{}" : Json.Serialize(payload),
            N = nonce,
        };

        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_sessionKey is not null)
            {
                env.S = ++_sendSeq;
                env.H = Sign(_myDir, env);
            }
            var body = Encoding.UTF8.GetBytes(Json.Serialize(env));
            var frame = new byte[4 + body.Length];
            Buffer.BlockCopy(BitConverter.GetBytes(body.Length), 0, frame, 0, 4); // little-endian on x86/x64
            Buffer.BlockCopy(body, 0, frame, 4, body.Length);
            await _stream.WriteAsync(frame, 0, frame.Length).ConfigureAwait(false);
            await _stream.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>Reads one frame without checking the signature (only for the handshake).</summary>
    public async Task<Envelope> ReceiveRawAsync(TimeSpan timeout)
    {
        var header = await ReadExactlyAsync(4, timeout).ConfigureAwait(false);
        int len = BitConverter.ToInt32(header, 0);
        if (len <= 0 || len > MaxFrame) throw new InvalidDataException($"Bad frame length {len}");
        var body = await ReadExactlyAsync(len, timeout).ConfigureAwait(false);
        return Json.Deserialize<Envelope>(Encoding.UTF8.GetString(body)) ?? throw new InvalidDataException("Empty frame");
    }

    public async Task<Envelope> ReceiveAsync(TimeSpan timeout)
    {
        var env = await ReceiveRawAsync(timeout).ConfigureAwait(false);
        Verify(env);
        return env;
    }

    public void Verify(Envelope env)
    {
        if (_sessionKey is null) throw new InvalidOperationException("Session not established");
        if (env.S <= _recvSeq) throw new CryptographicException("Replayed or out-of-order message");
        if (!Crypto.SameText(env.H, Sign(_peerDir, env))) throw new CryptographicException("Bad signature (wrong class password?)");
        _recvSeq = env.S;
    }

    /// <summary>
    /// .NET Framework's NetworkStream ignores cancellation once a read has started, so a timeout closes the
    /// stream instead (the pending read then fails and the connection is re-established).
    /// </summary>
    async Task<byte[]> ReadExactlyAsync(int count, TimeSpan timeout)
    {
        var buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            var read = _stream.ReadAsync(buffer, offset, count - offset);
            if (await Task.WhenAny(read, Task.Delay(timeout)).ConfigureAwait(false) != read)
            {
                _stream.Dispose();
                throw new TimeoutException("No data received in time");
            }
            int n = await read.ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException("Connection closed");
            offset += n;
        }
        return buffer;
    }

    string Sign(string dir, Envelope env) =>
        Crypto.HmacBase64(_sessionKey!, $"{dir}|{env.S}|{env.T}|{env.N}|{env.P}");
}

/// <summary>UDP discovery beacon sent by the teacher.</summary>
public static class Beacon
{
    sealed class Packet
    {
        public string C { get; set; } = "";
        public int P { get; set; }
        public string N { get; set; } = "";
        public string H { get; set; } = "";
    }

    public static byte[] Create(byte[] classKey, int port, string teacherName)
    {
        var tag = Crypto.ClassTag(classKey);
        var packet = new Packet
        {
            C = tag,
            P = port,
            N = teacherName,
            H = Crypto.HmacBase64(classKey, $"beacon|{tag}|{port}|{teacherName}"),
        };
        return Encoding.UTF8.GetBytes(Json.Serialize(packet));
    }

    /// <summary>
    /// A beacon from a teacher whose class password differs from ours (there is one teacher per LAN):
    /// lets the student reach it so the teacher is told, instead of the PC staying silently offline.
    /// </summary>
    public static bool TryReadUnverified(byte[] data, out int port, out string teacherName)
    {
        port = 0;
        teacherName = "";
        try
        {
            var p = Json.Deserialize<Packet>(Encoding.UTF8.GetString(data));
            if (p is null || p.C.Length != 12 || string.IsNullOrEmpty(p.H) || p.P <= 0 || p.P > 65535) return false;
            port = p.P;
            teacherName = p.N;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryRead(byte[] data, byte[] classKey, out int port, out string teacherName)
    {
        port = 0;
        teacherName = "";
        try
        {
            var p = Json.Deserialize<Packet>(Encoding.UTF8.GetString(data));
            if (p is null || p.C != Crypto.ClassTag(classKey)) return false;
            if (!Crypto.SameText(p.H, Crypto.HmacBase64(classKey, $"beacon|{p.C}|{p.P}|{p.N}"))) return false;
            port = p.P;
            teacherName = p.N;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
