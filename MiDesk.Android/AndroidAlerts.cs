using Android.Media;
using MiDesk.Services;

namespace MiDesk.Droid;

/// <summary>
/// Avisos sonoros de Android: tonos PCM generados en memoria y reproducidos con
/// AudioTrack. Son los mismos tonos que la versión de escritorio, cada aviso con
/// el suyo: chat, solicitud entrante, sesión terminada o conexión perdida.
/// </summary>
public static class AndroidAlerts
{
    private static readonly short[] IncomingWave = AlertTone.Pcm(
        (784, 130), (1047, 130), (1319, 220));

    private static readonly short[] EndedWave = AlertTone.Pcm(
        (659, 150), (523, 240));

    private static readonly short[] LostWave = AlertTone.Pcm(
        (440, 140), (0, 90), (440, 140), (0, 90), (294, 260));

    private static readonly short[] ChatWave = AlertTone.Pcm(
        (1175, 90), (0, 45), (1175, 110));

    public static void Chat() => Play(ChatWave);

    public static void IncomingRequest() => Play(IncomingWave);

    public static void SessionEnded() => Play(EndedWave);

    public static void ConnectionLost() => Play(LostWave);

    // Solo una pista a la vez: un par remoto podría mandar chats en ráfaga y
    // cada aviso crea una pista nativa de audio.
    private static readonly object Gate = new();
    private static AudioTrack? _current;

    private static void Play(short[] samples)
    {
        try
        {
            var track = CreateTrack(samples.Length * 2);
            track.Write(samples, 0, samples.Length);
            lock (Gate)
            {
                if (_current is not null)
                {
                    try { _current.Stop(); _current.Release(); } catch { }
                }
                _current = track;
            }
            track.Play();
            // Se libera cuando el tono ya ha terminado; si falla, el GC lo recoge.
            var milliseconds = samples.Length * 1000 / AlertTone.SampleRate;
            _ = ReleaseLaterAsync(track, milliseconds);
        }
        catch
        {
            // un aviso sonoro nunca debe tumbar la aplicación
        }
    }

    private static AudioTrack CreateTrack(int bufferBytes)
    {
        // Constructor con AudioAttributes/AudioFormat: disponible desde Android 5 (API 21).
        var attributes = new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Notification)!
            .SetContentType(AudioContentType.Sonification)!
            .Build()!;
        var format = new AudioFormat.Builder()
            .SetEncoding(Encoding.Pcm16bit)!
            .SetSampleRate(AlertTone.SampleRate)!
            .SetChannelMask(ChannelOut.Mono)!
            .Build()!;
        return new AudioTrack(attributes, format, bufferBytes, AudioTrackMode.Static, 0);
    }

    private static async Task ReleaseLaterAsync(AudioTrack track, int milliseconds)
    {
        await Task.Delay(milliseconds + 500).ConfigureAwait(false);
        lock (Gate)
        {
            // Si otro aviso la reemplazó, ya se liberó ahí.
            if (!ReferenceEquals(_current, track)) return;
            _current = null;
        }
        try
        {
            track.Stop();
            track.Release();
        }
        catch
        {
            // la pista ya no existe: nada que liberar
        }
    }
}
