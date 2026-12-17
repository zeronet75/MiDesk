// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;

namespace MiDesk.Linux;

/// <summary>Reproduce PCM 48 kHz 16 bits estéreo usando pw-cat (PipeWire/PulseAudio).</summary>
public sealed class LinuxAudioPlayback : IDisposable
{
    private readonly Process? _process;
    private readonly object _gate = new();
    private bool _disposed;

    private LinuxAudioPlayback(Process process) => _process = process;

    public static LinuxAudioPlayback? TryStart(int rate, int channels)
    {
        try
        {
            var psi = new ProcessStartInfo("pw-cat")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--playback");
            psi.ArgumentList.Add("--rate");
            psi.ArgumentList.Add(Math.Clamp(rate, 8000, 192000).ToString());
            psi.ArgumentList.Add("--channels");
            psi.ArgumentList.Add(Math.Clamp(channels, 1, 2).ToString());
            psi.ArgumentList.Add("--format");
            psi.ArgumentList.Add("s16");
            psi.ArgumentList.Add("-");
            var process = Process.Start(psi);
            return process is null ? null : new LinuxAudioPlayback(process);
        }
        catch
        {
            return null;
        }
    }

    public void Write(byte[] pcm)
    {
        if (pcm.Length == 0) return;
        lock (_gate)
        {
            if (_disposed || _process is null) return;
            try
            {
                _process.StandardInput.BaseStream.Write(pcm, 0, pcm.Length);
                _process.StandardInput.BaseStream.Flush();
            }
            catch { }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _process?.StandardInput.Close(); } catch { }
            try { if (_process is { HasExited: false }) _process.Kill(true); } catch { }
            try { _process?.Dispose(); } catch { }
        }
    }
}

/// <summary>Captura micrófono con pw-cat y entrega bloques PCM 48 kHz 16 bits estéreo.</summary>
public sealed class LinuxAudioCapture : IDisposable
{
    private readonly Process? _process;
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread? _thread;
    private volatile bool _disposed;

    private LinuxAudioCapture(Process process, Action<byte[], long, long> onBlock)
    {
        _process = process;
        var ct = _cts.Token;
        _thread = new Thread(() => ReadLoop(process, onBlock, ct))
        {
            IsBackground = true,
            Name = "MiDesk Linux mic"
        };
        _thread.Start();
    }

    public static LinuxAudioCapture? TryStart(Action<byte[], long, long> onBlock, string? target = null)
    {
        try
        {
            var psi = new ProcessStartInfo("pw-cat")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--record");
            psi.ArgumentList.Add("--rate");
            psi.ArgumentList.Add("48000");
            psi.ArgumentList.Add("--channels");
            psi.ArgumentList.Add("2");
            psi.ArgumentList.Add("--format");
            psi.ArgumentList.Add("s16");
            if (!string.IsNullOrWhiteSpace(target))
            {
                psi.ArgumentList.Add("--target");
                psi.ArgumentList.Add(target);
            }
            psi.ArgumentList.Add("-");
            var process = Process.Start(psi);
            return process is null ? null : new LinuxAudioCapture(process, onBlock);
        }
        catch
        {
            return null;
        }
    }

    private static void ReadLoop(Process process, Action<byte[], long, long> onBlock, CancellationToken ct)
    {
        const int blockBytes = 3840; // 20 ms, 48 kHz, 16 bits, estéreo
        var buffer = new byte[blockBytes];
        var seq = 0L;
        try
        {
            var input = process.StandardOutput.BaseStream;
            while (!ct.IsCancellationRequested)
            {
                var read = 0;
                while (read < blockBytes)
                {
                    var n = input.Read(buffer, read, blockBytes - read);
                    if (n <= 0) return;
                    read += n;
                }
                var copy = new byte[blockBytes];
                Buffer.BlockCopy(buffer, 0, copy, 0, blockBytes);
                onBlock(copy, Environment.TickCount64, seq++);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { if (_process is { HasExited: false }) _process.Kill(true); } catch { }
        try { _process?.Dispose(); } catch { }
        try { _thread?.Join(500); } catch { }
        _cts.Dispose();
    }
}
