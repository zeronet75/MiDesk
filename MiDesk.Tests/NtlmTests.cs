// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Text;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class NtlmTests
{
    [Theory]
    [InlineData("", "31d6cfe0d16ae931b73c59d7e0c089c0")]
    [InlineData("a", "bde52cb31de33e46245e05fbdbd6fb24")]
    [InlineData("abc", "a448017aaf21d8525fc10ae87aa6729d")]
    [InlineData("message digest", "d9130a8164549fe818874806e1c7014b")]
    public void Md4_Matches_Known_Vectors(string input, string expected)
    {
        var hash = NtlmClient.Md4(Encoding.ASCII.GetBytes(input));
        Assert.Equal(expected, Convert.ToHexString(hash).ToLowerInvariant());
    }

    [Fact]
    public void Type1_Has_Signature_Type_And_Flags()
    {
        var message = NtlmClient.CreateType1();

        Assert.Equal(32, message.Length);
        Assert.Equal("NTLMSSP\0", Encoding.ASCII.GetString(message, 0, 8));
        Assert.Equal(1u, BitConverter.ToUInt32(message, 8));
        Assert.Equal(NtlmClient.Type1Flags, BitConverter.ToUInt32(message, 12));
    }

    [Fact]
    public void Type2_Is_Parsed_With_Challenge_Flags_And_TargetInfo()
    {
        var type2 = BuildType2(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, 0xA2088207, new byte[] { 9, 9, 0, 0 });

        Assert.True(NtlmClient.TryParseType2(Convert.ToBase64String(type2), out var challenge));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, challenge.ServerChallenge);
        Assert.Equal(0xA2088207u, challenge.Flags);
        Assert.Equal(new byte[] { 9, 9, 0, 0 }, challenge.TargetInfo);
    }

    [Fact]
    public void Type2_Rejects_Invalid_Base64_And_Signature()
    {
        Assert.False(NtlmClient.TryParseType2("no-es-base64!", out _));

        var invalid = BuildType2(new byte[8], 0, Array.Empty<byte>());
        invalid[0] = (byte)'X';
        Assert.False(NtlmClient.TryParseType2(Convert.ToBase64String(invalid), out _));
    }

    [Fact]
    public void Type3_Contains_User_Domain_And_Ntlmv2_Response()
    {
        var type2 = BuildType2(new byte[8], 0xA2088207, new byte[] { 2, 2, 0, 0 });
        Assert.True(NtlmClient.TryParseType2(Convert.ToBase64String(type2), out var challenge));

        var clientChallenge = new byte[] { 10, 20, 30, 40, 50, 60, 70, 80 };
        var message = NtlmClient.CreateType3(@"DOMINIO\Usuario", "secreto", challenge,
            132_000_000_000_000_000, clientChallenge);

        Assert.Equal("NTLMSSP\0", Encoding.ASCII.GetString(message, 0, 8));
        Assert.Equal(3u, BitConverter.ToUInt32(message, 8));
        Assert.Equal(challenge.Flags, BitConverter.ToUInt32(message, 60));

        var domain = ReadBuffer(message, 28);
        var user = ReadBuffer(message, 36);
        var lm = ReadBuffer(message, 12);
        var nt = ReadBuffer(message, 20);

        Assert.Equal("DOMINIO", Encoding.Unicode.GetString(domain));
        Assert.Equal("Usuario", Encoding.Unicode.GetString(user));
        Assert.Equal(24, lm.Length);
        Assert.Equal(16 + 4 + 4 + 8 + 8 + 4 + 4 + 4, nt.Length);
    }

    [Theory]
    [InlineData(@"DOM\ana", "DOM", "ana")]
    [InlineData("ana@empresa.com", "empresa.com", "ana")]
    [InlineData("ana", "", "ana")]
    public void SplitUser_Handles_Domain_And_Upn(string input, string domain, string account)
    {
        NtlmClient.SplitUser(input, out var actualDomain, out var actualAccount);

        Assert.Equal(domain, actualDomain);
        Assert.Equal(account, actualAccount);
    }

    private static byte[] BuildType2(byte[] serverChallenge, uint flags, byte[] targetInfo)
    {
        var message = new byte[48 + targetInfo.Length];
        Encoding.ASCII.GetBytes("NTLMSSP\0").CopyTo(message, 0);
        BitConverter.TryWriteBytes(message.AsSpan(8, 4), 2u);
        BitConverter.TryWriteBytes(message.AsSpan(20, 4), flags);
        serverChallenge.CopyTo(message, 24);
        BitConverter.TryWriteBytes(message.AsSpan(40, 2), (ushort)targetInfo.Length);
        BitConverter.TryWriteBytes(message.AsSpan(42, 2), (ushort)targetInfo.Length);
        BitConverter.TryWriteBytes(message.AsSpan(44, 4), 48u);
        targetInfo.CopyTo(message, 48);
        return message;
    }

    private static byte[] ReadBuffer(byte[] message, int headerOffset)
    {
        var length = BitConverter.ToUInt16(message, headerOffset);
        var offset = (int)BitConverter.ToUInt32(message, headerOffset + 4);
        return message.AsSpan(offset, length).ToArray();
    }
}
