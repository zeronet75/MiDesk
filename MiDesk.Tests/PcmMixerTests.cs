// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services.Audio;

namespace MiDesk.Tests;

public sealed class PcmMixerTests
{
    [Fact]
    public void Microphone_Is_Mixed_Into_Next_Host_Block()
    {
        var mixer = new PcmMixer();
        var host = ToPcm(1000, 2000);
        var mic = ToPcm(500, -1000);

        Assert.Null(mixer.AddMicrophone(mic));
        var mixed = mixer.AddHost(host);

        Assert.NotNull(mixed);
        Assert.Equal(1500, BitConverter.ToInt16(mixed!, 0));
        Assert.Equal(1000, BitConverter.ToInt16(mixed, 2));
    }

    [Fact]
    public void Host_Is_Passed_Through_When_No_Microphone()
    {
        var mixer = new PcmMixer();
        var host = ToPcm(1234, -1234);

        var output = mixer.AddHost(host);
        Assert.Same(host, output);
    }

    [Fact]
    public void Mix_Clamps_To_16_Bits()
    {
        var mixer = new PcmMixer();
        var host = ToPcm(32000, -32000);
        var mic = ToPcm(32000, -32000);

        mixer.AddMicrophone(mic);
        var mixed = mixer.AddHost(host);

        Assert.NotNull(mixed);
        Assert.Equal(short.MaxValue, BitConverter.ToInt16(mixed!, 0));
        Assert.Equal(short.MinValue, BitConverter.ToInt16(mixed, 2));
    }

    private static byte[] ToPcm(params short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), samples[i]);
        return bytes;
    }
}
