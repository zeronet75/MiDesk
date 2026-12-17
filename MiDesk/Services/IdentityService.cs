// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Globalization;
using System.Security.Cryptography;

namespace MiDesk.Services;

public static class IdentityService
{
    public static void EnsureIdentity(AppConfig c)
    {
        if (string.IsNullOrWhiteSpace(c.Id))
            c.Id = NewId();
        if (string.IsNullOrWhiteSpace(c.PasswordSalt))
            c.PasswordSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
    }

    public static string NewId()
    {
        // 9 dígitos, como una dirección de AnyDesk (no empieza por 0)
        var bytes = RandomNumberGenerator.GetBytes(4);
        var value = 100_000_000 + (int)(BitConverter.ToUInt32(bytes, 0) % 900_000_000u);
        return value.ToString(CultureInfo.InvariantCulture);
    }

    public static void SetPassword(AppConfig c, string password)
    {
        if (string.IsNullOrWhiteSpace(c.PasswordSalt))
            c.PasswordSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        c.PasswordHash = Hash(password, c.PasswordSalt);
    }

    public static bool VerifyPassword(AppConfig c, string password)
        => !string.IsNullOrEmpty(c.PasswordHash) &&
           CryptographicOperations.FixedTimeEquals(
               Convert.FromBase64String(Hash(password, c.PasswordSalt)),
               Convert.FromBase64String(c.PasswordHash));

    public static string Hash(string password, string saltBase64)
    {
        var salt = Convert.FromBase64String(saltBase64);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);
        return Convert.ToBase64String(hash);
    }

    public static bool HasPassword(AppConfig c) => !string.IsNullOrEmpty(c.PasswordHash);

    /// <summary>Quita espacios y separadores del ID (el usuario puede pegar «123 456 789»).</summary>
    public static string NormalizeId(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return new string(value.Where(c => c is >= '0' and <= '9').ToArray());
    }

    public static bool IsValidId(string value) => NormalizeId(value).Length is >= 6 and <= 12;
}
