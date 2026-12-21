// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Runtime.InteropServices;

namespace MiDesk.Services;

/// <summary>
/// Avisos sonoros propios: tonos PCM generados en memoria y reproducidos con PlaySound
/// (no dependen del esquema de sonidos de Windows, donde todos los MessageBeep suenan igual).
/// </summary>
public static class AlertSound
{
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndMemory = 0x0004;

    private static readonly byte[] IncomingWave = BuildWave(
        (784, 130), (1047, 130), (1319, 220));

    private static readonly byte[] EndedWave = BuildWave(
        (659, 150), (523, 240));

    private static readonly byte[] LostWave = BuildWave(
        (440, 140), (0, 90), (440, 140), (0, 90), (294, 260));

    private static readonly byte[] ChatWave = BuildWave(
        (1175, 90), (0, 45), (1175, 110));

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);

    /// <summary>Ha llegado una solicitud de conexión (ventana de permiso): tres notas ascendentes.</summary>
    public static void IncomingRequest() => Play(IncomingWave);

    /// <summary>La sesión ha terminado voluntariamente: dos notas descendentes.</summary>
    public static void SessionEnded() => Play(EndedWave);

    /// <summary>Se ha perdido la conexión: dos pitidos graves y uno final más bajo.</summary>
    public static void ConnectionLost() => Play(LostWave);

    /// <summary>Ha llegado un mensaje de chat.</summary>
    public static void ChatMessage() => Play(ChatWave);

    private static void Play(byte[] wave)
    {
        GCHandle handle = default;
        try
        {
            handle = GCHandle.Alloc(wave, GCHandleType.Pinned);
            if (!PlaySound(handle.AddrOfPinnedObject(), IntPtr.Zero,
                    SndMemory | SndAsync | SndNoDefault))
            {
                Log.Write("Aviso sonoro: PlaySound no pudo reproducir el tono.");
            }

            // El WAV debe seguir fijo mientras suena; se libera pasado su tiempo.
            var milliseconds = (wave.Length - 44) / 88.2; // 44100 Hz, 16 bits, mono
            var pinned = handle;
            _ = Task.Delay(TimeSpan.FromMilliseconds(milliseconds + 1500)).ContinueWith(_ =>
            {
                try { pinned.Free(); } catch { }
            });
        }
        catch
        {
            if (handle.IsAllocated)
            {
                try { handle.Free(); } catch { }
            }
            // un aviso sonoro nunca debe tumbar la aplicación
        }
    }

    /// <summary>Genera un WAV PCM 16 bits mono 44100 Hz con notas (Hz, ms); 0 Hz es silencio.</summary>
    private static byte[] BuildWave(params (int Frequency, int Milliseconds)[] notes) =>
        AlertTone.Wave(AlertTone.Pcm(notes));
}
