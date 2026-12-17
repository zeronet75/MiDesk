// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services.Recording;

/// <summary>
/// Línea de tiempo nominal compartida: vídeo por número de fotograma y audio por número
/// de muestras. Así la deriva A/V es 0 por construcción (no depende del reloj de pared).
/// </summary>
public sealed class Mp4Timeline
{
    private long _frames;
    private long _audioSamples;

    public int Fps { get; }

    public Mp4Timeline(int fps) => Fps = Math.Clamp(fps, 1, 60);

    public long NextVideoTimestamp()
    {
        var timestamp = _frames * 10_000_000L / Fps;
        _frames++;
        return timestamp;
    }

    public long NextAudioTimestamp(int pcmBytes)
    {
        var timestamp = _audioSamples * 10_000_000L / 48000;
        _audioSamples += Math.Max(0, pcmBytes) / 4;
        return timestamp;
    }

    public long VideoEnd100ns => _frames * 10_000_000L / Fps;
    public long AudioEnd100ns => _audioSamples * 10_000_000L / 48000;
    public double DriftMs => Math.Abs(VideoEnd100ns - AudioEnd100ns) / 10_000.0;

    internal long VideoFrames => _frames;
    internal long AudioSamples => _audioSamples;

    internal void SkipVideoTo(long frameIndex)
    {
        if (frameIndex > _frames) _frames = frameIndex;
    }
}
