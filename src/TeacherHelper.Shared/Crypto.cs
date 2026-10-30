using System.Security.Cryptography;
using System.Text;

namespace TeacherHelper.Shared;

public static class Crypto
{
    static readonly byte[] Salt = Encoding.UTF8.GetBytes("TeacherHelper.v1");

    /// <summary>Derives the shared class key from the class password set at install time.</summary>
    public static byte[] DeriveClassKey(string? password) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password ?? ""), Salt, 20_000, HashAlgorithmName.SHA256, 32);

    public static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    public static string HmacBase64(byte[] key, string data) => Convert.ToBase64String(Hmac(key, data));

    public static string NewNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    /// <summary>Short public tag so a student ignores beacons from other classrooms without verifying them.</summary>
    public static string ClassTag(byte[] key) => Convert.ToHexString(Hmac(key, "class-tag"))[..12];

    public static bool SameText(string? a, string? b) =>
        a is not null && b is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}
