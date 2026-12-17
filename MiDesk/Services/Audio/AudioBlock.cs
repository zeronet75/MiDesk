// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services.Audio;

/// <summary>Bloque PCM normalizado: 48 kHz, 16 bits, estéreo, con marca de tiempo.</summary>
public sealed record AudioBlock(byte[] Pcm, long TimestampMs, long Sequence)
{
    public const int SampleRate = 48000;
    public const int Bits = 16;
    public const int Channels = 2;
    public const int FrameSize = Bits / 8 * Channels;
    public const int BlockMs = 20;
    public const int FramesPerBlock = SampleRate * BlockMs / 1000;
    public const int BlockBytes = FramesPerBlock * FrameSize;
}
