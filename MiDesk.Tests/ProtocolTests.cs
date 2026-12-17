// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class ProtocolTests
{
    [Fact]
    public async Task Framing_RoundTrips_Payload_And_Binary()
    {
        using var stream = new MemoryStream();

        await Protocol.SendAsync(stream, "frame",
            new FrameInfo { Monitor = 1, Width = 800, Height = 600 },
            new byte[] { 1, 2, 3, 4 });

        stream.Position = 0;
        var envelope = await Protocol.ReceiveAsync(stream);

        Assert.Equal("frame", envelope.Type);
        var info = envelope.Get<FrameInfo>();
        Assert.NotNull(info);
        Assert.Equal(1, info!.Monitor);
        Assert.Equal(800, info.Width);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, envelope.Binary);
    }

    [Fact]
    public async Task Framing_RoundTrips_Large_Binary()
    {
        using var stream = new MemoryStream();
        var payload = new byte[2 * 1024 * 1024];
        Random.Shared.NextBytes(payload);

        await Protocol.SendAsync(stream, "file_chunk", new FileChunkDto { Offset = 42 }, payload);
        stream.Position = 0;
        var envelope = await Protocol.ReceiveAsync(stream);

        Assert.Equal("file_chunk", envelope.Type);
        Assert.Equal(42, envelope.Get<FileChunkDto>()!.Offset);
        Assert.Equal(payload.Length, envelope.Binary!.Length);
        Assert.True(payload.AsSpan().SequenceEqual(envelope.Binary));
    }

    [Fact]
    public async Task Wallpaper_Message_RoundTrips()
    {
        using var stream = new MemoryStream();
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9 };

        await Protocol.SendAsync(stream, "wallpaper", binary: jpeg);
        stream.Position = 0;
        var envelope = await Protocol.ReceiveAsync(stream);

        Assert.Equal("wallpaper", envelope.Type);
        Assert.True(jpeg.AsSpan().SequenceEqual(envelope.Binary));
    }

    [Fact]
    public async Task Audio_Block_RoundTrips()
    {
        using var stream = new MemoryStream();

        await Protocol.SendAsync(stream, "audio_block",
            new AudioPacket { TimestampMs = 1234, Sequence = 7 },
            new byte[] { 1, 2, 3, 4 });

        stream.Position = 0;
        var envelope = await Protocol.ReceiveAsync(stream);

        Assert.Equal("audio_block", envelope.Type);
        var packet = envelope.Get<AudioPacket>();
        Assert.NotNull(packet);
        Assert.Equal(1234, packet!.TimestampMs);
        Assert.Equal(7, packet.Sequence);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, envelope.Binary);
    }

    [Fact]
    public async Task Framing_Rejects_Invalid_Header()
    {
        using var stream = new MemoryStream();
        var header = new byte[8];
        BitConverter.TryWriteBytes(header.AsSpan(0, 4), -5);
        BitConverter.TryWriteBytes(header.AsSpan(4, 4), 0);
        stream.Write(header, 0, header.Length);
        stream.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(() => Protocol.ReceiveAsync(stream));
    }

    [Fact]
    public async Task Framing_Rejects_Oversized_Json_Length()
    {
        using var stream = new MemoryStream();
        var header = new byte[8];
        BitConverter.TryWriteBytes(header.AsSpan(0, 4), 4_000_001);
        stream.Write(header, 0, header.Length);
        stream.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(() => Protocol.ReceiveAsync(stream));
    }
}
