// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services.Audio;

/// <summary>Mezcla el audio del host con el micrófono (48k/16/2) para la grabación.</summary>
public sealed class PcmMixer
{
    private readonly Queue<byte[]> _microphone = new();
    private readonly object _gate = new();

    public byte[]? AddHost(byte[] hostPcm)
    {
        lock (_gate)
        {
            if (_microphone.Count == 0) return hostPcm;
            return Mix(hostPcm, _microphone.Dequeue());
        }
    }

    public byte[]? AddMicrophone(byte[] microphonePcm)
    {
        lock (_gate)
        {
            _microphone.Enqueue(microphonePcm);
            while (_microphone.Count > 5) _microphone.Dequeue();
            return null;
        }
    }

    public void Clear()
    {
        lock (_gate) _microphone.Clear();
    }

    private static byte[] Mix(byte[] host, byte[] microphone)
    {
        var length = Math.Min(host.Length, microphone.Length);
        var result = new byte[length];
        for (var i = 0; i + 1 < length; i += 2)
        {
            var sample = BitConverter.ToInt16(host, i) + BitConverter.ToInt16(microphone, i);
            sample = Math.Clamp(sample, short.MinValue, short.MaxValue);
            result[i] = (byte)(sample & 0xFF);
            result[i + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return result;
    }
}
