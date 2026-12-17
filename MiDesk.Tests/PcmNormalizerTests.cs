// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services.Audio;

namespace MiDesk.Tests;

public sealed class PcmNormalizerTests
{
    [Fact]
    public void Converts_16bit_Stereo_44100_To_48k_16_Stereo()
    {
        var normalizer = new PcmNormalizer(44100, 2, 16, false, 1000);

        const int frames = 44100;
        var buffer = new byte[frames * 4];
        for (var i = 0; i < frames; i++)
        {
            var sample = (short)(Math.Sin(2 * Math.PI * 440 * i / 44100.0) * 12000);
            var offset = i * 4;
            buffer[offset] = (byte)(sample & 0xFF);
            buffer[offset + 1] = (byte)((sample >> 8) & 0xFF);
            buffer[offset + 2] = buffer[offset];
            buffer[offset + 3] = buffer[offset + 1];
        }

        var blocks = new List<AudioBlock>();
        for (var offset = 0; offset < buffer.Length; offset += 4096)
        {
            var count = Math.Min(4096, buffer.Length - offset);
            var chunk = new byte[count];
            Buffer.BlockCopy(buffer, offset, chunk, 0, count);
            blocks.AddRange(normalizer.Process(chunk, count));
        }

        Assert.NotEmpty(blocks);
        Assert.All(blocks, block => Assert.Equal(AudioBlock.BlockBytes, block.Pcm.Length));
        Assert.Equal(blocks.Count, blocks.Select(block => block.Sequence).Distinct().Count());

        for (var i = 1; i < blocks.Count; i++)
            Assert.True(blocks[i].TimestampMs >= blocks[i - 1].TimestampMs);

        var expected = AudioBlock.SampleRate * AudioBlock.FrameSize;
        var actual = blocks.Sum(block => block.Pcm.Length);
        Assert.InRange(actual, expected - AudioBlock.BlockBytes, expected + AudioBlock.BlockBytes);
    }

    [Fact]
    public void Converts_Float_Mono_16000_To_48k_16_Stereo()
    {
        var normalizer = new PcmNormalizer(16000, 1, 32, true, 0);

        const int frames = 16000;
        var buffer = new byte[frames * 4];
        for (var i = 0; i < frames; i++)
        {
            var value = (float)Math.Sin(2 * Math.PI * 440 * i / 16000.0) * 0.5f;
            BitConverter.TryWriteBytes(buffer.AsSpan(i * 4), value);
        }

        var blocks = new List<AudioBlock>();
        for (var offset = 0; offset < buffer.Length; offset += 3200)
        {
            var count = Math.Min(3200, buffer.Length - offset);
            var chunk = new byte[count];
            Buffer.BlockCopy(buffer, offset, chunk, 0, count);
            blocks.AddRange(normalizer.Process(chunk, count));
        }

        Assert.NotEmpty(blocks);
        Assert.All(blocks, block => Assert.Equal(AudioBlock.BlockBytes, block.Pcm.Length));

        var expected = AudioBlock.SampleRate * AudioBlock.FrameSize;
        var actual = blocks.Sum(block => block.Pcm.Length);
        Assert.InRange(actual, expected - AudioBlock.BlockBytes, expected + AudioBlock.BlockBytes);
    }

    [Fact]
    public void Ignores_Empty_Or_Incomplete_Input()
    {
        var normalizer = new PcmNormalizer(48000, 2, 16, false);

        Assert.Empty(normalizer.Process(Array.Empty<byte>(), 0));
        Assert.Empty(normalizer.Process(new byte[] { 1 }, 1));
    }
}
