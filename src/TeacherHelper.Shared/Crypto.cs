using System.Security.Cryptography;
using System.Text;

namespace TeacherHelper.Shared;

public static class Crypto
{
    static readonly byte[] Salt = Encoding.UTF8.GetBytes("TeacherHelper.v1");

    /// <summary>Derives the shared class key from the class password set at install time.</summary>
    public static byte[] DeriveClassKey(string? password) =>
        Pbkdf2Sha256(Encoding.UTF8.GetBytes(password ?? ""), Salt, 20_000);

    /// <summary>
    /// PBKDF2-HMAC-SHA256, single 32-byte block (.NET 4.5's Rfc2898DeriveBytes only offers SHA-1).
    /// Same result as Rfc2898DeriveBytes.Pbkdf2(..., SHA256, 32) on newer .NET.
    /// </summary>
    static byte[] Pbkdf2Sha256(byte[] password, byte[] salt, int iterations)
    {
        using var hmac = new HMACSHA256(password);
        var first = new byte[salt.Length + 4];
        Buffer.BlockCopy(salt, 0, first, 0, salt.Length);
        first[first.Length - 1] = 1; // block index 1, big-endian
        var u = hmac.ComputeHash(first);
        var result = (byte[])u.Clone();
        for (int i = 1; i < iterations; i++)
        {
            u = hmac.ComputeHash(u);
            for (int j = 0; j < result.Length; j++) result[j] ^= u[j];
        }
        return result;
    }

    public static byte[] Hmac(byte[] key, string data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
    }

    public static string HmacBase64(byte[] key, string data) => Convert.ToBase64String(Hmac(key, data));

    public static string NewNonce()
    {
        var bytes = new byte[16];
        using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(bytes);
        return Hex(bytes);
    }

    /// <summary>Short public tag so a student ignores beacons from other classrooms without verifying them.</summary>
    public static string ClassTag(byte[] key) => Hex(Hmac(key, "class-tag")).Substring(0, 12);

    /// <summary>Constant-time comparison (no early exit that would leak how much of a signature matched).</summary>
    public static bool SameText(string? a, string? b)
    {
        if (a is null || b is null) return false;
        var x = Encoding.UTF8.GetBytes(a);
        var y = Encoding.UTF8.GetBytes(b);
        if (x.Length != y.Length) return false;
        int diff = 0;
        for (int i = 0; i < x.Length; i++) diff |= x[i] ^ y[i];
        return diff == 0;
    }

    public static string Sha256Hex(byte[] data)
    {
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(data));
    }

    public static string FileSha256(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(file));
    }

    static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");
}
