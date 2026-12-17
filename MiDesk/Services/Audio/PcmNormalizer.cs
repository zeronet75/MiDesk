// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services.Audio;

/// <summary>
/// Convierte PCM de cualquier formato de captura (8/16/24/32 bits, float o entero,
/// mono/estéreo/multicanal) a 48 kHz, 16 bits, estéreo, con marcas de tiempo.
/// El remuestreo es lineal con estado entre bloques.
/// </summary>
public sealed class PcmNormalizer
{
    private readonly int _sourceBits;
    private readonly int _sourceChannels;
    private readonly bool _isFloat;
    private readonly double _ratio;
    private readonly List<float> _left = new();
    private readonly List<float> _right = new();
    private readonly List<byte> _output = new();
    private double _position;
    private readonly long _startMs;
    private long _emittedFrames;
    private long _sequence;

    public PcmNormalizer(int sourceRate, int sourceChannels, int sourceBits, bool isFloat,
        long? startTimestampMs = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceRate);

        _sourceBits = sourceBits is 8 or 16 or 24 or 32 ? sourceBits : 16;
        _sourceChannels = Math.Max(1, sourceChannels);
        _isFloat = isFloat;
        _ratio = (double)sourceRate / AudioBlock.SampleRate;
        _startMs = startTimestampMs ?? Environment.TickCount64;
    }

    public IReadOnlyList<AudioBlock> Process(byte[] buffer, int count)
    {
        if (buffer.Length == 0 || count <= 0) return Array.Empty<AudioBlock>();

        var bytesPerSample = _sourceBits / 8;
        var frameBytes = bytesPerSample * _sourceChannels;
        var frames = count / frameBytes;
        if (frames == 0) return Array.Empty<AudioBlock>();

        for (var frame = 0; frame < frames; frame++)
        {
            var offset = frame * frameBytes;
            if (_sourceChannels == 1)
            {
                var mono = ReadSample(buffer, offset);
                _left.Add(mono);
                _right.Add(mono);
            }
            else
            {
                _left.Add(ReadSample(buffer, offset));
                _right.Add(ReadSample(buffer, offset + bytesPerSample));
            }
        }

        Resample();
        return Drain();
    }

    private float ReadSample(byte[] buffer, int offset)
    {
        switch (_sourceBits)
        {
            case 8:
                return (buffer[offset] - 128) / 128f;
            case 16:
                return BitConverter.ToInt16(buffer, offset) / 32768f;
            case 24:
                var value = buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16);
                if ((value & 0x800000) != 0) value |= unchecked((int)0xFF000000);
                return value / 8388608f;
            case 32:
                return _isFloat
                    ? BitConverter.ToSingle(buffer, offset)
                    : BitConverter.ToInt32(buffer, offset) / 2147483648f;
            default:
                return 0;
        }
    }

    private void Resample()
    {
        while (_position + 1 < _left.Count)
        {
            var index = (int)_position;
            var fraction = (float)(_position - index);

            var left = _left[index] + (_left[index + 1] - _left[index]) * fraction;
            var right = _right[index] + (_right[index + 1] - _right[index]) * fraction;

            WriteSample(left);
            WriteSample(right);
            _position += _ratio;
        }

        var consumed = (int)_position;
        if (consumed > 0)
        {
            _left.RemoveRange(0, consumed);
            _right.RemoveRange(0, consumed);
            _position -= consumed;
        }
    }

    private void WriteSample(float value)
    {
        var sample = (short)Math.Round(Math.Clamp(value, -1f, 1f) * short.MaxValue);
        _output.Add((byte)(sample & 0xFF));
        _output.Add((byte)((sample >> 8) & 0xFF));
    }

    private List<AudioBlock> Drain()
    {
        var blocks = new List<AudioBlock>();
        while (_output.Count >= AudioBlock.BlockBytes)
        {
            var pcm = new byte[AudioBlock.BlockBytes];
            _output.CopyTo(0, pcm, 0, AudioBlock.BlockBytes);
            _output.RemoveRange(0, AudioBlock.BlockBytes);

            var timestamp = _startMs + _emittedFrames * 1000 / AudioBlock.SampleRate;
            blocks.Add(new AudioBlock(pcm, timestamp, _sequence++));
            _emittedFrames += AudioBlock.FramesPerBlock;
        }
        return blocks;
    }
}
