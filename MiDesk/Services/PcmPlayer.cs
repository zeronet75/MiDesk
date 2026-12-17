// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using NAudio.Wave;

namespace MiDesk.Services;

/// <summary>Reproduce PCM 48 kHz, 16 bits, estéreo con un pequeño búfer de jitter.</summary>
public sealed class PcmPlayer : IDisposable
{
    private readonly object _gate = new();
    private WaveOutEvent? _output;
    private BufferedWaveProvider? _buffer;
    private bool _disposed;

    public static PcmPlayer? TryCreate(Action<string>? status = null)
    {
        try
        {
            return new PcmPlayer();
        }
        catch (Exception ex)
        {
            status?.Invoke("Sin salida de audio: " + ex.Message);
            return null;
        }
    }

    private PcmPlayer()
    {
        _buffer = new BufferedWaveProvider(new WaveFormat(48000, 16, 2))
        {
            DiscardOnBufferOverflow = true,
            BufferDuration = TimeSpan.FromMilliseconds(400)
        };

        var output = new WaveOutEvent();
        try
        {
            output.Init(_buffer);
            output.Play();
            _output = output;
        }
        catch
        {
            try { output.Stop(); } catch { }
            try { output.Dispose(); } catch { }
            throw;
        }
    }

    public void Add(byte[] pcm)
    {
        if (pcm.Length == 0) return;
        lock (_gate)
        {
            if (_disposed) return;
            _buffer?.AddSamples(pcm, 0, pcm.Length);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _output?.Stop(); } catch { }
            try { _output?.Dispose(); } catch { }
            _output = null;
            _buffer = null;
        }
    }
}
