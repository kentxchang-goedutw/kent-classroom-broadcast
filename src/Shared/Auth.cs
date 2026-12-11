using System.Security.Cryptography;
using System.Text;

namespace ClassroomBroadcast.Shared;

/// <summary>
/// 以配對金鑰做雙向挑戰驗證，並把 TLS 憑證指紋綁進證明值。
/// 配對金鑰是選用的：雙方都沒設定時以空字串計算（等於只認教室代碼）；
/// 有設定時，沒有金鑰的人無法假冒教師端。
/// </summary>
public static class Auth
{
    public static string NewNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

    public static string Proof(string key, string role, string nonce, string thumbprint)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes($"{role}|{nonce}|{thumbprint.ToUpperInvariant()}"));
        return Convert.ToHexString(mac);
    }

    /// <summary>學生端改電腦名稱的密碼雜湊（學生端只存雜湊，不存明碼）。</summary>
    public static string PasswordHash(string password, string salt) =>
        Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromHexString(salt), 100_000, HashAlgorithmName.SHA256, 32));

    public static bool VerifyPassword(string password, string salt, string hash) =>
        salt.Length > 0 && hash.Length > 0 &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(PasswordHash(password, salt)), Encoding.ASCII.GetBytes(hash));

    public static bool Verify(string key, string role, string nonce, string thumbprint, string proof)
    {
        var expected = Encoding.ASCII.GetBytes(Proof(key, role, nonce, thumbprint));
        var given = Encoding.ASCII.GetBytes(proof ?? "");
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }
}
