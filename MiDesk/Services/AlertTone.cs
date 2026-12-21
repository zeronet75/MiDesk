// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services;

/// <summary>
/// Tonos de aviso sintetizados en memoria (PCM 16 bits mono 44,1 kHz), compartidos
/// por la app de escritorio y la de Android para que cada aviso suene distinto.
/// </summary>
public static class AlertTone
{
    public const int SampleRate = 44100;

    /// <summary>Genera PCM mono 16 bits con notas (Hz, ms); 0 Hz es silencio.</summary>
    public static short[] Pcm(params (int Frequency, int Milliseconds)[] notes)
    {
        const double volume = 0.35;
        var samples = new List<short>();

        foreach (var (frequency, milliseconds) in notes)
        {
            var count = SampleRate * milliseconds / 1000;
            var attack = Math.Min(count / 4, SampleRate / 80);   // ~12 ms
            var release = Math.Min(count / 4, SampleRate / 60);  // ~16 ms
            for (var i = 0; i < count; i++)
            {
                if (frequency <= 0)
                {
                    samples.Add(0);
                    continue;
                }

                var envelope = 1.0;
                if (i < attack) envelope = (double)i / attack;
                else if (i >= count - release) envelope = (double)(count - i) / release;

                var t = (double)i / SampleRate;
                // Senoide con un toque de segundo armónico para que suene más clara.
                var value = Math.Sin(2 * Math.PI * frequency * t)
                            + 0.18 * Math.Sin(4 * Math.PI * frequency * t);
                value = value / 1.18 * volume * envelope;
                samples.Add((short)Math.Clamp(value * short.MaxValue, short.MinValue, short.MaxValue));
            }
        }

        return samples.ToArray();
    }

    /// <summary>Envuelve PCM mono 16 bits en un WAV reproducible por las APIs de escritorio.</summary>
    public static byte[] Wave(short[] samples)
    {
        var dataBytes = samples.Length * 2;
        using var stream = new MemoryStream(44 + dataBytes);
        using var writer = new BinaryWriter(stream);

        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);              // PCM
        writer.Write((short)1);              // mono
        writer.Write(SampleRate);
        writer.Write(SampleRate * 2);        // bytes por segundo
        writer.Write((short)2);              // alineación de bloque
        writer.Write((short)16);             // bits por muestra
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (var sample in samples) writer.Write(sample);

        writer.Flush();
        return stream.ToArray();
    }
}
