using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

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

    public T Data<T>() => JsonSerializer.Deserialize<T>(P, Json.Options)
        ?? throw new InvalidDataException($"Empty payload for '{this.T}'");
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

    public async Task SendAsync(string type, object? payload = null, string? nonce = null, CancellationToken ct = default)
    {
        var env = new Envelope
        {
            T = type,
            P = payload is null ? "{}" : JsonSerializer.Serialize(payload, payload.GetType(), Json.Options),
            N = nonce,
        };

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_sessionKey is not null)
            {
                env.S = ++_sendSeq;
                env.H = Sign(_myDir, env);
            }
            var body = JsonSerializer.SerializeToUtf8Bytes(env, Json.Options);
            var header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
            await _stream.WriteAsync(header, ct).ConfigureAwait(false);
            await _stream.WriteAsync(body, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>Reads one frame without checking the signature (only for the handshake).</summary>
    public async Task<Envelope> ReceiveRawAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var header = new byte[4];
        await _stream.ReadExactlyAsync(header, cts.Token).ConfigureAwait(false);
        int len = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (len <= 0 || len > MaxFrame) throw new InvalidDataException($"Bad frame length {len}");
        var body = new byte[len];
        await _stream.ReadExactlyAsync(body, cts.Token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<Envelope>(body, Json.Options) ?? throw new InvalidDataException("Empty frame");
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

    string Sign(string dir, Envelope env) =>
        Crypto.HmacBase64(_sessionKey!, $"{dir}|{env.S}|{env.T}|{env.N}|{env.P}");
}

/// <summary>UDP discovery beacon sent by the teacher.</summary>
public static class Beacon
{
    sealed record Packet(string C, int P, string N, string H);

    public static byte[] Create(byte[] classKey, int port, string teacherName)
    {
        var tag = Crypto.ClassTag(classKey);
        var sig = Crypto.HmacBase64(classKey, $"beacon|{tag}|{port}|{teacherName}");
        return JsonSerializer.SerializeToUtf8Bytes(new Packet(tag, port, teacherName, sig), Json.Options);
    }

    public static bool TryRead(byte[] data, byte[] classKey, out int port, out string teacherName)
    {
        port = 0;
        teacherName = "";
        try
        {
            var p = JsonSerializer.Deserialize<Packet>(data, Json.Options);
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
