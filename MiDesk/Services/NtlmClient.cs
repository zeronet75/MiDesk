// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Security.Cryptography;
using System.Text;

namespace MiDesk.Services;

/// <summary>
/// Cliente NTLMv2 mínimo para el CONNECT de un proxy HTTP. Construye los mensajes
/// Type 1 y Type 3 y valida el Type 2 del servidor.
/// </summary>
internal static class NtlmClient
{
    internal const uint Type1Flags = 0xA2088207;

    private static readonly byte[] Signature = "NTLMSSP\0"u8.ToArray();

    internal static byte[] CreateType1()
    {
        var message = new byte[32];
        Signature.CopyTo(message, 0);
        WriteUInt32(message, 8, 1);
        WriteUInt32(message, 12, Type1Flags);
        // Dominio y estación vacíos (longitud, máximo, desplazamiento = 0).
        return message;
    }

    internal static bool TryParseType2(string base64, out NtlmChallenge challenge)
    {
        challenge = default;
        byte[] data;
        try { data = Convert.FromBase64String(base64); }
        catch { return false; }

        if (data.Length < 48) return false;
        if (!data.AsSpan(0, 8).SequenceEqual(Signature)) return false;
        if (ReadUInt32(data, 8) != 2) return false;

        var flags = ReadUInt32(data, 20);
        var serverChallenge = data.AsSpan(24, 8).ToArray();

        var infoLength = ReadUInt16(data, 40);
        var infoOffset = ReadUInt32(data, 44);
        byte[] targetInfo = Array.Empty<byte>();
        if (infoLength > 0 && infoOffset <= data.Length && infoOffset + infoLength <= data.Length)
            targetInfo = data.AsSpan((int)infoOffset, infoLength).ToArray();

        challenge = new NtlmChallenge(serverChallenge, flags, targetInfo);
        return true;
    }

    internal static byte[] CreateType3(string user, string password, NtlmChallenge challenge,
        long fileTime, byte[] clientChallenge)
    {
        SplitUser(user, out var domain, out var account);
        var workstation = Environment.MachineName.ToUpperInvariant();

        var responseKey = NtlmV2Hash(password, account, domain);
        var blob = BuildBlob(challenge.TargetInfo, fileTime, clientChallenge);
        var proof = HmacMd5(responseKey, Concat(challenge.ServerChallenge, blob));

        var ntResponse = Concat(proof, blob);
        var lmResponse = Concat(HmacMd5(responseKey, Concat(challenge.ServerChallenge, clientChallenge)),
            clientChallenge);

        var domainBytes = Encoding.Unicode.GetBytes(domain);
        var userBytes = Encoding.Unicode.GetBytes(account);
        var workstationBytes = Encoding.Unicode.GetBytes(workstation);
        var sessionKey = Array.Empty<byte>();

        const int header = 64;
        var domainOffset = header;
        var userOffset = domainOffset + domainBytes.Length;
        var workstationOffset = userOffset + userBytes.Length;
        var lmOffset = workstationOffset + workstationBytes.Length;
        var ntOffset = lmOffset + lmResponse.Length;

        var message = new byte[header + domainBytes.Length + userBytes.Length + workstationBytes.Length +
                               lmResponse.Length + ntResponse.Length];
        Signature.CopyTo(message, 0);
        WriteUInt32(message, 8, 3);

        WriteBufferAt(message, 12, lmResponse.Length, lmOffset);
        WriteBufferAt(message, 20, ntResponse.Length, ntOffset);
        WriteBufferAt(message, 28, domainBytes.Length, domainOffset);
        WriteBufferAt(message, 36, userBytes.Length, userOffset);
        WriteBufferAt(message, 44, workstationBytes.Length, workstationOffset);
        WriteBufferAt(message, 52, sessionKey.Length, header);
        WriteUInt32(message, 60, challenge.Flags | 0x00000001u);

        domainBytes.CopyTo(message, domainOffset);
        userBytes.CopyTo(message, userOffset);
        workstationBytes.CopyTo(message, workstationOffset);
        lmResponse.CopyTo(message, lmOffset);
        ntResponse.CopyTo(message, ntOffset);

        return message;
    }

    internal static byte[] NtlmV2Hash(string password, string account, string domain) =>
        HmacMd5(Md4(Encoding.Unicode.GetBytes(password)),
            Encoding.Unicode.GetBytes(account.ToUpperInvariant() + domain));

    internal static byte[] BuildBlob(byte[] targetInfo, long fileTime, byte[] clientChallenge)
    {
        using var stream = new MemoryStream();
        stream.Write(new byte[] { 0x01, 0x01, 0x00, 0x00 });
        stream.Write(new byte[4]);
        stream.Write(BitConverter.GetBytes(fileTime));
        stream.Write(clientChallenge);
        stream.Write(new byte[4]);
        stream.Write(targetInfo);
        stream.Write(new byte[4]);
        return stream.ToArray();
    }

    internal static void SplitUser(string user, out string domain, out string account)
    {
        var slash = user.IndexOf('\\');
        if (slash > 0)
        {
            domain = user[..slash];
            account = user[(slash + 1)..];
            return;
        }

        var at = user.IndexOf('@');
        if (at > 0)
        {
            account = user[..at];
            domain = user[(at + 1)..];
            return;
        }

        domain = "";
        account = user;
    }

    /// <summary>MD4 (RFC 1320); .NET no lo incluye y NTLMv2 lo necesita para la clave.</summary>
    internal static byte[] Md4(byte[] input)
    {
        var padded = Pad(input);
        uint[] state = { 0x67452301, 0xefcdab89, 0x98badcfe, 0x10325476 };

        for (var block = 0; block < padded.Length; block += 64)
        {
            var x = new uint[16];
            for (var i = 0; i < 16; i++) x[i] = BitConverter.ToUInt32(padded, block + i * 4);

            uint a = state[0], b = state[1], c = state[2], d = state[3];

            for (var i = 0; i < 16; i += 4)
            {
                a = RotateLeft(a + F(b, c, d) + x[i], 3);
                d = RotateLeft(d + F(a, b, c) + x[i + 1], 7);
                c = RotateLeft(c + F(d, a, b) + x[i + 2], 11);
                b = RotateLeft(b + F(c, d, a) + x[i + 3], 19);
            }

            int[] order2 = { 0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15 };
            for (var i = 0; i < 16; i += 4)
            {
                a = RotateLeft(a + G(b, c, d) + x[order2[i]] + 0x5A827999u, 3);
                d = RotateLeft(d + G(a, b, c) + x[order2[i + 1]] + 0x5A827999u, 5);
                c = RotateLeft(c + G(d, a, b) + x[order2[i + 2]] + 0x5A827999u, 9);
                b = RotateLeft(b + G(c, d, a) + x[order2[i + 3]] + 0x5A827999u, 13);
            }

            int[] order3 = { 0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15 };
            for (var i = 0; i < 16; i += 4)
            {
                a = RotateLeft(a + H(b, c, d) + x[order3[i]] + 0x6ED9EBA1u, 3);
                d = RotateLeft(d + H(a, b, c) + x[order3[i + 1]] + 0x6ED9EBA1u, 9);
                c = RotateLeft(c + H(d, a, b) + x[order3[i + 2]] + 0x6ED9EBA1u, 11);
                b = RotateLeft(b + H(c, d, a) + x[order3[i + 3]] + 0x6ED9EBA1u, 15);
            }

            state[0] += a;
            state[1] += b;
            state[2] += c;
            state[3] += d;
        }

        var result = new byte[16];
        BitConverter.TryWriteBytes(result.AsSpan(0, 4), state[0]);
        BitConverter.TryWriteBytes(result.AsSpan(4, 4), state[1]);
        BitConverter.TryWriteBytes(result.AsSpan(8, 4), state[2]);
        BitConverter.TryWriteBytes(result.AsSpan(12, 4), state[3]);
        return result;
    }

    private static uint F(uint x, uint y, uint z) => (x & y) | (~x & z);
    private static uint G(uint x, uint y, uint z) => (x & y) | (x & z) | (y & z);
    private static uint H(uint x, uint y, uint z) => x ^ y ^ z;

    private static uint RotateLeft(uint value, int bits) => (value << bits) | (value >> (32 - bits));

    private static byte[] Pad(byte[] input)
    {
        var length = ((input.Length + 8) / 64 + 1) * 64;
        var padded = new byte[length];
        input.CopyTo(padded, 0);
        padded[input.Length] = 0x80;
        BitConverter.TryWriteBytes(padded.AsSpan(length - 8), (ulong)input.Length * 8);
        return padded;
    }

    private static byte[] HmacMd5(byte[] key, byte[] data) => HMACMD5.HashData(key, data);

    private static byte[] Concat(byte[] first, byte[] second)
    {
        var result = new byte[first.Length + second.Length];
        first.CopyTo(result, 0);
        second.CopyTo(result, first.Length);
        return result;
    }

    private static void WriteBufferAt(byte[] message, int offset, int length, int dataOffset)
    {
        WriteUInt16(message, offset, (ushort)length);
        WriteUInt16(message, offset + 2, (ushort)length);
        WriteUInt32(message, offset + 4, (uint)dataOffset);
    }

    private static void WriteUInt16(byte[] buffer, int offset, ushort value) =>
        BitConverter.TryWriteBytes(buffer.AsSpan(offset, 2), value);

    private static void WriteUInt32(byte[] buffer, int offset, uint value) =>
        BitConverter.TryWriteBytes(buffer.AsSpan(offset, 4), value);

    private static ushort ReadUInt16(byte[] buffer, int offset) => BitConverter.ToUInt16(buffer, offset);

    private static uint ReadUInt32(byte[] buffer, int offset) => BitConverter.ToUInt32(buffer, offset);
}

internal readonly record struct NtlmChallenge(byte[] ServerChallenge, uint Flags, byte[] TargetInfo);
