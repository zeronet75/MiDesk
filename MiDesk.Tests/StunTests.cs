// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Buffers.Binary;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class StunTests
{
    [Fact]
    public void BuildRequest_Has_Binding_Header_And_Transaction()
    {
        var transaction = Enumerable.Range(0, 12).Select(i => (byte)i).ToArray();
        var request = StunClient.BuildRequest(transaction);

        Assert.Equal(20, request.Length);
        Assert.Equal(0x0001, BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(0, 2)));
        Assert.Equal(0x2112A442u, BinaryPrimitives.ReadUInt32BigEndian(request.AsSpan(4, 4)));
        Assert.Equal(transaction, request.AsSpan(8, 12).ToArray());
    }

    [Fact]
    public void Parse_XorMappedAddress()
    {
        var transaction = new byte[12];
        var data = new byte[32];
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0, 2), 0x0101);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2, 2), 12);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4, 4), 0x2112A442);
        transaction.CopyTo(data, 8);

        var port = (ushort)(54321 ^ (0x2112A442 >> 16));
        var ip = new byte[] { 203 ^ 0x21, 0, 113 ^ 0xA4, 5 ^ 0x42 };
        ip[1] = 0 ^ 0x12;

        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(20, 2), 0x0020);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(22, 2), 8);
        data[24] = 0;
        data[25] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(26, 2), port);
        ip.CopyTo(data, 28);

        Assert.True(StunClient.TryParse(data, transaction, out var result));
        Assert.Equal("203.0.113.5", result.PublicIp);
        Assert.Equal(54321, result.PublicPort);
    }

    [Fact]
    public void Parse_Rejects_Wrong_Transaction()
    {
        var data = new byte[32];
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0, 2), 0x0101);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4, 4), 0x2112A442);
        Assert.False(StunClient.TryParse(data, new byte[12], out _));
    }

    [Theory]
    [InlineData("192.168.1.10", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("172.16.5.4", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("87.219.136.210", false)]
    public void IsPrivate_Detects_Cgnat_And_Lan(string address, bool expected)
    {
        Assert.Equal(expected, NatTypeDetector.IsPrivate(address));
    }
}
