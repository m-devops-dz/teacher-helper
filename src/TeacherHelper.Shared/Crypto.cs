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

    /// <summary>
    /// AES-256-CBC with a random IV, base64(IV + ciphertext), for a small secret (e.g. the Deep Freeze password) kept
    /// at rest. Pair it with an HMAC over the result and check that first (encrypt-then-MAC), so ciphertext is only
    /// ever decrypted after it is shown authentic.
    /// </summary>
    public static string Encrypt(byte[] key, string plaintext)
    {
        using var aes = new AesManaged { Key = Key32(key), Mode = CipherMode.CBC, Padding = PaddingMode.PKCS7 };
        aes.GenerateIV();
        using var enc = aes.CreateEncryptor();
        var data = Encoding.UTF8.GetBytes(plaintext);
        var ct = enc.TransformFinalBlock(data, 0, data.Length);
        var outp = new byte[aes.IV.Length + ct.Length];
        Buffer.BlockCopy(aes.IV, 0, outp, 0, aes.IV.Length);
        Buffer.BlockCopy(ct, 0, outp, aes.IV.Length, ct.Length);
        return Convert.ToBase64String(outp);
    }

    public static string? Decrypt(byte[] key, string data)
    {
        try
        {
            var all = Convert.FromBase64String(data);
            if (all.Length < 16) return null;
            using var aes = new AesManaged { Key = Key32(key), Mode = CipherMode.CBC, Padding = PaddingMode.PKCS7 };
            var iv = new byte[16];
            Buffer.BlockCopy(all, 0, iv, 0, 16);
            aes.IV = iv;
            using var dec = aes.CreateDecryptor();
            return Encoding.UTF8.GetString(dec.TransformFinalBlock(all, 16, all.Length - 16));
        }
        catch
        {
            return null;
        }
    }

    static byte[] Key32(byte[] key)
    {
        var k = new byte[32];
        Buffer.BlockCopy(key, 0, k, 0, Math.Min(32, key.Length));
        return k;
    }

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
        // ReadWrite: a file open in Excel or Word can still be read.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        using var sha = SHA256.Create();
        return Hex(sha.ComputeHash(file));
    }

    // ---- teacher key: the teacher PC signs, the student PCs only hold the public half (see AdminRequest)

    /// <summary>New RSA-2048 pair, both as base64: the private one stays on the teacher PC.</summary>
    public static string NewKeyPair(out string publicKey)
    {
        using var rsa = new RSACryptoServiceProvider(2048) { PersistKeyInCsp = false };
        publicKey = Convert.ToBase64String(rsa.ExportCspBlob(false));
        return Convert.ToBase64String(rsa.ExportCspBlob(true));
    }

    public static string PublicKeyOf(string privateKey)
    {
        using var rsa = new RSACryptoServiceProvider { PersistKeyInCsp = false };
        rsa.ImportCspBlob(Convert.FromBase64String(privateKey));
        return Convert.ToBase64String(rsa.ExportCspBlob(false));
    }

    public static string Sign(string privateKey, string data)
    {
        using var rsa = new RSACryptoServiceProvider { PersistKeyInCsp = false };
        rsa.ImportCspBlob(Convert.FromBase64String(privateKey));
        using var sha = new SHA256CryptoServiceProvider();
        return Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(data), sha));
    }

    /// <summary>False for a wrong signature and for anything that is not a key or a signature at all.</summary>
    public static bool Verify(string? publicKey, string data, string? signature)
    {
        if (string.IsNullOrEmpty(publicKey) || string.IsNullOrEmpty(signature)) return false;
        try
        {
            using var rsa = new RSACryptoServiceProvider { PersistKeyInCsp = false };
            rsa.ImportCspBlob(Convert.FromBase64String(publicKey));
            using var sha = new SHA256CryptoServiceProvider();
            return rsa.VerifyData(Encoding.UTF8.GetBytes(data), sha, Convert.FromBase64String(signature));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Short form of a public key, to compare the teacher's with the one a PC holds.</summary>
    public static string KeyId(string publicKey) => Sha256Hex(Encoding.UTF8.GetBytes(publicKey)).Substring(0, 12);

    static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");
}
