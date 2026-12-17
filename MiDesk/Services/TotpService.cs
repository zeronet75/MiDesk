// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MiDesk.Services;

/// <summary>TOTP (RFC 6238) compatible con Google Authenticator y similares.</summary>
public static class TotpService
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const int Digits = 6;
    private const int StepSeconds = 30;

    public static string NewSecret() => ToBase32(RandomNumberGenerator.GetBytes(20));

    public static string Compute(string secret, DateTime utc)
    {
        var key = FromBase32(secret);
        var counter = (long)(utc.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds / StepSeconds;

        Span<byte> counterBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counterBytes, counter);

        using var hmac = new HMACSHA1(key);
        var hash = hmac.ComputeHash(counterBytes.ToArray());
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
                     | (hash[offset + 1] << 16)
                     | (hash[offset + 2] << 8)
                     | hash[offset + 3];

        var value = binary % (int)Math.Pow(10, Digits);
        return value.ToString(new string('0', Digits));
    }

    private static readonly object ReplayGate = new();
    private static readonly Dictionary<string, long> UsedSteps = new();

    public static bool Verify(string secret, string code, DateTime utc, int window = 1,
        bool preventReplay = false)
    {
        var digits = new string((code ?? "").Where(c => c is >= '0' and <= '9').ToArray());
        if (string.IsNullOrEmpty(secret) || digits.Length != Digits) return false;

        for (var offset = -window; offset <= window; offset++)
        {
            var candidateTime = utc.AddSeconds(offset * StepSeconds);
            var expected = Compute(secret, candidateTime);
            if (!CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(expected),
                    System.Text.Encoding.ASCII.GetBytes(digits)))
                continue;
            if (!preventReplay) return true;
            var step = (long)(candidateTime.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds / StepSeconds;
            return TryConsumeReplay(secret, step, utc);
        }
        return false;
    }

    private static bool TryConsumeReplay(string secret, long step, DateTime now)
    {
        lock (ReplayGate)
        {
            if (UsedSteps.Count > 2048)
            {
                var cutoff = (long)(now.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds / StepSeconds - 10;
                foreach (var expiredKey in UsedSteps.Where(pair => pair.Value < cutoff)
                             .Select(pair => pair.Key).ToList())
                    UsedSteps.Remove(expiredKey);
            }
            var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret));
            var replayKey = Convert.ToHexString(hash) + ":" + step;
            if (UsedSteps.ContainsKey(replayKey)) return false;
            UsedSteps[replayKey] = step;
            return true;
        }
    }

    private static string ToBase32(byte[] data)
    {
        var output = new System.Text.StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                output.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
            output.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return output.ToString();
    }

    private static byte[] FromBase32(string value)
    {
        var output = new List<byte>();
        var buffer = 0;
        var bits = 0;
        foreach (var c in value.ToUpperInvariant())
        {
            if (c == '=') continue;
            var index = Alphabet.IndexOf(c);
            if (index < 0) continue;
            buffer = (buffer << 5) | index;
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }
        return output.ToArray();
    }
}
