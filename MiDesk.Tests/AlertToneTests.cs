// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Text;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class AlertToneTests
{
    [Fact]
    public void Pcm_GeneratesExpectedLengthAndSilence()
    {
        var samples = AlertTone.Pcm((440, 100), (0, 50));

        Assert.Equal(AlertTone.SampleRate / 10 + AlertTone.SampleRate / 20, samples.Length);
        Assert.Contains(samples, sample => sample != 0);
        Assert.All(samples.Skip(samples.Length - AlertTone.SampleRate / 20), sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void Wave_HasValidHeaderAndSize()
    {
        var samples = AlertTone.Pcm((880, 20));
        var wave = AlertTone.Wave(samples);

        Assert.Equal(44 + samples.Length * 2, wave.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wave, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wave, 8, 4));
        Assert.Equal("data", Encoding.ASCII.GetString(wave, 36, 4));
    }
}
